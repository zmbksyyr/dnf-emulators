//go:build windows

package mempatch

import (
	"bytes"
	"encoding/binary"
	"fmt"
	"math"
)

// CHANGE MONSTER VISION -> 140d742b0 -> 1450be600(type check)
// -> 145db2a60(actor+8980) -> embedded+44c. Per-actor plain int,
// not a pointer shared between monsters, and not a descriptor field.
type monsterSightState struct {
	Original, Applied int32
	Percent           uint32
}

func (r *MonsterRuntime) ReconcileSight(scene MonsterScene, small, boss uint32) error {
	if small == 0 || boss == 0 {
		return fmt.Errorf("视野倍率不能为0")
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.sight == nil {
		r.sight = make(map[MonsterIdentity]*monsterSightState)
	}
	live := make(map[MonsterIdentity]bool)
	for _, monster := range scene.Monsters {
		id := monster.Identity
		live[id] = true
		if !r.identityValid(id) {
			return fmt.Errorf("视野写入前怪物身份改变")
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
		state := r.sight[id]
		if state == nil && percent == 100 {
			continue
		}
		flags, e := r.u(id.Actor+0x15c, 4)
		if e != nil {
			return e
		}
		if flags&0x211 != 0x211 {
			return fmt.Errorf("实体%d未通过原生怪物视野类型检查", id.Key&65535)
		}
		address := id.Actor + 0x8dcc
		before, e := r.read(address, 4)
		if e != nil {
			return e
		}
		value := int32(binary.LittleEndian.Uint32(before))
		if value < -1 {
			return fmt.Errorf("视野基础值超出预期范围")
		}
		if state == nil {
			state = &monsterSightState{Original: value, Applied: value, Percent: 100}
			r.sight[id] = state
		}
		if state.Percent == percent {
			continue
		}
		if value != state.Applied {
			return fmt.Errorf("原生视野配置改变，拒绝覆盖")
		}
		next := state.Original
		if next > 0 {
			v := int64(next) * int64(percent) / 100
			if v > math.MaxInt32 {
				return fmt.Errorf("视野倍率溢出")
			}
			next = int32(v)
		}
		after := make([]byte, 4)
		binary.LittleEndian.PutUint32(after, uint32(next))
		if !r.identityValid(id) {
			return fmt.Errorf("视野写入时对象改变")
		}
		now, e := r.read(address, 4)
		if e != nil {
			return e
		}
		if !bytes.Equal(now, before) {
			return fmt.Errorf("视野写入时来源改变")
		}
		writeErr := writeProcessMemory(r.session.handle, address, after)
		now, e = r.read(address, 4)
		if writeErr != nil || e != nil || !bytes.Equal(now, after) {
			if r.identityValid(id) && e == nil && bytes.Equal(now, after) {
				_ = writeProcessMemory(r.session.handle, address, before)
			}
			return fmt.Errorf("视野写入/回读失败: write=%v read=%v", writeErr, e)
		}
		state.Applied = next
		state.Percent = percent
	}
	for id := range r.sight {
		if !live[id] {
			delete(r.sight, id)
		}
	}
	return nil
}
