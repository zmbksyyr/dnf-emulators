package modlib

// settings_test.go —— mod 自带编辑页（settings/ 目录）的发现与读写闸门。
//
// 契约来自 mods/modkit-web（README §2.1 + settings.go）：mod 包里带
// settings/manifest.json + settings/index.html 就拥有自己的管理页。
// 这里钉的是启动器侧的三件事：
//   ① 发现顺序（mods 目录 → 注册表安装源 → 服务端已落位）与「列表只读 manifest」的轻量提示；
//   ② 编辑页整包（manifest + 页面 + 每个 target 的现状）；
//   ③ 写盘三道闸门（只认声明过的 key / 路径不许逃出 scope 根 / 必须是合法 JSON）。

import (
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/modkit"
)

// settingsFixture 是 settings 用例的夹具：库根 + 客户端根 + 一个假服务端模块根。
type settingsFixture struct {
	lib    string
	client string
	root   string
	module string
}

func newSettingsFixture(t *testing.T) settingsFixture {
	t.Helper()
	root := t.TempDir()
	f := settingsFixture{
		lib:    filepath.Join(root, "mods"),
		client: filepath.Join(root, "client"),
		root:   root,
		module: filepath.Join(root, "server", "work", "dfo-lan"),
	}
	for _, d := range []string{f.lib, f.client, f.module} {
		if err := os.MkdirAll(d, 0o755); err != nil {
			t.Fatal(err)
		}
	}
	// 假服务端模块根：go.mod 声明 module dfolan（modkit.ServerModsLayout 的判据）。
	if err := os.WriteFile(filepath.Join(f.module, "go.mod"),
		[]byte("module dfolan\n\ngo 1.22\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	writeRegistry(t, f.client, []map[string]any{})
	return f
}

func (f settingsFixture) store(t *testing.T) *Store {
	t.Helper()
	s, err := New(f.lib, f.client, f.root)
	if err != nil {
		t.Fatal(err)
	}
	return s
}

// putMod 在库根落一个只有组织文件的 mod 目录（id 取自清单）。
func (f settingsFixture) putMod(t *testing.T, dirName string, manifest []byte) {
	t.Helper()
	dir := filepath.Join(f.lib, filepath.FromSlash(dirName))
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, ManifestName), manifest, 0o644); err != nil {
		t.Fatal(err)
	}
}

// putSettings 在 mod 目录里放 settings/manifest.json 与 settings/index.html。
func putSettings(t *testing.T, modDir, manifest string, page string) {
	t.Helper()
	dir := filepath.Join(modDir, settingsDirName)
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, settingsManifestName), []byte(manifest), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "index.html"), []byte(page), 0o644); err != nil {
		t.Fatal(err)
	}
}

// simpleManifest 造一份可列出的 mod 清单（不声明层，列表只读展示够用）。
func simpleManifest(id, name string) []byte {
	return mustJSON(map[string]any{
		"schema": 2, "id": id, "version": "1.0.0", "name": name,
	})
}

// settingsManifestJSON 造一份 settings/manifest.json。
func settingsManifestJSON(title string, targets []map[string]any) string {
	return string(mustJSON(map[string]any{
		"schema": 1, "title": title, "entry": "index.html", "targets": targets,
	}))
}

const settingsPageHTML = "<!doctype html><html><body>这是我的编辑页</body></html>"

// ------------------------------------------------------------------ ① 发现与提示

// TestSettingsHintFoundInModsDir：mods 目录里的那一项带 settings/ 就能被发现，
// 且 List() 会把提示带进每行（「操作」列的数据源）。
func TestSettingsHintFoundInModsDir(t *testing.T) {
	f := newSettingsFixture(t)
	f.putMod(t, "drops.multiplier", simpleManifest("drops.multiplier", "全局掉落倍率"))
	putSettings(t, filepath.Join(f.lib, "drops.multiplier"),
		settingsManifestJSON("全局掉落倍率", []map[string]any{{
			"key": "tuning", "label": "调参文件", "scope": "module",
			"path": "configs/tuning.d/drops.multiplier.json",
		}}),
		settingsPageHTML)

	s := f.store(t)
	items, _, err := s.List()
	if err != nil {
		t.Fatal(err)
	}
	if len(items) != 1 {
		t.Fatalf("期望 1 个 mod，实际 %d", len(items))
	}
	h := items[0].Settings
	if h == nil {
		t.Fatal("带 settings/ 的 mod 必须给出提示（否则「操作」列没有编辑按钮）")
	}
	if h.Title != "全局掉落倍率" || h.From != "mods 目录" || h.Targets != 1 {
		t.Errorf("提示内容不对：%+v", h)
	}
}

// TestSettingsHintAbsentWithoutSettings：没有 settings/ 的 mod 提示为 nil。
func TestSettingsHintAbsentWithoutSettings(t *testing.T) {
	f := newSettingsFixture(t)
	f.putMod(t, "plain.client", simpleManifest("plain.client", "纯客户端"))

	s := f.store(t)
	items, _, err := s.List()
	if err != nil {
		t.Fatal(err)
	}
	if len(items) != 1 {
		t.Fatalf("期望 1 个 mod，实际 %d", len(items))
	}
	if items[0].Settings != nil {
		t.Fatalf("没有 settings/ 的 mod 不该有提示，实际 %+v", items[0].Settings)
	}
}

// TestSettingsHintFromRegistrySourceRoot：mods 目录里没有，但注册表安装源里有。
func TestSettingsHintFromRegistrySourceRoot(t *testing.T) {
	f := newSettingsFixture(t)
	// mod 目录本身不带 settings/。
	f.putMod(t, "nuannuan.shop", simpleManifest("nuannuan.shop", "暖暖商店"))
	// 安装源在别处（dist 目录），里面带 settings/。
	src := filepath.Join(f.root, "dist", "nuannuan.shop")
	if err := os.MkdirAll(src, 0o755); err != nil {
		t.Fatal(err)
	}
	putSettings(t, src,
		settingsManifestJSON("暖暖商店", []map[string]any{{
			"key": "cfg", "label": "配置", "scope": "module", "path": "configs/shop.json",
		}}),
		settingsPageHTML)
	writeRegistry(t, f.client, []map[string]any{{
		"id": "nuannuan.shop", "sourceRoot": src,
	}})

	s := f.store(t)
	items, _, err := s.List()
	if err != nil {
		t.Fatal(err)
	}
	if len(items) != 1 || items[0].Settings == nil {
		t.Fatalf("注册表安装源里的 settings 应被发现：items=%d hint=%+v", len(items), items[0].Settings)
	}
	if items[0].Settings.From != "安装源目录" {
		t.Errorf("来源描述应为「安装源目录」，实际 %q", items[0].Settings.From)
	}
}

// TestSettingsHintFromServerInstalled：服务端已落位的 Go 包旁带 settings/。
func TestSettingsHintFromServerInstalled(t *testing.T) {
	f := newSettingsFixture(t)
	f.putMod(t, "odyssey.hardcore", simpleManifest("odyssey.hardcore", "奥德赛·硬核"))
	// 服务端模块里已落位 <模块>/mods/<id>/settings/。
	putSettings(t, filepath.Join(f.module, modkit.ServerModsDir, "odyssey.hardcore"),
		settingsManifestJSON("硬核规则", []map[string]any{{
			"key": "rules", "label": "规则", "scope": "module", "path": "configs/hardcore.json",
		}}),
		settingsPageHTML)

	s := f.store(t)
	items, _, err := s.List()
	if err != nil {
		t.Fatal(err)
	}
	if len(items) != 1 || items[0].Settings == nil {
		t.Fatalf("服务端已落位的 settings 应被发现：items=%d hint=%+v", len(items), items[0].Settings)
	}
	if items[0].Settings.From != "服务端包" {
		t.Errorf("来源描述应为「服务端包」，实际 %q", items[0].Settings.From)
	}
}

// ------------------------------------------------------------------ ② 编辑页整包

// TestLoadSettingsBundleReadsPageAndTargets：整包含页面 HTML、每个 target 的解析路径与现状。
func TestLoadSettingsBundleReadsPageAndTargets(t *testing.T) {
	f := newSettingsFixture(t)
	modDir := filepath.Join(f.lib, "drops.multiplier")
	f.putMod(t, "drops.multiplier", simpleManifest("drops.multiplier", "全局掉落倍率"))
	putSettings(t, modDir,
		settingsManifestJSON("全局掉落倍率", []map[string]any{{
			"key": "tuning", "label": "调参文件", "scope": "module",
			"path": "configs/tuning.d/drops.multiplier.json",
		}}),
		settingsPageHTML)
	// 目标文件已存在一份内容。
	target := filepath.Join(f.module, "configs", "tuning.d", "drops.multiplier.json")
	if err := os.MkdirAll(filepath.Dir(target), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(target, []byte("{\"world_drop_percent\":100}\n"), 0o644); err != nil {
		t.Fatal(err)
	}

	s := f.store(t)
	mod, err := s.FindModByKey("drops.multiplier")
	if err != nil || mod == nil {
		t.Fatalf("按 id 定位 mod 失败：%v", err)
	}
	bundle, err := s.LoadSettingsBundle(*mod)
	if err != nil {
		t.Fatal(err)
	}
	if bundle == nil {
		t.Fatal("带 settings/ 的 mod 应能读出整包")
	}
	if !strings.Contains(bundle.Page, "这是我的编辑页") {
		t.Errorf("整包应含编辑页 HTML，实际 %q", bundle.Page)
	}
	if bundle.Manifest.Title != "全局掉落倍率" {
		t.Errorf("manifest 标题不对：%q", bundle.Manifest.Title)
	}
	if len(bundle.Targets) != 1 {
		t.Fatalf("targets 应为 1 个，实际 %d", len(bundle.Targets))
	}
	v := bundle.Targets[0]
	if !v.Exists || !strings.Contains(v.Content, "world_drop_percent") {
		t.Errorf("target 现状应读到已存在的内容：exists=%v content=%q", v.Exists, v.Content)
	}
	if v.Resolved != filepath.Clean(target) {
		t.Errorf("解析路径应为 %s，实际 %s", target, v.Resolved)
	}
}

// TestLoadSettingsBundleNoneWhenNoSettings：没有 settings/ 时返回 (nil, nil)。
func TestLoadSettingsBundleNoneWhenNoSettings(t *testing.T) {
	f := newSettingsFixture(t)
	f.putMod(t, "plain.client", simpleManifest("plain.client", "纯客户端"))
	s := f.store(t)
	mod, _ := s.FindModByKey("plain.client")
	bundle, err := s.LoadSettingsBundle(*mod)
	if err != nil {
		t.Fatal(err)
	}
	if bundle != nil {
		t.Fatalf("没有 settings/ 应返回 nil，实际 %+v", bundle)
	}
}

// ------------------------------------------------------------------ ③ 写盘闸门

func settingsFixtureWithTarget(t *testing.T, scope, path string) (*Store, Mod, string) {
	t.Helper()
	f := newSettingsFixture(t)
	modDir := filepath.Join(f.lib, "tunable.mod")
	f.putMod(t, "tunable.mod", simpleManifest("tunable.mod", "可调"))
	putSettings(t, modDir,
		settingsManifestJSON("可调", []map[string]any{{
			"key": "cfg", "label": "配置", "scope": scope, "path": path,
		}}),
		settingsPageHTML)
	s := f.store(t)
	mod, _ := s.FindModByKey("tunable.mod")
	return s, *mod, f.module
}

// TestSaveTargetRejectsUndeclaredKey：只认 manifest 里声明过的 target。
func TestSaveTargetRejectsUndeclaredKey(t *testing.T) {
	s, mod, _ := settingsFixtureWithTarget(t, "module", "configs/tunable.json")
	if _, err := s.SaveTarget(mod, "not.declared", "{}"); err == nil {
		t.Fatal("没声明的 key 必须被拒")
	} else if !strings.Contains(err.Error(), "没有声明") {
		t.Errorf("报错要说清是没声明：%v", err)
	}
}

// TestSaveTargetRejectsPathEscape：绝对路径与 .. 逃逸一律拒。
func TestSaveTargetRejectsPathEscape(t *testing.T) {
	for _, bad := range []struct{ scope, path string }{
		{"module", "..\\..\\evil.json"},
		{"module", "configs/..\\..\\evil.json"},
		{"module", "C:\\Windows\\evil.json"},
	} {
		s, mod, _ := settingsFixtureWithTarget(t, bad.scope, bad.path)
		if _, err := s.SaveTarget(mod, "cfg", "{}"); err == nil {
			t.Fatalf("路径 %q 逃逸必须被拒", bad.path)
		}
	}
}

// TestSaveTargetRejectsBadJSON：内容不是合法 JSON 一律拒（写坏了服务端起不来）。
func TestSaveTargetRejectsBadJSON(t *testing.T) {
	s, mod, _ := settingsFixtureWithTarget(t, "module", "configs/tunable.json")
	if _, err := s.SaveTarget(mod, "cfg", "{ 这不是 JSON"); err == nil {
		t.Fatal("坏 JSON 必须被拒")
	} else if !strings.Contains(err.Error(), "JSON") {
		t.Errorf("报错要说清是 JSON 问题：%v", err)
	}
	if _, err := s.SaveTarget(mod, "cfg", "   "); err == nil {
		t.Fatal("空内容必须被拒")
	}
}

// TestSaveTargetWritesWithBackup：合法保存写入目标文件、留 .bak、内容可回读。
func TestSaveTargetWritesWithBackup(t *testing.T) {
	s, mod, module := settingsFixtureWithTarget(t, "module", "configs/tunable.json")
	target := filepath.Join(module, "configs", "tunable.json")
	if err := os.MkdirAll(filepath.Dir(target), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(target, []byte("{\"v\":1}"), 0o644); err != nil {
		t.Fatal(err)
	}

	abs, err := s.SaveTarget(mod, "cfg", "{\"v\":2}")
	if err != nil {
		t.Fatal(err)
	}
	if abs != filepath.Clean(target) {
		t.Errorf("返回的路径应为 %s，实际 %s", target, abs)
	}
	b, err := os.ReadFile(target)
	if err != nil {
		t.Fatal(err)
	}
	if strings.TrimSpace(string(b)) != "{\"v\":2}" {
		t.Errorf("目标文件应写入新内容，实际 %q", b)
	}
	bak, err := os.ReadFile(target + ".bak")
	if err != nil {
		t.Fatal(err)
	}
	if strings.TrimSpace(string(bak)) != "{\"v\":1}" {
		t.Errorf(".bak 应保留旧内容，实际 %q", bak)
	}
}

// ------------------------------------------------------------------ HTTP 契约

func newSettingsServer(t *testing.T) (*Store, *httptest.Server) {
	t.Helper()
	f := newSettingsFixture(t)
	modDir := filepath.Join(f.lib, "tunable.mod")
	f.putMod(t, "tunable.mod", simpleManifest("tunable.mod", "可调"))
	putSettings(t, modDir,
		settingsManifestJSON("可调", []map[string]any{{
			"key": "cfg", "label": "配置", "scope": "module", "path": "configs/tunable.json",
			"template": "{\"v\":0}",
		}}),
		settingsPageHTML)
	s := f.store(t)
	ts := httptest.NewServer(s.SettingsHandler())
	t.Cleanup(ts.Close)
	return s, ts
}

func TestSettingsHTTPGetBundle(t *testing.T) {
	_, ts := newSettingsServer(t)
	resp, err := http.Get(ts.URL + "/api/settings?key=tunable.mod")
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	if resp.StatusCode != 200 {
		t.Fatalf("期望 200，实际 %d", resp.StatusCode)
	}
	var b SettingsBundle
	if err := json.NewDecoder(resp.Body).Decode(&b); err != nil {
		t.Fatal(err)
	}
	if b.ModName != "可调" || !strings.Contains(b.Page, "这是我的编辑页") {
		t.Errorf("整包内容不对：%+v", b)
	}
}

func TestSettingsHTTPGetPage(t *testing.T) {
	_, ts := newSettingsServer(t)
	resp, err := http.Get(ts.URL + "/api/settings/page?key=tunable.mod")
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	if resp.StatusCode != 200 {
		t.Fatalf("期望 200，实际 %d", resp.StatusCode)
	}
	if ct := resp.Header.Get("Content-Type"); !strings.HasPrefix(ct, "text/html") {
		t.Errorf("页面响应应为 text/html，实际 %q", ct)
	}
}

// TestSettingsHTTPGetSingleTarget：带 &target= 的 GET 返回单份 {target: {…}}。
// 这是 mod 自带编辑页（difficulty.rules 等）实际在用的读法 —— 文件还没生成时
// 把 manifest 里的 template 一并带过去，页面拿它起一份。
func TestSettingsHTTPGetSingleTarget(t *testing.T) {
	_, ts := newSettingsServer(t)
	resp, err := http.Get(ts.URL + "/api/settings?key=tunable.mod&target=cfg")
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	if resp.StatusCode != 200 {
		t.Fatalf("期望 200，实际 %d", resp.StatusCode)
	}
	var out struct {
		Target SettingsTargetView `json:"target"`
	}
	if err := json.NewDecoder(resp.Body).Decode(&out); err != nil {
		t.Fatal(err)
	}
	if out.Target.Key != "cfg" {
		t.Fatalf("返回的 target 不对：%+v", out.Target)
	}
	if !strings.Contains(out.Target.Resolved, "tunable.json") {
		t.Errorf("resolved 应是目标文件路径，实际 %q", out.Target.Resolved)
	}
	if out.Target.Template == "" {
		t.Error("文件还没生成时，template 必须从 manifest 透传（页面拿它起一份）")
	}
	if out.Target.Content != "" {
		t.Errorf("文件还没生成，content 应为空，实际 %q", out.Target.Content)
	}
	// 没声明过的 target 必须 400。
	resp2, err := http.Get(ts.URL + "/api/settings?key=tunable.mod&target=nope")
	if err != nil {
		t.Fatal(err)
	}
	resp2.Body.Close()
	if resp2.StatusCode != 400 {
		t.Errorf("未声明 target 期望 400，实际 %d", resp2.StatusCode)
	}
}

func TestSettingsHTTPPostSave(t *testing.T) {
	_, ts := newSettingsServer(t)
	body := strings.NewReader("{\"v\":9}")
	resp, err := http.Post(ts.URL+"/api/settings?key=tunable.mod&target=cfg", "application/json", body)
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	if resp.StatusCode != 200 {
		t.Fatalf("期望 200，实际 %d", resp.StatusCode)
	}
	var out map[string]any
	if err := json.NewDecoder(resp.Body).Decode(&out); err != nil {
		t.Fatal(err)
	}
	if out["ok"] != true {
		t.Errorf("保存应返回 ok=true，实际 %v", out)
	}
}

func TestSettingsHTTPErrors(t *testing.T) {
	_, ts := newSettingsServer(t)
	for _, tc := range []struct{ url, want string }{
		{"/api/settings", "没有指定 mod"},
		{"/api/settings?key=no.such.mod", "没有这一项"},
		{"/api/settings/page?key=no.such.mod", "没有这一项"},
	} {
		resp, err := http.Get(ts.URL + tc.url)
		if err != nil {
			t.Fatal(err)
		}
		resp.Body.Close()
		if resp.StatusCode != 400 && resp.StatusCode != 404 {
			t.Errorf("%s 期望 4xx，实际 %d", tc.url, resp.StatusCode)
		}
	}
	// 保存没声明过的 target 也被拒。
	resp, err := http.Post(ts.URL+"/api/settings?key=tunable.mod&target=nope", "application/json",
		strings.NewReader("{}"))
	if err != nil {
		t.Fatal(err)
	}
	resp.Body.Close()
	if resp.StatusCode != 400 {
		t.Errorf("保存未声明 target 期望 400，实际 %d", resp.StatusCode)
	}
}
