package modkit

import (
	"context"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"time"
)

// 本文件是四层引擎用到的**平台与外部程序**适配层。
// Windows 专有的部分放在 *_windows.go / *_other.go；这里是与平台无关的调度。

// runPackagedScript 执行包内一个 .ps1。
//
// 规则（沿用既有 modkit 安全门）：固定 -NoProfile -NonInteractive -ExecutionPolicy Bypass，
// 工作目录为本步骤的 work 目录，退出码非 0 即失败；脚本由**壳**从包里解出来再跑，
// 避免把包内路径直接交给 pwsh（包内路径可能含怪字符）。
func runPackagedScript(m *Manifest2, pwsh, script string, args []string, client, workDir string, timeout time.Duration) error {
	if m == nil {
		return fmt.Errorf("清单为空")
	}
	pkg, err := OpenPackage(m.pkg, m.fromDir)
	if err != nil {
		return err
	}
	defer pkg.Close()
	body, _, err := pkg.Open(script)
	if err != nil {
		return fmt.Errorf("包内缺少脚本 %s：%w", script, err)
	}
	defer body.Close()

	// 脚本落到 work 目录下的 .modkit-script/，文件名保持原名（脚本可能依赖 $PSScriptRoot）。
	scriptDir := filepath.Join(workDir, ".modkit-script")
	if err := os.MkdirAll(scriptDir, 0o755); err != nil {
		return err
	}
	local := filepath.Join(scriptDir, filepath.Base(script))
	if err := writeFileAtomic(local, func(w io.Writer) error {
		_, err := io.Copy(w, body)
		return err
	}); err != nil {
		return err
	}

	expanded := make([]string, 0, len(args))
	for _, a := range args {
		expanded = append(expanded, expandScriptPlaceholders(a, client, m.PackagePath(), workDir))
	}
	full := append([]string{"-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", local}, expanded...)
	ctx, cancel := withTimeout(timeout)
	defer cancel()
	cmd := scriptCommand(ctx, pwsh, full, workDir)
	out, err := cmd.CombinedOutput()
	if err != nil {
		return fmt.Errorf("脚本 %s 退出码非 0：%s\n%s", filepath.Base(script), err, tailLines(string(out), 20))
	}
	return nil
}

// resolvePwsh 定位 pwsh 7。顺序：显式路径 → PATH → 客户端工作区内的便携副本。
// 找不到就明确报错（而不是退回 Windows PowerShell 5.1：包内脚本按 7 的语义写的）。
func resolvePwsh(explicit string) (string, error) {
	if strings.TrimSpace(explicit) != "" {
		if st, err := os.Stat(explicit); err == nil && !st.IsDir() {
			return explicit, nil
		}
		return "", fmt.Errorf("指定的 pwsh 不存在：%s", explicit)
	}
	if p, err := exec.LookPath("pwsh.exe"); err == nil {
		return p, nil
	}
	for _, cand := range pwshCandidates() {
		if st, err := os.Stat(cand); err == nil && !st.IsDir() {
			return cand, nil
		}
	}
	return "", fmt.Errorf("找不到 pwsh 7：请安装 PowerShell 7，或用 --pwsh 指定路径，"+
		"或把便携版放到 %s", strings.Join(pwshCandidates(), " 或 "))
}

// expandScriptPlaceholders 展开脚本参数里的占位符（v2 四层路径专用；
// v1 有一支同名的 expandPlaceholders(reg 形状不同)，故这里显式改名避免撞名）。
func expandScriptPlaceholders(s, client, pack, work string) string {
	s = strings.ReplaceAll(s, "{client}", client)
	s = strings.ReplaceAll(s, "{pack}", pack)
	s = strings.ReplaceAll(s, "{work}", work)
	return s
}

// ensureDir 创建目录（存在即通过）。
func ensureDir(p string) error { return os.MkdirAll(p, 0o755) }

// cleanAbs 归一化绝对路径，供日志与注册表使用。
func cleanAbs(p string) string {
	abs, err := filepath.Abs(p)
	if err != nil {
		return p
	}
	return filepath.Clean(abs)
}

// contextBackground 是 withTimeout 的兜底（超时 <=0 时用）。
func contextBackground() context.Context { return context.Background() }
