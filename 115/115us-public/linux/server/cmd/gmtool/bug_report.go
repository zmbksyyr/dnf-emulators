// [115US-NEW:bug-report] 二开新增（上游基线无此文件）
package main

// Bug 反馈管理（2026-10-20）：
//
// 玩家通过登录器提交 Bug 反馈（富文本描述 + 截图），服务端落库 SQLite bug_reports 表，
// 截图存 data/bug-screenshots/ 目录。GM 在 5051 后台的「Bug 反馈」选项卡管理。
//
// 核心闭环：
//   GM 标记解决 → 填写解决说明 → 自动生成一条公告（category=normal/published）
//   公告标题基于玩家提交的 title 自动优化（加【修复】前缀），正文 = 解决说明
//   GM 可在前端勾选是否生成公告（默认勾选）
//
// 存储：LauncherStore 复用游戏库 SQLite（同 accounts/cdk_* 表），图片走文件系统。

import (
	"context"
	"crypto/md5"
	"crypto/subtle"
	"encoding/hex"
	"fmt"
	"io"
	"log"
	"net/http"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"time"

	"dfolan/internal/database"
)

// ---------- 常量 ----------

const (
	bugScreenshotDir      = "data/bug-screenshots"
	bugScreenshotURLBase  = "/api/launcher/bug-report/image?f="
	bugScreenshotMaxBytes = 1 << 20 // 1 MB
	bugBodyMaxRune        = 50000
	bugTitleMaxRune       = 100
)

var allowedBugImageExt = map[string]bool{
	".png": true, ".jpg": true, ".jpeg": true, ".gif": true, ".webp": true, ".bmp": true,
}

// ---------- 图片上传 / 读取 ----------

func (s *server) handleBugScreenshotUpload(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 POST")
		return
	}
	if err := r.ParseMultipartForm(bugScreenshotMaxBytes + (1 << 20)); err != nil {
		writeErr(w, 400, "上传解析失败：%v", err)
		return
	}
	f, hdr, err := r.FormFile("screenshot")
	if err != nil {
		writeErr(w, 400, "未收到图片文件（字段名 screenshot）")
		return
	}
	defer f.Close()
	ext := strings.ToLower(filepath.Ext(hdr.Filename))
	if !allowedBugImageExt[ext] {
		writeErr(w, 400, "仅支持 png/jpg/jpeg/gif/webp/bmp 图片")
		return
	}
	data, err := io.ReadAll(io.LimitReader(f, bugScreenshotMaxBytes+1))
	if err != nil {
		writeErr(w, 400, "读取图片失败：%v", err)
		return
	}
	if len(data) == 0 || len(data) > bugScreenshotMaxBytes {
		writeErr(w, 400, "图片为空或超过 1MB")
		return
	}
	if err := os.MkdirAll(bugScreenshotDir, 0o755); err != nil {
		writeErr(w, 500, "创建目录失败：%v", err)
		return
	}
	sum := md5.Sum(data)
	name := time.Now().Format("20060102") + "-" + hex.EncodeToString(sum[:])[:12] + ext
	if err := os.WriteFile(filepath.Join(bugScreenshotDir, name), data, 0o644); err != nil {
		writeErr(w, 500, "保存截图失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{
		"ok":   true,
		"url":  bugScreenshotURLBase + name,
		"file": name,
		"size": len(data),
	})
}

func (s *server) handleBugScreenshotGet(w http.ResponseWriter, r *http.Request) {
	name := filepath.Base(strings.TrimSpace(r.URL.Query().Get("f")))
	if name == "" || !allowedBugImageExt[strings.ToLower(filepath.Ext(name))] {
		writeErr(w, 404, "截图不存在")
		return
	}
	f, err := os.Open(filepath.Join(bugScreenshotDir, name))
	if err != nil {
		writeErr(w, 404, "截图不存在")
		return
	}
	defer f.Close()
	fi, _ := f.Stat()
	w.Header().Set("Cache-Control", "public, max-age=86400")
	http.ServeContent(w, r, name, fi.ModTime(), f)
}

// ---------- Bug 提交（玩家端） ----------

// verifyLauncherAccount 玩家端鉴权：每请求带 username+password，服务端查库验证，
// 绝不信任客户端自报身份。验证通过返回真实 accountID（与 handleCDKLogin 同款模式）。
func (s *server) verifyLauncherAccount(ctx context.Context, username, password string) (int64, bool) {
	id, stored, found, err := s.launcher.FindAccount(ctx, username)
	if err != nil || !found || stored == "" ||
		subtle.ConstantTimeCompare([]byte(stored), []byte(hashLauncherPassword(password))) != 1 {
		return 0, false
	}
	return id, true
}

// handleBugReportSubmit 玩家提交反馈：必须登录（服务端验证账号密码），
// 必须选择出问题的角色，落库用服务端验证得到的真实 accountID。
func (s *server) handleBugReportSubmit(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Username      string `json:"username"`
		Password      string `json:"password"`
		CharacterName string `json:"character_name"`
		Title         string `json:"title"`
		Category      string `json:"category"`
		Severity      string `json:"severity"`
		Body          string `json:"body"`
		Screenshot    string `json:"screenshot"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	req.Title = strings.TrimSpace(req.Title)
	req.Body = strings.TrimSpace(req.Body)
	req.Username = strings.TrimSpace(req.Username)
	req.CharacterName = strings.TrimSpace(req.CharacterName)
	if req.Username == "" || req.Password == "" {
		writeErr(w, 401, "请先登录后再提交反馈")
		return
	}
	accountID, ok := s.verifyLauncherAccount(r.Context(), req.Username, req.Password)
	if !ok {
		writeErr(w, 401, "请先登录后再提交反馈")
		return
	}
	if req.CharacterName == "" {
		writeErr(w, 400, "请选择出问题的角色")
		return
	}
	if req.Title == "" || req.Body == "" {
		writeErr(w, 400, "标题和描述不能为空")
		return
	}
	if len([]rune(req.Title)) > bugTitleMaxRune {
		writeErr(w, 400, "标题过长（≤%d 字）", bugTitleMaxRune)
		return
	}
	if len([]rune(req.Body)) > bugBodyMaxRune {
		writeErr(w, 400, "描述过长（≤%d 字）", bugBodyMaxRune)
		return
	}
	category := normalizeBugCategory(req.Category)
	severity := normalizeBugSeverity(req.Severity)
	screenshot := ""
	if req.Screenshot != "" {
		base := filepath.Base(req.Screenshot)
		if allowedBugImageExt[strings.ToLower(filepath.Ext(base))] {
			screenshot = base
		}
	}
	id, err := s.launcher.CreateBugReport(r.Context(), req.Username, accountID, req.CharacterName,
		req.Title, category, severity, req.Body, screenshot)
	if err != nil {
		writeErr(w, 500, "提交失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "id": id, "message": "反馈已提交，感谢您的帮助！"})
}

// handleBugReportMine 玩家查看自己账号的反馈处理结果（账号隔离：只查自己验证过的 accountID）。
func (s *server) handleBugReportMine(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Username string `json:"username"`
		Password string `json:"password"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	req.Username = strings.TrimSpace(req.Username)
	if req.Username == "" || req.Password == "" {
		writeErr(w, 401, "请先登录后再查看反馈")
		return
	}
	accountID, ok := s.verifyLauncherAccount(r.Context(), req.Username, req.Password)
	if !ok {
		writeErr(w, 401, "请先登录后再查看反馈")
		return
	}
	items, err := s.launcher.ListBugReportsByAccount(r.Context(), accountID, 50)
	if err != nil {
		writeErr(w, 500, "读取反馈失败：%v", err)
		return
	}
	if items == nil {
		items = []database.BugReport{}
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "items": items})
}

func normalizeBugCategory(c string) string {
	c = strings.ToLower(strings.TrimSpace(c))
	switch c {
	case "suggestion", "question", "feature":
		return c
	}
	return "bug"
}

func normalizeBugSeverity(s string) string {
	s = strings.ToLower(strings.TrimSpace(s))
	switch s {
	case "low", "high", "critical":
		return s
	}
	return "medium"
}

// ---------- GM 管理 ----------

func (s *server) handleBugReportList(w http.ResponseWriter, r *http.Request) {
	q := r.URL.Query()
	status, category, severity, keyword := q.Get("status"), q.Get("category"), q.Get("severity"), q.Get("keyword")
	page, _ := strconv.Atoi(q.Get("page"))
	size, _ := strconv.Atoi(q.Get("size"))
	list, total, err := s.launcher.ListBugReports(r.Context(), status, category, severity, keyword, page, size)
	if err != nil {
		writeErr(w, 500, "%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "items": list, "total": total, "page": page, "size": size})
}

func (s *server) handleBugReportStats(w http.ResponseWriter, r *http.Request) {
	stats, err := s.launcher.GetBugReportStats(r.Context())
	if err != nil {
		writeErr(w, 500, "%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "stats": stats})
}

func (s *server) handleBugReportDetail(w http.ResponseWriter, r *http.Request) {
	id, err := strconv.ParseInt(strings.TrimSpace(r.URL.Query().Get("id")), 10, 64)
	if err != nil || id <= 0 {
		writeErr(w, 400, "id 无效")
		return
	}
	rep, err := s.launcher.GetBugReport(r.Context(), id)
	if err != nil {
		writeErr(w, 404, "%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "report": rep})
}

// handleBugReportResolve 标记解决 / 关闭。
// 请求体：{id, resolution, status, publish_announcement}
//   publish_announcement=true 且 status=resolved 时，自动生成一条公告（category=new, status=published）
//   公告标题基于玩家 title 自动优化，正文=resolution
//   publish_announcement=false 或 status=closed 时不生成公告
func (s *server) handleBugReportResolve(w http.ResponseWriter, r *http.Request) {
	var req struct {
		ID                 int64  `json:"id"`
		Resolution         string `json:"resolution"`
		Status             string `json:"status"` // resolved | closed
		PublishAnnouncement bool  `json:"publish_announcement"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	req.Resolution = strings.TrimSpace(req.Resolution)
	req.Status = strings.TrimSpace(req.Status)
	if req.ID <= 0 {
		writeErr(w, 400, "id 无效")
		return
	}
	if req.Resolution == "" {
		writeErr(w, 400, "请填写解决说明（将作为更新记录保存）")
		return
	}
	if req.Status != "resolved" && req.Status != "closed" {
		writeErr(w, 400, "status 必须是 resolved 或 closed")
		return
	}
	sess := sessionFromCtx(r.Context())

	// 读取报告原标题用于公告生成
	rep, err := s.launcher.GetBugReport(r.Context(), req.ID)
	if err != nil {
		writeErr(w, 404, "%v", err)
		return
	}

	// 更新状态
	if err := s.launcher.ResolveBugReport(r.Context(), req.ID, req.Resolution, sess.Username, req.Status); err != nil {
		writeErr(w, 500, "%v", err)
		return
	}

	// 自动生成公告（仅 resolved + 勾选）
	var annID int64
	if req.Status == "resolved" && req.PublishAnnouncement {
		annID, err = autoPublishBugAnnouncement(rep, req.Resolution, sess.Username)
		if err != nil {
			log.Printf("[bug-report] 自动生成公告失败（不影响解决记录）：%v", err)
		}
	}

	resp := map[string]any{"ok": true, "message": "已更新"}
	if annID > 0 {
		resp["announcement_id"] = annID
		resp["announcement_message"] = "已自动发布公告 #gm-" + strconv.FormatInt(annID, 10)
	}
	launcherJSON(w, 200, resp)
}

// autoPublishBugAnnouncement 根据 Bug 报告和解决说明生成一条公告。
// - category：bug 用 normal；suggestion/feature 用 event；question 用 normal
// - status：published（直接发布）
// - title：基于玩家 title 自动优化，加【修复】/【更新】前缀
// - body：解决说明（HTML 直接用玩家写的富文本，纯文本则包 <p>）
func autoPublishBugAnnouncement(rep *database.BugReport, resolution, resolvedBy string) (int64, error) {
	category := "normal"
	switch rep.Category {
	case "suggestion", "feature":
		category = "event"
	case "question":
		category = "normal"
	case "bug":
		category = "normal"
	}

	// 自动优化标题：加【修复】前缀，限制长度
	rawTitle := strings.TrimSpace(rep.Title)
	var title string
	switch rep.Category {
	case "bug":
		title = "【已修复】" + rawTitle
	case "suggestion":
		title = "【已采纳】" + rawTitle
	case "feature":
		title = "【已更新】" + rawTitle
	case "question":
		title = "【说明】" + rawTitle
	default:
		title = "【更新】" + rawTitle
	}
	// 截取到 60 字以内（公告标题上限）
	if len([]rune(title)) > 60 {
		title = string([]rune(title)[:57]) + "..."
	}

	// 正文：检查是否已含 HTML 标签
	body := strings.TrimSpace(resolution)
	if !strings.Contains(body, "<") {
		// 纯文本，换行转 <br>
		body = strings.ReplaceAll(body, "\n", "<br>")
		body = "<p>" + body + "</p>"
	}

	annMu.Lock()
	defer annMu.Unlock()
	doc := loadAnnouncements()
	newID := int64(time.Now().UnixMilli())
	now := nowStr()
	// 公告正文附加来源链接（引导玩家知道是 Bug 反馈闭环）
	body += fmt.Sprintf(`<p style="color:#888;font-size:12px;margin-top:12px">— 来自玩家 Bug 反馈 #%d · 处理人 %s</p>`, rep.ID, resolvedBy)
	item := announcementItem{
		ID:        newID,
		Category:  category,
		Title:     title,
		Body:      body,
		Status:    "published",
		PublishAt: now,
		UpdatedAt: now,
		UpdatedBy: resolvedBy,
	}
	// 插到最前
	doc.Items = append([]announcementItem{item}, doc.Items...)
	if err := atomicWriteJSON(announcementsPath, doc); err != nil {
		return 0, err
	}
	log.Printf("[bug-report] 自动发布公告 id=%d title=%s", newID, title)
	return newID, nil
}

func (s *server) handleBugReportDelete(w http.ResponseWriter, r *http.Request) {
	var req struct {
		ID int64 `json:"id"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if req.ID <= 0 {
		writeErr(w, 400, "id 无效")
		return
	}
	if err := s.launcher.DeleteBugReport(r.Context(), req.ID); err != nil {
		writeErr(w, 500, "%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "已删除"})
}
