// Package svc 只负责一件事：报告本机端口有没有被监听。
//
// 历史：这里曾经是本地存储服务（PostgreSQL）的生命周期管理 —— pg_ctl 直调启停、就绪轮询、
// 日志重定向、陈旧 postmaster.pid 自愈。业主 2026-10-05 决策「彻底移除 pgsql 支持」之后
// 只剩内置 SQLite：它没有进程、没有端口，也就没有启停可管，那一整块随之删除。
//
// 现在留下的只有通用端口探测：会话启动前的校验与停止后的端口复核都用它。
// （2026-10-02 起服务端也不再依赖 Redis，缓存相关的启停早就删掉了。）
package svc

import (
	"net"
	"strconv"
	"sync"
	"time"
)

// Listening 报告本机端口是否已被监听。
func Listening(port int) bool {
	conn, err := net.DialTimeout("tcp", net.JoinHostPort("127.0.0.1", strconv.Itoa(port)), 300*time.Millisecond)
	if err != nil {
		return false
	}
	_ = conn.Close()
	return true
}

// ListeningAll 并发探测多个端口，返回「端口 → 是否在监听」。
//
// 为什么并发：停服末尾要复核多个端口，串行探测在**端口已关闭**（即正常情况下）每个都要等满
// 300ms 超时；并发后总耗时等于最慢的那一个，约 300ms。
//
// 注意：返回的 map 一定包含所有传入端口（未监听的为 false），调用方不必再判存在性。
func ListeningAll(ports ...int) map[int]bool {
	out := make(map[int]bool, len(ports))
	if len(ports) == 0 {
		return out
	}
	var (
		mu sync.Mutex
		wg sync.WaitGroup
	)
	wg.Add(len(ports))
	for _, p := range ports {
		go func(port int) {
			defer wg.Done()
			alive := Listening(port)
			mu.Lock()
			out[port] = alive
			mu.Unlock()
		}(p)
	}
	wg.Wait()
	return out
}
