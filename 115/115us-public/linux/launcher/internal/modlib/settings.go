package modlib

// settings.go —— mod 自带编辑页（mod 框架的通用架构：包内 settings/ 目录）。
//
// 契约来源：`mods/modkit-web/settings.go` 与 `mods/modkit-web/README.md` §2.1。
// 与 modkit-web 的分工：它那套是独立小工具的实现；这里是**启动器**的权威实现，
// 三处来源、三道写盘闸门与它一致。启动器「MOD 工具」页与本地编辑页 HTTP 服务
// 共用这一份。
//
// 约定（约定优于配置，不另开字段）：
//
//	<mod 包>/
//	  settings/manifest.json   ← 声明：标题 + 「我要读写哪些文件」
//	  settings/index.html      ← 编辑页本体（它自己的表单、它自己的口径）
//
// 发现顺序（谁先命中用谁）：
//
//	① mods 目录里那一项（<库根>/<mod>/settings/，或 registry 记的 zip 安装源）；
//	② modkit 注册表 <客户端>/.launcher-mods/modkit/registry.json 记的 sourceRoot；
//	③ 服务端已落位的 <服务端模块>/mods/<id>/settings/。
//
// 三处都找不到 = 这个 mod 没有自己的管理页，操作列不显示「编辑」。
//
// 写盘三道闸门（与 modkit-web 一致，settings_test.go 钉住）：
//  1. 只认 manifest 里声明过的 target，多的 key 一律拒；
//  2. target 路径必须解析到对应 scope 根**内部** —— 绝对路径、`..`、逃逸全部拒；
//  3. 内容必须是合法 JSON，落盘走「先备份 .bak → 写临时文件 → 原子重命名」。

import (
	"archive/zip"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"strings"

	"dfolauncher/internal/modkit"
)

const (
	// settingsDirName 是 mod 包里放编辑页的那层目录名。
	settingsDirName = "settings"
	// settingsManifestName 是 settings 目录里的声明文件名。
	settingsManifestName = "manifest.json"
	// settingsPageSizeLimit 是编辑页 / manifest 这类小文本文件的读取上限。
	settingsPageSizeLimit = 1 << 20
)

// SettingsManifest 是 `settings/manifest.json` 的结构。
type SettingsManifest struct {
	Schema   int             `json:"schema"`
	Title    string          `json:"title"`
	Subtitle string          `json:"subtitle,omitempty"`
	Entry    string          `json:"entry,omitempty"`
	Targets  []SettingTarget `json:"targets"`
}

// SettingTarget 是一个「可编辑文件」的声明。
type SettingTarget struct {
	Key       string `json:"key"`
	Label     string `json:"label"`
	Scope     string `json:"scope"`
	Path      string `json:"path"`
	Note      string `json:"note,omitempty"`
	HotReload bool   `json:"hotReload,omitempty"`
	Optional  bool   `json:"optional,omitempty"`
	Template  string `json:"template,omitempty"`
}

// ModSettingsHint 是列表里「这一行能不能点编辑」的依据。
//
// 它刻意**只读 manifest 不读文件内容**：列表分页可能有几十项，为了显示一个
// 「有设置」就去把每份配置读一遍不值得。真正的内容留到打开编辑页时再读。
type ModSettingsHint struct {
	Title   string `json:"title"`
	From    string `json:"from,omitempty"`
	Targets int    `json:"targets"`
}

// SettingsTargetView 是一个 target 的当前状态 + 内容。
type SettingsTargetView struct {
	SettingTarget
	Resolved string `json:"resolved"` // 解析出来的绝对路径（页面上显示「改的是哪个文件」）
	Exists   bool   `json:"exists"`
	Content  string `json:"content,omitempty"`
	Error    string `json:"error,omitempty"`
}

// SettingsBundle 是一次「打开这个 mod 的编辑页」需要的全部东西。
type SettingsBundle struct {
	ModID    string               `json:"modId"`
	ModName  string               `json:"modName"`
	From     string               `json:"from"`
	Manifest SettingsManifest     `json:"manifest"`
	Page     string               `json:"page,omitempty"`
	Targets  []SettingsTargetView `json:"targets"`
	Problems []string             `json:"problems,omitempty"`
}

// settingsSource 是一个「能按相对路径读文件」的来源（目录或 zip 包）。
type settingsSource struct {
	desc string
	dir  string // 目录型：settings 目录的绝对路径
	zip  string // zip 型：zip 文件路径 + 包内前缀
	pre  string
}

// read 从来源里读一个相对 settings 目录的文件。不存在返回 (nil, false, nil)，
// 那不是错误 —— 那是「这个来源没有这份文件」。
func (src settingsSource) read(rel string) ([]byte, bool, error) {
	rel = strings.TrimPrefix(filepath.ToSlash(rel), "/")
	if strings.Contains(rel, "..") {
		return nil, false, fmt.Errorf("settings 里出现非法相对路径 %q", rel)
	}
	if src.zip != "" {
		return readZipEntry(src.zip, src.pre+"/"+rel)
	}
	p := filepath.Join(src.dir, filepath.FromSlash(rel))
	b, err := os.ReadFile(p)
	if err != nil {
		if os.IsNotExist(err) {
			return nil, false, nil
		}
		return nil, false, err
	}
	return b, true, nil
}

// readZipEntry 读 zip 里的一个成员（不存在返回 false，不是错误）。
func readZipEntry(zipPath, name string) ([]byte, bool, error) {
	r, err := zip.OpenReader(zipPath)
	if err != nil {
		return nil, false, err
	}
	defer r.Close()
	name = strings.TrimPrefix(name, "/")
	for _, f := range r.File {
		if f.Name == name {
			b, err := readZipFile(f, settingsPageSizeLimit)
			if err != nil {
				return nil, false, err
			}
			return b, true, nil
		}
	}
	return nil, false, nil
}

// settingsSources 按顺序列出某 mod 可能的 settings 来源（与 modkit-web 同序）。
func (s *Store) settingsSources(mod Mod) []settingsSource {
	var out []settingsSource

	// ① mods 目录里扫到的那一项。库外条目 DirName 为空，跳过（那一路的安装源在 ②）。
	if strings.TrimSpace(mod.DirName) != "" {
		full := filepath.Join(s.Dir, filepath.FromSlash(mod.DirName))
		if fi, err := os.Stat(full); err == nil {
			if fi.IsDir() {
				out = append(out, settingsSource{desc: "mods 目录", dir: filepath.Join(full, settingsDirName)})
			} else if strings.EqualFold(filepath.Ext(full), ".zip") {
				// zip 里的成员路径形如 `<包内顶层>/settings/...`，前缀要先探出来。
				if pre := zipModPrefix(full, mod.ID); pre != "" {
					out = append(out, settingsSource{desc: "mod 包", zip: full, pre: pre})
				} else {
					out = append(out, settingsSource{desc: "mod 包", zip: full, pre: ""})
				}
			}
		}
	}

	// ② modkit 注册表里记的安装源（目录或 zip 都可能是）。
	if root := registrySourceRoot(s, mod.ID); root != "" {
		if fi, err := os.Stat(root); err == nil {
			if fi.IsDir() {
				out = append(out, settingsSource{desc: "安装源目录", dir: filepath.Join(root, settingsDirName)})
			} else if strings.EqualFold(filepath.Ext(root), ".zip") {
				pre := zipModPrefix(root, mod.ID)
				out = append(out, settingsSource{desc: "安装源包", zip: root, pre: pre})
			}
		}
	}

	// ③ 服务端已落的 Go 包旁（server 层 mod）。
	if s.moduleDir() != "" && strings.TrimSpace(mod.ID) != "" {
		out = append(out, settingsSource{
			desc: "服务端包",
			dir:  filepath.Join(s.moduleDir(), modkit.ServerModsDir, mod.ID, settingsDirName),
		})
	}
	return out
}

// moduleDir 惰性解析服务端模块根；解析不到返回空串（不是错误）。
func (s *Store) moduleDir() string {
	if strings.TrimSpace(s.Root) == "" {
		return ""
	}
	layout, err := modkit.ServerModsLayout(s.Root)
	if err != nil {
		return ""
	}
	return layout.ModuleDir
}

// zipModPrefix 猜 zip 里这个 mod 的顶层前缀：形态 B 的包是 `<包>/<mod>/mod.json`。
// 猜不出来返回空（那时按「包根即 mod 根」处理）。
func zipModPrefix(zipPath, modID string) string {
	r, err := zip.OpenReader(zipPath)
	if err != nil {
		return ""
	}
	defer r.Close()
	for _, f := range r.File {
		n := filepath.ToSlash(f.Name)
		if !strings.HasSuffix(n, "/"+modkit.ManifestFile) {
			continue
		}
		top := strings.SplitN(n, "/", 2)[0]
		if top == modID {
			return top + "/" + settingsDirName
		}
	}
	// 只有一个顶层目录时，形态 A（包根就是 mod 根）就用它。
	tops := map[string]bool{}
	for _, f := range r.File {
		n := filepath.ToSlash(f.Name)
		if i := strings.Index(n, "/"); i > 0 {
			tops[n[:i]] = true
		}
	}
	if len(tops) == 1 {
		for t := range tops {
			return t + "/" + settingsDirName
		}
	}
	return ""
}

// registrySourceRoot 从 modkit 注册表里读这个 mod 的安装源路径。
//
// 注册表位置固定为 `<客户端>/.launcher-mods/modkit/registry.json`（既有约定，
// 由 modkit install 维护）。读不到、或这一项没有 sourceRoot 就返回空 ——
// 「没有 hint」不是错误，只是少一个候选来源。
func registrySourceRoot(s *Store, modID string) string {
	if strings.TrimSpace(s.Client) == "" || strings.TrimSpace(modID) == "" {
		return ""
	}
	raw, err := os.ReadFile(filepath.Join(s.Client, ".launcher-mods", "modkit", "registry.json"))
	if err != nil {
		return ""
	}
	var reg struct {
		Mods []struct {
			ID         string `json:"id"`
			SourceRoot string `json:"sourceRoot"`
		} `json:"mods"`
	}
	if err := json.Unmarshal(raw, &reg); err != nil {
		return ""
	}
	for _, m := range reg.Mods {
		if m.ID == modID {
			return m.SourceRoot
		}
	}
	return ""
}

// SettingsHint 找出这个 mod 的 settings 摘要；没有就返回 nil。
func (s *Store) SettingsHint(mod Mod) *ModSettingsHint {
	for _, src := range s.settingsSources(mod) {
		raw, ok, err := src.read(settingsManifestName)
		if err != nil || !ok {
			continue
		}
		var m SettingsManifest
		if err := json.Unmarshal(raw, &m); err != nil {
			continue
		}
		title := m.Title
		if title == "" {
			title = "设置"
		}
		return &ModSettingsHint{Title: title, From: src.desc, Targets: len(m.Targets)}
	}
	return nil
}

// LoadSettingsBundle 找到某个 mod 的 settings 并把它与现有文件内容一起读出来。
// 返回 (nil, nil) 表示这个 mod 没有设置 —— 不是错误。
func (s *Store) LoadSettingsBundle(mod Mod) (*SettingsBundle, error) {
	var (
		manifest SettingsManifest
		page     []byte
		found    bool
		from     string
	)
	for _, src := range s.settingsSources(mod) {
		raw, ok, err := src.read(settingsManifestName)
		if err != nil {
			continue
		}
		if !ok {
			continue
		}
		if err := json.Unmarshal(raw, &manifest); err != nil {
			return nil, fmt.Errorf("%s 里的 %s 解析失败：%w", src.desc, settingsManifestName, err)
		}
		if manifest.Schema != 0 && manifest.Schema != 1 {
			return nil, fmt.Errorf("%s 的 settings schema 只能是 1（实际 %d）", src.desc, manifest.Schema)
		}
		entry := manifest.Entry
		if entry == "" {
			entry = "index.html"
		}
		if b, ok, err := src.read(entry); err == nil && ok {
			page = b
		} else if err != nil {
			return nil, fmt.Errorf("读编辑页 %s 失败：%w", entry, err)
		}
		found, from = true, src.desc
		break
	}
	if !found {
		return nil, nil // 这个 mod 没有设置 —— 不是错误
	}

	bundle := &SettingsBundle{
		ModID: mod.ID, ModName: mod.Name, From: from,
		Manifest: manifest, Page: string(page),
	}
	if bundle.Page == "" {
		bundle.Problems = append(bundle.Problems,
			fmt.Sprintf("找不到编辑页 %s（就只剩下面这几份配置文件可以看）", orEntry(manifest.Entry)))
	}
	if len(manifest.Targets) == 0 {
		bundle.Problems = append(bundle.Problems, "manifest 里没有声明任何可编辑文件")
	}
	seen := map[string]bool{}
	for _, t := range manifest.Targets {
		view := SettingsTargetView{SettingTarget: t}
		if t.Key == "" {
			view.Error = "缺 key"
		} else if seen[t.Key] {
			view.Error = "key 重复"
		} else {
			seen[t.Key] = true
			abs, err := s.resolveTargetPath(t)
			if err != nil {
				view.Error = err.Error()
			} else {
				view.Resolved = abs
				raw, err := os.ReadFile(abs)
				switch {
				case err == nil:
					view.Exists = true
					view.Content = string(raw)
				case os.IsNotExist(err):
					view.Exists = false
				default:
					view.Error = err.Error()
				}
			}
		}
		bundle.Targets = append(bundle.Targets, view)
	}
	return bundle, nil
}

func orEntry(e string) string {
	if e == "" {
		return "index.html"
	}
	return e
}

// resolveTargetPath 把一个 target 声明解析成绝对路径。
//
// 这是本文件的**安全闸门**：绝对路径、`..`、以及解析后逃出 scope 根的一律拒绝。
// mod 包可以是别人做的，这里不信它写什么。
func (s *Store) resolveTargetPath(t SettingTarget) (string, error) {
	if t.Path == "" {
		return "", fmt.Errorf("target %q 没有 path", t.Key)
	}
	rel := filepath.FromSlash(t.Path)
	if filepath.IsAbs(rel) || strings.Contains(filepath.ToSlash(rel), "../") {
		return "", fmt.Errorf("target %q 的 path 必须是相对路径且不能含 ..", t.Key)
	}
	var base string
	switch strings.ToLower(strings.TrimSpace(t.Scope)) {
	case "client":
		base = s.Client
		if base == "" {
			return "", fmt.Errorf("target %q 作用域是 client，但没找到客户端目录", t.Key)
		}
	case "module", "server":
		base = s.moduleDir()
		if base == "" {
			return "", fmt.Errorf("target %q 作用域是服务端，但没找到服务端模块根", t.Key)
		}
	case "mods":
		base = s.Dir
	default:
		return "", fmt.Errorf("target %q 的 scope %q 不认识（可用：client / module / mods）", t.Key, t.Scope)
	}
	abs, err := filepath.Abs(filepath.Join(base, rel))
	if err != nil {
		return "", err
	}
	rootAbs, err := filepath.Abs(base)
	if err != nil {
		return "", err
	}
	if !withinRoot(rootAbs, abs) {
		return "", fmt.Errorf("target %q 的路径逃出了 %s 根目录", t.Key, t.Scope)
	}
	return abs, nil
}

// withinRoot 判断 abs 是否落在 root 内部（含 root 自身）。
func withinRoot(root, abs string) bool {
	rel, err := filepath.Rel(root, abs)
	if err != nil {
		return false
	}
	if rel == "." {
		return true
	}
	return !strings.HasPrefix(rel, ".."+string(filepath.Separator)) && rel != ".."
}

// SaveTarget 写一个 target 的内容：先校验 JSON，再备份，最后原子替换。
// 返回写到的绝对路径。
func (s *Store) SaveTarget(mod Mod, key, content string) (string, error) {
	bundle, err := s.LoadSettingsBundle(mod)
	if err != nil {
		return "", err
	}
	if bundle == nil {
		return "", fmt.Errorf("mod %s 没有提供设置", mod.ID)
	}
	target, ok := bundle.Manifest.targetByKey(key)
	if !ok {
		return "", fmt.Errorf("mod %s 没有声明名为 %q 的可编辑文件", mod.ID, key)
	}
	abs, err := s.resolveTargetPath(target)
	if err != nil {
		return "", err
	}
	trimmed := strings.TrimSpace(content)
	if trimmed == "" {
		return "", fmt.Errorf("内容为空，不写（要清空请写 {} 或 [] ）")
	}
	// 现在约定 target 都是 JSON：写坏一个 JSON 会让服务端起不来。
	var probe any
	if err := json.Unmarshal([]byte(trimmed), &probe); err != nil {
		return "", fmt.Errorf("不是合法 JSON，拒绝写入：%w", err)
	}
	if err := os.MkdirAll(filepath.Dir(abs), 0o755); err != nil {
		return "", fmt.Errorf("建目录失败：%w", err)
	}
	// 备份：只留一份 .bak，多了没意义（这不是文档，是「刚才那一版」）。
	if old, err := os.ReadFile(abs); err == nil {
		_ = os.WriteFile(abs+".bak", old, 0o644)
	}
	tmp := abs + ".tmp"
	if err := os.WriteFile(tmp, []byte(trimmed), 0o644); err != nil {
		return "", fmt.Errorf("写临时文件失败：%w", err)
	}
	if err := os.Rename(tmp, abs); err != nil {
		_ = os.Remove(tmp)
		return "", fmt.Errorf("替换失败：%w", err)
	}
	return abs, nil
}

// targetByKey 在 manifest 里找一个 target。
func (m SettingsManifest) targetByKey(key string) (SettingTarget, bool) {
	for _, t := range m.Targets {
		if t.Key == key {
			return t, true
		}
	}
	return SettingTarget{}, false
}

// FindModByKey 按 id 或列表相对路径（DirName）定位一项。
func (s *Store) FindModByKey(key string) (*Mod, error) {
	list, _, err := s.List()
	if err != nil {
		return nil, err
	}
	key = strings.TrimSpace(key)
	for i := range list {
		if list[i].ID == key || list[i].DirName == key {
			return &list[i], nil
		}
	}
	return nil, nil
}

// SettingsHandler 返回 mod 编辑页的 HTTP 处理器（只绑本机、无鉴权，与 modkit-web 同契约）。
//
//	GET  /api/settings?key=…           整包：manifest + 页面 HTML + 每个 target 的当前内容
//	GET  /api/settings/page?key=…      编辑页本体（text/html，喂给 iframe / 浏览器）
//	POST /api/settings?key=…&target=…  保存某一份配置，正文是**文件原文**
func (s *Store) SettingsHandler() http.Handler {
	mux := http.NewServeMux()
	mux.HandleFunc("/api/settings", s.handleSettings)
	mux.HandleFunc("/api/settings/page", s.handleSettingsPage)
	return mux
}

func (s *Store) handleSettings(w http.ResponseWriter, r *http.Request) {
	key := strings.TrimSpace(r.URL.Query().Get("key"))
	if key == "" {
		failSettings(w, 400, "没有指定 mod（key = 列表里的 id 或相对路径）")
		return
	}
	mod, err := s.FindModByKey(key)
	if err != nil {
		failSettings(w, 500, "读 mods 目录失败：%v", err)
		return
	}
	if mod == nil {
		failSettings(w, 404, "列表里没有这一项：%s", key)
		return
	}
	if r.Method == http.MethodPost {
		s.handleSettingsSave(w, r, *mod)
		return
	}
	if r.Method != http.MethodGet {
		failSettings(w, 405, "只支持 GET / POST")
		return
	}
	bundle, err := s.LoadSettingsBundle(*mod)
	if err != nil {
		failSettings(w, 500, "%v", err)
		return
	}
	if bundle == nil {
		writeSettingsJSON(w, 200, map[string]any{"none": true, "modId": mod.ID, "modName": mod.Name})
		return
	}
	// 带 `&target=<key>` 的 GET 是「编辑页读单份配置」：返回 {target: {…}}。
	// 这是 mod 自带编辑页（difficulty.rules 等）实际在用的契约 —— 页面拿到
	// target.content 直接渲染，文件还没生成时用 manifest 里的 template 起一份。
	// 不带 target 的 GET 才是整包（modkit-web 宿主页的列表在用它），两种都要认。
	if target := strings.TrimSpace(r.URL.Query().Get("target")); target != "" {
		for i := range bundle.Targets {
			if bundle.Targets[i].Key == target {
				writeSettingsJSON(w, 200, map[string]any{"target": bundle.Targets[i]})
				return
			}
		}
		failSettings(w, 400, "mod %s 没有声明名为 %q 的可编辑文件", mod.ID, target)
		return
	}
	writeSettingsJSON(w, 200, bundle)
}

func (s *Store) handleSettingsPage(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		failSettings(w, 405, "只支持 GET")
		return
	}
	key := strings.TrimSpace(r.URL.Query().Get("key"))
	if key == "" {
		failSettings(w, 400, "没有指定 mod")
		return
	}
	mod, err := s.FindModByKey(key)
	if err != nil {
		failSettings(w, 500, "读 mods 目录失败：%v", err)
		return
	}
	if mod == nil {
		failSettings(w, 404, "列表里没有这一项：%s", key)
		return
	}
	bundle, err := s.LoadSettingsBundle(*mod)
	if err != nil {
		failSettings(w, 500, "%v", err)
		return
	}
	w.Header().Set("Cache-Control", "no-store")
	w.Header().Set("Content-Type", "text/html; charset=utf-8")
	if bundle == nil || strings.TrimSpace(bundle.Page) == "" {
		_, _ = w.Write([]byte(noSettingsPageHTML(mod.Name)))
		return
	}
	_, _ = w.Write([]byte(bundle.Page))
}

func (s *Store) handleSettingsSave(w http.ResponseWriter, r *http.Request, mod Mod) {
	target := strings.TrimSpace(r.URL.Query().Get("target"))
	if target == "" {
		failSettings(w, 400, "没有指定要保存哪一份配置（target = manifest 里的 key）")
		return
	}
	body, err := io.ReadAll(io.LimitReader(r.Body, 8<<20))
	if err != nil {
		failSettings(w, 400, "读请求正文失败：%v", err)
		return
	}
	abs, err := s.SaveTarget(mod, target, string(body))
	if err != nil {
		failSettings(w, 400, "%v", err)
		return
	}
	writeSettingsJSON(w, 200, map[string]any{"ok": true, "saved": abs, "key": target})
}

// noSettingsPageHTML 是「这个 mod 有 manifest 但没有编辑页」时的占位页。
func noSettingsPageHTML(modName string) string {
	return `<!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><title>没有编辑页</title>` +
		`<style>body{margin:0;padding:28px;text-align:center;color:#6b7280;` +
		`font:13.5px/1.7 "Segoe UI",system-ui,"Microsoft YaHei",sans-serif}</style></head><body>` +
		`<div>` + modName + ` 声明了可编辑文件，但没找到它的编辑页（index.html）。` +
		`<br>下面这几份配置仍然可以在宿主页面上看到路径。</div></body></html>`
}

func writeSettingsJSON(w http.ResponseWriter, code int, v any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.WriteHeader(code)
	_ = json.NewEncoder(w).Encode(v)
}

func failSettings(w http.ResponseWriter, code int, format string, args ...any) {
	writeSettingsJSON(w, code, map[string]any{"error": fmt.Sprintf(format, args...)})
}
