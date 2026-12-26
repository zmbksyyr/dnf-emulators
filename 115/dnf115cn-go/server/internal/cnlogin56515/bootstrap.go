package cnlogin56515

import (
	"crypto/rand"
	"encoding/binary"
	"fmt"
	"io"
)

const (
	// MaterialBytes is the official fresh-bootstrap key material length sent
	// in protobuf field 26 by the CN 56.5.15.0 server.
	MaterialBytes = 1024
	// SessionKeyBytes is the prefix consumed by the client's 14-slot manager.
	SessionKeyBytes   = 334
	MaxBootstrapLabel = 128
)

func appendVarint(dst []byte, v uint64) []byte {
	for v >= 0x80 {
		dst = append(dst, byte(v)|0x80)
		v >>= 7
	}
	return append(dst, byte(v))
}

// BuildBootstrap constructs the server-first official-format NOTI1 (kind 0,
// id 1) frame from exactly 1024 bytes of fresh key material. The payload is
// uncompressed: inverse special byte transform only, as in the official
// bootstrap codec. It returns the complete wire frame and a private copy of
// the first 334 material bytes, which are the client's 14-slot session keys.
func BuildBootstrap(material []byte, label []byte) (wire []byte, sessionKeys []byte, err error) {
	if len(material) != MaterialBytes {
		return nil, nil, fmt.Errorf("bootstrap material: got %d bytes, want %d", len(material), MaterialBytes)
	}
	if len(label) > MaxBootstrapLabel {
		return nil, nil, fmt.Errorf("bootstrap label too long: %d", len(label))
	}
	// protobuf: tag16 varint status=1; tag26 bytes 1024-byte material;
	// optional tag34 bytes label.
	message := []byte{0x10, 0x01, 0x1a}
	message = appendVarint(message, uint64(len(material)))
	message = append(message, material...)
	if len(label) > 0 {
		message = append(message, 0x22)
		message = appendVarint(message, uint64(len(label)))
		message = append(message, label...)
	}
	plain := make([]byte, 4, 4+len(message))
	binary.LittleEndian.PutUint32(plain, uint32(len(message)))
	plain = append(plain, message...)

	// Client receiver computes ROL8(byte, 6) XOR 0xB5. The server therefore
	// sends the inverse: ROR6(plain XOR 0xB5), equivalently ROL2.
	wirePayload := make([]byte, len(plain))
	for i, x := range plain {
		v := x ^ 0xb5
		wirePayload[i] = (v >> 6) | (v << 2)
	}
	raw, err := ServerFrame(0, 1, wirePayload)
	if err != nil {
		return nil, nil, err
	}
	keys := append([]byte(nil), material[:SessionKeyBytes]...)
	return raw, keys, nil
}

// GenerateBootstrap draws fresh material from crypto/rand and builds the
// server-first frame. No fixed keys or historical capture are embedded.
func GenerateBootstrap(label []byte) (wire []byte, sessionKeys []byte, err error) {
	material := make([]byte, MaterialBytes)
	if _, err := io.ReadFull(rand.Reader, material); err != nil {
		return nil, nil, fmt.Errorf("random bootstrap material: %w", err)
	}
	return BuildBootstrap(material, label)
}
