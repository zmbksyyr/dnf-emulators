// [115US-NEW:raid-run] 二开新增（上游基线无此文件）
package legion

import (
	"crypto/rand"
	"encoding/hex"
	"fmt"
	"time"
)

// RaidRun is the opening clock of a non-Bakal raid once the leader has pressed
// 开始攻坚.
//
// The frames it publishes are the shared 团本 notification family: NOTI574/581/
// 572/584 are registered once for the whole raid module by the same installer
// (analysis/dumps/ida-raid-start-20261103, registrar 0x14599D650 from owner
// 0x144CD49D0), and their bodies are the shapes the captured 巴卡尔 run puts on
// the wire. Only the numbers differ, and those come from the raid's own PVF
// source through catalog.SourceRoomPlan — never from a table here.
type RaidRun struct {
	// Server parcel identity stays stable within this run and survives wire team ID reuse.
	settlementID string
	rooms        []uint32
	timeout      uint32
	minimum      uint32
	readyAt      time.Time
	stage        RaidRunStage
	opening      []RaidFrame
	// startedAt anchors the countdown; lastRemaining paces the NOTI584 republication.
	startedAt     time.Time
	lastRemaining time.Time
	// cleared counts the battle rooms this run has actually finished. The
	// source declares [MINIMAL DUNGEON CLEAR COUNT] as the phase qualification;
	// it does NOT declare which room ends the raid (巴卡尔 does, through
	// [FINAL CLEAR DUNGEON], the generic raids have no such row), so the run
	// stays open and only the qualification edge is reported.
	cleared       map[uint32]bool
	qualifiedOnce bool
}

type RaidRunStage byte

const (
	RaidRunPreparing RaidRunStage = iota
	RaidRunActive
)

// RaidFrame is the raid notification record. The 巴卡尔 flow already carries this
// shape, so both runs stay on one type instead of a second frame table.
type RaidFrame = BakalFrame

// RaidRemainingInterval is the NOTI584 republish cadence measured in the
// captured run: 70 frames across orders 12..140, strictly -10 per step.
const RaidRemainingInterval = 10 * time.Second

// NewRaidRun starts the preparing stage. delay is the source's
// [START DELAY TIME]; a zero activates on the next tick. timeout is the source's
// [PHASE TIME OVER] (0 means the source declares no clock, so no countdown is
// published).
func NewRaidRun(rooms []uint32, timeout, minimum uint32, delay time.Duration, now time.Time) (*RaidRun, error) {
	if len(rooms) == 0 {
		return nil, fmt.Errorf("raid opening has no source battle room")
	}
	var identity [16]byte
	if _, err := rand.Read(identity[:]); err != nil {
		return nil, fmt.Errorf("raid settlement identity: %w", err)
	}
	return &RaidRun{
		settlementID: "raid-" + hex.EncodeToString(identity[:]),
		rooms:        append([]uint32(nil), rooms...),
		timeout:      timeout,
		minimum:      minimum,
		readyAt:      now.Add(delay),
	}, nil
}

// SettlementID is independent of channel/team sequences, which reset on restart.
// Pending parcels persist this string through the existing Freeze/Claim workflow.
func (r *RaidRun) SettlementID() string {
	if r == nil {
		return ""
	}
	return r.settlementID
}

func (r *RaidRun) Stage() RaidRunStage    { return r.stage }
func (r *RaidRun) ActiveSince() time.Time { return r.startedAt }

// ConfigureOpening replaces the legacy all-room burst with a source-owned
// initialization projection. Callers prepare it before admitting the start.
func (r *RaidRun) ConfigureOpening(frames []RaidFrame) error {
	if r.stage != RaidRunPreparing {
		return fmt.Errorf("raid opening already active")
	}
	r.opening = make([]RaidFrame, len(frames))
	for i, frame := range frames {
		r.opening[i] = RaidFrame{Name: frame.Name, ID: frame.ID, Body: append([]byte(nil), frame.Body...)}
	}
	return nil
}
func (r *RaidRun) Rooms() []uint32      { return append([]uint32(nil), r.rooms...) }
func (r *RaidRun) MinimumClear() uint32 { return r.minimum }

// Start emits the preparing burst in the captured order: the raid state word
// and NOTI581. 581 PREPARE_START_RAID reads no body at all (reader 0x144CE0810),
// so the empty payload is the native form, not a stub.
func (r *RaidRun) Start() []RaidFrame {
	if r.stage != RaidRunPreparing {
		return nil
	}
	return []RaidFrame{
		{Name: "raid_state_preparing", ID: NotiBakalRaidState, Body: []byte(BakalRaidStatePreparing)},
		{Name: "raid_prepare_start", ID: NotiBakalCountdown, Body: []byte{}},
	}
}

// Tick activates the run when the source's start delay elapsed and then keeps
// the countdown alive. The active burst publishes the open-room list, because
// every dungeon the captured client asked to load with CMD2062 is inside the
// NOTI572 list the run opened with.
func (r *RaidRun) Tick(now time.Time) []RaidFrame {
	switch r.stage {
	case RaidRunPreparing:
		if now.Before(r.readyAt) {
			return nil
		}
		r.stage, r.startedAt, r.lastRemaining = RaidRunActive, now, now
		frames := []RaidFrame{
			{Name: "raid_state_active", ID: NotiBakalRaidState, Body: []byte(BakalRaidStateActive)},
			{Name: "raid_open_dungeons", ID: NotiBakalDungeonStates, Body: BakalOpenDungeonsFrame(r.rooms)},
		}
		if r.opening != nil {
			// Scalar/phase context must arrive before the native state handler
			// opens Asrahan's UI; the old burst had no FLOOR/HP context at all.
			active := frames[0]
			frames = nil
			for _, frame := range r.opening {
				if frame.ID != NotiBakalDungeonStates {
					frames = append(frames, frame)
				}
			}
			frames = append(frames, active)
			for _, frame := range r.opening {
				if frame.ID == NotiBakalDungeonStates {
					frames = append(frames, frame)
				}
			}
		}
		if remaining, ok := r.remaining(now); ok {
			frames = append(frames, raidRemainingFrame(remaining))
		}
		return frames
	default:
		if now.Sub(r.lastRemaining) < RaidRemainingInterval {
			return nil
		}
		remaining, ok := r.remaining(now)
		if !ok {
			return nil
		}
		r.lastRemaining = now
		return []RaidFrame{raidRemainingFrame(remaining)}
	}
}

// AuthorizeRoom keeps the run inside the rooms this raid's source declares: the
// client picks the door itself, and a request for any other dungeon is not part
// of this run.
func (r *RaidRun) AuthorizeRoom(id uint32) error {
	for _, room := range r.rooms {
		if room == id {
			return nil
		}
	}
	return fmt.Errorf("dungeon %d is outside the %d battle rooms this raid opened", id, len(r.rooms))
}

// RecordClear notes that this run finished one of its own battle rooms and
// reports whether that clear is the one that crosses the source's
// [MINIMAL DUNGEON CLEAR COUNT]. Re-entering or re-clearing a room already
// counted never reports the edge again, so the qualification can only be earned
// once per run and never by farming a single room.
//
// The edge is the only settlement trigger these sources support. 巴卡尔 declares
// [FINAL CLEAR DUNGEON] and [SETTLEMENT DUNGEON] rows; the generic raids declare
// neither, so picking a room as "the final one" would be a Go-side invention.
func (r *RaidRun) RecordClear(id uint32) (qualified bool, clears uint32) {
	if r.cleared == nil {
		r.cleared = map[uint32]bool{}
	}
	if !r.containsRoom(id) {
		return false, uint32(len(r.cleared))
	}
	if !r.cleared[id] {
		r.cleared[id] = true
	}
	clears = uint32(len(r.cleared))
	if r.qualifiedOnce || r.minimum == 0 || clears < r.minimum {
		return false, clears
	}
	r.qualifiedOnce = true
	return true, clears
}

// ClearedRooms reports how many distinct battle rooms this run has finished.
func (r *RaidRun) ClearedRooms() uint32 { return uint32(len(r.cleared)) }

func (r *RaidRun) containsRoom(id uint32) bool {
	for _, room := range r.rooms {
		if room == id {
			return true
		}
	}
	return false
}

func raidRemainingFrame(remaining uint32) RaidFrame {
	return RaidFrame{Name: "raid_remaining_time", ID: NotiBakalRemaining, Body: BakalRemainingFrame(remaining)}
}

// remaining counts down from the source clock. 9999 is what 人造神纳波尔 declares
// for [PHASE TIME OVER] and is published as-is: the gateway does not decide that
// a nominal clock means something else.
func (r *RaidRun) remaining(now time.Time) (uint32, bool) {
	if r.timeout == 0 {
		return 0, false
	}
	elapsed := int64(now.Sub(r.startedAt) / time.Second)
	if elapsed < 0 {
		elapsed = 0
	}
	if elapsed >= int64(r.timeout) {
		return 0, true
	}
	return r.timeout - uint32(elapsed), true
}
