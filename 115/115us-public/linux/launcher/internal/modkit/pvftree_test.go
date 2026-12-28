package modkit

// pvftree_test.go —— 「目录树 = 片段」的判定与清点。

import (
	"os"
	"path/filepath"
	"testing"
)

// TestPlanPVFFragmentsClassifiesCoverAndWeave：合成的 pvf 片段树 +
// 合成归档（含 Dir/a.stk、Dir/b.stk），判定必须是：
// 已存在的两条 = 覆盖；新的一条 = 织入。
func TestPlanPVFFragmentsClassifiesCoverAndWeave(t *testing.T) {
	archive := pvfFixture(t) // 里面有 Dir/a.stk 与 Dir/b.stk
	tree := t.TempDir()
	write := func(rel string, n int) {
		p := filepath.Join(tree, filepath.FromSlash(rel))
		if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(p, make([]byte, n), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	write("Dir/a.stk", 10)      // 已存在 ⇒ 覆盖
	write("dir/B.STK", 20)      // 大小写不同但归一后同一条 ⇒ 覆盖
	write("Dir/new/x.stk", 30)  // 不存在 ⇒ 织入
	write("pvfmod/probe.txt", 5) // 不存在 ⇒ 织入

	frags, err := PlanPVFFragments(tree, archive)
	if err != nil {
		t.Fatalf("PlanPVFFragments: %v", err)
	}
	if len(frags) != 4 {
		t.Fatalf("片段数 = %d，期望 4", len(frags))
	}
	// 按 PVFPath 排序输出
	for _, f := range frags {
		t.Logf("  %s  %-20s → %s（%d 字节）", f.Kind(), f.Rel, f.PVFPath, f.Size)
	}
	want := map[string]bool{
		"dir/a.stk":      true,
		"dir/b.stk":      true,
		"dir/new/x.stk":  false,
		"pvfmod/probe.txt": false,
	}
	for _, f := range frags {
		exp, ok := want[f.PVFPath]
		if !ok {
			t.Fatalf("出现意外片段 %q", f.PVFPath)
		}
		if f.Exists != exp {
			t.Fatalf("%s 判定错：Exists=%v，期望 %v", f.PVFPath, f.Exists, exp)
		}
		if f.Size <= 0 || f.Source == "" {
			t.Fatalf("%s 的 Size/Source 没填：%+v", f.PVFPath, f)
		}
	}
	lines, covered, woven := DescribePVFFragments(frags)
	if covered != 2 || woven != 2 {
		t.Fatalf("合计应为 覆盖 2 / 织入 2，实为 %d / %d", covered, woven)
	}
	for _, l := range lines {
		t.Logf("    %s", l)
	}
}

// TestPlanPVFFragmentsOnRealArchive：真档判定（默认跳过）。
// 用一条**确实存在**的真实路径 + 一条**绝不存在**的路径，验证两个方向都对。
func TestPlanPVFFragmentsOnRealArchive(t *testing.T) {
	archive := os.Getenv("PVF_ADDENTRY_SOURCE")
	if archive == "" {
		t.Skip("未设 PVF_ADDENTRY_SOURCE")
	}
	tree := t.TempDir()
	mk := func(rel string) {
		p := filepath.Join(tree, filepath.FromSlash(rel))
		if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(p, []byte{1, 2, 3, 4, 5}, 0o644); err != nil {
			t.Fatal(err)
		}
	}
	mk("equipment/character/archer/avatar/belt/117530000.equ") // 真档里确有
	mk("pvfmod/selfcheck/never-exists-xyz.txt")                // 绝无

	frags, err := PlanPVFFragments(tree, archive)
	if err != nil {
		t.Fatalf("PlanPVFFragments: %v", err)
	}
	if len(frags) != 2 {
		t.Fatalf("片段数 = %d", len(frags))
	}
	for _, f := range frags {
		t.Logf("  %s  %s", f.Kind(), f.PVFPath)
	}
	if !frags[0].Exists {
		t.Fatalf("真实存在的路径被判成织入：%s", frags[0].PVFPath)
	}
	if frags[1].Exists {
		t.Fatalf("不存在的路径被判成覆盖：%s", frags[1].PVFPath)
	}
}
