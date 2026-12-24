//go:build windows

// Package difficultyengine shares the verified field executor with the in-process DLL.
package difficultyengine

import (
	"dfolauncher/gm/internal/gmrules"
	"dfolauncher/gm/internal/mempatch"
	"fmt"
	"time"
)

type Status struct {
	DungeonID uint32 `json:"dungeonId"`
	RuleName  string `json:"ruleName,omitempty"`
	Monsters  int    `json:"monsters"`
	Applied   int    `json:"applied"`
	Rates     string `json:"rates"`
	LastError string `json:"lastError,omitempty"`
	UpdatedAt string `json:"updatedAt"`
}

type Engine struct {
	Runtime *mempatch.MonsterRuntime
	Store   gmrules.Store
	ByID    map[uint32]gmrules.CatalogDungeon
}

func (runner *Engine) Tick() Status {
	scene, err := runner.Runtime.Snapshot()
	next := Status{}
	next.UpdatedAt = time.Now().Format(time.RFC3339)
	next.DungeonID = scene.DungeonID
	next.Monsters = len(scene.Monsters)
	percent := uint32(100)
	movePercent := uint32(100)
	smallRecovery, bossRecovery := uint32(100), uint32(100)
	attackSpeedPercent := uint32(100)
	attackPercent := uint32(100)
	defensePercent := uint32(100)
	waitPercent, bossWaitPercent := uint32(100), uint32(100)
	cooldownPercent, bossCooldownPercent := uint32(100), uint32(100)
	sightPercent, bossSightPercent := uint32(100), uint32(100)
	warlikePercent, bossWarlikePercent := uint32(100), uint32(100)
	smallRes := mempatch.MonsterResistanceFactors{Resistance: 100, IncreaseTime: 100, DecreaseTime: 100}
	bossRes := smallRes
	next.Rates = "未命中规则 · 保持原版"
	if err == nil {
		set, e := runner.Store.Load()
		err = e
		if err == nil {
			d, known := runner.ByID[scene.DungeonID]
			if !known {
				d = gmrules.CatalogDungeon{ID: scene.DungeonID}
			}
			for _, rule := range set.Rules {
				if rule.Matches(d) {
					next.RuleName = rule.Name
					if rule.HPMode == gmrules.ValueCustom {
						percent = rule.Percent
					}
					if rule.MoveSpeedMode == gmrules.ValueCustom {
						movePercent = rule.MoveSpeedPercent
					}
					if rule.HitRecoveryMode == gmrules.ValueCustom {
						smallRecovery = rule.HitRecoveryPercent
					}
					if rule.BossHitRecoveryMode == gmrules.ValueCustom {
						bossRecovery = rule.BossHitRecoveryPercent
					}
					if rule.AttackSpeedMode == gmrules.ValueCustom {
						attackSpeedPercent = rule.AttackSpeedPercent
					}
					if rule.AttackMode == gmrules.ValueCustom {
						attackPercent = rule.AttackPercent
					}
					if rule.DefenseMode == gmrules.ValueCustom {
						defensePercent = rule.DefensePercent
					}
					if rule.AttackWaitMode == gmrules.ValueCustom {
						waitPercent = rule.AttackWaitPercent
					}
					if rule.BossAttackWaitMode == gmrules.ValueCustom {
						bossWaitPercent = rule.BossAttackWaitPercent
					}
					if rule.SkillCooldownMode == gmrules.ValueCustom {
						cooldownPercent = rule.SkillCooldownPercent
					}
					if rule.BossSkillCooldownMode == gmrules.ValueCustom {
						bossCooldownPercent = rule.BossSkillCooldownPercent
					}
					if rule.SightMode == gmrules.ValueCustom {
						sightPercent = rule.SightPercent
					}
					if rule.BossSightMode == gmrules.ValueCustom {
						bossSightPercent = rule.BossSightPercent
					}
					if rule.WarlikeMode == gmrules.ValueCustom {
						warlikePercent = rule.WarlikePercent
					}
					if rule.BossWarlikeMode == gmrules.ValueCustom {
						bossWarlikePercent = rule.BossWarlikePercent
					}
					if rule.HitResistanceMode == gmrules.ValueCustom {
						smallRes.Resistance = rule.HitResistancePercent
					}
					if rule.HitResistanceIncreaseTimeMode == gmrules.ValueCustom {
						smallRes.IncreaseTime = rule.HitResistanceIncreaseTimePercent
					}
					if rule.HitResistanceDecreaseTimeMode == gmrules.ValueCustom {
						smallRes.DecreaseTime = rule.HitResistanceDecreaseTimePercent
					}
					if rule.BossHitResistanceMode == gmrules.ValueCustom {
						bossRes.Resistance = rule.BossHitResistancePercent
					}
					if rule.BossHitResistanceIncreaseTimeMode == gmrules.ValueCustom {
						bossRes.IncreaseTime = rule.BossHitResistanceIncreaseTimePercent
					}
					if rule.BossHitResistanceDecreaseTimeMode == gmrules.ValueCustom {
						bossRes.DecreaseTime = rule.BossHitResistanceDecreaseTimePercent
					}
					next.Rates = fmt.Sprintf("副本%d · %s · 血量 %.2f倍 · 移速 %.2f倍 · 攻速 %.2f倍 · 攻击 %.2f倍 · 防御 %.2f倍 · 硬直恢复 小怪%.2f倍/BOSS%.2f倍",
						scene.DungeonID, rule.Name, float64(percent)/100, float64(movePercent)/100,
						float64(attackSpeedPercent)/100, float64(attackPercent)/100, float64(defensePercent)/100,
						float64(smallRecovery)/100, float64(bossRecovery)/100)
					break
				}
			}
		}
	}
	if err == nil {
		result, e := runner.Runtime.Reconcile(scene, percent)
		err = e
		next.Applied = result.Applied
		if len(result.Warnings) > 0 {
			next.LastError = result.Warnings[0]
		}
		if movementErr := runner.Runtime.ReconcileMovement(scene, movePercent); err == nil {
			err = movementErr
		}
		if recoveryErr := runner.Runtime.ReconcileHitRecovery(scene, smallRecovery, bossRecovery); err == nil {
			err = recoveryErr
		}
		// Always reconcile 100 as well: it restores a previously modified base.
		if combatErr := runner.Runtime.ReconcileCombat(scene, mempatch.MonsterCombatFactors{
			Attack: attackPercent, AttackSpeed: attackSpeedPercent, Defense: defensePercent,
		}); combatErr != nil && err == nil {
			err = combatErr
		}
		if err == nil {
			err = runner.Runtime.ReconcileAttackWait(scene, waitPercent, bossWaitPercent)
		}
		if err == nil {
			err = runner.Runtime.ReconcileSkillCooldown(scene, cooldownPercent, bossCooldownPercent)
		}
		// Verified per-actor fields; neutral factors also restore previous edits.
		if err == nil {
			err = runner.Runtime.ReconcileSight(scene, sightPercent, bossSightPercent)
		}
		if err == nil {
			err = runner.Runtime.ReconcileWarlike(scene, warlikePercent, bossWarlikePercent)
		}
		if err == nil {
			err = runner.Runtime.ReconcileHitResistance(scene, smallRes, bossRes)
		}

	}
	if err != nil {
		next.LastError = err.Error()
	}
	return next
}
