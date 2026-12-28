// [115US-NEW:clientlogin] 二开新增（上游基线无此文件）
// Package clientlogin 客户端登录器（DFOplayer）的核心逻辑：
// 配置持久化、gmtool 登录 API 调用、DFO.exe 启动。
//
// 与 dfolauncher 主启动器的关系：
//   - 主启动器负责"单机一键启动"（拉起服务端+客户端），面向服主/单机玩家；
//   - 本包负责"联机客户端登录"（只拉起客户端，连接远程 gmtool），面向联机玩家。
//   - 两者共用 internal/appui 的 WebView2 宿主框架，但 UI 树、RPC 面与生命周期完全独立。
package clientlogin

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strconv"
	"strings"
)

// DefaultGamePort 是频道目录服务默认端口（ServerLauncher 的 channelrefresh 监听端口，
// 即 channel.local35.json 的 Listen，默认 7001）。
// 与 DFO.exe 启动参数（payload）里填的端口一致。
//
// 历史：2026-10-18 之前这里默认 7101（游戏网关 -game-listen 端口），配合 13 形态 payload
// 会把客户端钉死在首个频道上，赛季角色报「没有赛季服务器」；改为 3 形态后该字段语义
// 变为「频道目录端口」，默认 7001。
const DefaultGamePort = "7001"

// LocalDebugHost 与 LocalDebugAPIPort 是「本地调试（开发者使用）」的固定主机与兜底端口：
// 勾选后登录器只连本机回环，端口沿用渠道地址（dfoconfig.dll 优先，其次 clientlogin.json），
// 两者都拿不到端口时用这里的兜底值——本地 start-server.bat 拉起的 gmtool 带
// -listen 0.0.0.0:5051 -launcher-api，与 5051 后台同一端口。
const (
	LocalDebugHost    = "127.0.0.1"
	LocalDebugAPIPort = "5051"
)

// Config 是登录器的持久化配置，落盘在 <exeDir>/clientlogin.json。
// 与 dfolauncher 的 launcher-settings.ini 互不干扰。
type Config struct {
	// ServerAddr 是 gmtool 监听地址，形如 "192.0.2.140:8090"。
	// 必填；留空时 UI 会提示用户进设置面板填写。
	ServerAddr string `json:"server_addr"`
	// GamePort 是频道目录服务端口（客户端连它拉频道列表）。默认 7001。
	GamePort string `json:"game_port,omitempty"`
	// Username 是上次登录成功的账号名，用于回显。
	Username string `json:"username,omitempty"`
	// RememberPassword 为 true 时把密码（明文）也记下来；
	// 为 false 时启动后密码框为空。
	RememberPassword bool   `json:"remember_password,omitempty"`
	Password         string `json:"password,omitempty"`
	// ClientPath 是 DFO.exe 的绝对路径。为空时默认取 <exeDir>/DFO.exe。
	ClientPath string `json:"client_path,omitempty"`
	// AutoCloseAfterLaunch 为 true 时，游戏拉起成功后 ~3 秒自动关闭登录器。
	AutoCloseAfterLaunch bool `json:"auto_close_after_launch,omitempty"`
	// MinimizeToTray 为 true 时点关闭按钮隐藏到系统托盘（托盘菜单可恢复/退出）。
	MinimizeToTray bool `json:"minimize_to_tray,omitempty"`
	// LocalDebug 为 true 时进入本地调试（开发者使用）：所有网络目标（gmtool API、
	// 延迟探测、公告配图基址、DFO.exe payload 的频道目录主机）的主机一律改用
	// LocalDebugHost，端口沿用渠道地址；dfoconfig.dll 里的 IP 不参与生效地址。
	// 取消勾选立即恢复渠道口径。
	//
	// 落盘字段始终是渠道地址（ServerAddr），本地调试只在运行时替换主机，
	// 因此反复勾选/取消不会把 127.0.0.1 写进配置、也不会弄丢原来的外网地址。
	// 玩家侧不要勾选：勾上后连的是本机服务端，本机没起就是「离线/连不上」。
	LocalDebug bool `json:"local_debug,omitempty"`
	Portable   bool `json:"portable,omitempty"`
	// ServerAddrLocked 为 true 表示 ServerAddr 来自 dfoconfig.dll 分发配置。
	// 运行态标记，不落盘（每次启动由 LoadConfig 按 DLL 是否存在重新计算）。
	ServerAddrLocked bool `json:"-"`
}

// EffectiveServerAddr 返回登录器当前**实际使用**的服务器地址：
// 未勾选本地调试时就是渠道地址（ServerAddr），勾选时按渠道端口换成回环地址。
// 所有出网的地方都要走这里，不要再直接读 ServerAddr。
func (c Config) EffectiveServerAddr() string {
	if !c.LocalDebug {
		return c.ServerAddr
	}
	if c.Portable {
		return localDebugAddr("")
	}
	return localDebugAddr(c.ServerAddr)
}

// localDebugAddr 由渠道地址造本地调试地址：取渠道地址的端口，取不到就用兜底端口。
// 容忍 "http://host:port"、"host:port"、"host"（无端口）三种写法；端口非数字视为没写端口。
func localDebugAddr(channel string) string {
	s := strings.TrimSpace(channel)
	s = strings.TrimPrefix(s, "http://")
	s = strings.TrimPrefix(s, "https://")
	s = strings.TrimRight(s, "/")
	port := LocalDebugAPIPort
	if i := strings.LastIndex(s, ":"); i >= 0 {
		if n, err := parsePort(s[i+1:]); err == nil {
			port = strconv.Itoa(n)
		}
	}
	return fmt.Sprintf("http://%s:%s", LocalDebugHost, port)
}

// DefaultConfig 返回一份带合理默认值的配置（服务器地址留空，由用户首次填写）。
func DefaultConfig() Config {
	return Config{
		ServerAddr: "", LocalDebug: true, Portable: true,
		RememberPassword: false,
	}
}

// Validate 做一次最小合法性检查，返回给 UI 展示的中文错误。
// 检查的是生效地址：本地调试勾选时它恒不为空（渠道没端口就用兜底端口），
// 所以勾了本地调试又没填过服务器地址的开发者不会被「请先填写服务器地址」挡住。
func (c Config) Validate() error {
	if strings.TrimSpace(c.EffectiveServerAddr()) == "" {
		return errors.New("请先在「设置」里填写服务器地址（IP:端口）")
	}
	if strings.TrimSpace(c.ClientPath) == "" {
		return errors.New("未找到 DFO.exe：请把登录器放到客户端目录，或在「设置」里指定 DFO.exe 路径")
	}
	return nil
}

// configPath 返回配置文件落盘路径。
// 选择跟 exe 同目录而非 %APPDATA%：登录器要被整体打包分发，
// 配置跟着包走才不会出现"换台机器要重填服务器地址"。
func configPath(exeDir string) string {
	return filepath.Join(exeDir, "clientlogin.json")
}

// LoadConfig 从 exeDir 读取配置；文件不存在时返回默认配置（不算错误）。
// 文件损坏时返回错误——宁可让用户看见、也不要静默覆盖他改过的配置。
// 之后检查分发配置 dfoconfig.dll：存在且有效时以它携带的服务器地址为准
// （服主换地址只需重新生成 DLL 分发，玩家手里的地址永远跟着 DLL 走）；
// DLL 损坏时静默回落到 JSON 配置，不阻断启动。
//
// 「本地调试」勾选时，DLL 的**地址仍照常被解析**（只为拿端口），但它的 IP 不进入
// 生效地址——生效地址由 Config.EffectiveServerAddr() 给出，主机固定 127.0.0.1。
// 因此这里不改 ServerAddr 本身：落盘的永远是渠道地址，取消勾选即原样恢复。
func LoadConfig(exeDir string) (Config, error) {
	path := configPath(exeDir)
	data, err := os.ReadFile(path)
	var cfg Config
	switch {
	case errors.Is(err, os.ErrNotExist):
		cfg = DefaultConfig()
	case err != nil:
		return Config{}, fmt.Errorf("读取配置失败：%w", err)
	default:
		if err := json.Unmarshal(data, &cfg); err != nil {
			return Config{}, fmt.Errorf("配置格式错误：%w", err)
		}
	}
	if cfg.ClientPath == "" {
		// Prefer a colocated game, then the separately packaged sibling client directory.
		cfg.ClientPath = findDefaultClient(exeDir)
	} else if _, err := os.Stat(cfg.ClientPath); err != nil {
		// 配置里的路径在本机不存在：整包分发时把打包者的 clientlogin.json 一起带走，
		// 里面是其本机绝对路径，玩家机器上找不到。回落到登录器旁边的 DFO.exe。
		if local := filepath.Join(exeDir, "DFO.exe"); local != cfg.ClientPath {
			if _, lerr := os.Stat(local); lerr == nil {
				cfg.ClientPath = local
			}
		}
	}
	if strings.TrimSpace(cfg.GamePort) == "" {
		cfg.GamePort = DefaultGamePort
	} else if cfg.GamePort == "7101" {
		// 旧版本（13 形态 payload 时代）的默认值是游戏网关端口 7101；语义改为「频道目录
		// 端口」后该值一定来自旧默认而非玩家有意填写（目录服务固定在 7001），直接迁移。
		cfg.GamePort = DefaultGamePort
	}
	if dc, derr := LoadDistributedConfig(exeDir); derr == nil && dc != nil && !cfg.Portable {
		if addr := strings.TrimSpace(dc.ServerAddr); addr != "" {
			cfg.ServerAddr = addr
			cfg.ServerAddrLocked = true
		}
	}
	return cfg, nil
}

func findDefaultClient(exeDir string) string {
	candidates := []string{
		filepath.Join(exeDir, "DFO.exe"),
		filepath.Join(exeDir, "..", "客户端", "DFO.exe"),
		filepath.Join(exeDir, "..", "client", "DFO.exe"),
	}
	for _, candidate := range candidates {
		if _, err := os.Stat(candidate); err == nil {
			return filepath.Clean(candidate)
		}
	}
	return candidates[0]
}

// SaveConfig 把配置写回 exeDir。
// 不做原子写：配置文件小、频率低，直接覆盖即可；写失败的代价是用户重填一次。
func SaveConfig(exeDir string, cfg Config) error {
	// 落盘前把「登录器旁边的 DFO.exe」规整为空串：那是默认推导值，写死绝对路径
	// 会把打包者的本机路径带进分发包（玩家机器上不存在，启动即报路径错误）。
	save := cfg
	if strings.EqualFold(filepath.Clean(save.ClientPath), findDefaultClient(exeDir)) {
		save.ClientPath = ""
	}
	path := configPath(exeDir)
	data, err := json.MarshalIndent(save, "", "  ")
	if err != nil {
		return err
	}
	tmp, err := os.CreateTemp(exeDir, ".clientlogin-*")
	if err != nil {
		return err
	}
	defer os.Remove(tmp.Name())
	_, err = tmp.Write(data)
	ce := tmp.Close()
	if err != nil {
		return err
	}
	if ce != nil {
		return ce
	}
	return os.Rename(tmp.Name(), path)
}
