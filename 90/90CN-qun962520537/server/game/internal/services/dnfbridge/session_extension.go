package dnfbridge

import (
	"encoding/binary"
	"strconv"
	"sync"
)

const (
	playerStatsGameMaxData    = 64 * 1024
	playerStatsGameMaxWorkers = 4
)

type gamePlayerStatsQueries struct {
	mu     sync.Mutex
	active int
}

func (q *gamePlayerStatsQueries) acquire() bool {
	q.mu.Lock()
	defer q.mu.Unlock()
	if q.active >= playerStatsGameMaxWorkers {
		return false
	}
	q.active++
	return true
}
func (q *gamePlayerStatsQueries) release() { q.mu.Lock(); q.active--; q.mu.Unlock() }

type gamePlayerStatsRequest struct{ id, epoch uint32 }

func encodeGamePlayerStatsReply(r gamePlayerStatsRequest, status uint16, data []byte) []byte {
	if len(data) > playerStatsGameMaxData {
		status = 5
		data = nil
	}
	if status != 0 {
		data = nil
	}
	b := make([]byte, 20+len(data))
	copy(b, "PSR1")
	binary.LittleEndian.PutUint32(b[4:8], r.id)
	binary.LittleEndian.PutUint32(b[8:12], r.epoch)
	binary.LittleEndian.PutUint16(b[12:14], status)
	binary.LittleEndian.PutUint32(b[16:20], uint32(len(data)))
	copy(b[20:], data)
	return b
}

// 此入口只能在有效会话事件循环内调用；绝不使用共享账号/PID/IP兜底。
func (s *Service) playerStatsGameIdentity(session *gameSession) (localPlayerIdentity, boundGameSessionCharacter, bool) {
	if session == nil || session.events == nil || session.events.loop == nil || !session.events.active.Load() || session.loginRevoked.Load() || session.ctx == nil || session.ctx.Err() != nil || !session.accountFromToken || session.accountID == "" {
		return localPlayerIdentity{}, boundGameSessionCharacter{}, false
	}
	bound, ok := s.boundGameSessionCharacterSnapshot(session)
	if !ok || bound.generation == 0 {
		return localPlayerIdentity{}, boundGameSessionCharacter{}, false
	}
	return localPlayerIdentity{AccountID: session.accountID, CharacterID: strconv.Itoa(int(bound.character)), Generation: bound.generation}, bound, true
}

type localPlayerIdentity struct {
	AccountID   string
	CharacterID string
	Generation  uint64
}
