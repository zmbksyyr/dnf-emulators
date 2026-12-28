package clientlogin

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"net/netip"
	"os"
	"path/filepath"
	"strconv"
	"strings"
)

// PrepareStartup runs before RPC handlers are registered. A workbench launch
// always targets loopback. Only ordinary starts import the public server file.
func (s *Service) PrepareStartup(client string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	next := s.cfg
	if client != "" {
		if !filepath.IsAbs(client) || !strings.EqualFold(filepath.Base(client), "DFO.exe") {
			return errors.New("客户端路径须指向 DFO.exe")
		}
		for _, path := range []string{client, filepath.Join(filepath.Dir(client), "Script.pvf")} {
			if st, e := os.Stat(path); e != nil || st.IsDir() {
				return fmt.Errorf("找不到客户端文件 %s，请重新选择目录", path)
			}
		}
		next.ClientPath = filepath.Clean(client)
		next.Portable = true
		next.LocalDebug = true
		next.GamePort = DefaultGamePort
		return s.persistTarget(next)
	}
	raw, err := os.ReadFile(filepath.Join(s.exeDir, "server.json"))
	if errors.Is(err, os.ErrNotExist) {
		return nil
	}
	if err != nil {
		return fmt.Errorf("读取 server.json 失败：%w", err)
	}
	var profile struct {
		Version int    `json:"version"`
		IP      string `json:"ip"`
	}
	if json.Unmarshal(bytes.TrimPrefix(raw, []byte{0xef, 0xbb, 0xbf}), &profile) != nil || profile.Version != 1 {
		return errors.New("server.json 格式错误，请从工作台重新导出")
	}
	ip, e := netip.ParseAddr(profile.IP)
	if e != nil || !ip.Is4() || ip.IsLoopback() || ip.As4()[0] == 0 || ip.As4()[0] >= 224 {
		return errors.New("server.json 的服务器 IPv4 地址无效")
	}
	if next.ServerAddrLocked {
		return errors.New("已有锁定的分发地址，不能应用 server.json")
	}
	next.Portable = true
	next.LocalDebug = false
	next.ServerAddr = "http://" + ip.String() + ":5051"
	next.GamePort = DefaultGamePort
	return s.persistTarget(next)
}

type localSession struct {
	PID     int    `json:"pid"`
	Channel int    `json:"channel"`
	State   string `json:"state"`
}

func readDesk(root string) localSession {
	var session localSession
	raw, e := os.ReadFile(filepath.Join(root, "..", "工作台", "单机", "runtime", "local-session.json"))
	if e != nil || json.Unmarshal(raw, &session) != nil || !processAlive(session.PID) ||
		(session.Channel != 7001 && (session.Channel < 27001 || session.Channel > 27032)) {
		return localSession{}
	}
	return session
}
func launchConfig(cfg Config, dir string) (Config, error) {
	if cfg.Portable && cfg.LocalDebug {
		session := readDesk(dir)
		if session.State != "ready" {
			return cfg, errors.New("本机服务尚未就绪，请查看单机工作台")
		}
		cfg.GamePort = strconv.Itoa(session.Channel)
	}
	return cfg, nil
}
