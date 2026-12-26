// Package gamewire describes the exact-build game transport under investigation.
package gamewire

import (
	"encoding/binary"
	"fmt"
	"hash/crc32"
	"io"
)

var crcTable = crc32.MakeTable(0x4db89129)

// The current CN receiver compares the full DWORD at +11 with its CRC at
// 147110050/1471161f0. No DFO folded-byte compatibility transform is applied.
func ServerFrame(kind byte, id uint16, cipher []byte) []byte {
	b := make([]byte, 16+len(cipher))
	b[0] = kind
	binary.LittleEndian.PutUint16(b[1:], id)
	binary.LittleEndian.PutUint32(b[3:], uint32(len(b)))
	binary.LittleEndian.PutUint32(b[11:], crc32.Checksum(cipher, crcTable))
	copy(b[16:], cipher)
	return b
}
func vint(v uint64) []byte {
	var b []byte
	for v >= 128 {
		b = append(b, byte(v)|128)
		v >>= 7
	}
	return append(b, byte(v))
}
func field(n uint64, b []byte) []byte {
	v := vint(n<<3 | 2)
	v = append(v, vint(uint64(len(b)))...)
	return append(v, b...)
}

// Native serializer 1401fcdc0 writes status at field 2, key bytes at 3,
// and channel name at 4. Handler 14571db00 consumes those fields.
func Bootstrap(keys []byte, name string) ([]byte, error) {
	return BootstrapChannel(keys, name, 0, 0)
}

// Exact55 serializer1401fcf81/1401fcfee maps +6c/+70 to fields7/8.
// Handler14571e4e1/14571e4ea copies these to server/channel globals.
// 14571e5cf labels field7 ServerIndex; 1422b7b8a uses field8 as channel_id.
func BootstrapChannel(keys []byte, name string, serverID, channelID uint32) ([]byte, error) {
	if len(keys) < 334 || len(keys) > 4096 {
		return nil, fmt.Errorf("invalid session key material length")
	}
	p := []byte{0x10, 1}
	p = append(p, field(3, keys)...)
	p = append(p, field(4, []byte(name))...)
	if serverID != 0 {
		p = append(p, 0x38)
		p = append(p, vint(uint64(serverID))...)
	}
	if channelID != 0 {
		p = append(p, 0x40)
		p = append(p, vint(uint64(channelID))...)
	}
	plain := binary.LittleEndian.AppendUint32(nil, uint32(len(p)))
	plain = append(plain, p...)
	// Native 1469c8590 decodes as ROL8(cipher,6) XOR 0xb5.
	cipher := make([]byte, len(plain))
	for i, x := range plain {
		v := x ^ 0xb5
		cipher[i] = (v >> 6) | (v << 2)
	}
	return ServerFrame(0, 1, cipher), nil
}

type ClientFrame struct {
	Kind byte
	ID   uint16
	Raw  []byte
}

func ReadClient(r io.Reader) (ClientFrame, error) {
	h := make([]byte, 13)
	if _, e := io.ReadFull(r, h); e != nil {
		return ClientFrame{}, e
	}
	size := binary.LittleEndian.Uint32(h[3:])
	if h[0] > 1 || size < 13 || size > 1<<20 {
		return ClientFrame{}, fmt.Errorf("invalid game header")
	}
	b := make([]byte, size)
	copy(b, h)
	if _, e := io.ReadFull(r, b[13:]); e != nil {
		return ClientFrame{}, e
	}
	return ClientFrame{b[0], binary.LittleEndian.Uint16(b[1:]), b}, nil
}
