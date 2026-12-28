package protocol

import (
	"bytes"
	"encoding/hex"
	"strings"
	"testing"
)

// The 攻坚队 name and the leader name are length-prefixed readString fields, so
// they follow the client's global wire-text codepage: CP936 unless
// DFO_WIRE_TEXT_UTF8=1 pins it to UTF-8. A Chinese team name therefore arrives
// as GBK bytes, which are not valid UTF-8; reading them as UTF-8 refused the
// whole create request and the generic refusal is silent in the raid UI.

// gbkTeamName and utf8TeamName are the two wire forms of the same internal text.
const (
	gbkTeamName   = "ceedc9f1bfaabbc4b6d3" // 雾神开荒队, 10 CP936 bytes
	utf8TeamName  = "e99bbee7a59ee5bc80e88d92e9989f"
	decodedName   = "雾神开荒队"
	gbkLeaderName = "ceedc9f1" // 雾神
)

func createBodyWithTitle(t *testing.T, titleHex string) []byte {
	t.Helper()
	title, err := hex.DecodeString(titleHex)
	if err != nil {
		t.Fatal(err)
	}
	// Live CMD656 layout: kind, u32 title length, title, Options[6], u32 limit,
	// zero padding to the 32-byte aligned form the cipher produces.
	body := add32([]byte{11}, uint32(len(title)))
	body = append(body, title...)
	body = append(body, 0, 1, 0, 7, 1, 0)
	body = add32(body, 0)
	for len(body) < 32 {
		body = append(body, 0)
	}
	return body
}

func TestRaidCreateRequestDecodesChineseTeamName(t *testing.T) {
	t.Setenv("DFO_WIRE_TEXT_UTF8", "")
	for _, tc := range []struct{ wire, want string }{{gbkTeamName, decodedName}, {"6a69616e", "jian"}} {
		req, err := DecodeRaidCreateRequest(createBodyWithTitle(t, tc.wire))
		if err != nil {
			t.Fatalf("wire %s refused: %v", tc.wire, err)
		}
		if req.Title != tc.want {
			t.Fatalf("wire %s decoded as %q, want %q", tc.wire, req.Title, tc.want)
		}
	}
	// The create body must still echo the exact bytes the client wrote, so a
	// team name never changes on the round trip through the raid list.
	owned, err := RaidOwnedDetails(liveShapedRecruitment(t, decodedName, "雾神"))
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Contains(owned, mustHex(t, gbkTeamName)) || !bytes.Contains(owned, mustHex(t, gbkLeaderName)) {
		t.Fatalf("owned N578 lost the CP936 team/leader names:\n%x", owned)
	}
	if bytes.Contains(owned, mustHex(t, utf8TeamName)) {
		t.Fatal("owned N578 shipped UTF-8 where the client reads CP936")
	}
}

func TestRaidCreateRequestFollowsWireTextSwitch(t *testing.T) {
	t.Setenv("DFO_WIRE_TEXT_UTF8", "1")
	req, err := DecodeRaidCreateRequest(createBodyWithTitle(t, utf8TeamName))
	if err != nil || req.Title != decodedName {
		t.Fatalf("utf-8 wire decode: %+v %v", req, err)
	}
	owned, err := RaidOwnedDetails(liveShapedRecruitment(t, decodedName, "雾神"))
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Contains(owned, mustHex(t, utf8TeamName)) {
		t.Fatalf("pinned UTF-8 wire lost the team name:\n%x", owned)
	}
	// GBK bytes are not valid UTF-8, so the pinned side must refuse rather than
	// store a replacement character the raid UI would show as 乱码.
	if _, err := DecodeRaidCreateRequest(createBodyWithTitle(t, gbkTeamName)); err == nil {
		t.Fatal("utf-8 wire accepted CP936 bytes")
	}
}

func TestRaidRecordRefusesUnencodableTeamName(t *testing.T) {
	t.Setenv("DFO_WIRE_TEXT_UTF8", "")
	for _, pack := range []func(RaidRecruitment) ([]byte, error){
		RaidOwnedDetails, RaidFullInfoSuccess, RaidMemberInfoSuccess, RaidAssignmentUpdate,
	} {
		row := liveShapedRecruitment(t, decodedName, "雾神")
		row.LeaderName = "雾神🙂"
		if _, err := pack(row); err == nil || !strings.Contains(err.Error(), "wire text") {
			t.Fatalf("name the client codepage cannot represent was packed: %v", err)
		}
	}
}

func liveShapedRecruitment(t *testing.T, team, leader string) RaidRecruitment {
	t.Helper()
	id, err := RaidTeamID(1, 93, 1)
	if err != nil {
		t.Fatal(err)
	}
	return RaidRecruitment{
		ID: id,
		Create: RaidCreateRequest{
			Kind:    11,
			Title:   team,
			Options: [6]byte{0, 1, 0, 7, 1, 0},
		},
		Leader: 26, LeaderName: leader, LeaderProfession: 1, LeaderAdvancement: 5,
		LeaderLevel: 115, MemberCount: 1, MemberPosition: 0, MemberArea: 2, MemberMax: 12,
		LeaderFame: 91046,
	}
}
