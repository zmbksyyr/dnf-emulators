package main

import (
	"dfolan/internal/inventory"
	"dfolan/internal/legion"
	"testing"
	"time"
)

// Reused wire team IDs after a gateway restart must not replay an older parcel.
// Use the same SQLite store and character, and permit two source weekly clears.
func TestRaidSettlementReusedTeamIDPaysDistinctRuns(t *testing.T) {
	testRaidSettlementReusedTeamID(t, 2, 0)
}

// Native sources permit one weekly clear; the next week must still earn a new parcel.
func TestRaidSettlementReusedTeamIDAcrossWeeks(t *testing.T) {
	testRaidSettlementReusedTeamID(t, 1, 7*24*time.Hour)
}

func testRaidSettlementReusedTeamID(t *testing.T, weekly uint32, between time.Duration) {
	t.Helper()
	rooms := []uint32{100003656, 100003657}
	w, _ := raidSettlementSession(t, rooms, 2, weekly, "hard")
	now := time.Now()
	var firstUnits uint64
	for round := range 2 {
		if round > 0 {
			now = now.Add(between)
			var err error
			w.raidRun, err = legion.NewRaidRun(rooms, 900, 2, 0, now)
			if err != nil {
				t.Fatal(err)
			}
			w.raidSettled = false
		}
		for _, id := range rooms {
			w.activeDungeon = raidSettlementRoom(id)
			if _, err := w.settleRaidBattleRoom(now); err != nil {
				t.Fatal(err)
			}
		}
		bag, err := inventory.ReadBag(w.role.State)
		if err != nil {
			t.Fatal(err)
		}
		var units uint64
		for _, item := range bag.Items {
			units += uint64(item.Amount)
		}
		if round == 0 {
			firstUnits = units
			if firstUnits == 0 {
				t.Fatal("first run awarded no units")
			}
		} else if units != 2*firstUnits {
			t.Fatalf("reused team ID replayed an older run: first=%d after second=%d", firstUnits, units)
		}
	}
}
