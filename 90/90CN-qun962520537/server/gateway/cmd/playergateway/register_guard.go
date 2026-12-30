package main

import (
	"encoding/json"
	"net"
	"os"
	"strings"
	"sync"
	"time"
)

// registerGuard 限制"同一机器码 或 同一公网IP"只能注册一个账号。
// 数据持久化到 JSONL 文件，进程重启后自动恢复。
type registerGuard struct {
	mu       sync.Mutex
	path     string
	byDevice map[string]string // device -> account
	byIP     map[string]string // ip -> account
}

type registerBinding struct {
	Device  string `json:"device"`
	IP      string `json:"ip"`
	Account string `json:"account"`
	At      string `json:"at"`
}

func newRegisterGuard(path string) *registerGuard {
	g := &registerGuard{
		path:     path,
		byDevice: make(map[string]string),
		byIP:     make(map[string]string),
	}
	if path == "" {
		return g
	}
	f, err := os.Open(path)
	if err != nil {
		return g
	}
	defer f.Close()
	dec := json.NewDecoder(f)
	for {
		var b registerBinding
		if err := dec.Decode(&b); err != nil {
			break
		}
		if b.Device != "" {
			g.byDevice[strings.ToLower(b.Device)] = b.Account
		}
		if b.IP != "" {
			g.byIP[b.IP] = b.Account
		}
	}
	return g
}

// Allow 返回是否允许注册；reason 用于日志。
func (g *registerGuard) Allow(device, ip string) (bool, string) {
	device = strings.ToLower(strings.TrimSpace(device))
	ip = strings.TrimSpace(ip)
	g.mu.Lock()
	defer g.mu.Unlock()
	if device != "" {
		if acc, ok := g.byDevice[device]; ok && acc != "" {
			return false, "device bound to " + acc
		}
	}
	if ip != "" && isPublicIP(ip) {
		if acc, ok := g.byIP[ip]; ok && acc != "" {
			return false, "ip bound to " + acc
		}
	}
	return true, ""
}

func (g *registerGuard) Record(device, ip, account string) {
	device = strings.ToLower(strings.TrimSpace(device))
	ip = strings.TrimSpace(ip)
	if device == "" && ip == "" {
		return
	}
	g.mu.Lock()
	defer g.mu.Unlock()
	if device != "" {
		g.byDevice[device] = account
	}
	if ip != "" && isPublicIP(ip) {
		g.byIP[ip] = account
	}
	if g.path == "" {
		return
	}
	b := registerBinding{Device: device, IP: ip, Account: account, At: time.Now().UTC().Format(time.RFC3339)}
	raw, err := json.Marshal(b)
	if err != nil {
		return
	}
	f, err := os.OpenFile(g.path, os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0o600)
	if err != nil {
		return
	}
	defer f.Close()
	f.Write(append(raw, '\n'))
}

func isPublicIP(s string) bool {
	ip := net.ParseIP(s)
	if ip == nil {
		return false
	}
	return !(ip.IsPrivate() || ip.IsLoopback() || ip.IsLinkLocalUnicast() || ip.IsUnspecified())
}
