package main

import (
	"context"
	"dfolan/internal/database"
	"dfolan/internal/inventory"
	"dfolan/internal/workflow"
)

// Called before entry inventory/account-material snapshots. This only retries
// frozen personal parcels; it cannot synthesize a clear, lottery or auction.
func (client *gameConnection) recoverSourceRaidRewards(ctx context.Context, role database.Character) database.Character {
	if client == nil || client.gatewayRuntime == nil || client.gameStore == nil || client.lootService == nil {
		return role
	}
	awarder := &inventory.Awarder{Catalog: client.lootService.Catalog, Rules: client.lootService.BagRules, Equipment: client.lootService.Equipment}
	services := []struct {
		name    string
		recover func(context.Context, database.Character) (database.Character, error)
	}{
		{"source_raid", (&workflow.SourceRaidRewardService{Store: client.gameStore, Awarder: awarder, Boxes: client.lootService.RewardBoxes}).RecoverPersonal},
		{"delezie", (&workflow.DelezieRewardService{Store: client.gameStore, Awarder: awarder, Boxes: client.lootService.RewardBoxes}).RecoverPersonal},
	}
	for _, service := range services {
		saved, err := service.recover(ctx, role)
		if saved.ID != 0 {
			saved.WireID = role.WireID
			role = saved
		}
		if err != nil && client.event != nil {
			client.event(map[string]any{"kind": service.name + "_reward_recovery_pending", "character_id": role.ID, "reason": err.Error()})
		}
	}
	return role
}
