package check

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"dfolauncher/internal/config"
	"dfolauncher/internal/pvfprep"
)

// usage 解析：提取参数名，忽略 Usage 行与描述行。
func TestParseExeFlags(t *testing.T) {
	usage := `flag provided but not defined: -item-index
Usage of D:\115us\server\work\dfo-lan\bin\wireprobe-dungeon39.exe:
  -account-options string
    	sparse current-client account option overrides
  -entry-basic-probe
    	send experimental current-build minimum actor info
  -game-listen string
    	loopback game endpoint (default "127.0.0.1:0")
  -item-index string
    	item index catalog
`
	flags := ParseExeFlags(usage)
	for _, want := range []string{"account-options", "entry-basic-probe", "game-listen", "item-index"} {
		if !flags[want] {
			t.Errorf("应包含参数 %s", want)
		}
	}
	if flags["shop-release"] {
		t.Error("不应包含 shop-release")
	}
	if flags["of"] || flags["provided"] {
		t.Error("Usage/错误行不应被解析为参数")
	}
}

// 兼容性判定：旧版 / 中间版本 / 全支持 / 探测失败四种情形。
func TestFindIncompatible(t *testing.T) {
	root := t.TempDir()
	dir := filepath.Join(root, "server", "work", "dfo-lan", "configs")
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	for _, name := range []string{"items.index.json", "shop-vault-release.json"} {
		if err := os.WriteFile(filepath.Join(dir, name), []byte("{}"), 0o644); err != nil {
			t.Fatal(err)
		}
	}

	old := map[string]bool{"fixture": true, "output": true}
	if got := findIncompatible(root, old); len(got) != 2 {
		t.Fatalf("旧版 exe 期望 2 项不兼容，实际 %d：%v", len(got), got)
	}

	mid := map[string]bool{"shop-release": true, "shop-purchase-pilot": true}
	got := findIncompatible(root, mid)
	if len(got) != 1 || !strings.Contains(got[0], "items.index.json") {
		t.Fatalf("期望仅 items.index.json 不兼容，实际 %v", got)
	}

	full := map[string]bool{"item-index": true, "shop-release": true, "shop-purchase-pilot": true}
	if got := findIncompatible(root, full); len(got) != 0 {
		t.Fatalf("期望无不兼容，实际 %v", got)
	}

	if got := findIncompatible(root, nil); len(got) != 0 {
		t.Fatalf("空参数集合（探测失败）不应报不兼容，实际 %v", got)
	}
}

// 2026-09-20 回归：booster-catalog.json 存在时脚本会追加 -booster-catalog，规则表漏掉它
// 就会让体检显示"与服务端匹配"，玩家点「开始游戏」才炸在 flag 上。
func TestBoosterCatalogRule(t *testing.T) {
	root := t.TempDir()
	dir := filepath.Join(root, "server", "work", "dfo-lan", "configs")
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "booster-catalog.json"), []byte("{}"), 0o644); err != nil {
		t.Fatal(err)
	}

	old := map[string]bool{"fixture": true, "output": true} // 39 版归档程序的参数集
	got := findIncompatible(root, old)
	if len(got) != 1 || !strings.Contains(got[0], "booster-catalog") {
		t.Fatalf("期望 booster-catalog.json 被判为不兼容，实际 %v", got)
	}
	if got := findIncompatible(root, map[string]bool{"booster-catalog": true}); len(got) != 0 {
		t.Fatalf("支持该参数后应无冲突，实际 %v", got)
	}
}

// 一键处理：只移出不兼容的，受支持的保留；目标目录可恢复。
func TestMoveIncompatible(t *testing.T) {
	root := t.TempDir()
	dir := filepath.Join(root, "server", "work", "dfo-lan", "configs")
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	for _, name := range []string{"items.index.json", "shop-purchase-pilot.json"} {
		if err := os.WriteFile(filepath.Join(dir, name), []byte("{}"), 0o644); err != nil {
			t.Fatal(err)
		}
	}

	supported := map[string]bool{"shop-purchase-pilot": true} // 支持 shop，不支持 item-index
	moved, err := moveIncompatible(root, supported)
	if err != nil {
		t.Fatal(err)
	}
	if len(moved) != 1 || moved[0] != "items.index.json" {
		t.Fatalf("期望仅移动 items.index.json，实际 %v", moved)
	}
	if _, err := os.Stat(filepath.Join(dir, "items.index.json")); !os.IsNotExist(err) {
		t.Fatal("原位置应已不存在")
	}
	if _, err := os.Stat(filepath.Join(DisabledConfigsDir(root), "items.index.json")); err != nil {
		t.Fatalf("暂存位置应存在：%v", err)
	}
	if _, err := os.Stat(filepath.Join(dir, "shop-purchase-pilot.json")); err != nil {
		t.Fatal("受支持的文件不应被移动")
	}
}

// 共享 PVF 检查第 1 层：客户端三件套（DFO.exe + sk.dat + Script.pvf）是硬边界。
// JSON 模式程序下不适用。
func TestInnerPVFItemRequiresClientTriple(t *testing.T) {
	root := t.TempDir()

	// JSON 模式（39 版归档程序）不适用，即使什么都没有也不报错。
	if it := innerPVFItem(root, "work/dfo-lan/bin/wireprobe-dungeon39.exe", false); it.Level != LevelInfo {
		t.Fatalf("JSON 模式程序应报 info（不适用），实际 %v", it.Level)
	}

	// PVF 直读程序 + 三件套缺失 → warn（客户端文件，不是服务端依赖）。
	it := innerPVFItem(root, "work/dfo-lan/bin/wireprobe-pvf.exe", false)
	if it.Level != LevelWarn {
		t.Fatalf("三件套缺失应报 warn，实际 %v", it.Level)
	}
	if !strings.Contains(it.Value, "DFO.exe") || !strings.Contains(it.Value, "sk.dat") {
		t.Fatalf("缺失说明应列出三件套，实际 %q", it.Value)
	}

	// 只放一个，仍应报 warn 并点名缺的具体件。
	def := filepath.Join(root, "client")
	if err := os.MkdirAll(def, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(def, "Script.pvf"), []byte("stub"), 0o644); err != nil {
		t.Fatal(err)
	}
	it = innerPVFItem(root, "work/dfo-lan/bin/wireprobe-pvf.exe", false)
	if it.Level != LevelWarn || !strings.Contains(it.Value, "DFO.exe") {
		t.Fatalf("应点名缺失的 DFO.exe，实际 %v / %q", it.Level, it.Value)
	}
}

// 共享 PVF 检查第 2 层：三件套齐全后，内层归档的状态决定结论。
func TestInnerPVFItemInnerArchiveStates(t *testing.T) {
	root, client := stageClientTriple(t)

	// 三件套齐全但内层归档未生成 → warn（本地产物，可补齐）。
	it := innerPVFItem(root, "work/dfo-lan/bin/wireprobe-pvf.exe", false)
	if it.Level != LevelWarn || !strings.Contains(it.Value, "尚未生成") {
		t.Fatalf("内层归档缺失应报 warn（尚未生成），实际 %v / %q", it.Level, it.Value)
	}
	// ★ 核心回归：三件套齐全时，结论**不再**只取决于客户端 Script.pvf ——
	// 内层归档不存在就绝不能报 OK。
	if it.Level == LevelOK {
		t.Fatal("内层归档未生成时不应报 OK")
	}

	// 写入与客户端相符的内层归档 + 清单 → OK。
	writeInnerFor(t, root, client, []byte("inner-bytes"))
	it = innerPVFItem(root, "work/dfo-lan/bin/wireprobe-pvf.exe", false)
	if it.Level != LevelOK {
		t.Fatalf("内层归档与客户端一致应报 OK，实际 %v / %q", it.Level, it.Value)
	}
	// 历史候选版同样走 PVF 直读。
	if it := innerPVFItem(root, "work/dfo-lan/bin/wireprobe-handoff-source.exe", false); it.Level != LevelOK {
		t.Fatalf("候选版下应报 OK，实际 %v", it.Level)
	}
}

// 客户端变化后（只改 DFO.exe）内层归档判为过期 ⇒ warn。
func TestInnerPVFItemDetectsStaleAfterClientChange(t *testing.T) {
	root, client := stageClientTriple(t)
	writeInnerFor(t, root, client, []byte("inner-bytes"))
	if it := innerPVFItem(root, "work/dfo-lan/bin/wireprobe-pvf.exe", false); it.Level != LevelOK {
		t.Fatalf("基线应为 OK，实际 %v", it.Level)
	}

	// 只改 DFO.exe（Script.pvf 不动）。
	time.Sleep(10 * time.Millisecond)
	if err := os.WriteFile(filepath.Join(client, "DFO.exe"), []byte("exe-changed"), 0o644); err != nil {
		t.Fatal(err)
	}
	it := innerPVFItem(root, "work/dfo-lan/bin/wireprobe-pvf.exe", false)
	if it.Level != LevelWarn || !strings.Contains(it.Value, "待重建") {
		t.Fatalf("客户端变化后应报 warn（待重建），实际 %v / %q", it.Level, it.Value)
	}
}

// 内层归档存在但清单丢失 ⇒ 不可信 ⇒ warn。
func TestInnerPVFItemStaleWithoutManifest(t *testing.T) {
	root, client := stageClientTriple(t)
	writeInnerFor(t, root, client, []byte("inner"))
	_ = os.Remove(pvfprep.ManifestPath(root))

	it := innerPVFItem(root, "work/dfo-lan/bin/wireprobe-pvf.exe", false)
	if it.Level != LevelWarn || !strings.Contains(it.Value, "待重建") {
		t.Fatalf("缺清单应报 warn（待重建），实际 %v / %q", it.Level, it.Value)
	}
}

// client_dir 配置为自定义目录时，共享 PVF 检查要跟随它。
func TestInnerPVFItemFollowsClientDir(t *testing.T) {
	root := t.TempDir()
	custom := filepath.Join(root, "my-game")
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(custom, 0o755); err != nil {
		t.Fatal(err)
	}
	for _, n := range []string{"DFO.exe", "sk.dat", "Script.pvf"} {
		if err := os.WriteFile(filepath.Join(custom, n), []byte("stub-"+n), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	// launcher.local.json 指向自定义客户端目录（绝对路径）。
	body := `{"client_dir":"` + filepath.ToSlash(custom) + `"}`
	if err := os.WriteFile(config.LauncherPath(root), []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
	if got, want := ClientPVFPath(root), filepath.Join(custom, "Script.pvf"); got != want {
		t.Fatalf("ClientPVFPath = %s，期望 %s", got, want)
	}
	// 三件套在自定义目录里 → 应能识别（此处内层归档未生成，故结论是 warn 的"尚未生成"，
	// 而不是"三件套缺失"）。
	it := innerPVFItem(root, "work/dfo-lan/bin/wireprobe-pvf.exe", false)
	if strings.Contains(it.Value, "客户端缺少") {
		t.Fatalf("应跟随 client_dir 找到三件套，实际 %q", it.Value)
	}
	if it.Level != LevelWarn || !strings.Contains(it.Value, "尚未生成") {
		t.Fatalf("应报内层归档尚未生成，实际 %v / %q", it.Level, it.Value)
	}
}

// ---- 共享 PVF 测试夹具 ----

// stageClientTriple 在默认布局 <root>/client 下造齐三件套，返回 (root, clientDir)。
func stageClientTriple(t *testing.T) (string, string) {
	t.Helper()
	root := t.TempDir()
	client := filepath.Join(root, "client")
	if err := os.MkdirAll(client, 0o755); err != nil {
		t.Fatal(err)
	}
	for _, n := range []string{"DFO.exe", "sk.dat", "Script.pvf"} {
		if err := os.WriteFile(filepath.Join(client, n), []byte("stub-"+n), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	return root, client
}

// writeInnerFor 造出与给定客户端相符的内层归档与清单（模拟 pvfprep 的产物）。
func writeInnerFor(t *testing.T, root, client string, inner []byte) {
	t.Helper()
	innerPath := InnerPVFPath(root)
	if err := os.MkdirAll(filepath.Dir(innerPath), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(innerPath, inner, 0o644); err != nil {
		t.Fatal(err)
	}
	in := pvfprep.ClientInputsFor(client)
	exe, _ := pvfprep.HashFile(in.Exe)
	sk, _ := pvfprep.HashFile(in.SkDat)
	scr, _ := pvfprep.HashFile(in.Script)
	stExe, _ := pvfprep.StatFile(in.Exe)
	stSk, _ := pvfprep.StatFile(in.SkDat)
	stSc, _ := pvfprep.StatFile(in.Script)
	cache := make([]pvfprep.InputState, 0, 3)
	for _, n := range []string{"DFO.exe", "sk.dat", "Script.pvf"} {
		fi, err := os.Stat(filepath.Join(client, n))
		if err != nil {
			t.Fatal(err)
		}
		cache = append(cache, pvfprep.InputState{Name: n, Size: fi.Size(), MtimeNS: fi.ModTime().UnixNano()})
	}
	mf := pvfprep.Manifest{
		Format:    pvfprep.ManifestFormat,
		Decoder:   "pvf_archive.wrapper_keys/aes",
		ClientExe: pvfprep.Fingerprint{Path: in.Exe, Size: stExe.Size, SHA256: exe},
		SkDat:     pvfprep.Fingerprint{Path: in.SkDat, Size: stSk.Size, SHA256: sk},
		Outer:     pvfprep.Fingerprint{Path: in.Script, Size: stSc.Size, SHA256: scr},
		Inner:     pvfprep.Fingerprint{Path: innerPath, Size: int64(len(inner))},
		Cache:     cache,
	}
	if err := pvfprep.SaveManifest(pvfprep.ManifestPath(root), mf); err != nil {
		t.Fatal(err)
	}
}

// UsesPVFDirect 的程序名判据。
func TestUsesPVFDirect(t *testing.T) {
	cases := map[string]bool{
		"work/dfo-lan/bin/wireprobe-pvf.exe":            true,
		"work/dfo-lan/bin/wireprobe-handoff-source.exe": true,
		"work/dfo-lan/bin/wireprobe-dungeon39.exe":      false,
		"work/dfo-lan/bin/wireprobe.exe":                false,
	}
	for in, want := range cases {
		if got := UsesPVFDirect(in); got != want {
			t.Errorf("UsesPVFDirect(%q) = %v，期望 %v", in, got, want)
		}
	}
}

// 新判据：源码比盘上的产物新 ⇒ warn「源码比程序新」（前端据此给出「重新编译服务端」一键按钮）。
//
// 实测场景（2026-10-06）：服务端源码加了 transform / boostup 两个 PVF 域，而 bin/dfolauncher.exe
// 还是加之前编的 —— 启动时报的是 "Invalid PVF candidate domains"，跟"该重新编译了"毫无关系，
// 玩家完全无从下手。所以这里按时间戳提前把它挑出来。
func TestBuildCheckItemReportsSourceNewerThanProducts(t *testing.T) {
	root := t.TempDir()
	bin := filepath.Join(root, "server", "work", "dfo-lan", "bin")
	src := filepath.Join(root, "server", "work", "dfo-lan", "internal", "gamedata")
	for _, d := range []string{bin, src} {
		if err := os.MkdirAll(d, 0o755); err != nil {
			t.Fatal(err)
		}
	}
	writeAt := func(p string, at time.Time) {
		t.Helper()
		if err := os.WriteFile(p, []byte("x"), 0o644); err != nil {
			t.Fatal(err)
		}
		if err := os.Chtimes(p, at, at); err != nil {
			t.Fatal(err)
		}
	}
	exe := filepath.Join(bin, "wireprobe-handoff-source.exe")
	writeAt(exe, time.Now().Add(-2*time.Hour))
	writeAt(filepath.Join(bin, "dfolauncher.exe"), time.Now().Add(-2*time.Hour))

	// 基线：源码更旧（产物刚编过）时不该报，避免误报。
	writeAt(filepath.Join(src, "catalogs.go"), time.Now().Add(-3*time.Hour))
	if it := buildCheckItem(root, exe); it.Level == LevelWarn && strings.Contains(it.Value, "源码比程序新") {
		t.Fatalf("源码更旧时不应报「源码比程序新」，实际 %v / %q", it.Level, it.Value)
	}

	// 源码变新（等价于「更新」换了源码却没重编）⇒ warn，并点名哪个产物旧。
	writeAt(filepath.Join(src, "catalogs.go"), time.Now())
	it := buildCheckItem(root, exe)
	if it.ID != "server.build" || it.Level != LevelWarn || !strings.Contains(it.Value, "源码比程序新") {
		t.Fatalf("源码比产物新时应报 warn，实际 id=%v level=%v value=%q", it.ID, it.Level, it.Value)
	}
	if !strings.Contains(it.Detail, "dfolauncher.exe") {
		t.Errorf("应在详情里点名落后的编排 CLI，实际 %q", it.Detail)
	}

	// _test.go 不参与构建：只改它不必重编，不该因此报警。
	writeAt(filepath.Join(src, "catalogs.go"), time.Now().Add(-3*time.Hour))
	writeAt(filepath.Join(src, "catalogs_test.go"), time.Now())
	if it := buildCheckItem(root, exe); it.Level == LevelWarn && strings.Contains(it.Value, "源码比程序新") {
		t.Fatalf("只改 _test.go 不该报需要重编，实际 %v / %q", it.Level, it.Value)
	}
}
