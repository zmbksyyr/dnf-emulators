package main

import (
	"context"
	"dfolan/internal/localgm"
	"fmt"
)

// Runs on the owning connection loop after the external GM transaction commits.
// This is read-only: retrying a refresh must never issue another grant.
func (c *gameConnection) refreshGMInventory(ctx context.Context, req onlineGMRequest) localgm.Result {
	if c.gameStore == nil {
		return localgm.Failure(503, fmt.Errorf("角色存储尚未就绪"))
	}
	role, err := c.gameStore.AdminCharacter(ctx, req.Character)
	if err != nil {
		return localgm.Failure(500, err)
	}
	if role.AccountID != req.Account {
		return localgm.Failure(403, fmt.Errorf("角色与账号不匹配"))
	}
	role.WireID = c.worldState.role.WireID
	plan, err := c.onlineGMRefresh(role, false, c.characters)
	if err != nil {
		return localgm.Failure(500, err)
	}
	if _, err = preparePackets(c.keys, plan); err != nil {
		return localgm.Failure(500, err)
	}
	c.worldState.role = role
	c.equipmentState.pendingGoldBody = nil
	if err = c.sendPlan(plan, c.logCharacterResponse); err != nil {
		return localgm.Failure(500, err)
	}
	c.event(map[string]any{"kind": "gm_inventory_refreshed", "character_id": req.Character})
	return localgm.JSON(200, map[string]any{"ok": true, "client_refreshed": true})
}
