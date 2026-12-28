// [115US-NEW:town-party] 二开新增（上游基线无此文件）
package protocol

import (
	"encoding/binary"
	"fmt"
)

// Real-player party invite popup notices (CMD10 -> NOTI7 subcode0 -> CMD11).
// Byte layout evidence: docs/protocol/party-invite-popup-forensics-20261026.md.
// The client parser (IDA sub_14530F540) and both official captures in the
// reference sources agree on the field map asserted by the tests here.

const (
	// PartyInvitePopupNoticeSize is the 56-byte NOTI7 invite form.
	PartyInvitePopupNoticeSize = 56
	// partyInviteRequestSize is the fixed CMD10 invite body length.
	partyInviteRequestSize = 16
)

// DecodePartyInviteResponse115 parses the CMD11 body [u16 actor, u8 action,
// u8 flag]. The popup accept button emits action 10 (IDA sub_1469ACC30), the
// decline button emits action 0/flag 0, and the native auto-accept path emits
// action 0/flag 1; the client-side busy decline is action 12.
func DecodePartyInviteResponse115(p []byte) (actor uint16, action byte, flag byte, err error) {
	if len(p) < 4 {
		return 0, 0, 0, fmt.Errorf("short peer response: %d bytes", len(p))
	}
	actor = binary.LittleEndian.Uint16(p)
	if actor == 0 || actor == 0xffff {
		return 0, 0, 0, fmt.Errorf("invalid peer response actor %d", actor)
	}
	return actor, p[2], p[3], nil
}

// PartyInvitePopupNotice115 builds the 56-byte NOTI7 whose subcode 0 makes the
// invitee's client open the widget-1105 invite popup instead of answering
// directly. request is the inviter's verbatim 16-byte CMD10 body and self is
// the inviter actor; both 7-byte prefixes (u16 actor, u8 subcode, u32 param)
// carry the inviter, and body+40 carries the inviter role id the request
// reported at its own offset 7.
//
// Body+14, body+20, body+24 and the trailer at body+48 stay zero: the official
// samples put non-zero constants there (0e004c3f / 0x82a / 420 / a 4-byte
// stamp) whose source is not established, so they are not faked - see the
// forensics doc section 5. Body+36 must stay zero as well: a non-zero value
// there is the auto-accept key the invitee matches against its local pending
// request vector (sub_145F143A0), and a match is exactly what suppresses the
// popup.
func PartyInvitePopupNotice115(request []byte, self uint16) ([]byte, error) {
	if len(request) < partyInviteRequestSize {
		return nil, fmt.Errorf("short peer request: %d bytes", len(request))
	}
	if self == 0 || self == 0xffff {
		return nil, fmt.Errorf("invalid inviter actor %d", self)
	}
	p := make([]byte, PartyInvitePopupNoticeSize)
	copy(p[:7], request[:7])
	binary.LittleEndian.PutUint16(p, self)
	copy(p[7:14], p[:7])
	copy(p[40:44], request[7:11])
	return p, nil
}
