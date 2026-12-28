package main

import (
	"bytes"
	"context"
	"dfolan/internal/inventory"
	"testing"
)

func TestGMInventoryRefreshReloadsWithoutRegrant(t *testing.T) {
	c, _ := onlineGMFixture(t)
	oldRole := c.worldState.role
	oldBag, err := inventory.ReadBag(oldRole.State)
	if err != nil {
		t.Fatal(err)
	}
	q, req := gmRequest(c, "/api/grant", "refresh-test-001", map[string]any{"gold": 123})
	if result := c.applyOnlineGM(context.Background(), q, req); result.Status != 200 {
		t.Fatal(string(result.Body))
	}
	committed := append([]byte(nil), c.worldState.role.State...)
	c.worldState.role = oldRole
	c.equipmentState.pendingGoldBody = []byte{1}
	q.Path = "/api/gm/refresh-inventory"
	for i := 0; i < 2; i++ {
		call := onlineGMCall{context.Background(), q, make(chan onlineGMResponse, 1)}
		c.handleOnlineGM(call)
		reply := <-call.response
		if !reply.matched || reply.result.Status != 200 {
			t.Fatalf("refresh: %+v", reply)
		}
		if !bytes.Equal(c.worldState.role.State, committed) || c.equipmentState.pendingGoldBody != nil {
			t.Fatal("refresh did not reload committed state/clear delayed wallet")
		}
		role, err := c.gameStore.AdminCharacter(context.Background(), req.Character)
		if err != nil || !bytes.Equal(role.State, committed) {
			t.Fatal("refresh mutated the save", err)
		}
		bag, err := inventory.ReadBag(role.State)
		if err != nil || bag.Gold != oldBag.Gold+123 {
			t.Fatal("refresh repeated the grant", bag.Gold, err)
		}
	}
}
