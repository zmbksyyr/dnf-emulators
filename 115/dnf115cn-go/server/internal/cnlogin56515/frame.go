// Package cnlogin56515 implements the official CN 56.5.15.0 game-port
// bootstrap and login-gate protocol. It is isolated from the legacy channel
// responder and does not perform gameplay or database writes.
package cnlogin56515

import (
	"encoding/binary"
	"errors"
	"fmt"
	"hash/crc32"
	"io"

	"dnflocal/internal/cryptoref"
)

const (
	ClientHeaderSize = 13
	ServerHeaderSize = 16
	MaxPacketSize    = 1 << 20
)

var (
	ErrFrame      = errors.New("invalid CN 56.5.15.0 frame")
	ErrChecksum   = errors.New("invalid CN 56.5.15.0 checksum")
	ErrUnexpected = errors.New("unexpected CN 56.5.15.0 login message")
	checksumTable = crc32.MakeTable(0x4db89129)
)

// Frame is one complete client frame.
type Frame struct {
	Type byte
	ID   uint16
	Raw  []byte
}

// ChecksumCN is the CN variant of reflected CRC-32 used by the native
// checksum routine: polynomial 0x4db89129, init and final xor 0xffffffff.
// It deliberately differs from both IEEE CRC-32 and the old folded-byte DFO
// checksum.
func ChecksumCN(data []byte) uint32 {
	return crc32.Checksum(data, checksumTable)
}

// ReadFrame reads one complete client frame (13-byte header plus ciphertext).
func ReadFrame(r io.Reader) (Frame, error) {
	header := make([]byte, ClientHeaderSize)
	if _, err := io.ReadFull(r, header); err != nil {
		return Frame{}, err
	}
	size := binary.LittleEndian.Uint32(header[3:7])
	if size < ClientHeaderSize || size > MaxPacketSize {
		return Frame{}, fmt.Errorf("%w: client size %d", ErrFrame, size)
	}
	if header[0] > 1 {
		return Frame{}, fmt.Errorf("%w: client type %d", ErrFrame, header[0])
	}
	raw := make([]byte, int(size))
	copy(raw, header)
	if _, err := io.ReadFull(r, raw[ClientHeaderSize:]); err != nil {
		return Frame{}, err
	}
	return Frame{Type: raw[0], ID: binary.LittleEndian.Uint16(raw[1:3]), Raw: raw}, nil
}

// ServerFrame builds a canonical server-to-client frame. Header dword7 is
// zero, dword11 is the full custom CRC of the online payload, and byte15 is
// zero. Game-login payloads use ordinary slot encryption; the NOTI1 bootstrap
// uses the special transform and is assembled in bootstrap.go.
func ServerFrame(kind byte, id uint16, ciphertext []byte) ([]byte, error) {
	if kind > 1 || len(ciphertext) > MaxPacketSize-ServerHeaderSize {
		return nil, fmt.Errorf("%w: server kind=%d payload=%d", ErrFrame, kind, len(ciphertext))
	}
	raw := make([]byte, ServerHeaderSize+len(ciphertext))
	raw[0] = kind
	binary.LittleEndian.PutUint16(raw[1:3], id)
	binary.LittleEndian.PutUint32(raw[3:7], uint32(len(raw)))
	binary.LittleEndian.PutUint32(raw[11:15], ChecksumCN(ciphertext))
	copy(raw[16:], ciphertext)
	return raw, nil
}

// OpenClient decrypts a client frame with the 334-byte session key manager.
// The returned plaintext is the zero-padded plaintext produced by the slot
// block cipher; parsers enforce their own alignment/trailing-zero rules.
func OpenClient(keys []byte, raw []byte) (Frame, []byte, error) {
	if len(raw) < ClientHeaderSize || len(raw) > MaxPacketSize {
		return Frame{}, nil, fmt.Errorf("%w: raw length %d", ErrFrame, len(raw))
	}
	if raw[0] > 1 {
		return Frame{}, nil, fmt.Errorf("%w: raw type %d", ErrFrame, raw[0])
	}
	size := int(binary.LittleEndian.Uint32(raw[3:7]))
	if size != len(raw) {
		return Frame{}, nil, fmt.Errorf("%w: header length %d, actual %d", ErrFrame, size, len(raw))
	}
	id := binary.LittleEndian.Uint16(raw[1:3])
	plain, err := cryptoref.DecryptPayload(keys, id, raw[ClientHeaderSize:])
	if err != nil {
		return Frame{}, nil, fmt.Errorf("decrypt opcode %d: %w", id, err)
	}
	// Native CN request checksum covers raw[11:13] followed by the padded
	// plaintext, not the ciphertext.
	check := make([]byte, 2+len(plain))
	copy(check, raw[11:13])
	copy(check[2:], plain)
	want := binary.LittleEndian.Uint32(raw[7:11])
	if got := ChecksumCN(check); got != want {
		return Frame{}, nil, fmt.Errorf("%w: opcode=%d got=%08x want=%08x", ErrChecksum, id, got, want)
	}
	return Frame{Type: raw[0], ID: id, Raw: raw}, plain, nil
}

// SealServer encrypts plaintext with the slot selected by id and wraps it in
// a canonical server frame. Encryption zero-pads to the slot alignment.
func SealServer(keys []byte, kind byte, id uint16, plain []byte) ([]byte, error) {
	ciphertext, err := cryptoref.EncryptPayload(keys, id, plain)
	if err != nil {
		return nil, fmt.Errorf("encrypt opcode %d: %w", id, err)
	}
	return ServerFrame(kind, id, ciphertext)
}
