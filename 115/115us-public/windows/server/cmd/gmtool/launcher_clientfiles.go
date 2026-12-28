// [115US-NEW:client-integrity] 二开新增（上游基线无此文件）
package main

// 5051 客户端文件完整性管控（2026-10-20）：
//
// 目的：把客户端侧的"非官方内容控制关键文件"（DFO.exe、mod 宿主 dinput8.dll、
// 汉化 DLL、.115us-mods 插件等）的 MD5 基准托管到 5051 后台，登录器启动游戏前
// 比对本地文件 MD5，不一致则拦截并提示修复（下载服务器基准版本覆盖），
// 防止玩家本地篡改客户端内容。
//
// 管控方式（与 PVF / 登录器自更新同一思路）：
//   - 服主把各文件的官方/基准版本放到服务器 data\client-files\ 目录，
//     相对路径与玩家客户端目录保持一致（如 data\client-files\DFO.exe、
//     data\client-files\.115us-mods\ChineseInputProbe.dll）。
//   - gmtool 直读这些文件，按（大小, 修改时间）缓存 MD5，文件未变动不重算。
//   - 登录器调 /api/launcher/client-files/check 拿到基准 MD5 列表，
//     逐个比对本地；不一致的可调 /api/launcher/client-files/download?path=... 下载覆盖。
//
// 不在管控列表里的文件（如 D3DX9_43.dll、fmod.dll 等官方运行库）玩家可自行替换，
// 不影响内容控制红线。

import (
	"crypto/md5"
	"encoding/hex"
	"encoding/json"
	"io"
	"log"
	"net/http"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"sync"
	"time"
)

// controlledClientFile 是一条受管控的客户端文件。
// RelPath 是相对玩家客户端目录的路径（用正斜杠），同时也是服务器 data\client-files\ 下的相对路径。
// Desc 是给后台展示用的中文说明。
type controlledClientFile struct {
	RelPath string `json:"path"` // 相对客户端目录，如 "DFO.exe" / ".115us-mods/ChineseInputProbe.dll"
	Desc    string `json:"desc"` // 说明
}

// controlledClientFiles 是受管控的客户端文件清单。
// 这里只列"非官方 / 内容控制关键"文件：官方运行库（D3DX9、fmod、cef 等）不在列。
// 顺序按重要性：DFO.exe → mod 宿主 → 配置/汉化 → 各插件。
var controlledClientFiles = []controlledClientFile{
	{RelPath: "DFO.exe", Desc: "游戏主程序（含血量等服务端补丁）"},
	{RelPath: "dinput8.dll", Desc: "mod 宿主加载器（DLL 代理，加载 .115us-mods 插件）"},
	{RelPath: "dfoconfig.dll", Desc: "分发配置（服务器地址等）"},
	{RelPath: "ChineseLocalization.dll", Desc: "中文汉化 DLL"},
	{RelPath: ".115us-mods/AutoConfirmDelete.dll", Desc: "删角色/直升胶囊自动确认插件"},
	{RelPath: ".115us-mods/ChineseInputProbe.dll", Desc: "中文输入修复探针"},
	{RelPath: ".115us-mods/ItemObtainText.dll", Desc: "物品获得提示中文语序插件"},
	{RelPath: ".115us-mods/EliteCompanionPilot.dll", Desc: "精英同伴引导插件"},
	{RelPath: ".115us-mods/LocalFeatures.dll", Desc: "本地特性控制器"},
}

const (
	clientFilesDir       = "data/client-files"           // 服务器上基准文件存放根目录
	clientFilesPolicyDoc = "data/client-files-policy.json" // 强制校验开关（5051 滑块）
)

// clientFilesPolicy 是客户端文件校验的策略配置。
// Force 为 nil 时按 true 处理（未配置过 = 强制，保持 2026-10-20 之前的拦截行为）。
type clientFilesPolicy struct {
	Force *bool `json:"force,omitempty"`
}

func loadClientFilesPolicy() clientFilesPolicy {
	var p clientFilesPolicy
	if raw, err := os.ReadFile(clientFilesPolicyDoc); err == nil {
		_ = json.Unmarshal(raw, &p)
	}
	return p
}

// clientFilesForceEnabled 读取强制校验开关（缺省 true）。
func clientFilesForceEnabled() bool {
	p := loadClientFilesPolicy()
	return p.Force == nil || *p.Force
}

// clientFileInfo 是单条受控文件的分发信息。
type clientFileInfo struct {
	Path      string `json:"path"`       // 相对客户端目录的路径
	Desc      string `json:"desc"`       // 说明
	MD5       string `json:"md5"`        // 基准 MD5（小写十六进制）；服务器缺文件时为空
	Size      int64  `json:"size"`       // 基准大小；缺文件时为 0
	UpdatedAt string `json:"updated_at"` // 基准修改时间；缺文件时为空
	Present   bool   `json:"present"`    // 服务器 data\client-files 下是否存在该文件
}

// clientFileEntry 是缓存条目：key = size|mtime，value = md5hex。
type clientFileEntry struct {
	key string
	md5 string
}

var (
	clientFilesCacheMu sync.Mutex
	clientFilesCache   = map[string]clientFileEntry{} // key = relPath
)

// serverRelToClientFiles 把受控文件的相对路径转成服务器 data\client-files\ 下的绝对相对路径。
func serverClientFileAbs(rel string) string {
	// 用 filepath.Join 处理分隔符（Windows 下是反斜杠）
	return filepath.Join(clientFilesDir, filepath.FromSlash(rel))
}

// md5ClientFile 计算单条受控文件在服务器上的 MD5，带（size, mtime）缓存。
// 文件不存在时返回空串（不报错，由调用方按 Present 判断）。
func md5ClientFile(rel string) (string, int64, time.Time, bool) {
	abs := serverClientFileAbs(rel)
	fi, err := os.Stat(abs)
	if err != nil {
		return "", 0, time.Time{}, false
	}
	key := rel + "|" + sizeMtimeKey(fi)
	clientFilesCacheMu.Lock()
	if e, ok := clientFilesCache[rel]; ok && e.key == key {
		md5hex := e.md5
		clientFilesCacheMu.Unlock()
		return md5hex, fi.Size(), fi.ModTime(), true
	}
	clientFilesCacheMu.Unlock()

	f, err := os.Open(abs)
	if err != nil {
		return "", 0, time.Time{}, false
	}
	h := md5.New()
	_, cpErr := io.Copy(h, f)
	f.Close()
	if cpErr != nil {
		log.Printf("[client-files] %s MD5 计算失败：%v", rel, cpErr)
		return "", 0, time.Time{}, false
	}
	md5hex := hex.EncodeToString(h.Sum(nil))
	clientFilesCacheMu.Lock()
	clientFilesCache[rel] = clientFileEntry{key: key, md5: md5hex}
	clientFilesCacheMu.Unlock()
	return md5hex, fi.Size(), fi.ModTime(), true
}

// sizeMtimeKey 生成 size|mtimeUnixNano 形式的缓存键。
func sizeMtimeKey(fi os.FileInfo) string {
	return timeKey(fi.Size(), fi.ModTime())
}

func timeKey(size int64, mt time.Time) string {
	return joinSizeMtime(size, mt.UnixNano())
}

func joinSizeMtime(size int64, nano int64) string {
	var b strings.Builder
	b.WriteString(int64ToStr(size))
	b.WriteByte('|')
	b.WriteString(int64ToStr(nano))
	return b.String()
}

func int64ToStr(v int64) string {
	if v == 0 {
		return "0"
	}
	neg := v < 0
	if neg {
		v = -v
	}
	var buf [20]byte
	i := len(buf)
	for v > 0 {
		i--
		buf[i] = byte('0' + v%10)
		v /= 10
	}
	if neg {
		i--
		buf[i] = '-'
	}
	return string(buf[i:])
}

// clientFilesStatus 返回所有受控文件的当前状态（给后台展示 + 登录器 check 共用）。
func clientFilesStatus() []clientFileInfo {
	out := make([]clientFileInfo, 0, len(controlledClientFiles))
	for _, c := range controlledClientFiles {
		info := clientFileInfo{Path: c.RelPath, Desc: c.Desc}
		if md5hex, size, mt, ok := md5ClientFile(c.RelPath); ok {
			info.MD5 = md5hex
			info.Size = size
			info.UpdatedAt = mt.Format("2006-01-02 15:04")
			info.Present = true
		}
		out = append(out, info)
	}
	return out
}

// ---------- 公开 API ----------

// handleClientFilesCheck 登录器侧调用：返回所有受控文件的基准 MD5 列表。
// 只返回服务器上存在的文件（Present=true），缺文件的不报，避免登录器误判。
func (s *server) handleClientFilesCheck(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	all := clientFilesStatus()
	present := make([]clientFileInfo, 0, len(all))
	for _, f := range all {
		if f.Present {
			present = append(present, f)
		}
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "files": present, "force": clientFilesForceEnabled()})
}

// handleClientFilesDownload 登录器侧调用：下载指定受控文件的基准版本。
// path 参数是相对客户端目录的路径（如 DFO.exe / .115us-mods/ChineseInputProbe.dll）。
func (s *server) handleClientFilesDownload(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	rel := strings.TrimSpace(r.URL.Query().Get("path"))
	if rel == "" {
		writeErr(w, http.StatusBadRequest, "缺少 path 参数")
		return
	}
	// 安全：只允许受控清单内的路径，且不允许 .. 跳出 client-files 目录
	if !isControlledPath(rel) {
		writeErr(w, http.StatusBadRequest, "该文件不在管控清单内：%s", rel)
		return
	}
	abs := serverClientFileAbs(rel)
	if _, err := os.Stat(abs); err != nil {
		writeErr(w, http.StatusNotFound, "服务器暂无该文件的基准版本：%s", rel)
		return
	}
	// 下载文件名取路径最后一段
	name := filepath.Base(abs)
	serveReleaseFile(w, r, abs, name)
}

// isControlledPath 判断 rel 是否在受控清单内（精确匹配，忽略大小写）。
func isControlledPath(rel string) bool {
	rel = filepath.ToSlash(filepath.Clean(rel))
	for _, c := range controlledClientFiles {
		if strings.EqualFold(c.RelPath, rel) {
			return true
		}
	}
	return false
}

// ---------- 管理 API（scope=client-files） ----------

// handleClientFilesAdmin 后台展示所有受控文件的状态（含缺失项）。
func (s *server) handleClientFilesAdmin(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	list := clientFilesStatus()
	// 按 Present 倒序（存在的在前），再按路径排序
	sort.SliceStable(list, func(i, j int) bool {
		if list[i].Present != list[j].Present {
			return list[i].Present
		}
		return list[i].Path < list[j].Path
	})
	launcherJSON(w, 200, map[string]any{"ok": true, "files": list, "force": clientFilesForceEnabled()})
}

// handleClientFilesPolicySave 保存「启动游戏前强制校验客户端文件」开关（5051 滑块）。
// 关闭后登录器只提示不拦截，方便服主测试；开启后不一致即拦截启动。
func (s *server) handleClientFilesPolicySave(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Force *bool `json:"force"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if req.Force == nil {
		writeErr(w, http.StatusBadRequest, "缺少 force 字段")
		return
	}
	if err := atomicWriteJSON(clientFilesPolicyDoc, clientFilesPolicy{Force: req.Force}); err != nil {
		writeErr(w, http.StatusInternalServerError, "保存客户端文件校验开关失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "客户端文件校验开关已保存"})
}

// handleClientFilesRefresh 强制清空 MD5 缓存并重新计算（服主替换基准文件后点此刷新）。
func (s *server) handleClientFilesRefresh(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 POST")
		return
	}
	clientFilesCacheMu.Lock()
	clientFilesCache = map[string]clientFileEntry{}
	clientFilesCacheMu.Unlock()
	// 重新扫一遍触发缓存填充
	_ = clientFilesStatus()
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "客户端文件 MD5 缓存已刷新"})
}
