package modlib

// enable_test.go —— 「启用」列的落点判定与写入（业主 2026-10-11：客户端层也要**真开关**，
// 并且开关单独占一列）。
//
// 为什么单独钉一档：一个 mod 的"启不启用"在这套架构里**不是一件事** ——
//   服务端半在 <服务端模块>\mods\enabled.json（服务端每秒读一次并迁移在跑的集合）；
//   客户端半是插件自己读的那把旗子（mod 在 layers.client.enable 里声明位置与键名）。
//
// 判错落点的两种后果都是"看不见的错"：
//   · 给纯客户端行一枚只写清单的开关 ⇒ 界面显示"已停用"，插件照旧给玩家加强；
//   · 给旗子还没生成的行一枚开关 ⇒ 按下去只会失败，玩家以为这一页坏了。
//
// 所以这里钉四件事：① scope 的取值（server / client / both / 空）；② 勾选状态取**合取**
// （只关掉一半不许显示"已启用"）；③ 读不出旗子时**收窄成不粘开关**并留下原因；
// ④ 写入只碰该碰的那几处（纯客户端行绝不在服务端清单里造一条僵尸记录）。
//
// 夹具复用 serverstale_test.go 的 mustJSON / writeManifestMod / writeRegistry /
// serverHookManifestJSON / serverPackageRecord（同一 package）。

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/modkit"
)

// ---------------------------------------------------------------- 夹具

// clientFlagManifestJSON 造一份"client 层 + 可选 enable 声明"的清单。
func clientFlagManifestJSON(id, flagPath string, restart bool) []byte {
	client := map[string]any{
		"ops": []any{map[string]any{
			// size/sha256 都留空（引擎口径：整个字段不填 = 不比对）：这里要钉的是 enable 声明，不是包内指纹。
			"kind":   "file.add",
			"target": "mods.txt",
			"source": "client/payload.txt",
		}},
	}
	if flagPath != "" {
		spec := map[string]any{
			"kind":  modkit.EnableJSONBool,
			"path":  flagPath,
			"field": "enabled",
		}
		if restart {
			spec["restart"] = true
		}
		client["enable"] = spec
	}
	return mustJSON(map[string]any{
		"schema": 2, "id": id, "version": "1.0.0", "name": id,
		"permissions": []string{"client.file.write"},
		"layers":      map[string]any{"client": client},
	})
}

// writeFlagFile 落一把旗子的现场（顶层布尔）。
func writeFlagFile(t *testing.T, client, rel string, enabled bool) string {
	t.Helper()
	full := filepath.Join(client, filepath.FromSlash(rel))
	if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
		t.Fatal(err)
	}
	b, err := json.Marshal(map[string]any{"enabled": enabled})
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(full, append(b, '\n'), 0o644); err != nil {
		t.Fatal(err)
	}
	return full
}

// clientFileRecord 造一条"落了客户端文件"的注册表记录。
func clientFileRecord(id, target, installedSHA string) map[string]any {
	return map[string]any{
		"id": id, "version": "1.0.0", "installedAt": "2020-01-01T00:00:00Z",
		"entries": []any{map[string]any{
			"kind": "file.add", "target": target, "installedSHA256": installedSHA,
		}},
	}
}

// enableFixture 是"六颗 mod、两种凭据、四种落点"的现场。
type enableFixture struct {
	root   string
	lib    string
	client string
	module string // <root>\server\work\dfo-lan —— 服务端模块目录
	store  *Store
}

func newEnableFixture(t *testing.T) enableFixture {
	t.Helper()
	root := t.TempDir()
	f := enableFixture{
		root:   root,
		lib:    filepath.Join(root, "mods"),
		client: filepath.Join(root, "client"),
		module: filepath.Join(root, "server", "work", "dfo-lan"),
	}
	if err := os.MkdirAll(f.lib, 0o755); err != nil {
		t.Fatal(err)
	}
	// 服务端模块判据：go.mod 里 module dfolan。
	if err := os.MkdirAll(f.module, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(f.module, "go.mod"),
		[]byte("module dfolan\n\ngo 1.21\n"), 0o644); err != nil {
		t.Fatal(err)
	}

	// ① 纯客户端 + 旗子在场（插件按存盘即生效）。
	f.mod(t, "client.hot", clientFlagManifestJSON("client.hot", ".115us-mods/rules.json", false))
	writeFlagFile(t, f.client, ".115us-mods/rules.json", true)

	// ② 纯客户端 + 旗子要重启游戏才读（restart:true），现场写着停用。
	f.mod(t, "client.cold", clientFlagManifestJSON("client.cold", ".115us-mods/cold.json", true))
	writeFlagFile(t, f.client, ".115us-mods/cold.json", false)

	// ③ 声明了旗子、但插件从没运行过（文件还不存在）⇒ 这一半不能粘开关。
	f.mod(t, "client.nofile",
		clientFlagManifestJSON("client.nofile", ".115us-mods/nofile.json", false))

	// ④ 旗子文件本身**就是包内落位件**（rules.d 那类随 mod 分发的规则）。
	managedRel := ".115us-mods/rules.d/managed.json"
	f.mod(t, "client.managed", clientFlagManifestJSON("client.managed", managedRel, false))
	writeFlagFile(t, f.client, managedRel, true)

	// ⑤ 只有服务端半（含 Go 钩子，且已被停用）。
	f.mod(t, "server.only", serverHookManifestJSON("server.only", "只有服务端半"))
	f.serverSide(t, "server.only")

	// ⑥ 两半都管：服务端源码已落位 + 客户端旗子在场且为启用。
	f.mod(t, "both.half", clientFlagManifestJSON("both.half", ".115us-mods/both.json", false))
	f.serverSide(t, "both.half")
	writeFlagFile(t, f.client, ".115us-mods/both.json", true)

	writeRegistry(t, f.client, []map[string]any{
		clientFileRecord("client.hot", "mods.txt", "0000000000000000"),
		clientFileRecord("client.cold", "mods.txt", "0000000000000000"),
		clientFileRecord("client.nofile", "mods.txt", "0000000000000000"),
		clientFileRecord("client.managed", managedRel, "0000000000000000"),
		clientFileRecord("both.half", "mods.txt", "0000000000000000"),
		serverPackageRecord("server.only", "2020-01-01T00:00:00Z"),
	})

	// 服务端清单里先把 server.only 停用：Enabled 的取值必须从这份清单来，不是猜的。
	if err := modkit.SetModEnabled(f.module, "server.only", false, "用例"); err != nil {
		t.Fatal(err)
	}

	s, err := New(f.lib, f.client, f.root)
	if err != nil {
		t.Fatal(err)
	}
	f.store = s
	return f
}

// mod 在库里落一个 mod 目录（清单 + client 层的 payload）。
func (f enableFixture) mod(t *testing.T, id string, manifest []byte) {
	t.Helper()
	writeManifestMod(t, f.lib, id, manifest,
		map[string][]byte{"client/payload.txt": []byte("ok\n")})
}

// serverSide 把某个 mod 的服务端源码目录摆出来（ListInstalledMods 认的就是这个目录）。
func (f enableFixture) serverSide(t *testing.T, id string) {
	t.Helper()
	dir := filepath.Join(f.module, "mods", id)
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "mod.json"),
		serverHookManifestJSON(id, id), 0o644); err != nil {
		t.Fatal(err)
	}
}

func (f enableFixture) list(t *testing.T) map[string]Mod {
	t.Helper()
	items, _, err := f.store.List()
	if err != nil {
		t.Fatal(err)
	}
	out := map[string]Mod{}
	for _, m := range items {
		out[m.ID] = m
	}
	return out
}

// ---------------------------------------------------------------- 用例

func TestEnableScopeOfEachRow(t *testing.T) {
	f := newEnableFixture(t)
	byID := f.list(t)

	hot := byID["client.hot"]
	if !hot.Installed || hot.Trace {
		t.Fatalf("夹具本身不对：client.hot 应当已装且不是残留 %+v", hot)
	}
	if !hot.Switchable || hot.EnableScope != EnableScopeClient {
		t.Errorf("纯客户端行的落点应当是 client 且有开关，实际 scope=%q switchable=%v",
			hot.EnableScope, hot.Switchable)
	}
	if !hot.ClientFlagKnown || !hot.ClientEnabled || !hot.Enabled {
		t.Errorf("勾选状态应当等于旗子现场（true），实际 known=%v flag=%v enabled=%v",
			hot.ClientFlagKnown, hot.ClientEnabled, hot.Enabled)
	}
	if !hot.HotSwitch || hot.NeedsRestart {
		t.Errorf("插件按存盘即生效的客户端行应当是热开关、不标重启，实际 hot=%v restart=%v",
			hot.HotSwitch, hot.NeedsRestart)
	}

	cold := byID["client.cold"]
	if cold.EnableScope != EnableScopeClient || !cold.Switchable {
		t.Errorf("声明了 restart 的客户端行仍要有开关，实际 %+v", cold)
	}
	if cold.ClientEnabled || cold.Enabled || !cold.NeedsRestart || cold.HotSwitch {
		t.Errorf("旗子写着停用 + 要重启 ⇒ enabled=false、needsRestart=true、不是热开关，实际 %+v", cold)
	}

	missing := byID["client.nofile"]
	if missing.Switchable || missing.EnableScope != "" {
		t.Errorf("旗子文件还没生成时不该粘开关（按下去只会失败），实际 scope=%q switchable=%v",
			missing.EnableScope, missing.Switchable)
	}
	if missing.ClientFlagKnown {
		t.Errorf("读不出旗子却把 ClientFlagKnown 置真 = 宣称这是现场值，实际 %+v", missing)
	}
	if !strings.Contains(missing.ClientFlagNote, "还没有") {
		t.Errorf("界面要靠这句话解释为什么没有开关，实际 note=%q", missing.ClientFlagNote)
	}

	sOnly := byID["server.only"]
	if sOnly.EnableScope != EnableScopeServer || !sOnly.Switchable {
		t.Errorf("只有服务端半的行落点应为 server，实际 %q", sOnly.EnableScope)
	}
	if sOnly.Enabled {
		t.Errorf("清单里它被停用 ⇒ 勾选必须是 false（不能凭\"已装\"猜），实际 %+v", sOnly)
	}

	both := byID["both.half"]
	if both.EnableScope != EnableScopeBoth || !both.Switchable {
		t.Errorf("两半都管的行落点应为 both，实际 %q", both.EnableScope)
	}
	if !both.Enabled || !both.ClientEnabled {
		t.Errorf("两半都开着 ⇒ 勾选是 true，实际 %+v", both)
	}
}

// TestEnabledIsConjunctionOfHalves：两半都管时只关掉一半，界面不许还写着"已启用"。
func TestEnabledIsConjunctionOfHalves(t *testing.T) {
	f := newEnableFixture(t)
	if byID := f.list(t); !byID["both.half"].Enabled {
		t.Fatalf("夹具前提：两半都开着时勾选必须是 true")
	}
	// 只动客户端那一半（直接改旗子现场，绕开开关）。
	writeFlagFile(t, f.client, ".115us-mods/both.json", false)

	got := f.list(t)["both.half"]
	if got.EnableScope != EnableScopeBoth || !got.ClientFlagKnown || got.ClientEnabled {
		t.Fatalf("夹具改动没落到旗子上：%+v", got)
	}
	if got.Enabled {
		t.Errorf("服务端清单还勾着、客户端旗子已停 ⇒ 显示\"已启用\"就是拿假象当事实：%+v", got)
	}
}

func TestSetEnabledWritesBothHalves(t *testing.T) {
	f := newEnableFixture(t)
	writeFlagFile(t, f.client, ".115us-mods/both.json", false)

	plan, err := f.store.EnablePlanBy("both.half")
	if err != nil {
		t.Fatal(err)
	}
	if plan.Scope != EnableScopeBoth || plan.ModuleDir == "" || plan.ClientEnable == nil {
		t.Fatalf("both 行的计划要同时带两处落点，实际 %+v", plan)
	}
	res, err := f.store.SetEnabled(plan, true, "启动器 用例")
	if err != nil {
		t.Fatal(err)
	}
	if !res.WroteServer || !res.WroteClient {
		t.Errorf("both 行一次点击必须两处都写，实际 %+v", res)
	}
	line := res.Describe()
	if !strings.Contains(line, "服务端启用清单") || !strings.Contains(line, "客户端旗子") {
		t.Errorf("给玩家的话必须说清落了哪几处，实际 %q", line)
	}

	if v, err := modkit.GetClientFlag(f.client, plan.ClientEnable); err != nil || !v {
		t.Errorf("旗子没写成 true：v=%v err=%v", v, err)
	}
	st, _, err := modkit.LoadEnabledState(f.module)
	if err != nil {
		t.Fatal(err)
	}
	if hasID(st.Disabled, "both.half") {
		t.Errorf("服务端清单没把这一行改成启用：%v", st.Disabled)
	}
	// 另一行的停用记录不能被这次点击顺手清掉。
	if !hasID(st.Disabled, "server.only") {
		t.Errorf("写这一行时把别的行的停用记录一起动了：%v", st.Disabled)
	}
}

// TestSetEnabledClientOnlyLeavesServerListAlone：纯客户端行绝不能在服务端清单里造条目。
// 造出来就是一条僵尸记录 —— 服务端每秒读它，而这一行本来就不归它管。
func TestSetEnabledClientOnlyLeavesServerListAlone(t *testing.T) {
	f := newEnableFixture(t)

	plan, err := f.store.EnablePlanBy("client.hot")
	if err != nil {
		t.Fatal(err)
	}
	if plan.ModuleDir != "" || plan.ClientEnable == nil {
		t.Fatalf("client.hot 只该有客户端落点，实际 moduleDir=%q", plan.ModuleDir)
	}
	before, _, err := modkit.LoadEnabledState(f.module)
	if err != nil {
		t.Fatal(err)
	}
	res, err := f.store.SetEnabled(plan, false, "启动器 用例")
	if err != nil {
		t.Fatal(err)
	}
	if res.WroteServer || !res.WroteClient {
		t.Errorf("这一行只该写旗子，实际 %+v", res)
	}
	after, _, err := modkit.LoadEnabledState(f.module)
	if err != nil {
		t.Fatal(err)
	}
	if strings.Join(after.Disabled, ",") != strings.Join(before.Disabled, ",") {
		t.Errorf("服务端清单被纯客户端行改写了：%v → %v", before.Disabled, after.Disabled)
	}
	if v, err := modkit.GetClientFlag(f.client, plan.ClientEnable); err != nil || v {
		t.Errorf("旗子应已改成停用：v=%v err=%v", v, err)
	}
}

// TestSetEnabledSyncsManagedFlagHash：旗子文件如果是包内落位件（file.add 的 target），
// 登记里的现场哈希必须跟着改 —— 不然卸载会被逐字节比对拒掉、状态页报"现场被改动"。
func TestSetEnabledSyncsManagedFlagHash(t *testing.T) {
	f := newEnableFixture(t)
	rel := ".115us-mods/rules.d/managed.json"

	plan, err := f.store.EnablePlanBy("client.managed")
	if err != nil {
		t.Fatal(err)
	}
	res, err := f.store.SetEnabled(plan, false, "启动器 用例")
	if err != nil {
		t.Fatal(err)
	}
	if !res.WroteClient {
		t.Fatalf("旗子没写成：%+v", res)
	}
	if !res.FlagSynced {
		t.Fatalf("落位件翻完开关后登记没同步：%+v", res)
	}

	want, _, err := modkit.FileSHA256(filepath.Join(f.client, filepath.FromSlash(rel)))
	if err != nil {
		t.Fatal(err)
	}
	reg, err := modkit.LoadRegistry(f.client)
	if err != nil {
		t.Fatal(err)
	}
	found := false
	for _, m := range reg.Mods {
		if m.ID != "client.managed" {
			continue
		}
		for _, e := range m.Entries {
			if filepath.ToSlash(e.Target) != rel {
				continue
			}
			found = true
			if !strings.EqualFold(e.InstalledSHA256, want) {
				t.Errorf("登记里的现场哈希没跟着旗子走：want=%s got=%s", want, e.InstalledSHA256)
			}
		}
	}
	if !found {
		t.Errorf("注册表里没找到 %s 的落位条目（夹具没搭对）", rel)
	}
}

// TestEnablePlanRefusesRowWithoutCredential：两半都不管的行必须报错，
// 绝不返回一个"调用成功但什么都没写"的结果。
func TestEnablePlanRefusesRowWithoutCredential(t *testing.T) {
	f := newEnableFixture(t)

	if _, err := f.store.EnablePlanBy("client.nofile"); err == nil ||
		!strings.Contains(err.Error(), "写不了") {
		t.Errorf("旗子读不出来要照实报错，实际 %v", err)
	}
	if _, err := f.store.EnablePlanBy("no.such.mod"); err == nil ||
		!strings.Contains(err.Error(), "启停凭据") {
		t.Errorf("两半都不管的 id 要报错，实际 %v", err)
	}
	if _, err := f.store.SetEnabled(EnablePlan{ID: "no.such.mod"}, true, "用例"); err == nil {
		t.Errorf("scope 为空的计划绝不能写入成功")
	}
}

// ---------------------------------------------------------------- 辅助

func hasID(ids []string, want string) bool {
	for _, id := range ids {
		if id == want {
			return true
		}
	}
	return false
}
