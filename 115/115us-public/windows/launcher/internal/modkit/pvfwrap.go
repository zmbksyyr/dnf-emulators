package modkit

// pvfwrap.go —— 客户端外层 `Script.pvf` 的**加壳**（内层 → 外层）。
//
// # 为什么 mod 必须走外层
//
// 服务端读的是内层归档，而启动器的**内层重生成门禁**（键 = DFO.exe + sk.dat + Script.pvf）
// 会在客户端三件套任一变化时把内层整个重做 —— 只改内层的 mod 会被静默抹掉。
// 改外层才会被客户端与服务端同时看到（内层由门禁自动从外层重新生成）。
//
// # 加壳只有 AES 一层
//
// 依据是服务端仓的权威实现（`unwrap_test.go` 的 `writeSyntheticClient` 注释）：
// 内层归档的前 48 字节**本身**就是过 `iNfO` 流的（那是内层格式自身的头部混淆，
// 由读侧的 `parse` 解），剥壳只**校验**它解出来是 `nkpi`，不改写它。
// 所以外层 = 每 10 MiB 段的前 0x2800 字节用该段 32 字节密钥做 AES-CBC(零 IV) 加密。
//
// 本文件是服务端 `unwrap.go` + `wrap.go` 的等价移植（两仓不能互相 import）。
// 判据见 pvfwrap_test.go：**把现网内层重新加壳必须逐字节等于现网外层**。

import (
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
	"path/filepath"
	"strings"
)

const (
	pvfOuterBlockSize  = 0xA00000 // 外层按 10 MiB 分段
	pvfOuterPrefixSize = 0x2800   // 每段被 AES 保护的前缀
	pvfWrapperKeySize  = 32       // 段密钥长度
	pvfWrapperQuantum  = 256      // 脚本里写死的 256：prefix = len//256*256
	pvfPrivateKeyVA    = 0x14DC98110
	pvfAESKeyVA        = 0x14DC98118
	pvfLiteralLimit    = 4096
	// pvfInnerMagic 是内层归档头部过 iNfO 后应有的签名（读侧同判据）。
	pvfInnerMagic = "nkpi"
)

// PVFWrapResult 是一次加壳/剥壳的结果。
type PVFWrapResult struct {
	Size     int64
	SHA256   string // 输出文件的 sha256：加壳为外层，剥壳为内层。
	Segments int
	Keys     int
	// OuterSHA256 只在剥壳时填：输入外层文件的 sha256（供"内层是否与外层同步"的比对）。
	OuterSHA256 string
	// InnerSHA256 identifies the exact inner bytes encrypted, including a
	// capacity-driven physical repack. SHA256 retains its legacy meaning.
	InnerSHA256 string
	Compacted   bool
	Padded      bool
}

// WrapClientPVF 把 innerPath 按客户端三件套加壳写出到 output。
// 会话全程只读客户端：只读 DFO.exe / sk.dat，不写它们；output 只新建不覆盖。
func WrapClientPVF(clientDir, innerPath, output string) (res PVFWrapResult, retErr error) {
	keys, err := pvfWrapperKeys(clientDir)
	if err != nil {
		return res, err
	}
	res.Keys = len(keys)
	if res.Keys == 0 {
		return res, fmt.Errorf("客户端三件套没有解出任何段密钥")
	}
	prepared, compacted, err := pvfPrepareForWrap(innerPath, output+".compact-inner", int64(len(keys))*pvfOuterBlockSize)
	if err != nil {
		return res, err
	}
	if compacted {
		defer os.Remove(prepared)
	}
	res.Compacted = compacted
	innerPath = prepared
	preparedStat, err := os.Stat(innerPath)
	if err != nil {
		return res, err
	}
	minimum := int64(len(keys)-1)*pvfOuterBlockSize + pvfOuterPrefixSize
	if preparedStat.Size() < minimum {
		padded := output + ".native-inner"
		if err = pvfPadForNative(innerPath, padded, minimum, int64(len(keys))*pvfOuterBlockSize); err != nil {
			return res, err
		}
		defer os.Remove(padded)
		innerPath = padded
		res.Padded = true
	}
	in, err := os.Open(innerPath)
	if err != nil {
		return res, fmt.Errorf("打开内层归档失败：%w", err)
	}
	defer in.Close()
	st, err := in.Stat()
	if err != nil {
		return res, err
	}
	if st.Size() == 0 {
		return res, fmt.Errorf("内层归档是空文件")
	}
	dst, err := os.OpenFile(output, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o600)
	if err != nil {
		return res, err
	}
	defer func() {
		dst.Close()
		if retErr != nil {
			os.Remove(output)
		}
	}()

	digest := sha256.New()
	innerDigest := sha256.New()
	block := make([]byte, pvfOuterBlockSize)
	index := 0
	for {
		n, readErr := io.ReadFull(in, block)
		if n == 0 {
			if readErr == io.EOF {
				break
			}
			return res, fmt.Errorf("读内层归档失败：%w", readErr)
		}
		if readErr != nil && readErr != io.ErrUnexpectedEOF {
			return res, fmt.Errorf("读内层归档失败：%w", readErr)
		}
		segment := block[:n]
		innerDigest.Write(segment)
		if index >= len(keys) {
			return res, fmt.Errorf("PVF changed while wrapping: segment %d exceeds %d keys", index+1, len(keys))
		}
		if index < len(keys) {
			if n < pvfOuterPrefixSize {
				return res, fmt.Errorf("第 %d 段只有 %d 字节，凑不出受保护前缀（需 %d）",
					index+1, n, pvfOuterPrefixSize)
			}
			if err := pvfAESSeal(keys[index], segment[:pvfOuterPrefixSize]); err != nil {
				return res, fmt.Errorf("第 %d 段加壳失败：%w", index+1, err)
			}
		}
		if _, err := dst.Write(segment); err != nil {
			return res, err
		}
		digest.Write(segment)
		res.Size += int64(n)
		index++
		if readErr == io.ErrUnexpectedEOF {
			break
		}
	}
	res.Segments = index
	res.SHA256 = hex.EncodeToString(digest.Sum(nil))
	res.InnerSHA256 = hex.EncodeToString(innerDigest.Sum(nil))
	if err := dst.Sync(); err != nil {
		return res, err
	}
	return res, dst.Close()
}

// Excess segments must never silently pass through unencrypted. A physical
// repack can recover space discarded by earlier append-only edits; if that
// cannot fit, fail before creating an outer archive. Legacy unwrap deliberately
// remains tolerant so already-installed oversized archives can be recovered.
func pvfPrepareForWrap(source, compactPath string, capacity int64) (string, bool, error) {
	st, err := os.Stat(source)
	if err != nil {
		return "", false, err
	}
	if st.Size() <= capacity {
		return source, false, nil
	}
	if capacity <= 0 {
		return "", false, fmt.Errorf("PVF segment key capacity is empty")
	}
	r, err := CompactPVF(source, compactPath)
	if err != nil {
		return "", false, fmt.Errorf("PVF exceeds segment key capacity; lossless repack failed: %w", err)
	}
	if r.NewSize > capacity {
		os.Remove(compactPath)
		return "", false, fmt.Errorf("PVF needs %d bytes after lossless repack; segment keys cover only %d bytes", r.NewSize, capacity)
	}
	return compactPath, true, nil
}

// UnwrapClientPVF 是 WrapClientPVF 的逆：把外层 Script.pvf 剥壳还原成内层归档。
//
// 它在 mod 装载里有第二个用途 —— **同步判据**：`wrap(inner) == outer` 才算
// `<root>/server/work/client-build/Script.inner.pvf` 与客户端外层是同一份。
// 内层是启动器的门禁按三件套生成的，若它已过期，直接拿它编辑再加壳会写出一份
// "带着旧内容的"外层，把玩家别处的改动悄悄回退掉。所以装载前必须先验这一步。
//
// 只写新文件（O_CREATE|O_EXCL）。
func UnwrapClientPVF(clientDir, outerPath, output string) (PVFWrapResult, error) {
	var res PVFWrapResult
	keys, err := pvfWrapperKeys(clientDir)
	if err != nil {
		return res, err
	}
	res.Keys = len(keys)
	if res.Keys == 0 {
		return res, fmt.Errorf("客户端三件套没有解出任何段密钥")
	}
	in, err := os.Open(outerPath)
	if err != nil {
		return res, fmt.Errorf("打开外层 Script.pvf 失败：%w", err)
	}
	defer in.Close()
	st, err := in.Stat()
	if err != nil {
		return res, err
	}
	if st.Size() == 0 {
		return res, fmt.Errorf("外层 Script.pvf 是空文件")
	}
	dst, err := os.OpenFile(output, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o600)
	if err != nil {
		return res, err
	}
	defer dst.Close()

	outerDigest, innerDigest := sha256.New(), sha256.New()
	block := make([]byte, pvfOuterBlockSize)
	index := 0
	for {
		n, readErr := io.ReadFull(in, block)
		if n == 0 {
			if readErr == io.EOF {
				break
			}
			return res, fmt.Errorf("读外层 Script.pvf 失败：%w", readErr)
		}
		if readErr != nil && readErr != io.ErrUnexpectedEOF {
			return res, fmt.Errorf("读外层 Script.pvf 失败：%w", readErr)
		}
		segment := block[:n]
		outerDigest.Write(segment)
		if index < len(keys) {
			if n < pvfOuterPrefixSize {
				return res, fmt.Errorf("第 %d 段只有 %d 字节，外层保护被截断（需 %d）",
					index+1, n, pvfOuterPrefixSize)
			}
			if err := pvfAESOpen(keys[index], segment[:pvfOuterPrefixSize]); err != nil {
				return res, fmt.Errorf("解开第 %d 段失败：%w", index+1, err)
			}
			if index == 0 {
				// 与读侧同判据：解出的内层头部过 iNfO 后应是 nkpi，
				// 这是"三件套是否配套"的唯一早期证据。
				header := append([]byte(nil), segment[:48]...)
				pvfDecryptProtected("iNfO", header)
				if !bytesHasPrefix(header, []byte(pvfInnerMagic)) {
					return res, fmt.Errorf("解出的内层头部不是 %s（DFO.exe / sk.dat / Script.pvf 不配套）", pvfInnerMagic)
				}
			}
		}
		if _, err := dst.Write(segment); err != nil {
			return res, err
		}
		innerDigest.Write(segment)
		res.Size += int64(n)
		index++
		if readErr == io.ErrUnexpectedEOF {
			break
		}
	}
	res.Segments = index
	res.SHA256 = hex.EncodeToString(innerDigest.Sum(nil))
	res.OuterSHA256 = hex.EncodeToString(outerDigest.Sum(nil))
	if err := dst.Sync(); err != nil {
		return res, err
	}
	return res, dst.Close()
}

func bytesHasPrefix(b, prefix []byte) bool {
	if len(b) < len(prefix) {
		return false
	}
	for i := range prefix {
		if b[i] != prefix[i] {
			return false
		}
	}
	return true
}

// pvfWrapperKeys 复刻服务端 wrapperKeys：从 DFO.exe 取出 RSA 私钥与 AES key，
// 用私钥解 sk.dat，再解出每一把 32 字节的段密钥。密钥只在内存里，绝不落盘、绝不进日志。
func pvfWrapperKeys(clientDir string) ([][]byte, error) {
	privatePEM, aesKeyLiteral, err := pvfWrapperLiterals(filepath.Join(clientDir, "DFO.exe"))
	if err != nil {
		return nil, err
	}
	private, err := pvfParsePrivateKey(privatePEM)
	if err != nil {
		return nil, err
	}
	ciphertext, err := os.ReadFile(filepath.Join(clientDir, "sk.dat"))
	if err != nil {
		return nil, fmt.Errorf("读取 sk.dat 失败：%w", err)
	}
	size := private.Size()
	if size <= 0 {
		return nil, fmt.Errorf("DFO.exe 里的 RSA 私钥模长无效：%d", size)
	}
	if len(ciphertext) == 0 || len(ciphertext)%size != 0 {
		return nil, fmt.Errorf("sk.dat 长度 %d 不是 RSA 模长 %d 的整数倍", len(ciphertext), size)
	}
	plain := make([]byte, 0, len(ciphertext))
	for offset := 0; offset < len(ciphertext); offset += size {
		block, err := rsa.DecryptPKCS1v15(nil, private, ciphertext[offset:offset+size])
		if err != nil {
			return nil, fmt.Errorf("sk.dat 第 %d 块 RSA/PKCS#1 v1.5 解密失败：%w", offset/size+1, err)
		}
		plain = append(plain, block...)
	}
	aesKey, err := hex.DecodeString(strings.TrimSpace(string(aesKeyLiteral)))
	if err != nil {
		return nil, fmt.Errorf("DFO.exe 里的 AES key 字面量不是十六进制：%w", err)
	}
	prefix := len(plain) / pvfWrapperQuantum * pvfWrapperQuantum
	head := append([]byte(nil), plain[:prefix]...)
	if err := pvfAESOpen(aesKey, head); err != nil {
		return nil, fmt.Errorf("解密段密钥失败：%w", err)
	}
	plain = append(head, plain[prefix:]...)
	if len(plain) == 0 || len(plain)%pvfWrapperKeySize != 0 {
		return nil, fmt.Errorf("段密钥长度 %d 不是 %d 的整数倍", len(plain), pvfWrapperKeySize)
	}
	keys := make([][]byte, 0, len(plain)/pvfWrapperKeySize)
	for offset := 0; offset < len(plain); offset += pvfWrapperKeySize {
		keys = append(keys, plain[offset:offset+pvfWrapperKeySize])
	}
	return keys, nil
}

// pvfWrapperLiterals 读出 DFO.exe 里两处包装字面量。
func pvfWrapperLiterals(exePath string) (privatePEM, aesKeyLiteral []byte, err error) {
	handle, err := os.Open(exePath)
	if err != nil {
		return nil, nil, fmt.Errorf("打开客户端 DFO.exe 失败：%w", err)
	}
	defer handle.Close()
	file, err := pe.NewFile(handle)
	if err != nil {
		return nil, nil, fmt.Errorf("解析客户端 DFO.exe 失败（不是可读的 PE？）：%w", err)
	}
	var base uint64
	switch header := file.OptionalHeader.(type) {
	case *pe.OptionalHeader64:
		base = header.ImageBase
	case *pe.OptionalHeader32:
		base = uint64(header.ImageBase)
	default:
		return nil, nil, fmt.Errorf("客户端 DFO.exe 缺少 PE 可选头")
	}
	if privatePEM, err = pvfPELiteral(handle, file, base, pvfPrivateKeyVA); err != nil {
		return nil, nil, err
	}
	if aesKeyLiteral, err = pvfPELiteral(handle, file, base, pvfAESKeyVA); err != nil {
		return nil, nil, err
	}
	return privatePEM, aesKeyLiteral, nil
}

// pvfPELiteral：槽里是一个 qword 指针（本身也是绝对 VA），指向 NUL 结尾的字节串。
func pvfPELiteral(reader io.ReaderAt, file *pe.File, base, va uint64) ([]byte, error) {
	pointerBytes, err := pvfPEData(reader, file, base, va, 8)
	if err != nil {
		return nil, fmt.Errorf("读取 DFO.exe VA 0x%x 的指针失败：%w", va, err)
	}
	if len(pointerBytes) < 8 {
		return nil, fmt.Errorf("DFO.exe VA 0x%x 的指针只有 %d 字节", va, len(pointerBytes))
	}
	pointer := binary.LittleEndian.Uint64(pointerBytes)
	raw, err := pvfPEData(reader, file, base, pointer, pvfLiteralLimit)
	if err != nil {
		return nil, fmt.Errorf("读取 DFO.exe VA 0x%x 指向的字面量失败：%w", pointer, err)
	}
	if index := indexByte(raw, 0); index >= 0 {
		raw = raw[:index]
	}
	if len(raw) == 0 {
		return nil, fmt.Errorf("DFO.exe VA 0x%x 的字面量是空的", va)
	}
	return raw, nil
}

func indexByte(b []byte, c byte) int {
	for i := range b {
		if b[i] == c {
			return i
		}
	}
	return -1
}

// pvfPEData 按 ImageBase 把绝对 VA 换算成文件偏移后读 size 字节（跨节也连续读）。
func pvfPEData(reader io.ReaderAt, file *pe.File, base, va uint64, size int) ([]byte, error) {
	if va < base {
		return nil, fmt.Errorf("VA 0x%x 低于 ImageBase 0x%x", va, base)
	}
	offset := pvfRVAToOffset(file, uint32(va-base))
	buf := make([]byte, size)
	n, err := reader.ReadAt(buf, int64(offset))
	if n == 0 && err != nil {
		return nil, fmt.Errorf("RVA 0x%x（文件偏移 0x%x）读取失败：%w", uint32(va-base), offset, err)
	}
	return buf[:n], nil
}

// pvfRVAToOffset 在节表里找包含该 RVA 的节；找不到时退回"RVA 即文件偏移"（与 pefile 一致）。
func pvfRVAToOffset(file *pe.File, rva uint32) uint32 {
	for _, section := range file.Sections {
		size := section.VirtualSize
		if section.Size > size {
			size = section.Size
		}
		if rva >= section.VirtualAddress && rva < section.VirtualAddress+size {
			return section.Offset + (rva - section.VirtualAddress)
		}
	}
	return rva
}

// pvfParsePrivateKey 解析 PEM 私钥，PKCS#1 与 PKCS#8 都接受。
func pvfParsePrivateKey(raw []byte) (*rsa.PrivateKey, error) {
	block, _ := pem.Decode(raw)
	if block == nil {
		return nil, fmt.Errorf("DFO.exe 里的私钥字面量不是 PEM（%d 字节）", len(raw))
	}
	if key, err := x509.ParsePKCS1PrivateKey(block.Bytes); err == nil {
		return key, nil
	}
	parsed, err := x509.ParsePKCS8PrivateKey(block.Bytes)
	if err != nil {
		return nil, fmt.Errorf("DFO.exe 里的 PEM 私钥无法解析（PKCS#1 与 PKCS#8 都不成立）：%w", err)
	}
	key, ok := parsed.(*rsa.PrivateKey)
	if !ok {
		return nil, fmt.Errorf("DFO.exe 里的 PEM 私钥不是 RSA（%T）", parsed)
	}
	return key, nil
}

func pvfAESSeal(key, buf []byte) error {
	block, err := aes.NewCipher(key)
	if err != nil {
		return fmt.Errorf("AES 密钥无效（%d 字节）：%w", len(key), err)
	}
	if len(buf)%aes.BlockSize != 0 {
		return fmt.Errorf("AES 数据长度 %d 不是 %d 的整数倍", len(buf), aes.BlockSize)
	}
	cipher.NewCBCEncrypter(block, make([]byte, aes.BlockSize)).CryptBlocks(buf, buf)
	return nil
}

func pvfAESOpen(key, buf []byte) error {
	block, err := aes.NewCipher(key)
	if err != nil {
		return fmt.Errorf("AES 密钥无效（%d 字节）：%w", len(key), err)
	}
	if len(buf)%aes.BlockSize != 0 {
		return fmt.Errorf("AES 数据长度 %d 不是 %d 的整数倍", len(buf), aes.BlockSize)
	}
	cipher.NewCBCDecrypter(block, make([]byte, aes.BlockSize)).CryptBlocks(buf, buf)
	return nil
}
