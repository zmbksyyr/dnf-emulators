// Package buildqueue 是「强制编译服务端」两段式调度的**判据与进程内状态**。
//
// 业主 2026-10-06 原话：「下载改为后台下载，不要弹窗占着，大家可以一边玩一边下」。
// 由此把"备齐编译环境 → 编译 → 发布 → 切换 server_binary"这一整套动作拆成两段，
// 两段的规则**不同**（拆分的依据：下载/解压可以与会话并行，编译与切换不行 ——
// Windows 不能覆盖正在运行的 exe，边跑边换程序/源码会留下半更新状态）：
//
//	阶段① StageFetch：取/解压编译环境（go / gopath-mod / server-src）。
//	  后台跑、不弹模态、**不拦**「开始游戏」，会话运行中也照跑；
//	阶段② StageBuild：编译 + 发布 + 切换 server_binary。
//	  必须会话空闲；会话在跑时**排队**（StageQueued），由停止钩子接着做完，
//	  或在下一次启动会话之前完成（业主 2026-10-06 追加：「可以在启动前检查是否存在候选，
//	  或者停止游戏监听到之后进行」）。
//
// 为什么单独一个包而不是写在 cmd/launcher：那个包带一份 requestedExecutionLevel="highestAvailable"
// 的 rsrc.syso，它的测试二进制在非管理员终端里起不来（本仓该包因此没有测试文件）——
// "单飞"与"排队决策"放在那里就永远测不到。判定写在这里，接线留在 cmd/launcher。
package buildqueue

import (
	"errors"
	"sync"
)

// Stage 是调度所处的阶段（也是界面状态条唯一读的那份状态）。
type Stage string

const (
	// StageIdle：没有任务。
	StageIdle Stage = "idle"
	// StageFetch：阶段①，正在取/解压编译环境（可与会话并行）。
	StageFetch Stage = "fetch"
	// StageQueued：阶段①已完成（编译环境已备齐），等会话空闲后再编译。
	StageQueued Stage = "queued"
	// StageBuild：阶段②，正在编译 + 发布 + 切换 server_binary（必须会话空闲）。
	StageBuild Stage = "build"
	// StageOther：其它与编译互斥的长任务（生成内层 PVF）占用着。
	StageOther Stage = "other"
)

// 两个"这次没能开始"的结论。刻意区分开：排队是**正常状态**（不该当失败大声报），
// 另一个才是"真的有人在跑"。
var (
	// ErrBusy：已有任务在进行中（阶段①/②/其它互斥任务）。
	ErrBusy = errors.New("已有编译任务在进行中")
	// ErrQueued：阶段①已完成、编译已排队等会话空闲（重复点击不该再下一个包）。
	ErrQueued = errors.New("编译已排队等待会话空闲")
)

// Next 是阶段①结束之后的下一步（由 DecideAfterFetch 给出）。
type Next string

const (
	// NextNone：阶段①失败 —— 不排队，如实报错，盘上原程序一个字节都不动。
	NextNone Next = "none"
	// NextNow：会话空闲 —— 紧接着跑阶段②。
	NextNow Next = "now"
	// NextQueue：会话在跑 —— 记住这次请求，等停止钩子/启动前检查接着做。
	NextQueue Next = "queue"
)

// DecideAfterFetch 是"阶段①做完之后该干什么"的唯一判据。
//
// 三个分支对应业主 2026-10-06 的口径：
//   - 取环境失败 → 什么都不做（大声失败，玩家可重试；绝不半切换 server_binary）；
//   - 会话空闲 → 立刻编译（Windows 允许覆盖没在跑的 exe）；
//   - 会话在跑 → **排队**，不丢请求、也不在运行中编译。
func DecideAfterFetch(sessionActive bool, fetchErr error) Next {
	switch {
	case fetchErr != nil:
		return NextNone
	case sessionActive:
		return NextQueue
	default:
		return NextNow
	}
}

// Snapshot 是给界面/日志看的一眼状态（不含任何回调，纯读）。
type Snapshot struct {
	Stage   Stage  `json:"stage"`
	Detail  string `json:"detail"`
	Pending bool   `json:"pending"`
}

// Queue 是进程内的那份调度状态（启动器只应有一个实例）。
type Queue struct {
	mu     sync.Mutex
	stage  Stage
	detail string
}

// New 构造一个空闲的调度。
func New() *Queue { return &Queue{stage: StageIdle} }

// TryBeginFetch 尝试开始阶段①（取/解压编译环境）；成功返回 nil。
//
// 单飞：阶段①②或别的互斥任务在进行中时返回 ErrBusy —— 这就是"连点两次不该下两遍 141 MB"
// 的实现（业主 2026-10-06 要求：第二次点击不许起重复下载）。
// 已排队时返回 ErrQueued：那说明环境已经备齐，只是会话在跑，重复点击更不该再取一遍。
func (q *Queue) TryBeginFetch(detail string) error {
	q.mu.Lock()
	defer q.mu.Unlock()
	switch q.stage {
	case StageIdle:
		q.stage, q.detail = StageFetch, detail
		return nil
	case StageQueued:
		return ErrQueued
	default:
		return ErrBusy
	}
}

// TryBeginExclusive 尝试占用调度跑一个与编译互斥的长任务（生成内层 PVF）。
//
// 为什么共用这一个调度而不是各自一个 atomic.Bool：内层 PVF 是编译的输入之一，
// "编译中重建 PVF"与"重建 PVF 中编译"都应该被挡住（原来靠一个共享的 buildRunning 标志）。
func (q *Queue) TryBeginExclusive(detail string) error {
	q.mu.Lock()
	defer q.mu.Unlock()
	if q.stage != StageIdle {
		return ErrBusy
	}
	q.stage, q.detail = StageOther, detail
	return nil
}

// UpdateDetail 只改文案（仍在同一个阶段里）。
func (q *Queue) UpdateDetail(detail string) {
	q.mu.Lock()
	q.detail = detail
	q.mu.Unlock()
}

// FinishFetch 收尾阶段①：按 DecideAfterFetch 的结论落到 build / queued / idle。
func (q *Queue) FinishFetch(next Next) {
	q.mu.Lock()
	defer q.mu.Unlock()
	if q.stage != StageFetch {
		// 防御：只有阶段①能这样收尾。误用时保持原状，绝不把状态悄悄改成"空闲"
		// （那会让下一个点击以为没人干活而重复下载）。
		return
	}
	switch next {
	case NextQueue:
		q.stage = StageQueued
	case NextNow:
		q.stage = StageBuild
	default: // NextNone（取环境失败）
		q.stage, q.detail = StageIdle, ""
	}
}

// TakePending 在"会话空闲了"的那一刻取走排队的编译：成功返回 true，并把阶段置为 build。
//
// 只有 StageQueued 能取走：没有排队时返回 false（调用方什么都不做）。
func (q *Queue) TakePending() bool {
	q.mu.Lock()
	defer q.mu.Unlock()
	if q.stage != StageQueued {
		return false
	}
	q.stage = StageBuild
	return true
}

// Requeue 把阶段②打回排队（例如刚要编译时会话又跑起来了）：**不丢请求**，等下一次空闲。
func (q *Queue) Requeue(detail string) {
	q.mu.Lock()
	defer q.mu.Unlock()
	if q.stage != StageBuild {
		return
	}
	q.stage, q.detail = StageQueued, detail
}

// End 结束当前任务（阶段②成功或失败、互斥任务结束），回到空闲。
func (q *Queue) End() {
	q.mu.Lock()
	q.stage, q.detail = StageIdle, ""
	q.mu.Unlock()
}

// Stage 返回当前阶段。
func (q *Queue) Stage() Stage {
	q.mu.Lock()
	defer q.mu.Unlock()
	return q.stage
}

// Pending 报告"有没有一次还没做的编译在排队"。
func (q *Queue) Pending() bool {
	q.mu.Lock()
	defer q.mu.Unlock()
	return q.stage == StageQueued
}

// Busy 报告"有没有任务在跑"（排队不算：排队不占任何资源，也不拦开始游戏）。
func (q *Queue) Busy() bool {
	q.mu.Lock()
	defer q.mu.Unlock()
	return q.stage != StageIdle && q.stage != StageQueued
}

// Snapshot 返回一眼状态。
func (q *Queue) Snapshot() Snapshot {
	q.mu.Lock()
	defer q.mu.Unlock()
	return Snapshot{Stage: q.stage, Detail: q.detail, Pending: q.stage == StageQueued}
}
