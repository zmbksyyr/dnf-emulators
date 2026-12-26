package characters

import (
	"context"
	"encoding/binary"
	"fmt"
	"sort"
	"time"
)

// Reference config\server.json ships completedTutorialFlagsHex as 00..4d
// (78 flags) and tutorialFlagsHex as empty. Cn115SelectCharacterHandler uses
// the completed baseline for completed roles, an empty baseline for incomplete
// roles, and then unions the persisted per-character flags.
const completedTutorialFlagBaseline = 78

// Captured CN request is a roster position followed by twelve option bytes.
func (s *Store) Select(ctx context.Context, p []byte) (Role, error) {
	if len(p) != 16 {
		return Role{}, fmt.Errorf("invalid select length")
	}
	for _, v := range p[4:] {
		if v != 0 {
			return Role{}, fmt.Errorf("unsupported select options")
		}
	}
	slot := binary.LittleEndian.Uint32(p)
	roles, e := s.List(ctx)
	if e != nil {
		return Role{}, e
	}
	for _, r := range roles {
		if uint32(r.Slot) == slot {
			return r, nil
		}
	}
	return Role{}, fmt.Errorf("character slot does not belong to local account")
}

// SelectSuccess is the legacy 55.9 layout. It is retained for old tools and
// regression fixtures; the 56.5 entry path uses SelectSuccess565.
//
// It follows CN 1456a4860 and its nested readers 1453927a0
// (four u32 quest fields) and 147063090 (tutorial state). CN also consumes
// an extra premium flag at 1456a5b04, absent from the DFO reference.
// This acknowledges selection only; actor, inventory and skills must be
// initialized before the separate world-entry completion notification.
func SelectSuccess(r Role) ([]byte, error) {
	if r.ID < 1 || r.ID >= 65535 {
		return nil, fmt.Errorf("invalid actor id")
	}
	created, e := time.Parse(time.RFC3339Nano, r.CreatedAt)
	if e != nil {
		return nil, e
	}
	b := []byte{1}
	u32 := func(v uint32) { b = binary.LittleEndian.AppendUint32(b, v) }
	u16 := func(v uint16) { b = binary.LittleEndian.AppendUint16(b, v) }
	u32(0)
	u32(uint32(created.Unix()))
	u16(uint16(r.ID))
	u16(r.FatigueUsed)
	u16(r.Fatigue)
	u16(0) // used, maximum, maximum used; fresh role
	b = append(b, 0)
	u32(0) // no premium entries, no cash
	for i := 0; i < 30; i++ {
		u16(0xffff)
		u32(0)
	}
	u32(0) // overflow active quests
	for i := 0; i < 4; i++ {
		u32(0)
	}
	u32(0) // ordinary world kind
	// Replaying the full persisted CMD143 set was syntactically readable but
	// both v61 and v62 crashed after scene activation. The last stable role9
	// capture used only flag31. Preserve every flag in storage, but project only
	// that captured stable flag when this role actually owns it.
	stable := false
	for _, flag := range r.TutorialFlags {
		if flag == 31 {
			stable = true
		}
	}
	b = append(b, 0)
	if stable {
		b = append(b, 1, 31)
	} else {
		b = append(b, 0)
	}
	u16(0)
	u16(0)
	b = append(b, 0)
	u16(0)
	b = append(b, 0) // secondary quest count
	b = append(b, 0) // CN additional premium flag
	u32(0)           // tertiary quest count
	return b, nil
}

// SelectSuccess565 builds the empty-list CMD4 success body for 56.5.15.0.
//
// Live Frida value tracing of the real CMD4 handler (run5) showed that the
// framework consumes a one-byte status prefix before the handler stream starts.
// The handler then reads exactly 240 bytes. The earlier static 222-byte model
// omitted that prefix alignment and undercounted the tail; sending it made the
// handler start at wire byte 1 and read 19 bytes past the payload (CMD217).
//
// Wire offsets below are from the start of the returned payload:
//
//	@0 status=1; @1 u32 log field zero; @5 u32 unix timestamp;
//	@9 u16 actorID; @11 u16 used; @13 u16 fatigue; @15 u16 zero;
//	@17 u8 premiumCount=0; @18 u32 cash=0;
//	@22..201 thirty (u16 0xffff,u32 0) slots;
//	@202..225 six zero u32; @226 u8; @227 u8; @228 u16; @230 u16;
//	@232 u8; @233 u16; @235 u8; @236 u8; @237 u32.
//
// Total 241 bytes when the role has no persisted tutorial flags. Persisted
// flags are projected by the same union rule as SelectSuccess565Completed.
func SelectSuccess565(r Role) ([]byte, error) {
	return selectSuccess565(r, false)
}

// SelectSuccess565Completed builds the same CMD4 success body with the
// tutorial completion flag list used by V5 RoleSelectionCn115. Completed
// roles start from the configured 00..77 baseline (completedTutorialFlagsHex),
// incomplete roles start from an empty baseline (tutorialFlagsHex is empty in
// the reference config). Both union the role's persisted tutorial flags,
// deduplicate, sort, and enforce the blueprint's 101-entry limit.
func SelectSuccess565Completed(r Role, completed bool) ([]byte, error) {
	return selectSuccess565(r, completed)
}

func selection565TutorialFlags(r Role, completed bool) ([]byte, error) {
	flags := make([]byte, 0, len(r.TutorialFlags))
	if completed {
		for flag := 0; flag < completedTutorialFlagBaseline; flag++ {
			flags = append(flags, byte(flag))
		}
	}
	flags = append(flags, r.TutorialFlags...)
	sort.Slice(flags, func(i, j int) bool { return flags[i] < flags[j] })
	unique := flags[:0]
	for _, flag := range flags {
		if len(unique) == 0 || unique[len(unique)-1] != flag {
			unique = append(unique, flag)
		}
	}
	if len(unique) > CurrentClientTutorialFlagCount {
		return nil, fmt.Errorf("selection565 tutorial flags=%d, max %d", len(unique), CurrentClientTutorialFlagCount)
	}
	return unique, nil
}

func selectSuccess565(r Role, completed bool) ([]byte, error) {
	if r.ID < 1 || r.ID >= 65535 {
		return nil, fmt.Errorf("invalid actor id")
	}
	created, e := time.Parse(time.RFC3339Nano, r.CreatedAt)
	if e != nil {
		return nil, e
	}
	tutorialFlags, e := selection565TutorialFlags(r, completed)
	if e != nil {
		return nil, e
	}
	capacity := 241 + len(tutorialFlags)
	b := make([]byte, 0, capacity)
	u32 := func(v uint32) { b = binary.LittleEndian.AppendUint32(b, v) }
	u16 := func(v uint16) { b = binary.LittleEndian.AppendUint16(b, v) }
	b = append(b, 1)            // @0 framework status prefix (handler reads from @1)
	u32(0)                      // @1 handler log field, discarded
	u32(uint32(created.Unix())) // @5 unix timestamp
	u16(uint16(r.ID))           // @9 actorID
	u16(r.FatigueUsed)          // @11
	u16(r.Fatigue)              // @13
	u16(0)                      // @15
	b = append(b, 0)            // @17 premiumCount = 0
	u32(0)                      // @18 cash/cera
	for i := 0; i < 30; i++ {   // @22..201 thirty (u16,u32) quest slots
		u16(0xffff)
		u32(0)
	}
	// Live run5 read sequence after the slots: six u32, two u8, two u16,
	// one u8, one u16, two u8, one u32 (all zero on the empty-list path).
	for i := 0; i < 6; i++ {
		u32(0)
	}
	b = append(b, 0)                        // @226 flags prefix
	b = append(b, byte(len(tutorialFlags))) // @227 count
	b = append(b, tutorialFlags...)         // sorted distinct flags
	b = append(b, make([]byte, 7)...)       // options
	b = append(b, 0)                        // last-slot count
	b = append(b, 0)                        // extension prefix
	u32(0)                                  // extension count
	if len(b) != capacity {
		return nil, fmt.Errorf("selection565 length=%d, want %d", len(b), capacity)
	}
	return b, nil
}
