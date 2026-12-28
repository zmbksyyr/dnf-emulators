package modtool

import (
	"bufio"
	"bytes"
	"context"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"time"

	"dfolauncher/internal/proc"
)

func runtimeDir(client string) string {
	return filepath.Join(client, ".launcher-mods", "localization")
}

func RuntimeEnabled(client string) bool {
	b, err := os.ReadFile(filepath.Join(runtimeDir(client), "enabled"))
	return err == nil && string(b) == "1\n"
}

func enableRuntime(client string) (State, error) {
	s := state(client, "original")
	warning, err := prepareRuntime(client)
	if err != nil {
		return s, err
	}
	path := filepath.Join(runtimeDir(client), "enabled")
	if err := os.WriteFile(path, []byte("1\n"), 0600); err != nil {
		return s, err
	}
	result := state(client, "enabled")
	// 部分降级（目前只有装备栏图片）照样算"已启用"：文字汉化已经在生效，只是把跳过的原因
	// 一并告诉玩家，而不是让他以为整个汉化都失败了。
	if warning != "" {
		result.Message = "已启用（" + warning + "）"
	}
	return result, nil
}

// wrapperReadyTimeout 是"等汉化宿主报出 READY <pid>"的上限。
//
// 抽成常量是跨仓库对齐的一部分：服务端编排程序（internal/launcher 的 clientWrapperReadyTimeout）
// 等同一行握手用的是**同一个 30 秒**上限。原先这里是 3 分钟 —— 在有调用方时表现为"界面卡住
// 三分钟"（业主抱怨过的现象之一），而 30 秒已经足够覆盖"宿主加载 dll 并起客户端"这段。
const wrapperReadyTimeout = 30 * time.Second

// StartClient 保持既有子进程等待方式；返回实际游戏 PID，而不是汉化宿主 PID。
// 宿主只在启动阶段短暂附加，完成入口恢复及汉化初始化后退出调试状态。
//
// 2026-10-05 起「开始游戏」的客户端由服务端编排程序拉起，这条路（启动器自己 exec 客户端）
// 已经没有调用方；它留在原处是**协议参照**：宿主 argv（`<host> <DFO.exe> <dll> <payload>`）
// 与 `READY <pid>` 握手现在由服务端 internal/launcher 走，通道是 DFO_CLIENT_WRAPPER /
// DFO_CLIENT_WRAPPER_DLL（见 wrapper.go 顶部）。两边任何一处改了 argv 或握手，都必须同时改另一处。
func StartClient(cmd *exec.Cmd) (int, error) {
	if !RuntimeEnabled(cmd.Dir) {
		if err := cmd.Start(); err != nil {
			return 0, err
		}
		return cmd.Process.Pid, nil
	}
	if len(cmd.Args) != 2 {
		return 0, fmt.Errorf("汉化启动参数格式不支持")
	}
	// 已启用用户在更新启动器后自动获得新词典，资源缺失或损坏时自动补齐。
	operation.Lock()
	_, err := prepareRuntime(cmd.Dir)
	operation.Unlock()
	if err != nil {
		return 0, err
	}
	dir := runtimeDir(cmd.Dir)
	host := filepath.Join(dir, "localization-host.exe")
	cmd.Args = []string{host, cmd.Path, filepath.Join(dir, "localization.dll"), cmd.Args[1]}
	cmd.Path = host
	// 汉化宿主是控制台程序（走 stdin/stdout 握手），必须隐藏窗口 —— 用 proc.Hide
	// 而不是只写 HideWindow：后者只"创建后隐藏"，前者压根不分配控制台。
	proc.Hide(cmd)
	output := cmd.Stdout
	if output == nil {
		output = io.Discard
	}
	cmd.Stdout = nil
	var diagnostics bytes.Buffer
	stderr := cmd.Stderr
	if stderr == nil {
		stderr = io.Discard
	}
	cmd.Stderr = io.MultiWriter(stderr, &diagnostics)
	stdout, err := cmd.StdoutPipe()
	if err != nil {
		return 0, err
	}
	if err = cmd.Start(); err != nil {
		return 0, err
	}
	type result struct {
		pid int
		err error
	}
	ready := make(chan result, 1)
	go func() {
		r := bufio.NewReaderSize(stdout, 4096)
		line, err := r.ReadString('\n')
		pid := 0
		if err == nil && strings.HasPrefix(line, "READY ") {
			pid, err = strconv.Atoi(strings.TrimSpace(strings.TrimPrefix(line, "READY ")))
		}
		if err == nil && pid <= 0 {
			err = fmt.Errorf("汉化启动确认无效")
		}
		ready <- result{pid, err}
		_, _ = io.Copy(output, r)
	}()
	ctx, cancel := context.WithTimeout(context.Background(), wrapperReadyTimeout)
	defer cancel()
	select {
	case result := <-ready:
		if result.err == nil {
			return result.pid, nil
		}
		err = result.err
	case <-ctx.Done():
		err = fmt.Errorf("汉化初始化超时")
	}
	_ = cmd.Process.Kill()
	_ = cmd.Wait()
	return 0, fmt.Errorf("汉化启动失败：%w；%s", err, strings.TrimSpace(diagnostics.String()))
}
