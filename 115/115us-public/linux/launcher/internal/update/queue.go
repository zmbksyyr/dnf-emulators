// queue.go —— "已暂存就绪、等空闲窗口落地"的进程内排队（与 internal/buildqueue 同一个定位：
// 单飞 + 排队 + 阶段）。
//
// 为什么需要它（业主 2026-10-06 的三段式要求）：暂存（下载）可以与会话并行 —— 它只写
// runtime/update-staging/，活树一个字节都不动；而**落地**（替换活树里的源码）绝不能在会话
// 跑着的时候做：Windows 不允许覆盖运行中的 exe，而且"半更新的源码树对着正在跑的服务端"
// 正是这次要消除的东西。所以暂存完成后如果会话在跑，就排队，由 launcher 那个"会话变成
// PhaseIdle"的同一个收口（编译也挂在它上面）接着做完 —— 绝不静默丢掉这次更新。
//
// 进程内状态、不跨启动续传：关掉启动器再打开时，暂存区还在盘上（见 stage.go 的台账），
// 玩家再点一次「应用更新」即零请求复用并落地。
package update

import (
	"sync"

	"dfolauncher/internal/logbus"
)

// StageDecision 是"暂存完成之后下一步做什么"。
type StageDecision int

const (
	// ApplyNow：会话空闲 —— 立刻落地（本地复制，秒级）。
	ApplyNow StageDecision = iota
	// QueueUntilIdle：会话在跑 —— 排队，等空闲窗口自动落地。
	QueueUntilIdle
)

// DecideAfterStage 判定暂存完成后的去向（busy = 会话正占着环境）。
//
// 与 internal/buildqueue.DecideAfterFetch 同一口径：先做能并行的那一半（下载/准备），
// 再挑"环境空闲"的时机做不能并行的那一半（替换活树）。判据单独成函数是为了让这条规则可单测。
func DecideAfterStage(busy bool) StageDecision {
	if busy {
		return QueueUntilIdle
	}
	return ApplyNow
}

// ApplyQueue 是"已暂存、等空闲落地"的排队器。
type ApplyQueue struct {
	mu       sync.Mutex
	pending  bool
	applying bool
}

// NewApplyQueue 构造排队器。
func NewApplyQueue() *ApplyQueue { return &ApplyQueue{} }

// EnqueueForIdle 置位"等空闲后落地"，并记一句玩家看得懂的话（本来就排着队时返回 false）。
//
// 措辞是给现场取证用的（业主 2026-10-06）：玩家必须能看出"东西已经下好了、现在只是在等
// 游戏停下来"，而不是"更新失败了"。
func (q *ApplyQueue) EnqueueForIdle(log *logbus.Bus, st StageResult) bool {
	q.mu.Lock()
	already := q.pending
	q.pending = true
	q.mu.Unlock()
	if already {
		return false
	}
	if log != nil {
		log.Info("服务端更新已暂存就绪（%d 个文件已下好并校验，当前源码未改动）：等游戏会话空闲后自动应用，"+
			"现在可以照常玩（停止游戏/退出游戏即会落地）…", st.Staged)
	}
	return true
}

// Pending 报告是否有排队的更新在等空闲窗口。
func (q *ApplyQueue) Pending() bool {
	q.mu.Lock()
	defer q.mu.Unlock()
	return q.pending
}

// TakePending 取走"待落地"标记并返回是否本来就有（空闲钩子/启动前检查调用）。
func (q *ApplyQueue) TakePending() bool {
	q.mu.Lock()
	defer q.mu.Unlock()
	had := q.pending
	q.pending = false
	return had
}

// Begin 进入落地阶段（单飞）；返回 false 表示已有一次落地在跑。
func (q *ApplyQueue) Begin() bool {
	q.mu.Lock()
	defer q.mu.Unlock()
	if q.applying {
		return false
	}
	q.applying = true
	return true
}

// End 离开落地阶段。
func (q *ApplyQueue) End() {
	q.mu.Lock()
	q.applying = false
	q.mu.Unlock()
}

// Applying 报告是否正在落地（launcher 用它挡住"落地期间启动会话"）。
func (q *ApplyQueue) Applying() bool {
	q.mu.Lock()
	defer q.mu.Unlock()
	return q.applying
}
