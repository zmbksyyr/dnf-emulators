package characters

import (
	"context"
	"dnflocal/internal/catalog"
	"path/filepath"
	"testing"
)

// 2026-09-16 v74 实测:客户端每树剩余 SP 全局量 `0x14F9C2330` 读到 `[0, 570, 0, 0]`,
// 而角色 666 界面显示只剩 55。570 是 15 级的 SP 总量,来自旧实现"第二棵树没学过东西 →
// 剩余 = 整池"。进图门槛 `0x143CFBF10` 取的正是这个数组,导致客户端自己拦下进图。
// SP 是共用池,两棵树必须发同一个剩余值。
func TestRemainingSkillPointsIsOneSharedPool(t *testing.T) {
	store, err := Open(filepath.Join(t.TempDir(), "sp.db"))
	if err != nil {
		t.Fatal(err)
	}
	defer store.Close()
	ctx := context.Background()
	if err = store.OpenLearnedSkills(ctx); err != nil {
		t.Fatal(err)
	}
	gameplay := catalog.Gameplay{}
	gameplay.Source.Checksum = "test-source"
	total, err := gameplay.LevelSP(15)
	if err != nil {
		t.Skip("current gameplay catalog is not loaded in this unit context:", err)
	}
	role := int64(4242)
	if _, err = store.db.ExecContext(ctx, "INSERT INTO learned_skills VALUES(?,?,?,?,?,?)", role, 0, 5, 3, 45, "test-source"); err != nil {
		t.Fatal(err)
	}
	points, err := store.RemainingSkillPoints(ctx, role, 15, gameplay)
	if err != nil {
		t.Fatal(err)
	}
	if points[0] != total-45 || points[1] != total-45 {
		t.Fatalf("both trees must report the same shared remaining pool, got %v with total %d", points, total)
	}
}
