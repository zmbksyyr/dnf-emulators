package main

import (
	"dnflocal/internal/gamewire"
	"testing"
)

func TestEntryQuestRestoreCoversCompleted565TownRoles(t *testing.T) {
	attrs := map[string]float32{"[hp max]": 520, "[mp max]": 480}
	body565, err := gamewire.UserInfoAddition565(10, attrs)
	if err != nil || !gamewire.IsEntry565ActorDetail(body565) {
		t.Fatalf("565 vector unavailable: %v", err)
	}
	legacyBody, err := gamewire.UserInfoAddition(10, make([]byte, 91), [2][]gamewire.Skill{})
	if err != nil || gamewire.IsEntry565ActorDetail(legacyBody) {
		t.Fatalf("legacy vector unavailable: %v", err)
	}
	for _, tc := range []struct {
		name     string
		deferred int
		body     []byte
		stage    string
		want     bool
	}{
		{"565 tutorial pending skips town quest restore", 0, body565, "pending", false},
		{"565 completed town restores persisted quests", 0, body565, "complete", true},
		{"legacy existing behaviour remains", 0, legacyBody, "pending", true},
		{"deferred birth still blocks ordinary restore", 1, body565, "complete", false},
	} {
		t.Run(tc.name, func(t *testing.T) {
			if got := shouldRestoreEntryQuests(tc.deferred, tc.body, tc.stage); got != tc.want {
				t.Fatalf("restore=%v want %v", got, tc.want)
			}
		})
	}
}
