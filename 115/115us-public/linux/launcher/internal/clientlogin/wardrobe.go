package clientlogin

import (
	"bufio"
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"sync"
	"syscall"
	"time"
)

// Tokens remain in Go memory; neither the webview nor local resource process
// receives cloud credentials. Resource RPC and cloud RPC have separate lists.
func wardrobeHTTP(ctx context.Context, base, token, action string, query url.Values, body json.RawMessage) (json.RawMessage, error) {
	method := http.MethodGet
	if body != nil {
		method = http.MethodPost
	}
	path := base + "/api/launcher/wardrobe/" + action
	if len(query) > 0 {
		path += "?" + query.Encode()
	}
	req, err := http.NewRequestWithContext(ctx, method, path, bytes.NewReader(body))
	if err != nil {
		return nil, err
	}
	req.Header.Set("Authorization", "Bearer "+token)
	req.Header.Set("Content-Type", "application/json")
	client := &http.Client{Timeout: 100 * time.Second, CheckRedirect: func(_ *http.Request, _ []*http.Request) error { return http.ErrUseLastResponse }}
	resp, err := client.Do(req)
	if err != nil {
		return nil, fmt.Errorf("云端未响应，请查询原订单或重试：%w", err)
	}
	defer resp.Body.Close()
	raw, err := io.ReadAll(io.LimitReader(resp.Body, 8<<20))
	if err != nil {
		return nil, err
	}
	var failure struct {
		Error string `json:"error"`
	}
	_ = json.Unmarshal(raw, &failure)
	if resp.StatusCode/100 != 2 || failure.Error != "" {
		if failure.Error == "" {
			failure.Error = "时装云端接口不可用，请联系管理员更新配套服务"
		}
		return nil, fmt.Errorf("%s", failure.Error)
	}
	if !json.Valid(raw) {
		return nil, fmt.Errorf("云端数据格式错误")
	}
	return raw, nil
}
func (s *Service) WardrobeCloud(ctx context.Context, raw json.RawMessage) (any, error) {
	var req struct {
		Action string          `json:"action"`
		Query  url.Values      `json:"query"`
		Body   json.RawMessage `json:"body"`
	}
	if err := json.Unmarshal(raw, &req); err != nil {
		return nil, err
	}
	methods := map[string]bool{"init": false, "showcase": false, "mine": false, "favorites": false, "orders": false, "rankings": false, "equipped": false, "publish": true, "purchase": true, "delete": true, "favorite": true, "retry": true}
	post, ok := methods[req.Action]
	if !ok {
		return nil, fmt.Errorf("不允许的时装云端操作")
	}
	return s.cloudCall(ctx, "wardrobe", req.Action, req.Query, req.Body, post)
}

// CharacterCloud 提供角色穿戴栏与名望查询，鉴权复用 wardrobe_token。
func (s *Service) CharacterCloud(ctx context.Context, raw json.RawMessage) (any, error) {
	var req struct {
		Action string          `json:"action"`
		Query  url.Values      `json:"query"`
		Body   json.RawMessage `json:"body"`
	}
	if err := json.Unmarshal(raw, &req); err != nil {
		return nil, err
	}
	methods := map[string]bool{"equipped": false, "fame": false}
	post, ok := methods[req.Action]
	if !ok {
		return nil, fmt.Errorf("不允许的角色云端操作")
	}
	for key := range req.Query {
		if key != "character" {
			return nil, fmt.Errorf("不允许的查询参数")
		}
	}
	return s.cloudCall(ctx, "character", req.Action, req.Query, req.Body, post)
}

// cloudCall 统一处理 wardrobe/character 两组玩家自服务接口的鉴权与转发。
func (s *Service) cloudCall(ctx context.Context, group, action string, query url.Values, body json.RawMessage, post bool) (json.RawMessage, error) {
	if post && body == nil {
		body = json.RawMessage(`{}`)
	}
	if !post {
		body = nil
	}
	s.mu.Lock()
	if s.lastLogin == nil || s.lastLogin.WardrobeToken == "" {
		s.mu.Unlock()
		return nil, fmt.Errorf("请登录账号；若已登录，请更新配套 5051 服务后重新登录")
	}
	token := s.lastLogin.WardrobeToken
	// 生效地址而非渠道地址：勾选本地调试时时装/角色云查询也要打到本机 5051，
	// 与登录、公告、payload 保持同一个目标，免得半外网半本机对不上票据。
	addr := s.cfg.EffectiveServerAddr()
	epoch := s.authEpoch
	s.mu.Unlock()
	api, err := NewAPIClient(addr)
	if err != nil {
		return nil, err
	}
	result, err := cloudHTTP(ctx, api.Base, token, group, action, query, body)
	s.mu.Lock()
	stale := epoch != s.authEpoch
	s.mu.Unlock()
	if stale {
		return nil, fmt.Errorf("账号已切换，请刷新")
	}
	return result, err
}

// cloudHTTP 发起 /api/launcher/<group>/<action> 请求。
func cloudHTTP(ctx context.Context, base, token, group, action string, query url.Values, body json.RawMessage) (json.RawMessage, error) {
	method := http.MethodGet
	if body != nil {
		method = http.MethodPost
	}
	path := fmt.Sprintf("%s/api/launcher/%s/%s", base, group, action)
	if len(query) > 0 {
		path += "?" + query.Encode()
	}
	req, err := http.NewRequestWithContext(ctx, method, path, bytes.NewReader(body))
	if err != nil {
		return nil, err
	}
	req.Header.Set("Authorization", "Bearer "+token)
	req.Header.Set("Content-Type", "application/json")
	client := &http.Client{Timeout: 100 * time.Second, CheckRedirect: func(_ *http.Request, _ []*http.Request) error { return http.ErrUseLastResponse }}
	resp, err := client.Do(req)
	if err != nil {
		return nil, fmt.Errorf("云端未响应，请查询原订单或重试：%w", err)
	}
	defer resp.Body.Close()
	raw, err := io.ReadAll(io.LimitReader(resp.Body, 8<<20))
	if err != nil {
		return nil, err
	}
	var failure struct {
		Error string `json:"error"`
	}
	_ = json.Unmarshal(raw, &failure)
	if resp.StatusCode/100 != 2 || failure.Error != "" {
		if failure.Error == "" {
			failure.Error = "时装云端接口不可用，请联系管理员更新配套服务"
		}
		return nil, fmt.Errorf("%s", failure.Error)
	}
	if !json.Valid(raw) {
		return nil, fmt.Errorf("云端数据格式错误")
	}
	return raw, nil
}
func (s *Service) WardrobeLocal(ctx context.Context, raw json.RawMessage, progress func(string)) (any, error) {
	var req wardrobeLocalRequest
	if err := json.Unmarshal(raw, &req); err != nil {
		return nil, err
	}
	switch req.Method {
	case "prepare", "wardrobe.catalog", "wardrobe.resolve", "appearance.preview", "appearance.share", "appearance.share.apply", "item.icon", "item.detail":
	default:
		return nil, fmt.Errorf("不允许的本地时装操作")
	}
	s.mu.Lock()
	if s.lastLogin == nil {
		s.mu.Unlock()
		return nil, fmt.Errorf("请先登录账号")
	}
	clientPath := s.cfg.ClientPath
	epoch := s.authEpoch
	s.mu.Unlock()
	if !filepath.IsAbs(clientPath) {
		clientPath = filepath.Join(s.exeDir, clientPath)
	}
	out, err := s.wardrobe.call(ctx, s.exeDir, filepath.Dir(clientPath), req, progress)
	s.mu.Lock()
	stale := epoch != s.authEpoch
	s.mu.Unlock()
	if stale {
		return nil, fmt.Errorf("账号已切换，本次预览已失效")
	}
	return out, err
}
func (s *Service) CancelWardrobe() { s.wardrobe.cancel() }

type wardrobeLocalRequest struct {
	Method string          `json:"method"`
	Query  url.Values      `json:"query,omitempty"`
	Body   json.RawMessage `json:"body,omitempty"`
}
type wardrobeResources struct {
	op                  sync.Mutex
	mu                  sync.Mutex
	process             *os.Process
	cancelOp            context.CancelFunc
	cmd                 *exec.Cmd
	input               io.WriteCloser
	output              *bufio.Reader
	done                chan struct{}
	diagnostics         []string
	clientDir, checksum string
}

func (p *wardrobeResources) cancel() {
	p.mu.Lock()
	defer p.mu.Unlock()
	if p.cancelOp != nil {
		p.cancelOp()
	}
	if p.process != nil {
		_ = p.process.Kill()
	}
}
func (p *wardrobeResources) closeLocked() {
	if p.cmd == nil {
		return
	}
	_ = p.input.Close()
	_ = p.cmd.Process.Kill()
	<-p.done
	p.mu.Lock()
	p.process = nil
	p.mu.Unlock()
	p.cmd = nil
	p.checksum = ""
}
func (p *wardrobeResources) read(ctx context.Context) (map[string]any, error) {
	type response struct {
		raw []byte
		err error
	}
	ch := make(chan response, 1)
	reader := p.output
	go func() { raw, err := reader.ReadBytes('\n'); ch <- response{raw, err} }()
	select {
	case <-ctx.Done():
		p.closeLocked()
		return nil, fmt.Errorf("本地处理已取消或超时，搭配保留，可重试")
	case r := <-ch:
		if r.err != nil {
			p.closeLocked()
			p.mu.Lock()
			detail := strings.Join(p.diagnostics, "\n")
			p.mu.Unlock()
			return nil, fmt.Errorf("资源组件已退出，请检查本地文件后重新准备：%s", detail)
		}
		var out map[string]any
		if err := json.Unmarshal(r.raw, &out); err != nil {
			p.closeLocked()
			return nil, err
		}
		if msg, ok := out["error"].(string); ok && msg != "" {
			return nil, fmt.Errorf("%s", msg)
		}
		return out, nil
	}
}
func (p *wardrobeResources) start(ctx context.Context, exeDir, clientDir string, progress func(string)) error {
	if p.cmd != nil {
		select {
		case <-p.done:
			p.closeLocked()
		default:
			if p.clientDir == clientDir {
				return nil
			}
			p.closeLocked()
		}
	}
	for _, name := range []string{"DFO.exe", "Script.pvf", "sk.dat", "ImagePacks2"} {
		if _, err := os.Stat(filepath.Join(clientDir, name)); err != nil {
			return fmt.Errorf("缺少本地游戏文件 %s，请在设置中选择完整客户端", name)
		}
	}
	exe := filepath.Join(exeDir, "cloud-wardrobe", "gmresources.exe")
	if _, err := os.Stat(exe); err != nil {
		return fmt.Errorf("缺少时装资源组件，请复制本次完整登录器更新文件")
	}
	sum := sha256.Sum256([]byte(strings.ToLower(filepath.Clean(clientDir))))
	root := filepath.Join(exeDir, "cloud-wardrobe", "cache", hex.EncodeToString(sum[:16]))
	if err := os.MkdirAll(root, 0755); err != nil {
		return err
	}
	cmd := exec.Command(exe, "-resource-bridge", "-no-icons=false", "-root", root, "-client-dir", clientDir, "-resource-seeds", filepath.Join(exeDir, "cloud-wardrobe", "configs"))
	cmd.Dir = filepath.Dir(exe)
	cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true}
	input, err := cmd.StdinPipe()
	if err != nil {
		return err
	}
	output, err := cmd.StdoutPipe()
	if err != nil {
		input.Close()
		return err
	}
	stderr, err := cmd.StderrPipe()
	if err != nil {
		input.Close()
		output.Close()
		return err
	}
	p.mu.Lock()
	if ctx.Err() != nil {
		err = ctx.Err()
	} else {
		err = cmd.Start()
	}
	if err == nil {
		p.process = cmd.Process
		p.diagnostics = nil
	}
	p.mu.Unlock()
	if err != nil {
		input.Close()
		output.Close()
		stderr.Close()
		return err
	}
	p.cmd, p.input, p.output, p.done, p.clientDir = cmd, input, bufio.NewReader(output), make(chan struct{}), clientDir
	stderrDone := make(chan struct{})
	go func() {
		defer close(stderrDone)
		scan := bufio.NewScanner(stderr)
		scan.Buffer(make([]byte, 4096), 1<<20)
		for scan.Scan() {
			line := scan.Text()
			p.mu.Lock()
			if len(line) > 1000 {
				line = line[:1000]
			}
			p.diagnostics = append(p.diagnostics, line)
			if len(p.diagnostics) > 8 {
				p.diagnostics = p.diagnostics[len(p.diagnostics)-8:]
			}
			p.mu.Unlock()
			for _, prefix := range []string{"GM_PROGRESS:", "GM_PREVIEW:", "GM_CATALOG:"} {
				if at := strings.Index(line, prefix); at >= 0 && progress != nil {
					progress(strings.TrimSpace(line[at+len(prefix):]))
					break
				}
			}
		}
	}()
	done := p.done
	go func() { <-stderrDone; _ = cmd.Wait(); close(done) }()
	ready, err := p.read(ctx)
	if err != nil {
		return err
	}
	if ready["ready"] != true {
		p.closeLocked()
		return fmt.Errorf("本地资源尚未就绪")
	}
	p.checksum, _ = ready["pvf_checksum"].(string)
	return nil
}
func (p *wardrobeResources) call(parent context.Context, exeDir, clientDir string, req wardrobeLocalRequest, progress func(string)) (any, error) {
	if !p.op.TryLock() {
		return nil, fmt.Errorf("本地资源正在处理，请稍候或取消当前操作")
	}
	defer p.op.Unlock()
	budget := 70 * time.Second
	if req.Method == "prepare" {
		budget = 20 * time.Minute
	}
	ctx, cancel := context.WithTimeout(parent, budget)
	defer cancel()
	p.mu.Lock()
	p.cancelOp = cancel
	p.mu.Unlock()
	defer func() { p.mu.Lock(); p.cancelOp = nil; p.mu.Unlock() }()
	if err := p.start(ctx, exeDir, clientDir, progress); err != nil {
		return nil, err
	}
	if req.Method == "prepare" {
		req.Method = "wardrobe.prepare"
	}
	write := make(chan error, 1)
	input := p.input
	go func() { write <- json.NewEncoder(input).Encode(req) }()
	select {
	case <-ctx.Done():
		p.closeLocked()
		return nil, ctx.Err()
	case err := <-write:
		if err != nil {
			p.closeLocked()
			return nil, err
		}
	}
	return p.read(ctx)
}
