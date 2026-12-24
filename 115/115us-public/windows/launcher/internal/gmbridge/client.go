// Package gmbridge 提供启动器内嵌 GM 的专用管道。
package gmbridge

import (
	"dfolauncher/internal/config"
	"encoding/json"
	"fmt"
	"io"
	"os/exec"
	"regexp"
	"strings"
	"sync"
	"time"

	"dfolauncher/internal/proc"
)

type Client struct {
	// Progress 在后台线程报告连接阶段；由窗口宿主调度回 UI。
	Progress    func(string)
	initOnce    sync.Once
	closeOnce   sync.Once
	stop        chan struct{}
	mu          sync.Mutex
	cmd         *exec.Cmd
	in          io.WriteCloser
	out         *json.Decoder
	root        string
	clientDir   string
	diagnostics *proc.LineWriter
}

func (c *Client) closeLocked() {
	if c.cmd == nil {
		return
	}
	_ = c.in.Close()
	_ = c.cmd.Process.Kill()
	_ = c.cmd.Wait()
	c.cmd, c.in, c.out = nil, nil, nil
}

func (c *Client) Close() {
	c.initOnce.Do(func() { c.stop = make(chan struct{}) })
	c.closeOnce.Do(func() { close(c.stop) })
	c.mu.Lock()
	defer c.mu.Unlock()
	c.closeLocked()
}

func (c *Client) exchange(body json.RawMessage, timeout time.Duration) (json.RawMessage, error) {
	type result struct {
		data json.RawMessage
		err  error
	}
	done := make(chan result, 1)
	decoder, input := c.out, c.in
	go func() {
		var r result
		if body != nil {
			_, r.err = input.Write(append(append([]byte{}, body...), '\n'))
		}
		if r.err == nil {
			r.err = decoder.Decode(&r.data)
		}
		done <- r
	}()
	timer := time.NewTimer(timeout)
	defer timer.Stop()
	select {
	case <-c.stop:
		c.closeLocked()
		<-done
		return nil, fmt.Errorf("GM 管理通道已关闭")
	case r := <-done:
		if r.err != nil {
			c.closeLocked()
			detail := ""
			if c.diagnostics != nil {
				detail = strings.TrimSpace(c.diagnostics.String())
			}
			reason := gmOutputReason(detail)
			if len(detail) > 3000 {
				detail = detail[len(detail)-3000:]
			}
			if reason == "" {
				return nil, fmt.Errorf("GM 通道已断开，请检查存储服务和管理工具版本。\n%s", detail)
			}
			return nil, fmt.Errorf("%s\nGM 通道已断开；请按首行原因处理，完整输出附后。\n%s", reason, detail)
		}
		return r.data, nil
	case <-timer.C:
		c.closeLocked()
		<-done
		if body == nil {
			return nil, fmt.Errorf("GM 初始化超时，存储启动或目录载入未完成，请重新连接；尚未执行管理操作")
		}
		var operation struct {
			Method string `json:"method"`
		}
		_ = json.Unmarshal(body, &operation)
		switch operation.Method {
		case "grant", "equipment.send", "character.edit", "manage":
			return nil, fmt.Errorf("GM 保存结果未确认，请先查操作记录，再使用原流水号重试")
		default:
			return nil, fmt.Errorf("GM 数据读取超时，请重新连接后重试")
		}
	}
}

// UI 横幅只展示错误首行，所以子进程自己给出的原因必须排在最前。
func gmOutputReason(detail string) string {
	lines := strings.Split(detail, "\n")
	for i := len(lines) - 1; i >= 0; i-- {
		line := strings.TrimSpace(lines[i])
		if line == "" {
			continue
		}
		return strings.TrimSpace(gmLogTimestamp.ReplaceAllString(line, ""))
	}
	return ""
}

var gmLogTimestamp = regexp.MustCompile(`^\d{4}/\d{2}/\d{2} \d{2}:\d{2}:\d{2} `)

func (c *Client) Call(root string, request json.RawMessage) (json.RawMessage, error) {
	c.initOnce.Do(func() { c.stop = make(chan struct{}) })
	c.mu.Lock()
	defer c.mu.Unlock()
	select {
	case <-c.stop:
		return nil, fmt.Errorf("GM 管理通道已关闭")
	default:
	}
	if len(request) > 1<<19 || !json.Valid(request) {
		return nil, fmt.Errorf("GM 请求过大或格式错误")
	}
	var envelope struct {
		Method string `json:"method"`
	}
	_ = json.Unmarshal(request, &envelope)
	if envelope.Method == "prepare" {
		c.closeLocked()
	}
	clientDir := config.ClientDir(root)
	if clientDir == "" || !config.HasClientFiles(clientDir) {
		c.closeLocked()
		return nil, fmt.Errorf("启动器定位的客户端目录未配置或已失效，请在首页重新选择 DFO.exe 后打开 GM")
	}
	if c.cmd != nil && (c.root != root || c.clientDir != clientDir) {
		c.closeLocked()
	}
	if c.cmd == nil {
		unlock, err := lockCacheMaintenance(15 * time.Second)
		if err != nil {
			return nil, fmt.Errorf("GM 缓存正在维护，请稍后重新连接：%w", err)
		}
		defer unlock()
		if c.Progress != nil {
			c.Progress("正在准备启动器内置 GM 组件…")
		}
		exe, err := extractBundle()
		if err != nil {
			return nil, fmt.Errorf("准备启动器内置 GM 组件：%w", err)
		}
		args := []string{"-stdio", "-data-source", "pvf", "-root", root, "-operator", "启动器GM", "-client-dir", clientDir}
		if envelope.Method == "prepare" {
			args = append(args, "-start-storage")
		}
		cmd := proc.Command(exe, args...)
		cmd.WaitDelay = 2 * time.Second
		cmd.Dir = root
		c.diagnostics = proc.NewLineWriter(func(line string) {
			const marker = "GM_PROGRESS:"
			if offset := strings.Index(line, marker); offset >= 0 && c.Progress != nil {
				c.Progress(strings.TrimSpace(line[offset+len(marker):]))
			}
		})
		cmd.Stderr = c.diagnostics
		in, err := cmd.StdinPipe()
		if err != nil {
			return nil, err
		}
		out, err := cmd.StdoutPipe()
		if err != nil {
			_ = in.Close()
			return nil, err
		}
		if err = cmd.Start(); err != nil {
			_ = in.Close()
			_ = out.Close()
			return nil, fmt.Errorf("启动 GM 管理通道失败：%w", err)
		}
		// 进程已可被快照识别，无需在资源初始化期间一直占用维护锁。
		unlock()
		c.clientDir = clientDir
		c.cmd, c.in, c.out, c.root = cmd, in, json.NewDecoder(out), root
		ready, err := c.exchange(nil, 20*time.Minute)
		if err != nil {
			return nil, err
		}
		var greeting struct {
			Version     int
			Ready       bool
			ResourceDir string `json:"resource_dir"`
			DataSource  string `json:"data_source"`
			PVFChecksum string `json:"pvf_checksum"`
		}
		if json.Unmarshal(ready, &greeting) != nil || greeting.Version != 1 || !greeting.Ready {
			c.closeLocked()
			return nil, fmt.Errorf("GM 管理工具版本不兼容，请重新编译")
		}
		if greeting.DataSource != "pvf" || len(greeting.PVFChecksum) != 64 {
			c.closeLocked()
			return nil, fmt.Errorf("GM 组件未启用当前客户端 PVF 直读，请重新打包 GM 组件并编译启动器")
		}
		if err := cleanupGMCaches(exe, greeting.ResourceDir, cmd.Process.Pid); err != nil {
			// 缓存维护失败不应阻断已经可用的 GM，下一次连接会重试。
			_, _ = c.diagnostics.Write([]byte("GM 缓存清理暂缓：" + err.Error() + "\n"))
		}
	}
	return c.exchange(request, 35*time.Second)
}
