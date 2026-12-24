// [115US-NEW:launcher-admin] 二开新增（上游基线无此文件）
package main

import (
	"context"
	"crypto/rand"
	"crypto/sha256"
	"crypto/subtle"
	"encoding/hex"
	"encoding/json"
	"net"
	"net/http"
	"os"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"sync"
	"time"

	"dfolan/internal/localgm"
)

// ---------- 密码 ----------

func hashLauncherPassword(pw string) string {
	sum := sha256.Sum256([]byte("dfo115us:" + pw))
	return hex.EncodeToString(sum[:])
}

// ---------- session ----------

type gmSession struct {
	Username string
	Scope    string // "*" 为全部；逗号分隔的子集如 "cdk,announcement"
	Expires  time.Time
}

type sessionStore struct {
	mu sync.Mutex
	m  map[string]gmSession
}

func newSessionStore() *sessionStore {
	return &sessionStore{m: make(map[string]gmSession)}
}

func (st *sessionStore) create(username, scope string) string {
	buf := make([]byte, 24)
	_, _ = rand.Read(buf)
	tok := hex.EncodeToString(buf)
	st.mu.Lock()
	st.m[tok] = gmSession{Username: username, Scope: scope, Expires: time.Now().Add(12 * time.Hour)}
	st.mu.Unlock()
	return tok
}

func (st *sessionStore) get(tok string) (gmSession, bool) {
	st.mu.Lock()
	defer st.mu.Unlock()
	s, ok := st.m[tok]
	if !ok || time.Now().After(s.Expires) {
		if ok {
			delete(st.m, tok)
		}
		return gmSession{}, false
	}
	return s, true
}

func (st *sessionStore) drop(tok string) {
	st.mu.Lock()
	delete(st.m, tok)
	st.mu.Unlock()
}

func scopeHas(granted, need string) bool {
	if granted == "*" || need == "" {
		return true
	}
	for _, p := range strings.Split(granted, ",") {
		if strings.TrimSpace(p) == need {
			return true
		}
	}
	return false
}

// ---------- 认证中间件 ----------

type ctxKey int

const ctxSession ctxKey = 0

func (s *server) gmIdentity(r *http.Request) (gmSession, bool) {
	// 1) 兼容旧 token（视为最高权限）
	tok := r.URL.Query().Get("token")
	if tok == "" {
		tok = r.Header.Get("X-GM-Token")
	}
	if s.token != "" && subtle.ConstantTimeCompare([]byte(tok), []byte(s.token)) == 1 {
		return gmSession{Username: "admin", Scope: "*", Expires: time.Now().Add(time.Hour)}, true
	}
	// 2) session cookie
	c, err := r.Cookie("dfo_gm_session")
	if err != nil {
		return gmSession{}, false
	}
	return s.sessions.get(c.Value)
}

func (s *server) gmAuth(scope string, next http.HandlerFunc) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		sess, ok := s.gmIdentity(r)
		if !ok {
			writeErr(w, http.StatusUnauthorized, "未登录或会话已过期")
			return
		}
		if !scopeHas(sess.Scope, scope) {
			writeErr(w, http.StatusForbidden, "无该权限（需要 %s）", scope)
			return
		}
		w.Header().Set("Cache-Control", "no-store")
		ctx := context.WithValue(r.Context(), ctxSession, sess)
		next(w, r.WithContext(ctx))
	}
}

func sessionFromCtx(ctx context.Context) gmSession {
	v, _ := ctx.Value(ctxSession).(gmSession)
	return v
}

// ---------- 工具 ----------

func launcherJSON(w http.ResponseWriter, code int, v any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.WriteHeader(code)
	_ = json.NewEncoder(w).Encode(v)
}

func validUsername(u string) bool {
	if len(u) < 3 || len(u) > 20 {
		return false
	}
	for _, r := range u {
		if !(r >= 'a' && r <= 'z' || r >= 'A' && r <= 'Z' || r >= '0' && r <= '9' || r == '_') {
			return false
		}
	}
	return true
}

// ---------- 路由注册 ----------

func (s *server) registerLauncherRoutes(mux *http.ServeMux) {
	mux.HandleFunc("/api/launcher/admin/check-policy", s.gmAuth("*", s.handleClientCheckPolicy))
	s.registerWardrobeRoutes(mux)
	// 公开
	mux.HandleFunc("/api/launcher", s.handleLauncherInfo)
	mux.HandleFunc("/api/launcher/register", s.handleLauncherRegister)
	mux.HandleFunc("/api/launcher/login", s.handleLauncherLogin)
	mux.HandleFunc("/api/launcher/login/existing", s.handleLauncherExistingLogin)
	mux.HandleFunc("/api/launcher/fame/ranking", s.handleFameRanking)
	mux.HandleFunc("/api/launcher/announcement", s.handleAnnouncementGet) // GET 公开（旧版兼容）
	mux.HandleFunc("/api/launcher/cdk/login", s.handleCDKLogin)
	mux.HandleFunc("/api/launcher/cdk/redeem", s.handleCDKRedeem)
	// 登录器 v0.4.0 新增公开接口：公告列表 / 自更新 / PVF 更新
	mux.HandleFunc("/api/launcher/announcements", s.handleAnnouncementsPublic)
	mux.HandleFunc("/api/launcher/self-update", s.handleSelfUpdateCheck)
	mux.HandleFunc("/api/launcher/self-update/download", s.handleSelfUpdateDownload)
	mux.HandleFunc("/api/launcher/pvf/check", s.handlePVFCheck)
	mux.HandleFunc("/api/launcher/pvf/download", s.handlePVFDownload)
	// 客户端文件完整性管控：登录器比对本地 MD5，不一致则下载基准版本覆盖
	mux.HandleFunc("/api/launcher/client-files/check", s.handleClientFilesCheck)
	mux.HandleFunc("/api/launcher/client-files/download", s.handleClientFilesDownload)
	// 公告富文本配图：公开读取（登录器渲染公告时加载），上传走管理权限
	mux.HandleFunc("/api/launcher/announcement/image", s.handleAnnouncementImageGet)
	mux.HandleFunc("/api/launcher/announcement/image/upload", s.gmAuth("announcement", s.handleAnnouncementImageUpload))
	// Bug 反馈（玩家端公开）
	mux.HandleFunc("/api/launcher/bug-report/image", s.handleBugScreenshotGet)
	mux.HandleFunc("/api/launcher/bug-report/image/upload", s.handleBugScreenshotUpload)
	mux.HandleFunc("/api/launcher/bug-report/submit", s.handleBugReportSubmit)
	mux.HandleFunc("/api/launcher/bug-report/mine", s.handleBugReportMine)

	// 管理
	mux.HandleFunc("/api/account/login", s.handleAccountLogin)
	mux.HandleFunc("/api/launcher/activities", s.gmAuth("activities", s.handleActivitiesGet))
	mux.HandleFunc("/api/launcher/activities/set", s.gmAuth("activities", s.handleActivitiesSet))
	mux.HandleFunc("/api/account/logout", s.gmAuth("", s.handleAccountLogout))
	mux.HandleFunc("/api/account/me", s.gmAuth("", s.handleAccountMe))
	mux.HandleFunc("/api/account/list", s.gmAuth("account", s.handleAccountList))
	mux.HandleFunc("/api/account/grant-gm", s.gmAuth("*", s.handleAccountGrantGM))
	mux.HandleFunc("/api/account/revoke-gm", s.gmAuth("*", s.handleAccountRevokeGM))
	mux.HandleFunc("/api/account/subgms", s.gmAuth("account", s.handleSubGMList))

	mux.HandleFunc("/api/cdk/batches", s.gmAuth("cdk", s.handleCDKBatches))
	mux.HandleFunc("/api/cdk/codes", s.gmAuth("cdk", s.handleCDKCodes))
	mux.HandleFunc("/api/cdk/codes/paged", s.gmAuth("cdk", s.handleCDKCodesPaged))
	mux.HandleFunc("/api/cdk/batch", s.gmAuth("cdk", s.handleCDKBatchDetail))
	mux.HandleFunc("/api/cdk/batch/toggle", s.gmAuth("cdk", s.handleCDKBatchToggle))
	mux.HandleFunc("/api/cdk/batch/delete", s.gmAuth("cdk", s.handleCDKBatchDelete))
	mux.HandleFunc("/api/cdk/batch/append", s.gmAuth("cdk", s.handleCDKBatchAppend))
	mux.HandleFunc("/api/cdk/batch/import", s.gmAuth("cdk", s.handleCDKBatchImport))
	mux.HandleFunc("/api/cdk/batch/export", s.gmAuth("cdk", s.handleCDKBatchExport))
	mux.HandleFunc("/api/cdk/redemptions", s.gmAuth("cdk", s.handleCDKRedemptions))
	mux.HandleFunc("/api/launcher/announcement/set", s.gmAuth("announcement", s.handleAnnouncementSet))
	// 公告列表式管理（v0.4.0 新 UI 使用；scope=announcement 与旧单条公告一致）
	mux.HandleFunc("/api/launcher/announcement/list", s.gmAuth("announcement", s.handleAnnouncementAdminList))
	mux.HandleFunc("/api/launcher/announcement/save", s.gmAuth("announcement", s.handleAnnouncementAdminSave))
	mux.HandleFunc("/api/launcher/announcement/status", s.gmAuth("announcement", s.handleAnnouncementAdminStatus))
	mux.HandleFunc("/api/launcher/announcement/delete", s.gmAuth("announcement", s.handleAnnouncementAdminDelete))
	// 登录器自更新 / PVF 更新管理（均直读服务器文件，无网页上传发布）
	mux.HandleFunc("/api/launcher/admin/selfupdate", s.gmAuth("launcher-update", s.handleSelfUpdateAdmin))
	mux.HandleFunc("/api/launcher/admin/selfupdate/meta", s.gmAuth("launcher-update", s.handleSelfUpdateMetaSave))
	mux.HandleFunc("/api/launcher/admin/pvf", s.gmAuth("pvf-update", s.handlePVFAdmin))
	mux.HandleFunc("/api/launcher/admin/pvf/channel", s.gmAuth("pvf-update", s.handlePVFChannelSave))
	// 客户端文件完整性管控（scope=client-files）
	mux.HandleFunc("/api/launcher/admin/client-files", s.gmAuth("client-files", s.handleClientFilesAdmin))
	mux.HandleFunc("/api/launcher/admin/client-files/refresh", s.gmAuth("client-files", s.handleClientFilesRefresh))
	mux.HandleFunc("/api/launcher/admin/client-files/policy", s.gmAuth("client-files", s.handleClientFilesPolicySave))
	// 服务器信息（登录器顶栏名称等）
	mux.HandleFunc("/api/launcher/admin/server-info", s.gmAuth("server-info", s.handleServerInfoAdmin))
	mux.HandleFunc("/api/launcher/admin/server-info/save", s.gmAuth("server-info", s.handleServerInfoSave))
	mux.HandleFunc("/api/items", s.gmAuth("", s.handleLauncherItems))
	// 在线角色状态监控（scope=monitor）：经 localgm 桥向 wireprobe 广播采集
	mux.HandleFunc("/api/monitor/online", s.gmAuth("monitor", s.handleMonitorOnline))
	// 日志查询（scope=logs）：白名单只读 runtime 下网关/管理日志（events.jsonl/gmtool.log/gmbridge.log）
	mux.HandleFunc("/api/logs/files", s.gmAuth("logs", s.handleLogFiles))
	mux.HandleFunc("/api/logs/tail", s.gmAuth("logs", s.handleLogTail))
	mux.HandleFunc("/api/logs/query", s.gmAuth("logs", s.handleLogQuery))
	mux.HandleFunc("/api/logs/read", s.gmAuth("logs", s.handleDiagnosticRead))
	mux.HandleFunc("/api/logs/diagnostics", s.gmAuth("logs", s.handleDiagnostics))
	mux.HandleFunc("/api/logs/config", s.gmAuth("logs", s.handleDiagnosticConfig))
	// Bug 反馈管理（scope=bug-report）
	mux.HandleFunc("/api/launcher/admin/bug-reports", s.gmAuth("bug-report", s.handleBugReportList))
	mux.HandleFunc("/api/launcher/admin/bug-report/stats", s.gmAuth("bug-report", s.handleBugReportStats))
	mux.HandleFunc("/api/launcher/admin/bug-report/detail", s.gmAuth("bug-report", s.handleBugReportDetail))
	mux.HandleFunc("/api/launcher/admin/bug-report/resolve", s.gmAuth("bug-report", s.handleBugReportResolve))
	mux.HandleFunc("/api/launcher/admin/bug-report/delete", s.gmAuth("bug-report", s.handleBugReportDelete))

	// GM 工具：账号操作 / 角色编辑 / 点券发放（scope=gmtool）
	mux.HandleFunc("/api/gm/account/find", s.gmAuth("gmtool", s.handleGMAccountFind))
	mux.HandleFunc("/api/gm/account/password", s.gmAuth("gmtool", s.handleGMAccountPassword))
	mux.HandleFunc("/api/gm/account/rename", s.gmAuth("gmtool", s.handleGMAccountRename))
	mux.HandleFunc("/api/gm/characters", s.gmAuth("gmtool", s.handleGMCharacters))
	mux.HandleFunc("/api/gm/character/level", s.gmAuth("gmtool", s.handleGMCharacterLevel))
	mux.HandleFunc("/api/gm/character/gold", s.gmAuth("gmtool", s.handleGMCharacterGold))
	mux.HandleFunc("/api/gm/cera/grant", s.gmAuth("gmtool", s.handleGMCeraGrant))

	// 爆率控制（scope=drop-rate）：读写 configs/drop-rates.json，网关热生效
	mux.HandleFunc("/api/drop-rate", s.gmAuth("drop-rate", s.handleDropRateGet))
	mux.HandleFunc("/api/drop-rate/save", s.gmAuth("drop-rate", s.handleDropRateSave))
	mux.HandleFunc("/api/drop-rate/whitelist", s.gmAuth("drop-rate", s.handleDropRateWhitelistAdd))
	mux.HandleFunc("/api/drop-rate/whitelist/remove", s.gmAuth("drop-rate", s.handleDropRateWhitelistRemove))

	// gmbridge 完整 GM 工具反向代理（可选，由 -gmbridge-target 开启）
	if s.gmbridgeTarget != "" {
		s.registerGMBridgeRoutes(mux)
	} else {
		// 未启用 gmbridge 时给出友好提示页，避免裸 404 无法排障
		mux.HandleFunc("/gm", func(w http.ResponseWriter, r *http.Request) {
			http.Redirect(w, r, "/gm/", http.StatusMovedPermanently)
		})
		mux.HandleFunc("/gm/", s.gmAuth("gmtool", s.handleGMBridgeUnavailable))
	}

	// 现有邮件/角色接口复用（需要认证）
	mux.HandleFunc("/api/characters", s.gmAuth("", s.handleCharacters))
	mux.HandleFunc("/api/mail/list", s.gmAuth("mail", s.handleGMMailList))
	mux.HandleFunc("/api/mail/send", s.gmAuth("mail", s.handleGMMailSend))
	mux.HandleFunc("/api/mail/revoke", s.gmAuth("mail", s.handleGMMailRevoke))
	mux.HandleFunc("/api/vault/send", s.gmAuth("mail", s.handleGMVaultSend))
}

// ---------- Launcher Info ----------

func (s *server) handleLauncherInfo(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	// 服务器状态：尝试探测 wireprobe 7101
	status := "offline"
	if s.launcherPortAlive() {
		status = "online"
	}
	// PVF manifest
	var pvf any
	if b, err := os.ReadFile(s.launcherManifestPath()); err == nil {
		var m any
		if json.Unmarshal(b, &m) == nil {
			pvf = m
		}
	}
	// 当前总在线数：wireprobe 经 localgm 桥暴露 /online-count（5051 与网关同机部署时可用）。
	// 网关未启动、桥描述文件缺失或超时都保持 null，登录器显示 "--"，不影响其他字段。
	var onlineCount any
	if status == "online" && s.dbPath != "" {
		if d, err := localgm.Read(s.dbPath); err == nil {
			ctx, cancel := context.WithTimeout(r.Context(), 1500*time.Millisecond)
			res, err := localgm.Call(ctx, d, &localgm.Request{Path: "/online-count"})
			cancel()
			if err == nil && res.Status == 200 {
				var m map[string]any
				if json.Unmarshal(res.Body, &m) == nil {
					onlineCount = m["online_count"]
				}
			}
		}
	}
	ann, _, annAt, _ := s.launcher.GetAnnouncement(r.Context())
	launcherJSON(w, 200, map[string]any{
		"ok":             true,
		"status":         status,
		"server_time":    time.Now().Format(time.RFC3339),
		"online_count":   onlineCount,
		"pvf":            pvf,
		"announcement":   map[string]any{"content": ann, "updated_at": annAt},
		"server_name":    loadServerInfo().Name,
		"launcher_api":   true,
		"gmpanel_notice": "管理后台请使用 /?panel=1 并登录",
	})
}

func (s *server) launcherPortAlive() bool {
	base := os.Getenv("DFO_GAME_PORT_BASE")
	if base == "" {
		base = "7101"
	}
	host := "127.0.0.1"
	// Only the Windows portable stack advertises a separate game loopback.
	if runtime.GOOS == "windows" && os.Getenv("DFO_LOCAL_GAME_HOST") == "127.0.0.2" {
		host = "127.0.0.2"
	}
	conn, err := net.DialTimeout("tcp", net.JoinHostPort(host, base), 400*time.Millisecond)
	if err != nil {
		return false
	}
	_ = conn.Close()
	return true
}

// ---------- 在线角色状态监控（scope=monitor） ----------

// handleMonitorOnline 返回当前在线角色列表（5051「在线监控」页数据源）。
// 数据链路：gmtool → localgm 桥 → wireprobe /online-list（向每条游戏连接广播采集
// 并聚合）。网关未启动或桥描述文件缺失时返回 available=false + 空表，页面显示提示
// 而不报错，与 /api/launcher 的 online_count 同一降级口径。
func (s *server) handleMonitorOnline(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	unavailable := func(msg string) {
		launcherJSON(w, 200, map[string]any{"ok": true, "available": false, "message": msg, "count": 0, "connections": 0, "players": []any{}})
	}
	if s.dbPath == "" {
		unavailable("未配置存档路径，无法连接网关")
		return
	}
	d, err := localgm.Read(s.dbPath)
	if err != nil {
		unavailable("游戏网关未在线（在线桥不可用）")
		return
	}
	// 广播+聚合需要等每条连接回执（网关侧单连接上限 3 秒），这里给到 10 秒。
	ctx, cancel := context.WithTimeout(r.Context(), 10*time.Second)
	res, err := localgm.Call(ctx, d, &localgm.Request{Path: "/online-list"})
	cancel()
	if err != nil || res.Status != 200 {
		unavailable("游戏网关未在线（在线桥不可用）")
		return
	}
	var body struct {
		Count       int              `json:"count"`
		Connections int              `json:"connections"`
		Players     []map[string]any `json:"players"`
	}
	if json.Unmarshal(res.Body, &body) != nil {
		unavailable("网关回报格式无法解析")
		return
	}
	if body.Players == nil {
		body.Players = []map[string]any{}
	}
	// 填充职业显示名（复用名字表 growtype_name_<n>，与角色列表同一口径）。
	for _, p := range body.Players {
		if prof, ok := p["profession"].(float64); ok {
			p["profession_name"] = s.professionName(int(prof))
		}
	}
	launcherJSON(w, 200, map[string]any{
		"ok":          true,
		"available":   true,
		"count":       body.Count,
		"connections": body.Connections,
		"players":     body.Players,
		"server_time": time.Now().Format("2006-01-02 15:04:05"),
	})
}

func (s *server) launcherManifestPath() string {
	return filepath.Join(s.paths.root, "server", "work", "client-build", "Script.inner.manifest.json")
}

// handleLauncherItems 是 5051 模式的 /api/items：CDK 配置与 GM 工具共享的物品搜索。
// 索引异步加载完成前返回 loading=true；加载完成后按 q 过滤返回前 limit 条。
func (s *server) handleLauncherItems(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	ix := s.itemsIdx.Load()
	if ix == nil {
		launcherJSON(w, 200, map[string]any{"ok": true, "loading": true, "items": []any{}, "count": 0, "message": "物品索引加载中，请稍后重试"})
		return
	}
	q := strings.TrimSpace(r.URL.Query().Get("q"))
	limit := atoiDefault(r.URL.Query().Get("limit"), 50)
	if limit <= 0 || limit > 200 {
		limit = 50
	}
	if q == "" {
		launcherJSON(w, 200, map[string]any{"ok": true, "loading": false, "items": []any{}, "count": 0})
		return
	}
	// 纯数字按 ID 精确匹配优先（前端搜模板 ID 是主路径）
	var items []ItemEntry
	if id, err := strconv.ParseUint(q, 10, 32); err == nil {
		if e, ok := ix.Get(uint32(id)); ok {
			items = append(items, e)
		}
	}
	if len(items) == 0 {
		items = ix.Search(ItemFilter{Q: q, Limit: limit})
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "loading": false, "items": items, "count": len(items)})
}

// ---------- 账号注册/登录 ----------

func (s *server) handleLauncherRegister(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Username string `json:"username"`
		Password string `json:"password"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if !validUsername(req.Username) {
		writeErr(w, 400, "用户名需为 3-20 位字母/数字/下划线")
		return
	}
	if len(req.Password) < 6 {
		writeErr(w, 400, "密码至少 6 位")
		return
	}
	_, _, found, err := s.launcher.FindAccount(r.Context(), req.Username)
	if err != nil {
		writeErr(w, 500, "查询账号失败：%v", err)
		return
	}
	if found {
		writeErr(w, 409, "用户名已存在")
		return
	}
	id, err := s.launcher.CreateLauncherAccount(r.Context(), req.Username, hashLauncherPassword(req.Password))
	if err != nil {
		writeErr(w, 500, "注册失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "account_id": id, "username": req.Username, "message": "注册成功"})
}

// issueLauncherTicket 生成 32 位 hex 进游戏票据（payload 第 5 段 / CMD1 票据段）。
// 与 session token 同源：crypto/rand 16 字节 → hex。
func issueLauncherTicket() (string, error) {
	buf := make([]byte, 16)
	if _, err := rand.Read(buf); err != nil {
		return "", err
	}
	return hex.EncodeToString(buf), nil
}

// signLauncherTicket 在登录成功后签发票据并落库；返回空串表示签发失败。
// 网关已启用票据强校验（2026-10-21，cmd/wireprobe login_identity.go）：签发失败
// 时若放行登录，登录器只能回退 32 个 0，进游戏必被网关拒绝——所以调用点必须在
// 拿到空票据时直接让登录失败，错误前置到登录器界面，而不是放玩家进去再掉线。
func (s *server) signLauncherTicket(ctx context.Context, username string) string {
	ticket, err := issueLauncherTicket()
	if err != nil {
		return ""
	}
	if err := s.launcher.SetAccountTicket(ctx, username, ticket); err != nil {
		return ""
	}
	return ticket
}

func (s *server) handleLauncherLogin(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Username string `json:"username"`
		Password string `json:"password"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if !validUsername(req.Username) || len(req.Password) < 6 {
		writeErr(w, 400, "用户名或密码格式不正确")
		return
	}
	id, stored, found, err := s.launcher.FindAccount(r.Context(), req.Username)
	if err != nil {
		writeErr(w, 500, "查询账号失败：%v", err)
		return
	}
	if !found {
		// 自动注册
		id, err = s.launcher.CreateLauncherAccount(r.Context(), req.Username, hashLauncherPassword(req.Password))
		if err != nil {
			writeErr(w, 500, "自动注册失败：%v", err)
			return
		}
		ticket := s.signLauncherTicket(r.Context(), req.Username)
		if ticket == "" {
			writeErr(w, 500, "进游戏票据签发失败，请重试")
			return
		}
		s.wardrobeLoginReply(w, r, id, req.Username, ticket, true)
		return
	}
	if stored == "" || subtle.ConstantTimeCompare([]byte(stored), []byte(hashLauncherPassword(req.Password))) != 1 {
		writeErr(w, 401, "用户名或密码错误")
		return
	}
	ticket := s.signLauncherTicket(r.Context(), req.Username)
	if ticket == "" {
		writeErr(w, 500, "进游戏票据签发失败，请重试")
		return
	}
	s.wardrobeLoginReply(w, r, id, req.Username, ticket, false)
}

// handleLauncherExistingLogin signs a game ticket without registering an account
// or creating a wardrobe session.
func (s *server) handleLauncherExistingLogin(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Username string `json:"username"`
		Password string `json:"password"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if !validUsername(req.Username) || len(req.Password) < 6 {
		writeErr(w, 400, "用户名或密码格式不正确")
		return
	}
	ctx := r.Context()
	id, stored, found, err := s.launcher.FindAccount(ctx, req.Username)
	if err != nil {
		writeErr(w, 500, "查询账号失败，请重试")
		return
	}
	if !found || stored == "" || subtle.ConstantTimeCompare([]byte(stored), []byte(hashLauncherPassword(req.Password))) != 1 {
		writeErr(w, 401, "用户名或密码错误")
		return
	}
	ticket, err := issueLauncherTicket()
	if err != nil {
		writeErr(w, 500, "进游戏票据签发失败，请重试")
		return
	}
	updated, err := s.launcher.SetVerifiedAccountTicket(ctx, id, req.Username, stored, ticket)
	if err != nil {
		writeErr(w, 500, "进游戏票据签发失败，请重试")
		return
	}
	if !updated {
		writeErr(w, 401, "账号状态已变更，请重新登录")
		return
	}
	w.Header().Set("Cache-Control", "no-store")
	launcherJSON(w, 200, map[string]any{"ok": true, "account_id": id, "username": req.Username, "ticket": ticket})
}

// ---------- GM 管理登录 ----------

func (s *server) handleAccountLogin(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Username string `json:"username"`
		Password string `json:"password"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	// 主 GM：admin + -gm-password / GM_TOOL_PASSWORD
	if req.Username == "admin" && s.gmPassHash != "" &&
		subtle.ConstantTimeCompare([]byte(hashLauncherPassword(req.Password)), []byte(s.gmPassHash)) == 1 {
		tok := s.sessions.create("admin", "*")
		http.SetCookie(w, &http.Cookie{
			Name:     "dfo_gm_session",
			Value:    tok,
			Path:     "/",
			HttpOnly: true,
			Expires:  time.Now().Add(12 * time.Hour),
			SameSite: http.SameSiteLaxMode,
		})
		launcherJSON(w, 200, map[string]any{"ok": true, "username": "admin", "scope": "*"})
		return
	}
	// 子 GM
	pass, scope, active, err := s.launcher.FindSubGM(r.Context(), req.Username)
	if err != nil || !active {
		writeErr(w, 401, "用户名或密码错误")
		return
	}
	if subtle.ConstantTimeCompare([]byte(pass), []byte(hashLauncherPassword(req.Password))) != 1 {
		writeErr(w, 401, "用户名或密码错误")
		return
	}
	tok := s.sessions.create(req.Username, scope)
	http.SetCookie(w, &http.Cookie{
		Name:     "dfo_gm_session",
		Value:    tok,
		Path:     "/",
		HttpOnly: true,
		Expires:  time.Now().Add(12 * time.Hour),
		SameSite: http.SameSiteLaxMode,
	})
	launcherJSON(w, 200, map[string]any{"ok": true, "username": req.Username, "scope": scope})
}

func (s *server) handleAccountLogout(w http.ResponseWriter, r *http.Request) {
	c, err := r.Cookie("dfo_gm_session")
	if err == nil {
		s.sessions.drop(c.Value)
	}
	http.SetCookie(w, &http.Cookie{Name: "dfo_gm_session", Value: "", Path: "/", MaxAge: -1})
	launcherJSON(w, 200, map[string]any{"ok": true})
}

func (s *server) handleAccountMe(w http.ResponseWriter, r *http.Request) {
	sess := sessionFromCtx(r.Context())
	launcherJSON(w, 200, map[string]any{"ok": true, "username": sess.Username, "scope": sess.Scope})
}

// ---------- 账号列表 / 子 GM 授权 ----------

func (s *server) handleAccountList(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	list, err := s.launcher.ListLauncherAccounts(r.Context())
	if err != nil {
		writeErr(w, 500, "读取账号列表失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "accounts": list})
}

func (s *server) handleAccountGrantGM(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Username string `json:"username"`
		Password string `json:"password"`
		Scope    string `json:"scope"` // e.g. "cdk,announcement,mail"
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if !validUsername(req.Username) {
		writeErr(w, 400, "子GM用户名需为 3-20 位字母/数字/下划线")
		return
	}
	// scope=gm-self 是「GM 工具自助」授权：玩家用游戏账号密码在 /gm/ 登录，
	// 不设独立子GM密码，也不能登录 5051 后台。其余 scope 仍需显式密码。
	selfScope := req.Scope == "gm-self"
	if !selfScope && len(req.Password) < 6 {
		writeErr(w, 400, "子GM密码至少 6 位")
		return
	}
	// 检查对应游戏账号是否存在
	_, _, found, err := s.launcher.FindAccount(r.Context(), req.Username)
	if err != nil {
		writeErr(w, 500, "查询账号失败：%v", err)
		return
	}
	if !found {
		writeErr(w, 404, "游戏账号不存在，请先注册")
		return
	}
	sess := sessionFromCtx(r.Context())
	passHash := hashLauncherPassword(req.Password)
	if selfScope {
		// gm-self 不落密码哈希：5051 后台登录永远比对失败，只能走 /gm/ 玩家密码通道
		passHash = ""
	}
	if err := s.launcher.GrantSubGM(r.Context(), req.Username, passHash, req.Scope, sess.Username); err != nil {
		writeErr(w, 500, "授权失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "已授权子GM"})
}

func (s *server) handleAccountRevokeGM(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Username string `json:"username"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if err := s.launcher.RevokeSubGM(r.Context(), req.Username); err != nil {
		writeErr(w, 500, "撤销失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "已撤销子GM"})
}

func (s *server) handleSubGMList(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	list, err := s.launcher.ListSubGMs(r.Context())
	if err != nil {
		writeErr(w, 500, "读取子GM列表失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "subgms": list})
}

// ---------- CDK ----------

func (s *server) handleCDKBatches(w http.ResponseWriter, r *http.Request) {
	if r.Method == http.MethodPost {
		var req cdkBatchCreateReq
		if !dashboardRequest(w, r, http.MethodPost, &req) {
			return
		}
		b, err := req.toBatchDTO()
		if err != nil {
			writeErr(w, 400, "%v", err)
			return
		}
		codes, err := generateCDKCodes(codeSpecOf(b), req.Count)
		if err != nil {
			writeErr(w, 500, "生成码失败：%v", err)
			return
		}
		sess := sessionFromCtx(r.Context())
		id, err := s.launcher.CreateCDKBatch(r.Context(), b, codes, sess.Username)
		if err != nil {
			writeErr(w, 500, "创建批次失败：%v", err)
			return
		}
		launcherJSON(w, 200, map[string]any{"ok": true, "batch_id": id, "count": req.Count, "message": "批次创建成功"})
		return
	}
	// GET
	list, err := s.launcher.ListCDKBatches(r.Context())
	if err != nil {
		writeErr(w, 500, "读取批次失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "batches": list})
}

func (s *server) handleCDKCodes(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	batchID, _ := strconv.ParseInt(r.URL.Query().Get("batch_id"), 10, 64)
	if batchID <= 0 {
		writeErr(w, 400, "batch_id 必须为正整数")
		return
	}
	list, err := s.launcher.ListCDKCodes(r.Context(), batchID)
	if err != nil {
		writeErr(w, 500, "读取码列表失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "codes": list})
}

func (s *server) handleCDKLogin(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Username string `json:"username"`
		Password string `json:"password"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	id, stored, found, err := s.launcher.FindAccount(r.Context(), req.Username)
	if err != nil {
		writeErr(w, 500, "查询账号失败：%v", err)
		return
	}
	if !found || stored == "" || subtle.ConstantTimeCompare([]byte(stored), []byte(hashLauncherPassword(req.Password))) != 1 {
		writeErr(w, 401, "用户名或密码错误")
		return
	}
	chars, err := s.launcher.LauncherCharacters(r.Context(), id)
	if err != nil {
		writeErr(w, 500, "读取角色失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "account_id": id, "characters": chars})
}

func (s *server) handleCDKRedeem(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Username    string `json:"username"`
		Password    string `json:"password"`
		Code        string `json:"code"`
		CharacterID int64  `json:"character_id"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	if req.CharacterID <= 0 {
		writeErr(w, 400, "请选择角色")
		return
	}
	id, stored, found, err := s.launcher.FindAccount(r.Context(), req.Username)
	if err != nil {
		writeErr(w, 500, "查询账号失败：%v", err)
		return
	}
	if !found || stored == "" || subtle.ConstantTimeCompare([]byte(stored), []byte(hashLauncherPassword(req.Password))) != 1 {
		writeErr(w, 401, "用户名或密码错误")
		return
	}
	// 校验角色属于该账号
	chars, err := s.launcher.LauncherCharacters(r.Context(), id)
	if err != nil {
		writeErr(w, 500, "读取角色失败：%v", err)
		return
	}
	var charName string
	for _, c := range chars {
		if c.ID == req.CharacterID {
			charName = c.Name
			break
		}
	}
	if charName == "" {
		writeErr(w, 404, "角色不存在或不属于该账号")
		return
	}
	rewards, err := s.launcher.RedeemCDK(r.Context(), strings.ToUpper(strings.TrimSpace(req.Code)), id, req.CharacterID, charName)
	if err != nil {
		writeErr(w, 400, "兑换失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "character": charName, "rewards": rewards, "message": "兑换成功，奖励已发送至游戏内邮件"})
}

// ---------- 名望排行 ----------

// professionName 复用主 GM 工具的职业名解析（lite 模式下仅有名字表）。
func (s *server) professionName(p int) string { return s.classOf(p) }

func (s *server) handleFameRanking(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	limit, _ := strconv.Atoi(r.URL.Query().Get("limit"))
	if limit <= 0 {
		limit = 100
	}
	profession := -1
	if raw := r.URL.Query().Get("profession"); raw != "" {
		if p, err := strconv.Atoi(raw); err == nil {
			profession = p
		}
	}
	rows, err := s.launcher.FameRanking(r.Context(), limit, profession)
	if err != nil {
		writeErr(w, 500, "读取名望排行失败：%v", err)
		return
	}
	// 填充职业名
	for i := range rows {
		rows[i].ProfessionName = s.professionName(rows[i].Profession)
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "count": len(rows), "ranking": rows})
}

// ---------- 公告 ----------

func (s *server) handleAnnouncementGet(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeErr(w, http.StatusMethodNotAllowed, "仅支持 GET")
		return
	}
	// 优先取公告列表里最新一条已生效公告（标题+正文拼接），兼容旧版登录器；
	// 列表为空时回落到旧的单条公告（SQLite）。
	if content, ok := latestPublishedAnnouncement(); ok {
		launcherJSON(w, 200, map[string]any{"ok": true, "content": content, "updated_by": "", "updated_at": ""})
		return
	}
	content, updatedBy, updatedAt, err := s.launcher.GetAnnouncement(r.Context())
	if err != nil {
		writeErr(w, 500, "读取公告失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "content": content, "updated_by": updatedBy, "updated_at": updatedAt})
}

func (s *server) handleAnnouncementSet(w http.ResponseWriter, r *http.Request) {
	var req struct {
		Content string `json:"content"`
	}
	if !dashboardRequest(w, r, http.MethodPost, &req) {
		return
	}
	sess := sessionFromCtx(r.Context())
	if err := s.launcher.SetAnnouncement(r.Context(), req.Content, sess.Username); err != nil {
		writeErr(w, 500, "保存公告失败：%v", err)
		return
	}
	launcherJSON(w, 200, map[string]any{"ok": true, "message": "公告已更新"})
}
