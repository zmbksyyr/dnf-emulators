//go:build windows

package mempatch

import "fmt"

// Percent values use 100 for the original value. This backend deliberately
// has no GUI or rule-storage dependency. It changes base integers only.
type MonsterCombatFactors struct {
	Attack, AttackSpeed, Defense uint32
}

// ReconcileCombat applies the shared combat parameters to both small monsters
// and bosses. Physical and magical bases receive the same requested factor.
// Native getter coefficients remain unchanged.
func (r *MonsterRuntime) ReconcileCombat(scene MonsterScene, factors MonsterCombatFactors) error {
	fields := []struct {
		name    string
		offset  uint64
		percent uint32
	}{
		{"物理攻击", 0x398, factors.Attack},
		{"魔法攻击", 0x3b8, factors.Attack},
		{"攻击速度", 0x300, factors.AttackSpeed},
		{"物理防御", 0x3a8, factors.Defense},
		{"魔法防御", 0x3c8, factors.Defense},
	}
	// Reject invalid requests before any field is changed.
	for _, field := range fields {
		if field.percent == 0 {
			return fmt.Errorf("%s倍率必须显式指定，100表示原版", field.name)
		}
	}
	for _, field := range fields {
		if err := r.ReconcileNativeStat(scene, field.percent, field.offset); err != nil {
			return fmt.Errorf("%s: %w", field.name, err)
		}
	}
	return nil
}
