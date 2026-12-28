package protocol

import (
	"bytes"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"os"
	"testing"
)

// Historical native logical payloads, sanitized to opcode/direction/body only.
// Source: 20261002-211855 capture in DFO-115US-抓包协议完全解析.zip.
// These assert compatibility, not a new live acceptance of the gateway.
func TestMainMissionNativeVectors(t *testing.T) {
	b, err := os.ReadFile("testdata/main_mission_native.json")
	if err != nil {
		t.Fatal(err)
	}
	var rows []struct {
		Op        uint16 `json:"op"`
		Direction string `json:"direction"`
		Body      string `json:"body"`
	}
	if err = json.Unmarshal(b, &rows); err != nil {
		t.Fatal(err)
	}
	counts := map[uint16]int{}
	var claims int
	for _, row := range rows {
		p, err := hex.DecodeString(row.Body)
		if err != nil {
			t.Fatal(err)
		}
		counts[row.Op]++
		switch row.Op {
		case MainMissionDailyNotice:
			info, err := DecodeMainMissionDaily(p)
			if err != nil {
				t.Fatal(err)
			}
			if !bytes.Equal(info.Payload(), p) {
				t.Fatal("native daily bytes changed")
			}
			if info.Slots[0].ID != 175 || info.Slots[1].ID != 500 || info.Slots[2].ID != 1400 || info.Slots[3].ID != 4001 {
				t.Fatal("daily ID offsets changed")
			}
			if _, err = DecodeMainMissionDaily(p[:len(p)-1]); err == nil {
				t.Fatal("short daily accepted")
			}
			padded, err := DecodeMainMissionDaily(append(append([]byte(nil), p...), 0x5a, 0xa5))
			if err != nil || !bytes.Equal(padded.Payload(), p) {
				t.Fatal("transport tail leaked into daily output")
			}
		case MainMissionWeeklyNotice:
			info, err := DecodeMainMissionWeekly(p)
			if err != nil {
				t.Fatal(err)
			}
			if !bytes.Equal(info.Payload(), p) {
				t.Fatal("native weekly bytes changed")
			}
			if info.Slots[0].ID != 0 || info.Slots[1].ID != 10 || info.Slots[2].ID != 21 || info.Slots[3].ID != 30 {
				t.Fatal("weekly ID offsets changed")
			}
			if _, err = DecodeMainMissionWeekly(p[:len(p)-1]); err == nil {
				t.Fatal("short weekly accepted")
			}
		case MainMissionCommand:
			if row.Direction == "c2s" {
				r, err := DecodeMainMissionRequest(p)
				if err != nil {
					t.Fatal(err)
				}
				if r.Action != 1 && r.Action != 2 || r.Index < 0 || r.Index > 1 {
					t.Fatalf("native claim fields: %+v", r)
				}
				for _, v := range r.Arguments {
					if v != -1 {
						t.Fatal("native claim arguments")
					}
				}
				claims++
				if _, err = DecodeMainMissionRequest(p[:36]); err == nil {
					t.Fatal("short request accepted")
				}
				for i := 0; i < 13; i++ {
					p[i] = 0xa5
				}
				other, err := DecodeMainMissionRequest(p)
				if err != nil || other != r {
					t.Fatal("opaque prefix interpreted as identity")
				}
			} else {
				if len(p) != 13 || p[0] != 1 || !bytes.Equal(p, MainMissionReply(binary.LittleEndian.Uint32(p[1:5]), 0, 0)) {
					t.Fatal("native ACK offsets changed")
				}
			}
		default:
			t.Fatalf("unexpected fixture opcode %d", row.Op)
		}
	}
	if counts[2164] != 51 || counts[2165] != 52 || counts[1982] != 6 || claims != 3 {
		t.Fatalf("native corpus lost cases: %v, claims=%d", counts, claims)
	}
}
