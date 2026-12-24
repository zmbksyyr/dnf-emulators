// [115US-NEW:raid-delezie] 二开新增（上游基线无此文件）
package protocol

import (
	"dfolan/internal/wiretext"
	"encoding/binary"
	"testing"
)

// These are synthetic bodies with the confirmed native sender layout, not
// captured Delezie combat vectors. Other option bytes must not select mode.
func TestDelezieCreateDifficultyUsesFifthOption(t *testing.T) {
	for _, difficulty := range []byte{0, 1, 2, 3} {
		body := []byte{14}
		body = addName(body, "test")
		body = append(body, 3, 2, 1, 7, difficulty, 0)
		body = add32(body, 43210)
		request, err := DecodeRaidCreateRequest(body)
		if err != nil {
			t.Fatal(err)
		}
		got, err := request.DelezieMode115()
		if err != nil || got != difficulty || request.Limit != 43210 {
			t.Fatalf("mode/limit shifted: %+v; mode=%d err=%v", request, got, err)
		}
	}
	for _, request := range []RaidCreateRequest{
		{Kind: 8}, {Kind: 13}, {Kind: 14, Options: [6]byte{0, 0, 0, 0, 4}},
		{Kind: 14, Options: [6]byte{0, 0, 0, 0, 255}},
	} {
		if _, err := request.DelezieMode115(); err == nil {
			t.Fatalf("unsupported kind/difficulty accepted: %+v", request)
		}
	}
}

// Use the mainline header confirmed by the 20261005 N578 capture in
// TestRaidEntrance115OfficialNormalHeader. The imported reference-server
// test mistook ActiveStartedAt for a leader ID and used a shorter header.
// This checks shared serialization, not a live Delezie combat acceptance.
func TestDelezieRecruitmentDifficultyPreservesConfirmedMainlineHeader(t *testing.T) {
	for difficulty := byte(0); difficulty < 4; difficulty++ {
		// Supply the formation limit required by the mainline recruitment
		// contract, so this test reaches the difficulty consumer it checks.
		recruitment := RaidRecruitment{ID: 7, Create: RaidCreateRequest{Kind: 14, Title: "中文队伍", Options: [6]byte{1, 2, 3, 7, difficulty, 5}, Limit: 43210}, Leader: 9, LeaderName: "test", MemberCount: 1, MemberMax: 12, ActiveStartedAt: 123456, LeaderFame: 55936}
		owned, err := RaidOwnedDetails(recruitment)
		if err != nil {
			t.Fatal(err)
		}
		listed, err := RaidRecruitmentList([]RaidRecruitment{recruitment})
		if err != nil {
			t.Fatal(err)
		}
		full, err := RaidFullInfoSuccess(recruitment)
		if err != nil {
			t.Fatal(err)
		}
		for _, snapshot := range []struct {
			name   string
			body   []byte
			prefix int
		}{
			{"owned", owned, 8}, {"list", listed, 4}, {"full", full, 6},
		} {
			at := snapshot.prefix
			take := func(n int) []byte {
				t.Helper()
				if n < 0 || at+n > len(snapshot.body) {
					t.Fatalf("%s native reader overrun at %d", snapshot.name, at)
				}
				out := snapshot.body[at : at+n]
				at += n
				return out
			}
			if binary.LittleEndian.Uint32(take(4)) != recruitment.ID {
				t.Fatal("record ID shifted")
			}
			titleBytes := int(binary.LittleEndian.Uint32(take(4)))
			// 线路上的队名是客户端全局码页（现网 GBK）的字节，内部字符串才是
			// UTF-8；按客户端 readString 的口径还原后再比对，才能既钉住偏移
			// 又钉住码页。
			titleGot, titleErr := wiretext.Decode(take(titleBytes))
			if titleErr != nil {
				t.Fatalf("%s title is not native wire text: %v", snapshot.name, titleErr)
			}
			if titleGot != recruitment.Create.Title {
				t.Fatal("title shifted")
			}
			if take(3)[0] != 14 {
				t.Fatal("kind shifted")
			} // outer+28,+2C,+34
			if binary.LittleEndian.Uint32(take(4)) != recruitment.ActiveStartedAt {
				t.Fatal("start time shifted")
			}
			take(7) // reserved, options 0..2, two reserved bytes, option 3
			if got := take(1)[0]; got != difficulty {
				t.Fatalf("%s difficulty %d serialized as %d", snapshot.name, difficulty, got)
			}
			if take(1)[0] != recruitment.Create.Options[5] {
				t.Fatal("difficulty shifted the last option")
			}
			if binary.LittleEndian.Uint32(take(4)) != recruitment.LeaderFame {
				t.Fatal("difficulty shifted fame or replaced it with the requested limit")
			}
			take(1) // reserved, confirmed by the official header
			if binary.LittleEndian.Uint32(take(4)) != recruitment.MemberMax {
				t.Fatal("source formation limit shifted")
			}
			take(4) // reserved before the native member record
			if binary.LittleEndian.Uint16(take(2)) != recruitment.Leader {
				t.Fatal("leader shifted")
			}
		}
	}
}
