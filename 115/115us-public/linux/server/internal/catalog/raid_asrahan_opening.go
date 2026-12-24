package catalog

import "fmt"

// AsrahanOpeningPlan projects the scalar initialization and door declarations
// of the first two native events. It is not the boss/mechanism interpreter.
type AsrahanOpeningPlan struct {
	Symbols         map[uint32]int32
	OpenRooms       []uint32
	DeferredEffects []string
}

func (r *AsrahanRaidRules) OpeningPlan(hard bool) (AsrahanOpeningPlan, error) {
	out := AsrahanOpeningPlan{Symbols: map[uint32]int32{}}
	if r == nil {
		return out, fmt.Errorf("Asrahan opening rules missing")
	}
	phase := r.Normal
	if hard {
		phase = r.Hard
	}
	program, err := CompileAsrahanPhase(r, phase)
	if err != nil {
		return out, err
	}
	if len(program) < 2 {
		return out, fmt.Errorf("Asrahan opening events missing")
	}
	first, floor := program[0].Trigger, program[1].Trigger
	if len(first) != 1 || first[0].Op != "[IF]" || len(first[0].Args) != 2 || first[0].Args[0].Text != "[1PHASE INIT]" || first[0].Args[1].Value != 0 ||
		len(floor) != 2 || floor[0].Op != "[ON CHANGE SYMBOL]" || floor[0].Args[0].Text != "[FLOOR]" || floor[1].Op != "[IF]" || len(floor[1].Args) != 2 || floor[1].Args[0].Text != "[FLOOR]" || floor[1].Args[1].Value != 1 {
		return out, fmt.Errorf("Asrahan opening trigger contract changed")
	}
	for _, id := range r.Symbols {
		out.Symbols[id] = 0
	}
	for _, event := range program[:2] {
		for _, action := range event.Behavior {
			switch action.Op {
			case "[SET]":
				if len(action.Args) != 2 {
					return out, fmt.Errorf("unbound opening assignment")
				}
				out.Symbols[r.Symbols[action.Args[0].Text]] = action.Args[1].Value
			case "[ASSIGN]":
				out.Symbols[r.Symbols[action.Args[0].Text]] = out.Symbols[r.Symbols[action.Args[1].Text]]
			case "[SET DUNGEON STATE]":
				if action.Args[1].Text != "open" {
					return out, fmt.Errorf("unbound opening door state")
				}
				out.OpenRooms = append(out.OpenRooms, uint32(action.Args[0].Value))
			default:
				out.DeferredEffects = append(out.DeferredEffects, action.Op)
			}
		}
	}
	return out, nil
}
