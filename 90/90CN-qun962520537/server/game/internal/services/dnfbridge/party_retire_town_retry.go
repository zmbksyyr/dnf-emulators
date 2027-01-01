package dnfbridge

import (
	"fmt"
	"sync"
	"time"

	"longheng.io/server/internal/modules/dnf/alignedcmd"
)

// partyRetireTownRetry 记录一次“队伍已退役、但客户端城镇尚未加载完成”
// 的离队通知补发。客户端在城镇场景就绪前会丢弃 op9 离队帧，导致队伍框残留；
// 因此在短时间窗口内按固定节奏重发，直到 townSceneReadyCharacterID 对齐、
// 角色换绑/换代或角色重新入队为止。
type partyRetireTownRetry struct {
	mu         sync.Mutex
	character  uint16
	generation uint64
	deadline   time.Time
	round      int
	armed      bool
}

func (s *Service) schedulePartyRetireUntilTownReady(peer boundGameSessionCharacter, source string) {
	if s == nil || peer.session == nil || peer.character == 0 {
		return
	}
	peer.session.townMu.Lock()
	townReady := peer.session.townSceneReadyCharacterID == peer.character
	peer.session.townMu.Unlock()
	if townReady {
		return
	}
	peer.session.partyRetireRetryMu.Lock()
	retry := peer.session.partyRetireRetry
	if retry == nil {
		retry = &partyRetireTownRetry{}
		peer.session.partyRetireRetry = retry
	}
	peer.session.partyRetireRetryMu.Unlock()
	retry.mu.Lock()
	if retry.armed {
		retry.mu.Unlock()
		return
	}
	retry.character = peer.character
	retry.generation = peer.generation
	retry.deadline = s.ensureGameplayTimeQueue().Now().Add(8 * time.Second)
	retry.round = 0
	retry.armed = true
	retry.mu.Unlock()
	s.armPartyRetireTownRetry(peer.session, retry, source, 0)
}

func (s *Service) armPartyRetireTownRetry(session *gameSession, retry *partyRetireTownRetry, source string, round int) {
	queue := s.ensureGameplayTimeQueue()
	name := fmt.Sprintf("party-retire-town:%p:%d", retry, round)
	if err := queue.ScheduleAfter(name, 200*time.Millisecond, func(time.Time) {
		retry.mu.Lock()
		if !retry.armed || retry.round != round || !queue.Now().Before(retry.deadline) {
			retry.armed = false
			retry.mu.Unlock()
			return
		}
		retry.round++
		retry.mu.Unlock()
		postErr := s.tryPostGameSessionCharacterEventWithDiscard(session, source, retry.character, retry.generation, func() error {
			retry.mu.Lock()
			character := retry.character
			generation := retry.generation
			armed := retry.armed
			retry.mu.Unlock()
			if !armed {
				return nil
			}
			snapshot, bound := s.boundGameSessionCharacterSnapshot(session)
			if !bound || snapshot.character != character || snapshot.generation != generation || !s.boundGameSessionCharacterCurrent(snapshot) {
				retry.mu.Lock()
				retry.armed = false
				retry.mu.Unlock()
				return nil
			}
			if manager := s.runtimePartyManagerForService(); manager != nil {
				if _, inParty := manager.SnapshotByUser(character, 0); inParty {
					retry.mu.Lock()
					retry.armed = false
					retry.mu.Unlock()
					return nil
				}
			}
			session.townMu.Lock()
			townReady := session.townSceneReadyCharacterID == character
			session.townMu.Unlock()
			if !townReady {
				return nil
			}
			s.clearRuntimePartyProjection(character, generation)
			err := s.sendRuntimePartyMemberRemoved(session, character, alignedcmd.PartyState{})
			retry.mu.Lock()
			retry.armed = false
			retry.mu.Unlock()
			if err != nil {
				s.logGameEvent(session, "game-party-retire-town-resend-failed",
					"char_id", character,
					"error", err)
			} else {
				s.logGameEvent(session, "game-party-retire-town-resend",
					"char_id", character,
					"source", source)
			}
			return nil
		}, nil)
		if postErr != nil {
			retry.mu.Lock()
			retry.armed = false
			retry.mu.Unlock()
			s.logGameEvent(session, "game-party-retire-town-resend-schedule-failed",
				"char_id", retry.character,
				"error", postErr)
			return
		}
		retry.mu.Lock()
		again := retry.armed && queue.Now().Before(retry.deadline)
		retry.mu.Unlock()
		if again {
			s.armPartyRetireTownRetry(session, retry, source, round+1)
		}
	}); err != nil {
		retry.mu.Lock()
		retry.armed = false
		retry.mu.Unlock()
		s.logGameEvent(session, "game-party-retire-town-resend-arm-failed",
			"char_id", retry.character,
			"error", err)
	}
}
