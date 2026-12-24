//go:build windows

package mempatch

import (
	"bytes"
	"encoding/binary"
	"fmt"
	"math"
)

// The native entry-stat importer maps wire movement to descriptor +0x2e0.
// Getter 147221be0 decodes that integer and combines it with native factors.
// Never reinterpret this base integer as a floating-point value.
type monsterMovementState struct {
	Original, Applied [4]uint32
	Percent           uint32
}
type monsterStatIdentity struct {
	MonsterIdentity
	Offset uint64
}

func nativeIntPair(value uint32) []byte {
	b := make([]byte, 8)
	stored := (value + 4) ^ 0x1f2a025c
	binary.LittleEndian.PutUint32(b, stored)
	binary.LittleEndian.PutUint32(b[4:], stored+value+0xc4)
	return b
}

func decodeNativeInt(b []byte) (uint32, error) {
	stored, guard := binary.LittleEndian.Uint32(b), binary.LittleEndian.Uint32(b[4:])
	value := (stored ^ 0x1f2a025c) - 4
	if (guard != 0 && guard != stored+value+0xc4) || value > math.MaxInt32 {
		return 0, fmt.Errorf("原生整数属性校验失败")
	}
	return value, nil
}

func (r *MonsterRuntime) ReconcileMovement(scene MonsterScene, percent uint32) error {
	return r.ReconcileNativeStat(scene, percent, 0x2e0)
}

// Only independently identified integer fields may use this path.
func (r *MonsterRuntime) ReconcileNativeStat(scene MonsterScene, percent uint32, offset uint64) error {
	return r.reconcileNativeStat(scene, percent, offset, nil)
}
func (r *MonsterRuntime) reconcileNativeStat(scene MonsterScene, percent uint32, offset uint64, perMonster map[MonsterIdentity]uint32) error {
	switch offset {
	case 0x2e0, 0x300, 0x348, 0x398, 0x3b8, 0x3a8, 0x3c8:
	default:
		return fmt.Errorf("未确认的原生属性偏移 %#x", offset)
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	if percent == 0 {
		percent = 100
	}
	if r.movement == nil {
		r.movement = make(map[monsterStatIdentity]*monsterMovementState)
	}
	live := make(map[MonsterIdentity]bool)
	var firstError error
	for _, monster := range scene.Monsters {
		id := monster.Identity
		appliedPercent := percent
		if specific, ok := perMonster[id]; ok {
			appliedPercent = specific
		}
		if appliedPercent == 0 && offset != 0x348 {
			appliedPercent = 100
		}
		live[id] = true
		statID := monsterStatIdentity{id, offset}
		state := r.movement[statID]
		if state != nil && state.Percent == appliedPercent {
			continue
		}
		var before [4][]byte
		var values [4]uint32
		var err error
		for layer := range before {
			before[layer], err = r.read(id.Actor+0x2368+uint64(layer)*0xc38+offset, 8)
			if err != nil {
				break
			}
			values[layer], err = decodeNativeInt(before[layer])
			if err != nil {
				break
			}
		}
		if err != nil {
			if firstError == nil {
				firstError = err
			}
			continue
		}
		if state == nil {
			state = &monsterMovementState{Original: values, Applied: values, Percent: 100}
			r.movement[statID] = state
		}
		if state.Percent == appliedPercent {
			continue
		}
		if values != state.Applied {
			if firstError == nil {
				firstError = fmt.Errorf("实体%d属性%#x被原生机制改变", id.Key&65535, offset)
			}
			continue
		}
		var after [4][]byte
		var next [4]uint32
		for layer := range after {
			v := uint64(state.Original[layer]) * uint64(appliedPercent) / 100
			if v > math.MaxInt32 {
				err = fmt.Errorf("原生整数属性倍率溢出")
				break
			}
			next[layer] = uint32(v)
			after[layer] = nativeIntPair(next[layer])
		}
		if err != nil {
			if firstError == nil {
				firstError = err
			}
			continue
		}
		written := 0
		for layer := range before {
			address := id.Actor + 0x2368 + uint64(layer)*0xc38 + offset
			if !r.identityValid(id) {
				err = fmt.Errorf("属性%#x写入前对象改变", offset)
				break
			}
			now, e := r.read(address, 8)
			if e != nil || !bytes.Equal(now, before[layer]) {
				err = fmt.Errorf("属性%#x源数据改变", offset)
				break
			}
			written++
			if err = writeProcessMemory(r.session.handle, address, after[layer]); err != nil {
				break
			}
			now, e = r.read(address, 8)
			if e != nil || !bytes.Equal(now, after[layer]) {
				err = fmt.Errorf("属性%#x写回校验失败", offset)
				break
			}
		}
		if err != nil {
			for layer := written - 1; layer >= 0 && r.identityValid(id); layer-- {
				address := id.Actor + 0x2368 + uint64(layer)*0xc38 + offset
				now, e := r.read(address, 8)
				if e == nil && bytes.Equal(now, after[layer]) {
					_ = writeProcessMemory(r.session.handle, address, before[layer])
				}
			}
			if firstError == nil {
				firstError = err
			}
		} else {
			state.Applied, state.Percent = next, appliedPercent
		}
	}
	for id := range r.movement {
		if id.Offset == offset && !live[id.MonsterIdentity] {
			delete(r.movement, id)
		}
	}
	return firstError
}
