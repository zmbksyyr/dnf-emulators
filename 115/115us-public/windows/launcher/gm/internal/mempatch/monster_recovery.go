//go:build windows

package mempatch

import "fmt"

// The native rank reader 145c1a900 reads actor +0x66c0. Native rank setters
// use 3/8 for bosses. Unknown ranks retain their original recovery values.
func (r *MonsterRuntime) ReconcileHitRecovery(scene MonsterScene, small, boss uint32) error {
	rates := make(map[MonsterIdentity]uint32, len(scene.Monsters))
	r.mu.Lock()
	for _, monster := range scene.Monsters {
		id := monster.Identity
		if !r.identityValid(id) {
			r.mu.Unlock()
			return fmt.Errorf("硬直读取时怪物身份改变")
		}
		rank, e := r.u(id.Actor+0x66c0, 4)
		if e != nil {
			r.mu.Unlock()
			return e
		}
		switch rank {
		case 0, 1, 2:
			rates[id] = small
		case 3, 8:
			rates[id] = boss
		default:
			rates[id] = 100
		}
	}
	r.mu.Unlock()
	return r.reconcileNativeStat(scene, 100, 0x348, rates)
}
