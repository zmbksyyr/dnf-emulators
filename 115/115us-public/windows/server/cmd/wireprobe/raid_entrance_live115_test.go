package main

import (
	"dfolan/internal/catalog"
	"dfolan/internal/game/protocol"
	"encoding/hex"
	"encoding/json"
	"os"
	"path/filepath"
	"testing"
)

// The cloud production corpus is the only real-client traffic this envelope has
// ever carried: sessions launch_20261021_003924 onward, harvested into
// testdata/raid-envelope-live-cloud-20261028.json. Frames are stored as the
// decrypted C2S body exactly as the client wrote it, so a decoder change that
// starts refusing real traffic fails here instead of in the raid UI, where a
// generic refusal shows the player nothing.

type liveRaidFrame struct {
	Command     uint16 `json:"command"`
	ChannelType uint32 `json:"channelType"`
	Observed    int    `json:"observed"`
	Bytes       int    `json:"bytes"`
	BodyHex     string `json:"bodyHex"`
}

func loadLiveRaidCorpus(t *testing.T) []liveRaidFrame {
	t.Helper()
	raw, err := os.ReadFile(filepath.Join("testdata", "raid-envelope-live-cloud-20261028.json"))
	if err != nil {
		t.Fatal(err)
	}
	var corpus struct {
		Frames []liveRaidFrame `json:"frames"`
	}
	if err = json.Unmarshal(raw, &corpus); err != nil {
		t.Fatal(err)
	}
	if len(corpus.Frames) == 0 {
		t.Fatal("empty live corpus")
	}
	return corpus.Frames
}

func TestRaidEnvelopeLiveCloudBodiesDecode(t *testing.T) {
	frames := loadLiveRaidCorpus(t)
	seen := map[uint16]int{}
	refused := 0
	for _, f := range frames {
		body, err := hex.DecodeString(f.BodyHex)
		if err != nil {
			t.Fatalf("corrupt corpus hex for %d: %v", f.Command, err)
		}
		if len(body) != f.Bytes {
			t.Fatalf("frame %d stores %d bytes, hex is %d", f.Command, f.Bytes, len(body))
		}
		seen[f.Command] += f.Observed
		if f.Command == 662 {
			// MODIFY_RAID_INFO has no decoder yet: raid_channels.go keeps
			// logging it as a diagnostic. Do not pretend otherwise here.
			continue
		}
		var err2 error
		switch f.Command {
		case 650, 2121:
			_, err2 = protocol.DecodeRaidUpdateControl(body)
		case 656:
			_, err2 = protocol.DecodeRaidCreateRequest(body)
		case 657:
			_, err2 = protocol.DecodeRaidLeaveRequest(body)
		case 661:
			_, _, _, err2 = protocol.DecodeRaidAssignment(body)
		case 1353:
			_, _, err2 = protocol.DecodeRaidInfoRequest(body)
		case 2089:
			_, err2 = protocol.DecodeRaidStartVote(body)
		default:
			t.Fatalf("corpus carries an unexpected command %d", f.Command)
		}
		if err2 != nil {
			refused++
			t.Errorf("live CMD%d body %s was refused: %v", f.Command, f.BodyHex, err2)
		}
	}
	t.Logf("live frames replayed=%d refused=%d by command=%v", sumSeen(seen), refused, seen)
	for _, want := range []struct {
		command uint16
		minimum int
	}{{656, 147}, {650, 70}, {657, 28}, {661, 8}, {1353, 37}, {2121, 77}, {2089, 32}} {
		if seen[want.command] < want.minimum {
			t.Fatalf("corpus lost CMD%d coverage: %d observed, want at least %d", want.command, seen[want.command], want.minimum)
		}
	}
}

func sumSeen(seen map[uint16]int) int {
	total := 0
	for _, n := range seen {
		total += n
	}
	return total
}

// TestRaidEntranceLiveCloudCreatePassesSourceGates replays every real create
// request against the same PVF-derived gates the gateway applies before it
// answers, per channel. Channels 107/111/112/120 are the ones the owner cannot
// reach in game (名望不够), so this is the only coverage they get.
func TestRaidEntranceLiveCloudCreatePassesSourceGates(t *testing.T) {
	path := os.Getenv("DFO_PVF_CORE_TEST_ARCHIVE")
	if path == "" {
		t.Skip("current PVF required")
	}
	archive, err := catalog.OpenTestArchiveCached(path, os.Getenv("DFO_PVF_CORE_TEST_SHA256"))
	if err != nil {
		t.Fatal(err)
	}
	directory, err := catalog.ImportChannelDirectory(archive)
	if err != nil {
		t.Fatal(err)
	}
	entries, err := catalog.ImportRaidEntrances(archive, &directory)
	if err != nil {
		t.Fatal(err)
	}
	frames := loadLiveRaidCorpus(t)
	channels := map[uint32]bool{}
	for _, f := range frames {
		if f.Command != 656 || f.ChannelType == 0 {
			continue
		}
		body, _ := hex.DecodeString(f.BodyHex)
		req, err := protocol.DecodeRaidCreateRequest(body)
		if err != nil {
			t.Fatalf("channel %d live create refused: %v", f.ChannelType, err)
		}
		entry, bound := entries[f.ChannelType]
		if !bound {
			t.Fatalf("channel %d has no PVF raid entrance for a live create request", f.ChannelType)
		}
		kind, ok := raidEntranceKind(f.ChannelType, entry)
		if !ok || kind != req.Kind {
			t.Fatalf("channel %d live kind %d, gateway resolves %d ok=%v", f.ChannelType, req.Kind, kind, ok)
		}
		if entry.MemberMax == 0 || entry.Waiting.AreaID == 0 || entry.Waiting.AreaID > 65535 {
			t.Fatalf("channel %d waiting room is incomplete: %+v", f.ChannelType, entry.Waiting)
		}
		if kind == 14 {
			mode, err := delezieModeForTeam(entry, f.ChannelType, req)
			if err != nil {
				t.Fatalf("channel %d live Delezie difficulty %d rejected: %v", f.ChannelType, req.Options[4], err)
			}
			t.Logf("channel=%d kind=%d mode=%s source=%s members=%d/%d waiting=%d/%d", f.ChannelType, kind, mode.Difficulty.Name(), entry.Path, entry.StartMinimum, entry.MemberMax, entry.Waiting.TownID, entry.Waiting.AreaID)
		} else {
			t.Logf("channel=%d kind=%d source=%s members=%d/%d waiting=%d/%d", f.ChannelType, kind, entry.Path, entry.StartMinimum, entry.MemberMax, entry.Waiting.TownID, entry.Waiting.AreaID)
		}
		channels[f.ChannelType] = true
	}
	for _, want := range []uint32{93, 98, 107, 111, 112, 120} {
		if !channels[want] {
			t.Fatalf("live corpus no longer covers channel %d, which is the only evidence for it", want)
		}
	}
}

// TestRaidStartVoteLiveEvidenceStaysBakalOnly records the boundary the blocked
// start path depends on: every captured 2089 vote carries the Bakal marker, so
// no non-Bakal 开战 packet layout may be claimed from this corpus.
func TestRaidStartVoteLiveEvidenceStaysBakalOnly(t *testing.T) {
	votes := 0
	for _, f := range loadLiveRaidCorpus(t) {
		if f.Command != 2089 {
			continue
		}
		votes++
		body, _ := hex.DecodeString(f.BodyHex)
		if f.ChannelType != 0 {
			t.Fatalf("a non-Bakal channel ever sent 2089: channel %d", f.ChannelType)
		}
		if len(body) != 32 || body[8] != 0xfe || hex.EncodeToString(body[9:13]) != "ffffffff" {
			t.Fatalf("Bakal vote marker changed, the corpus no longer proves the boundary: %s", f.BodyHex)
		}
		if _, err := protocol.DecodeRaidStartVote(body); err != nil {
			t.Fatalf("live vote refused: %v", err)
		}
	}
	if votes == 0 {
		t.Fatal("corpus lost every 2089 vote frame")
	}
}
