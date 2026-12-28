package diag

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strings"
	"time"

	"dfolauncher/internal/proc"
)

// clientExeName 是游戏客户端程序名。
const clientExeName = "DFO.exe"

// probeReport 汇总"客户端启动器 probe.exe"的关键信息。
//
// 背景：probe.exe 在"看不到 argv[1]\DFO.exe"时会直接返回 3，而这一步发生在
// 它打开 client.log **之前** —— 也就是说，这种失败**不留下任何日志**。
// 玩家机器上"秒退 + 零日志 + 网关侧没有客户端连接"正是这个形态，
// 因此这里预先收集它的指纹与自检结果，供事后判断。
func probeReport(root string) string {
	if root == "" {
		return ""
	}
	probe := filepath.Join(root, "server", "work", "dfo_probe_tools", "probe.exe")
	st, err := os.Stat(probe)
	if err != nil {
		return fmt.Sprintf("probe.exe：不存在或不可访问（%s）\n", probe)
	}

	var b strings.Builder
	fmt.Fprintf(&b, "probe.exe：%s\n", probe)
	fmt.Fprintf(&b, "  大小：%d 字节；修改时间：%s\n",
		st.Size(), st.ModTime().Format("2006-01-02 15:04:05"))
	if sum, err := sha256File(probe); err == nil {
		fmt.Fprintf(&b, "  SHA256：%s\n", sum)
	}
	fmt.Fprintf(&b, "  带「来自网络」标记(MOTW)：%v\n", hasZoneIdentifier(probe))

	code, out, ok := probeSelfCheck(probe)
	switch {
	case !ok:
		fmt.Fprintf(&b, "  自检（probe.exe --net-check）：无法执行\n")
	case code == 0:
		fmt.Fprintf(&b, "  自检（probe.exe --net-check）：通过（退出码 0）\n")
	default:
		fmt.Fprintf(&b, "  自检（probe.exe --net-check）：退出码 %d %s\n", code, out)
		fmt.Fprintf(&b, "    ↑ 非 0 = probe 的运行时环境异常（安全软件拦截 / WFP 状态异常）\n")
	}
	return b.String()
}

// clientVisibility 记录客户端目录、DFO.exe 可见性与所在卷类型。
// 卷类型能解释"为什么某个进程看不到客户端"：提权进程通常看不到用户会话里映射的网络驱动器。
func clientVisibility(dir string) string {
	if dir == "" {
		return "客户端目录：未配置\n"
	}
	var b strings.Builder
	fmt.Fprintf(&b, "客户端目录：%s\n", dir)
	fmt.Fprintf(&b, "  所在卷：%s\n", proc.VolumeKind(dir))
	if st, err := os.Stat(filepath.Join(dir, clientExeName)); err == nil {
		fmt.Fprintf(&b, "  DFO.exe 可见：是（%d 字节）\n", st.Size())
	} else {
		fmt.Fprintf(&b, "  DFO.exe 可见：否（%v）\n", err)
	}
	return b.String()
}

// probeSelfCheck 运行 probe.exe 的内置自检：只做回环连通性检查，不启动游戏。
func probeSelfCheck(probe string) (int, string, bool) {
	ctx, cancel := context.WithTimeout(context.Background(), 20*time.Second)
	defer cancel()

	// probe.exe 是控制台程序：必须走 proc.CommandContext，否则体检时会闪一个黑框。
	cmd := proc.CommandContext(ctx, probe, "--net-check")
	out, _ := cmd.CombinedOutput()
	if cmd.ProcessState == nil {
		return 0, "", false
	}
	return cmd.ProcessState.ExitCode(), strings.TrimSpace(string(out)), true
}

// sha256File 计算文件摘要。
func sha256File(path string) (string, error) {
	f, err := os.Open(path)
	if err != nil {
		return "", err
	}
	defer f.Close()
	h := sha256.New()
	if _, err := io.Copy(h, f); err != nil {
		return "", err
	}
	return hex.EncodeToString(h.Sum(nil)), nil
}

// hasZoneIdentifier 报告文件是否带"来自网络"标记：
// 带标记的 exe 会触发 SmartScreen 与安全软件更激进的拦截。
func hasZoneIdentifier(path string) bool {
	f, err := os.Open(path + ":Zone.Identifier")
	if err != nil {
		return false
	}
	_ = f.Close()
	return true
}
