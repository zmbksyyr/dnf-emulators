// [115US-NEW:launcher-admin] 二开新增（上游基线无此文件）
package main

// 5051 登录器运营数据管理（2026-10-19）：
//
//   1. 公告列表 CRUD       —— data/announcements.json
//   2. 登录器自更新分发    —— data/launcher/launcher-release.json + releases/*.exe
//   3. PVF 更新分发        —— 直读 data/Script.pvf（无网页发布；服主自行替换该文件，
//                             版本信息按大小+修改时间自动计算并缓存 MD5）
//
// 全部路径相对 gmtool 工作目录（即 DFO_Server_Deploy 运行目录）。
// 写入统一走 MarshalIndent + 临时文件原子替换；公告与两个 release 各持一把互斥锁。
// JSON 损坏时降级为空数据（记日志），不阻断服务启动。

import (
	"crypto/md5"
	"encoding/hex"
	"encoding/json"
	"fmt"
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

// ---------- 数据模型 ----------

// announcementItem 单条公告；时间为 "2006-01-02 15:04" 本地时间字符串，可空。
type announcementItem struct {
	ID        int64  `json:"id"`
	Category  string `json:"category"` // event|hot|new|normal
	Title     string `json:"title"`
	Body      string `json:"body"`
	Status    string `json:"status"` // published|draft|offline
	PublishAt string `json:"publish_at"`
	ExpireAt  string `json:"expire_at"` // 空 = 长期
	UpdatedAt string `json:"updated_at"`
	UpdatedBy string `json:"updated_by"`
}

type announcementsDoc struct {
	Items []announcementItem `json:"items"`
}

// launcherMeta 登录器分发元数据；exe 本体固定为 data/launcher/DFOplayer.exe（服主自行上传替换）。
type launcherMeta struct {
	Version   string `json:"version"`         // 手动定义的版本号；空 = 自动读取 exe 文件属性（VERSIONINFO）
	Notes     string `json:"notes,omitempty"` // 更新说明（可选）
	Channel   string `json:"channel"`         // server|custom；空 = server
	CustomURL string `json:"custom_url"`
	// ForceUpdate 强制版本校验：开启后登录器版本与服务器不一致时禁止启动游戏
	// （2026-10-20 应业主需求新增，5051 登录器更新页滑块）。nil = 默认开启。
	ForceUpdate *bool `json:"force_update,omitempty"`
}

// forceUpdateEnabled 读取强制校验开关（缺省 true：未配置过的新档按强制处理）。
func (m launcherMeta) forceUpdateEnabled() bool {
	return m.ForceUpdate == nil || *m.ForceUpdate
}

// dlChannel 分发文件的下载渠道配置（PVF 与登录器各自一份）。
type dlChannel struct {
	Channel   string `json:"channel"`    // server|custom；空 = server
	CustomURL string `json:"custom_url"` // channel=custom 时的完整下载地址（http/https）
	// ForceCheck 强制校验：开启后本地文件与服务器基准不一致时登录器禁止启动游戏
	//（2026-10-20 应业主需求新增，5051 PVF 页滑块，方便测试时临时关闭）。nil = 默认开启。
	ForceCheck *bool `json:"force_check,omitempty"`
}

// forceCheckEnabled 读取强制校验开关（缺省 true）。
func (c dlChannel) forceCheckEnabled() bool {
	return c.ForceCheck == nil || *c.ForceCheck
}

const (
	announcementsPath   = "data/announcements.json"
	launcherReleasePath = "data/launcher/launcher-release.json" // 登录器分发元数据（版本覆盖/说明/下载渠道）
	launcherExeRel      = "data/launcher/DFOplayer.exe"         // 登录器本体的唯一约定路径（服主自行上传替换）
	serverPVFRel        = "data/Script.pvf"                     // 登录器 PVF 更新的唯一来源：服务器 data 目录的 Script.pvf（服主自行替换文件）
	pvfChannelPath      = "data/pvf-channel.json"               // PVF 下载渠道配置
	serverInfoPath      = "data/server-info.json"               // 服务器信息（登录器顶栏名称等）
	announcementTimeFmt = "2006-01-02 15:04"

	// 公告富文本配图：服主在 5051 直接上传，正文里以相对 URL 引用。
	// 存相对地址而非绝对地址，避免服主在 localhost 后台编辑时把外链写成内网地址。
	announcementImgDir      = "data/announcement-images"
	announcementImgURLBase  = "/api/launcher/announcement/image?f="
	announcementImgMaxBytes = 5 << 20 // 单张上限 5MB
	announcementBodyMaxRune = 120000  // 正文上限（含 HTML 标签）
)

var (
	annMu       sync.Mutex
	launcherMu  sync.Mutex
	annTimeLays = []string{announcementTimeFmt, "2006-01-02T15:04", time.RFC3339}
)

// ---------- 存取 ----------

func atomicWriteJSON(path string, v any) error {
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return err
	}
	raw, err := json.MarshalIndent(v, "", "  ")
	if err != nil {
		return err
	}
	tmp := path + ".tmp"
	if err := os.WriteFile(tmp, append(raw, '\n'), 0o644); err != nil {
		return err
	}
	return os.Rename(tmp, path)
}

func loadAnnouncements() announcementsDoc {
	var doc announcementsDoc
	raw, err := os.ReadFile(announcementsPath)
	if err != nil {
		if !os.IsNotExist(err) {
			log.Printf("[launcher-admin] 公告文件读取失败，按空列表处理：%v", err)
		}
		return doc
	}
	if err := json.Unmarshal(raw, &doc); err != nil {
		log.Printf("[launcher-admin] 公告文件损坏，按空列表处理：%v", err)
		return announcementsDoc{}
	}
	return doc
}

func loadLauncherMeta() launcherMeta {
	var m launcherMeta
	if raw, err := os.ReadFile(launcherReleasePath); err == nil {
		_ = json.Unmarshal(raw, &m) // 旧格式（current/history）解析后字段为空值，按未定义处理
	}
	return m
}

func loadDlChannel(path string) dlChannel {
	var c dlChannel
	if raw, err := os.ReadFile(path); err == nil {
		_ = json.Unmarshal(raw, &c)
	}
	return c
}

// normalizeChannel 校验渠道配置：返回规范化后的渠道与地址，非法时 ok=false。
func normalizeChannel(ch, customURL string) (string, string, bool) {
	ch = strings.ToLower(strings.TrimSpace(ch))
	if ch == "" {
		ch = "server"
	}
	if ch != "server" && ch != "custom" {
		return "", "", false
	}
	customURL = strings.TrimSpace(customURL)
	if ch == "custom" && !strings.HasPrefix(customURL, "http://") && !strings.HasPrefix(customURL, "https://") {
		return "", "", false
	}
	if ch == "server" {
		customURL = ""
	}
	return ch, customURL, true
}

func parseAnnTime(s string) (time.Time, bool) {
	s = strings.TrimSpace(s)
	if s == "" {
		return time.Time{}, false
	}
	for _, lay := range annTimeLays {
		if t, err := time.ParseInLocation(lay, s, time.Local); err == nil {
			return t, true
		}
	}
	return time.Time{}, false
}

func nowStr() string { return time.Now().Format(announcementTimeFmt) }

func validAnnCategory(c string) bool {
	switch c {
	case "event", "hot", "new", "normal":
		return true
	}
	return false
}

func validAnnStatus(s string) bool {
	switch s {
	case "published", "draft", "offline":
		return true
	}
	return false
}

// publishedAnnouncements 返回「已发布、在生效期内」的公告，按 publish_at 倒序。
func publishedAnnouncements() []announcementItem {
	doc := loadAnnouncements()
	now := time.Now()
	var out []announcementItem
	for _, it := range doc.Items {
		if it.Status != "published" {
			continue
		}
		if pt, ok := parseAnnTime(it.PublishAt); ok && pt.After(now) {
			continue
		}
		if et, ok := parseAnnTime(it.ExpireAt); ok && !et.After(now) {
			continue
		}
		out = append(out, it)
	}
	sort.SliceStable(out, func(i, j int) bool {
		ti, _ := parseAnnTime(out[i].PublishAt)
		tj, _ := parseAnnTime(out[j].PublishAt)
		return ti.After(tj)
	})
	return out
}

// latestPublishedAnnouncement 给旧版登录器的兼容拼接内容。
func latestPublishedAnnouncement() (string, bool) {
	list := publishedAnnouncements()
	if len(list) == 0 {
		return "", false
	}
	it := list[0]
	content := strings.TrimSpace(it.Title)
	if b := strings.TrimSpace(it.Body); b != "" {
		if content != "" {
			content += "\n\n"
		}
		content += b
	}
	return content, true
}

// ---------- 工具 ----------

// sanitizeVersion 清洗手动定义的版本号（仅允许字母/数字/./-/_）。
func sanitizeVersion(v string) string {
	v = strings.TrimSpace(v)
	var b strings.Builder
	for _, r := range v {
		if r >= 'a' && r <= 'z' || r >= 'A' && r <= 'Z' || r >= '0' && r <= '9' || r == '.' || r == '-' || r == '_' {
			b.WriteRune(r)
		}
	}
	out := strings.Trim(b.String(), ".")
	if out == "" || out == ".." {
		return ""
	}
	return out
}

// serveReleaseFile 以文件流形式返回分发文件（带 Content-Length / Range）。
func serveReleaseFile(w http.ResponseWriter, r *http.Request, rel string, name string) {
	if rel == "" {
		writeErr(w, http.StatusNotFound, "暂无分发文件")
		return
	}
	f, err := os.Open(rel)
	if err != nil {
		writeErr(w, http.StatusNotFound, "分发文件不存在：%v", err)
		return
	}
	defer f.Close()
	fi, err := f.Stat()
	if err != nil {
		writeErr(w, http.StatusInternalServerError, "读取分发文件信息失败：%v", err)
		return
	}
	w.Header().Set("Cache-Control", "no-store")
	http.ServeContent(w, r, name, fi.ModTime(), f)
}

// ---------- 公告：公开 API ----------

func (s *server) handleAnnouncementsPublic(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	list := publishedAnnouncements()
	out := make([]announcementItem, 0, len(list))
	for _, it := range list {
		out = append(out, announcementItem{
			ID: it.ID, Category: it.Category, Title: it.Title, Body: it.Body, PublishAt: it.PublishAt,
		})
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "announcements": out})
}

// ---------- 公告：管理 API ----------

func (s *server) handleAnnouncementAdminList(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	annMu.Lock()
	defer annMu.Unlock()
	doc := loadAnnouncements()
	sort.SliceStable(doc.Items, func(i, j int) bool { return doc.Items[i].ID > doc.Items[j].ID })
	launcherJSON(w, 200, map[string]any{"ok": true, "items": doc.Items})
}

func (s *server) handleAnnouncementAdminSave(w http.ResponseWriter, r *http.Request) {
	var req struct {
		ID        int64  `json:"id"`
		Category  string `json:"category"`
		Title     string `json:"title"`
		Body      string `json:"body"`
		Status    string `json:"status"`
		PublishAt string `json:"publish_at"`
		ExpireAt  string `json:"expire_at"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	req.Category = strings.TrimSpace(req.Category)
	req.Title = strings.TrimSpace(req.Title)
	if !validAnnCategory(req.Category) {
		writeErr(w, 400, "公告分类必须是 event/hot/new/normal")
		return
	}
	if req.Title == "" {
		writeErr(w, 400, "公告标题不能为空")
		return
	}
	if len([]rune(req.Title)) > 120 {
		writeErr(w, 400, "公告标题过长（≤120 字）")
		return
	}
	// 正文支持富文本 HTML（登录器按白名单渲染），仅做长度保护
	req.Body = strings.TrimSpace(req.Body)
	if len([]rune(req.Body)) > announcementBodyMaxRune {
		writeErr(w, 400, "公告正文过长（≤%d 字，含 HTML 标签）", announcementBodyMaxRune)
		return
	}
	if req.Status == "" {
		req.Status = "draft"
	}
	if !validAnnStatus(req.Status) {
		writeErr(w, 400, "公告状态必须是 published/draft/offline")
		return
	}
	if req.PublishAt != "" {
		if _, ok := parseAnnTime(req.PublishAt); !ok {
			writeErr(w, 400, "生效时间格式应为 2006-01-02 15:04")
			return
		}
	}
	if req.ExpireAt != "" {
		if _, ok := parseAnnTime(req.ExpireAt); !ok {
			writeErr(w, 400, "失效时间格式应为 2006-01-02 15:04")
			return
		}
	}
	sess := sessionFromCtx(r.Context())
	annMu.Lock()
	defer annMu.Unlock()
	doc := loadAnnouncements()
	if req.ID > 0 {
		found := false
		for i := range doc.Items {
			if doc.Items[i].ID == req.ID {
				doc.Items[i].Category = req.Category
				doc.Items[i].Title = req.Title
				doc.Items[i].Body = req.Body
				doc.Items[i].Status = req.Status
				doc.Items[i].PublishAt = strings.TrimSpace(req.PublishAt)
				doc.Items[i].ExpireAt = strings.TrimSpace(req.ExpireAt)
				doc.Items[i].UpdatedAt = nowStr()
				doc.Items[i].UpdatedBy = sess.Username
				found = true
				break
			}
		}
		if !found {
			writeErr(w, 404, "公告不存在：%d", req.ID)
			return
		}
	} else {
		var maxID int64
		for _, it := range doc.Items {
			if it.ID > maxID {
				maxID = it.ID
			}
		}
		doc.Items = append(doc.Items, announcementItem{
			ID: maxID + 1, Category: req.Category, Title: req.Title, Body: req.Body,
			Status: req.Status, PublishAt: strings.TrimSpace(req.PublishAt),
			ExpireAt: strings.TrimSpace(req.ExpireAt), UpdatedAt: nowStr(), UpdatedBy: sess.Username,
		})
	}
	if err := atomicWriteJSON(announcementsPath, doc); err != nil {
		writeErr(w, 500, "保存公告失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "公告已保存"})
}

func (s *server) handleAnnouncementAdminStatus(w http.ResponseWriter, r *http.Request) {
	var req struct {
		ID     int64  `json:"id"`
		Status string `json:"status"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if !validAnnStatus(req.Status) {
		writeErr(w, 400, "公告状态必须是 published/draft/offline")
		return
	}
	sess := sessionFromCtx(r.Context())
	annMu.Lock()
	defer annMu.Unlock()
	doc := loadAnnouncements()
	found := false
	for i := range doc.Items {
		if doc.Items[i].ID == req.ID {
			doc.Items[i].Status = req.Status
			doc.Items[i].UpdatedAt = nowStr()
			doc.Items[i].UpdatedBy = sess.Username
			found = true
			break
		}
	}
	if !found {
		writeErr(w, 404, "公告不存在：%d", req.ID)
		return
	}
	if err := atomicWriteJSON(announcementsPath, doc); err != nil {
		writeErr(w, 500, "保存公告失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "状态已更新"})
}

func (s *server) handleAnnouncementAdminDelete(w http.ResponseWriter, r *http.Request) {
	var req struct {
		ID int64 `json:"id"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	annMu.Lock()
	defer annMu.Unlock()
	doc := loadAnnouncements()
	kept := doc.Items[:0]
	found := false
	for _, it := range doc.Items {
		if it.ID == req.ID {
			found = true
			continue
		}
		kept = append(kept, it)
	}
	if !found {
		writeErr(w, 404, "公告不存在：%d", req.ID)
		return
	}
	doc.Items = kept
	if err := atomicWriteJSON(announcementsPath, doc); err != nil {
		writeErr(w, 500, "删除公告失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "公告已删除"})
}

// ---------- 公告富文本配图 ----------

// allowedAnnImageExt 公告配图白名单（只放图片，绝不允许脚本/可执行文件落盘）。
var allowedAnnImageExt = map[string]bool{
	".png": true, ".jpg": true, ".jpeg": true, ".gif": true, ".webp": true, ".bmp": true,
}

// handleAnnouncementImageUpload 公告配图上传（multipart，字段名 file，scope=announcement）。
// 返回相对 URL（announcementImgURLBase + 文件名），登录器渲染时按服务器地址拼成绝对地址。
func (s *server) handleAnnouncementImageUpload(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 POST")
		return
	}
	if err := r.ParseMultipartForm(announcementImgMaxBytes + (1 << 20)); err != nil {
		writeErr(w, 400, "上传内容解析失败：%v", err)
		return
	}
	f, hdr, err := r.FormFile("file")
	if err != nil {
		writeErr(w, 400, "未收到图片文件（字段名 file）")
		return
	}
	defer f.Close()
	ext := strings.ToLower(filepath.Ext(hdr.Filename))
	if !allowedAnnImageExt[ext] {
		writeErr(w, 400, "仅支持 png/jpg/jpeg/gif/webp/bmp 图片")
		return
	}
	data, err := io.ReadAll(io.LimitReader(f, announcementImgMaxBytes+1))
	if err != nil {
		writeErr(w, 400, "读取上传内容失败：%v", err)
		return
	}
	if len(data) == 0 {
		writeErr(w, 400, "图片内容为空")
		return
	}
	if len(data) > announcementImgMaxBytes {
		writeErr(w, 400, "图片过大（≤%d MB）", announcementImgMaxBytes>>20)
		return
	}
	if err := os.MkdirAll(announcementImgDir, 0o755); err != nil {
		writeErr(w, 500, "创建配图目录失败：%v", err)
		return
	}
	sum := md5.Sum(data)
	name := time.Now().Format("20060102") + "-" + hex.EncodeToString(sum[:])[:12] + ext
	if err := os.WriteFile(filepath.Join(announcementImgDir, name), data, 0o644); err != nil {
		writeErr(w, 500, "保存配图失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{
		"ok":   true,
		"url":  announcementImgURLBase + name,
		"size": len(data),
	})
}

// handleAnnouncementImageGet 公告配图读取（公开，登录器与玩家浏览器直接加载）。
func (s *server) handleAnnouncementImageGet(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	// 只取文件名本体，杜绝 ../ 之类的目录逃逸
	name := filepath.Base(strings.TrimSpace(r.URL.Query().Get("f")))
	if name == "" || name == "." || name == ".." || !allowedAnnImageExt[strings.ToLower(filepath.Ext(name))] {
		writeErr(w, 404, "配图不存在")
		return
	}
	f, err := os.Open(filepath.Join(announcementImgDir, name))
	if err != nil {
		writeErr(w, 404, "配图不存在")
		return
	}
	defer f.Close()
	fi, err := f.Stat()
	if err != nil || fi.IsDir() {
		writeErr(w, 404, "配图不存在")
		return
	}
	w.Header().Set("Cache-Control", "public, max-age=86400")
	http.ServeContent(w, r, name, fi.ModTime(), f)
}

// ---------- 登录器自更新（直读 data/launcher/DFOplayer.exe，无网页上传） ----------
//
// 发布方式：服主把新版登录器以 DFOplayer.exe 命名放到服务器 data\launcher\ 目录即完成发布。
// 版本号优先取后台手动定义值，未定义时自动读取 exe 文件属性（VERSIONINFO）。
// MD5/大小按（大小, 修改时间）缓存，文件未变动时不重复全量计算。

// launcherExeInfo data/launcher/DFOplayer.exe 的分发信息。
type launcherExeInfo struct {
	Version   string `json:"version"` // 自动读取的 exe 文件属性版本（VERSIONINFO）
	MD5       string `json:"md5"`
	Size      int64  `json:"size"`
	UpdatedAt string `json:"updated_at"`
	Path      string `json:"path"`
}

var (
	exeCacheMu  sync.Mutex
	exeCacheKey string // "<size>|<mtimeUnixNano>"
	exeCacheMD5 string
)

// currentLauncherExe 读取登录器本体分发信息；文件不存在时返回 nil。
func currentLauncherExe() *launcherExeInfo {
	fi, err := os.Stat(launcherExeRel)
	if err != nil {
		return nil
	}
	key := fmt.Sprintf("%d|%d", fi.Size(), fi.ModTime().UnixNano())
	exeCacheMu.Lock()
	if key == exeCacheKey && exeCacheMD5 != "" {
		md5hex := exeCacheMD5
		exeCacheMu.Unlock()
		return newLauncherExeInfo(fi, md5hex)
	}
	exeCacheMu.Unlock()

	f, err := os.Open(launcherExeRel)
	if err != nil {
		return nil
	}
	h := md5.New()
	_, cpErr := io.Copy(h, f)
	f.Close()
	if cpErr != nil {
		log.Printf("[launcher-admin] 登录器 MD5 计算失败：%v", cpErr)
		return nil
	}
	md5hex := hex.EncodeToString(h.Sum(nil))
	exeCacheMu.Lock()
	exeCacheKey, exeCacheMD5 = key, md5hex
	exeCacheMu.Unlock()
	return newLauncherExeInfo(fi, md5hex)
}

func newLauncherExeInfo(fi os.FileInfo, md5hex string) *launcherExeInfo {
	return &launcherExeInfo{
		Version:   exeFileVersion(launcherExeRel),
		MD5:       md5hex,
		Size:      fi.Size(),
		UpdatedAt: fi.ModTime().Format(announcementTimeFmt),
		Path:      launcherExeRel,
	}
}

func (s *server) handleSelfUpdateCheck(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	if skipClientVersionChecks() {
		launcherJSON(w, 200, map[string]any{"ok": true, "version": "", "md5": "", "size": int64(0), "url": "", "force": false, "check_skipped": true})
		return
	}
	meta := loadLauncherMeta()
	resp := map[string]any{
		"ok": true, "version": "", "md5": "", "size": int64(0),
		"notes": meta.Notes, "updated_at": "", "url": "", "source": "server-direct",
		"force": meta.forceUpdateEnabled(),
	}
	if info := currentLauncherExe(); info != nil {
		version := meta.Version
		if version == "" {
			version = info.Version
		}
		resp["version"], resp["md5"], resp["size"], resp["updated_at"] = version, info.MD5, info.Size, info.UpdatedAt
		if meta.Channel == "custom" && meta.CustomURL != "" {
			resp["url"], resp["source"] = meta.CustomURL, "custom-url"
		} else {
			resp["url"] = "/api/launcher/self-update/download"
		}
	}
	launcherJSON(w, 200, resp)
}

func (s *server) handleSelfUpdateDownload(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	if _, err := os.Stat(launcherExeRel); err != nil {
		writeErr(w, http.StatusNotFound, "服务器 data\\launcher 目录暂无 DFOplayer.exe")
		return
	}
	serveReleaseFile(w, r, launcherExeRel, "DFOplayer.exe")
}

func (s *server) handleSelfUpdateAdmin(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "current": currentLauncherExe(), "meta": loadLauncherMeta()})
}

// handleSelfUpdateMetaSave 保存版本号（手动定义）/ 更新说明 / 下载渠道 / 强制校验开关。
func (s *server) handleSelfUpdateMetaSave(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Version   string `json:"version"`
		Notes     string `json:"notes"`
		Channel   string `json:"channel"`
		CustomURL string `json:"custom_url"`
		Force     *bool  `json:"force_update"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	ch, url, ok := normalizeChannel(req.Channel, req.CustomURL)
	if !ok {
		writeErr(w, http.StatusBadRequest, "下载渠道配置无效：渠道须为 server/custom，自定义链接须以 http:// 或 https:// 开头")
		return
	}
	launcherMu.Lock()
	defer launcherMu.Unlock()
	m := loadLauncherMeta()
	m.Version = sanitizeVersion(req.Version)
	m.Notes = strings.TrimSpace(req.Notes)
	m.Channel, m.CustomURL = ch, url
	if req.Force != nil {
		m.ForceUpdate = req.Force
	}
	if err := atomicWriteJSON(launcherReleasePath, m); err != nil {
		writeErr(w, http.StatusInternalServerError, "保存登录器分发设置失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "登录器分发设置已保存"})
}

// ---------- PVF 更新（直读服务器 data/Script.pvf，无网页发布） ----------
//
// 更新方式：服主自行把新版 Script.pvf 替换到服务器 data 目录（与游戏服务端同一份文件），
// 下面这组接口只负责把该文件的版本信息（MD5/大小/修改时间）报给登录器并提供下载。
// MD5 按（大小, 修改时间）缓存，文件未变动时不重复全量计算。

// pvfFileInfo data/Script.pvf 的分发信息。
type pvfFileInfo struct {
	Version   string `json:"version"`    // 由文件修改时间生成，如 20261020-1504
	MD5       string `json:"md5"`
	Size      int64  `json:"size"`
	UpdatedAt string `json:"updated_at"` // 修改时间，展示用
	Path      string `json:"path"`       // 相对运行目录，展示用
}

var (
	pvfCacheMu  sync.Mutex
	pvfCacheKey string // "<size>|<mtimeUnixNano>"
	pvfCacheMD5 string
)

// serverPVFInfo 读取 data/Script.pvf 的分发信息；文件不存在时返回 nil。
func serverPVFInfo() *pvfFileInfo {
	fi, err := os.Stat(serverPVFRel)
	if err != nil {
		return nil
	}
	key := fmt.Sprintf("%d|%d", fi.Size(), fi.ModTime().UnixNano())
	pvfCacheMu.Lock()
	if key == pvfCacheKey && pvfCacheMD5 != "" {
		md5hex := pvfCacheMD5
		pvfCacheMu.Unlock()
		return newPVFInfo(fi, md5hex)
	}
	pvfCacheMu.Unlock()

	f, err := os.Open(serverPVFRel)
	if err != nil {
		return nil
	}
	h := md5.New()
	_, cpErr := io.Copy(h, f)
	f.Close()
	if cpErr != nil {
		log.Printf("[launcher-admin] PVF MD5 计算失败：%v", cpErr)
		return nil
	}
	md5hex := hex.EncodeToString(h.Sum(nil))
	pvfCacheMu.Lock()
	pvfCacheKey, pvfCacheMD5 = key, md5hex
	pvfCacheMu.Unlock()
	return newPVFInfo(fi, md5hex)
}

func newPVFInfo(fi os.FileInfo, md5hex string) *pvfFileInfo {
	mt := fi.ModTime()
	return &pvfFileInfo{
		Version:   mt.Format("20060102-1504"),
		MD5:       md5hex,
		Size:      fi.Size(),
		UpdatedAt: mt.Format(announcementTimeFmt),
		Path:      serverPVFRel,
	}
}

func (s *server) handlePVFCheck(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	if skipClientVersionChecks() {
		launcherJSON(w, 200, map[string]any{"ok": true, "version": "", "md5": "", "size": int64(0), "url": "", "force": false, "check_skipped": true})
		return
	}
	resp := map[string]any{
		"ok": true, "version": "", "md5": "", "size": int64(0), "url": "", "source": "server-direct",
	}
	if info := serverPVFInfo(); info != nil {
		resp["version"], resp["md5"], resp["size"] = info.Version, info.MD5, info.Size
		// 版本与 MD5 基准始终取自 data\Script.pvf；下载渠道决定玩家从哪里取文件
		// （自定义链接须托管同一份文件或其 zip 压缩包，登录器下载后按 MD5 校验）。
		ch := loadDlChannel(pvfChannelPath)
		resp["force"] = ch.forceCheckEnabled()
		if ch.Channel == "custom" && ch.CustomURL != "" {
			resp["url"], resp["source"] = ch.CustomURL, "custom-url"
		} else {
			resp["url"] = "/api/launcher/pvf/download"
		}
	}
	launcherJSON(w, 200, resp)
}

func (s *server) handlePVFDownload(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	if _, err := os.Stat(serverPVFRel); err != nil {
		writeErr(w, http.StatusNotFound, "服务器 data 目录暂无 Script.pvf")
		return
	}
	serveReleaseFile(w, r, serverPVFRel, "Script.pvf")
}

func (s *server) handlePVFAdmin(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "current": serverPVFInfo(), "channel": loadDlChannel(pvfChannelPath)})
}

// handlePVFChannelSave 保存 PVF 下载渠道（服务器直取 / 自定义下载链接）与强制校验开关。
func (s *server) handlePVFChannelSave(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Channel   string `json:"channel"`
		CustomURL string `json:"custom_url"`
		Force     *bool  `json:"force_check"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	ch, url, ok := normalizeChannel(req.Channel, req.CustomURL)
	if !ok {
		writeErr(w, http.StatusBadRequest, "下载渠道配置无效：渠道须为 server/custom，自定义链接须以 http:// 或 https:// 开头")
		return
	}
	doc := dlChannel{Channel: ch, CustomURL: url, ForceCheck: req.Force}
	if err := atomicWriteJSON(pvfChannelPath, doc); err != nil {
		writeErr(w, http.StatusInternalServerError, "保存 PVF 下载渠道失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "PVF 下载渠道已保存"})
}

// ---------- 服务器信息（登录器顶栏名称等；概览页原 PVF 校验信息已弃用） ----------
//
// PVF 更新现走独立通道（/api/launcher/pvf/check 的 MD5 认证），登录选服的 PVF 校验已废弃，
// 该配置改为存放登录器展示用的服务器信息。

type serverInfoDoc struct {
	Name string `json:"name"`
}

func loadServerInfo() serverInfoDoc {
	var d serverInfoDoc
	if raw, err := os.ReadFile(serverInfoPath); err == nil {
		_ = json.Unmarshal(raw, &d)
	}
	return d
}

func (s *server) handleServerInfoAdmin(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "info": loadServerInfo()})
}

func (s *server) handleServerInfoSave(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Name string `json:"name"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	name := strings.TrimSpace(req.Name)
	if len([]rune(name)) > 60 {
		writeErr(w, http.StatusBadRequest, "服务器名称过长（≤60 字）")
		return
	}
	if err := atomicWriteJSON(serverInfoPath, serverInfoDoc{Name: name}); err != nil {
		writeErr(w, http.StatusInternalServerError, "保存服务器信息失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "服务器信息已保存，登录器下次拉取信息时生效"})
}
