package pvf

import (
	"bytes"
	"crypto/aes"
	"crypto/cipher"
	"crypto/rsa"
	"crypto/sha256"
	"crypto/x509"
	"debug/pe"
	"encoding/binary"
	"encoding/hex"
	"encoding/pem"
	"fmt"
	"io"
	"os"
)

// LoadClientArchive 只读加载当前 115 客户端归档，也接受已解密的内层归档。
// 外层依据客户端加载器 0x147C4D990 及现有 unwrap_pvf.py：从本地 EXE
// 读取密钥材料，解开 sk.dat，再处理每个 10 MiB 区段的前 10 KiB。
// 密钥仅留在进程内，不输出、不写回客户端。
func LoadClientArchive(options Options, executable, keyFile string) (*Archive, error) {
	if options.CompactIndex {
		if a, handled, err := loadCompactClient(options, executable, keyFile); handled {
			return a, err
		}
	}
	b, err := Load(options)
	if err != nil {
		return nil, err
	}
	if a, e := OpenArchive(b); e == nil {
		return a, nil
	}
	keys, err := clientSegmentKeys(executable, keyFile)
	if err != nil {
		return nil, err
	}
	const segmentSize, prefixSize = 0xa00000, 0x2800
	// 重封装后正文可能增长；外层只覆盖 sk.dat 中已有密钥的区段，
	// 后续区段保留内层格式，不能要求归档区段数与密钥数相等。
	for i, key := range keys {
		start := i * segmentSize
		if start >= len(b.data) {
			break
		}
		if start+prefixSize > len(b.data) {
			return nil, fmt.Errorf("客户端归档加密区段不完整")
		}
		if err := clientCBC(key, b.data[start:start+prefixSize]); err != nil {
			return nil, err
		}
		if b.source != nil {
			b.source.prefixes[i] = bytes.Clone(b.data[start : start+prefixSize])
		}
		if i == 0 {
			header := append([]byte(nil), b.data[:headerSize]...)
			decryptProtected("iNfO", header)
			if binary.LittleEndian.Uint32(header) != magicSignature {
				return nil, fmt.Errorf("客户端资源解密校验失败，请检查 DFO.exe、sk.dat 与 Script.pvf 是否配套")
			}
		}
	}
	sum := sha256.Sum256(b.data)
	b.snapshot.Checksum = hex.EncodeToString(sum[:])
	return OpenArchive(b)
}

func clientCBC(key, data []byte) error {
	block, err := aes.NewCipher(key)
	if err != nil || len(data)%aes.BlockSize != 0 {
		return fmt.Errorf("客户端归档密钥或分组长度无效")
	}
	cipher.NewCBCDecrypter(block, make([]byte, aes.BlockSize)).CryptBlocks(data, data)
	return nil
}

func clientSegmentKeys(executable, keyFile string) ([][]byte, error) {
	f, err := os.Open(executable)
	if err != nil {
		return nil, fmt.Errorf("读取客户端程序：%w", err)
	}
	defer f.Close()
	image, err := pe.NewFile(f)
	if err != nil {
		return nil, fmt.Errorf("客户端程序不是有效 PE 文件")
	}
	defer image.Close()
	header, ok := image.OptionalHeader.(*pe.OptionalHeader64)
	if !ok || image.Machine != pe.IMAGE_FILE_MACHINE_AMD64 {
		return nil, fmt.Errorf("此客户端程序版本尚不支持")
	}
	readVA := func(va uint64, n int) ([]byte, error) {
		if va < header.ImageBase {
			return nil, fmt.Errorf("客户端资源地址无效")
		}
		rva := va - header.ImageBase
		for _, sec := range image.Sections {
			if rva >= uint64(sec.VirtualAddress) && rva+uint64(n) <= uint64(sec.VirtualAddress)+uint64(sec.Size) {
				data := make([]byte, n)
				_, e := f.ReadAt(data, int64(sec.Offset)+int64(rva-uint64(sec.VirtualAddress)))
				return data, e
			}
		}
		return nil, fmt.Errorf("此客户端版本的资源加载布局尚不支持")
	}
	literal := func(rva uint64) ([]byte, error) {
		pointer, e := readVA(header.ImageBase+rva, 8)
		if e != nil {
			return nil, e
		}
		data, e := readVA(binary.LittleEndian.Uint64(pointer), 4096)
		if e != nil {
			return nil, e
		}
		i := bytes.IndexByte(data, 0)
		if i < 0 {
			return nil, fmt.Errorf("客户端资源参数缺少结束标记")
		}
		return data[:i], nil
	}
	privateData, err := literal(0x0dc98110)
	if err != nil {
		return nil, err
	}
	block, _ := pem.Decode(privateData)
	if block == nil {
		return nil, fmt.Errorf("此客户端版本的资源密钥格式尚不支持")
	}
	var private *rsa.PrivateKey
	if block.Type == "RSA PRIVATE KEY" {
		private, err = x509.ParsePKCS1PrivateKey(block.Bytes)
	} else {
		var value any
		value, err = x509.ParsePKCS8PrivateKey(block.Bytes)
		if err == nil {
			private, _ = value.(*rsa.PrivateKey)
		}
	}
	if err != nil || private == nil {
		return nil, fmt.Errorf("客户端资源密钥格式无效")
	}
	keyText, err := literal(0x0dc98118)
	if err != nil {
		return nil, err
	}
	key, err := hex.DecodeString(string(keyText))
	if err != nil {
		return nil, fmt.Errorf("客户端资源参数格式无效")
	}
	stream, err := os.Open(keyFile)
	if err != nil {
		return nil, fmt.Errorf("读取 sk.dat：%w", err)
	}
	defer stream.Close()
	data, err := io.ReadAll(io.LimitReader(stream, 1<<20))
	if err != nil {
		return nil, err
	}
	if len(data) == 0 || len(data) >= 1<<20 || len(data)%private.Size() != 0 {
		return nil, fmt.Errorf("sk.dat 长度无效")
	}
	plain := []byte{}
	for i := 0; i < len(data); i += private.Size() {
		part, e := rsa.DecryptPKCS1v15(nil, private, data[i:i+private.Size()])
		if e != nil {
			return nil, fmt.Errorf("sk.dat 与客户端程序不匹配")
		}
		plain = append(plain, part...)
	}
	if err = clientCBC(key, plain[:len(plain)/256*256]); err != nil {
		return nil, err
	}
	if len(plain) == 0 || len(plain)%32 != 0 {
		return nil, fmt.Errorf("sk.dat 区段密钥表无效")
	}
	keys := [][]byte{}
	for i := 0; i < len(plain); i += 32 {
		keys = append(keys, plain[i:i+32])
	}
	return keys, nil
}
