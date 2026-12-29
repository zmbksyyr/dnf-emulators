package main

import (
	"bytes"
	"dnflocal/internal/gamewire"
	"os"
	"strings"
	"testing"
)

func TestWithInventoryKeepsEntry565BodiesIntact(t *testing.T) {
	basic, e := gamewire.UserInfoBasic565(1, "LocalTest", 0, 0, 1)
	if e != nil {
		t.Fatal(e)
	}
	detail, e := gamewire.UserInfoAddition565(1, map[string]float32{"[hp max]": 520, "[mp max]": 480})
	if e != nil {
		t.Fatal(e)
	}
	basicBefore := append([]byte(nil), basic...)
	detailBefore := append([]byte(nil), detail...)
	plan := []entryPacket{
		{Name: "actor_basic", Kind: 0, ID: 2, Body: basic},
		{Name: "actor_detail", Kind: 0, ID: 2, Body: detail},
	}
	out := withInventory(plan, nil, 1, 0x12345678, vaultContents{Capacity: 8})
	if len(out) != 3 || out[0].Name != "actor_basic" || out[1].Name != "personal_vault_initialized" || out[2].Name != "actor_detail" {
		t.Fatalf("565 first-entry prefix=%v want basic,vault,detail", packetNames(out))
	}
	for _, p := range out {
		switch p.Name {
		case "actor_basic":
			if !bytes.Equal(p.Body, basicBefore) {
				t.Fatal("withInventory mutated actor_basic565")
			}
		case "actor_detail":
			if !bytes.Equal(p.Body, detailBefore) {
				t.Fatal("withInventory wrote legacy XP/equipment offsets into actor_detail565")
			}
		}
	}
	for _, legacy := range []string{"inventory_restored", "worn_restored", "experience_restored"} {
		for _, p := range out {
			if p.Name == legacy {
				t.Fatalf("unvalidated legacy packet %s queued for 565", legacy)
			}
		}
	}
	// Direct calls to the old splice helpers must also be harmless for 56.5.
	worn := withAvatarEquipment(detailBefore, []gamewire.WornAvatar{{Part: 3, Template: 412500081}})
	if !bytes.Equal(worn, detailBefore) {
		t.Fatal("withAvatarEquipment modified actor_detail565")
	}
	refreshed, err := equipmentDetailBody(detailBefore, 1, nil, [2][]gamewire.Skill{}, 0)
	if err != nil {
		t.Fatalf("565 refresh with no worn rows and zero XP should preserve the accepted base: %v", err)
	}
	if !bytes.Equal(refreshed, detailBefore) {
		t.Fatal("565 refresh with no worn rows and zero XP changed the accepted base")
	}
}

func packetNames(packets []entryPacket) []string {
	names := make([]string, 0, len(packets))
	for _, p := range packets {
		names = append(names, p.Name)
	}
	return names
}

func TestLegacyAvatarProbesCannotBeEnabledByConfigFor565(t *testing.T) {
	source, e := os.ReadFile("main.go")
	if e != nil {
		t.Fatal(e)
	}
	text := string(source)
	for _, force := range []string{
		"avatarEntryDelivery = false",
		"avatarCapacityDelivery = false",
		"avatarActorDetailRefresh = false",
	} {
		if !strings.Contains(text, force) {
			t.Fatalf("565 candidate missing forced quarantine: %s", force)
		}
	}
	for _, legacy := range []string{
		"avatarEntryDelivery = wallet.CeraShopAvatarEntryProbe",
		"avatarCapacityDelivery = wallet.CeraShopAvatarCapacityProbe",
		"avatarActorDetailRefresh = wallet.CeraShopAvatarActorDetailRefresh",
	} {
		if strings.Contains(text, legacy) {
			t.Fatalf("legacy config switch reached 565 candidate: %s", legacy)
		}
	}
}

func TestLegacyQuestRestoreIsQuarantinedFor565(t *testing.T) {
	source, e := os.ReadFile("main.go")
	if e != nil {
		t.Fatal(e)
	}
	text := string(source)
	guard := "if len(deferredBirth) == 0 && !gamewire.IsEntry565ActorDetail(actorDetailEntryBody) {"
	if strings.Count(text, guard) != 1 {
		t.Fatalf("565 quest-restore quarantine guard missing or ambiguous: count=%d", strings.Count(text, guard))
	}
	if strings.Contains(text, "\t\t\t\t\tif len(deferredBirth) == 0 {\n\t\t\t\t\t\t// 登录首次下发任务状态") {
		t.Fatal("legacy quest restore became eligible for 565 because deferredBirth is empty")
	}
}
