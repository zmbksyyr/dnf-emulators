package modlib

// serverstale_test.go —— MOD 列表上那句「已安装（服务端未编译 → 当前不生效）」。
//
// 业主 2026-10-06 现场：装了含 **server 层 Go 钩子**的 mod（odyssey.hardcore）之后，引擎只
// 落位源码 + 编译一次做静态验证，**不发布那个二进制**；玩家不点「编译服务端」就一路跑旧程序
// （甚至是预编译包，里面连 mod 宿主都没有），而面板显示"已安装"——吃药照吃、死亡照复活。
//
// 这里钉住 ServerStale 的三条判据与两条**绝不能误报**的边界：
//   - 服务端程序里搜不到该 mod 的 id ⇒ stale（bytes.Contains，全文只读一遍）；
//   - 服务端程序不存在 ⇒ stale；
//   - 程序 mtime 早于**该 mod 服务端源码的最新文件时间** ⇒ stale（那次落位之后没重编过）；
//     这条的参照物在 2026-10-07 从"注册表的 InstalledAt"换成了"本 mod 的源码文件"：
//     InstalledAt 会被任何一次重装刷新 —— 哪怕服务端 Go 源码逐字节没变、只改了客户端层；
//     而源码没变时重编又产出逐字节相同的程序、发布那步对相同内容不重写盘，于是程序 mtime
//     永远追不上，面板**永久**卡在「未生效（需编译服务端）」，点多少次编译都修不好。
//     取不到源码目录时才退回 InstalledAt（保守兜底）。
//   - 纯 server.script（Lua 规则脚本，**不参与编译**）⇒ 绝不 stale，只该提示"重启生效"；
//   - 没装（Installed=false）⇒ 绝不 stale。
//
// 判据依赖的"服务端程序路径"复用 internal/config 的解析（ServerBinaryRel →
// ResolveServerPath → DefaultServerBinary），所以夹具就把 exe 摆在那个位置：
// <启动器根>/server/work/dfo-lan/bin/wireprobe-pvf.exe。

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

// ---------------------------------------------------------------- 夹具

// serverHookManifestJSON 造一份"含 server 层 Go 钩子"的清单：这类条目要编进服务端二进制。
func serverHookManifestJSON(id, name string) []byte {
	return mustJSON(map[string]any{
		"schema": 2, "id": id, "version": "1.0.0", "name": name,
		"permissions": []string{"server.hook"},
		"layers": map[string]any{"server": map[string]any{
			"package": ".",
			"hooks":   []any{map[string]any{"name": "server.boot", "note": "用例钩子"}},
		}},
	})
}

// scriptOnlyManifestJSON 造一份"只投放 Lua 规则脚本"的清单：**不参与编译**。
func scriptOnlyManifestJSON(id, name string) []byte {
	return mustJSON(map[string]any{
		"schema": 2, "id": id, "version": "1.0.0", "name": name,
		"permissions": []string{"server.script"},
		"layers": map[string]any{"server": map[string]any{
			"scripts": []string{"server/" + id + ".lua"},
		}},
	})
}

func mustJSON(v any) []byte {
	b, err := json.MarshalIndent(v, "", "  ")
	if err != nil {
		panic(err)
	}
	return b
}

// writeManifestMod 在 mod 库下造一个真 mod 目录（清单 + 附带文件）。
func writeManifestMod(t *testing.T, lib, dirName string, manifest []byte, files map[string][]byte) {
	t.Helper()
	dir := filepath.Join(lib, dirName)
	if err := os.MkdirAll(filepath.Join(dir, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, ManifestName), manifest, 0o644); err != nil {
		t.Fatal(err)
	}
	for rel, data := range files {
		full := filepath.Join(dir, filepath.FromSlash(rel))
		if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(full, data, 0o644); err != nil {
			t.Fatal(err)
		}
	}
}

// writeServerBinary 把"服务端程序"摆到 config 解析出来的那个位置。
func writeServerBinary(t *testing.T, root string, content []byte) string {
	t.Helper()
	p := filepath.Join(root, "server", "work", "dfo-lan", "bin", "wireprobe-pvf.exe")
	if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(p, content, 0o644); err != nil {
		t.Fatal(err)
	}
	return p
}

// writeRegistry 造 <client>\.launcher-mods\modkit\registry.json（"已装"的唯一真源）。
func writeRegistry(t *testing.T, client string, recs []map[string]any) {
	t.Helper()
	p := filepath.Join(client, ".launcher-mods", "modkit", "registry.json")
	if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(p, mustJSON(map[string]any{"schema": 1, "mods": recs}), 0o644); err != nil {
		t.Fatal(err)
	}
}

// serverPackageRecord 造一条"落了服务端 Go 包"的注册表记录。
func serverPackageRecord(id, installedAt string) map[string]any {
	return map[string]any{
		"id": id, "version": "1.0.0", "installedAt": installedAt,
		"entries": []any{map[string]any{
			"kind": "server.package", "target": "mods/" + id,
		}},
	}
}

// serverScriptRecord 造一条"只落了 Lua 规则脚本"的注册表记录。
func serverScriptRecord(id, installedAt string) map[string]any {
	return map[string]any{
		"id": id, "version": "1.0.0", "installedAt": installedAt,
		"entries": []any{map[string]any{
			"kind": "server.script", "target": "mods/" + id + ".lua",
		}},
	}
}

// ---------------------------------------------------------------------------
// 一个"装了三样东西"的现场
// ---------------------------------------------------------------------------

type staleFixture struct {
	lib    string
	client string
	root   string
}

// newStaleFixture 造出库 / 客户端 / 启动器根三件套，并落位三个 mod 目录：
//   - odyssey.hardcore：含 server 层 Go 钩子，**已装**（服务端二进制判据由调用方决定）；
//   - plain.script   ：只有 Lua 规则脚本，**已装**；
//   - never.installed：含 Go 钩子但**没装**。
func newStaleFixture(t *testing.T) staleFixture {
	t.Helper()
	root := t.TempDir()
	f := staleFixture{
		lib:    filepath.Join(root, "mods"),
		client: filepath.Join(root, "client"),
		root:   root,
	}
	if err := os.MkdirAll(f.lib, 0o755); err != nil {
		t.Fatal(err)
	}
	writeManifestMod(t, f.lib, "odyssey.hardcore", serverHookManifestJSON("odyssey.hardcore", "奥德赛强化"),
		map[string][]byte{"server/mod.go": []byte("package mod_odyssey_hardcore\n\nfunc Register() {}\n")})
	writeManifestMod(t, f.lib, "plain.script", scriptOnlyManifestJSON("plain.script", "纯规则"),
		map[string][]byte{"server/plain.script.lua": []byte("-- 规则\n")})
	writeManifestMod(t, f.lib, "never.installed", serverHookManifestJSON("never.installed", "没装的"),
		map[string][]byte{"server/mod.go": []byte("package mod_never_installed\n\nfunc Register() {}\n")})

	writeRegistry(t, f.client, []map[string]any{
		// InstalledAt 摆在上世纪：把"时间戳"这条判据排除掉，让用例只测 id 是否在程序里。
		serverPackageRecord("odyssey.hardcore", "2020-01-01T00:00:00Z"),
		serverScriptRecord("plain.script", "2020-01-01T00:00:00Z"),
	})
	return f
}

func (f staleFixture) list(t *testing.T) map[string]Mod {
	t.Helper()
	s, err := New(f.lib, f.client, f.root)
	if err != nil {
		t.Fatal(err)
	}
	list, _, err := s.List()
	if err != nil {
		t.Fatal(err)
	}
	out := map[string]Mod{}
	for _, m := range list {
		out[m.ID] = m
	}
	return out
}

// ---------------------------------------------------------------------------
// ① 服务端程序里没有这个 mod ⇒ stale；纯 server.script ⇒ 绝不 stale
// ---------------------------------------------------------------------------

func TestServerStaleWhenBinaryLacksModID(t *testing.T) {
	f := newStaleFixture(t)
	// 一颗"不含任何 mod 的"服务端程序（就是业主现场那种预编译包）。
	writeServerBinary(t, f.root, []byte("DFO 115us server binary, no mods bundled here\n"))

	byID := f.list(t)

	got := byID["odyssey.hardcore"]
	if !got.Installed {
		t.Fatalf("前提不成立：odyssey.hardcore 应当是已安装：%+v", got)
	}
	if !got.ServerStale {
		t.Fatalf("服务端程序里搜不到 id，必须报 stale：%+v", got)
	}
	if !strings.Contains(got.ServerNote, "当前不生效") {
		t.Fatalf("ServerNote 要说清「为什么判不生效」：%q", got.ServerNote)
	}
	if !strings.Contains(got.ServerNote, "强制编译服务端") {
		t.Errorf("ServerNote 要指路（点「更新」页的「强制编译服务端」）：%q", got.ServerNote)
	}

	// 纯 Lua 规则脚本不参与编译：它的 id 同样不在二进制里，但**绝不能**报 stale。
	sc := byID["plain.script"]
	if !sc.Installed {
		t.Fatalf("前提不成立：plain.script 应当是已安装：%+v", sc)
	}
	if sc.ServerStale || sc.ServerNote != "" {
		t.Fatalf("纯 server.script 的 mod 不该报 stale（它不参与编译）：%+v", sc)
	}

	// 没装的 mod 更不该报 stale。
	ni := byID["never.installed"]
	if ni.Installed {
		t.Fatalf("前提不成立：never.installed 不该是已安装：%+v", ni)
	}
	if ni.ServerStale || ni.ServerNote != "" {
		t.Fatalf("没装的 mod 不许标 stale（那不是「装了但不生效」）：%+v", ni)
	}
}

// writeServerModuleModSource 在**服务端模块**里造出某个 mod 的落位源码目录
// （`<root>/server/work/dfo-lan/mods/<id>/` + `.modkit-owner` + `mod.json`），
// 并补上 go.mod 让 `modkit.ServerModsLayout` 认得出这是服务端模块 —— 真实安装时
// 这两样都由 modkit 落位，判据③的参照物（源码文件时间）就在这个目录里。
func writeServerModuleModSource(t *testing.T, root, id string, modTime time.Time) {
	t.Helper()
	mod := filepath.Join(root, "server", "work", "dfo-lan")
	dir := filepath.Join(mod, "mods", id)
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(mod, "go.mod"), []byte("module dfolan\n\ngo 1.26\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	// 注意：**每一个**造出来的文件都要回填时间戳 —— 判据③取的是目录里"最新文件"的时间，
	// 漏掉一个（例如 .modkit-owner）就会拿它当参照物，用例会以看不懂的方式红。
	files := map[string]string{
		".modkit-owner": id + "\n",
		"mod.json":      `{"schema":2,"id":"` + id + `"}` + "\n",
		"mod.go":        "package mod_" + strings.ReplaceAll(id, ".", "_") + "\n\nfunc Register() {}\n",
		"config.json":   "{}\n",
	}
	for name, body := range files {
		p := filepath.Join(dir, name)
		if err := os.WriteFile(p, []byte(body), 0o644); err != nil {
			t.Fatal(err)
		}
		if err := os.Chtimes(p, modTime, modTime); err != nil {
			t.Fatal(err)
		}
	}
}

// ---------------------------------------------------------------------------
// ② 程序里能搜到 id ⇒ 不报 stale
// ---------------------------------------------------------------------------

func TestServerStaleFalseWhenBinaryContainsModID(t *testing.T) {
	f := newStaleFixture(t)
	// 含这个 mod 的那颗程序（mod 的 modID 常量会以字符串形式进二进制）。
	writeServerBinary(t, f.root,
		[]byte("DFO 115us server binary\n\x00\x00modID = \"odyssey.hardcore\"\x00\x00\n"))

	got := f.list(t)["odyssey.hardcore"]
	if !got.Installed {
		t.Fatalf("前提不成立：应当是已安装：%+v", got)
	}
	if got.ServerStale {
		t.Fatalf("程序里有这个 mod 的 id，不许报 stale：%+v", got)
	}
	if got.ServerNote != "" {
		t.Errorf("不 stale 时不该有 ServerNote：%q", got.ServerNote)
	}
}

// ---------------------------------------------------------------------------
// ③ 服务端程序不存在 ⇒ stale（读不到就没法证明它在里面）
// ---------------------------------------------------------------------------

func TestServerStaleWhenBinaryMissing(t *testing.T) {
	f := newStaleFixture(t)
	// 故意不摆任何服务端程序。
	got := f.list(t)["odyssey.hardcore"]
	if !got.ServerStale {
		t.Fatalf("服务端程序不存在时必须报 stale：%+v", got)
	}
	if !strings.Contains(got.ServerNote, "读不到服务端程序") {
		t.Errorf("ServerNote 应说明读不到程序：%q", got.ServerNote)
	}
}

// ---------------------------------------------------------------------------
// ④ 程序比这个 mod 的服务端源码还早 ⇒ stale（那次落位之后没重编过）
// ---------------------------------------------------------------------------

// TestServerStaleWhenBinaryOlderThanModSource 钉住第三条判据的**新参照物**：
// 程序里虽然搜得到 id，但它比这个 mod 自己的服务端源码还早 ⇒ 源码落位之后没重编过 ⇒ stale。
//
// 参照物为什么必须是"mod 的源码"而不是"注册表的 InstalledAt"：后者只是"这个包被装了一次"
// 的时间，被任何一次重装刷新；前者才是真正的编译输入。
func TestServerStaleWhenBinaryOlderThanModSource(t *testing.T) {
	f := newStaleFixture(t)
	p := writeServerBinary(t, f.root, []byte("server binary containing odyssey.hardcore\n"))
	// 程序摆在"很久以前"，而这个 mod 的服务端源码是刚刚才落位的。
	old := time.Now().Add(-48 * time.Hour)
	if err := os.Chtimes(p, old, old); err != nil {
		t.Fatal(err)
	}
	writeServerModuleModSource(t, f.root, "odyssey.hardcore", time.Now())

	got := f.list(t)["odyssey.hardcore"]
	if !got.ServerStale {
		t.Fatalf("程序比 mod 服务端源码还早时应报 stale：%+v", got)
	}
	if !strings.Contains(got.ServerNote, "服务端源码") {
		t.Errorf("ServerNote 应指出参照物是 mod 的服务端源码：%q", got.ServerNote)
	}
	if !strings.Contains(got.ServerNote, "当前不生效") {
		t.Errorf("ServerNote 要说清「为什么判不生效」：%q", got.ServerNote)
	}
}

// TestServerStaleFalseWhenOnlyInstalledAtIsNewer 是 2026-10-07 实机现场的回归用例：
// 只改了客户端侧的难度倍率、服务端 Go 源码逐字节没变，重打一次 mod 包（modkit 重新落位
// 同一份源码、注册表 InstalledAt 刷新到现在），程序则是重编过的 —— **绝不能**报 stale。
//
// 修之前这里会红：程序里明明搜得到 id（判据②，在场的直接证据），却被时间戳那条单独定案；
// 而源码没变时重编产出的是逐字节相同的程序、发布那步对相同内容不重写盘，程序 mtime
// 永远追不上 InstalledAt ⇒ 面板永久卡在「未生效（需编译服务端）」，点多少次都修不好。
func TestServerStaleFalseWhenOnlyInstalledAtIsNewer(t *testing.T) {
	f := newStaleFixture(t)
	now := time.Now()
	p := writeServerBinary(t, f.root, []byte("server binary containing odyssey.hardcore\n"))
	// 程序是 20 分钟前编的（这一局正在跑的就是它），而 mod 包刚刚又重装了一次 ——
	// 这正是实机现场的形状：程序比 InstalledAt 旧、却比 mod 的服务端源码新。
	built := now.Add(-20 * time.Minute)
	if err := os.Chtimes(p, built, built); err != nil {
		t.Fatal(err)
	}
	// mod 的服务端源码是两天前落位的（内容一直没变），注册表的 InstalledAt 却是刚刚（重装）。
	writeServerModuleModSource(t, f.root, "odyssey.hardcore", now.Add(-48*time.Hour))
	writeRegistry(t, f.client, []map[string]any{
		serverPackageRecord("odyssey.hardcore", now.Format(time.RFC3339)),
	})

	got := f.list(t)["odyssey.hardcore"]
	if !got.Installed {
		t.Fatalf("前提不成立：应当是已安装：%+v", got)
	}
	if got.ServerStale {
		t.Fatalf("程序比 mod 源码新 ⇒ 不许报 stale（InstalledAt 更晚不算数）：%+v", got)
	}
	if got.ServerNote != "" {
		t.Errorf("不 stale 时不该有 ServerNote：%q", got.ServerNote)
	}
	if got.EffectiveState != "生效" {
		t.Errorf("「生效」列应为「生效」，实际 %q（%s）", got.EffectiveState, got.EffectiveNote)
	}
}

// TestServerStaleFallsBackToInstalledAtWithoutModSource 钉住兜底口径：
// 定位不到 mod 的服务端源码目录时（模块目录不存在等），退回 InstalledAt 判据，不许静默放过。
func TestServerStaleFallsBackToInstalledAtWithoutModSource(t *testing.T) {
	f := newStaleFixture(t) // 夹具里没有服务端模块目录（没有 go.mod / mods/<id>）
	p := writeServerBinary(t, f.root, []byte("server binary containing odyssey.hardcore\n"))
	old := time.Now().Add(-48 * time.Hour)
	if err := os.Chtimes(p, old, old); err != nil {
		t.Fatal(err)
	}
	writeRegistry(t, f.client, []map[string]any{
		serverPackageRecord("odyssey.hardcore", time.Now().Format(time.RFC3339)),
	})

	got := f.list(t)["odyssey.hardcore"]
	if !got.ServerStale {
		t.Fatalf("取不到源码目录时应退回 InstalledAt 口径并报 stale：%+v", got)
	}
	if !strings.Contains(got.ServerNote, "安装时间") {
		t.Errorf("退回口径时 ServerNote 应写清参照物是安装时间：%q", got.ServerNote)
	}
}
