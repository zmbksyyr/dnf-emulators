package database

import (
	"testing"
)

// 周限 3 次：前三次命中、第四次拒绝且计数停在 3；换周键后重新从 0 开始。
func TestClaimDungeonEntryWeeklyLimit(t *testing.T) {
	store, ctx := sqlcTestStore(t)
	const character = int64(7)
	const dungeon = uint32(100003630)
	const week = "2026-11-02"
	periods := []DungeonEntryPeriod{{Type: DungeonEntryPeriodWeekly, Key: week, Limit: 3}}

	for i := 1; i <= 3; i++ {
		claim, err := store.ClaimDungeonEntry(ctx, character, dungeon, periods)
		if err != nil {
			t.Fatalf("claim %d: %v", i, err)
		}
		if !claim.OK {
			t.Fatalf("claim %d rejected: %+v", i, claim)
		}
		used, err := store.DungeonEntriesUsed(ctx, character, dungeon, DungeonEntryPeriodWeekly, week)
		if err != nil {
			t.Fatalf("used after claim %d: %v", i, err)
		}
		if used != int64(i) {
			t.Fatalf("used after claim %d = %d, want %d", i, used, i)
		}
	}

	claim, err := store.ClaimDungeonEntry(ctx, character, dungeon, periods)
	if err != nil {
		t.Fatalf("4th claim: %v", err)
	}
	if claim.OK {
		t.Fatalf("4th claim should be rejected, got %+v", claim)
	}
	if claim.MissType != DungeonEntryPeriodWeekly || claim.MissUsed != 3 {
		t.Fatalf("miss = type %d used %d, want weekly/3", claim.MissType, claim.MissUsed)
	}
	// 被拒的那次不能留下额度（条件 UPDATE 未命中 ⇒ 无写入）。
	if used, err := store.DungeonEntriesUsed(ctx, character, dungeon, DungeonEntryPeriodWeekly, week); err != nil || used != 3 {
		t.Fatalf("used after rejected claim = %d err=%v, want 3", used, err)
	}

	// UTC+8 换周后重新计数。
	next := []DungeonEntryPeriod{{Type: DungeonEntryPeriodWeekly, Key: "2026-11-09", Limit: 3}}
	if claim, err := store.ClaimDungeonEntry(ctx, character, dungeon, next); err != nil || !claim.OK {
		t.Fatalf("next week claim: %+v %v", claim, err)
	}
}

// 日/周必须在同一事务内占用：周额度已满时，日额度必须一起回滚（不能出现日限已经 -1）。
func TestClaimDungeonEntryRollsBackBothPeriods(t *testing.T) {
	store, ctx := sqlcTestStore(t)
	const character = int64(8)
	const dungeon = uint32(100005013)
	const week = "2026-11-02"
	const day = "2026-11-05"
	weekly := []DungeonEntryPeriod{{Type: DungeonEntryPeriodWeekly, Key: week, Limit: 2}}
	for i := 0; i < 2; i++ {
		if claim, err := store.ClaimDungeonEntry(ctx, character, dungeon, weekly); err != nil || !claim.OK {
			t.Fatalf("seed weekly %d: %+v %v", i, claim, err)
		}
	}

	both := []DungeonEntryPeriod{
		{Type: DungeonEntryPeriodDaily, Key: day, Limit: 5},
		{Type: DungeonEntryPeriodWeekly, Key: week, Limit: 2},
	}
	claim, err := store.ClaimDungeonEntry(ctx, character, dungeon, both)
	if err != nil {
		t.Fatalf("combined claim: %v", err)
	}
	if claim.OK {
		t.Fatalf("combined claim should be rejected on the weekly period, got %+v", claim)
	}
	if claim.MissType != DungeonEntryPeriodWeekly || claim.MissUsed != 2 {
		t.Fatalf("miss = type %d used %d, want weekly/2", claim.MissType, claim.MissUsed)
	}
	if used, err := store.DungeonEntriesUsed(ctx, character, dungeon, DungeonEntryPeriodDaily, day); err != nil || used != 0 {
		t.Fatalf("daily used after rollback = %d err=%v, want 0", used, err)
	}
}
