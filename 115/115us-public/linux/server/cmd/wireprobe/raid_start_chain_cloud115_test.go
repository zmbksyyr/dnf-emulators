package main

import (
	"dfolan/internal/game/protocol"
	"dfolan/internal/legion"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"os"
	"path/filepath"
	"testing"
)

// The 2026-11-03 cloud batch is the first corpus that contains a completed
// Bakal run plus every real raid-start attempt of the four unimplemented raids
// (channels 93 雾神, 98/107 人造神纳波尔, 111 雾岚, 112/120 狄瑞吉). It settles
// two questions that the static disassembly could not: 开战 is CMD2089, not
// CMD658 (658 appears in zero of the 65 sessions), and the frame sequence a
// successful run actually emits.

type liveRaidCorpus115 struct {
	Source string          `json:"source"`
	Frames []liveRaidFrame `json:"frames"`
}

type chainStep115 struct {
	Order   int    `json:"order"`
	Kind    string `json:"kind"`
	Command string `json:"command"`
	Repeats int    `json:"repeats"`
	BodyHex string `json:"bodyHex"`
	Bytes   int    `json:"bytes"`
}

func loadLiveCorpus1103(t *testing.T) liveRaidCorpus115 {
	t.Helper()
	raw, err := os.ReadFile(filepath.Join("testdata", "raid-envelope-live-cloud-20261103.json"))
	if err != nil {
		t.Fatal(err)
	}
	var corpus liveRaidCorpus115
	if err = json.Unmarshal(raw, &corpus); err != nil {
		t.Fatal(err)
	}
	if len(corpus.Frames) == 0 {
		t.Fatal("empty 20261103 corpus")
	}
	return corpus
}

func loadBakalChain1103(t *testing.T) []chainStep115 {
	t.Helper()
	raw, err := os.ReadFile(filepath.Join("testdata", "bakal-chain-live-cloud-20261103.json"))
	if err != nil {
		t.Fatal(err)
	}
	var chain struct {
		Steps []chainStep115 `json:"steps"`
	}
	if err = json.Unmarshal(raw, &chain); err != nil {
		t.Fatal(err)
	}
	if len(chain.Steps) < 20 {
		t.Fatalf("chain lost its shape: %d steps", len(chain.Steps))
	}
	return chain.Steps
}

func liveRaidBodyError(command uint16, body []byte) (string, error) {
	switch command {
	case 650, 2121:
		_, err := protocol.DecodeRaidUpdateControl(body)
		return "DecodeRaidUpdateControl", err
	case 656:
		_, err := protocol.DecodeRaidCreateRequest(body)
		return "DecodeRaidCreateRequest", err
	case 657:
		_, err := protocol.DecodeRaidLeaveRequest(body)
		return "DecodeRaidLeaveRequest", err
	case 661:
		_, _, _, err := protocol.DecodeRaidAssignment(body)
		return "DecodeRaidAssignment", err
	case 1353:
		_, _, err := protocol.DecodeRaidInfoRequest(body)
		return "DecodeRaidInfoRequest", err
	case 2089:
		_, err := protocol.DecodeRaidStartVote(body)
		return "DecodeRaidStartVote", err
	default:
		return "", nil
	}
}

func TestRaidStartCloud20261103BodiesDecode(t *testing.T) {
	corpus := loadLiveCorpus1103(t)
	observed := map[uint16]int{}
	shapes := map[uint16]int{}
	startBodies := map[string]int{}
	for _, f := range corpus.Frames {
		body, err := hex.DecodeString(f.BodyHex)
		if err != nil {
			t.Fatalf("corrupt hex for CMD%d: %v", f.Command, err)
		}
		if len(body) != f.Bytes {
			t.Fatalf("CMD%d stores %d bytes, hex decodes %d", f.Command, f.Bytes, len(body))
		}
		observed[f.Command] += f.Observed
		shapes[f.Command]++
		if f.Command == 2089 {
			startBodies[f.BodyHex] += f.Observed
		}
		if f.Command == 651 || f.Command == 654 || f.Command == 662 {
			// MOVIE_SKIP / SET_SYMBOL / MODIFY_RAID_INFO still have no decoder;
			// raid_channels.go logs them as diagnostics only.
			continue
		}
		if f.Command == 661 {
			// RAID_MANAGER_WORK carries a sub-command in the first u32. The
			// live 雾岚 run sends action 0 (leader formation position) and
			// action 2 (攻坚队 队伍编制 slot 10*group+1+index, verified at the
			// native send sites 0x144311CC0/0x1443128C0/0x1407048B0); both
			// decode now. Actions 1 and 3 have send sites in the client but no
			// live body, so they stay refused.
			action := binary.LittleEndian.Uint32(body)
			_, _, _, err := protocol.DecodeRaidAssignment(body)
			if (action == 0 || action == 2) && err != nil {
				t.Errorf("live CMD661 action %d body %s was refused: %v", action, f.BodyHex, err)
			}
			if action != 0 && action != 2 && err == nil {
				t.Errorf("CMD661 action %d decoded although no live body proves it", action)
			}
			if action != 0 && action != 2 {
				continue
			}
		}
		name, err := liveRaidBodyError(f.Command, body)
		if err != nil {
			t.Errorf("live CMD%d body %s was refused by %s: %v", f.Command, f.BodyHex, name, err)
		}
	}
	if observed[658] != 0 {
		t.Fatalf("CMD658 appeared in the corpus: the 开战 opcode conclusion is stale")
	}
	if observed[2089] < 51 || len(startBodies) != 2 {
		t.Fatalf("start-vote coverage: %d frames over %d shapes, want 51 over 2", observed[2089], len(startBodies))
	}
	for bodyHex := range startBodies {
		body, _ := hex.DecodeString(bodyHex)
		choice, err := protocol.DecodeRaidStartVote(body)
		if err != nil || choice != 0 {
			t.Fatalf("real start vote %s: choice %d, err %v", bodyHex, choice, err)
		}
	}
	t.Logf("20261103 replay: shapes=%v observed=%d", shapes, sumSeen(observed))
}

// TestBakalChainOpeningBurstIsReproducible pins the five frames a successful
// 开战 actually emits, in order, and checks the builders produce them byte for
// byte. The four unimplemented raids must reproduce this burst; if a builder
// drifts away from what the live client accepted, this fails first.
func TestBakalChainOpeningBurstIsReproducible(t *testing.T) {
	steps := loadBakalChain1103(t)
	want := []struct {
		kind string
		id   uint16
	}{
		{"bakal_vote_start", legion.NotiBakalVoteStart},
		{"bakal_preparing", legion.NotiBakalRaidState},
		{"bakal_lifecycle_owned_raid", legion.NotiBakalMemberAssigned},
		{"bakal_countdown", legion.NotiBakalCountdown},
		{"巴卡尔开战确认", legion.CmdBakalStartRaid},
	}
	for i, w := range want {
		s := steps[i]
		got, err := hex.DecodeString(s.BodyHex)
		if err != nil {
			t.Fatalf("step %d %s: %v", i+1, s.Kind, err)
		}
		if s.Kind != w.kind || uint16(atoi115(s.Command)) != w.id {
			t.Fatalf("opening burst moved: step %d is %s/%s, want %s/%d", i+1, s.Kind, s.Command, w.kind, w.id)
		}
		switch i {
		case 1:
			if string(got) != legion.BakalRaidStatePreparing {
				t.Fatalf("preparing state is %x, want %s", got, legion.BakalRaidStatePreparing)
			}
		case 3:
			if len(got) != 0 {
				t.Fatalf("NOTI581 carries a body in the live run (%x); the native reader reads none", got)
			}
		case 4:
			if string(got) != string(legion.BakalAck()) {
				t.Fatalf("start ack is %x, want %x", got, legion.BakalAck())
			}
		}
	}

	var clear string
	states := map[string]int{}
	for _, s := range steps {
		if s.Command == "574" {
			states[s.BodyHex]++
		}
		if s.Kind == "bakal_clear_result" {
			clear = s.BodyHex
		}
	}
	if clear == "" {
		t.Fatal("chain has no N588 clear result")
	}
	body, err := hex.DecodeString(clear)
	if err != nil || len(body) != 10 {
		t.Fatalf("N588 body %q: len %d err %v", clear, len(body), err)
	}
	elapsed := uint32(body[2]) | uint32(body[3])<<8 | uint32(body[4])<<16 | uint32(body[5])<<24
	if got := legion.BakalFinalClearResultFrame(elapsed, body[8] == 1); hex.EncodeToString(got) != clear {
		t.Fatalf("BakalFinalClearResultFrame(%d)=%x, live run is %s", elapsed, got, clear)
	}
	for _, known := range []string{legion.BakalRaidStatePreparing, legion.BakalRaidStateActive} {
		if states[hex.EncodeToString([]byte(known))] == 0 {
			t.Errorf("N574 state %s never appears in the live run", known)
		}
	}
	if len(states) < 6 {
		t.Fatalf("N574 only reached %v: the run did not progress to settlement", states)
	}
	t.Logf("N574 state vocabulary in one live run: %v", states)
}

func atoi115(text string) int {
	n := 0
	for _, r := range text {
		if r < '0' || r > '9' {
			return 0
		}
		n = n*10 + int(r-'0')
	}
	return n
}
