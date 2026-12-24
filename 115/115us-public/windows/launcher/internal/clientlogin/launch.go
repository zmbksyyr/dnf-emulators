// [115US-NEW:clientlogin] 二开新增（上游基线无此文件）
package clientlogin

import (
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"syscall"
)

// LaunchGame 拉起 DFO.exe。
//
// 启动方式沿用单机版编排程序（internal/run → launcher/clientrun.go）的实测结论：
//   - 工作目录设为 DFO.exe 所在目录（很多客户端 DLL 用相对路径加载）；
//   - 必须带一个 payload 命令行参数（GamePayload 生成）——客户端靠它知道
//     连哪个游戏服务器、以哪个账号进会话；不带它客户端黑屏闪退
//     （2026-10-18 用户实测踩坑：裸启动 = 黑屏闪退）；
//   - 不等待退出（登录器进程要继续存活，让玩家可以再次登录别的账号）。
//
// 返回的 error 已经把"文件不存在 / 不是 exe / 权限不足"翻译成中文。
// 返回 (pid, error)：pid 用于登录器轮询检测游戏进程是否已退出
// （10.20 玩家反馈：游戏卡死退出后登录器仍显示「游戏运行中」）。
func LaunchGame(clientPath, payload string) (int, error) {
	path := strings.TrimSpace(clientPath)
	if path == "" {
		return 0, errors.New("客户端路径为空")
	}
	info, err := os.Stat(path)
	if err != nil {
		if errors.Is(err, os.ErrNotExist) {
			return 0, fmt.Errorf("找不到 DFO.exe：%s", path)
		}
		return 0, fmt.Errorf("无法访问 DFO.exe：%w", err)
	}
	if info.IsDir() {
		return 0, fmt.Errorf("DFO.exe 路径指向了目录：%s", path)
	}
	// 不强制后缀必须是 .exe —— 玩家可能改过名字；只警告性地放行。

	if err := sanitizeNpkIndex(path); err != nil {
		return 0, err
	}

	cmd := exec.Command(path, payload)
	cmd.Dir = filepath.Dir(path)
	// 让游戏进程独立于登录器存在：登录器关闭不带走游戏。
	// CREATE_NEW_PROCESS_GROUP + DETACHED_PROCESS 在 Windows 上是常用组合；
	// 用 SysProcAttr 而不是 Setpgid（后者是 Unix 的）。
	cmd.SysProcAttr = &syscall.SysProcAttr{
		CreationFlags: syscall.CREATE_NEW_PROCESS_GROUP,
	}
	if err := cmd.Start(); err != nil {
		return 0, fmt.Errorf("启动 DFO.exe 失败：%w", err)
	}
	// 不等退出；但要 Release 掉 process handle，避免僵尸句柄。
	pid := cmd.Process.Pid
	_ = cmd.Process.Release()
	return pid, nil
}

// sanitizeNpkIndex 在启动游戏前删除 NPK 索引缓存 NpkIndex.etc（自检）。
//
// 2026-10-21 玩家批量「启动黑屏闪退」根因：做过汉化 NPK 覆盖的机器上，
// 旧的 NpkIndex.etc 与实际 NPK 集合不同源 → 客户端启动加载即闪退
// （索引只是加速缓存：不存在时客户端自行扫描 ImagePacks2，功能不受影响；
// 本机实测删除后启动反而更快）。所以每次启动前把两个候选位置的索引删掉，
// 让客户端永远走扫描路径。
// 删除失败（文件被正在运行的游戏占用等）直接报错阻断启动——带着旧索引
// 启动必闪退，明确报错让玩家关掉游戏重试比静默闪退好定位。
func sanitizeNpkIndex(clientPath string) error {
	dir := filepath.Dir(clientPath)
	targets := []string{
		filepath.Join(dir, "ImagePacks2", "NpkIndex.etc"),
		filepath.Join(dir, "NpkIndex.etc"),
	}
	for _, t := range targets {
		err := os.Remove(t)
		if err == nil || errors.Is(err, os.ErrNotExist) {
			continue
		}
		return fmt.Errorf("清理过期 NPK 索引失败（%s）：请先关闭正在运行的游戏再启动", t)
	}
	return nil
}

// processAlive 报告给定 PID 的进程是否仍在运行。查询失败（已退出）视为不存活。
// 只对登录器自己拉起的 PID 做检测，不扫描进程名 —— 客户端 exe 可能被玩家改名。
func processAlive(pid int) bool {
	if pid <= 0 {
		return false
	}
	const processQueryLimitedInformation = 0x1000
	h, err := syscall.OpenProcess(processQueryLimitedInformation, false, uint32(pid))
	if err != nil || h == 0 {
		return false
	}
	defer syscall.CloseHandle(h)
	var code uint32
	if err := syscall.GetExitCodeProcess(h, &code); err != nil {
		// 拿不到退出码但进程句柄有效：按存活处理，交给下一轮轮询再判。
		return true
	}
	return code == 259 // STILL_ACTIVE
}

// GamePayload 构造 DFO.exe 的启动参数（单机版 clientrun.go probePayload 的联机版）：
//
//	3?<频道目录服务IP>?<频道目录端口>?<账号>?<32位token占位>?0?0?30?0?0?0
//
// 首字段是 CONNECT TYPE（客户端日志 `CHANNELSERVER FROM LAUNCHER: CONNECT TYPE (%d) - %s (%d)`
// 回显的就是它）：3 = 该地址是**频道目录服务**（channelrefresh，默认 7001），客户端连它拿
// 完整频道列表再选频道；13 = 直连单一游戏频道端口，没有频道目录。
// 2026-10-18 实机踩坑：用 13 形态 + 游戏端口 7101 时，客户端被钉死在首个频道（Type 2 普通
// 频道），赛季（奥德赛）角色因过滤不到可连接频道类型（PVF [odyssey connectable channel
// type] = {3,21,22,28,43,62,70}）而报「没有赛季服务器，无可使用频道」（DSTR 49528）。
// 单机版实测会话一律走 3 形态（probePayload 的 7001 形态），这里与它对齐。
// 第 4 段账号与第 5 段票据会被客户端原样放进 CMD1 登录包发给网关（客户端只在
// 本地界面显示它），网关据此做每连接账号绑定（wireprobe login_identity.go）——
// 这是多账号独立存档的身份通道。ticket 为空或非 32 位时回退 32 个 0（单机版行为）。
// 端口段是频道目录端口（cfg.GamePort，默认 7001），与「本地调试」开关无关：
// 该开关只换主机，payload 的端口仍按设置里的频道目录端口走。
func GamePayload(cfg Config, account, ticket string) (string, error) {
	// 主机取**生效地址**而不是渠道地址：勾选本地调试时这里就是 127.0.0.1，
	// 客户端的频道目录（channelrefresh）与 gmtool 一起走本机；未勾选时仍是 DLL/JSON 的地址。
	host := HostOnly(cfg.EffectiveServerAddr())
	if host == "" {
		return "", errors.New("服务器地址为空，无法构造游戏启动参数")
	}
	port := strings.TrimSpace(cfg.GamePort)
	if port == "" {
		port = DefaultGamePort
	}
	if account == "" {
		account = "probe" // 与单机版 accountname.Default 保持同一兜底
	}
	if len(ticket) != 32 {
		ticket = "00000000000000000000000000000000"
	}
	return fmt.Sprintf("3?%s?%s?%s?%s?0?0?30?0?0?0", host, port, account, ticket), nil
}

// HostOnly 从 "http://1.2.3.4:8090" / "1.2.3.4:8090" / "1.2.3.4" 里取出主机部分。
func HostOnly(addr string) string {
	host := strings.TrimSpace(addr)
	host = strings.TrimPrefix(host, "http://")
	host = strings.TrimPrefix(host, "https://")
	if i := strings.Index(host, ":"); i >= 0 {
		host = host[:i]
	}
	host = strings.TrimRight(host, "/")
	return host
}

// ProbeClient 检查客户端是否存在、可读。返回 (path, error)：
// path 是最终生效的客户端路径（可能是默认推导出来的）。
func ProbeClient(cfg Config, exeDir string) (string, error) {
	path := strings.TrimSpace(cfg.ClientPath)
	if path == "" {
		path = filepath.Join(exeDir, "DFO.exe")
	}
	if _, err := os.Stat(path); err != nil {
		// 包装成中文：原始错误（GetFileAttributesEx ...）会直接弹给玩家，看不懂。
		return path, fmt.Errorf("找不到 DFO.exe：%s", path)
	}
	return path, nil
}
