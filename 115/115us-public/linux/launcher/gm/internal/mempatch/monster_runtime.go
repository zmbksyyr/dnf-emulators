//go:build windows

package mempatch

import (
	"bytes"
	"encoding/binary"
	"fmt"
	"math"
	"sync"
	"syscall"
	"unsafe"
)

// MonsterRuntime operates on verified type-3 entities, without modifying code.
// Original and last-applied values are kept separately to avoid compounding.
type MonsterRuntime struct {
	mu         sync.Mutex
	session    *Session
	entries    map[MonsterIdentity]*monsterHPState
	movement   map[monsterStatIdentity]*monsterMovementState
	plain      map[monsterStatIdentity]*plainStatState
	resistance map[MonsterIdentity]*monsterResistanceState
	sight      map[MonsterIdentity]*monsterSightState
	warlike    map[MonsterIdentity]*monsterWarlikeState
	cooldown   map[MonsterIdentity]*monsterCooldownState
	attackWait map[MonsterIdentity]*monsterAttackWaitState
	owner      syscall.Handle
}
type MonsterIdentity struct {
	Scene, Manager, Node, Control, Actor, VTable uint64
	Key                                          uint32
}
type MonsterSnapshot struct {
	Identity MonsterIdentity
	Bases    [4]uint64
	Current  uint64
	Rank     uint32 // 原生品级（actor+0x66c0）：0/1/2 = 小怪，3/8 = BOSS
}
type MonsterScene struct {
	Scene     uint64
	DungeonID uint32
	Monsters  []MonsterSnapshot
}
type monsterHPState struct {
	Original, Applied [4]uint64
	Percent           uint32
}
type MonsterRuntimeResult struct {
	DungeonID uint32   `json:"dungeonId"`
	Monsters  int      `json:"monsters"`
	Applied   int      `json:"applied"`
	Tracked   int      `json:"tracked"`
	Warnings  []string `json:"warnings,omitempty"`
}

// NewMonsterRuntimeReadOnly 只读观察用：**不抢进程互斥锁**（因此可以和实时执行器并存），
// 但仍执行同一套原生指纹校验。观察器只读内存，不写入任何字节。
func NewMonsterRuntimeReadOnly(pid uint32) (*MonsterRuntime, error) {
	return newMonsterRuntime(pid, false)
}

func NewMonsterRuntime(pid uint32) (*MonsterRuntime, error) {
	return newMonsterRuntime(pid, true)
}

func newMonsterRuntime(pid uint32, claim bool) (*MonsterRuntime, error) {
	var owner syscall.Handle
	if claim {
		var err error
		owner, err = claimMonsterProcess(pid)
		if err != nil {
			return nil, err
		}
	}
	s, err := AttachRaw(pid)
	if err != nil {
		syscall.CloseHandle(owner)
		return nil, err
	}
	r := &MonsterRuntime{session: s, entries: make(map[MonsterIdentity]*monsterHPState), movement: make(map[monsterStatIdentity]*monsterMovementState), plain: make(map[monsterStatIdentity]*plainStatState), owner: owner}
	checks := []struct {
		va   uint64
		code []byte
	}{
		{0x145c199c0, []byte{0x48, 0x83, 0xec, 0x28, 0x48, 0x8b, 0x01, 0xba, 0x03, 0, 0, 0, 0xff, 0x90, 0xc8, 0x12, 0, 0, 0x48, 0x8b, 0xc8, 0x33, 0xd2, 0x48, 0x83, 0xc4, 0x28, 0xe9, 0x60, 0x74, 0x60, 0x01}},
		{0x147220e40, []byte{0x40, 0x53, 0x56, 0x57, 0x48, 0x83, 0xec, 0x30, 0x0f, 0xb6, 0xda, 0x0f, 0x29, 0x74, 0x24, 0x20, 0x48, 0x8d, 0x54, 0x24, 0x60, 0x48, 0x8b, 0xf9, 0xe8, 0x53, 0x12, 0xc7, 0xff, 0x48, 0x8b, 0x74}},
		{0x14721faa0, []byte{0x48, 0x89, 0x5c, 0x24, 0x10, 0x57, 0x48, 0x83, 0xec, 0x40, 0x48, 0x8b, 0xda, 0x48, 0x8b, 0xf9, 0x41, 0x83, 0xf8, 0x04, 0x74, 0x1f, 0x4d, 0x63, 0xc0, 0x42, 0x8b, 0x04, 0xc2, 0x89, 0x01, 0x42}},
		{0x145c14140, []byte{0x48, 0x63, 0xc2, 0x48, 0x69, 0xd0, 0x38, 0x0c, 0, 0, 0x48, 0x8d, 0x81, 0x68, 0x23, 0, 0, 0x48, 0x03, 0xc2, 0xc3}},
		{0x145c14120, []byte{0x48, 0x8d, 0x81, 0x48, 0x54, 0, 0, 0xc3}},
		{0x142e0a3e0, []byte{0x48, 0x8b, 0x81, 0x20, 1, 0, 0, 0xc3}},
		{0x146d34370, []byte{0x8b, 0x81, 0x58, 0xef, 0x57, 0, 0xc3}},
		{0x145c1a900, []byte{0x8b, 0x81, 0xc0, 0x66, 0, 0, 0xc3}},
		{0x145d84000, []byte{0x33, 0xc0, 0x85, 0xd2, 0x0f, 0x49, 0xc2, 0xba, 0x64, 0, 0, 0, 0x3b, 0xc2, 0x0f, 0x4d, 0xc2, 0x89, 0x81, 0x70, 0x19, 0, 0, 0xc3}},
		{0x145d6f090, []byte{0x8b, 0x91, 0x70, 0x19, 0, 0, 0x48, 0x8b, 0x89, 0x78, 0x19, 0, 0, 0xe9, 0xce, 0xba, 0xb4, 0xfd}},
		{0x145db4b40, []byte{0x40, 0x53, 0x48, 0x83, 0xec, 0x20, 0x48, 0x8b, 0x1, 0xba, 0x3, 0x0, 0x0, 0x0, 0x8b, 0x99, 0xc0, 0x8d, 0x0, 0x0, 0xff, 0x90, 0xc8, 0x12, 0x0, 0x0, 0x8b, 0x80, 0x2c, 0xc, 0x0, 0x0, 0x3, 0xc3, 0x48, 0x83, 0xc4, 0x20, 0x5b, 0xc3}},
		{0x145db2930, []byte{0x40, 0x53, 0x48, 0x83, 0xec, 0x20, 0x48, 0x8b, 0x1, 0xba, 0x3, 0x0, 0x0, 0x0, 0x8b, 0x99, 0xac, 0x75, 0x0, 0x0, 0xff, 0x90, 0xc8, 0x12, 0x0, 0x0, 0x8b, 0x80, 0x28, 0xc, 0x0, 0x0, 0x3, 0xc3, 0x48, 0x83, 0xc4, 0x20, 0x5b, 0xc3}},
		{0x145db41d0, []byte{0x40, 0x53, 0x55, 0x41, 0x56, 0x41, 0x57, 0x48, 0x83, 0xec, 0x38, 0x48, 0x8b, 0x99, 0xc8, 0x87, 0x0, 0x0, 0x48, 0x8b, 0xe9, 0x48, 0x8b, 0x81, 0xd0, 0x87, 0x0, 0x0, 0x48, 0x2b, 0xc3, 0x4c, 0x63, 0xfa}},
		{0x145db2a60, []byte{0x48, 0x8d, 0x81, 0x80, 0x89, 0, 0, 0xc3}},
	}
	for _, check := range checks {
		b, e := r.read(r.va(check.va), len(check.code))
		if e != nil || !bytes.Equal(b, check.code) {
			s.Close()
			syscall.CloseHandle(owner)
			return nil, fmt.Errorf("客户端原生指纹不匹配 %#x", check.va)
		}
	}
	// Legacy experiments occupy a shared writer. Refuse to run alongside them.
	b, e := r.read(r.va(0x146e922e0), 5)
	if e != nil || !bytes.Equal(b, []byte{0x48, 0x89, 0x6c, 0x24, 0x20}) {
		s.Close()
		syscall.CloseHandle(owner)
		return nil, fmt.Errorf("属性写入原语存在旧试验钩子：先还原写入钩子再开始")
	}
	b, e = r.read(r.va(0x147220fe6), 8)
	if e != nil || !bytes.Equal(b, originalClamp) {
		s.Close()
		syscall.CloseHandle(owner)
		return nil, fmt.Errorf("HP getter存在旧倍率补丁：先停止旧实时模式或还原补丁")
	}
	return r, nil
}
func (r *MonsterRuntime) va(v uint64) uint64 { return v + r.session.base - expectedImageBase }
func (r *MonsterRuntime) read(a uint64, n int) ([]byte, error) {
	if a < 65536 || n < 1 || n > 4096*4 {
		return nil, fmt.Errorf("无效读取 %#x", a)
	}
	b := make([]byte, n)
	err := readProcessMemory(r.session.handle, a, b)
	return b, err
}
func (r *MonsterRuntime) u(a uint64, n int) (uint64, error) {
	b, e := r.read(a, n)
	if e != nil {
		return 0, e
	}
	if n == 4 {
		return uint64(binary.LittleEndian.Uint32(b)), nil
	}
	return binary.LittleEndian.Uint64(b), nil
}
func (r *MonsterRuntime) identityValid(id MonsterIdentity) bool {
	node, e := r.u(id.Node+0x10, 4)
	if e != nil || uint32(node) != id.Key {
		return false
	}
	control, e := r.u(id.Node+0x20, 8)
	if e != nil || control != id.Control {
		return false
	}
	count, e := r.u(control+8, 4)
	if e != nil || count == 0 {
		return false
	}
	ref, e := r.u(id.Node+0x28, 8)
	if e != nil || ref != id.Actor+0x30 {
		return false
	}
	vt, e := r.u(id.Actor, 8)
	if e != nil || vt != id.VTable {
		return false
	}
	fn, e := r.u(vt+0x12c8, 8)
	return e == nil && fn == r.va(0x145c14140)
}
func (r *MonsterRuntime) snapshot() (MonsterScene, error) {
	out := MonsterScene{}
	root, e := r.u(r.va(0x14e6839f0), 8)
	if e != nil {
		return out, e
	}
	if root == 0 {
		return out, nil
	}
	vt, e := r.u(root, 8)
	if e != nil {
		return out, e
	}
	getter, e := r.u(vt+0xd8, 8)
	if e != nil {
		return out, e
	}
	if getter != r.va(0x144ed9c60) {
		return out, nil
	}
	scene, e := r.u(root+0x90, 8)
	if e != nil || scene == 0 {
		return out, e
	}
	out.Scene = scene
	game, e := r.u(r.va(0x14e66c090), 8)
	if e != nil {
		return out, e
	}
	context, e := r.u(game+0x120, 8)
	if e != nil {
		return out, e
	}
	dungeon, e := r.u(context+0x57ef58, 4)
	if e != nil {
		return out, e
	}
	out.DungeonID = uint32(dungeon)
	control, e := r.u(scene+0x108, 8)
	if e != nil || control == 0 {
		return out, e
	}
	count, e := r.u(control+8, 4)
	if e != nil || count == 0 {
		return out, e
	}
	manager, e := r.u(scene+0x110, 8)
	if e != nil || manager == 0 {
		return out, e
	}
	sentinel, e := r.u(manager+0x78, 8)
	if e != nil {
		return out, e
	}
	node, e := r.u(sentinel, 8)
	if e != nil {
		return out, e
	}
	seen := map[uint64]bool{}
	for node != sentinel && len(seen) < 512 {
		if seen[node] {
			return out, fmt.Errorf("实体链循环")
		}
		seen[node] = true
		key, e := r.u(node+0x10, 4)
		if e != nil {
			return out, e
		}
		if key>>16 == 3 {
			c, e1 := r.u(node+0x20, 8)
			ref, e2 := r.u(node+0x28, 8)
			if e1 == nil && e2 == nil && c != 0 && ref > 0x10030 {
				actor := ref - 0x30
				vt, ev := r.u(actor, 8)
				id := MonsterIdentity{scene, manager, node, c, actor, vt, uint32(key)}
				if ev == nil && r.identityValid(id) {
					snap := MonsterSnapshot{Identity: id}
					if rank, rerr := r.u(actor+0x66c0, 4); rerr == nil {
						snap.Rank = uint32(rank)
					}
					valid := true
					for layer := 0; layer < 4; layer++ {
						b, err := r.read(actor+0x2368+uint64(layer)*0xc38, 12)
						if err != nil {
							valid = false
							break
						}
						guard := binary.LittleEndian.Uint32(b[8:])
						base := DecryptAttr64(binary.LittleEndian.Uint64(b))
						if guard != 0 || base == 0 || base > math.MaxInt64/1000000 {
							valid = false
							break
						}
						snap.Bases[layer] = base
					}
					packed, err := r.u(actor+0x5448, 8)
					if err != nil {
						valid = false
					}
					snap.Current = DecryptAttr64(packed)
					if valid && snap.Current > 0 && snap.Current < math.MaxInt64/1000000 {
						out.Monsters = append(out.Monsters, snap)
					}
				}
			}
		}
		next, err := r.u(node, 8)
		if err != nil {
			return out, err
		}
		node = next
	}
	if node != sentinel {
		return out, fmt.Errorf("实体链超过512项；不执行写入")
	}
	return out, nil
}
func (r *MonsterRuntime) Snapshot() (MonsterScene, error) {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.snapshot()
}

func scaleHP(value uint64, percent uint32) (uint64, error) {
	if percent == 0 || value > uint64(math.MaxInt64)/uint64(percent) {
		return 0, fmt.Errorf("血量倍率溢出")
	}
	next := value * uint64(percent) / 100
	if next == 0 && value > 0 {
		next = 1
	}
	return next, nil
}

// Reconcile changes only newly discovered actors or actors whose rule changed.
// Unknown/reused identities are never restored by raw address alone.
func (r *MonsterRuntime) Reconcile(scene MonsterScene, percent uint32) (MonsterRuntimeResult, error) {
	r.mu.Lock()
	defer r.mu.Unlock()
	result := MonsterRuntimeResult{DungeonID: scene.DungeonID, Monsters: len(scene.Monsters)}
	if percent == 0 {
		percent = 100
	}
	live := map[MonsterIdentity]bool{}
	for _, monster := range scene.Monsters {
		id := monster.Identity
		live[id] = true
		state := r.entries[id]
		if state == nil {
			state = &monsterHPState{Original: monster.Bases, Applied: monster.Bases, Percent: 100}
			r.entries[id] = state
		}
		if state.Percent == percent {
			continue
		}
		if monster.Bases != state.Applied {
			result.Warnings = append(result.Warnings, fmt.Sprintf("实体%d属性已被原生机制改变，停止接管", id.Key&65535))
			continue
		}
		next := state.Original
		for layer := range next {
			v, err := scaleHP(state.Original[layer], percent)
			if err != nil {
				return result, err
			}
			next[layer] = v
		}
		if err := r.writeHP(monster, next); err != nil {
			result.Warnings = append(result.Warnings, err.Error())
			continue
		}
		state.Applied, state.Percent = next, percent
		result.Applied++
	}
	for id := range r.entries {
		if !live[id] {
			delete(r.entries, id)
		}
	}
	result.Tracked = len(r.entries)
	return result, nil
}
func (r *MonsterRuntime) writeHP(monster MonsterSnapshot, bases [4]uint64) error {
	id := monster.Identity
	if !r.identityValid(id) {
		return fmt.Errorf("怪物身份已改变")
	}
	// The actor max-HP getter uses descriptor 3, including its native modifiers.
	modifierAddress := id.Actor + 0x2368 + 3*0xc38 + 0x10
	modifierBefore, err := r.read(modifierAddress, 0x58)
	if err != nil {
		return err
	}
	h, err := r.hpLayer(id, 3, monster.Bases[3])
	if err != nil {
		return err
	}
	_, newMaximum, err := h.maxima(bases[3])
	if err != nil {
		return err
	}
	current, err := rescaleEffectiveHP(monster.Current, h.Effective, newMaximum)
	if err != nil {
		return err
	}
	type edit struct {
		address       uint64
		before, after []byte
	}
	edits := make([]edit, 0, 5)
	for layer := 0; layer < 4; layer++ {
		address := id.Actor + 0x2368 + uint64(layer)*0xc38
		b, e := r.read(address, 12)
		if e != nil {
			return e
		}
		if DecryptAttr64(binary.LittleEndian.Uint64(b)) != monster.Bases[layer] || binary.LittleEndian.Uint32(b[8:]) != 0 {
			return fmt.Errorf("源血量在写入前改变")
		}
		next := make([]byte, 8)
		binary.LittleEndian.PutUint64(next, EncryptAttr64(bases[layer]))
		edits = append(edits, edit{address, append([]byte(nil), b[:8]...), next})
	}
	b, e := r.read(id.Actor+0x5448, 8)
	if e != nil {
		return e
	}
	if DecryptAttr64(binary.LittleEndian.Uint64(b)) != monster.Current {
		return fmt.Errorf("当前血量在写入前改变，等待下一轮")
	}
	next := make([]byte, 8)
	binary.LittleEndian.PutUint64(next, EncryptAttr64(current))
	edits = append(edits, edit{id.Actor + 0x5448, b, next})
	applied := 0
	for _, change := range edits {
		if !r.identityValid(id) {
			e = fmt.Errorf("写入中对象已销毁")
			break
		}
		modifiers, modErr := r.read(modifierAddress, 0x58)
		if modErr != nil || !bytes.Equal(modifiers, modifierBefore) {
			e = fmt.Errorf("血量修正系数在写入中改变")
			break
		}
		now, err := r.read(change.address, 8)
		if err != nil || !bytes.Equal(now, change.before) {
			e = fmt.Errorf("血量在写入中改变")
			break
		}
		applied++ // Include potentially partial writes in rollback.
		if e = writeProcessMemory(r.session.handle, change.address, change.after); e != nil {
			break
		}
		now, e = r.read(change.address, 8)
		if e != nil || !bytes.Equal(now, change.after) {
			e = fmt.Errorf("血量写回校验失败")
			break
		}
	}
	if e != nil {
		for i := applied - 1; i >= 0; i-- {
			change := edits[i]
			if !r.identityValid(id) {
				break
			}
			now, err := r.read(change.address, 8)
			if err == nil && bytes.Equal(now, change.after) {
				_ = writeProcessMemory(r.session.handle, change.address, change.before)
			}
		}
	}
	return e
}
func (r *MonsterRuntime) Alive() bool { return r.session.Alive() }
func (r *MonsterRuntime) Close() error {
	// Read-only observers never reconcile or restore fields.
	if r.owner == 0 {
		r.session.Close()
		return nil
	}
	defer func() {
		if r.owner != 0 {
			syscall.CloseHandle(r.owner)
			r.owner = 0
		}
	}()
	if !r.Alive() {
		r.session.Close()
		return nil
	}
	scene, err := r.Snapshot()
	if err == nil {
		var result MonsterRuntimeResult
		result, err = r.Reconcile(scene, 100)
		if err == nil && len(result.Warnings) > 0 {
			err = fmt.Errorf("部分对象无法恢复：%s", result.Warnings[0])
		}
		offsets := make(map[uint64]bool)
		r.mu.Lock()
		for id, state := range r.movement {
			if state.Percent != 100 {
				offsets[id.Offset] = true
			}
		}
		r.mu.Unlock()
		for offset := range offsets {
			if statErr := r.ReconcileNativeStat(scene, 100, offset); err == nil {
				err = statErr
			}
		}
		neutral := MonsterResistanceFactors{100, 100, 100}
		if restoreErr := r.ReconcileHitResistance(scene, neutral, neutral); err == nil {
			err = restoreErr
		}
		if restoreErr := r.ReconcileSight(scene, 100, 100); err == nil {
			err = restoreErr
		}
		if restoreErr := r.ReconcileWarlike(scene, 100, 100); err == nil {
			err = restoreErr
		}
		if restoreErr := r.ReconcileSkillCooldown(scene, 100, 100); err == nil {
			err = restoreErr
		}
		if restoreErr := r.ReconcileAttackWait(scene, 100, 100); err == nil {
			err = restoreErr
		}
		// 明文属性（攻击等待/索敌）也要还原
		plainOffsets := make(map[uint64]bool)
		r.mu.Lock()
		for id, state := range r.plain {
			if state.Percent != 100 {
				plainOffsets[id.Offset] = true
			}
		}
		r.mu.Unlock()
		for offset := range plainOffsets {
			if statErr := r.ReconcilePlainStat(scene, 100, offset, false); err == nil {
				err = statErr
			}
		}
	}
	r.session.Close()
	return err
}

// The object's lifetime is the lease; no thread-owned mutex wait is needed.
func claimMonsterProcess(pid uint32) (syscall.Handle, error) {
	name, e := syscall.UTF16PtrFromString(fmt.Sprintf("Local\\115us-gmtool-monster-fields-%d", pid))
	if e != nil {
		return 0, e
	}
	h, _, e := kernel32.NewProc("CreateMutexW").Call(0, 0, uintptr(unsafe.Pointer(name)))
	if h == 0 {
		return 0, e
	}
	if e == syscall.Errno(183) {
		syscall.CloseHandle(syscall.Handle(h))
		return 0, fmt.Errorf("已有工具正在接管此游戏进程，请先停止另一个实时执行器")
	}
	return syscall.Handle(h), nil
}
