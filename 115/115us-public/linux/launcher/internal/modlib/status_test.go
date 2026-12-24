package modlib

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"dfolauncher/internal/modkit"
)

// statusFixture 造一个"服务端模块 + 库 + 客户端注册表"三件套都齐的现场：
//   - odyssey.hardcore：带 server 层 Go 钩子，已装；
//   - plain.script：只带 Lua 规则脚本，已装。
//
// 服务端程序里带上两个 id、源码文件时间摆在过去 ⇒ ServerStale 为假，
// 用例就只测「勾选」与「运行实况」这两条新链路，不会被编译判据串味。
type statusFixture struct {
	root      string
	lib       string
	client    string
	moduleDir string
}

func newStatusFixture(t *testing.T) statusFixture {
	t.Helper()
	root := t.TempDir()
	lib := filepath.Join(root, "mods")
	client := filepath.Join(root, "client")
	if err := os.MkdirAll(lib, 0o755); err != nil {
		t.Fatal(err)
	}
	writeManifestMod(t, lib, "odyssey.hardcore", serverHookManifestJSON("odyssey.hardcore", "奥德赛强化"),
		map[string][]byte{"server/mod.go": []byte("package mod_odyssey_hardcore\n")})
	writeManifestMod(t, lib, "plain.script", scriptOnlyManifestJSON("plain.script", "纯规则"),
		map[string][]byte{"server/plain.script.lua": []byte("-- 规则\n")})
	writeRegistry(t, client, []map[string]any{
		serverPackageRecord("odyssey.hardcore", "2020-01-01T00:00:00Z"),
		serverScriptRecord("plain.script", "2020-01-01T00:00:00Z"),
	})
	past := time.Date(2020, 1, 1, 0, 0, 0, 0, time.UTC)
	writeServerModuleModSource(t, root, "odyssey.hardcore", past)
	writeServerModuleModSource(t, root, "plain.script", past)
	writeServerBinary(t, root,
		[]byte("server binary \x00modID = \"odyssey.hardcore\"\x00modID = \"plain.script\"\x00\n"))
	return statusFixture{
		root:      root,
		lib:       lib,
		client:    client,
		moduleDir: filepath.Join(root, "server", "work", "dfo-lan"),
	}
}

// list 跑一次真实列表，返回 id → 行，以及那句界面会显示的说明。
func (f statusFixture) list(t *testing.T) (map[string]Mod, string) {
	t.Helper()
	s, err := New(f.lib, f.client, f.root)
	if err != nil {
		t.Fatal(err)
	}
	items, note, err := s.List()
	if err != nil {
		t.Fatal(err)
	}
	out := map[string]Mod{}
	for _, m := range items {
		out[m.ID] = m
	}
	return out, note
}

// writeStatusFile 写一份实况文件到 <模块>/runtime/mods-status.json。
func (f statusFixture) writeStatusFile(t *testing.T, st RuntimeStatus) {
	t.Helper()
	dir := filepath.Join(f.moduleDir, "runtime")
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	b, err := json.MarshalIndent(st, "", "  ")
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, StatusFileName), append(b, '\n'), 0o644); err != nil {
		t.Fatal(err)
	}
}

// freshStatusAt 给一份"进程还在跑"的实况（writtenAt 落在心跳窗口内）。
func freshStatusAt(mods ...RuntimeMod) RuntimeStatus {
	return RuntimeStatus{
		Schema:    1,
		WrittenAt: time.Now().UTC().Format(time.RFC3339),
		Self:      RuntimeSelf{ServerVersion: "test", PID: 4242},
		Mods:      mods,
	}
}

func statusMod(id string, enabled, live bool) RuntimeMod {
	return RuntimeMod{
		ID:         id,
		Registered: []string{"server.boot", "server.reward_script"},
		Enabled:    enabled,
		Live:       live,
		HasCleanup: true,
	}
}

// TestSwitchColumnsComeFromEnabledList 钉住「勾选」这一列的来源：本地那份禁用名单。
//
// 没有实况文件时也必须给得出勾选状态 —— 服务端没启动过，玩家照样要先把它配好。
func TestSwitchColumnsComeFromEnabledList(t *testing.T) {
	f := newStatusFixture(t)

	byID, note := f.list(t)
	od := byID["odyssey.hardcore"]
	if !od.Switchable || !od.Enabled {
		t.Fatalf("没有 enabled.json 时新装 mod 必须按启用显示：%+v", od)
	}
	if od.LiveKnown || od.Live {
		t.Fatalf("读不到实况却报在跑：%+v", od)
	}
	if !strings.Contains(note, StatusFileName) {
		t.Errorf("说明要点名读不到实况：%q", note)
	}

	if err := modkit.SetModEnabled(f.moduleDir, "plain.script", false, "test"); err != nil {
		t.Fatal(err)
	}
	byID, _ = f.list(t)
	if got := byID["plain.script"]; !got.Switchable || got.Enabled {
		t.Fatalf("清单里被停用的 mod 必须显示成未勾选：%+v", got)
	}
	// 开关写进去的那份文件必须是服务端认的那个路径。
	if _, err := os.Stat(modkit.EnabledListPath(f.moduleDir)); err != nil {
		t.Fatalf("SetModEnabled 没写到清单路径上：%v", err)
	}
}

// TestRuntimeStatusOverridesEffectiveColumn 钉住「生效」列改由进程自己报。
//
// 本地推断只能证明"编没编进程序"；在不在跑只有运行中的进程知道。实况新鲜时整列覆盖，
// 包括"已勾选但没在跑"这种**只有实况才看得见**的中间态。
func TestRuntimeStatusOverridesEffectiveColumn(t *testing.T) {
	f := newStatusFixture(t)
	running := statusMod("odyssey.hardcore", true, true)
	off := statusMod("plain.script", false, false)
	f.writeStatusFile(t, freshStatusAt(running, off))

	byID, note := f.list(t)
	if strings.Contains(note, StatusFileName) {
		t.Errorf("实况新鲜时不该再报「读不到实况」：%q", note)
	}
	got := byID["odyssey.hardcore"]
	if !got.LiveKnown || !got.Live || !got.HotSwitch {
		t.Fatalf("实况说它在跑，界面必须报「生效中 + 可热切换」：%+v", got)
	}
	if got.EffectiveState != "生效中" {
		t.Fatalf("生效列不对：%q", got.EffectiveState)
	}
	if got.EffectiveWarn {
		t.Errorf("在跑的行不该用警示色：%+v", got)
	}

	offRow := byID["plain.script"]
	if !offRow.LiveKnown || offRow.Live || offRow.EffectiveState != "已停用" || offRow.EffectiveWarn {
		t.Fatalf("已停用的行应报「已停用」且不带警示色：%+v", offRow)
	}

	// 勾选了却没在跑：requiresRestart 那一类，列要变警示色并把原因带出来。
	f.writeStatusFile(t, freshStatusAt(
		RuntimeMod{ID: "odyssey.hardcore", Registered: []string{"server.boot"}, Enabled: true, Live: false,
			DirtyBoot: true, RequiresRestart: true, Note: "上次停用没能撤销 boot 副作用，现在打开会被拒绝（需重启）"},
	))
	byID, _ = f.list(t)
	back := byID["odyssey.hardcore"]
	if back.EffectiveState != "待重启生效" || !back.EffectiveWarn || back.HotSwitch {
		t.Fatalf("有缺口的行必须报「待重启生效」且不许标成热切换：%+v", back)
	}
	if !strings.Contains(back.EffectiveNote, "需重启") {
		t.Errorf("要把服务端写的原因原样带出来：%q", back.EffectiveNote)
	}

	// 进程报 live、却留了一句 note（典型：钩子恢复了，但它提供的规则脚本没进 LState）。
	// 这一行必须还是警示色 —— 否则"生效中"那个绿色会把"脚本还没装载"盖掉，
	// 而玩家只看颜色办事：绿了就等于什么都不用再做。
	f.writeStatusFile(t, freshStatusAt(
		RuntimeMod{ID: "odyssey.hardcore", Registered: []string{"reward.script"},
			Enabled: true, Live: true, Note: "钩子已恢复，但它提供的奖励规则脚本要到重启服务端后才会装载"},
	))
	byID, _ = f.list(t)
	caveat := byID["odyssey.hardcore"]
	if caveat.EffectiveState != "生效中" || !caveat.EffectiveWarn {
		t.Fatalf("带 note 的 live 行必须仍用警示色并把说明留可见：%+v", caveat)
	}
	if !strings.Contains(caveat.EffectiveNote, "重启服务端") {
		t.Errorf("note 要原样带出来，不要改写成启动器自己的话：%q", caveat.EffectiveNote)
	}
}

// TestStaleRuntimeStatusIsNotPresentedAsNow 钉住"尸体文件不能冒充现状"。
//
// 服务端退出后 mods-status.json 就停在那里不再被写。若据它显示"生效中"，玩家会以为
// mod 在跑而游戏里毫无表现 —— 这正是本轮要消灭的那类假象，所以过期时整条覆盖都不许发生。
func TestStaleRuntimeStatusIsNotPresentedAsNow(t *testing.T) {
	f := newStatusFixture(t)
	st := freshStatusAt(statusMod("odyssey.hardcore", true, true), statusMod("plain.script", false, false))
	st.WrittenAt = time.Now().UTC().Add(-2 * time.Hour).Format(time.RFC3339)
	f.writeStatusFile(t, st)

	byID, note := f.list(t)
	od := byID["odyssey.hardcore"]
	if od.LiveKnown || od.Live || od.HotSwitch {
		t.Fatalf("实况过期却仍按实况显示在跑：%+v", od)
	}
	if od.EffectiveState == "生效中" {
		t.Fatalf("过期实况不许顶掉本地推断：%q", od.EffectiveState)
	}
	if !strings.Contains(note, StatusFileName) {
		t.Errorf("说明要告诉玩家这份实况是上次启动的：%q", note)
	}
}

// TestRuntimeStatusMissingIsNotAnError 钉住退路：没这个文件时列表照常给。
func TestRuntimeStatusMissingIsNotAnError(t *testing.T) {
	dir := t.TempDir()
	st, note, err := LoadRuntimeStatus(dir)
	if err != nil {
		t.Fatalf("服务端没启动过不是错误：%v", err)
	}
	if st.Fresh() || len(st.Mods) != 0 || note == "" {
		t.Fatalf("要留下一句说明并报告不新鲜：%q", note)
	}
	if _, _, err := LoadRuntimeStatus(""); err != nil {
		t.Fatalf("没有模块目录也不该报错：%v", err)
	}
}

// TestRuntimeStatusBrokenFileFallsBackWithReason 钉住坏文件的口径：
// 读不懂就退回本地推断并把原因写出来，**绝不**当成"全部没在跑"。
func TestRuntimeStatusBrokenFileFallsBackWithReason(t *testing.T) {
	dir := t.TempDir()
	mod := filepath.Join(dir, "server", "work", "dfo-lan")
	if err := os.MkdirAll(filepath.Join(mod, "runtime"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(mod, "runtime", StatusFileName),
		[]byte("{ 这不是 JSON"), 0o644); err != nil {
		t.Fatal(err)
	}
	st, note, err := LoadRuntimeStatus(mod)
	if err != nil {
		t.Fatalf("坏文件不该让列表报错：%v", err)
	}
	if st.Fresh() || !strings.Contains(note, "解析失败") {
		t.Fatalf("必须说明是解析失败（多半是不同代）：%q", note)
	}
}
