//go:build windows

package mempatch

import (
	"bytes"
	"encoding/binary"
	"fmt"
	"math"
)

// Native script SET HITSTUN RESIST RATE calls 145d84000, which clamps
// actor+1970 to 0..100. Getter 145d6f090 combines that base with the
// state at actor+1978. Tick 1438babb0 uses state+38/+3c for its two
// progress durations, and state+40/+44 for live progress/time.
// Only bases/durations are modified; live progress and time are preserved.
type MonsterResistanceFactors struct{ Resistance, IncreaseTime, DecreaseTime uint32 }
type monsterResistanceState struct {
	Pointer           uint64
	Original, Applied [3]int32
	Rates             MonsterResistanceFactors
}

func resistanceTarget(original [3]int32, rate MonsterResistanceFactors) ([3]int32, error) {
	var out [3]int32
	if rate.IncreaseTime == 0 || rate.DecreaseTime == 0 {
		return out, fmt.Errorf("抗性时间倍率不能为0")
	}
	if original[0] < 0 || original[0] > 100 || original[1] < -1 || original[2] < -1 {
		return out, fmt.Errorf("抗性字段超出原生范围")
	}
	rates := [3]uint32{rate.Resistance, rate.IncreaseTime, rate.DecreaseTime}
	for i, base := range original {
		if base <= 0 {
			out[i] = base
			continue
		} // Preserve zero and disabled -1.
		v := int64(base) * int64(rates[i]) / 100
		if i == 0 && v > 100 {
			v = 100
		}
		if i > 0 && v == 0 {
			v = 1
		}
		if v > math.MaxInt32 {
			return out, fmt.Errorf("抗性时间倍率溢出")
		}
		out[i] = int32(v)
	}
	return out, nil
}

func (r *MonsterRuntime) ReconcileHitResistance(scene MonsterScene, small, boss MonsterResistanceFactors) error {
	if small.IncreaseTime == 0 || small.DecreaseTime == 0 || boss.IncreaseTime == 0 || boss.DecreaseTime == 0 {
		return fmt.Errorf("抗性时间倍率不能为0")
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.resistance == nil {
		r.resistance = make(map[MonsterIdentity]*monsterResistanceState)
	}
	live := make(map[MonsterIdentity]bool)
	for _, monster := range scene.Monsters {
		id := monster.Identity
		live[id] = true
		if !r.identityValid(id) {
			return fmt.Errorf("抗性写入前怪物身份改变")
		}
		rank, e := r.u(id.Actor+0x66c0, 4)
		if e != nil {
			return e
		}
		rate := MonsterResistanceFactors{100, 100, 100}
		switch rank {
		case 0, 1, 2:
			rate = small
		case 3, 8:
			rate = boss
		}
		state := r.resistance[id]
		if state == nil && rate == (MonsterResistanceFactors{100, 100, 100}) {
			continue
		}
		pointer, e := r.u(id.Actor+0x1978, 8)
		if e != nil {
			return e
		}
		if pointer < 65536 {
			return fmt.Errorf("实体%d抗性状态指针无效", id.Key&65535)
		}
		if state != nil && state.Pointer != pointer {
			return fmt.Errorf("实体%d抗性状态对象已更换，拒绝旧基准写入", id.Key&65535)
		}
		addresses := [3]uint64{id.Actor + 0x1970, pointer + 0x38, pointer + 0x3c}
		var before [3][]byte
		var current [3]int32
		for i, a := range addresses {
			before[i], e = r.read(a, 4)
			if e != nil {
				return e
			}
			current[i] = int32(binary.LittleEndian.Uint32(before[i]))
		}
		if state == nil {
			state = &monsterResistanceState{Pointer: pointer, Original: current, Applied: current, Rates: MonsterResistanceFactors{100, 100, 100}}
			r.resistance[id] = state
		}
		if state.Rates == rate {
			continue
		}
		if current != state.Applied {
			return fmt.Errorf("实体%d抗性配置被原生机制改变，拒绝覆盖", id.Key&65535)
		}
		next, e := resistanceTarget(state.Original, rate)
		if e != nil {
			return e
		}
		var after [3][]byte
		for i, v := range next {
			after[i] = make([]byte, 4)
			binary.LittleEndian.PutUint32(after[i], uint32(v))
		}
		valid := func() bool { p, e := r.u(id.Actor+0x1978, 8); return e == nil && p == pointer && r.identityValid(id) }
		written := 0
		for i, a := range addresses {
			if !valid() {
				e = fmt.Errorf("抗性写入时对象改变")
				break
			}
			b, readErr := r.read(a, 4)
			if readErr != nil || !bytes.Equal(b, before[i]) {
				e = fmt.Errorf("抗性写入时来源改变")
				break
			}
			written = i + 1
			if e = writeProcessMemory(r.session.handle, a, after[i]); e != nil {
				break
			}
			b, readErr = r.read(a, 4)
			if readErr != nil || !bytes.Equal(b, after[i]) {
				e = fmt.Errorf("抗性写回校验失败")
				break
			}
		}
		if e != nil {
			for i := written - 1; i >= 0 && valid(); i-- {
				b, readErr := r.read(addresses[i], 4)
				if readErr == nil && bytes.Equal(b, after[i]) {
					_ = writeProcessMemory(r.session.handle, addresses[i], before[i])
				}
			}
			return e
		}
		state.Applied = next
		state.Rates = rate
	}
	for id := range r.resistance {
		if !live[id] {
			delete(r.resistance, id)
		}
	}
	return nil
}
