package config

// ui_variant_test.go —— 界面档位（简洁版 / 直观版）落盘的守门（第四十四批）。
//
// 这一行设置是"两棵界面树并存"唯一的开关：设置文件里的值决定启动器打开哪一棵。
// 钉四件事：
//	① 缺省必须是简洁版 —— 已装机器的界面骨架不该因为一次升级被换成另一版；
//	② 写进去读得回来，且只动「界面」这一行，其它段原样留着（同一份文件也承载游戏模式/更新源/账号）；
//	③ 非法值一律拒绝且**不落盘**（打错字却静默存成另一档，界面上完全看不出没切换成功）；
//	④ 被手改坏的值（类型不对 / 没听过的档位名）按缺省处理，不能让启动器开不出界面。

import (
	"os"
	"testing"
)

func TestUiVariantDefaultsToSimple(t *testing.T) {
	root := t.TempDir()
	if got := UiVariant(root); got != UiVariantSimple {
		t.Fatalf("没有设置文件时缺省档应是简洁版，实际 %q", got)
	}
	if label := UiVariantLabel(UiVariantSimple); label != "简洁版" {
		t.Errorf("简洁版的显示名应是「简洁版」，实际 %q", label)
	}
	if label := UiVariantLabel(UiVariantIntuitive); label != "直观版" {
		t.Errorf("直观版的显示名应是「直观版」，实际 %q", label)
	}
	// 未知值一律按缺省的显示名走（界面拿它显示"这一页是哪版"，不该出现空字符串）。
	if label := UiVariantLabel("别的名字"); label != "简洁版" {
		t.Errorf("未知档位应显示缺省档名，实际 %q", label)
	}
}

func TestUiVariantRoundTrip(t *testing.T) {
	root := t.TempDir()
	if err := SetUiVariant(root, UiVariantIntuitive); err != nil {
		t.Fatal(err)
	}
	if got := UiVariant(root); got != UiVariantIntuitive {
		t.Fatalf("写入直观版后应读回直观版，实际 %q", got)
	}
	if err := SetUiVariant(root, UiVariantSimple); err != nil {
		t.Fatal(err)
	}
	if got := UiVariant(root); got != UiVariantSimple {
		t.Fatalf("切回简洁版后应读回简洁版，实际 %q", got)
	}
}

// ③：值集只有两档，判据收在这里（界面不复制它）。带空白与大小写差异的合法值认，别的都拒。
func TestValidUiVariantClosesTheValueSet(t *testing.T) {
	for _, ok := range []string{UiVariantSimple, UiVariantIntuitive, " SIMPLE ", "Intuitive"} {
		if !ValidUiVariant(ok) {
			t.Errorf("%q 应被认作合法档位", ok)
		}
	}
	for _, bad := range []string{"", "  ", "简洁版", "intuitive2", "ui", "postgres", "pg"} {
		if ValidUiVariant(bad) {
			t.Errorf("%q 不该被认作合法档位", bad)
		}
		if got := NormalizeUiVariant(bad); got != UiVariantSimple {
			t.Errorf("NormalizeUiVariant(%q) 应回落缺省档，实际 %q", bad, got)
		}
	}
}

// ③：非法值报错且**一个字节都不写**（不能把玩家的档位悄悄改掉）。
func TestSetUiVariantRejectsUnknownWithoutWriting(t *testing.T) {
	root := t.TempDir()
	if err := SetUiVariant(root, UiVariantIntuitive); err != nil {
		t.Fatal(err)
	}
	before, err := os.ReadFile(SettingsPath(root))
	if err != nil {
		t.Fatal(err)
	}
	if err := SetUiVariant(root, "直观版"); err == nil {
		t.Fatal("中文档位名应被拒绝（合法值只有两档的英文标识）")
	}
	after, err := os.ReadFile(SettingsPath(root))
	if err != nil {
		t.Fatal(err)
	}
	if string(before) != string(after) {
		t.Error("被拒绝的写入不得改动设置文件")
	}
	if got := UiVariant(root); got != UiVariantIntuitive {
		t.Errorf("拒绝之后档位应保持原样，实际 %q", got)
	}
}

// ②：切档只动「界面」这一行，其它段原样留着。
func TestSetUiVariantKeepsOtherSections(t *testing.T) {
	root := t.TempDir()
	if err := SetGameMode(root, GameModeOdyssey); err != nil {
		t.Fatal(err)
	}
	if err := SetAccount(root, "Tomeu-2"); err != nil {
		t.Fatal(err)
	}
	if err := SetUiVariant(root, UiVariantIntuitive); err != nil {
		t.Fatal(err)
	}
	if got := GameMode(root); got != GameModeOdyssey {
		t.Errorf("切界面档不应动到游戏模式，实际 %q", got)
	}
	if got := Account(root); got != "Tomeu-2" {
		t.Errorf("切界面档不应动到登录账号，实际 %q", got)
	}
}

// ④：被手改坏的那一行按缺省处理，不让启动器开不出界面。
func TestUiVariantToleratesHandEditedDoc(t *testing.T) {
	root := t.TempDir()
	for _, raw := range []string{
		`{"ui":{"variant":"直观版"}}`,
		`{"ui":{"variant":42}}`,
		`{"ui":{"variant":null}}`,
		`{"ui":"not-an-object"}`,
		`{"ui":{}}`,
	} {
		if err := os.WriteFile(SettingsPath(root), []byte(raw), 0o644); err != nil {
			t.Fatal(err)
		}
		if got := UiVariant(root); got != UiVariantSimple {
			t.Errorf("%s 应回落简洁版，实际 %q", raw, got)
		}
	}
}

// 手改坏之后仍能正常切档（坏值不能把这一行永久锁死）。
func TestSetUiVariantRecoversFromHandEditedSection(t *testing.T) {
	root := t.TempDir()
	if err := os.WriteFile(SettingsPath(root), []byte(`{"ui":{"variant":42},"game":{"mode":"odyssey"}}`), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := SetUiVariant(root, UiVariantIntuitive); err != nil {
		t.Fatalf("坏类型那一行应能被正常覆盖：%v", err)
	}
	if got := UiVariant(root); got != UiVariantIntuitive {
		t.Errorf("应读回直观版，实际 %q", got)
	}
	if got := GameMode(root); got != GameModeOdyssey {
		t.Errorf("覆盖那一行时不得动到游戏模式，实际 %q", got)
	}
}
