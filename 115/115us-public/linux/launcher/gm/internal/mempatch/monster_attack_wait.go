//go:build windows

package mempatch

import (
	"bytes"
	"encoding/binary"
	"fmt"
	"math"
)

// 145db2930 reads actor+75ac + descriptor3+c28. 145dc36e0 schedules
// next attempt using elapsed clock + wait + random%(int(wait*0.2)).
// Preserve a minimum effective 5 to prevent modulo-zero, leave think term alone.
func attackWaitTarget(original, bonus int32, percent uint32) (int32, error) {
	if percent == 0 || original < -1 {
		return 0, fmt.Errorf("攻击等待原值或倍率无效")
	}
	if percent == 100 || original <= 0 {
		return original, nil
	}
	if int64(original)+int64(bonus) < 5 {
		return 0, fmt.Errorf("原生有效等待不满足安全下限")
	}
	v := int64(original) * 100 / int64(percent)
	minimum := int64(5) - int64(bonus)
	if minimum < 1 {
		minimum = 1
	}
	if v < minimum {
		v = minimum
	}
	if v > math.MaxInt32 || v+int64(bonus) > math.MaxInt32 {
		return 0, fmt.Errorf("攻击等待时长溢出")
	}
	return int32(v), nil
}

type monsterAttackWaitState struct {
	Original, Applied int32
	Percent           uint32
}

func (r *MonsterRuntime) ReconcileAttackWait(scene MonsterScene, small, boss uint32) error {
	if small == 0 || boss == 0 {
		return fmt.Errorf("攻击等待倍率不能为0")
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.attackWait == nil {
		r.attackWait = make(map[MonsterIdentity]*monsterAttackWaitState)
	}
	live := make(map[MonsterIdentity]bool)
	for _, monster := range scene.Monsters {
		id := monster.Identity
		live[id] = true
		if !r.identityValid(id) {
			return fmt.Errorf("攻击等待写入前怪物身份改变")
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
		state := r.attackWait[id]
		if state == nil && percent == 100 {
			continue
		}
		flags, e := r.u(id.Actor+0x15c, 4)
		if e != nil {
			return e
		}
		if flags&0x211 != 0x211 {
			return fmt.Errorf("实体%d未通过原生怪物攻击等待类型检查", id.Key&65535)
		}
		address := id.Actor + 0x75ac
		before, e := r.read(address, 4)
		if e != nil {
			return e
		}
		value := int32(binary.LittleEndian.Uint32(before))
		if value < -1 {
			return fmt.Errorf("攻击等待基础值超出预期范围")
		}
		if state == nil {
			state = &monsterAttackWaitState{Original: value, Applied: value, Percent: 100}
			r.attackWait[id] = state
		}
		bonusRaw, e := r.u(id.Actor+0x2368+3*0xc38+0xc28, 4)
		if e != nil {
			return e
		}
		bonus := int32(bonusRaw)
		next, e := attackWaitTarget(state.Original, bonus, percent)
		if e != nil {
			return e
		}
		if state.Percent == percent && state.Applied == next {
			continue
		}
		if value != state.Applied {
			return fmt.Errorf("原生攻击等待配置改变，拒绝覆盖")
		}
		after := make([]byte, 4)
		binary.LittleEndian.PutUint32(after, uint32(next))
		if !r.identityValid(id) {
			return fmt.Errorf("攻击等待写入时对象改变")
		}
		now, e := r.read(address, 4)
		if e != nil {
			return e
		}
		if !bytes.Equal(now, before) {
			return fmt.Errorf("攻击等待写入时来源改变")
		}
		bonusNow, e := r.u(id.Actor+0x2368+3*0xc38+0xc28, 4)
		if e != nil {
			return e
		}
		if bonusNow != bonusRaw {
			return fmt.Errorf("攻击等待修正值改变")
		}
		writeErr := writeProcessMemory(r.session.handle, address, after)
		now, e = r.read(address, 4)
		if writeErr != nil || e != nil || !bytes.Equal(now, after) {
			if r.identityValid(id) && e == nil && bytes.Equal(now, after) {
				_ = writeProcessMemory(r.session.handle, address, before)
			}
			return fmt.Errorf("攻击等待写入/回读失败: write=%v read=%v", writeErr, e)
		}
		state.Applied = next
		state.Percent = percent
	}
	for id := range r.attackWait {
		if !live[id] {
			delete(r.attackWait, id)
		}
	}
	return nil
}
