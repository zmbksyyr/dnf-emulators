package catalog

import (
	"strings"
	"testing"
)

func entryLimitDoc(limits ...DungeonEntryLimit) *DungeonUnlocks {
	doc := &DungeonUnlocks{Version: 1, EntryLimits: limits}
	doc.Difficulties = []DungeonUnlock{
		{Difficulty: 0, Name: "普通", MinLevel: 1},
		{Difficulty: 1, Name: "噩梦", MinLevel: 50},
		{Difficulty: 2, Name: "地狱", MinLevel: 72},
		{Difficulty: 3, Name: "深渊", MinLevel: 105},
	}
	doc.FinalPool.Difficulty = 3
	doc.FinalPool.MinLevel = 115
	return doc
}

func TestDungeonEntryLimitsValidation(t *testing.T) {
	cases := []struct {
		name  string
		limit DungeonEntryLimit
		want  string
	}{
		{"zero dungeon", DungeonEntryLimit{DailyLimit: 1}, "dungeon_id must be > 0"},
		{"no limits", DungeonEntryLimit{DungeonID: 1}, "neither daily_limit nor weekly_limit"},
		{"too large", DungeonEntryLimit{DungeonID: 1, WeeklyLimit: 101}, "limits must be <= 100"},
	}
	for _, tc := range cases {
		err := entryLimitDoc(tc.limit).validate()
		if err == nil || !strings.Contains(err.Error(), tc.want) {
			t.Errorf("%s: err = %v, want substring %q", tc.name, err, tc.want)
		}
	}
	dup := entryLimitDoc(
		DungeonEntryLimit{DungeonID: 1, WeeklyLimit: 3},
		DungeonEntryLimit{DungeonID: 1, DailyLimit: 1},
	)
	if err := dup.validate(); err == nil || !strings.Contains(err.Error(), "duplicate dungeon_id") {
		t.Errorf("duplicate dungeon: err = %v", err)
	}
	if err := entryLimitDoc(DungeonEntryLimit{DungeonID: 100003630, WeeklyLimit: 3}).validate(); err != nil {
		t.Fatalf("valid doc rejected: %v", err)
	}
}

// 加载期注入只改配置点名的副本，别的副本保持 0（= 不限制）。
func TestApplyEntryLimitsInjectsDefinition(t *testing.T) {
	doc := entryLimitDoc(DungeonEntryLimit{DungeonID: 100003630, WeeklyLimit: 3})
	catalog := &DungeonCatalog{Dungeons: map[uint32]DungeonDefinition{
		100003630: {ID: 100003630},
		100005013: {ID: 100005013},
	}}
	if err := doc.ApplyEntryLimits(catalog); err != nil {
		t.Fatalf("apply: %v", err)
	}
	limited := catalog.Dungeons[100003630]
	if limited.WeeklyLimit != 3 || limited.DailyLimit != 0 {
		t.Fatalf("limited dungeon = daily %d weekly %d, want 0/3", limited.DailyLimit, limited.WeeklyLimit)
	}
	other := catalog.Dungeons[100005013]
	if other.WeeklyLimit != 0 || other.DailyLimit != 0 {
		t.Fatalf("untouched dungeon = daily %d weekly %d, want 0/0", other.DailyLimit, other.WeeklyLimit)
	}
	if lim, ok := doc.EntryLimit(100003630); !ok || lim.WeeklyLimit != 3 {
		t.Fatalf("EntryLimit = %+v %v", lim, ok)
	}
	if _, ok := doc.EntryLimit(100005013); ok {
		t.Fatal("EntryLimit should report unconfigured dungeon as absent")
	}
}

// 配置点名了一个 PVF 里不存在的副本必须报错：否则表现为「那个副本其实没限流」。
func TestApplyEntryLimitsRejectsUnknownDungeon(t *testing.T) {
	doc := entryLimitDoc(DungeonEntryLimit{DungeonID: 100003630, WeeklyLimit: 3})
	catalog := &DungeonCatalog{Dungeons: map[uint32]DungeonDefinition{100005013: {ID: 100005013}}}
	if err := doc.ApplyEntryLimits(catalog); err == nil || !strings.Contains(err.Error(), "absent from the loaded dungeon catalog") {
		t.Fatalf("err = %v, want absent-dungeon error", err)
	}
	if err := doc.ApplyEntryLimits(nil); err == nil || !strings.Contains(err.Error(), "not assembled") {
		t.Fatalf("nil catalog err = %v, want not-assembled error", err)
	}
}
