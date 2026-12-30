package dnfbridge

import (
	"fmt"
	"time"
)

// assistAutoPickIdleWindow：内辅最近一次 pick 距现在多久之内，才认为"自动拾取开着"。
// 内辅的自动拾取是定时轮询（现场观测约 23 秒一轮），掉落登记后要等下一轮才被捡走。
// 这里在 op38 发出后主动补一次全量拾取，把等待从"最多一轮轮询"降到"一次击杀"。
const assistAutoPickIdleWindow = 2 * time.Minute

// assistAutoPickDelay：等 op38 真正写到客户端、死亡处理收尾后再拾取，避免和
// 击杀路径抢锁/抢数据库事务。
const assistAutoPickDelay = 150 * time.Millisecond

// assistAutoPickAfterDrops 在掉落登记、op38 发出之后，如果该会话最近用过内辅拾取
// （说明客户端的自动拾取是开着的），立刻异步补一次全量拾取。
//
// 安全要点：
//   - 只在"最近 2 分钟有 pick"时触发，不影响没用内辅的玩家；
//   - 每个会话用 CAS 去重，避免连杀时堆积 goroutine；
//   - 与内辅走同一条 assistExecutePick 路径（该路径本来就允许从管理端 goroutine 调用，
//     内部自己加 session.dungeon.mu），因此不会与击杀路径死锁；
//   - 任何 panic 只记日志，不影响游戏服。
func (s *Service) assistAutoPickAfterDrops(session *gameSession, runtime *runtimeDungeonState, source string) {
	if s == nil || session == nil || runtime == nil {
		return
	}
	last := session.assistPickLastAt.Load()
	if last == 0 {
		return
	}
	if time.Since(time.Unix(0, last)) > assistAutoPickIdleWindow {
		return
	}
	if !session.assistAutoPickBusy.CompareAndSwap(false, true) {
		return
	}
	go func() {
		defer session.assistAutoPickBusy.Store(false)
		defer func() {
			if recovered := recover(); recovered != nil {
				s.logGameEvent(session, "game-assist-pick-auto-panic",
					"source", source, "error", fmt.Sprint(recovered))
			}
		}()
		time.Sleep(assistAutoPickDelay)

		session.dungeon.mu.Lock()
		current := session.dungeon.runtime == runtime
		session.dungeon.mu.Unlock()
		if !current {
			return
		}
		reply := s.gmPickupAllLegacy(session, nil)
		s.gmEvent(session, "game-assist-pick-auto",
			"source", source,
			"reply", reply)
	}()
}
