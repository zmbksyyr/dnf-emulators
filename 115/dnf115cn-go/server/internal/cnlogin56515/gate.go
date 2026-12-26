package cnlogin56515

import (
	"bytes"
	"encoding/binary"
	"errors"
	"fmt"
)

const (
	CommandGate2496 = 2496
	CommandGate1554 = 1554
	CommandLogin1   = 1

	gate2459MaxString = 1023
	loginMaxPayload   = 16 * 1024
	loginOpaqueBytes  = 0x480
	maxAddressRows    = 32
)

var ErrDecode = errors.New("invalid CN 56.5.15.0 login payload")

// Gate2496Request is the seven-length-string first login gate (also called
// Gate2459Request in the official codec). Fields are redacted from default
// formatting.
type Gate2496Request struct {
	Fields       [7][]byte
	OpaqueScalar uint64
	Flags        [2]byte
}

func (Gate2496Request) String() string { return "CN CMD2496 gate [redacted]" }

// Gate1554Request is the second gate. The official server policy requires
// flag=0, capacity=64/e.g. 32 accepted by decoder, and environment 9 or 11.
type Gate1554Request struct {
	Account     []byte
	Flag        byte
	Capacity    byte
	Environment byte
}

func (Gate1554Request) String() string { return "CN CMD1554 gate [redacted]" }

type payloadReader struct {
	p   []byte
	off int
	err error
}

func newPayloadReader(p []byte) *payloadReader {
	r := &payloadReader{p: p}
	if len(p) > loginMaxPayload {
		r.err = fmt.Errorf("%w: payload exceeds %d bytes", ErrDecode, loginMaxPayload)
	}
	return r
}

func (r *payloadReader) take(n int, field string) []byte {
	if r.err != nil {
		return nil
	}
	if n < 0 || n > len(r.p)-r.off {
		r.err = fmt.Errorf("%w: truncated %s at byte %d", ErrDecode, field, r.off)
		return nil
	}
	v := r.p[r.off : r.off+n]
	r.off += n
	return v
}

func (r *payloadReader) u8(field string) byte {
	v := r.take(1, field)
	if v == nil {
		return 0
	}
	return v[0]
}

func (r *payloadReader) u16(field string) uint16 {
	v := r.take(2, field)
	if v == nil {
		return 0
	}
	return binary.LittleEndian.Uint16(v)
}

func (r *payloadReader) u32(field string) uint32 {
	v := r.take(4, field)
	if v == nil {
		return 0
	}
	return binary.LittleEndian.Uint32(v)
}

func (r *payloadReader) counted(field string, limit uint32, cstring bool) []byte {
	n := r.u32(field + " length")
	if r.err != nil {
		return nil
	}
	if n > limit {
		r.err = fmt.Errorf("%w: %s length %d exceeds %d", ErrDecode, field, n, limit)
		return nil
	}
	v := r.take(int(n), field)
	if cstring && bytes.IndexByte(v, 0) >= 0 && r.err == nil {
		r.err = fmt.Errorf("%w: %s contains embedded NUL", ErrDecode, field)
		return nil
	}
	return append([]byte(nil), v...)
}

func (r *payloadReader) finish(alignment int) error {
	if r.err != nil {
		return r.err
	}
	padding := (alignment - r.off%alignment) % alignment
	if len(r.p)%alignment != 0 || len(r.p)-r.off != padding {
		return fmt.Errorf("%w: incorrect alignment or trailing size", ErrDecode)
	}
	for _, b := range r.p[r.off:] {
		if b != 0 {
			return fmt.Errorf("%w: nonzero padding", ErrDecode)
		}
	}
	return nil
}

// DecodeGate2496 decodes the first gate. Field meanings are intentionally not
// guessed; the official codec documents them as unmapped native strings.
func DecodeGate2496(p []byte) (Gate2496Request, error) {
	var v Gate2496Request
	r := newPayloadReader(p)
	for i := 0; i < 3; i++ {
		v.Fields[i] = r.counted("gate string", gate2459MaxString, true)
	}
	if b := r.take(8, "opaque scalar"); b != nil {
		v.OpaqueScalar = binary.LittleEndian.Uint64(b)
	}
	for i := 3; i < 5; i++ {
		v.Fields[i] = r.counted("gate string", gate2459MaxString, true)
	}
	v.Flags[0] = r.u8("gate flag0")
	v.Flags[1] = r.u8("gate flag1")
	for i := 5; i < 7; i++ {
		v.Fields[i] = r.counted("gate string", gate2459MaxString, true)
	}
	if err := r.finish(16); err != nil {
		return Gate2496Request{}, err
	}
	return v, nil
}

// DecodeGate1554 decodes the second gate conservatively.
func DecodeGate1554(p []byte) (Gate1554Request, error) {
	var v Gate1554Request
	r := newPayloadReader(p)
	v.Account = r.counted("account", gate2459MaxString, true)
	v.Flag = r.u8("account flag")
	v.Capacity = r.u8("capacity")
	v.Environment = r.u8("environment")
	if err := r.finish(16); err != nil {
		return Gate1554Request{}, err
	}
	if (v.Capacity != 32 && v.Capacity != 64) || (v.Environment != 9 && v.Environment != 11) {
		return Gate1554Request{}, fmt.Errorf("%w: unsupported capacity/environment", ErrDecode)
	}
	return v, nil
}

// EncodeGateReply builds a canonical reply for the official login gates.
// Accepted payload is {1}; rejection is {0, little-endian error code}.
// Slot encryption zero-pads the short plaintext to the cipher block size.
func EncodeGateReply(keys []byte, command uint16, accepted bool, errorCode uint16) ([]byte, error) {
	if command != CommandGate2496 && command != 2459 && command != CommandGate1554 {
		return nil, fmt.Errorf("unsupported gate command %d", command)
	}
	var payload []byte
	if accepted {
		if errorCode != 0 {
			return nil, errors.New("accepted gate cannot carry an error code")
		}
		payload = []byte{1}
	} else {
		if errorCode == 0 {
			return nil, errors.New("rejected gate requires a nonzero error code")
		}
		payload = binary.LittleEndian.AppendUint16([]byte{0}, errorCode)
	}
	return SealServer(keys, 1, command, payload)
}
