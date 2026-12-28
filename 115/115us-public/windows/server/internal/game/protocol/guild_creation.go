package protocol

import (
	"bytes"
	"encoding/binary"
	"fmt"

	"dfolan/internal/wiretext"
)

// These helpers operate on the decoded command body / notification payload.
// They do not add an ACK envelope, transport encryption or a character encoding.
// Native strings use a runtime codepage: callers must supply verified encoded
// bytes and keep the decoded Unicode name separately for database identity.
// Evidence: analysis/tasks/guild-create-button-20261022.md, client SHA256 1ea08a76...

func readGuildString(p []byte) ([]byte, []byte, error) {
	if len(p) < 4 {
		return nil, nil, fmt.Errorf("guild string: missing length")
	}
	n := uint64(binary.LittleEndian.Uint32(p))
	if n > uint64(len(p)-4) {
		return nil, nil, fmt.Errorf("guild string: truncated payload")
	}
	v := p[4 : 4+int(n)]
	if bytes.IndexByte(v, 0) >= 0 {
		return nil, nil, fmt.Errorf("guild string: embedded NUL")
	}
	return bytes.Clone(v), p[4+int(n):], nil
}

// DecodeGuildTextBody reads CMD156 (name) / CMD731 (introduction), both written
// with native 0x146d76080: LE32 byte length followed by converted bytes.
func DecodeGuildTextBody(p []byte) ([]byte, error) {
	v, tail, err := readGuildString(p)
	if err != nil {
		return nil, err
	}
	if len(tail) != 0 {
		return nil, fmt.Errorf("guild string: trailing bytes")
	}
	return v, nil
}

// DecodeGuildNameCheckRequest reads CMD156's decrypted, still-padded payload.
// The 2026-10-22 23:44:44 cloud capture for "cese" is
// 04000000636573650000000000000000. The native string body is 8 bytes;
// cipher slot 156%14=2 uses the existing wire layer's 16-byte zero alignment.
// Keep this separate from DecodeGuildTextBody: arbitrary trailing bytes in an
// already-unpadded body are still invalid. Text encoding is not inferred here.
func DecodeGuildNameCheckRequest(p []byte) ([]byte, error) {
	if len(p) == 0 || len(p)%16 != 0 {
		return nil, fmt.Errorf("guild name check: invalid padded payload size")
	}
	name, tail, err := readGuildString(p)
	if err != nil {
		return nil, err
	}
	if err := padding(tail, 16); err != nil {
		return nil, fmt.Errorf("guild name check: %w", err)
	}
	return name, nil
}

// GuildApproverBody is CMD733 at 0x1468c9950. Selector is the native server
// selection, not a character slot or account ID; resolving it needs server data.
type GuildApproverBody struct {
	Selector    byte
	EncodedName []byte
}

func DecodeGuildApproverBody(p []byte) (GuildApproverBody, error) {
	var out GuildApproverBody
	if len(p) < 1 || p[0] < 1 || p[0] > 19 {
		return out, fmt.Errorf("guild approver: invalid selector")
	}
	name, err := DecodeGuildTextBody(p[1:])
	if err != nil {
		return out, err
	}
	if len(name) == 0 {
		return out, fmt.Errorf("guild approver: empty name")
	}
	return GuildApproverBody{Selector: p[0], EncodedName: name}, nil
}

// DecodeGuildApprovalBody is CMD734 at 0x1468c9240 and 0x1468c8350.
// There is NO request token in this body. Associate it with the one pending
// dialog on the authenticated connection before calling the domain operation.
func DecodeGuildApprovalBody(p []byte) (bool, error) {
	if len(p) != 1 || p[0] > 1 {
		return false, fmt.Errorf("guild approval: expected one accept/reject byte")
	}
	return p[0] == 1, nil
}

// DecodeGuildCreateBody is CMD68 at 0x1468c8a7c: raw LE32 value 1. The name
// belongs to the checked and approved window state; it is not present here.
func DecodeGuildCreateBody(p []byte) error {
	if len(p) != 4 || binary.LittleEndian.Uint32(p) != 1 {
		return fmt.Errorf("guild create: expected LE32 1")
	}
	return nil
}

// GuildApprovalResultPayload is NOTI673 at 0x14530ef70. Values are native
// branches, not the database request state values.
func GuildApprovalResultPayload(status byte) ([]byte, error) {
	switch status {
	case 0, 1, 8, 45:
		return []byte{status}, nil
	default:
		return nil, fmt.Errorf("guild approval result: unverified status %d", status)
	}
}

// GuildApprovalCancelledPayload is NOTI674 at 0x1452fea60 (no body reads).
func GuildApprovalCancelledPayload() []byte { return []byte{} }

// GuildCreatedPayload is NOTI71 at 0x145307b90 and its split continuation
// 0x145307c4d: LE32 guild ID, then the native length-prefixed display string.
// This is not NOTI70 and cannot replace the full guild information packet.
func GuildCreatedPayload(id uint32, encodedName []byte) ([]byte, error) {
	if id == 0 || len(encodedName) == 0 || uint64(len(encodedName)) > uint64(^uint32(0)) || bytes.IndexByte(encodedName, 0) >= 0 {
		return nil, fmt.Errorf("guild created: invalid id or name")
	}
	p := make([]byte, 8+len(encodedName))
	binary.LittleEndian.PutUint32(p, id)
	binary.LittleEndian.PutUint32(p[4:], uint32(len(encodedName)))
	copy(p[8:], encodedName)
	return p, nil
}

// The CMD156 response is the generic ACK body shape already used by
// characters.go (Refusal/CreateSuccess): one result byte then an LE16 reason.
// Native callback 0x14526e000 (registered 0x1452a2480, ID 156) reads them as:
//   - result byte != 0: DSTR6715 "This guild name can be used." plus the
//     checked-name flag byte at 0x14e6846ec := 1, which the creation window and
//     the 认证邀请 button both require.
//   - result byte == 0: the reason selects DSTR6718 (106), DSTR6709 (107),
//     DSTR6710 (108) or, for any other value, DSTR832 "An error occurred", and
//     clears the checked-name flag.
const (
	GuildNameReasonFormat     uint16 = 106
	GuildNameReasonTaken      uint16 = 107
	GuildNameReasonRestricted uint16 = 108
	GuildNameReasonInternal   uint16 = 0
)

func GuildNameAvailableResponse() []byte { return add16([]byte{1}, 0) }

func GuildNameRefusal(reason uint16) []byte { return add16([]byte{0}, reason) }

// GuildNameFromWire converts the CMD156 name bytes to the Unicode text stored
// and matched by the database. The wire encoding is the client's global text
// codepage — GBK while the host page is 936, UTF-8 once B-1 pins it — verified
// by the accepted-then-rendered roundtrip the same way social settings check it;
// aliases are refused so one byte sequence can never map to two guild names.
func GuildNameFromWire(raw []byte) (string, error) {
	return wiretext.Decode(raw)
}

// GuildWireText is the outbound direction of GuildNameFromWire, for the
// length-prefixed display strings in NOTI71 and the approval windows.
func GuildWireText(name string) ([]byte, error) {
	return wiretext.Encode(name)
}
