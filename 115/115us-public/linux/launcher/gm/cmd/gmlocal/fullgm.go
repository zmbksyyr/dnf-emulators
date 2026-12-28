package main

import (
	"bufio"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/url"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"sync"
	"syscall"
	"time"
)

// This pipe has no database or HTTP listener. Only the owned child is stopped.
type resourcePipe struct {
	mu           sync.Mutex
	processMu    sync.Mutex
	process      *os.Process
	stopping     bool
	cmd          *exec.Cmd
	input        io.WriteCloser
	output       *bufio.Reader
	done         chan error
	checksum     string
	warnings     []string
	diagnosticMu sync.Mutex
	diagnostics  []string
}

var fullResources resourcePipe

// Window shutdown must also interrupt a long initial resource preparation.
func (p *resourcePipe) Stop() {
	p.processMu.Lock()
	defer p.processMu.Unlock()
	p.stopping = true
	if p.process != nil {
		_ = p.process.Kill()
	}
}

type fullRequest struct {
	Method  string          `json:"method"`
	Query   url.Values      `json:"query,omitempty"`
	Body    json.RawMessage `json:"body,omitempty"`
	Profile json.RawMessage `json:"profile,omitempty"`
}

func fullNamespace() string {
	sum := sha256.Sum256([]byte(fullIdentity() + "\x00" + strings.ToLower(filepath.Clean(cfg.ClientDir))))
	return hex.EncodeToString(sum[:])
}
func fullIdentity() string {
	sum := sha256.Sum256([]byte(remote.serverBase() + "\x00" + cfg.Username))
	return hex.EncodeToString(sum[:])
}
func (p *resourcePipe) Close() {
	p.mu.Lock()
	defer p.mu.Unlock()
	p.closeLocked()
}
func (p *resourcePipe) closeLocked() error {
	if p.cmd == nil {
		return nil
	}
	_ = p.input.Close()
	_ = p.cmd.Process.Kill()
	exitErr := <-p.done
	p.processMu.Lock()
	p.process = nil
	p.processMu.Unlock()
	p.cmd = nil
	p.checksum = ""
	p.warnings = nil
	return exitErr
}
func (p *resourcePipe) read(timeout time.Duration) (map[string]any, error) {
	return p.readContext(context.Background(), timeout)
}

func previewError(err error) error {
	if errors.Is(err, context.Canceled) {
		return fmt.Errorf("试穿预览已取消，已选时装保留")
	}
	if errors.Is(err, context.DeadlineExceeded) {
		return fmt.Errorf("试穿预览超过60秒，已停止本机预览；可更换时装或动作后重试")
	}
	return err
}

func (p *resourcePipe) readContext(ctx context.Context, timeout time.Duration) (map[string]any, error) {
	type result struct {
		raw []byte
		err error
	}
	ch := make(chan result, 1)
	reader := p.output
	go func() { raw, err := reader.ReadBytes('\n'); ch <- result{raw, err} }()
	timer := time.NewTimer(timeout)
	defer timer.Stop()
	select {
	case <-ctx.Done():
		p.closeLocked()
		return nil, previewError(ctx.Err())
	case r := <-ch:
		if r.err != nil {
			exitErr := p.closeLocked()
			p.diagnosticMu.Lock()
			detail := strings.Join(p.diagnostics, "\n")
			p.diagnosticMu.Unlock()
			if detail != "" {
				return nil, fmt.Errorf("本地资源组件退出：%s", detail)
			}
			if exitErr != nil {
				return nil, fmt.Errorf("本地资源组件退出（%v）：%w；详情见 gmlocal.log", exitErr, r.err)
			}
			return nil, fmt.Errorf("本地资源管道已关闭：%w；详情见 gmlocal.log", r.err)
		}
		var out map[string]any
		if err := json.Unmarshal(r.raw, &out); err != nil {
			p.closeLocked()
			return nil, fmt.Errorf("本地资源响应无效：%w", err)
		}
		if msg, ok := out["error"].(string); ok && msg != "" {
			return nil, fmt.Errorf("%s", msg)
		}
		return out, nil
	case <-timer.C:
		p.closeLocked()
		return nil, fmt.Errorf("本地资源处理超时；请重新准备资源")
	}
}
func (p *resourcePipe) ensureLocked() error {
	return p.ensureLockedContext(context.Background())
}

func (p *resourcePipe) ensureLockedContext(ctx context.Context) error {
	if err := ctx.Err(); err != nil {
		return previewError(err)
	}
	if p.cmd != nil {
		return nil
	}
	if err := validateClientDir(cfg.ClientDir); err != nil {
		return fmt.Errorf("请先在连接页选择完整客户端目录：%w", err)
	}
	exe := filepath.Join(appDir, "full", "gmresources.exe")
	if _, err := os.Stat(exe); err != nil {
		return fmt.Errorf("缺少本地资源组件，请复制完整 gmlocal 文件夹，不能只复制 EXE")
	}
	root := filepath.Join(appDir, "state", fullNamespace())
	if err := os.MkdirAll(root, 0755); err != nil {
		return err
	}
	cmd := exec.Command(exe, "-resource-bridge", "-no-icons=false", "-root", root, "-client-dir", cfg.ClientDir, "-resource-seeds", filepath.Join(appDir, "full", "configs"))
	cmd.Dir = filepath.Dir(exe)
	cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true}
	input, err := cmd.StdinPipe()
	if err != nil {
		return err
	}
	output, err := cmd.StdoutPipe()
	if err != nil {
		_ = input.Close()
		return err
	}
	stderr, err := cmd.StderrPipe()
	if err != nil {
		_ = input.Close()
		_ = output.Close()
		return err
	}
	p.processMu.Lock()
	if p.stopping {
		err = fmt.Errorf("窗口正在关闭")
	} else {
		err = cmd.Start()
	}
	if err == nil {
		p.process = cmd.Process
	}
	p.processMu.Unlock()
	if err != nil {
		_ = input.Close()
		_ = output.Close()
		_ = stderr.Close()
		return err
	}
	p.cmd, p.input, p.output, p.done = cmd, input, bufio.NewReader(output), make(chan error, 1)
	p.diagnosticMu.Lock()
	p.diagnostics = nil
	p.diagnosticMu.Unlock()
	stderrDone := make(chan struct{})
	go func() {
		defer close(stderrDone)
		scan := bufio.NewScanner(stderr)
		for scan.Scan() {
			line := scan.Text()
			if i := strings.Index(line, "GM_PREVIEW:"); i >= 0 {
				diag("试穿阶段: %s", strings.TrimSpace(line[i+11:]))
				app.Emit("gm.previewProgress", map[string]any{"message": strings.TrimSpace(line[i+11:])})
			} else if i := strings.Index(line, "GM_PROGRESS:"); i >= 0 {
				app.Emit("gm.progress", map[string]any{"message": strings.TrimSpace(line[i+12:])})
			} else {
				diag("资源组件: %s", line)
				p.diagnosticMu.Lock()
				// Keep a bounded tail so startup errors/panics reach the UI.
				runes := []rune(line)
				if len(runes) > 500 {
					line = string(runes[:500]) + "…"
				}
				p.diagnostics = append(p.diagnostics, line)
				if len(p.diagnostics) > 12 {
					p.diagnostics = p.diagnostics[len(p.diagnostics)-12:]
				}
				p.diagnosticMu.Unlock()
			}
		}
	}()
	done := p.done
	// Drain stderr before Wait closes its pipe, preserving the final fatal line.
	go func() { <-stderrDone; done <- cmd.Wait() }()
	ready, err := p.readContext(ctx, 20*time.Minute)
	if err != nil {
		return err
	}
	if ready["ready"] != true {
		p.closeLocked()
		return fmt.Errorf("资源组件未就绪")
	}
	p.checksum = fmt.Sprint(ready["pvf_checksum"])
	if warnings, ok := ready["warnings"].([]any); ok {
		for _, warning := range warnings {
			if text, ok := warning.(string); ok && text != "" {
				p.warnings = append(p.warnings, text)
			}
		}
	}
	return nil
}
func (p *resourcePipe) call(req fullRequest) (map[string]any, error) {
	return p.callContext(context.Background(), req)
}

func (p *resourcePipe) callContext(ctx context.Context, req fullRequest) (map[string]any, error) {
	p.mu.Lock()
	defer p.mu.Unlock()
	if err := p.ensureLockedContext(ctx); err != nil {
		return nil, err
	}
	p.diagnosticMu.Lock()
	p.diagnostics = nil
	p.diagnosticMu.Unlock()
	written := make(chan error, 1)
	input := p.input
	go func() { written <- json.NewEncoder(input).Encode(req) }()
	select {
	case <-ctx.Done():
		p.closeLocked()
		<-written
		return nil, previewError(ctx.Err())
	case err := <-written:
		if err != nil {
			p.closeLocked()
			return nil, err
		}
	}
	return p.readContext(ctx, 2*time.Minute)
}
func cloudFullCall(req fullRequest) (map[string]any, error) {
	return cloudFullCallContext(context.Background(), req)
}

func cloudFullCallContext(ctx context.Context, req fullRequest) (map[string]any, error) {
	var out map[string]any
	path := "/gm/api/desktop/call"
	var body any = req
	switch req.Method {
	case "grant":
		path = "/gm/api/grant"
		body = req.Body
	case "equipment.send":
		path = "/gm/api/equipment/send"
		body = req.Body
	case "equipment.send.batch":
		path = "/gm/api/equipment/send-batch"
		body = req.Body
	}
	if err := remote.callContext(ctx, "POST", path, body, &out); err != nil {
		return nil, previewError(err)
	}
	if msg, ok := out["error"].(string); ok && msg != "" {
		return nil, fmt.Errorf("%s", msg)
	}
	return out, nil
}
func fullGM(p map[string]any) (any, error) {
	return fullGMContext(context.Background(), p)
}

func fullGMContext(ctx context.Context, p map[string]any) (any, error) {
	if !remote.loggedInOK() {
		return nil, errNotLoggedIn
	}
	raw, err := json.Marshal(p)
	if err != nil {
		return nil, err
	}
	var req fullRequest
	if err = json.Unmarshal(raw, &req); err != nil {
		return nil, err
	}
	// Local rendering resolves definitions from the selected PVF. Browser hints
	// contain only profession/grow type; never forward a caller-supplied profile.
	req.Profile = nil
	switch req.Method {
	case "prepare", "overview":
		var cap map[string]any
		if err = remote.call("GET", "/gm/api/desktop/capabilities", nil, &cap); err != nil {
			var httpErr *remoteHTTPError
			if errors.As(err, &httpErr) && httpErr.status == 404 {
				return nil, fmt.Errorf("云服未提供完整 GM 接口，请核对 5051 的 GM 代理配置及 gmbridge 版本：%w", err)
			}
			return nil, fmt.Errorf("完整 GM 连接失败：%w", err)
		}
		if cap["protocol"] != float64(2) {
			return nil, fmt.Errorf("云端GM接口版本不匹配，请更新本批 gmbridge")
		}
		fullResources.mu.Lock()
		err = fullResources.ensureLocked()
		checksum := fullResources.checksum
		warnings := append([]string(nil), fullResources.warnings...)
		fullResources.mu.Unlock()
		if err != nil {
			return nil, err
		}
		if checksum == "" || checksum != fmt.Sprint(cap["pvf_checksum"]) {
			return nil, fmt.Errorf("本机PVF与云服务器不一致，请选择与云服配套的客户端后重新连接")
		}
		out, err := cloudFullCall(req)
		if err == nil {
			out["root"] = "cloud-" + fullIdentity()
			out["pvf_archive"] = filepath.Join(cfg.ClientDir, "Script.pvf")
			out["resource_warnings"] = warnings
		}
		return out, err
	case "items", "item", "item.icon", "item.detail", "filters", "appearance.preview", "appearance.share", "appearance.share.apply":
		diag("GM请求 %s 正在读取本机资源", req.Method)
		out, err := fullResources.callContext(ctx, req)
		if req.Method == "items" && ctx.Err() != nil {
			return nil, catalogReadError(ctx.Err())
		}
		return out, err
	}
	if strings.HasPrefix(req.Method, "rules.") || strings.HasPrefix(req.Method, "patch.") {
		return fullResources.call(req)
	}
	return cloudFullCall(req)
}
