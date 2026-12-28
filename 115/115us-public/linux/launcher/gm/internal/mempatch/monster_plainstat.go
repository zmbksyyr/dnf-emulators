//go:build windows

package mempatch

// monster_plainstat.go —— 「明文 32 位整数」四层写入器。
//
// 背景（2026-10-03 实测）：AI 计时块里的 actor+0x76a0 / +0x76a4 是**明文** dword，
// 不是受保护属性 —— 证据：raw 直接就是 -1(0xFFFFFFFF) / 1603 / 882 / 221 这类合理值，
// 而受保护编码的 raw 会是 0x1f2a… 那一族。
//   +0x76a4 = 每类怪不同、全程恒定（1603 ≈ 1.6s / 882 ≈ 0.88s / -1）⇒ 像"攻击等待(毫秒)"
//   +0x76a0 = 同理（221 / 359 / -1）⇒ 像"索敌范围/另一项参数"
// 依据见 docs/AI字段定位-阶段成果-20261003.md 与验证记录.md。
//
// 写入纪律与受保护版本一致：写前校验原值、写后回读、失败回滚，身份改变即放弃。

import (
	"bytes"
	"encoding/binary"
	"fmt"
	"math"
)

// plainStatWhitelist 允许用本写入器修改的偏移（必须是**明文** dword）。
// No plain AI field has a verified semantic mapping and address model yet.
// Observations use actor-relative offsets, whereas the writer below uses
// descriptor-relative offsets. Keep writes disabled until both are proved.
var plainStatWhitelist = map[uint64]string{}

// ReconcilePlainStat 按倍率调整四层里的某个明文整数属性。
// invert=true 时表示"倍率越大值越小"（用于攻击等待：界面语义是 2 倍=等待减半）。
func (r *MonsterRuntime) ReconcilePlainStat(scene MonsterScene, percent uint32, offset uint64, invert bool) error {
	if _, ok := plainStatWhitelist[offset]; !ok {
		return fmt.Errorf("未确认的明文属性偏移 %#x", offset)
	}
	if percent == 0 {
		percent = 100
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.plain == nil {
		r.plain = make(map[monsterStatIdentity]*plainStatState)
	}
	live := make(map[MonsterIdentity]bool)
	var firstError error
	for _, monster := range scene.Monsters {
		id := monster.Identity
		live[id] = true
		key := monsterStatIdentity{id, offset}
		state := r.plain[key]
		var before [4][]byte
		var values [4]uint32
		var err error
		for layer := range before {
			before[layer], err = r.read(id.Actor+0x2368+uint64(layer)*0xc38+offset, 4)
			if err != nil {
				break
			}
			values[layer] = binary.LittleEndian.Uint32(before[layer])
		}
		if err != nil {
			if firstError == nil {
				firstError = err
			}
			continue
		}
		if state == nil {
			state = &plainStatState{Original: values, Applied: values, Percent: 100}
			r.plain[key] = state
			if percent == 100 {
				continue
			}
		}
		if state.Percent == percent {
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
			base := int64(state.Original[layer])
			if base < 0 {
				base = 0 // -1 = "无等待"，按 0 处理后再乘，避免负数放大
			}
			var v int64
			if invert {
				if percent == 0 {
					v = base
				} else {
					v = base * 100 / int64(percent) // 倍率越大 → 等待越短
				}
			} else {
				v = base * int64(percent) / 100
			}
			if v > math.MaxInt32 {
				v = math.MaxInt32
			}
			next[layer] = uint32(v)
			buf := make([]byte, 4)
			binary.LittleEndian.PutUint32(buf, next[layer])
			after[layer] = buf
		}
		written := 0
		for layer := range before {
			address := id.Actor + 0x2368 + uint64(layer)*0xc38 + offset
			if !r.identityValid(id) {
				err = fmt.Errorf("属性%#x写入前对象改变", offset)
				break
			}
			now, e := r.read(address, 4)
			if e != nil || !bytes.Equal(now, before[layer]) {
				err = fmt.Errorf("属性%#x源数据改变", offset)
				break
			}
			written++
			if err = writeProcessMemory(r.session.handle, address, after[layer]); err != nil {
				break
			}
			now, e = r.read(address, 4)
			if e != nil || !bytes.Equal(now, after[layer]) {
				err = fmt.Errorf("属性%#x写回校验失败", offset)
				break
			}
		}
		if err != nil {
			for layer := written - 1; layer >= 0 && r.identityValid(id); layer-- {
				address := id.Actor + 0x2368 + uint64(layer)*0xc38 + offset
				now, e := r.read(address, 4)
				if e == nil && bytes.Equal(now, after[layer]) {
					_ = writeProcessMemory(r.session.handle, address, before[layer])
				}
			}
			if firstError == nil {
				firstError = err
			}
		} else {
			state.Applied, state.Percent = next, percent
		}
	}
	for k := range r.plain {
		if k.Offset == offset && !live[k.MonsterIdentity] {
			delete(r.plain, k)
		}
	}
	return firstError
}

type plainStatState struct {
	Original, Applied [4]uint32
	Percent           uint32
}

// ReadPlainStat 读某只怪四层里指定明文属性的值（取第 0 层，四层应一致）。
func (r *MonsterRuntime) ReadPlainStat(m MonsterSnapshot, offset uint64) (uint32, error) {
	b, err := r.read(m.Identity.Actor+0x2368+offset, 4)
	if err != nil {
		return 0, err
	}
	return uint32(b[0]) | uint32(b[1])<<8 | uint32(b[2])<<16 | uint32(b[3])<<24, nil
}
