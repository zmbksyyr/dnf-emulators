// [115US-NEW:gmlocal] 二开新增（上游基线无此文件）
package main

// 5051 gmtool 远程客户端：cookie 会话 + GM API 封装。
// 接口形状与服务端 cmd/gmtool（115-main）保持一致：
//   POST /api/account/login            {username,password} → cookie dfo_gm_session + {ok,username,scope}
//   GET  /api/gm/account/find?username=
//   POST /api/gm/account/password      {username,new_password}
//   POST /api/gm/account/rename        {old_username,new_username}
//   GET  /api/gm/characters?account_id=
//   POST /api/gm/character/level       {character_id,level}
//   POST /api/gm/character/gold        {character_id,gold}
//   POST /api/gm/cera/grant            {account_id,amount,reason}
//   GET  /api/mail/list?account=&status=
//   POST /gm/api/grant                 实际游戏邮件/背包发放，见 operations.go
//   POST /gm/api/equipment/send[-batch] 单件/批量装备打造
//   POST /api/mail/revoke              {id}
//   POST /api/vault/send               {account,character,template,amount}

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/cookiejar"
	"net/url"
	"strconv"
	"strings"
	"sync"
	"time"
)

var (
	errNotLoggedIn        = errors.New("尚未登录服务器")
	errUnauthorized       = errors.New("授权已失效，请重新登录")
	errForbidden          = errors.New("当前账号没有该功能的 GM 权限")
	errBridgeUnauthorized = errors.New("5051 登录有效，但 GM 桥鉴权失败；请更新云服 ServerLauncher.exe，并用新启动器重启 GM 后台，使 gmtool 与 gmbridge 使用同一令牌")
)

type remoteHTTPError struct {
	status  int
	message string
}

func (e *remoteHTTPError) Error() string { return e.message }

type remoteClient struct {
	mu       sync.Mutex
	base     string
	client   *http.Client
	username string
	scope    string
	loggedIn bool
}

func newRemoteClient() *remoteClient {
	jar, _ := cookiejar.New(nil)
	return &remoteClient{
		client: &http.Client{
			Jar:           jar,
			Timeout:       45 * time.Second,
			CheckRedirect: func(req *http.Request, via []*http.Request) error { return http.ErrUseLastResponse },
		},
	}
}

// login 登录 5051 gmtool（admin 授权）。
func (c *remoteClient) login(addr, port, username, password string) (scope string, err error) {
	base, err := serverURL(addr, port)
	if err != nil {
		return "", err
	}
	// A failed switch must never retain the previous administrator session.
	c.mu.Lock()
	c.loggedIn = false
	c.client.Jar, _ = cookiejar.New(nil)
	c.mu.Unlock()
	var out struct {
		OK       bool   `json:"ok"`
		Error    string `json:"error"`
		Username string `json:"username"`
		Scope    string `json:"scope"`
	}
	if err := postJSON(c.client, base+"/api/account/login",
		map[string]string{"username": username, "password": password}, &out); err != nil {
		return "", err
	}
	if !out.OK {
		if out.Error != "" {
			return "", errors.New(out.Error)
		}
		return "", errors.New("登录失败，请检查用户名或密码")
	}
	c.mu.Lock()
	c.base = base
	c.username = out.Username
	c.scope = out.Scope
	c.loggedIn = true
	c.mu.Unlock()
	return out.Scope, nil
}

func (c *remoteClient) logout() {
	if c.loggedInOK() {
		var out map[string]any
		_ = c.call(http.MethodPost, "/api/account/logout", map[string]any{}, &out)
	}
	c.mu.Lock()
	c.loggedIn = false
	c.client.Jar, _ = cookiejar.New(nil)
	c.mu.Unlock()
}

func (c *remoteClient) loggedInOK() bool {
	c.mu.Lock()
	defer c.mu.Unlock()
	return c.loggedIn
}

func (c *remoteClient) serverBase() string {
	c.mu.Lock()
	defer c.mu.Unlock()
	return c.base
}

// call 执行已登录的 API 请求。
func (c *remoteClient) call(method, path string, body any, out any) error {
	return c.callContext(context.Background(), method, path, body, out)
}

func (c *remoteClient) callContext(ctx context.Context, method, path string, body any, out any) error {
	if !c.loggedInOK() {
		return errNotLoggedIn
	}
	base := c.serverBase()
	err := requestJSON(ctx, c.client, method, base+path, body, out)
	if errors.Is(err, errUnauthorized) {
		// A proxied 401 can originate from the bridge, not the login session.
		// Probe only the read-only session endpoint; never replay a GM write.
		if strings.HasPrefix(path, "/gm/") {
			var me struct {
				OK bool `json:"ok"`
			}
			checkErr := requestJSON(ctx, c.client, http.MethodGet, base+"/api/account/me", nil, &me)
			if checkErr == nil && me.OK {
				return errBridgeUnauthorized
			}
			if checkErr != nil && !errors.Is(checkErr, errUnauthorized) {
				return fmt.Errorf("GM 接口拒绝授权，登录状态核对失败，请重试连接：%w", checkErr)
			}
		}
		c.mu.Lock()
		c.loggedIn = false
		c.mu.Unlock()
	}
	return err
}

// ---------- GM API 封装 ----------

type remoteAccount struct {
	AccountID uint64 `json:"account_id"`
	Username  string `json:"username"`
	Cera      int64  `json:"cera"`
}

type remoteCharacter struct {
	CharacterID uint64 `json:"character_id"`
	Name        string `json:"name"`
	ClassName   string `json:"class_name"`
	Profession  int32  `json:"profession"`
	Level       uint32 `json:"level"`
	Gold        uint64 `json:"gold"`
	Deleted     bool   `json:"deleted"`
}

// Keep the UI DTO stable while decoding the actual 5051 contract.
func (c *remoteCharacter) UnmarshalJSON(raw []byte) error {
	type plain remoteCharacter
	var wire struct {
		plain
		ID        uint64     `json:"id"`
		DeletedAt *time.Time `json:"deleted_at"`
	}
	if err := json.Unmarshal(raw, &wire); err != nil {
		return err
	}
	*c = remoteCharacter(wire.plain)
	if wire.ID != 0 {
		c.CharacterID = wire.ID
	}
	c.Deleted = c.Deleted || wire.DeletedAt != nil
	return nil
}

func serverURL(addr, port string) (string, error) {
	addr = strings.TrimSpace(addr)
	if !strings.Contains(addr, "://") {
		addr = "http://" + addr
	}
	u, err := url.Parse(addr)
	if err != nil || u.Hostname() == "" || (u.Scheme != "http" && u.Scheme != "https") || u.User != nil || (u.Path != "" && u.Path != "/") || u.RawQuery != "" || u.Fragment != "" {
		return "", errors.New("请输入服务器 IP、域名或 http(s)://域名，不含路径和账号密码")
	}
	if u.Port() != "" {
		port = u.Port()
	}
	if port == "" {
		if u.Scheme == "https" {
			port = "443"
		} else {
			port = "5051"
		}
	}
	n, err := strconv.Atoi(port)
	if err != nil || n < 1 || n > 65535 {
		return "", errors.New("端口需在 1–65535 之间")
	}
	u.Host = net.JoinHostPort(u.Hostname(), port)
	u.Path = ""
	return u.String(), nil
}

func (c *remoteClient) accountFind(username string) (*remoteAccount, error) {
	var out struct {
		OK        bool   `json:"ok"`
		Error     string `json:"error"`
		AccountID uint64 `json:"account_id"`
		Username  string `json:"username"`
		Cera      int64  `json:"cera"`
	}
	if err := c.call(http.MethodGet, "/api/gm/account/find?username="+url.QueryEscape(username), nil, &out); err != nil {
		return nil, err
	}
	if !out.OK {
		return nil, apiError(out.Error, "账号不存在")
	}
	return &remoteAccount{AccountID: out.AccountID, Username: out.Username, Cera: out.Cera}, nil
}

func (c *remoteClient) characters(accountID uint64) ([]remoteCharacter, int64, error) {
	var out struct {
		OK         bool              `json:"ok"`
		Error      string            `json:"error"`
		Cera       int64             `json:"cera"`
		Characters []remoteCharacter `json:"characters"`
		Count      int               `json:"count"`
	}
	if err := c.call(http.MethodGet, fmt.Sprintf("/api/gm/characters?account_id=%d", accountID), nil, &out); err != nil {
		return nil, 0, err
	}
	if !out.OK {
		return nil, 0, apiError(out.Error, "查询角色失败")
	}
	return out.Characters, out.Cera, nil
}

func (c *remoteClient) mailList(account string, status string) ([]map[string]any, error) {
	var out struct {
		OK    bool             `json:"ok"`
		Error string           `json:"error"`
		Mails []map[string]any `json:"mails"`
	}
	if err := c.call(http.MethodGet,
		fmt.Sprintf("/api/mail/list?account=%s&status=%s", url.QueryEscape(account), url.QueryEscape(status)),
		nil, &out); err != nil {
		return nil, err
	}
	if !out.OK {
		return nil, apiError(out.Error, "查询邮件失败")
	}
	return out.Mails, nil
}

func apiError(msg, fallback string) error {
	if msg != "" {
		return errors.New(msg)
	}
	return errors.New(fallback)
}

// ---------- HTTP 基础 ----------

func requestJSON(ctx context.Context, client *http.Client, method, full string, body, out any) error {
	var reader io.Reader
	if body != nil {
		raw, err := json.Marshal(body)
		if err != nil {
			return err
		}
		reader = bytes.NewReader(raw)
	}
	req, err := http.NewRequestWithContext(ctx, method, full, reader)
	if err != nil {
		return err
	}
	if body != nil {
		req.Header.Set("Content-Type", "application/json")
	}
	resp, err := client.Do(req)
	if err != nil {
		return fmt.Errorf("无法连接服务器 %s: %w", full, err)
	}
	defer resp.Body.Close()
	return decodeResponse(resp, out)
}

func postJSON(client *http.Client, full string, body any, out any) error {
	raw, err := json.Marshal(body)
	if err != nil {
		return err
	}
	resp, err := client.Post(full, "application/json", bytes.NewReader(raw))
	if err != nil {
		return fmt.Errorf("无法连接服务器 %s: %w", full, err)
	}
	defer resp.Body.Close()
	return decodeResponse(resp, out)
}

func getJSON(client *http.Client, full string, out any) error {
	resp, err := client.Get(full)
	if err != nil {
		return fmt.Errorf("无法连接服务器 %s: %w", full, err)
	}
	defer resp.Body.Close()
	return decodeResponse(resp, out)
}

func decodeResponse(resp *http.Response, out any) error {
	raw, err := io.ReadAll(io.LimitReader(resp.Body, 8<<20))
	if err != nil {
		return err
	}
	switch resp.StatusCode {
	case http.StatusUnauthorized:
		return errUnauthorized
	case http.StatusForbidden:
		return errForbidden
	}
	if resp.StatusCode >= 400 {
		var errOut struct {
			Error string `json:"error"`
		}
		if json.Unmarshal(raw, &errOut) == nil && errOut.Error != "" {
			return &remoteHTTPError{status: resp.StatusCode, message: errOut.Error}
		}
		return &remoteHTTPError{status: resp.StatusCode, message: fmt.Sprintf("服务器错误 HTTP %d", resp.StatusCode)}
	}
	if resp.StatusCode >= 300 {
		return errors.New("管理接口发生重定向，请检查服务器地址或重新登录")
	}
	if strings.Contains(resp.Header.Get("Content-Type"), "text/html") {
		return errors.New("服务器返回网页：完整 GM 尚未启用或登录已过期，请检查 5051 与 gmbridge")
	}
	if err := json.Unmarshal(raw, out); err != nil {
		return fmt.Errorf("响应解析失败: %w", err)
	}
	return nil
}

// pingTCP 测量到服务器的 TCP 连接往返耗时（毫秒）。
func pingTCP(addr, port string) (int, error) {
	target := net.JoinHostPort(strings.TrimSpace(addr), port)
	start := time.Now()
	conn, err := net.DialTimeout("tcp", target, 4*time.Second)
	if err != nil {
		return 0, err
	}
	_ = conn.Close()
	return int(time.Since(start).Milliseconds()), nil
}
