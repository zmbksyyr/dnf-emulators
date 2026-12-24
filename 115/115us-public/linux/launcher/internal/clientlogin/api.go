// [115US-NEW:clientlogin] 二开新增（上游基线无此文件）
package clientlogin

import (
	"bytes"
	"context"
	"crypto/md5"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"mime/multipart"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"time"
)

// APIClient 是 gmtool /api/launcher/* 的 HTTP 客户端。
// 全部接口走 JSON；超时统一 10s（公告/状态可以短一点，但 MVP 不细分）。
type APIClient struct {
	// Base 是 "http://IP:PORT" 形式，不带尾斜杠。
	Base string
	hc   *http.Client
	// dl 是下载专用客户端：PVF / 登录器本体动辄上百 MB，不设总超时，
	// 只靠每连接空闲超时（Transport 默认）与取消信号止损。
	dl *http.Client
}

// NewAPIClient 按 "IP:PORT" 或 "http://IP:PORT" 形式的地址构造客户端。
// 拒绝空地址，把"未配置服务器"提前到调用方校验。
func NewAPIClient(serverAddr string) (*APIClient, error) {
	addr := strings.TrimSpace(serverAddr)
	if addr == "" {
		return nil, errors.New("服务器地址为空")
	}
	if !strings.HasPrefix(addr, "http://") && !strings.HasPrefix(addr, "https://") {
		addr = "http://" + addr
	}
	addr = strings.TrimRight(addr, "/")
	return &APIClient{
		Base: addr,
		hc: &http.Client{
			Timeout: 10 * time.Second,
		},
		dl: &http.Client{},
	}, nil
}

// apiError 把 gmtool 返回的 {"success":false,"error":"..."} 或 HTTP 非 2xx 转成 Go error。
type apiError struct {
	HTTPCode int
	Message  string
}

func (e *apiError) Error() string {
	if e.HTTPCode > 0 {
		return fmt.Sprintf("%s (HTTP %d)", e.Message, e.HTTPCode)
	}
	return e.Message
}

// do 是底层请求入口：GET 传 nil body；POST 用 JSON 编码 body。
// 返回的 map 已经按 gmtool 风格解包：{"ok":true,...} 直接给数据，{"success":false} 转 error。
func (c *APIClient) do(ctx context.Context, method, path string, body any) (map[string]any, error) {
	var rd io.Reader
	if body != nil {
		buf, err := json.Marshal(body)
		if err != nil {
			return nil, err
		}
		rd = bytes.NewReader(buf)
	}
	req, err := http.NewRequestWithContext(ctx, method, c.Base+path, rd)
	if err != nil {
		return nil, err
	}
	if body != nil {
		req.Header.Set("Content-Type", "application/json")
	}
	resp, err := c.hc.Do(req)
	if err != nil {
		return nil, fmt.Errorf("连不上服务器：%w", err)
	}
	defer resp.Body.Close()
	raw, err := io.ReadAll(resp.Body)
	if err != nil {
		return nil, err
	}
	var m map[string]any
	if len(raw) > 0 {
		if err := json.Unmarshal(raw, &m); err != nil {
			return nil, fmt.Errorf("服务器响应不是 JSON：%v", err)
		}
	}
	// gmtool 两种错误形态：HTTP 非 2xx；或 {"success":false,"error":"..."}
	if resp.StatusCode/100 != 2 {
		msg, _ := m["error"].(string)
		if msg == "" {
			msg = strings.TrimSpace(string(raw))
			if msg == "" {
				msg = "请求失败"
			}
		}
		return nil, &apiError{HTTPCode: resp.StatusCode, Message: msg}
	}
	if v, _ := m["success"].(bool); !v && m["error"] != nil {
		msg, _ := m["error"].(string)
		return nil, &apiError{HTTPCode: resp.StatusCode, Message: msg}
	}
	return m, nil
}

// ---------- 数据模型 ----------

// LauncherInfo 对应 GET /api/launcher 的返回。
type LauncherInfo struct {
	Status         string // "online" / "offline"
	ServerTime     string
	ServerName     string // 服务器信息（5051 后台配置，登录器顶栏展示）
	OnlineCount    any    // wireprobe 未暴露，gmtool 占位 nil
	PVFOK          bool   // 从 pvf 字段非空推出
	PVFSHA256      string // 用于本地 Script.pvf 比对
	Announcement   string
	AnnouncementAt string
}

// LoginResult 对应 POST /api/launcher/login 的返回。
type LoginResult struct {
	WardrobeToken  string `json:"-"`
	AccountID      int64
	Username       string
	AutoRegistered bool
	// Ticket 是登录成功时 gmtool 签发的 32 位 hex 进游戏票据，
	// StartGame 会把它塞进 DFO.exe payload 第 5 段（客户端经 CMD1 原样
	// 上报网关，网关按它绑定每连接账号）。为空时 payload 回退 32 个 0。
	Ticket string
}

// ---------- 公开方法 ----------

// GetInfo 拉服务器状态 + PVF manifest + 公告（三合一接口）。
func (c *APIClient) GetInfo(ctx context.Context) (*LauncherInfo, error) {
	m, err := c.do(ctx, http.MethodGet, "/api/launcher", nil)
	if err != nil {
		return nil, err
	}
	info := &LauncherInfo{}
	info.Status, _ = m["status"].(string)
	info.ServerTime, _ = m["server_time"].(string)
	info.ServerName, _ = m["server_name"].(string)
	info.OnlineCount = m["online_count"]
	if ann, ok := m["announcement"].(map[string]any); ok {
		info.Announcement, _ = ann["content"].(string)
		info.AnnouncementAt, _ = ann["updated_at"].(string)
	}
	// pvf 字段是 Script.inner.manifest.json 的内容（结构见 internal/launcher/innerpvf.go），
	// 外层 Script.pvf 的哈希在 outer.sha256；顶层没有 sha256 字段（2026-10-18 之前误读顶层，
	// 永远拿到空串 → 客户端恒显示"版本不匹配"）。
	if pvf, ok := m["pvf"].(map[string]any); ok {
		info.PVFOK = true
		if outer, ok := pvf["outer"].(map[string]any); ok {
			info.PVFSHA256, _ = outer["sha256"].(string)
		}
		if info.PVFSHA256 == "" {
			info.PVFSHA256, _ = pvf["sha256"].(string)
		}
	}
	return info, nil
}

// Login 登录；用户名不存在时 gmtool 会自动注册（auto_registered=true）。
func (c *APIClient) Login(ctx context.Context, username, password string) (*LoginResult, error) {
	return c.login(ctx, "/api/launcher/login", username, password)
}

// LoginExisting verifies an existing account and issues a game ticket.
func (c *APIClient) LoginExisting(ctx context.Context, username, password string) (*LoginResult, error) {
	return c.login(ctx, "/api/launcher/login/existing", username, password)
}

func (c *APIClient) login(ctx context.Context, route, username, password string) (*LoginResult, error) {
	m, err := c.do(ctx, http.MethodPost, route, map[string]any{
		"username": username,
		"password": password,
	})
	if err != nil {
		return nil, err
	}
	r := &LoginResult{}
	r.Username, _ = m["username"].(string)
	if id, ok := m["account_id"].(float64); ok {
		r.AccountID = int64(id)
	}
	r.AutoRegistered, _ = m["auto_registered"].(bool)
	r.Ticket, _ = m["ticket"].(string)
	r.WardrobeToken, _ = m["wardrobe_token"].(string)
	return r, nil
}

// Register 显式注册；用户名已存在会 409。
func (c *APIClient) Register(ctx context.Context, username, password string) (*LoginResult, error) {
	m, err := c.do(ctx, http.MethodPost, "/api/launcher/register", map[string]any{
		"username": username,
		"password": password,
	})
	if err != nil {
		return nil, err
	}
	r := &LoginResult{}
	r.Username, _ = m["username"].(string)
	if id, ok := m["account_id"].(float64); ok {
		r.AccountID = int64(id)
	}
	return r, nil
}

// ---------- CDK 兑换 ----------

// CDKCharacter 对应 POST /api/launcher/cdk/login 返回的角色条目。
type CDKCharacter struct {
	ID         int64  `json:"id"`
	Name       string `json:"name"`
	Profession int    `json:"profession"`
	Level      int    `json:"level"`
}

// CDKLogin 用账号密码换角色列表（CDK 兑换面板的角色下拉数据源）。
func (c *APIClient) CDKLogin(ctx context.Context, username, password string) ([]CDKCharacter, error) {
	m, err := c.do(ctx, http.MethodPost, "/api/launcher/cdk/login", map[string]any{
		"username": username,
		"password": password,
	})
	if err != nil {
		return nil, err
	}
	var out []CDKCharacter
	if arr, ok := m["characters"].([]any); ok {
		for _, it := range arr {
			cm, ok := it.(map[string]any)
			if !ok {
				continue
			}
			var ch CDKCharacter
			if id, ok := cm["id"].(float64); ok {
				ch.ID = int64(id)
			}
			ch.Name, _ = cm["name"].(string)
			if p, ok := cm["profession"].(float64); ok {
				ch.Profession = int(p)
			}
			if lv, ok := cm["level"].(float64); ok {
				ch.Level = int(lv)
			}
			out = append(out, ch)
		}
	}
	return out, nil
}

// CDKRedeemResult 是兑换成功后的回执。
type CDKRedeemResult struct {
	Character string
	Message   string
	Rewards   []string // "模板IDx数量" 列表，直接展示
}

// CDKRedeem 把 CDK 码兑换到指定角色；奖励经游戏内邮件发放。
func (c *APIClient) CDKRedeem(ctx context.Context, username, password, code string, characterID int64) (*CDKRedeemResult, error) {
	m, err := c.do(ctx, http.MethodPost, "/api/launcher/cdk/redeem", map[string]any{
		"username":     username,
		"password":     password,
		"code":         code,
		"character_id": characterID,
	})
	if err != nil {
		return nil, err
	}
	r := &CDKRedeemResult{}
	r.Character, _ = m["character"].(string)
	r.Message, _ = m["message"].(string)
	if arr, ok := m["rewards"].([]any); ok {
		for _, it := range arr {
			rm, ok := it.(map[string]any)
			if !ok {
				continue
			}
			tpl, _ := rm["template"].(float64)
			amt, _ := rm["amount"].(float64)
			r.Rewards = append(r.Rewards, fmt.Sprintf("%dx%d", int64(tpl), int64(amt)))
		}
	}
	return r, nil
}

// ---------- 公告列表 / 自更新 / PVF 更新（v0.4.0 新 UI） ----------

// Announcement 对应 GET /api/launcher/announcements 的一条公告。
type Announcement struct {
	ID        int64  `json:"id"`
	Category  string `json:"category"` // event|hot|new|normal
	Title     string `json:"title"`
	Body      string `json:"body"`
	PublishAt string `json:"publish_at"`
}

// GetAnnouncements 拉取服务端已生效的公告列表（按 publish_at 倒序）。
func (c *APIClient) GetAnnouncements(ctx context.Context) ([]Announcement, error) {
	m, err := c.do(ctx, http.MethodGet, "/api/launcher/announcements", nil)
	if err != nil {
		return nil, err
	}
	var out []Announcement
	if arr, ok := m["announcements"].([]any); ok {
		for _, it := range arr {
			am, ok := it.(map[string]any)
			if !ok {
				continue
			}
			var a Announcement
			if id, ok := am["id"].(float64); ok {
				a.ID = int64(id)
			}
			a.Category, _ = am["category"].(string)
			a.Title, _ = am["title"].(string)
			a.Body, _ = am["body"].(string)
			a.PublishAt, _ = am["publish_at"].(string)
			out = append(out, a)
		}
	}
	return out, nil
}

// ReleaseInfo 是登录器 / PVF 的分发版本信息（check 接口返回）。
type ReleaseInfo struct {
	Version   string
	MD5       string
	Size      int64
	URL       string // server-direct 时是相对路径（如 /api/launcher/pvf/download），custom-url 时是完整地址
	Source    string // server-direct|custom-url
	CustomURL string
	Notes     string
	UpdatedAt string
	// Force 是 5051 后台的强制校验开关（2026-10-20 新增）：true 时登录器版本/PVF
	// 与服务器不一致将禁止启动游戏。服务端未下发（旧版 gmtool）时默认 true。
	Force        bool
	CheckSkipped bool
}

// parseForce 解析 check 接口的 force 字段：缺省按 true（与 5051 侧缺省策略一致）。
func parseForce(m map[string]any) bool {
	if skipped, _ := m["check_skipped"].(bool); skipped {
		return false
	}
	if v, ok := m["force"].(bool); ok {
		return v
	}
	return true
}

// SelfUpdateCheck 对应 GET /api/launcher/self-update。
func (c *APIClient) SelfUpdateCheck(ctx context.Context) (*ReleaseInfo, error) {
	m, err := c.do(ctx, http.MethodGet, "/api/launcher/self-update", nil)
	if err != nil {
		return nil, err
	}
	r := &ReleaseInfo{}
	r.Version, _ = m["version"].(string)
	r.MD5, _ = m["md5"].(string)
	r.URL, _ = m["url"].(string)
	r.Source, _ = m["source"].(string)
	r.CustomURL, _ = m["custom_url"].(string)
	r.Notes, _ = m["notes"].(string)
	r.UpdatedAt, _ = m["updated_at"].(string)
	if s, ok := m["size"].(float64); ok {
		r.Size = int64(s)
	}
	r.Force = parseForce(m)
	r.CheckSkipped, _ = m["check_skipped"].(bool)
	return r, nil
}

// PVFCheck 对应 GET /api/launcher/pvf/check。
// url 语义：server-direct 时为相对路径（由调用方拼 Base），custom-url 时已是完整地址。
func (c *APIClient) PVFCheck(ctx context.Context) (*ReleaseInfo, error) {
	m, err := c.do(ctx, http.MethodGet, "/api/launcher/pvf/check", nil)
	if err != nil {
		return nil, err
	}
	r := &ReleaseInfo{}
	r.Version, _ = m["version"].(string)
	r.MD5, _ = m["md5"].(string)
	r.URL, _ = m["url"].(string)
	r.Source, _ = m["source"].(string)
	r.CustomURL, _ = m["custom_url"].(string)
	if s, ok := m["size"].(float64); ok {
		r.Size = int64(s)
	}
	r.Force = parseForce(m)
	r.CheckSkipped, _ = m["check_skipped"].(bool)
	return r, nil
}

// ClientFileInfo 对应 GET /api/launcher/client-files/check 返回的单条受控文件。
type ClientFileInfo struct {
	Path string `json:"path"` // 相对客户端目录的路径，如 "DFO.exe" / ".115us-mods/ChineseInputProbe.dll"
	Desc string `json:"desc"`
	MD5  string `json:"md5"`
	Size int64  `json:"size"`
}

// FetchClientFilesCheck 拉取服务器上所有受控客户端文件的基准 MD5 列表。
// 只返回服务器 data\client-files\ 下存在的文件；缺文件的不返回。
// 第二个返回值是 5051 后台的强制校验开关（2026-10-20 新增，缺省 true）。
func (c *APIClient) FetchClientFilesCheck(ctx context.Context) ([]ClientFileInfo, bool, error) {
	m, err := c.do(ctx, http.MethodGet, "/api/launcher/client-files/check", nil)
	if err != nil {
		return nil, true, err
	}
	var out []ClientFileInfo
	if arr, ok := m["files"].([]any); ok {
		for _, it := range arr {
			fm, ok := it.(map[string]any)
			if !ok {
				continue
			}
			var f ClientFileInfo
			f.Path, _ = fm["path"].(string)
			f.Desc, _ = fm["desc"].(string)
			f.MD5, _ = fm["md5"].(string)
			if s, ok := fm["size"].(float64); ok {
				f.Size = int64(s)
			}
			out = append(out, f)
		}
	}
	return out, parseForce(m), nil
}

// DownloadClientFile 下载单条受控文件的基准版本到 destPath。
// urlPath 是 /api/launcher/client-files/download?path=<rel>；先写 .downloading 临时文件，
// 成功后原子改名。返回下载文件的 MD5（与基准比对用）。
func (c *APIClient) DownloadClientFile(ctx context.Context, relPath, destPath string, progress func(pct float64, downloaded, total int64)) (string, error) {
	urlPath := "/api/launcher/client-files/download?path=" + relPath
	return c.DownloadToFile(ctx, urlPath, destPath, progress)
}

// resolveURL 把 check 返回的 url 规整成完整地址：
// 相对路径拼 Base；完整 URL（custom-url 分发）原样。
func (c *APIClient) resolveURL(u string) string {
	u = strings.TrimSpace(u)
	if u == "" {
		return ""
	}
	if strings.HasPrefix(u, "http://") || strings.HasPrefix(u, "https://") {
		return u
	}
	if !strings.HasPrefix(u, "/") {
		u = "/" + u
	}
	return c.Base + u
}

// DownloadToFile 流式下载 url 到 destPath（先写 <dest>.downloading 临时文件，
// 成功后自动改名为 destPath），每收到 ~1% 或每 500ms 通过 progress(pct, downloaded, total) 汇报一次；
// 同时计算 MD5（结果含连字符小写十六进制，与 gmtool 侧一致）。
// total <= 0（服务端未给 Content-Length）时 pct 按 -1 上报，调用方自行降级显示。
// 下载失败时自行清理临时文件，不触碰 destPath 本体。
func (c *APIClient) DownloadToFile(ctx context.Context, urlPath, destPath string, progress func(pct float64, downloaded, total int64)) (string, error) {
	full := c.resolveURL(urlPath)
	if full == "" {
		return "", errors.New("下载地址为空")
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, full, nil)
	if err != nil {
		return "", err
	}
	resp, err := c.dl.Do(req)
	if err != nil {
		return "", fmt.Errorf("连不上下载服务器：%w", err)
	}
	defer resp.Body.Close()
	if resp.StatusCode/100 != 2 {
		return "", fmt.Errorf("下载失败（HTTP %d）", resp.StatusCode)
	}
	if err := os.MkdirAll(filepath.Dir(destPath), 0o755); err != nil {
		return "", err
	}
	tmp := destPath + ".downloading"
	out, err := os.Create(tmp)
	if err != nil {
		return "", err
	}
	hash := md5.New()
	var downloaded int64
	total := resp.ContentLength
	lastEmit := time.Now()
	nextMark := int64(0)
	buf := make([]byte, 512*1024)
	for {
		n, rerr := resp.Body.Read(buf)
		if n > 0 {
			if _, werr := out.Write(buf[:n]); werr != nil {
				out.Close()
				os.Remove(tmp)
				return "", werr
			}
			hash.Write(buf[:n])
			downloaded += int64(n)
			now := time.Now()
			// 汇报节奏：每 1%（有 total 时）或每 500ms 强制一次
			if progress != nil && total > 0 && downloaded >= nextMark {
				progress(float64(downloaded)/float64(total)*100, downloaded, total)
				nextMark = downloaded + total/100 + 1
				lastEmit = now
			} else if progress != nil && now.Sub(lastEmit) > 500*time.Millisecond {
				if total > 0 {
					progress(float64(downloaded)/float64(total)*100, downloaded, total)
				} else {
					progress(-1, downloaded, total)
				}
				lastEmit = now
			}
		}
		if rerr == io.EOF {
			break
		}
		if rerr != nil {
			out.Close()
			os.Remove(tmp)
			return "", fmt.Errorf("下载中断：%w", rerr)
		}
	}
	if err := out.Close(); err != nil {
		os.Remove(tmp)
		return "", err
	}
	// 落盘：把临时文件改名为目标路径（同目录 rename；先清掉可能残留的旧目标）
	_ = os.Remove(destPath)
	if err := os.Rename(tmp, destPath); err != nil {
		os.Remove(tmp)
		return "", fmt.Errorf("下载落盘失败：%w", err)
	}
	if progress != nil {
		if total > 0 {
			progress(100, downloaded, total)
		} else {
			progress(100, downloaded, downloaded)
		}
	}
	return hex.EncodeToString(hash.Sum(nil)), nil
}

// ---------- Bug 反馈 ----------

// BugReportSubmission 玩家提交反馈载荷（账号化 2026-10-20）：
// 服务端用 username+password 二次验证身份，accountID 以服务端验证结果为准，
// 客户端不再自报 account_id，只上报出问题的角色名。
type BugReportSubmission struct {
	Username      string `json:"username"`
	Password      string `json:"password"`
	CharacterName string `json:"character_name"`
	Title         string `json:"title"`
	Category      string `json:"category"`
	Severity      string `json:"severity"`
	Body          string `json:"body"`
	Screenshot    string `json:"screenshot"`
}

type BugReportResult struct {
	ID      int64  `json:"id"`
	Message string `json:"message"`
}

// BugReportItem 玩家端「我的反馈」列表项（只取展示所需字段）。
type BugReportItem struct {
	ID            int64  `json:"id"`
	Title         string `json:"title"`
	Category      string `json:"category"`
	CharacterName string `json:"character_name"`
	Status        string `json:"status"`
	Body          string `json:"body"`
	Resolution    string `json:"resolution"`
	CreatedAt     string `json:"created_at"`
}

type BugScreenshotResult struct {
	URL  string `json:"url"`
	File string `json:"file"`
	Size int    `json:"size"`
}

func (c *APIClient) SubmitBugReport(ctx context.Context, sub *BugReportSubmission) (*BugReportResult, error) {
	m, err := c.do(ctx, http.MethodPost, "/api/launcher/bug-report/submit", sub)
	if err != nil {
		return nil, err
	}
	r := &BugReportResult{}
	if id, ok := m["id"].(float64); ok {
		r.ID = int64(id)
	}
	r.Message, _ = m["message"].(string)
	return r, nil
}

// MyBugReports 拉当前账号自己的反馈处理结果（服务端按账号密码验证后只查本账号）。
func (c *APIClient) MyBugReports(ctx context.Context, username, password string) ([]BugReportItem, error) {
	m, err := c.do(ctx, http.MethodPost, "/api/launcher/bug-report/mine", map[string]any{
		"username": username,
		"password": password,
	})
	if err != nil {
		return nil, err
	}
	raw, _ := m["items"].([]any)
	items := make([]BugReportItem, 0, len(raw))
	for _, it := range raw {
		mm, ok := it.(map[string]any)
		if !ok {
			continue
		}
		var r BugReportItem
		if v, ok := mm["id"].(float64); ok {
			r.ID = int64(v)
		}
		r.Title, _ = mm["title"].(string)
		r.Category, _ = mm["category"].(string)
		r.CharacterName, _ = mm["character_name"].(string)
		r.Status, _ = mm["status"].(string)
		r.Body, _ = mm["body"].(string)
		r.Resolution, _ = mm["resolution"].(string)
		r.CreatedAt, _ = mm["created_at"].(string)
		items = append(items, r)
	}
	return items, nil
}

func (c *APIClient) UploadBugScreenshot(ctx context.Context, filename string, data []byte) (*BugScreenshotResult, error) {
	if len(data) == 0 {
		return nil, errors.New("图片数据为空")
	}
	if len(data) > 1<<20 {
		return nil, errors.New("图片超过 1MB")
	}
	body := &bytes.Buffer{}
	writer := multipart.NewWriter(body)
	part, err := writer.CreateFormFile("screenshot", filename)
	if err != nil {
		return nil, err
	}
	if _, err := part.Write(data); err != nil {
		return nil, err
	}
	if err := writer.Close(); err != nil {
		return nil, err
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodPost, c.Base+"/api/launcher/bug-report/image/upload", body)
	if err != nil {
		return nil, err
	}
	req.Header.Set("Content-Type", writer.FormDataContentType())
	resp, err := c.hc.Do(req)
	if err != nil {
		return nil, fmt.Errorf("连不上服务器：%w", err)
	}
	defer resp.Body.Close()
	raw, err := io.ReadAll(resp.Body)
	if err != nil {
		return nil, err
	}
	var m map[string]any
	if len(raw) > 0 {
		if err := json.Unmarshal(raw, &m); err != nil {
			return nil, fmt.Errorf("服务器响应不是 JSON：%v", err)
		}
	}
	if resp.StatusCode/100 != 2 {
		msg, _ := m["error"].(string)
		if msg == "" {
			msg = strings.TrimSpace(string(raw))
		}
		return nil, &apiError{HTTPCode: resp.StatusCode, Message: msg}
	}
	r := &BugScreenshotResult{}
	r.URL, _ = m["url"].(string)
	r.File, _ = m["file"].(string)
	if s, ok := m["size"].(float64); ok {
		r.Size = int(s)
	}
	return r, nil
}
