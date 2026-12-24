package buildqueue

import (
	"errors"
	"sync"
	"testing"
)

// TestDecideAfterFetchIsTheOwnerRule 钉住业主 2026-10-06 的两段式口径：
// 取环境失败不排队；会话空闲就编译；会话在跑就排队（绝不边跑边编译、也不丢请求）。
func TestDecideAfterFetchIsTheOwnerRule(t *testing.T) {
	cases := []struct {
		name    string
		active  bool
		err     error
		want    Next
		because string
	}{
		{"空闲+成功", false, nil, NextNow, "会话空闲：立刻编译（Windows 允许覆盖没在跑的 exe）"},
		{"运行中+成功", true, nil, NextQueue, "会话在跑：排队等停止钩子，不丢请求也不在运行中编译"},
		{"空闲+失败", false, errors.New("下载失败"), NextNone, "取环境失败：什么都不做，大声报错"},
		{"运行中+失败", true, errors.New("下载失败"), NextNone, "失败优先：失败时不排队（盘上原程序不动）"},
	}
	for _, c := range cases {
		if got := DecideAfterFetch(c.active, c.err); got != c.want {
			t.Errorf("%s：DecideAfterFetch(%v, %v) = %q，应为 %q —— %s",
				c.name, c.active, c.err, got, c.want, c.because)
		}
	}
}

// TestTryBeginFetchIsSingleFlight 钉住"连点两次不许下两遍 141 MB"：
// 阶段①在跑时第二次点击必须被挡住（ErrBusy），并且**不改**当前状态。
func TestTryBeginFetchIsSingleFlight(t *testing.T) {
	q := New()
	if err := q.TryBeginFetch("第一次"); err != nil {
		t.Fatalf("第一次应当拿到调度：%v", err)
	}
	if err := q.TryBeginFetch("第二次"); !errors.Is(err, ErrBusy) {
		t.Fatalf("第二次应当返回 ErrBusy，实际 %v", err)
	}
	if got := q.Stage(); got != StageFetch {
		t.Fatalf("被挡住的那次不该改状态：阶段 = %q", got)
	}
	if q.Snapshot().Detail != "第一次" {
		t.Fatalf("被挡住的那次不该改文案：%q", q.Snapshot().Detail)
	}
	q.End()
	if err := q.TryBeginFetch("第三次"); err != nil {
		t.Fatalf("任务结束后应当能重新开始：%v", err)
	}
}

// TestTryBeginFetchRejectsDuplicateWhileQueued：环境已经备齐、只是会话在跑时，
// 重复点击更不该再取一遍（返回 ErrQueued，与"有人在跑"区分开，界面文案不同）。
func TestTryBeginFetchRejectsDuplicateWhileQueued(t *testing.T) {
	q := New()
	if err := q.TryBeginFetch("取环境"); err != nil {
		t.Fatal(err)
	}
	q.FinishFetch(NextQueue)
	if !q.Pending() {
		t.Fatal("FinishFetch(NextQueue) 之后应当处于「排队」")
	}
	if err := q.TryBeginFetch("再取一遍"); !errors.Is(err, ErrQueued) {
		t.Fatalf("排队中重复点击应当返回 ErrQueued，实际 %v", err)
	}
	if q.Busy() {
		t.Error("排队不算在跑：排队不占资源，也不该拦「开始游戏」")
	}
}

// TestQueueLifecycle 走一遍阶段切换：fetch → queued → take → build → end。
func TestQueueLifecycle(t *testing.T) {
	q := New()

	if err := q.TryBeginFetch("正在后台准备编译环境…"); err != nil {
		t.Fatal(err)
	}
	if q.Pending() {
		t.Error("阶段①在跑时还没有排队")
	}
	q.UpdateDetail("编译环境已备齐；游戏正在运行，将在停止后自动开始编译")
	q.FinishFetch(NextQueue)
	snap := q.Snapshot()
	if snap.Stage != StageQueued || !snap.Pending {
		t.Fatalf("阶段①成功后应排队：%+v", snap)
	}
	if snap.Detail == "" {
		t.Error("排队时必须带一句给玩家看的原因（日志 + 界面提示共用）")
	}

	// 停止钩子取走排队的编译：只成功一次（第二个触发点不该重复编译）。
	if !q.TakePending() {
		t.Fatal("排队中的编译应当被停止钩子取走")
	}
	if q.TakePending() {
		t.Error("已经取走的排队不该被取第二次（停止钩子 + 启动前检查会先后调用）")
	}
	if got := q.Stage(); got != StageBuild {
		t.Fatalf("取走后应处于阶段②：%q", got)
	}
	if q.Pending() {
		t.Error("取走后不该还显示「排队中」")
	}

	q.End()
	if got := q.Stage(); got != StageIdle {
		t.Fatalf("结束后应空闲：%q", got)
	}
	if err := q.TryBeginFetch("再来一次"); err != nil {
		t.Fatalf("空闲后应当能重新开始：%v", err)
	}
}

// TestFinishFetchFailureLeavesIdle：阶段①失败必须回到空闲（玩家可以重试），
// 且不会留下"排队"这种假状态（那会让"启动前检查"去做一次没有环境的编译）。
func TestFinishFetchFailureLeavesIdle(t *testing.T) {
	q := New()
	if err := q.TryBeginFetch("取环境"); err != nil {
		t.Fatal(err)
	}
	q.FinishFetch(NextNone)
	snap := q.Snapshot()
	if snap.Stage != StageIdle || snap.Pending || snap.Detail != "" {
		t.Fatalf("失败后应干净地回到空闲：%+v", snap)
	}
}

// TestRequeueKeepsTheRequest：阶段②刚要跑时会话又跑起来了 —— 打回排队而不是丢掉。
func TestRequeueKeepsTheRequest(t *testing.T) {
	q := New()
	if err := q.TryBeginFetch("取环境"); err != nil {
		t.Fatal(err)
	}
	q.FinishFetch(NextNow)
	if !q.Busy() {
		t.Fatal("NextNow 之后应当处于阶段②（在跑）")
	}
	q.Requeue("游戏又跑起来了：编译重新排队")
	if !q.Pending() || q.Busy() {
		t.Fatalf("Requeue 之后应当是「排队中、没在跑」：%+v", q.Snapshot())
	}
	if !q.TakePending() {
		t.Error("打回排队的请求必须还能被取走（不能丢）")
	}
	// 不在阶段②时 Requeue 是空操作，不能凭空造出一个"排队"。
	q.End()
	q.Requeue("乱调")
	if q.Pending() {
		t.Error("空闲时 Requeue 不该造出排队状态")
	}
}

// TestExclusiveTaskIsMutuallyExclusive 钉住"生成内层 PVF"与编译的互斥
// （原来靠一个共享的 buildRunning 标志，现在共用同一个调度）。
func TestExclusiveTaskIsMutuallyExclusive(t *testing.T) {
	q := New()
	if err := q.TryBeginExclusive("正在生成内层 PVF…"); err != nil {
		t.Fatalf("空闲时应当能占用：%v", err)
	}
	if err := q.TryBeginFetch("同时开始编译"); !errors.Is(err, ErrBusy) {
		t.Fatalf("互斥任务在跑时编译应当被挡住，实际 %v", err)
	}
	if err := q.TryBeginExclusive("再来一个互斥任务"); !errors.Is(err, ErrBusy) {
		t.Fatalf("互斥任务彼此也该挡住，实际 %v", err)
	}
	q.End()
	if err := q.TryBeginFetch("互斥任务结束后"); err != nil {
		t.Fatalf("互斥任务结束后应当能编译：%v", err)
	}
}

// TestTryBeginFetchIsAtomicUnderRace：并发的两个点击只能有一个拿到调度
// （界面连点、或"停止钩子 + 按钮"同时到达）。
func TestTryBeginFetchIsAtomicUnderRace(t *testing.T) {
	for round := 0; round < 50; round++ {
		q := New()
		var wg sync.WaitGroup
		var mu sync.Mutex
		ok := 0
		for i := 0; i < 8; i++ {
			wg.Add(1)
			go func() {
				defer wg.Done()
				if err := q.TryBeginFetch("并发点击"); err == nil {
					mu.Lock()
					ok++
					mu.Unlock()
				}
			}()
		}
		wg.Wait()
		if ok != 1 {
			t.Fatalf("并发点击应当恰好一个拿到调度，实际 %d 个", ok)
		}
	}
}
