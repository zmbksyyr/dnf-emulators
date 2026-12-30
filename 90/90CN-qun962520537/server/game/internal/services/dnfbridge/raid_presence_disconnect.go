package dnfbridge

import (
	"context"
	"strconv"
	"strings"
	"time"

	"longheng.io/server/internal/modules/dnf/raid"
	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

// Seat state is transient like the raid aggregate. Unique socket/generation and
// aggregate pointer prevent an old shutdown/sweep from retiring a later owner.
type currentRaidDisconnectSeat struct {
	Raid           *runtimeRaidState
	RaidKey        uint32
	CharacterID    uint16
	Session        *gameSession
	Generation     uint64
	AccountID      string
	InstanceID     string
	DisconnectedAt time.Time
	ExpiresAt      time.Time
}

func (s *Service) raidPresenceContext(session *gameSession, state runtimeRaidState, account string) bool {
	if session == nil {
		return false
	}
	return s.raidPresenceContextForCharacter(session, session.selectedCharacterID, state, account)
}

func (s *Service) raidPresenceContextForCharacter(session *gameSession, id uint16, state runtimeRaidState, account string) bool {
	if session == nil || id == 0 || !state.CurrentLayout || session.channel.ID < 0 || session.channel.ID > 255 {
		return false
	}
	route, ok := currentRaidRouteForChannel(int(session.channel.Type))
	server := s.channelAdvertiseID()
	if !ok || route != state.RouteOrRaidType || server < 0 || server > 255 || byte(state.RaidKey>>24) != byte(server) || byte(state.RaidKey>>16) != byte(session.channel.ID) {
		return false
	}
	if b := state.Battle; b != nil {
		return b.ChannelID == session.channel.ID && b.ChannelType == session.channel.Type && b.MemberAccounts[id] == account
	}
	return true
}

func promoteCurrentRaidOnlineLeaderLocked(state *runtimeRaidState) {
	leaderIdx := runtimeRaidMemberIndex(*state, state.LeaderID)
	if leaderIdx >= 0 && state.Members[leaderIdx].UserState == 0 {
		members := append([]runtimeRaidMemberState(nil), state.Members...)
		runtimeRaidSortMembers(members)
		for _, m := range members {
			if m.UserState != 0 {
				state.LeaderID = m.CharID
				break
			}
		}
	}
}

func (s *Service) currentRaidDepartureGrace(route byte, seconds uint32) uint32 {
	// 掉线宽限：默认 300 秒（DNFBRIDGE_RAID_RECONNECT_GRACE_SECONDS），显式
	// `pvf`/`off` 时回落到各团本 PVF 的 DISCONNECT 等待配置。见
	// raid_reconnect_grace.go。
	if override, configured := currentRaidReconnectGraceOverride(); configured {
		seconds = override
	} else {
		if seconds == 0 && route == 2 {
			if c, err := s.loadCurrentFiendWarConfig(); err == nil {
				seconds = uint32(c.DisconnectMemberWaitSeconds)
			}
		}
		if seconds == 0 {
			s.initialEquipmentMu.Lock()
			archive, err := s.initialEquipmentArchiveLocked()
			s.initialEquipmentMu.Unlock()
			if err != nil {
				return 0
			}
			path := "etc/raid/anton.etc"
			if route == 1 {
				path = "etc/raid/luke/luke.etc"
			}
			config, err := raid.LoadBattleConfiguration(archive, path)
			if err != nil {
				return 0
			}
			seconds = config.DisconnectWaitSeconds
		}
	}

	return seconds
}

func (s *Service) noteCurrentRaidDisconnect(identity boundGameSessionCharacter) {
	s.noteCurrentRaidDeparture(identity, false)
}

// op7 clears selectedCharacterID before this runs. Only the retiring canonical
// binding owns the departure. A transport loss always uses the normal grace.
func (s *Service) noteCurrentRaidDeparture(identity boundGameSessionCharacter, selection bool) {
	session, id := identity.session, identity.character
	if s == nil || s.options.currentClientVersion != "official-24.9" || session == nil || id == 0 || identity.generation == 0 || !session.loginPacketSeen || !session.accountFromToken {
		return
	}
	account := strings.TrimSpace(session.accountID)
	if account == "" {
		return
	}
	// No repository reads for ordinary returns. Capture only the raid identity
	// and grace inputs. Reading an entire battle here would clone reward data.
	s.raidMu.Lock()
	original := s.runtimeRaidByMemberLocked(id)
	if original == nil || !s.raidPresenceContextForCharacter(session, id, *original, account) {
		s.raidMu.Unlock()
		return
	}
	key, route := original.RaidKey, original.RouteOrRaidType
	var seconds uint32
	instance := ""
	if b := original.Battle; b != nil {
		instance, seconds = b.InstanceID, b.Configuration.DisconnectWaitSeconds
	}
	terminal := selection && original.Started && !original.Starting && currentRaidBattleTerminal(original.Battle)
	s.raidMu.Unlock()

	g, ok := s.repositoryGroup()
	if !ok || g.Character == nil {
		return
	}
	ctx, cancel := context.WithTimeout(context.Background(), currentRepositorySnapshotTimeout)
	charKey := strconv.Itoa(int(id))
	owner, found, err := dnfrepo.LoadCharacterIdentity(ctx, g.Character, charKey)
	cancel()
	if err != nil || !found || owner.CharacterID != charKey || owner.AccountID != account {
		return
	}
	if !terminal {
		seconds = s.currentRaidDepartureGrace(route, seconds)
	}

	now := s.gameplayNow()
	s.raidMu.Lock()
	state := s.runtimeRaidByMemberLocked(id)
	if state != original || s.raids[key] != state || state.RaidKey != key || state.RouteOrRaidType != route ||
		!s.raidPresenceContextForCharacter(session, id, *state, account) || (state.Battle == nil && instance != "") || (state.Battle != nil && state.Battle.InstanceID != instance) {
		s.raidMu.Unlock()
		return
	}
	s.mu.Lock()
	canonical := s.gameSessions[id]
	// A newer binding (including the same connection after re-selection)
	// cannot be retired by the old callback. A late close cannot renew a seat.
	superseded := canonical != nil && (canonical != session || canonical.characterGeneration > identity.generation) && canonical.selectedCharacterID == id && canonical.loginPacketSeen && canonical.accountFromToken && strings.TrimSpace(canonical.accountID) == account && s.raidPresenceContextForCharacter(canonical, id, *state, account)
	old, reserved := s.currentRaidDisconnects[id]
	if superseded || (reserved && (old.Session != session || old.Generation >= identity.generation)) || strings.TrimSpace(session.accountID) != account {
		s.mu.Unlock()
		s.raidMu.Unlock()
		return
	}
	if selection && state.Started && !state.Starting && currentRaidBattleTerminal(state.Battle) {
		delete(s.currentRaidDisconnects, id)
		removed, disbanded := s.releaseCurrentRaidDirectorySeatLocked(state, id)
		s.mu.Unlock()
		if !removed || disbanded {
			s.raidMu.Unlock()
			return
		}
		snapshot := cloneRuntimeRaidState(*state)
		s.raidMu.Unlock()
		s.publishCurrentRaidPresence(snapshot, 0)
		return
	}
	idx := runtimeRaidMemberIndex(*state, id)
	if idx < 0 || seconds == 0 {
		s.mu.Unlock()
		s.raidMu.Unlock()
		return
	}
	if s.currentRaidDisconnects == nil {
		s.currentRaidDisconnects = map[uint16]currentRaidDisconnectSeat{}
	}
	s.currentRaidDisconnects[identity.character] = currentRaidDisconnectSeat{Raid: state, RaidKey: state.RaidKey, CharacterID: identity.character, Session: session, Generation: identity.generation, AccountID: account, InstanceID: instance, DisconnectedAt: now, ExpiresAt: now.Add(time.Duration(seconds) * time.Second)}
	state.Members[idx].UserState = 0
	state.rosterGeneration++
	s.mu.Unlock()
	copy := cloneRuntimeRaidState(*state)
	s.raidMu.Unlock()
	s.publishCurrentRaidPresence(copy, identity.character)
}

// Preserve the accepted battle (including all earned and refund owners) even
// after the last directory seat disappears. Caller holds raidMu and mu.
func (s *Service) releaseCurrentRaidDirectorySeatLocked(state *runtimeRaidState, id uint16) (bool, bool) {
	departedLeader := state.LeaderID == id
	_, removed, disbanded := s.removeRuntimeRaidMemberLocked(id)
	if disbanded && state.Battle != nil {
		state.LeaderID = 0
		s.raids[state.RaidKey] = state
	} else if removed && departedLeader && state.LeaderID != 0 {
		promoteCurrentRaidOnlineLeaderLocked(state)
	}
	return removed, disbanded
}

func (s *Service) restoreCurrentRaidPresence(session *gameSession) {
	if s == nil || session == nil || s.options.currentClientVersion != "official-24.9" {
		return
	}
	s.raidMu.Lock()
	_, reserved := s.currentRaidDisconnects[session.selectedCharacterID]
	s.raidMu.Unlock()
	if !reserved || !s.currentRaidAuthenticated(session) {
		return
	}
	identity, ok := s.boundGameSessionCharacterSnapshot(session)
	if !ok {
		return
	}
	account := strings.TrimSpace(session.accountID)
	s.raidMu.Lock()
	seat, found := s.currentRaidDisconnects[identity.character]
	state := s.runtimeRaidByMemberLocked(identity.character)
	if !found || state == nil || state != seat.Raid || state.RaidKey != seat.RaidKey || seat.AccountID != account || !s.raidPresenceContext(session, *state, account) {
		s.raidMu.Unlock()
		return
	}
	if state.Battle != nil && seat.InstanceID != "" && seat.InstanceID != state.Battle.InstanceID {
		s.raidMu.Unlock()
		return
	}
	// Restore must precede the resource deadline, even if the one-second
	// sweep was delayed. A socket bound after expiry cannot revive the seat.
	now := s.gameplayNow()
	if now.Before(seat.DisconnectedAt) {
		s.raidMu.Unlock()
		return
	}
	if !now.Before(seat.ExpiresAt) {
		s.raidMu.Unlock()
		s.expireCurrentRaidDisconnectSeats(now)
		return
	}
	s.mu.Lock()
	if s.gameSessions[identity.character] != session || session.selectedCharacterID != identity.character || session.characterGeneration != identity.generation {
		s.mu.Unlock()
		s.raidMu.Unlock()
		return
	}
	delete(s.currentRaidDisconnects, identity.character)
	if b := state.Battle; b != nil && b.FiendWar != nil {
		next := b.FiendWar.Clone()
		next.MemberAreas[identity.character] = next.Config.WaitingArea
		b.FiendWar = next
		b.ProgressVersion++
	}
	state.Members[runtimeRaidMemberIndex(*state, identity.character)].UserState = 1
	state.rosterGeneration++
	s.mu.Unlock()
	copy := cloneRuntimeRaidState(*state)
	s.raidMu.Unlock()
	// A fresh bound client's Raid object is not installed yet. Its normal owned
	// info/rejoin path restores self; only already-installed peers are refreshed.
	s.publishCurrentRaidPresence(copy, identity.character)
}
func (s *Service) expireCurrentRaidDisconnectSeats(now time.Time) {
	if s == nil || s.options.currentClientVersion != "official-24.9" || now.IsZero() {
		return
	}
	changed := map[uint32]runtimeRaidState{}
	expiredParticipation := map[uint32]bool{}
	s.raidMu.Lock()
	for id, seat := range s.currentRaidDisconnects {
		state := s.raids[seat.RaidKey]
		if state == nil || state != seat.Raid || s.runtimeRaidByMemberLocked(id) != state {
			delete(s.currentRaidDisconnects, id)
			continue
		}
		if state.Battle != nil && seat.InstanceID != "" && state.Battle.InstanceID != seat.InstanceID {
			delete(s.currentRaidDisconnects, id)
			continue
		}
		s.mu.Lock()
		current := s.gameSessions[id]
		online := current != nil && (current != seat.Session || current.characterGeneration > seat.Generation) && current.selectedCharacterID == id && current.loginPacketSeen && current.accountFromToken && strings.TrimSpace(current.accountID) == seat.AccountID && s.raidPresenceContext(current, *state, seat.AccountID)
		if online && !now.Before(seat.DisconnectedAt) && now.Before(seat.ExpiresAt) {
			delete(s.currentRaidDisconnects, id)
			state.Members[runtimeRaidMemberIndex(*state, id)].UserState = 1
			state.rosterGeneration++
			s.mu.Unlock()
			changed[state.RaidKey] = cloneRuntimeRaidState(*state)
			continue
		}
		if now.Before(seat.ExpiresAt) {
			s.mu.Unlock()
			continue
		}
		delete(s.currentRaidDisconnects, id)
		// The immutable Battle/reward journal still owns accepted clears/assets.
		// Only the retained directory seat expires.
		hadParticipation := false
		if state.Battle != nil {
			_, hadParticipation = state.Battle.Participation[id]
		}
		removed, disbanded := s.releaseCurrentRaidDirectorySeatLocked(state, id)
		s.mu.Unlock()
		if removed && !disbanded {
			changed[state.RaidKey] = cloneRuntimeRaidState(*state)
			if hadParticipation {
				expiredParticipation[state.RaidKey] = true
			}
		}
	}
	// One final roster per aggregate: expiring two seats in the same sweep
	// must not send an intermediate roster that still contains an expired peer.
	for key := range changed {
		if latest := s.raids[key]; latest != nil {
			changed[key] = cloneRuntimeRaidState(*latest)
		} else {
			delete(changed, key)
		}
	}
	s.raidMu.Unlock()
	for _, state := range changed {
		s.publishCurrentRaidPresence(state, 0)
		if expiredParticipation[state.RaidKey] {
			s.queueCurrentRaidDungeonProgress(state)
		}
	}
}
func (s *Service) publishCurrentRaidPresence(state runtimeRaidState, excluded uint16) {
	for _, member := range state.Members {
		if member.CharID == excluded {
			continue
		}
		if identity, ok := s.onlineGameSessionCharacterSnapshot(member.CharID); ok {
			s.requestCurrentRaidRefresh(identity, state, false)
		}
	}
}
