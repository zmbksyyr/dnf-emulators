// Package ports 提供端口监听探测与占用进程解析（设计文档 §5.3）。
//
// 探测方式：TCP Dial（不区分监听地址族），占用 PID 通过一次性的
// `netstat -ano` 快照解析，进程名用 OpenProcess + QueryFullProcessImageName
// 获取（权限要求低，且不受 tasklist 受限环境影响）。
package ports

import (
	"net"
	"path/filepath"
	"strconv"
	"strings"
	"time"

	"dfolauncher/internal/proc"

	"golang.org/x/sys/windows"
)

// Status 描述一个端口的监听状态。
type Status struct {
	Host      string `json:"host"`
	Port      int    `json:"port"`
	Listening bool   `json:"listening"`
	PID       int    `json:"pid,omitempty"`
	Process   string `json:"process,omitempty"`
}

// Is 判断占用进程名是否以给定前缀开头（大小写不敏感）。
func (s Status) Is(names ...string) bool {
	if s.Process == "" {
		return false
	}
	p := strings.ToLower(s.Process)
	for _, n := range names {
		if strings.HasPrefix(p, strings.ToLower(n)) {
			return true
		}
	}
	return false
}

// ProbeAll 探测多个端口（共享一次进程快照）。
func ProbeAll(portsList ...int) map[int]Status {
	snap := takeSnapshot()
	out := make(map[int]Status, len(portsList))
	for _, port := range portsList {
		out[port] = probeOne(port, snap)
	}
	return out
}

// Probe 探测单个端口。
func Probe(port int) Status {
	return probeOne(port, takeSnapshot())
}

func probeOne(port int, snap snapshot) Status {
	st := Status{Host: "127.0.0.1", Port: port}
	conn, err := net.DialTimeout("tcp",
		net.JoinHostPort(st.Host, strconv.Itoa(port)), 350*time.Millisecond)
	if err != nil {
		return st
	}
	_ = conn.Close()
	st.Listening = true
	if pid, ok := snap.portPID[port]; ok {
		st.PID = pid
		st.Process = processName(pid)
	}
	return st
}

type snapshot struct {
	portPID map[int]int
}

func takeSnapshot() snapshot {
	s := snapshot{portPID: map[int]int{}}

	if out, err := proc.Command("netstat", "-ano").Output(); err == nil {
		for _, line := range strings.Split(string(out), "\n") {
			f := strings.Fields(strings.TrimSpace(line))
			if len(f) < 5 {
				continue
			}
			if !strings.EqualFold(f[0], "TCP") && !strings.EqualFold(f[0], "TCPv6") {
				continue
			}
			if !strings.EqualFold(f[3], "LISTENING") {
				continue
			}
			portStr := f[1]
			if i := strings.LastIndex(portStr, ":"); i >= 0 {
				portStr = portStr[i+1:]
			}
			port, err := strconv.Atoi(portStr)
			if err != nil {
				continue
			}
			pid, err := strconv.Atoi(f[4])
			if err != nil {
				continue
			}
			if _, exists := s.portPID[port]; !exists {
				s.portPID[port] = pid
			}
		}
	}
	return s
}

// processName 通过 Win32 API 获取 PID 对应的可执行文件名（含扩展名）。
// 受限权限下可能失败，返回空字符串由调用方降级处理。
func processName(pid int) string {
	h, err := windows.OpenProcess(windows.PROCESS_QUERY_LIMITED_INFORMATION, false, uint32(pid))
	if err != nil {
		return ""
	}
	defer windows.CloseHandle(h)
	buf := make([]uint16, windows.MAX_PATH)
	size := uint32(len(buf))
	if err := windows.QueryFullProcessImageName(h, 0, &buf[0], &size); err != nil {
		return ""
	}
	return filepath.Base(windows.UTF16ToString(buf[:size]))
}
