// Package nudp implements the client 56.5.15.0 NUDP wire primitives from the
// frozen static delivery. It deliberately does not decide when the optional
// 21-byte prefix is used, own peer windows, or assign runtime cookies/states.
package nudp

import (
	"encoding/binary"
	"errors"
	"fmt"
	"math/bits"
)

const (
	// PrefixSize is the optional outer UDP prefix length.
	PrefixSize = 21
	// MaxPayloadLength is the largest valid encoded packet payload/bitmap.
	MaxPayloadLength = 32767
	// DefaultPayloadState is the codec fallback when no state pointer exists.
	DefaultPayloadState uint32 = 0x04453EB5

	checksumPolynomial uint32 = 0x4DB89129
	maxUint16                 = 1<<16 - 1
)

// PacketType is the first wire byte of a NUDP subpacket.
type PacketType byte

const (
	// TypeACK acknowledges received reliable sequence numbers.
	TypeACK PacketType = 0
	// TypeReliable carries a sequenced reliable payload.
	TypeReliable PacketType = 1
	// TypeUnreliable carries a sequenced unreliable payload.
	TypeUnreliable PacketType = 2
)

var (
	ErrTruncated     = errors.New("nudp: truncated packet")
	ErrTrailing      = errors.New("nudp: trailing bytes")
	ErrInvalidType   = errors.New("nudp: invalid packet type")
	ErrInvalidLength = errors.New("nudp: invalid length")
	ErrInvalidFlags  = errors.New("nudp: invalid flags")
	ErrChecksum      = errors.New("nudp: checksum mismatch")
	ErrInvalidPrefix = errors.New("nudp: invalid prefix")
)

// checksumTable is the reflected table generated from the static poly
// 0x4DB89129. It is intentionally not hash/crc32's IEEE/zlib table.
var checksumTable = func() [256]uint32 {
	var table [256]uint32
	for i := range table {
		c := uint32(i)
		for bit := 0; bit < 8; bit++ {
			if c&1 != 0 {
				c = (c >> 1) ^ checksumPolynomial
			} else {
				c >>= 1
			}
		}
		table[i] = c
	}
	return table
}()

// Checksum32 computes the custom reflected CRC-32: init and xorout are both
// 0xFFFFFFFF, with polynomial 0x4DB89129.
func Checksum32(data []byte) uint32 {
	crc := ^uint32(0)
	for _, b := range data {
		crc = checksumTable[byte(crc)^b] ^ (crc >> 8)
	}
	return ^crc
}

// EncodePayload applies the static byte codec to plain. Only the low 16 bits
// of state participate, and state is never updated.
func EncodePayload(state uint32, plain []byte) []byte {
	low := byte(uint16(state))
	rotation := uint((state >> 8) & 7)
	out := make([]byte, len(plain))
	for i, b := range plain {
		out[i] = bits.RotateLeft8(b^low, -int(rotation))
	}
	return out
}

// DecodePayload reverses EncodePayload. It returns a new slice.
func DecodePayload(state uint32, encoded []byte) []byte {
	low := byte(uint16(state))
	rotation := uint((state >> 8) & 7)
	out := make([]byte, len(encoded))
	for i, b := range encoded {
		out[i] = bits.RotateLeft8(b, int(rotation)) ^ low
	}
	return out
}

// ACK is a decoded type-0 subpacket. Bitmap is the decoded inner payload:
// u32 startSeq, u8 bitCount, then the bitmap bytes (MSB-first bits).
// The window layer owns bitmap construction/validation; this layer preserves
// its bytes and validates the encoded length.
type ACK struct {
	PeerIndex byte
	Bitmap    []byte
}

// EncodeACK encodes one type-0 subpacket. The checksum covers the 4-byte
// header and plaintext bitmap, then only the bitmap is codec-encoded.
func EncodeACK(state uint32, ack ACK) ([]byte, error) {
	length := len(ack.Bitmap)
	if length < 1 || length > MaxPayloadLength {
		return nil, fmt.Errorf("%w: ack bitmap length %d", ErrInvalidLength, length)
	}
	plain := make([]byte, 4+length)
	plain[0] = byte(TypeACK)
	plain[1] = ack.PeerIndex
	binary.LittleEndian.PutUint16(plain[2:4], uint16(length))
	copy(plain[4:], ack.Bitmap)

	wire := make([]byte, len(plain)+2)
	copy(wire[:4], plain[:4])
	copy(wire[4:4+length], EncodePayload(state, ack.Bitmap))
	binary.LittleEndian.PutUint16(wire[4+length:], uint16(Checksum32(plain)))
	return wire, nil
}

// DecodeACK validates and decodes one complete type-0 subpacket.
func DecodeACK(state uint32, wire []byte) (ACK, error) {
	if len(wire) < 4 {
		return ACK{}, fmt.Errorf("%w: ack header needs 4 bytes, got %d", ErrTruncated, len(wire))
	}
	if PacketType(wire[0]) != TypeACK {
		return ACK{}, fmt.Errorf("%w: got %d, want ACK", ErrInvalidType, wire[0])
	}
	length := int(binary.LittleEndian.Uint16(wire[2:4]))
	if length < 1 || length > MaxPayloadLength {
		return ACK{}, fmt.Errorf("%w: ack bitmap length %d", ErrInvalidLength, length)
	}
	want := 4 + length + 2
	if len(wire) < want {
		return ACK{}, fmt.Errorf("%w: ack needs %d bytes, got %d", ErrTruncated, want, len(wire))
	}
	if len(wire) > want {
		return ACK{}, fmt.Errorf("%w: ack has %d bytes, want %d", ErrTrailing, len(wire), want)
	}

	bitmap := DecodePayload(state, wire[4:4+length])
	plain := make([]byte, 4+length)
	copy(plain, wire[:4])
	copy(plain[4:], bitmap)
	got := binary.LittleEndian.Uint16(wire[4+length:])
	if wantCRC := uint16(Checksum32(plain)); got != wantCRC {
		return ACK{}, fmt.Errorf("%w: ack got 0x%04x, want 0x%04x", ErrChecksum, got, wantCRC)
	}
	return ACK{PeerIndex: wire[1], Bitmap: bitmap}, nil
}

// DataPacket is a decoded type-1 (Reliable) or type-2 (Unreliable) subpacket.
// Flag and Flag2 are meaningful only for Reliable. Flag2 is carried on wire
// only when Flag is nonzero.
type DataPacket struct {
	Type    PacketType
	FromID  byte
	Seq     uint32
	Flag    byte
	Flag2   byte
	Payload []byte
}

// EncodeData encodes one complete Reliable or Unreliable subpacket. The CRC
// covers the header and plaintext payload; only payload bytes are encoded.
func EncodeData(state uint32, p DataPacket) ([]byte, error) {
	length := len(p.Payload)
	if length < 1 || length > MaxPayloadLength {
		return nil, fmt.Errorf("%w: data payload length %d", ErrInvalidLength, length)
	}

	headerSize := 0
	switch p.Type {
	case TypeReliable:
		if p.Flag == 0 {
			if p.Flag2 != 0 {
				return nil, fmt.Errorf("%w: flag2 requires nonzero flag", ErrInvalidFlags)
			}
			headerSize = 9
		} else {
			headerSize = 10
		}
	case TypeUnreliable:
		if p.Flag != 0 || p.Flag2 != 0 {
			return nil, fmt.Errorf("%w: unreliable packet has no flags", ErrInvalidFlags)
		}
		headerSize = 8
	default:
		return nil, fmt.Errorf("%w: data packet type %d", ErrInvalidType, p.Type)
	}

	plain := make([]byte, headerSize+length)
	plain[0] = byte(p.Type)
	plain[1] = p.FromID
	binary.LittleEndian.PutUint32(plain[2:6], p.Seq)
	binary.LittleEndian.PutUint16(plain[6:8], uint16(length))
	if p.Type == TypeReliable {
		plain[8] = p.Flag
		if p.Flag != 0 {
			plain[9] = p.Flag2
		}
	}
	copy(plain[headerSize:], p.Payload)

	wire := make([]byte, len(plain)+4)
	copy(wire[:headerSize], plain[:headerSize])
	copy(wire[headerSize:headerSize+length], EncodePayload(state, p.Payload))
	binary.LittleEndian.PutUint32(wire[headerSize+length:], Checksum32(plain))
	return wire, nil
}

// DecodeData validates and decodes one complete Reliable or Unreliable
// subpacket. It returns a new payload slice.
func DecodeData(state uint32, wire []byte) (DataPacket, error) {
	if len(wire) < 8 {
		return DataPacket{}, fmt.Errorf("%w: data header needs at least 8 bytes, got %d", ErrTruncated, len(wire))
	}
	typ := PacketType(wire[0])
	if typ != TypeReliable && typ != TypeUnreliable {
		return DataPacket{}, fmt.Errorf("%w: data packet type %d", ErrInvalidType, wire[0])
	}
	headerSize := 8
	if typ == TypeReliable {
		headerSize = 9
		if len(wire) < headerSize {
			return DataPacket{}, fmt.Errorf("%w: reliable header needs 9 bytes, got %d", ErrTruncated, len(wire))
		}
		if wire[8] != 0 {
			headerSize = 10
			if len(wire) < headerSize {
				return DataPacket{}, fmt.Errorf("%w: flagged reliable header needs 10 bytes, got %d", ErrTruncated, len(wire))
			}
		}
	}

	length := int(binary.LittleEndian.Uint16(wire[6:8]))
	if length < 1 || length > MaxPayloadLength {
		return DataPacket{}, fmt.Errorf("%w: data payload length %d", ErrInvalidLength, length)
	}
	want := headerSize + length + 4
	if len(wire) < want {
		return DataPacket{}, fmt.Errorf("%w: data needs %d bytes, got %d", ErrTruncated, want, len(wire))
	}
	if len(wire) > want {
		return DataPacket{}, fmt.Errorf("%w: data has %d bytes, want %d", ErrTrailing, len(wire), want)
	}

	plain := make([]byte, headerSize+length)
	copy(plain[:headerSize], wire[:headerSize])
	copy(plain[headerSize:], DecodePayload(state, wire[headerSize:headerSize+length]))
	got := binary.LittleEndian.Uint32(wire[headerSize+length:])
	if wantCRC := Checksum32(plain); got != wantCRC {
		return DataPacket{}, fmt.Errorf("%w: data got 0x%08x, want 0x%08x", ErrChecksum, got, wantCRC)
	}

	p := DataPacket{
		Type:    typ,
		FromID:  wire[1],
		Seq:     binary.LittleEndian.Uint32(wire[2:6]),
		Payload: append([]byte(nil), plain[headerSize:]...),
	}
	if typ == TypeReliable {
		p.Flag = wire[8]
		if p.Flag != 0 {
			p.Flag2 = wire[9]
		}
	}
	return p, nil
}

// Prefix is the optional 21-byte UDP outer prefix. Cookie is copied verbatim
// from offset 4. PeerState is the 8-byte value at offset 12; its low 32 bits
// are also the payload codec state. Callers must source both from the live
// peer/session; this package never invents runtime values.
type Prefix struct {
	Cookie    [8]byte
	PeerState uint64
}

// WrapPrefix places Prefix before one or more already encoded subpackets.
// Whether a datagram needs this prefix is decided by the peer/transport layer.
func WrapPrefix(prefix Prefix, body []byte) ([]byte, error) {
	if len(body) < 1 {
		return nil, fmt.Errorf("%w: prefix body is empty", ErrInvalidLength)
	}
	total := PrefixSize + len(body)
	if total > maxUint16 {
		return nil, fmt.Errorf("%w: prefixed datagram length %d exceeds u16", ErrInvalidLength, total)
	}
	out := make([]byte, total)
	binary.LittleEndian.PutUint16(out[0:2], 1)
	binary.LittleEndian.PutUint16(out[2:4], uint16(total))
	copy(out[4:12], prefix.Cookie[:])
	binary.LittleEndian.PutUint64(out[12:20], prefix.PeerState)
	copy(out[PrefixSize:], body)
	return out, nil
}

// UnwrapPrefix validates the outer prefix and returns its fields plus a copy
// of the remaining subpacket bytes. It does not decode those subpackets.
func UnwrapPrefix(datagram []byte) (Prefix, []byte, error) {
	if len(datagram) < PrefixSize {
		return Prefix{}, nil, fmt.Errorf("%w: prefix needs %d bytes, got %d", ErrTruncated, PrefixSize, len(datagram))
	}
	if binary.LittleEndian.Uint16(datagram[0:2]) != 1 {
		return Prefix{}, nil, fmt.Errorf("%w: leading word is not 1", ErrInvalidPrefix)
	}
	declared := int(binary.LittleEndian.Uint16(datagram[2:4]))
	if declared != len(datagram) {
		return Prefix{}, nil, fmt.Errorf("%w: prefix declares %d bytes, got %d", ErrInvalidLength, declared, len(datagram))
	}
	if datagram[20] != 0 {
		return Prefix{}, nil, fmt.Errorf("%w: reserved byte is 0x%02x", ErrInvalidPrefix, datagram[20])
	}
	if len(datagram) == PrefixSize {
		return Prefix{}, nil, fmt.Errorf("%w: prefix body is empty", ErrInvalidLength)
	}
	var prefix Prefix
	copy(prefix.Cookie[:], datagram[4:12])
	prefix.PeerState = binary.LittleEndian.Uint64(datagram[12:20])
	body := append([]byte(nil), datagram[PrefixSize:]...)
	return prefix, body, nil
}
