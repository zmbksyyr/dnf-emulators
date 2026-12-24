package catalog

import "sort"

// SourceRoomPlan is the battle-room set a native raid entrance opens for one
// mode, together with the phase clock the source declares. The 开战 burst
// (NOTI572 room list, NOTI584 remaining time) is built from it, so the numbers
// a player sees come from the PVF rather than a Go table.
type SourceRoomPlan struct {
	EntrancePath string
	Mode         string
	PhaseTag     string
	Rooms        []uint32
	Timeout      uint32
	MinimumClear uint32
	CoinLimit    int32
	// StartDelay is how long the raid stays in the preparing state after the
	// start request before the active burst goes out.
	StartDelay uint32
}

// SourceRoomPlan resolves one mode of this entrance. 雾神 keeps its phase in
// the Asrahan script tree, 人造神纳波尔 and 雾岚黄昏战 in the generic [PHASE]
// sections, and 狄瑞吉 in the compiled CTP phase tree. A mode the source does
// not declare, or declares without battle rooms, reports false.
func (e RaidEntrance) SourceRoomPlan(mode string) (SourceRoomPlan, bool) {
	plan := SourceRoomPlan{EntrancePath: e.Path, Mode: mode}
	if e.Delezie != nil {
		return e.delezieRoomPlan(mode, plan)
	}
	if e.Asrahan != nil {
		phase := e.Asrahan.Normal
		if mode == "hard" {
			phase = e.Asrahan.Hard
		} else if mode != "normal" {
			return plan, false
		}
		plan.PhaseTag = "[PHASE]"
		plan.Rooms = asrahanRoomIDs(phase.Dungeons)
		plan.Timeout = phase.TimeoutSeconds
		plan.MinimumClear = phase.MinimumClear
		plan.CoinLimit = int32(phase.CoinLimit)
		plan.StartDelay = e.Asrahan.StartDelaySeconds
		return plan, len(plan.Rooms) > 0
	}
	if e.SourceRules != nil {
		phases, ok := e.SourceRules.Modes[mode]
		if !ok {
			return plan, false
		}
		plan.StartDelay = e.SourceRules.StartDelaySeconds
		if mode == "hard" {
			plan.Timeout = e.SourceRules.HardTimeoutSeconds
			// A hard clock the source never declared is not a zero clock:
			// 人造神纳波尔 declares only [PHASE TIME OVER] 9999, and publishing
			// 0 there means the client gets no countdown frame at all.
			if !e.SourceRules.HardTimeoutDeclared {
				plan.Timeout = e.SourceRules.TimeoutSeconds
			}
		} else {
			plan.Timeout = e.SourceRules.TimeoutSeconds
		}
		for _, p := range phases {
			if rooms := asrahanRoomIDs(p.Dungeons); len(rooms) > 0 {
				plan.PhaseTag = p.Tag
				plan.Rooms = rooms
				plan.MinimumClear = p.MinimumClear
				plan.CoinLimit = p.CoinLimit
				return plan, true
			}
		}
	}
	return plan, false
}

// delezieRoomPlan reads the mode's own [PHASE] tree. The room list, the
// qualification and the coin limit live in that block; the opening clock is a
// header declaration shared by every mode, so it is taken from the rules
// header rather than the mode table. Which modes a channel exposes was already
// decided by ModeForChannel when the team was created, so the plan resolves
// the mode table itself and nothing else.
func (e RaidEntrance) delezieRoomPlan(mode string, plan SourceRoomPlan) (SourceRoomPlan, bool) {
	difficulty, err := delezieDifficulty(mode)
	if err != nil {
		return plan, false
	}
	rules := e.Delezie
	m := rules.Modes[difficulty]
	if m == nil || len(m.Phases) == 0 {
		return plan, false
	}
	for _, p := range m.Phases {
		ids := make([]uint32, 0, len(p.Dungeons))
		for id := range p.Dungeons {
			ids = append(ids, id)
		}
		if len(ids) == 0 {
			continue
		}
		sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
		plan.PhaseTag = "[PHASE]"
		plan.Rooms = ids
		plan.Timeout = rules.PhaseTimeOverSeconds
		plan.StartDelay = rules.StartDelaySeconds
		plan.MinimumClear = p.MinimumClear
		plan.CoinLimit = p.CoinLimit
		return plan, true
	}
	return plan, false
}

func asrahanRoomIDs(dungeons map[uint32]AsrahanDungeon) []uint32 {
	if len(dungeons) == 0 {
		return nil
	}
	ids := make([]uint32, 0, len(dungeons))
	for id := range dungeons {
		ids = append(ids, id)
	}
	sort.Slice(ids, func(i, j int) bool { return ids[i] < ids[j] })
	return ids
}
