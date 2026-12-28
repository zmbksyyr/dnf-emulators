// profile_repair_test.go —— 守卫交付给「配对修复」的那份结论，以及修复之后体检行怎么说。
//
// 2026-10-06 业主两条硬要求（原话）：「我的要求是不要python，然后其他玩家更新启动器后可以正常使用」。
// 守卫（profile.go）判"这一对读不通"并给出方向；internal/pairfix 拿这份结论去按发布源取回错的那一半。
// 所以这里钉三件事：
//
//	① PairCheck 暴露的方向/账本证据必须与守卫内部判据一致（修复包只靠它决定换哪一半）；
//	② ForgetProfileVerdict 必须让下一次问询真的重新问程序本人（修复刚换完文件，旧结论不能再用）；
//	③ 修过之后体检行必须说出来（换掉过玩家的配置却不告诉他，等于把这件事藏起来）。
package check

import (
	"errors"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// TestPairCheckExposesTheRepairEvidence：方向与账本旁证必须原样交出来。
func TestPairCheckExposesTheRepairEvidence(t *testing.T) {
	body := `{"binary":"bin/wireprobe-pvf.exe","environment":{"DFO_ATTUNEMENT_QUANTITY_MULTIPLIER":"5"}}`
	fakeProbe := func(t *testing.T) {
		t.Helper()
		stubProfileProbe(t, func(exe string, args []string) (string, error) {
			return fieldFailureOutput, errors.New("exit status 1")
		})
	}

	t.Run("源码认识这些键 ⇒ 程序旧（该换程序）", func(t *testing.T) {
		root := profileTestRoot(t, body, true)
		src := filepath.Join(root, "server", "work", "dfo-lan", "internal", "launcher", "profile.go")
		if err := os.MkdirAll(filepath.Dir(src), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(src, []byte("package launcher\n\n// DFO_ATTUNEMENT_QUANTITY_MULTIPLIER\n"), 0o644); err != nil {
			t.Fatal(err)
		}
		fakeProbe(t)
		m := PairCheck(root)
		if m == nil {
			t.Fatal("程序不认这些键时 PairCheck 必须给出结论")
		}
		if !m.ProgramStale || m.ConfigAhead || !m.SourcePresent {
			t.Fatalf("方向应当是「程序旧、源码新」：%+v", m)
		}
		if m.Err == nil || !strings.Contains(m.Err.Error(), "强制编译服务端") {
			t.Fatalf("结论里必须带上方向准确的处置：%v", m.Err)
		}
		if len(m.Keys) != 1 || m.Keys[0] != "DFO_ATTUNEMENT_QUANTITY_MULTIPLIER" {
			t.Fatalf("必须点名那个键：%v", m.Keys)
		}
	})

	t.Run("连源码都不认 ⇒ 配置比程序与源码都新（该换配置）", func(t *testing.T) {
		root := profileTestRoot(t, body, true)
		src := filepath.Join(root, "server", "work", "dfo-lan", "internal", "launcher", "profile.go")
		if err := os.MkdirAll(filepath.Dir(src), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(src, []byte("package launcher\n\nvar flagKeys = map[string]bool{}\n"), 0o644); err != nil {
			t.Fatal(err)
		}
		fakeProbe(t)
		m := PairCheck(root)
		if m == nil || !m.ConfigAhead || m.ProgramStale {
			t.Fatalf("方向应当是「配置比程序与源码都新」：%+v", m)
		}
	})

	t.Run("方向不明（盘上没有源码）", func(t *testing.T) {
		root := profileTestRoot(t, body, true)
		fakeProbe(t)
		m := PairCheck(root)
		if m == nil || m.SourcePresent || m.ProgramStale || m.ConfigAhead {
			t.Fatalf("盘上没有源码时方向必须如实说「不明」：%+v", m)
		}
	})

	t.Run("账本证明配置被发布通道之外改过", func(t *testing.T) {
		root := profileTestRoot(t, body, true)
		doc := `{"source":"x","local":"y","files":{"server/work/dfo-lan/configs/pvf-default.json":` +
			`{"size":1,"sha256":"` + strings.Repeat("ab", 32) + `","want":"` + strings.Repeat("ab", 32) + `"}}}`
		if err := os.WriteFile(filepath.Join(root, filepath.FromSlash(resourceLedgerRel)), []byte(doc), 0o644); err != nil {
			t.Fatal(err)
		}
		fakeProbe(t)
		m := PairCheck(root)
		if m == nil || !m.LedgerKnown || m.LedgerSame {
			t.Fatalf("账本对不上时必须把这条证据交出来（配对修复据此只换配置那一半）：%+v", m)
		}
	})

	t.Run("一致时没有结论（零网络、零写入的前提）", func(t *testing.T) {
		root := profileTestRoot(t, `{"environment":{"DFO_SHOP_OPEN_ALL":"1"}}`, true)
		stubProfileProbe(t, func(exe string, args []string) (string, error) {
			return acceptedOutput, nil
		})
		if m := PairCheck(root); m != nil {
			t.Fatalf("一致时不该有结论：%+v", m)
		}
	})
}

// TestPairDecisionIsWhatThePlayerSaysYesOrNoTo：界面弹的那个「修复 / 取消」确认框，正文只能来自
// 这份结构化结论 —— 键、配置与会话编排程序的位置、方向准确的处置、以及那句后果，一个都不许少。
//
// 2026-10-06 业主决策（原话）：「不需要（打开启动器时静默自愈），只需要在有问题的时候提示玩家，
// 然后给出修复或取消按钮即可」—— "提示玩家"提示的就是这一份；少一个字段，玩家就得多猜一次。
func TestPairDecisionIsWhatThePlayerSaysYesOrNoTo(t *testing.T) {
	root := profileTestRoot(t, `{"binary":"bin/wireprobe-pvf.exe","environment":{"DFO_ATTUNEMENT_QUANTITY_MULTIPLIER":"5"}}`, true)
	src := filepath.Join(root, "server", "work", "dfo-lan", "internal", "launcher", "profile.go")
	if err := os.MkdirAll(filepath.Dir(src), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(src, []byte("package launcher\n\n// DFO_ATTUNEMENT_QUANTITY_MULTIPLIER\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	stubProfileProbe(t, func(exe string, args []string) (string, error) {
		return fieldFailureOutput, errors.New("exit status 1")
	})

	m := PairCheck(root)
	if m == nil {
		t.Fatal("程序不认这些键时必须给出结论")
	}
	d := m.Decision()
	if len(d.Keys) != 1 || d.Keys[0] != "DFO_ATTUNEMENT_QUANTITY_MULTIPLIER" {
		t.Errorf("确认框必须点名程序读不懂的那个键，得到 %v", d.Keys)
	}
	// 路径给的是**包根相对**路径：玩家在整合包里照着找得到，也不至于把一长串盘符塞进对话框。
	if d.ProfileRel != pvfProfileRel {
		t.Errorf("配置路径应当是包根相对路径 %q，得到 %q", pvfProfileRel, d.ProfileRel)
	}
	if !strings.Contains(d.ProgramRel, "dfolauncher.exe") || filepath.IsAbs(d.ProgramRel) {
		t.Errorf("程序路径应当是包根相对路径（含 dfolauncher.exe），得到 %q", d.ProgramRel)
	}
	// 方向准确的处置（就是守卫那份文案：该重编还是该换资源）。
	for _, want := range []string{"DFO_ATTUNEMENT_QUANTITY_MULTIPLIER", "程序旧、源码新", "强制编译服务端"} {
		if !strings.Contains(d.Advice, want) {
			t.Errorf("确认框里的处置缺少 %q（方向说错了玩家就白等一次编译）：\n%s", want, d.Advice)
		}
	}
	// 后果那句话是业主原话。
	if d.Consequence != PairDecisionConsequence ||
		!strings.Contains(d.Consequence, "不修复就无法启动") ||
		!strings.Contains(d.Consequence, "程序读不懂这份配置") {
		t.Errorf("确认框必须给一句后果（业主原话：不修复就无法启动，程序读不懂这份配置），得到 %q", d.Consequence)
	}
	// 一致 / 无法判定时根本不该有结论（界面也就不该弹框）——这是"没修、也没写"的前提。
	if d2 := (*PairMismatch)(nil).Decision(); d2.Advice != "" || len(d2.Keys) != 0 || d2.Consequence != "" {
		t.Errorf("空结论只该给空载荷（拿不到结论就不弹框），不许凭空造键或处置：%+v", d2)
	}
}

// TestForgetProfileVerdictAsksTheProgramAgain：修复换完文件之后，复核必须是**重新问过程序本人**的
// 结论，不许读修复前的旧账（缓存按 mtime/size 失效，不能拿它当"修复后已复核"的证据）。
func TestForgetProfileVerdictAsksTheProgramAgain(t *testing.T) {
	root := profileTestRoot(t, `{"environment":{"DFO_SHOP_OPEN_ALL":"1"}}`, true)
	calls := 0
	stubProfileProbe(t, func(exe string, args []string) (string, error) {
		calls++
		return acceptedOutput, nil
	})
	if m := PairCheck(root); m != nil {
		t.Fatalf("不该有结论：%+v", m)
	}
	if calls != 1 {
		t.Fatalf("第一次问询应当走到程序本人，实际 %d 次", calls)
	}
	_ = PairCheck(root) // 缓存命中：不再问
	if calls != 1 {
		t.Fatalf("同一个 (程序, 配置) 组合只该问一次，实际 %d 次", calls)
	}
	ForgetProfileVerdict(root)
	_ = PairCheck(root)
	if calls != 2 {
		t.Fatalf("丢掉缓存之后必须重新问程序本人，实际 %d 次", calls)
	}
}

// TestProfileCheckItemReportsTheLastPairRepair：修过之后体检行要说出来 —— 换掉过玩家的配置
// 却只显示"与服务端程序匹配"，等于把这件事藏起来（备份路径也必须能看到）。
func TestProfileCheckItemReportsTheLastPairRepair(t *testing.T) {
	root := profileTestRoot(t, `{"environment":{"DFO_SHOP_OPEN_ALL":"1"}}`, true)
	stubProfileProbe(t, func(exe string, args []string) (string, error) {
		return acceptedOutput, nil
	})
	prev := repairNoteFor
	t.Cleanup(func() { repairNoteFor = prev })

	// 没修过：照旧只说匹配（不能凭空造出"修复过"）。
	if it := profileCheckItem(root); it.Level != LevelOK || strings.Contains(it.Value, "修复") || it.Detail != "" {
		t.Fatalf("没修过时不该提修复：%+v", it)
	}

	SetRepairNote(func(got string) string {
		if got != root {
			return ""
		}
		return "本项由启动器按发布源自动修复过；旧文件备份 " +
			"server/work/dfo-lan/runtime/config-backup/pvf-default-20261006-020000.json"
	})
	it := profileCheckItem(root)
	if it.Level != LevelOK {
		t.Fatalf("修好之后仍是 ok（这一对现在读得通）：%+v", it)
	}
	if !strings.Contains(it.Value, "修复") {
		t.Errorf("体检行必须说「这一对刚被修过」：%+v", it)
	}
	if !strings.Contains(it.Detail, "config-backup/pvf-default-20261006-020000.json") {
		t.Errorf("体检行必须带上备份路径（玩家要能找回自己那份配置）：%+v", it)
	}
}
