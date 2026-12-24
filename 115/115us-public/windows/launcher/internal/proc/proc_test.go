package proc

import (
	"os/exec"
	"sync"
	"testing"
	"time"
)

// TestKillTreeEndsProcessTree 验证 KillTree 能结束进程树。
// 这里用 cmd 派生一个无害的子进程（回环 ping）来模拟"客户端 + CEF/BlackCipher"的形态，
// 不涉及游戏客户端，也不产生外部网络流量。
func TestKillTreeEndsProcessTree(t *testing.T) {
	cmd := exec.Command("cmd", "/c", "ping", "-n", "30", "127.0.0.1")
	if err := cmd.Start(); err != nil {
		t.Skipf("无法启动测试进程：%v", err)
	}
	pid := cmd.Process.Pid
	defer func() { _ = cmd.Wait() }()

	if !processAlive(pid) {
		t.Fatal("测试进程未成功启动")
	}
	if err := KillTree(pid); err != nil {
		t.Fatalf("KillTree 失败：%v", err)
	}

	// 进程结束是异步的，给它一点时间
	deadline := time.Now().Add(5 * time.Second)
	for time.Now().Before(deadline) {
		if !processAlive(pid) {
			return
		}
		time.Sleep(100 * time.Millisecond)
	}
	t.Fatal("KillTree 调用后进程仍然存活")
}

func TestKillTreeRejectsInvalidPID(t *testing.T) {
	if err := KillTree(0); err == nil {
		t.Error("PID 0 应返回错误")
	}
	if err := KillTree(-1); err == nil {
		t.Error("负数 PID 应返回错误")
	}
}

// TestKillByNamesSkipsAbsentProcesses 覆盖提速的关键前提：**目标进程不存在时不应起
// taskkill 子进程**（那是约 240ms 的纯等待，6 个串行就是 1.4 秒）。
// 用绝不存在的镜像名验证"没命中就快速返回"，且总耗时远低于逐次 taskkill。
func TestKillByNamesSkipsAbsentProcesses(t *testing.T) {
	absent := []string{
		"no-such-proc-aaa-1.exe",
		"no-such-proc-bbb-2.exe",
		"no-such-proc-ccc-3.exe",
		"no-such-proc-ddd-4.exe",
		"no-such-proc-eee-5.exe",
		"no-such-proc-fff-6.exe",
	}
	start := time.Now()
	hit := KillByNames(absent...)
	elapsed := time.Since(start)

	if len(hit) != 0 {
		t.Fatalf("不存在的进程不应出现在命中列表：%v", hit)
	}
	// 逐个 taskkill 这 6 个约 1.4 秒；跳过 taskkill 后应该只要进程快照的开销。
	if elapsed > 700*time.Millisecond {
		t.Fatalf("目标进程缺席时应跳过 taskkill，实际耗时 %v（疑似逐个起了 taskkill）", elapsed)
	}
}

// TestKillByNamesEmptyInput 覆盖空入参：不 panic、不返回命中。
func TestKillByNamesEmptyInput(t *testing.T) {
	if hit := KillByNames(); len(hit) != 0 {
		t.Fatalf("空入参应返回空，got %v", hit)
	}
}

// TestKillByNamesConcurrency 覆盖并发调用的安全性（停服可能与其它路径并发触发）。
func TestKillByNamesConcurrency(t *testing.T) {
	var wg sync.WaitGroup
	for i := 0; i < 6; i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			_ = KillByNames("no-such-proc-xyz.exe", "no-such-proc-uvw.exe")
		}()
	}
	done := make(chan struct{})
	go func() { wg.Wait(); close(done) }()
	select {
	case <-done:
	case <-time.After(15 * time.Second):
		t.Fatal("并发调用 KillByNames 超时（可能死锁）")
	}
}

func TestTerminateRejectsInvalidPID(t *testing.T) {
	if err := Terminate(0); err == nil {
		t.Error("PID 0 应返回错误")
	}
}

// TestVolumeKind 验证卷类型识别能给出可读结果（诊断包用它解释"某个进程看不到客户端目录"）。
func TestVolumeKind(t *testing.T) {
	kind := VolumeKind(t.TempDir())
	if kind == "" {
		t.Fatal("卷类型识别返回空")
	}
	t.Logf("临时目录所在卷：%s", kind)
}

// TestExitWaiterWakesOnProcessExit 是"一关就停"的核心保证：
// 内核等待必须在目标进程退出的**瞬间**返回，而不是等到下一次轮询。
//
// 用例起一个短命进程（ping 回环，约 1 秒），记录它退出后等待被唤醒花了多久。
// 这里的上限给得很宽（1 秒），只为卡住"退化成轮询"的回归；实测通常在数十毫秒内。
func TestExitWaiterWakesOnProcessExit(t *testing.T) {
	cmd := exec.Command("cmd", "/c", "ping", "-n", "1", "127.0.0.1")
	if err := cmd.Start(); err != nil {
		t.Skipf("无法启动测试进程：%v", err)
	}
	pid := cmd.Process.Pid

	w := NewExitWaiter(pid)
	defer w.Close()
	if w.AlreadyGone() {
		t.Skip("拿不到进程句柄（权限受限），跳过内核等待验证")
	}

	// 记录进程真实退出的时刻
	exitAt := make(chan struct{})
	go func() {
		_ = cmd.Wait()
		close(exitAt)
	}()

	// 以 20ms 为片等待，直到唤醒
	start := time.Now()
	for {
		if w.Wait(20 * time.Millisecond) {
			break
		}
		if time.Since(start) > 20*time.Second {
			t.Fatal("等待进程退出超时")
		}
	}
	woke := time.Since(start)
	<-exitAt
	t.Logf("进程退出后被唤醒耗时：%v", woke)
	if woke > time.Second {
		t.Fatalf("退出唤醒过慢（%v），内核等待可能退化成了轮询", woke)
	}
}

// TestExitWaiterInvalidPID 覆盖无效 PID：应视为"已退出"，不阻塞。
func TestExitWaiterInvalidPID(t *testing.T) {
	w := NewExitWaiter(0)
	if !w.AlreadyGone() {
		t.Fatal("PID 0 应视为已退出")
	}
	if !w.Wait(50 * time.Millisecond) {
		t.Fatal("PID 0 的等待应立即返回 true")
	}
	w.Close() // 可重复调用不应 panic
	w.Close()
}

// TestExitWaiterTimeout 覆盖"进程还活着"的分支：超时未退出应返回 false。
func TestExitWaiterTimeout(t *testing.T) {
	cmd := exec.Command("cmd", "/c", "ping", "-n", "10", "127.0.0.1")
	if err := cmd.Start(); err != nil {
		t.Skipf("无法启动测试进程：%v", err)
	}
	pid := cmd.Process.Pid
	defer func() {
		_ = cmd.Process.Kill()
		_ = cmd.Wait()
	}()

	w := NewExitWaiter(pid)
	defer w.Close()
	if w.AlreadyGone() {
		t.Skip("拿不到进程句柄（权限受限）")
	}
	start := time.Now()
	if w.Wait(80 * time.Millisecond) {
		t.Fatal("进程仍在运行，等待不应报告已退出")
	}
	if elapsed := time.Since(start); elapsed < 60*time.Millisecond {
		t.Fatalf("等待明显短于请求的时长（%v），可能没真正等待", elapsed)
	}
}
