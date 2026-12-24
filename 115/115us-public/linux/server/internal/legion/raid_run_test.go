// [115US-NEW:raid-run] 二开新增（上游基线无此文件）
package legion

import (
	"encoding/hex"
	"testing"
	"time"
)

var raidRunRooms = []uint32{100003656, 100003657}

func TestRaidRunPreparingBurstReadsNoBodyFor581(t *testing.T) {
	run, err := NewRaidRun(raidRunRooms, 900, 2, 3*time.Second, time.Unix(1000, 0))
	if err != nil {
		t.Fatal(err)
	}
	frames := run.Start()
	if len(frames) != 2 {
		t.Fatalf("preparing burst: %+v", frames)
	}
	if frames[0].ID != 574 || hex.EncodeToString(frames[0].Body) != "0100" {
		t.Fatalf("raid state word: %d %s", frames[0].ID, hex.EncodeToString(frames[0].Body))
	}
	// Reader 0x144CE0810 consumes no body at all, so 581 is empty by design.
	if frames[1].ID != 581 || len(frames[1].Body) != 0 {
		t.Fatalf("prepare start: %d %s", frames[1].ID, hex.EncodeToString(frames[1].Body))
	}
	if run.Tick(time.Unix(1002, 0)) != nil {
		t.Fatal("run activated before the source start delay")
	}
}

func TestRaidRunActivationPublishesRoomListAndCountdown(t *testing.T) {
	run, err := NewRaidRun(raidRunRooms, 900, 2, 3*time.Second, time.Unix(1000, 0))
	if err != nil {
		t.Fatal(err)
	}
	frames := run.Tick(time.Unix(1003, 0))
	if len(frames) != 3 {
		t.Fatalf("activation burst: %+v", frames)
	}
	if frames[0].ID != 574 || hex.EncodeToString(frames[0].Body) != "0200" {
		t.Fatalf("active state word: %d %s", frames[0].ID, hex.EncodeToString(frames[0].Body))
	}
	// The captured 巴卡尔 open list is u8 0, u8 count, count × (u32 id, u8 0),
	// then a trailing u32 — 1+1+17*5+4 = 91 bytes there. With two rooms the same
	// grammar gives 16, and the room ids must appear little-endian.
	open := hex.EncodeToString(frames[1].Body)
	if frames[1].ID != 572 || len(frames[1].Body) != 1+1+2*5+4 {
		t.Fatalf("open dungeon list: %d %s", frames[1].ID, open)
	}
	if open != "0002"+"48eff50500"+"49eff50500"+"00000000" {
		t.Fatalf("open dungeon list bytes: %s", open)
	}
	if frames[2].ID != 584 || hex.EncodeToString(frames[2].Body) != "008403000000000000" {
		t.Fatalf("remaining time: %d %s", frames[2].ID, hex.EncodeToString(frames[2].Body))
	}
	if run.Stage() != RaidRunActive {
		t.Fatalf("stage after activation: %d", run.Stage())
	}
	// Ten-second cadence, counting down from the source clock.
	if again := run.Tick(time.Unix(1009, 0)); again != nil {
		t.Fatalf("countdown republished before ten seconds: %+v", again)
	}
	tick := run.Tick(time.Unix(1013, 0))
	if len(tick) != 1 || tick[0].ID != 584 {
		t.Fatalf("countdown tick: %+v", tick)
	}
	if hex.EncodeToString(tick[0].Body) != "007a03000000000000" {
		t.Fatalf("countdown value: %s", hex.EncodeToString(tick[0].Body))
	}
}

func TestRaidRunStaysSilentWithoutASourceClock(t *testing.T) {
	// A source may declare no [PHASE TIME OVER] at all: the run must then
	// publish no NOTI584 rather than invent a countdown. (Every raid in the
	// current inner PVF does declare a clock, including 狄瑞吉; this pins the
	// behaviour for a source that would not.)
	run, err := NewRaidRun(raidRunRooms, 0, 2, 0, time.Unix(1000, 0))
	if err != nil {
		t.Fatal(err)
	}
	frames := run.Tick(time.Unix(1000, 0))
	if len(frames) != 2 {
		t.Fatalf("activation without a clock: %+v", frames)
	}
	for _, frame := range frames {
		if frame.ID == 584 {
			t.Fatal("countdown published for a source that declares none")
		}
	}
	if again := run.Tick(time.Unix(1200, 0)); again != nil {
		t.Fatalf("countdown ticks appeared without a clock: %+v", again)
	}
}

func TestRaidRunAuthorizesOnlyTheRoomsItOpened(t *testing.T) {
	run, err := NewRaidRun(raidRunRooms, 900, 2, 0, time.Unix(1000, 0))
	if err != nil {
		t.Fatal(err)
	}
	if err := run.AuthorizeRoom(100003657); err != nil {
		t.Fatal(err)
	}
	for _, id := range []uint32{100003655, 100003658, 0} {
		if err := run.AuthorizeRoom(id); err == nil {
			t.Fatalf("room %d accepted outside the opened list", id)
		}
	}
	// The caller may not keep the slice it handed in.
	rooms := append([]uint32(nil), raidRunRooms...)
	rooms[0] = 1
	if run.Rooms()[0] != 100003656 {
		t.Fatalf("caller mutated the opened rooms: %v", run.Rooms())
	}
}

// TestRaidRunQualifiesOnTheSourceClearCount pins the only settlement trigger
// these sources support: [MINIMAL DUNGEON CLEAR COUNT]. The generic raids do
// not declare a final room (巴卡尔 does, through [FINAL CLEAR DUNGEON]), so the
// run reports the edge when the declared number of distinct rooms is cleared
// and never picks a room itself.
func TestRaidRunQualifiesOnTheSourceClearCount(t *testing.T) {
	run, err := NewRaidRun(raidRunRooms, 900, 2, 0, time.Unix(1000, 0))
	if err != nil {
		t.Fatal(err)
	}
	if qualified, clears := run.RecordClear(100003656); qualified || clears != 1 {
		t.Fatalf("first clear: qualified=%v clears=%d", qualified, clears)
	}
	if qualified, clears := run.RecordClear(100003656); qualified || clears != 1 {
		t.Fatalf("re-entering the same room counted again: qualified=%v clears=%d", qualified, clears)
	}
	if qualified, clears := run.RecordClear(100003657); !qualified || clears != 2 {
		t.Fatalf("second distinct room must qualify: qualified=%v clears=%d", qualified, clears)
	}
	// The edge is reported once per run, so a third clear cannot re-settle.
	if qualified, _ := run.RecordClear(100003657); qualified {
		t.Fatal("qualification repeated inside one run")
	}
	if run.ClearedRooms() != 2 {
		t.Fatalf("cleared rooms: %d", run.ClearedRooms())
	}
}

func TestRaidRunIgnoresClearsOutsideItsOwnRooms(t *testing.T) {
	run, err := NewRaidRun(raidRunRooms, 900, 2, 0, time.Unix(1000, 0))
	if err != nil {
		t.Fatal(err)
	}
	// A dungeon the client cleared that this raid never opened must not move
	// the qualification forward: only the opened list counts.
	for _, id := range []uint32{100003655, 0, 400001963} {
		if qualified, clears := run.RecordClear(id); qualified || clears != 0 {
			t.Fatalf("foreign dungeon %d counted: qualified=%v clears=%d", id, qualified, clears)
		}
	}
	if qualified, clears := run.RecordClear(100003656); qualified || clears != 1 {
		t.Fatalf("own room after foreign clears: qualified=%v clears=%d", qualified, clears)
	}
}

func TestRaidRunSingleRoomSourceQualifiesOnFirstClear(t *testing.T) {
	// 狄瑞吉 hard declares [MINIMAL DUNGEON CLEAR COUNT] 1: the edge is the
	// first room, taken from the source, not from a Go-side constant.
	run, err := NewRaidRun([]uint32{100004600}, 9999, 1, 4*time.Second, time.Unix(1000, 0))
	if err != nil {
		t.Fatal(err)
	}
	if qualified, clears := run.RecordClear(100004600); !qualified || clears != 1 {
		t.Fatalf("single-clear source must qualify on the first room: qualified=%v clears=%d", qualified, clears)
	}
}
