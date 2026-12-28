//go:build windows

package mempatch

import (
	"bytes"
	"encoding/binary"
	"fmt"
	"math"
)

// 145db41d0 consumes the per-actor 8670 vector as action cooldown duration,
// then subtracts native elapsed time from 87b0 timers. Never edit timer state,
// forced deadlines (87c8/9830), or special-script cooldowns (9ab8/a470).
type monsterCooldownState struct {
	Begin, End, ActionBegin, ActionEnd uint64
	Original, Applied                  []int32
	Percent                            uint32
}

func acceleratedDuration(original int32, percent uint32) (int32, error) {
	if percent == 0 || original < -1 {
		return 0, fmt.Errorf("冷却原值或倍率无效")
	}
	if original <= 0 {
		return original, nil
	}
	v := int64(original) * 100 / int64(percent)
	if v < 1 {
		v = 1
	}
	if v > math.MaxInt32 {
		return 0, fmt.Errorf("冷却时长溢出")
	}
	return int32(v), nil
}
func (r *MonsterRuntime) cooldownVector(id MonsterIdentity) (begin, end, ab, ae uint64, err error) {
	begin, err = r.u(id.Actor+0x8670, 8)
	if err != nil {
		return
	}
	end, err = r.u(id.Actor+0x8678, 8)
	if err != nil {
		return
	}
	ab, err = r.u(id.Actor+0x7658, 8)
	if err != nil {
		return
	}
	ae, err = r.u(id.Actor+0x7660, 8)
	if err != nil {
		return
	}
	if end < begin || (end-begin)%4 != 0 || end-begin > 4096*4 || ae < ab || (ae-ab)%0x68 != 0 || (end-begin)/4 > (ae-ab)/0x68 {
		err = fmt.Errorf("动作冷却向量范围无效")
		return
	}
	if end != begin && (begin < 65536 || ab < 65536) {
		err = fmt.Errorf("动作冷却向量指针无效")
	}
	return
}
func (r *MonsterRuntime) ReconcileSkillCooldown(scene MonsterScene, small, boss uint32) error {
	if small == 0 || boss == 0 {
		return fmt.Errorf("冷却加速倍率不能为0")
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.cooldown == nil {
		r.cooldown = make(map[MonsterIdentity]*monsterCooldownState)
	}
	live := make(map[MonsterIdentity]bool)
	for _, monster := range scene.Monsters {
		id := monster.Identity
		live[id] = true
		if !r.identityValid(id) {
			return fmt.Errorf("冷却对象身份改变")
		}
		rank, e := r.u(id.Actor+0x66c0, 4)
		if e != nil {
			return e
		}
		percent := uint32(100)
		switch rank {
		case 0, 1, 2:
			percent = small
		case 3, 8:
			percent = boss
		}
		state := r.cooldown[id]
		if state == nil && percent == 100 {
			continue
		}
		begin, end, ab, ae, e := r.cooldownVector(id)
		if e != nil {
			return e
		}
		if state != nil && (state.Begin != begin || state.End != end || state.ActionBegin != ab || state.ActionEnd != ae) {
			return fmt.Errorf("冷却向量已替换，拒绝写旧对象")
		}
		if begin == end {
			continue
		}
		before, e := r.read(begin, int(end-begin))
		if e != nil {
			return e
		}
		if state == nil {
			state = &monsterCooldownState{Begin: begin, End: end, ActionBegin: ab, ActionEnd: ae, Percent: 100}
			for i := 0; i < len(before); i += 4 {
				v := int32(binary.LittleEndian.Uint32(before[i:]))
				if v < -1 {
					return fmt.Errorf("冷却时长不符合原生范围")
				}
				state.Original = append(state.Original, v)
				state.Applied = append(state.Applied, v)
			}
			r.cooldown[id] = state
		}
		if state.Percent == percent {
			continue
		}
		after := make([]byte, len(before))
		targets := make([]int32, len(state.Original))
		for i, original := range state.Original {
			if int32(binary.LittleEndian.Uint32(before[i*4:])) != state.Applied[i] {
				return fmt.Errorf("原生冷却配置改变，拒绝覆盖")
			}
			targets[i], e = acceleratedDuration(original, percent)
			if e != nil {
				return e
			}
			binary.LittleEndian.PutUint32(after[i*4:], uint32(targets[i]))
		}
		b2, e2, a2, a3, e := r.cooldownVector(id)
		if e != nil {
			return e
		}
		if !r.identityValid(id) || b2 != begin || e2 != end || a2 != ab || a3 != ae {
			return fmt.Errorf("冷却写入前向量改变")
		}
		now, e := r.read(begin, len(before))
		if e != nil {
			return e
		}
		if !bytes.Equal(now, before) {
			return fmt.Errorf("冷却写入前配置改变")
		}
		writeErr := writeProcessMemory(r.session.handle, begin, after)
		now, e = r.read(begin, len(after))
		if writeErr != nil || e != nil || !bytes.Equal(now, after) {
			if e == nil && bytes.Equal(now, after) && r.identityValid(id) {
				b2, e2, a2, a3, ve := r.cooldownVector(id)
				if ve == nil && b2 == begin && e2 == end && a2 == ab && a3 == ae {
					_ = writeProcessMemory(r.session.handle, begin, before)
				}
			}
			return fmt.Errorf("冷却写入/回读失败: write=%v read=%v", writeErr, e)
		}
		state.Applied = targets
		state.Percent = percent
	}
	for id := range r.cooldown {
		if !live[id] {
			delete(r.cooldown, id)
		}
	}
	return nil
}
