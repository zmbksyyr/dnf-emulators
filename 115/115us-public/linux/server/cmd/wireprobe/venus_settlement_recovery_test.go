package main

import (
	"dfolan/internal/database"
	"dfolan/internal/game/protocol"
	"dfolan/internal/inventory"
	"dfolan/internal/legion"
	"fmt"
	"testing"
)

func venusTerminalRecoveryFixture(t *testing.T, choice byte) *worldSession {
	t.Helper()
	w := venusSourceRewardFixture(t)
	w.ispins = nil
	w.channelType = 99
	w.state.Position = database.WorldPosition{Town: 204, X: 700, Y: 300}
	w.venus.choice = choice
	w.venus.stage = legion.VenusEndpoint(choice)
	w.activeDungeon.Definition.ID = legion.VenusStageDungeons[w.venus.stage]
	w.venus.cleared[w.venus.stage] = true
	c := w.dungeons.LegionContents.Contents["Venus Legion"]
	c.Dungeons[0].Dungeon = w.activeDungeon.Definition.ID
	difficulty := []string{"normal", "expert", "master"}[choice]
	c.Rewards[0].Difficulty = difficulty
	op := c.NativeOperations.Definitions[2]
	op.Rewards[0].Difficulty = difficulty
	c.NativeOperations.Definitions[uint16(choice)+1] = op
	w.dungeons.LegionContents.Contents["Venus Legion"] = c
	return w
}

func TestVenusTerminalRecoveryRequests(t *testing.T) {
	for _, choice := range []byte{0, 1, 2} {
		for _, request := range []string{"result", "direct", "exit"} {
			t.Run(fmt.Sprintf("choice%d/%s", choice, request), func(t *testing.T) {
				w := venusTerminalRecoveryFixture(t, choice)
				run, active := w.venus, w.activeDungeon
				exit := make([]byte, 16)
				exit[0], exit[1], exit[2] = 1, 2, 1
				invoke := func() ([]outboundPacket, error) {
					switch request {
					case "result":
						return w.dungeonResult(nil)
					case "direct":
						_, packets, err := w.enterVenusStageDirectMove(protocol.DungeonDirectMove{ID: active.Definition.ID})
						return packets, err
					default:
						_, packets, err := w.settlementExit(exit)
						return packets, err
					}
				}
				w.loot.BagRules.Slots["[etc]"] = [2]uint16{68, 68}
				if packets, err := invoke(); err == nil || len(packets) != 0 {
					t.Fatal("partial settlement published", packets, err)
				}
				if w.venus != run || w.activeDungeon != active || run.rewardSent {
					t.Fatal("failed settlement lost its owner")
				}
				w.loot.BagRules.Slots["[etc]"] = [2]uint16{68, 69}
				packets, err := invoke()
				if err != nil || !run.rewardSent || w.venus != run || w.activeDungeon != active {
					t.Fatal("retry lost the terminal result", err)
				}
				basic, additional := false, false
				for _, p := range packets {
					basic = basic || p.Name == "venus_basic_clear_reward"
					additional = additional || p.Name == "venus_additional_clear_reward"
					if p.Name == "settlement_exit_ack" || p.Name == "venus_info_waiting" || p.ID == 34 || p.ID == 35 {
						t.Fatal("retry exited or published ordinary cards", p.Name)
					}
				}
				if !basic || !additional {
					t.Fatal("native cards missing")
				}
				w.completionSent = true
				if packets, err = w.dungeonResult(nil); err != nil || len(packets) != 0 {
					t.Fatal("completed result repeated", err)
				}
				bag, _ := inventory.ReadBag(w.role.State)
				if len(bag.Items) != 2 || bag.Items[0].Amount != 8 || bag.Items[1].Amount != 3 {
					t.Fatal("retry duplicated or lost rewards", bag)
				}
				_, packets, err = w.settlementExit(exit)
				if err != nil || w.venus != nil || len(packets) == 0 || packets[len(packets)-1].Name != "venus_info_closed" {
					t.Fatal("terminal exit reopened an invalid stage", err)
				}
			})
		}
	}
}
