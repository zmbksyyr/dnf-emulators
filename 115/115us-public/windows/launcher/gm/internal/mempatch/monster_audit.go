//go:build windows

package mempatch

import (
	"encoding/binary"
	"fmt"
	"math"
)

type NativeMonsterAudit struct {
	Entity     uint32                 `json:"entity"`
	Actor      string                 `json:"actor"`
	Rank       uint32                 `json:"rank"`
	HP         [4]uint64              `json:"hpBase"`
	CurrentHP  uint64                 `json:"currentHp"`
	HPLayers   [4]NativeHPLayerAudit  `json:"hpComputedLayers"`
	Stats      map[string][4]uint32   `json:"stats"`
	Errors     []string               `json:"errors,omitempty"`
	Resistance *NativeResistanceAudit `json:"resistance,omitempty"`
	Cooldown   *NativeCooldownAudit   `json:"cooldown,omitempty"`
	AI         map[string]int32       `json:"ai,omitempty"`
}

type NativeCooldownAudit struct {
	Durations []int32 `json:"durations"`
	Error     string  `json:"error,omitempty"`
}

type NativeResistanceAudit struct {
	Base         int32   `json:"base"`
	State        string  `json:"state"`
	IncreaseTime int32   `json:"increaseTime"`
	DecreaseTime int32   `json:"decreaseTime"`
	Progress     float32 `json:"progress"`
	LastTick     int32   `json:"lastTick"`
}

// Audit reads only verified actor objects and bounded integer fields.
func (r *MonsterRuntime) Audit(scene MonsterScene) []NativeMonsterAudit {
	r.mu.Lock()
	defer r.mu.Unlock()
	rows := make([]NativeMonsterAudit, 0, len(scene.Monsters))
	for _, monster := range scene.Monsters {
		id := monster.Identity
		if !r.identityValid(id) {
			continue
		}
		row := NativeMonsterAudit{Entity: id.Key & 65535, Actor: fmt.Sprintf("%#x", id.Actor), HP: monster.Bases, CurrentHP: monster.Current, Stats: map[string][4]uint32{}}
		for layer := range row.HPLayers {
			h, e := r.hpLayer(id, layer, monster.Bases[layer])
			if e != nil {
				row.Errors = append(row.Errors, fmt.Sprintf("HP layer%d: %v", layer, e))
			} else {
				row.HPLayers[layer] = h
			}
		}
		row.Cooldown = &NativeCooldownAudit{}
		if begin, end, _, _, e := r.cooldownVector(id); e != nil {
			row.Cooldown.Error = e.Error()
		} else if end > begin {
			if data, e := r.read(begin, int(end-begin)); e != nil {
				row.Cooldown.Error = e.Error()
			} else {
				for i := 0; i < len(data); i += 4 {
					row.Cooldown.Durations = append(row.Cooldown.Durations, int32(binary.LittleEndian.Uint32(data[i:])))
				}
			}
		}
		row.AI = make(map[string]int32)
		for _, f := range []struct {
			name   string
			offset uint64
		}{{"attackWaitBase", 0x75ac}, {"attackWaitBonus", 0x2368 + 3*0xc38 + 0xc28}, {"nativeTimingRawA", 0x75b0}, {"nativeTimingRawB", 0x75b4}, {"thinkTerm", 0x7614}} {
			if v, e := r.u(id.Actor+f.offset, 4); e == nil {
				row.AI[f.name] = int32(v)
			}
		}
		if value, e := r.u(id.Actor+0x10b0, 8); e == nil {
			if value != 0 {
				row.AI["nativeWarlikeBypass"] = 1
			} else {
				row.AI["nativeWarlikeBypass"] = 0
			}
		}
		for _, field := range []struct {
			name   string
			offset uint64
		}{{"sight", 0x8dcc}, {"backVision", 0x8dd0}, {"warlikeBase", 0x8dc0}, {"warlikeSecond", 0x8dc4}, {"warlikeTimer", 0x8dc8}, {"warlikeBonus", 0x2368 + 3*0xc38 + 0xc2c}} {
			if v, e := r.u(id.Actor+field.offset, 4); e == nil {
				row.AI[field.name] = int32(v)
			}
		}
		base, baseErr := r.u(id.Actor+0x1970, 4)
		pointer, pointerErr := r.u(id.Actor+0x1978, 8)
		if baseErr == nil && pointerErr == nil && pointer >= 65536 {
			data, readErr := r.read(pointer+0x38, 16)
			if readErr == nil {
				row.Resistance = &NativeResistanceAudit{Base: int32(base), State: fmt.Sprintf("%#x", pointer), IncreaseTime: int32(binary.LittleEndian.Uint32(data)), DecreaseTime: int32(binary.LittleEndian.Uint32(data[4:])), Progress: math.Float32frombits(binary.LittleEndian.Uint32(data[8:])), LastTick: int32(binary.LittleEndian.Uint32(data[12:]))}
			}
		}
		rank, err := r.u(id.Actor+0x66c0, 4)
		if err == nil {
			row.Rank = uint32(rank)
		} else {
			row.Errors = append(row.Errors, err.Error())
		}
		for _, field := range []struct {
			Name   string
			Offset uint64
		}{{"movement", 0x2e0}, {"attackSpeed", 0x300}, {"hitRecovery", 0x348}, {"physicalAttack", 0x398}, {"magicalAttack", 0x3b8}, {"physicalDefense", 0x3a8}, {"magicalDefense", 0x3c8}} {
			var values [4]uint32
			valid := true
			for layer := range values {
				b, e := r.read(id.Actor+0x2368+uint64(layer)*0xc38+field.Offset, 8)
				if e != nil {
					valid = false
					row.Errors = append(row.Errors, field.Name+": "+e.Error())
					break
				}
				values[layer], e = decodeNativeInt(b)
				if e != nil {
					valid = false
					row.Errors = append(row.Errors, field.Name+": "+e.Error())
					break
				}
			}
			if valid {
				row.Stats[field.Name] = values
			}
		}
		rows = append(rows, row)
		if len(rows) >= 64 {
			break
		}
	}
	return rows
}
