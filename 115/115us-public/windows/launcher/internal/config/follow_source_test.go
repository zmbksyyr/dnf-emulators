package config

import (
	"bytes"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func writeSettings(t *testing.T, body string) string {
	t.Helper()
	dir := t.TempDir()
	if err := os.WriteFile(filepath.Join(dir, "launcher.settings.json"), []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	return dir
}

// 旧配置里的本地演练源（M4 时期的 httpdir）应被忽略并回退到缺省源。
func TestUpdateSourceFallsBackOnInvalidEndpoint(t *testing.T) {
	root := writeSettings(t, `{"update":{"provider":"httpdir","endpoint":"http://127.0.0.1:8899"}}`)
	ep, br, enabled := UpdateSource(root)
	if ep != defaultUpdateEndpoint {
		t.Fatalf("无效地址应回退缺省源，实际：%q", ep)
	}
	if br != defaultUpdateBranch || !enabled {
		t.Fatalf("其余缺省值应保持：%q %v", br, enabled)
	}
}

// 其它无效形态（相对路径、缺仓库段）同样回退。
func TestUpdateSourceInvalidVariants(t *testing.T) {
	for _, bad := range []string{
		"127.0.0.1:8899",
		"https://gitgud.io/",
		"https://gitgud.io/user",
		"ftp://gitgud.io/user/repo",
	} {
		root := writeSettings(t, `{"update":{"endpoint":"`+bad+`"}}`)
		if ep, _, _ := UpdateSource(root); ep != defaultUpdateEndpoint {
			t.Fatalf("无效地址 %q 应回退缺省源，实际：%q", bad, ep)
		}
	}
}

// 合法的自定义源（含自建 GitLab）应生效。
func TestUpdateSourceCustom(t *testing.T) {
	root := writeSettings(t,
		`{"update":{"endpoint":"https://gitlab.example.com/team/repo","branch":"v1.0.3","enabled":false}}`)
	ep, br, enabled := UpdateSource(root)
	if ep != "https://gitlab.example.com/team/repo" || br != "v1.0.3" || enabled {
		t.Fatalf("自定义源未生效：%q %q %v", ep, br, enabled)
	}
}

// 没有配置文件时用缺省值。
func TestUpdateSourceDefaults(t *testing.T) {
	ep, br, enabled := UpdateSource(t.TempDir())
	if ep != defaultUpdateEndpoint || br != defaultUpdateBranch || !enabled {
		t.Fatalf("缺省值不符：%q %q %v", ep, br, enabled)
	}
}

// SetUpdateSource 往返：合法源写入后读取一致，且保留设置文件里的其它字段。
func TestSetUpdateSourceRoundTrip(t *testing.T) {
	root := writeSettings(t, `{"onboarding":{"done":true},"window":{"width":1200}}`)
	if err := SetUpdateSource(root, "https://gitgud.io/fuckworld/115", "main"); err != nil {
		t.Fatalf("写入合法源失败：%v", err)
	}
	ep, br, enabled := UpdateSource(root)
	if ep != "https://gitgud.io/fuckworld/115" || br != "main" || !enabled {
		t.Fatalf("读回不符：%q %q %v", ep, br, enabled)
	}
	d, err := LoadSettings(root)
	if err != nil {
		t.Fatal(err)
	}
	if ob, _ := d.GetAny("onboarding").(map[string]any); ob == nil || ob["done"] != true {
		t.Fatal("其它字段被覆盖：onboarding.done 应保留")
	}
}

// SetUpdateSource 校验：非法地址直接报错且不落盘（仍读回旧值/缺省值）。
func TestSetUpdateSourceRejectsInvalid(t *testing.T) {
	root := writeSettings(t, `{"update":{"endpoint":"https://gitlab.example.com/team/repo","branch":"main"}}`)
	for _, bad := range []string{
		"", "127.0.0.1:8899", "https://gitgud.io/", "https://gitgud.io/user", "ftp://host/u/r",
	} {
		if err := SetUpdateSource(root, bad, "main"); err == nil {
			t.Fatalf("非法地址 %q 应报错", bad)
		}
		ep, _, _ := UpdateSource(root)
		if ep != "https://gitlab.example.com/team/repo" {
			t.Fatalf("非法地址 %q 不应落盘，实际：%q", bad, ep)
		}
	}
}

// ---------- 更新源固定为主源、其它源删除（业主 2026-10-07 定稿）----------
//
// 现场：业主明确要求「服务端为 https://gitgud.io/fuckworld/115，启动器为
// https://gitgud.io/yh9/115us-dfolauncher，其他的源删除，默认为主源，不支持源切换功能
// （禁用即可，只支持自定义编辑），不再支持源自动回退到备用源功能」。
//
// 于是：缺省表里只剩这两项；历年被当缺省的 GitHub 镜像与已删除的 RicardoLz 备用源在**读设置**
// 与**一次性迁移**两处都折回当前主源；玩家自己填的第三方源一个字不动。

// 缺省值必须恰好是业主点名的那两个主源，而且缺省值里不许再出现任何已删除的源。
func TestDefaultSourcesAreTheTwoPinnedMains(t *testing.T) {
	if defaultUpdateEndpoint != "https://gitgud.io/fuckworld/115" {
		t.Fatalf("服务端源缺省值应为 fuckworld/115，实际 %q", defaultUpdateEndpoint)
	}
	if defaultUpdateBranch != "main" {
		t.Fatalf("服务端源缺省分支应为 main，实际 %q", defaultUpdateBranch)
	}
	if defaultSelfUpdateEndpoint != "https://gitgud.io/yh9/115us-dfolauncher" {
		t.Fatalf("启动器源缺省值应为 yh9/115us-dfolauncher，实际 %q", defaultSelfUpdateEndpoint)
	}
	if defaultSelfUpdateBranch != "master" {
		t.Fatalf("启动器源缺省分支应为 master，实际 %q", defaultSelfUpdateBranch)
	}
	for _, banned := range []string{"RicardoLz", "suiyuxuan64-ship-it", "KinkOwO", "github.com"} {
		for _, got := range []string{defaultUpdateEndpoint, defaultSelfUpdateEndpoint} {
			if strings.Contains(got, banned) {
				t.Fatalf("缺省源里不该再出现已删除的源 %q：%q", banned, got)
			}
		}
	}
	// 历史源清单本身必须只由"已删除的地址"组成（迁移用），不该混进任何当前主源。
	for _, list := range [][]string{retiredUpdateEndpoints, retiredSelfUpdateEndpoints} {
		for _, e := range list {
			if e == defaultUpdateEndpoint || e == defaultSelfUpdateEndpoint {
				t.Fatalf("已删除源清单里不该出现当前主源：%q", e)
			}
		}
	}
}

// 存量设置里写着"已删除的历史源"：读出来就应当是**当前唯一主源**（玩家不必重新选源），
// 两条读路径都要认：服务端跟随（UpdateSource）与发布仓库侧（ReleaseSource）。
func TestRetiredEndpointsReadAsCurrentDefault(t *testing.T) {
	for _, stored := range []string{
		"https://github.com/suiyuxuan64-ship-it/115",
		"https://github.com/KinkOwO/115",
		"https://gitgud.io/RicardoLz/115",
		"https://gitgud.io/RicardoLz/115/",           // 手改多一个斜杠也要认
		"https://gitgud.io/ricardolz/115",            // 大小写不敏感
		"https://github.com/kinkowo/115",             // 同上
		"https://github.com/SUIYUXUAN64-SHIP-IT/115", // 同上
	} {
		root := writeSettings(t, `{"update":{"endpoint":"`+stored+`","branch":"main"}}`)
		if ep, br, en := UpdateSource(root); ep != defaultUpdateEndpoint || br != "main" || !en {
			t.Fatalf("已删除的源 %q 应按当前主源用：%q %q %v", stored, ep, br, en)
		}
		if ep, br := ReleaseSource(root); ep != defaultUpdateEndpoint || br != "main" {
			t.Fatalf("发布仓库侧（预编译包/清单）也应按当前主源用：%q %q", ep, br)
		}
	}
	// 启动器自更新侧的已删除镜像源同理。
	root := writeSettings(t, `{"selfupdate":{"endpoint":"https://gitgud.io/RicardoLz/115us-dfolauncher","branch":"master"}}`)
	if ep, br := SelfUpdateSource(root); ep != defaultSelfUpdateEndpoint || br != "master" {
		t.Fatalf("已删除的启动器镜像源应按当前主源用：%q %q", ep, br)
	}
}

// 玩家自己填的第三方源（本机现场就是业主自选的源）必须**逐字节不变**：折回只认"恰好等于
// 已删除地址"的值，绝不替玩家换源 —— 换源比什么都糟。
func TestRetiredEndpointsLeaveCustomSourceAlone(t *testing.T) {
	const custom = "https://gitlab.example.com/team/repo"
	root := writeSettings(t, `{"update":{"endpoint":"`+custom+`","branch":"v1"}}`)
	if ep, br, _ := UpdateSource(root); ep != custom || br != "v1" {
		t.Fatalf("自定义源应原样生效：%q %q", ep, br)
	}
	if ep, _ := ReleaseSource(root); ep != custom {
		t.Fatalf("发布仓库侧的自定义源也应原样生效：%q", ep)
	}
}

// 迁移：把已删除的历史源改写一次 → 当前主源；同时清掉已不再被读取的 fallback_*；
// 别的字段一个不丢；第二次运行是彻底的 no-op（连盘都不写）。
func TestMigrateLegacySourcesRewritesOnce(t *testing.T) {
	root := writeSettings(t,
		`{"onboarding":{"done":true},"update":{"endpoint":"https://github.com/KinkOwO/115",`+
			`"branch":"main","follow_latest":true,"fallback_endpoint":"https://gitgud.io/RicardoLz/115",`+
			`"fallback_branch":"main"},"selfupdate":{"endpoint":"https://gitgud.io/RicardoLz/115us-dfolauncher",`+
			`"branch":"master","fallback_endpoint":"https://gitgud.io/RicardoLz/115us-dfolauncher",`+
			`"fallback_branch":"master"}}`)
	path := filepath.Join(root, "launcher.settings.json")

	notice, err := MigrateLegacySources(root)
	if err != nil {
		t.Fatalf("迁移不该报错：%v", err)
	}
	if notice == "" || !strings.Contains(notice, defaultUpdateEndpoint) {
		t.Fatalf("迁移要留一句能进日志的说明（含新地址），实际 %q", notice)
	}

	raw, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	for _, gone := range []string{"RicardoLz", "KinkOwO", "fallback_endpoint", "fallback_branch"} {
		if strings.Contains(string(raw), gone) {
			t.Fatalf("设置文件里不该再有 %q，实际：%s", gone, raw)
		}
	}
	d, err := LoadSettings(root)
	if err != nil {
		t.Fatal(err)
	}
	if ob, _ := d.GetAny("onboarding").(map[string]any); ob == nil || ob["done"] != true {
		t.Fatal("迁移不能丢掉别的字段：onboarding.done 应保留")
	}
	upd, _ := d.GetAny("update").(map[string]any)
	if upd == nil || upd["follow_latest"] != true || upd["branch"] != "main" {
		t.Fatalf("迁移不能丢掉同段的其它键：branch / follow_latest 应保留，实际 %v", upd)
	}
	if ep, br, en := UpdateSource(root); ep != defaultUpdateEndpoint || br != "main" || !en {
		t.Fatalf("迁移后读回不符：%q %q %v", ep, br, en)
	}
	if ep, br := SelfUpdateSource(root); ep != defaultSelfUpdateEndpoint || br != "master" {
		t.Fatalf("迁移后启动器侧读回不符：%q %q", ep, br)
	}

	// 幂等：再跑一次没有可改的东西 —— 不返回说明，也**不写盘**（字节完全一致）。
	before, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	if again, err := MigrateLegacySources(root); err != nil || again != "" {
		t.Fatalf("第二次迁移应当是安静的 no-op：notice=%q err=%v", again, err)
	}
	after, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(before, after) {
		t.Fatal("第二次迁移不该写盘（幂等）")
	}
}

// 自定义源：endpoint **一个字都不动**（只支持自定义编辑），但失效的 fallback_* 仍然清掉 ——
// 那两个键已不被任何代码读取，留着只会让玩家以为"自动回退还在"。
func TestMigrateLegacySourcesLeavesCustomEndpointAlone(t *testing.T) {
	const custom = "https://gitlab.example.com/team/repo"
	root := writeSettings(t,
		`{"game":{"launch":"native"},"update":{"endpoint":"`+custom+`","branch":"main","enabled":true,`+
			`"fallback_endpoint":"https://gitgud.io/RicardoLz/115","fallback_branch":"main","channel":"dev"}}`)

	notice, err := MigrateLegacySources(root)
	if err != nil {
		t.Fatalf("迁移不该报错：%v", err)
	}
	if strings.Contains(notice, custom) {
		t.Fatalf("自定义源不该被改写，实际说明 %q", notice)
	}
	// 明确断言这个自定义地址仍然生效（不是靠"什么都没发生"间接推断）。
	if ep, br, en := UpdateSource(root); ep != custom || br != "main" || !en {
		t.Fatalf("自定义源应原样生效：%q %q %v", ep, br, en)
	}
	if ep, _ := ReleaseSource(root); ep != custom {
		t.Fatalf("发布仓库侧的自定义源也应原样生效：%q", ep)
	}
	// 失效的 fallback_* 必须已清掉（这是本次唯一允许改动的部分）。
	d, err := LoadSettings(root)
	if err != nil {
		t.Fatal(err)
	}
	upd, _ := d.GetAny("update").(map[string]any)
	if hasFallbackKeys(upd) {
		t.Fatalf("失效的 fallback_* 应被清掉，实际 %v", upd)
	}
	if upd["channel"] != "dev" {
		t.Fatalf("同段其它键应保留：%v", upd)
	}
}


