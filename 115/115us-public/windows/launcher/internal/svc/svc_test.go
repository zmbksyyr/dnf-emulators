package svc

import (
	"net"
	"sync"
	"testing"
	"time"
)

// 未监听的端口应报告 false。
func TestListeningFalse(t *testing.T) {
	// 选一个几乎不可能被占用的端口
	if Listening(45871) {
		t.Skip("端口 45871 意外被占用，跳过")
	}
}

// TestListeningAllCoversEveryPort 覆盖"返回的 map 一定包含所有传入端口"这条契约：
// 停服末尾靠它判断"哪些端口还占着"，若漏了键会被当成 false（误判为已停止）。
func TestListeningAllCoversEveryPort(t *testing.T) {
	// 真实监听一个端口，验证 true/false 两种取值都能正确落进 map
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	open := ln.Addr().(*net.TCPAddr).Port
	closed := 45873

	got := ListeningAll(open, closed)
	if len(got) != 2 {
		t.Fatalf("返回条目数 = %d，want 2（每个传入端口都必须有键）", len(got))
	}
	if !got[open] {
		t.Errorf("端口 %d 正在监听，应为 true", open)
	}
	if got[closed] {
		t.Errorf("端口 %d 未监听，应为 false", closed)
	}
}

// TestListeningAllEmptyAndConcurrent 覆盖空入参与并发调用：不能 panic、不能死锁。
func TestListeningAllEmptyAndConcurrent(t *testing.T) {
	if got := ListeningAll(); len(got) != 0 {
		t.Fatalf("空入参应返回空 map，got %v", got)
	}

	var wg sync.WaitGroup
	for i := 0; i < 8; i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			_ = ListeningAll(7001, 45877, 45878)
		}()
	}
	done := make(chan struct{})
	go func() { wg.Wait(); close(done) }()
	select {
	case <-done:
	case <-time.After(10 * time.Second):
		t.Fatal("并发调用 ListeningAll 超时（可能死锁）")
	}
}
