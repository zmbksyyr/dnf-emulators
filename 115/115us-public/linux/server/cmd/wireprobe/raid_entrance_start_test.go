// [115US-NEW:raid-entrance] 二开新增（上游基线无此文件）
package main

import (
	"bytes"
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/dungeon"
	"dfolan/internal/game/protocol"
	"dfolan/internal/game/wire"
	"dfolan/internal/legion"
	"encoding/binary"
	"encoding/hex"
	"os"
	"testing"
	"time"
)

// raidFrameBody 比对一条帧的逻辑正文：wire 层会把载荷补零到 16 字节块，
// 所以多余部分必须全是零，不能拿补零后的长度当正文。
func raidFrameBody(t *testing.T, frame realFrame, want []byte) {
	t.Helper()
	if len(frame.payload) < len(want) || !bytes.Equal(frame.payload[:len(want)], want) {
		t.Fatalf("frame %d body %x, want %x", frame.id, frame.payload, want)
	}
	for _, b := range frame.payload[len(want):] {
		if b != 0 {
			t.Fatalf("frame %d is not zero-padded: %x", frame.id, frame.payload)
		}
	}
}

func raidHex(t *testing.T, value string) []byte {
	t.Helper()
	p, err := hex.DecodeString(value)
	if err != nil {
		t.Fatal(err)
	}
	return p
}

// raidEntranceAsrahanFixture mirrors what the current inner PVF declares for
// 雾神 (channel 93): town 186 area 2 waiting room, twelve members, an 18-room
// phase in both modes and the [START DELAY TIME] / [PHASE TIME OVER] pair.
// Two rooms are enough to pin the wire shapes here.
func raidEntranceAsrahanFixture(rooms ...uint32) catalog.RaidEntrance {
	phase := func(timeout uint32) catalog.AsrahanRaidPhase {
		p := catalog.AsrahanRaidPhase{TimeoutSeconds: timeout, CoinLimit: 15, MinimumClear: 2, Dungeons: map[uint32]catalog.AsrahanDungeon{}}
		for _, id := range rooms {
			p.Dungeons[id] = catalog.AsrahanDungeon{Kind: "boss", InitialState: "open", PartyMax: 8}
		}
		tag := func(s string) pvf.Token { return pvf.Token{Type: 3, Text: s} }
		num := func(n int32) pvf.Token { return pvf.Token{Type: 0, Value: n} }
		p.Events = []catalog.AsrahanSourceEvent{
			{Trigger: []pvf.Token{tag("[IF]"), tag("[1PHASE INIT]"), num(0)}, Behavior: []pvf.Token{tag("[SET]"), tag("[1PHASE INIT]"), num(1)}},
			{Trigger: []pvf.Token{tag("[ON CHANGE SYMBOL]"), tag("[FLOOR]"), tag("[IF]"), tag("[FLOOR]"), num(1)}, Behavior: []pvf.Token{tag("[SET]"), tag("[FLOOR]"), num(1)}},
		}
		for _, id := range rooms {
			p.Events[1].Behavior = append(p.Events[1].Behavior, tag("[SET DUNGEON STATE]"), num(int32(id)), pvf.Token{Type: 6, Text: "open"})
		}
		return p
	}
	return catalog.RaidEntrance{
		Path:         "contents/2024/asrahanraid/etc/asrahan.etc",
		MemberMax:    12,
		PartyMax:     8,
		StartMinimum: 1,
		Waiting:      catalog.TownArea{TownID: 186, AreaID: 2, Walkable: [][4]int32{{10, 20, 300, 400}}},
		Asrahan:      &catalog.AsrahanRaidRules{StartDelaySeconds: 3, Normal: phase(900), Hard: phase(600), Symbols: map[string]uint32{"[1PHASE INIT]": 107, "[FLOOR]": 201}},
	}
}

func raidStartVoteBody() []byte {
	// One of the 51 non-Bakal START_RAID_VOTE bodies in the 20261103 cloud
	// corpus: 0x0005f568-ish target words, the 0xfe marker, ffffffff and a
	// trailing one, then zero padding to 32 bytes.
	vote := make([]byte, 32)
	binary.LittleEndian.PutUint32(vote[:4], 0x0005f568)
	vote[8] = 0xfe
	binary.LittleEndian.PutUint32(vote[9:13], 0xffffffff)
	vote[13] = 1
	binary.LittleEndian.PutUint32(vote[14:18], 1)
	return vote
}

func raidEntranceCreateTeam(t *testing.T, client *gameConnection, kind byte, difficulty byte) {
	t.Helper()
	options := [6]byte{}
	options[4] = difficulty
	body := raidCreateRequest115(t, kind, "雾神开荒队", options)
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 656}, plaintext: body, verified: true}); got != dispatchHandled {
		t.Fatalf("create not handled: %v", got)
	}
}

func TestRaidEntranceStartOpensBattleRooms(t *testing.T) {
	rooms := []uint32{100003656, 100003657}
	client, conn, events := raidEntranceTestClient(t, 93, raidEntranceAsrahanFixture(rooms...))
	// The live 93 create frames all carry the difficulty byte 1, which is the
	// hard mode of this source.
	raidEntranceCreateTeam(t, client, 11, 1)
	*events = nil
	conn.Reset()

	vote := raidStartVoteBody()
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 2089}, plaintext: vote, verified: true}); got != dispatchHandled {
		t.Fatalf("start vote not handled: %v", got)
	}
	frames := walkServerFrames(t, conn.Bytes())
	// Captured order: the raid state word and the bodyless 581, then the vote
	// acknowledgement.
	if len(frames) != 5 || frames[0].id != 2343 || frames[1].id != 574 || frames[2].id != 578 || frames[3].id != 581 || frames[4].id != 2089 {
		t.Fatalf("opening burst: %+v", frames)
	}
	raidFrameBody(t, frames[1], []byte(legion.BakalRaidStatePreparing))
	raidFrameBody(t, frames[3], nil)
	raidFrameBody(t, frames[4], []byte{1})
	if client.worldState.raidRecruitment.State != 1 {
		t.Fatal("owned raid stayed idle during preparing")
	}
	var allowed map[string]any
	for _, event := range *events {
		if event["kind"] == "raid_start_allowed" {
			allowed = event
		}
	}
	if allowed == nil {
		t.Fatalf("raid_start_allowed event missing: %+v", *events)
	}
	if allowed["mode"] != "hard" || allowed["timeout"] != uint32(600) || allowed["start_delay"] != uint32(3) || allowed["room_count"] != 2 {
		t.Fatalf("opening did not use the source numbers: %+v", allowed)
	}

	// The one-second tick turns the run active after the source's start delay.
	conn.Reset()
	if err := client.tickRaidRun(time.Now().Add(4 * time.Second)); err != nil {
		t.Fatal(err)
	}
	frames = walkServerFrames(t, conn.Bytes())
	if len(frames) != 6 || frames[0].id != 570 || frames[1].id != 570 || frames[2].id != 574 || frames[3].id != 578 || frames[4].id != 572 || frames[5].id != 584 {
		t.Fatalf("activation burst: %+v", frames)
	}
	raidFrameBody(t, frames[2], []byte(legion.BakalRaidStateActive))
	raidFrameBody(t, frames[4], raidHex(t, "000248eff5050049eff5050000000000"))
	raidFrameBody(t, frames[5], raidHex(t, "005802000000000000"))
	if client.worldState.raidRecruitment.State != 2 || client.worldState.raidRecruitment.ActiveStartedAt == 0 {
		t.Fatal("native owned descriptor did not become active")
	}

	// A second vote cannot re-open a run that is already live.
	conn.Reset()
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 2089}, plaintext: vote, verified: true}); got != dispatchHandled {
		t.Fatalf("second vote not handled: %v", got)
	}
	frames = walkServerFrames(t, conn.Bytes())
	if len(frames) != 1 || frames[0].id != 2089 || frames[0].payload[0] != 0 {
		t.Fatalf("second vote answered without refusal: %+v", frames)
	}
}

func TestRaidEntranceStartRefusesRoomOutsideTheOpenedList(t *testing.T) {
	rooms := []uint32{100003656, 100003657}
	client, _, _ := raidEntranceTestClient(t, 93, raidEntranceAsrahanFixture(rooms...))
	raidEntranceCreateTeam(t, client, 11, 0)
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 2089}, plaintext: raidStartVoteBody(), verified: true}); got != dispatchHandled {
		t.Fatalf("start vote not handled: %v", got)
	}
	w := client.worldState
	if w.raidRun == nil {
		t.Fatal("start did not open a run")
	}
	// The generic boot catalog is empty here on purpose: the point is which gate
	// answers first. A room this run opened reaches the ordinary catalog check,
	// a room it did not open never does.
	w.dungeons = &catalog.DungeonCatalog{Dungeons: map[uint32]catalog.DungeonDefinition{}}
	body := make([]byte, 48)
	binary.LittleEndian.PutUint32(body[13:17], rooms[0])
	if _, _, err := w.directMoveDungeon(body); err == nil || err.Error() != "direct move target absent from imported source" {
		t.Fatalf("opened room blocked by the raid gate: %v", err)
	}
	binary.LittleEndian.PutUint32(body[13:17], 100003658)
	if _, _, err := w.directMoveDungeon(body); err == nil || err.Error() != "dungeon 100003658 is outside the 2 battle rooms this raid opened" {
		t.Fatalf("foreign room accepted by the raid gate: %v", err)
	}
}

func TestRaidEntranceLeaveReleasesTheRun(t *testing.T) {
	client, _, _ := raidEntranceTestClient(t, 93, raidEntranceAsrahanFixture(100003656))
	raidEntranceCreateTeam(t, client, 11, 1)
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 2089}, plaintext: raidStartVoteBody(), verified: true}); got != dispatchHandled {
		t.Fatalf("start vote not handled: %v", got)
	}
	w := client.worldState
	if w.raidRun == nil {
		t.Fatal("start did not open a run")
	}
	// Leaving during a live battle room is refused, so the run cannot be torn out
	// from under an open dungeon.
	w.activeDungeon = &dungeon.Session{Loaded: true}
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 657}, plaintext: []byte{2, 0}, verified: true}); got != dispatchHandled {
		t.Fatalf("leave during battle not handled: %v", got)
	}
	if w.raidRun == nil {
		t.Fatal("leave during a battle room released the run")
	}
	w.activeDungeon = nil
	if got := client.dispatch(&clientRequest{frame: wire.Frame{Type: 1, ID: 657}, plaintext: []byte{2, 0}, verified: true}); got != dispatchHandled {
		t.Fatalf("leave not handled: %v", got)
	}
	if w.raidRun != nil {
		t.Fatal("leaving the raid kept the opened rooms")
	}
}

// TestRaidEntranceSourceRoomsAreSelectableByTheGenericEngine is the pre-flight
// for the CMD2062 takeover: every battle room the four admitted raids open must
// be selectable by the ordinary dungeon engine at the shipped level, or the
// leader walks into a door the gateway cannot load.
func TestRaidEntranceSourceRoomsAreSelectableByTheGenericEngine(t *testing.T) {
	path := os.Getenv("DFO_PVF_CORE_TEST_ARCHIVE")
	if path == "" {
		t.Skip("current PVF required")
	}
	a, err := catalog.OpenTestArchiveCached(path, os.Getenv("DFO_PVF_CORE_TEST_SHA256"))
	if err != nil {
		t.Fatal(err)
	}
	directory, err := catalog.ImportChannelDirectory(a)
	if err != nil {
		t.Fatal(err)
	}
	entries, err := catalog.ImportRaidEntrances(a, &directory)
	if err != nil {
		t.Fatal(err)
	}
	for _, want := range []struct {
		channel uint32
		mode    string
	}{
		{93, "normal"}, {93, "hard"}, {98, "normal"}, {107, "single"}, {111, "normal"},
	} {
		entry, ok := entries[want.channel]
		if !ok {
			t.Fatalf("channel %d has no entrance", want.channel)
		}
		plan, ok := entry.SourceRoomPlan(want.mode)
		if !ok {
			t.Fatalf("channel %d mode %s declares no battle rooms", want.channel, want.mode)
		}
		imported, err := catalog.ImportRuntimeDungeons(a, plan.Rooms)
		if err != nil {
			t.Fatalf("channel %d: %v", want.channel, err)
		}
		for _, id := range plan.Rooms {
			var last error
			selected := false
			for difficulty := byte(0); difficulty <= 3; difficulty++ {
				_, e := dungeon.Select(imported, protocol.DungeonSelection{ID: id, Difficulty: difficulty, Party: 65535}, 115, nil)
				if e == nil {
					selected = true
					break
				}
				last = e
			}
			if !selected {
				t.Fatalf("channel %d mode %s room %d cannot be loaded by the generic engine: %v", want.channel, want.mode, id, last)
			}
		}
		t.Logf("channel %d mode %s: %d rooms selectable, clock=%d delay=%d minimum=%d", want.channel, want.mode, len(plan.Rooms), plan.Timeout, plan.StartDelay, plan.MinimumClear)
	}
}
