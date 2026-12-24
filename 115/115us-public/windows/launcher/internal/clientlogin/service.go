// [115US-NEW:clientlogin] 二开新增（上游基线无此文件）
package clientlogin

import (
	"archive/zip"
	"context"
	"crypto/md5"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"net"
	"net/url"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"sync"
	"syscall"
	"time"
)

// Service 是登录器业务层：向上给 RPC handler 调，向下组合 Config / APIClient / Launcher。
// 并发模型：单实例 + 内部互斥锁。UI 是单窗口，不需要更复杂的并发语义。
type Service struct {
	wardrobe  wardrobeResources
	authEpoch uint64
	mu        sync.Mutex
	exeDir    string
	cfg       Config
	apiCli    *APIClient // 懒构造：ServerAddr 变化时重建
	// lastLogin 是最近一次登录成功的快照，用于 UI 切换"登录前/登录后"视图。
	// 不持久化 token —— MVP 阶段 gmtool 的 launcher 登录是无状态的（不返 token），
	// 每次启动游戏前不再二次校验。
	lastLogin *LoginResult
	// lastPassword 仅内存保存本次登录的密码，用于 CDK 兑换接口的二次验证
	// （gmtool 的 cdk/login、cdk/redeem 都要求账号密码而非票据）。
	// 不落盘、与"记住密码"开关无关；Logout 时清空。
	lastPassword string
	// lastGamePID 是最近一次 StartGame 拉起的 DFO.exe 进程号（仅内存，登录器
	// 重启后归零）。GameProcessStatus 用它检测游戏是否已退出，退出后前端恢复
	// 可登录状态 —— 10.20 玩家反馈：游戏卡死/退出后登录器一直显示「游戏运行中」。
	lastGamePID int
}

// NewService 以 exeDir 为根构建服务；Cfg 错误时会以默认配置兜底并返回错误供 UI 提示。
func NewService(exeDir string) (*Service, error) {
	cfg, err := LoadConfig(exeDir)
	s := &Service{exeDir: exeDir, cfg: cfg}
	if err != nil {
		return s, err
	}
	return s, nil
}

// ExeDir 返回登录器所在目录（供 UI 显示客户端路径推导来源）。
func (s *Service) ExeDir() string { return s.exeDir }

// Snapshot 返回当前配置 + 登录态的只读副本，供 UI 一次性拉取初始状态。
func (s *Service) Snapshot() (Config, *LoginResult) {
	s.mu.Lock()
	defer s.mu.Unlock()
	cfg := s.cfg
	var login *LoginResult
	if s.lastLogin != nil {
		cp := *s.lastLogin
		cp.WardrobeToken = ""
		login = &cp
	}
	return cfg, login
}

// SetServerAddr 更新服务器地址并落盘；返回重建后的客户端（供 UI 立刻去拉状态）。
func (s *Service) SetServerAddr(addr string) error {
	addr = strings.TrimSpace(addr)
	if addr == "" {
		return errors.New("服务器地址不能为空")
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	if addr == s.cfg.ServerAddr {
		return nil
	}
	s.cfg.ServerAddr = addr
	s.authEpoch++
	s.lastLogin = nil
	s.lastPassword = ""
	s.wardrobe.cancel()
	s.apiCli = nil // 下次用再建
	return SaveConfig(s.exeDir, s.cfg)
}

// SetClientPath 更新 DFO.exe 路径并落盘。
func (s *Service) SetClientPath(path string) error {
	path = strings.TrimSpace(path)
	if path == "" {
		return errors.New("客户端路径不能为空")
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	s.cfg.ClientPath = path
	s.wardrobe.cancel()
	return SaveConfig(s.exeDir, s.cfg)
}

// SetGamePort 更新频道目录端口（DFO.exe payload 用）并落盘。
func (s *Service) SetGamePort(port string) error {
	port = strings.TrimSpace(port)
	if port == "" {
		return errors.New("频道目录端口不能为空")
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	s.cfg.GamePort = port
	return SaveConfig(s.exeDir, s.cfg)
}

// SetRemember 更新"记住密码"开关；关闭时顺带清空已保存的密码。
func (s *Service) SetRemember(remember bool, username, password string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.cfg.RememberPassword = remember
	if remember {
		s.cfg.Username = username
		s.cfg.Password = password
	} else {
		s.cfg.Password = ""
	}
	return SaveConfig(s.exeDir, s.cfg)
}

// SetAppSettings 保存「设置 → 其他」的三个开关。
// localDebug 与原有值不同则等同一次「换服务器」：API 客户端作废、登录态与内存密码清空、
// 时装/角色云查询取消——否则上一次连外网拿到的票据会被带到本机地址上用，报错还看不出根因。
func (s *Service) SetAppSettings(autoCloseAfterLaunch, minimizeToTray, localDebug bool) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	next := s.cfg
	if !localDebug && next.ServerAddr == "" {
		return errors.New("请先填写云机 IP")
	}
	next.AutoCloseAfterLaunch = autoCloseAfterLaunch
	next.MinimizeToTray = minimizeToTray
	next.LocalDebug = localDebug
	return s.persistTarget(next)
}

// SetServerAddress saves a user-entered cloud GM/API address. Local mode keeps
// using 127.0.0.1 at runtime while this cloud address remains available to switch back.
func (s *Service) SetServerAddress(address string) error {
	address = strings.TrimSpace(address)
	if address == "" {
		return errors.New("请填写云机 IP 或 IP:端口")
	}
	if !strings.Contains(address, "://") {
		if strings.Count(address, ":") == 0 {
			address += ":5051"
		}
		address = "http://" + address
	}
	u, err := url.Parse(address)
	if err != nil || (u.Scheme != "http" && u.Scheme != "https") || u.Hostname() == "" || u.User != nil || u.RawQuery != "" || u.Fragment != "" || (u.Path != "" && u.Path != "/") {
		return errors.New("地址格式无效，请填写 IP 或 IP:端口")
	}
	if ip := net.ParseIP(u.Hostname()); ip == nil || ip.To4() == nil || ip.IsLoopback() || ip.IsUnspecified() || ip.IsMulticast() || strings.HasSuffix(u.Host, ":") || u.ForceQuery {
		return errors.New("请填写有效的云机 IPv4 地址")
	}
	if port := u.Port(); port != "" {
		if _, err := parsePort(port); err != nil {
			return errors.New("端口应在 1 至 65535 之间")
		}
	}
	if u.Port() == "" {
		u.Host = net.JoinHostPort(u.Hostname(), "5051")
	}
	address = strings.TrimSuffix(u.String(), "/")
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.cfg.ServerAddrLocked {
		return errors.New("服务器地址由分发配置锁定，请联系服主更新配置")
	}
	next := s.cfg
	next.ServerAddr = address
	next.LocalDebug = false
	return s.persistTarget(next)
}

func (s *Service) persistTarget(next Config) error {
	changed := next.LocalDebug != s.cfg.LocalDebug || next.ServerAddr != s.cfg.ServerAddr
	if changed {
		next.Username = ""
		next.Password = ""
		next.RememberPassword = false
	}
	if err := SaveConfig(s.exeDir, next); err != nil {
		return err
	}
	s.cfg = next
	if changed {
		s.authEpoch++
		s.lastLogin = nil
		s.lastPassword = ""
		s.wardrobe.cancel()
		s.apiCli = nil
	}
	return nil
}

// AppSettings 返回「其他」开关当前值。
func (s *Service) AppSettings() (autoCloseAfterLaunch, minimizeToTray, localDebug bool) {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.cfg.AutoCloseAfterLaunch, s.cfg.MinimizeToTray, s.cfg.LocalDebug
}

// EffectiveAddr 返回当前实际生效的服务器地址（勾选本地调试时主机是 127.0.0.1）。
// UI 展示与回执一律用它，界面显示的和真正连的才是同一个地址。
func (s *Service) EffectiveAddr() string {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.cfg.EffectiveServerAddr()
}

// api 获取当前 API 客户端；生效地址变了或还没建过时新建。
// 缓存比对用 Base（NewAPIClient 已把它规整成 http://host:port），
// 这样勾选/取消「本地调试」后下一次调用就会打到新地址，不会复用旧连接目标。
// 内部加锁，调用方无需持锁。
func (s *Service) api() (*APIClient, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	c, err := NewAPIClient(s.cfg.EffectiveServerAddr())
	if err != nil {
		return nil, err
	}
	if s.apiCli != nil && s.apiCli.Base == c.Base {
		return s.apiCli, nil
	}
	s.apiCli = c
	return c, nil
}

// FetchInfo 拉服务器状态/公告/PVF manifest。UI 用它做顶栏 chip 和公告卡。
func (s *Service) FetchInfo(ctx context.Context) (*LauncherInfo, error) {
	api, err := s.api()
	if err != nil {
		return nil, err
	}
	// 单次拉取超时 6s：公告慢一点可以接受，但状态 chip 不能卡 UI。
	cctx, cancel := context.WithTimeout(ctx, 6*time.Second)
	defer cancel()
	return api.GetInfo(cctx)
}

// FetchAnnouncements 拉取公告列表（公告页 + 首页迷你列表共用）。
func (s *Service) FetchAnnouncements(ctx context.Context) ([]Announcement, error) {
	api, err := s.api()
	if err != nil {
		return nil, err
	}
	cctx, cancel := context.WithTimeout(ctx, 8*time.Second)
	defer cancel()
	return api.GetAnnouncements(cctx)
}

// FetchSelfUpdate 拉登录器线上版本信息（自更新比对）。
func (s *Service) FetchSelfUpdate(ctx context.Context) (*ReleaseInfo, error) {
	api, err := s.api()
	if err != nil {
		return nil, err
	}
	cctx, cancel := context.WithTimeout(ctx, 8*time.Second)
	defer cancel()
	return api.SelfUpdateCheck(cctx)
}

// FetchPVFCheck 拉 PVF 线上版本信息（PVF 更新比对）。
func (s *Service) FetchPVFCheck(ctx context.Context) (*ReleaseInfo, error) {
	api, err := s.api()
	if err != nil {
		return nil, err
	}
	cctx, cancel := context.WithTimeout(ctx, 8*time.Second)
	defer cancel()
	return api.PVFCheck(cctx)
}

// FetchClientFilesCheck 拉取服务器上所有受控客户端文件的基准 MD5 列表。
// 第二个返回值是 5051 后台的强制校验开关（缺省 true）。
func (s *Service) FetchClientFilesCheck(ctx context.Context) ([]ClientFileInfo, bool, error) {
	api, err := s.api()
	if err != nil {
		return nil, true, err
	}
	cctx, cancel := context.WithTimeout(ctx, 10*time.Second)
	defer cancel()
	return api.FetchClientFilesCheck(cctx)
}

// ClientFileCheckResult 是单条受控文件的本地校验结果。
type ClientFileCheckResult struct {
	Path      string `json:"path"`
	Desc      string `json:"desc"`
	LocalMD5  string `json:"localMd5"`  // 本地文件 MD5；文件不存在为空
	ServerMD5 string `json:"serverMd5"` // 服务器基准 MD5
	Match     bool   `json:"match"`     // 本地是否与基准一致
	Exists    bool   `json:"exists"`    // 本地文件是否存在
}

// CheckClientFiles 比对本地客户端文件与服务器基准 MD5，返回每条的校验结果。
// clientDir 是 DFO.exe 所在目录（受控文件都相对它）。
// 第二个返回值是 5051 后台的强制校验开关（缺省 true）。
func (s *Service) CheckClientFiles(ctx context.Context, clientDir string) ([]ClientFileCheckResult, bool, error) {
	baseline, force, err := s.FetchClientFilesCheck(ctx)
	if err != nil {
		return nil, force, err
	}
	results := make([]ClientFileCheckResult, 0, len(baseline))
	for _, f := range baseline {
		r := ClientFileCheckResult{Path: f.Path, Desc: f.Desc, ServerMD5: f.MD5}
		localPath := filepath.Join(clientDir, filepath.FromSlash(f.Path))
		if sum, err := md5File(localPath); err == nil {
			r.LocalMD5 = sum
			r.Exists = true
			r.Match = strings.EqualFold(sum, f.MD5)
		}
		results = append(results, r)
	}
	return results, force, nil
}

// UpdateClientFile 下载单条受控文件的基准版本并覆盖本地。
// 下载完成后校验 MD5，不一致则放弃覆盖（保留旧文件）。
func (s *Service) UpdateClientFile(ctx context.Context, clientDir, relPath, expectMD5 string, progress func(pct float64, downloaded, total int64)) error {
	api, err := s.api()
	if err != nil {
		return err
	}
	dest := filepath.Join(clientDir, filepath.FromSlash(relPath))
	if err := os.MkdirAll(filepath.Dir(dest), 0o755); err != nil {
		return err
	}
	tmp := dest + ".downloading"
	sum, err := api.DownloadClientFile(ctx, relPath, tmp, progress)
	if err != nil {
		_ = os.Remove(tmp)
		return err
	}
	if strings.TrimSpace(expectMD5) != "" && !strings.EqualFold(sum, expectMD5) {
		_ = os.Remove(tmp)
		return fmt.Errorf("文件 %s MD5 校验失败（期望 %s，实际 %s），已保留本地旧版本", relPath, expectMD5, sum)
	}
	if err := replaceFile(dest, tmp); err != nil {
		_ = os.Remove(tmp)
		return err
	}
	return nil
}

// Login 用账号密码登录；成功后按"记住密码"开关落盘并记录登录态。
// 返回的 LoginResult.AutoRegistered 为 true 时表示服务端帮你建档了（首次登录即注册）。
func (s *Service) Login(ctx context.Context, username, password string, remember bool) (*LoginResult, error) {
	return s.login(ctx, username, password, remember, false)
}
func (s *Service) login(ctx context.Context, username, password string, remember, localOnly bool) (*LoginResult, error) {
	s.mu.Lock()
	s.authEpoch++
	epoch := s.authEpoch
	target := s.cfg.EffectiveServerAddr()
	if localOnly && (!s.cfg.LocalDebug || target != "http://127.0.0.1:5051") {
		s.mu.Unlock()
		return nil, errors.New("连接已更改，请重试")
	}
	s.lastLogin = nil
	s.lastPassword = ""
	s.wardrobe.cancel()
	s.mu.Unlock()
	username = strings.TrimSpace(username)
	if username == "" {
		return nil, errors.New("请输入账号")
	}
	if password == "" {
		return nil, errors.New("请输入密码")
	}
	api, err := NewAPIClient(target)
	if err != nil {
		return nil, err
	}
	cctx, cancel := context.WithTimeout(ctx, 10*time.Second)
	defer cancel()
	res, err := api.Login(cctx, username, password)
	if err != nil {
		return nil, err
	}

	// 登录成功才落盘；密码是否记住由开关决定。
	s.mu.Lock()
	if epoch != s.authEpoch {
		s.mu.Unlock()
		return nil, errors.New("登录期间账号或服务器已切换，请重试")
	}
	s.lastLogin = res
	s.lastPassword = password // 内存态，供 CDK 兑换二次验证
	s.cfg.Username = username
	s.cfg.RememberPassword = remember
	if remember {
		s.cfg.Password = password
	} else {
		s.cfg.Password = ""
	}
	_ = SaveConfig(s.exeDir, s.cfg) // 落盘失败不影响登录本身
	s.mu.Unlock()
	return res, nil
}

// Register 显式注册；成功后不落密码（玩家还没勾"记住密码"）。
func (s *Service) Register(ctx context.Context, username, password string) (*LoginResult, error) {
	username = strings.TrimSpace(username)
	if username == "" || password == "" {
		return nil, errors.New("请输入账号和密码")
	}
	api, err := s.api()
	if err != nil {
		return nil, err
	}
	cctx, cancel := context.WithTimeout(ctx, 10*time.Second)
	defer cancel()
	return api.Register(cctx, username, password)
}

// Logout 清掉登录态；不动已保存的账号密码（那是"记住密码"的事）。
func (s *Service) Logout() {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.authEpoch++
	if s.lastLogin != nil && s.lastLogin.WardrobeToken != "" {
		token, addr := s.lastLogin.WardrobeToken, s.cfg.EffectiveServerAddr()
		go func() {
			ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
			defer cancel()
			if api, err := NewAPIClient(addr); err == nil {
				_, _ = wardrobeHTTP(ctx, api.Base, token, "logout", nil, []byte(`{}`))
			}
		}()
	}
	s.wardrobe.cancel()
	s.lastLogin = nil
	s.lastPassword = ""
}

// StartGame 校验登录态 + 客户端路径，然后带 payload 拉起 DFO.exe。
// 必须在 Login 成功之后调用。返回 (payload, pid, error)：pid 供 GameProcessStatus
// 轮询游戏进程是否退出。
func (s *Service) StartGame() (string, int, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.lastLogin == nil {
		return "", 0, errors.New("请先登录")
	}
	if _, err := ProbeClient(s.cfg, s.exeDir); err != nil {
		return "", 0, err
	}
	cfg, err := launchConfig(s.cfg, s.exeDir)
	if err != nil {
		return "", 0, err
	}
	payload, err := GamePayload(cfg, s.lastLogin.Username, s.lastLogin.Ticket)
	if err != nil {
		return "", 0, err
	}
	pid, err := LaunchGame(s.cfg.ClientPath, payload)
	if err != nil {
		return "", 0, err
	}
	s.lastGamePID = pid
	return payload, pid, nil
}

// GameProcessStatus 报告最近一次拉起的游戏进程是否仍在运行。
// 没有记录（登录器重启过/从未启动过）时 running=false。
func (s *Service) GameProcessStatus() map[string]any {
	s.mu.Lock()
	pid := s.lastGamePID
	s.mu.Unlock()
	return map[string]any{"pid": pid, "running": processAlive(pid)}
}

// ---------- CDK 兑换 / 延迟测量 ----------

// cdkCreds 取当前登录态的账号密码；未登录返回错误。
func (s *Service) cdkCreds() (string, string, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.lastLogin == nil || s.lastPassword == "" {
		return "", "", errors.New("请先登录")
	}
	return s.lastLogin.Username, s.lastPassword, nil
}

// CDKCharacters 拉当前账号的角色列表（CDK 兑换面板的角色下拉）。
func (s *Service) CDKCharacters(ctx context.Context) ([]CDKCharacter, error) {
	user, pass, err := s.cdkCreds()
	if err != nil {
		return nil, err
	}
	api, err := s.api()
	if err != nil {
		return nil, err
	}
	cctx, cancel := context.WithTimeout(ctx, 10*time.Second)
	defer cancel()
	return api.CDKLogin(cctx, user, pass)
}

// CDKRedeem 把 CDK 码兑换到指定角色。
func (s *Service) CDKRedeem(ctx context.Context, code string, characterID int64) (*CDKRedeemResult, error) {
	code = strings.TrimSpace(code)
	if code == "" {
		return nil, errors.New("请输入 CDK 兑换码")
	}
	if characterID <= 0 {
		return nil, errors.New("请选择角色")
	}
	user, pass, err := s.cdkCreds()
	if err != nil {
		return nil, err
	}
	api, err := s.api()
	if err != nil {
		return nil, err
	}
	cctx, cancel := context.WithTimeout(ctx, 15*time.Second)
	defer cancel()
	return api.CDKRedeem(cctx, user, pass, code, characterID)
}

// Ping 测量到 gmtool 端口的 TCP 连接 RTT（毫秒）。
// 不含 HTTP/PVF 校验开销，专门给顶栏"延迟" chip 用。
// 目标取生效地址，勾选本地调试时探的是本机端口。
func (s *Service) Ping(ctx context.Context) (int64, error) {
	s.mu.Lock()
	addr := s.cfg.EffectiveServerAddr()
	s.mu.Unlock()
	addr = strings.TrimSpace(addr)
	if addr == "" {
		return 0, errors.New("服务器地址为空")
	}
	addr = strings.TrimPrefix(addr, "http://")
	addr = strings.TrimPrefix(addr, "https://")
	addr = strings.TrimRight(addr, "/")
	if !strings.Contains(addr, ":") {
		addr += ":80"
	}
	t0 := time.Now()
	conn, err := net.DialTimeout("tcp", addr, 3*time.Second)
	if err != nil {
		return 0, err
	}
	_ = conn.Close()
	return time.Since(t0).Milliseconds(), nil
}

// ---------- PVF 更新 / 登录器自更新（v0.4.0） ----------

// md5File 计算文件 MD5（与 gmtool 发布侧同一算法，比较用不区分大小写）。
func md5File(path string) (string, error) {
	f, err := os.Open(path)
	if err != nil {
		return "", err
	}
	defer f.Close()
	h := md5.New()
	if _, err := io.Copy(h, f); err != nil {
		return "", err
	}
	return hex.EncodeToString(h.Sum(nil)), nil
}

// LocalPVFMD5 返回本地 Script.pvf 的 MD5；文件不存在返回空串。
func (s *Service) ClientDir() string { cfg, _ := s.Snapshot(); return filepath.Dir(cfg.ClientPath) }
func (s *Service) LocalPVFMD5() string {
	sum, err := md5File(filepath.Join(s.ClientDir(), "Script.pvf"))
	if err != nil {
		return ""
	}
	return sum
}

// replaceFile 把 newFile 原子换到 dest（旧文件备份为 dest.bak）。
func replaceFile(dest, newFile string) error {
	bak := dest + ".bak"
	_ = os.Remove(bak)
	if _, err := os.Stat(dest); err == nil {
		if err := os.Rename(dest, bak); err != nil {
			// 目标被占用（游戏正在运行等）时改名失败，直接报错保留现场
			return fmt.Errorf("旧文件被占用，无法替换（%w）；请关闭游戏后重试", err)
		}
	}
	return os.Rename(newFile, dest)
}

// UpdatePVF 按 check 返回的 url 下载游戏版本并替换本地 Script.pvf。
// 服务端分发 .pvf 原文件或 .zip 压缩包（压缩包取其中最大的 *.pvf 条目）；
// MD5 校验规则：直发 .pvf 校验下载文件本身，压缩包分发校验解压结果
// （基准始终是服务器本地 Script.pvf 的 MD5）。7z 分发明确报不支持。
// 任何失败都保留旧 Script.pvf 不动。
func (s *Service) UpdatePVF(ctx context.Context, url, expectMD5 string, progress func(pct float64, downloaded, total int64)) error {
	api, err := s.api()
	if err != nil {
		return err
	}
	cfg, _ := s.Snapshot()
	if _, e := ProbeClient(cfg, s.exeDir); e != nil {
		return e
	}
	tmp := filepath.Join(filepath.Dir(cfg.ClientPath), "Script.pvf.downloading")
	sum, err := api.DownloadToFile(ctx, url, tmp, progress)
	if err != nil {
		_ = os.Remove(tmp)
		return err
	}
	// 内容嗅探分发形态
	head := make([]byte, 8)
	if f, ferr := os.Open(tmp); ferr == nil {
		_, _ = io.ReadFull(f, head)
		_ = f.Close()
	}
	final := filepath.Join(filepath.Dir(cfg.ClientPath), "Script.pvf")
	switch {
	case len(head) >= 4 && head[0] == 'P' && head[1] == 'K' && head[2] == 3 && head[3] == 4:
		// zip：取包内最大的 *.pvf 条目解出来，校验解压结果 MD5 后替换
		extract := final + ".extracting"
		if err := extractPVFFromZip(tmp, extract); err != nil {
			_ = os.Remove(tmp)
			return err
		}
		_ = os.Remove(tmp)
		if strings.TrimSpace(expectMD5) != "" {
			sum2, merr := md5File(extract)
			if merr != nil {
				_ = os.Remove(extract)
				return merr
			}
			if !strings.EqualFold(sum2, expectMD5) {
				_ = os.Remove(extract)
				return fmt.Errorf("解压后的游戏版本 MD5 校验失败（期望 %s，实际 %s），已保留本地旧版本", expectMD5, sum2)
			}
		}
		if err := replaceFile(final, extract); err != nil {
			_ = os.Remove(extract)
			return err
		}
	case len(head) >= 6 && head[0] == '7' && head[1] == 'z' && head[2] == 0xBC && head[3] == 0xAF && head[4] == 0x27 && head[5] == 0x1C:
		_ = os.Remove(tmp)
		return errors.New("暂不支持 7z 压缩包分发，请联系服主改发 .pvf 或 .zip")
	default:
		if strings.TrimSpace(expectMD5) != "" && !strings.EqualFold(sum, expectMD5) {
			_ = os.Remove(tmp)
			return fmt.Errorf("游戏版本 MD5 校验失败（期望 %s，实际 %s），已保留本地旧版本", expectMD5, sum)
		}
		if err := replaceFile(final, tmp); err != nil {
			_ = os.Remove(tmp)
			return err
		}
	}
	return nil
}

// extractPVFFromZip 从 zip 中挑最大的 *.pvf 条目解到 dest。
func extractPVFFromZip(zipPath, dest string) error {
	return extractZipEntry(zipPath, dest, ".pvf", "游戏版本压缩包")
}

// extractExeFromZip 从 zip 中挑最大的 *.exe 条目解到 dest（自更新压缩包内通常只有一个登录器 exe）。
func extractExeFromZip(zipPath, dest string) error {
	return extractZipEntry(zipPath, dest, ".exe", "登录器压缩包")
}

// extractZipEntry 从 zip 中挑最大的指定扩展名条目解到 dest。
func extractZipEntry(zipPath, dest, ext, label string) error {
	zr, err := zip.OpenReader(zipPath)
	if err != nil {
		return fmt.Errorf("打开%s失败：%w", label, err)
	}
	defer zr.Close()
	var best *zip.File
	for i := range zr.File {
		f := zr.File[i]
		if f.FileInfo().IsDir() {
			continue
		}
		if !strings.EqualFold(filepath.Ext(f.Name), ext) {
			continue
		}
		if best == nil || f.UncompressedSize64 > best.UncompressedSize64 {
			best = f
		}
	}
	if best == nil {
		return fmt.Errorf("%s里没有找到 %s 文件", label, ext)
	}
	rc, err := best.Open()
	if err != nil {
		return fmt.Errorf("读取压缩包条目失败：%w", err)
	}
	defer rc.Close()
	out, err := os.Create(dest)
	if err != nil {
		return err
	}
	if _, err := io.Copy(out, rc); err != nil {
		out.Close()
		os.Remove(dest)
		return err
	}
	return out.Close()
}

// SelfUpdateDownload 下载新版登录器到 exeDir\clientlogin.new.exe，校验通过后启动自更新批处理：
// 批处理轮询等本进程退出 → 覆盖 clientlogin.exe → 重启登录器。
// 服务端分发 .exe 原文件或 .zip 压缩包（压缩包取其中最大的 *.exe 条目，校验解压结果）；
// 用户无论从哪里退出登录器（关窗 / 托盘退出 / 立即更新），批处理都会完成安装。
func (s *Service) SelfUpdateDownload(ctx context.Context, url, expectMD5 string, progress func(pct float64, downloaded, total int64)) error {
	api, err := s.api()
	if err != nil {
		return err
	}
	newExe := filepath.Join(s.exeDir, "clientlogin.new.exe")
	sum, err := api.DownloadToFile(ctx, url, newExe, progress)
	if err != nil {
		_ = os.Remove(newExe)
		return err
	}
	// 内容嗅探分发形态
	head := make([]byte, 8)
	if f, ferr := os.Open(newExe); ferr == nil {
		_, _ = io.ReadFull(f, head)
		_ = f.Close()
	}
	switch {
	case len(head) >= 4 && head[0] == 'P' && head[1] == 'K' && head[2] == 3 && head[3] == 4:
		// zip：解出 exe，校验解压结果 MD5 后放回 clientlogin.new.exe
		extract := newExe + ".extracting"
		if err := extractExeFromZip(newExe, extract); err != nil {
			_ = os.Remove(newExe)
			return err
		}
		_ = os.Remove(newExe)
		if strings.TrimSpace(expectMD5) != "" {
			sum2, merr := md5File(extract)
			if merr != nil {
				_ = os.Remove(extract)
				return merr
			}
			if !strings.EqualFold(sum2, expectMD5) {
				_ = os.Remove(extract)
				return fmt.Errorf("解压后的登录器 MD5 校验失败（期望 %s，实际 %s）", expectMD5, sum2)
			}
		}
		if err := os.Rename(extract, newExe); err != nil {
			_ = os.Remove(extract)
			return err
		}
	case len(head) >= 6 && head[0] == '7' && head[1] == 'z' && head[2] == 0xBC && head[3] == 0xAF && head[4] == 0x27 && head[5] == 0x1C:
		_ = os.Remove(newExe)
		return errors.New("暂不支持 7z 压缩包分发，请联系服主改发 .exe 或 .zip")
	default:
		if strings.TrimSpace(expectMD5) != "" && !strings.EqualFold(sum, expectMD5) {
			_ = os.Remove(newExe)
			return fmt.Errorf("登录器 MD5 校验失败（期望 %s，实际 %s）", expectMD5, sum)
		}
	}
	return startSelfUpdateBat(s.exeDir)
}

// startSelfUpdateBat 写出并拉起自更新批处理（隐藏窗口，等待当前进程退出后安装）。
//
// 2026-10-20 修复：上一版把目标文件名与进程检测都写死成 clientlogin.exe，
// 而正式分发的登录器叫 DFOplayer.exe —— 批处理按映像名找 PID 永远找不到，
// 立刻把新 exe 复制成 clientlogin.exe 并启动，老的 DFOplayer.exe 还在跑，
// 结果新旧两个登录器同时开着、老版本从未被替换。现在一律按当前运行的
// 真实 exe 名处理：等本 PID 退出 → 杀掉同名的其它残留实例 → 覆盖原位 → 重启。
func startSelfUpdateBat(exeDir string) error {
	exeName := "clientlogin.exe"
	if self, err := os.Executable(); err == nil {
		exeName = filepath.Base(self)
	}
	bat := filepath.Join(exeDir, fmt.Sprintf("clientlogin.update.%d.bat", os.Getpid()))
	script := "@echo off\r\n" +
		"setlocal\r\n" +
		"cd /d \"%~dp0\"\r\n" +
		fmt.Sprintf("set \"WAITPID=%d\"\r\n", os.Getpid()) +
		fmt.Sprintf("set \"EXENAME=%s\"\r\n", exeName) +
		":wait\r\n" +
		// 按 PID 是否存在判断（不再按映像名找，避免 exe 不叫 clientlogin 时误判已退出）
		"tasklist /fi \"PID eq %WAITPID%\" | findstr /r /c:\" %WAITPID% \" >nul 2>&1\r\n" +
		"if not errorlevel 1 (\r\n" +
		"  timeout /t 1 /nobreak >nul\r\n" +
		"  goto wait\r\n" +
		")\r\n" +
		// 同名残留实例一并结束（例如玩家同时开着两个登录器），否则目标文件被占用复制失败
		"taskkill /f /im \"%EXENAME%\" >nul 2>&1\r\n" +
		"timeout /t 1 /nobreak >nul\r\n" +
		"copy /y \"clientlogin.new.exe\" \"%EXENAME%\" >nul 2>&1\r\n" +
		"if errorlevel 1 (\r\n" +
		"  timeout /t 2 /nobreak >nul\r\n" +
		"  copy /y \"clientlogin.new.exe\" \"%EXENAME%\" >nul 2>&1\r\n" +
		")\r\n" +
		"del \"clientlogin.new.exe\" >nul 2>&1\r\n" +
		// 清理上一版错误更新留下的 clientlogin.exe（目标不是它时才删）
		"if /i not \"%EXENAME%\"==\"clientlogin.exe\" if exist \"clientlogin.exe\" del \"clientlogin.exe\" >nul 2>&1\r\n" +
		"start \"\" \"%EXENAME%\"\r\n" +
		"del \"%~f0\" >nul 2>&1\r\n"
	if err := os.WriteFile(bat, []byte(script), 0o644); err != nil {
		return fmt.Errorf("写入更新脚本失败：%w", err)
	}
	cmd := exec.Command("cmd", "/c", bat)
	cmd.Dir = exeDir
	cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true, CreationFlags: 0x08000000} // CREATE_NO_WINDOW
	return cmd.Start()
}

// ---------- Bug 反馈 ----------

// SubmitBugReport 提交 Bug 反馈（账号化 2026-10-20）：
// 用登录态的账号+内存密码让服务端二次验证身份（未登录此处直接拦下），
// characterName 为必选的出问题角色，服务端以验证得到的真实账号落库。
func (s *Service) SubmitBugReport(ctx context.Context, characterName, title, category, severity, body, screenshotFile string) (*BugReportResult, error) {
	api, err := s.api()
	if err != nil {
		return nil, err
	}
	user, pass, err := s.cdkCreds()
	if err != nil {
		return nil, err
	}
	return api.SubmitBugReport(ctx, &BugReportSubmission{
		Username:      user,
		Password:      pass,
		CharacterName: characterName,
		Title:         title,
		Category:      category,
		Severity:      severity,
		Body:          body,
		Screenshot:    screenshotFile,
	})
}

// MyBugReports 拉当前登录账号自己的反馈处理结果；未登录返回明确错误。
func (s *Service) MyBugReports(ctx context.Context) ([]BugReportItem, error) {
	api, err := s.api()
	if err != nil {
		return nil, err
	}
	user, pass, err := s.cdkCreds()
	if err != nil {
		return nil, err
	}
	cctx, cancel := context.WithTimeout(ctx, 10*time.Second)
	defer cancel()
	return api.MyBugReports(cctx, user, pass)
}

func (s *Service) UploadBugScreenshot(ctx context.Context, filename string, data []byte) (*BugScreenshotResult, error) {
	api, err := s.api()
	if err != nil {
		return nil, err
	}
	return api.UploadBugScreenshot(ctx, filename, data)
}
