package config

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 启动器自更新源的**固定化**（业主 2026-10-07：源切换已禁用，只支持自定义编辑）。
//
// 这条用例把三件事钉住：
//  1. 缺省（没写过设置）读到的就是官方发布仓库 —— 界面上的"固定源"不是靠前端写死的；
//  2. 手工把 endpoint 改成自定义地址**仍然生效**（"只支持自定义编辑"这条出口不能断）；
//  3. 坏地址不落盘，设置文件里的其它字段一个都不能丢。
func TestSetSelfUpdateSourceKeepsCustomEdits(t *testing.T) {
	root := t.TempDir()

	// ① 缺省 = 官方发布仓库。
	ep, br := SelfUpdateSource(root)
	if ep != "https://gitgud.io/yh9/115us-dfolauncher" || br != "master" {
		t.Fatalf("缺省启动器更新源不符：%q · %q", ep, br)
	}

	// 先手工塞一个别的字段，验证改动不会把它冲掉。
	if err := UpdateSettings(root, func(d *Doc) error {
		d.Set("client_dir", "D:/client")
		return nil
	}); err != nil {
		t.Fatal(err)
	}

	// ② 自定义源（玩家手工编辑 / 既有调用点）仍然生效 —— 这正是"保留自定义编辑"。
	if err := SetSelfUpdateSource(root, "https://gitgud.io/RicardoLz/115us-dfolauncher", "master"); err != nil {
		t.Fatalf("写自定义源失败：%v", err)
	}
	ep, br = SelfUpdateSource(root)
	if ep != "https://gitgud.io/yh9/115us-dfolauncher" || br != "master" {
		// 已删除的历史镜像源会被 retiredEndpoint 折回当前唯一源（见 MigrateLegacySources），
		// 这是"其它源删除、默认即主源"的一部分，不是丢设置。
		t.Fatalf("已删除的历史镜像源应折回当前唯一源，实际：%q · %q", ep, br)
	}

	// 真正自定义（不是历史地址）时必须原样读回。
	const custom = "https://example.com/some/launcher"
	if err := SetSelfUpdateSource(root, custom, "stable"); err != nil {
		t.Fatalf("写自定义源失败：%v", err)
	}
	if ep, br = SelfUpdateSource(root); ep != custom || br != "stable" {
		t.Fatalf("自定义源应原样生效，实际：%q · %q", ep, br)
	}

	// 其它字段保留（client_dir 是**设置文件**里的字段，不是 server/launcher.local.json 那份）。
	rawAfter, err := os.ReadFile(filepath.Join(root, "launcher.settings.json"))
	if err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(string(rawAfter), `"D:/client"`) {
		t.Fatalf("改动时丢了 client_dir：\n%s", rawAfter)
	}

	// ③ 坏地址必须被拒、不落盘。
	if err := SetSelfUpdateSource(root, "不是地址", "master"); err == nil {
		t.Fatal("坏地址应被拒绝")
	}
	if ep, _ = SelfUpdateSource(root); ep != custom {
		t.Fatalf("坏地址被写进去了：%q", ep)
	}

	// 设置文件里确实写的是 selfupdate 段（不是 update 段）。
	raw, err := os.ReadFile(filepath.Join(root, "launcher.settings.json"))
	if err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(string(raw), `"selfupdate"`) {
		t.Fatalf("应写进 selfupdate 段：\n%s", raw)
	}
}
