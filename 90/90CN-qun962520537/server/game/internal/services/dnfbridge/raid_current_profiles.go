package dnfbridge

import (
	"context"
	"encoding/binary"
	"fmt"
	"strconv"
	"sync"

	"longheng.io/server/internal/modules/dnf/raid"
	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

// currentRaidProfileSendView is connection-local. A replacement connection
// starts empty and therefore receives the complete profile set once. Within
// one live connection it records only successfully written identities so an
// unchanged table reopen sends no profile packet, while a join can send only
// the new member to already primed viewers.
type currentRaidProfileSendView struct {
	mu          sync.Mutex
	characterID uint16
	generation  uint64
	account     string
	raidKey     uint32
	scene       uint64
	profiles    map[uint16]string
}

func currentRaidProfileMemberSignature(state runtimeRaidState, member runtimeRaidMemberState) string {
	// Admission owns this identity snapshot. The signature invalidates the
	// short-lived repository memo when the authoritative member row or its raid
	// namespace changes, while repeated opens/joins/exits reuse the same values.
	return fmt.Sprintf("%d|%d|%d|%d|%d|%q",
		state.RaidKey, member.CharID, member.Level, member.Job, member.GrowType, member.Name)
}

func (v *currentRaidProfileSendView) resetLocked(
	characterID uint16,
	generation uint64,
	account string,
	raidKey uint32,
	scene uint64,
) {
	v.characterID = characterID
	v.generation = generation
	v.account = account
	v.raidKey = raidKey
	v.scene = scene
	v.profiles = nil
}

func (v *currentRaidProfileSendView) plan(
	state runtimeRaidState,
	characterID uint16,
	generation uint64,
	account string,
	scene uint64,
	actors map[uint16]bool,
) map[uint16]string {
	v.mu.Lock()
	defer v.mu.Unlock()
	if v.characterID != characterID || v.generation != generation ||
		v.account != account || v.raidKey != state.RaidKey || v.scene != scene {
		v.resetLocked(characterID, generation, account, state.RaidKey, scene)
	}
	first := v.profiles == nil
	profiles := make(map[uint16]string)
	for _, member := range state.Members {
		if member.CharID == 0 {
			continue
		}
		signature := currentRaidProfileMemberSignature(state, member)
		requested := actors == nil
		if actors != nil {
			requested = actors[member.CharID]
		}
		// The first packet for this connection is complete even when the caller
		// requested only the newly joined members. Later sends only include changed rows.
		if first || (requested && v.profiles[member.CharID] != signature) {
			profiles[member.CharID] = signature
		}
	}
	return profiles
}

func (v *currentRaidProfileSendView) markProfiles(
	state runtimeRaidState,
	characterID uint16,
	generation uint64,
	account string,
	scene uint64,
	members map[uint16]struct{},
) {
	v.mu.Lock()
	defer v.mu.Unlock()
	if v.characterID != characterID || v.generation != generation ||
		v.account != account || v.raidKey != state.RaidKey || v.scene != scene {
		return
	}
	if v.profiles == nil {
		v.profiles = make(map[uint16]string, len(state.Members))
	}
	for _, member := range state.Members {
		if _, sent := members[member.CharID]; !sent {
			continue
		}
		v.profiles[member.CharID] = currentRaidProfileMemberSignature(state, member)
	}
}

func (v *currentRaidProfileSendView) forget(state runtimeRaidState, characterID uint16) {
	v.mu.Lock()
	defer v.mu.Unlock()
	if v.raidKey != state.RaidKey {
		return
	}
	delete(v.profiles, characterID)
}

func (v *currentRaidProfileSendView) clear() {
	v.mu.Lock()
	defer v.mu.Unlock()
	v.characterID = 0
	v.generation = 0
	v.account = ""
	v.raidKey = 0
	v.scene = 0
	v.profiles = nil
}

// Raid UI actors live in the client's category1 cache, not its town actor
// manager. Supply that cache before any roster lookup, using real repository
// properties and the authorized directory object's advertised namespace.
func (s *Service) sendCurrentRuntimeRaidProfiles(session *gameSession, state runtimeRaidState) error {
	ctx, cancel := context.WithTimeout(context.Background(), crossSceneProfileBatchTimeout(len(state.Members)))
	defer cancel()
	return s.sendCurrentRuntimeRaidProfilesIncrementalWithBatchForActors(session, state, newCurrentRaidProfileBatch(s, ctx), nil)
}

func newCurrentRaidProfileBatch(s *Service, ctx context.Context) *currentCrossSceneProfileBatch {
	batch := newCurrentCrossSceneProfileBatch(s, ctx)
	batch.completeAdmittedWrite = true
	return batch
}

func (s *Service) sendCurrentRuntimeRaidProfilesWithBatch(session *gameSession, state runtimeRaidState, batch *currentCrossSceneProfileBatch) error {
	return s.sendCurrentRuntimeRaidProfilesWithBatchForActors(session, state, batch, nil)
}

func (s *Service) sendCurrentRuntimeRaidProfilesWithBatchForActors(session *gameSession, state runtimeRaidState, batch *currentCrossSceneProfileBatch, actors map[uint16]bool) error {
	return s.sendCurrentRaidRosterIdentities(session, state, batch, actors, false)
}

func (s *Service) sendCurrentRuntimeRaidProfilesIncrementalWithBatchForActors(session *gameSession, state runtimeRaidState, batch *currentCrossSceneProfileBatch, actors map[uint16]bool) error {
	return s.sendCurrentRaidRosterIdentities(session, state, batch, actors, true)
}

// A raid roster needs only the public 752 identities. A USERINFO mode8 also
// carries a complete mode3 record and can open the inspect window on 90CN.
// A real GET_USERINFO request builds fresh details independently of this view.
func (s *Service) sendCurrentRaidRosterIdentities(session *gameSession, state runtimeRaidState, batch *currentCrossSceneProfileBatch, actors map[uint16]bool, incremental bool) error {
	_, viewerAccount, viewerCurrent, viewerOK, err := batch.viewerAccess(session)
	if err != nil {
		return raidProfilePreparationError(err)
	}
	visible := func() bool {
		return viewerOK && viewerCurrent() && session.loginPacketSeen && session.accountFromToken &&
			viewerAccount == s.accountIDForSession(session) && s.currentRaidInfoContextVisible(session, state)
	}
	if !visible() {
		return nil
	}
	// Full sends must also prime the per-connection view so reopening an
	// unchanged roster does not reload the same identities.
	id, generation, scene := session.selectedCharacterID, session.characterGeneration, session.sceneBootstrapActorGeneration
	members := session.raidProfileView.plan(state, id, generation, viewerAccount, scene, actors)
	delivery := "incremental"
	if !incremental {
		members = nil // nil means all rows, even if previously delivered.
		delivery = "full"
	} else if len(members) == 0 {
		return nil
	}
	body, err := s.currentRuntimeRaidProfileBodyForMembers(state, batch, members)
	if err != nil {
		return raidProfilePreparationError(err)
	}
	if len(body) == 0 || !visible() {
		return nil
	}
	s.logGameEvent(session, "game-current-raid-profiles-sent", "raid_key", state.RaidKey, "profile_count", (len(body)-4)/57, "member_count", len(state.Members), "delivery", delivery)
	if err := s.sendGameUpperRawClassCodec(session, raid.CurrentRaidProfilesMsgID, body, 0, true); err != nil {
		return err
	}
	session.raidProfileView.markProfiles(state, id, generation, viewerAccount, scene, currentRaidProfileBodyMemberSet(body))
	return nil
}

func (s *Service) currentRuntimeRaidProfileBody(state runtimeRaidState, batch *currentCrossSceneProfileBatch) ([]byte, error) {
	return s.currentRuntimeRaidProfileBodyForMembers(state, batch, nil)
}

func (s *Service) currentRuntimeRaidProfileBodyForMembers(
	state runtimeRaidState,
	batch *currentCrossSceneProfileBatch,
	members map[uint16]string,
) ([]byte, error) {
	if members != nil && len(members) == 0 {
		return nil, nil
	}
	if batch.raidProfileRows == nil {
		batch.raidProfileRows = make(map[uint32]map[uint16]raid.CurrentProfileRecord)
	}
	rowsByMember := batch.raidProfileRows[state.RaidKey]
	if rowsByMember == nil {
		rowsByMember = make(map[uint16]raid.CurrentProfileRecord)
		batch.raidProfileRows[state.RaidKey] = rowsByMember
	}
	repos, available := s.repositoryGroupFor(batch.ctx)
	missingIDs := make([]string, 0, len(state.Members))
	seenMissing := make(map[uint16]struct{}, len(state.Members))
	for _, member := range state.Members {
		if member.CharID == 0 {
			continue
		}
		if members != nil {
			if _, wanted := members[member.CharID]; !wanted {
				continue
			}
		}
		if _, cached := rowsByMember[member.CharID]; cached {
			continue
		}
		if !available || repos.Character == nil {
			return nil, nil
		}
		if _, dup := seenMissing[member.CharID]; dup {
			continue
		}
		seenMissing[member.CharID] = struct{}{}
		missingIDs = append(missingIDs, strconv.Itoa(int(member.CharID)))
	}
	var fetched map[string]dnfrepo.CharacterMirrorStats
	if len(missingIDs) > 0 {
		ctx, cancel := context.WithTimeout(batch.ctx, createWriteTimeout)
		defer cancel()
		var err error
		fetched, err = dnfrepo.LoadCharacterMirrorStatsBatch(ctx, repos.Character, missingIDs, dnfrepo.CharacterGrowTypeStatKey)
		if err != nil {
			return nil, err
		}
	}
	rows := make([]raid.CurrentProfileRecord, 0, len(state.Members))
	for _, member := range state.Members {
		if member.CharID == 0 {
			continue
		}
		if members != nil {
			if _, wanted := members[member.CharID]; !wanted {
				continue
			}
		}
		if row, cached := rowsByMember[member.CharID]; cached {
			rows = append(rows, row)
			continue
		}
		id := strconv.Itoa(int(member.CharID))
		snap, found := fetched[id]
		if !found || snap.CharacterID != id || snap.Level <= 0 || snap.Level > 65535 {
			continue
		}
		job, err := strconv.ParseUint(snap.Job, 10, 8)
		if err != nil {
			continue
		}
		character := dnfrepo.CharacterRecord{CharacterID: snap.CharacterID, Name: snap.Name, Job: snap.Job, Level: snap.Level, Stats: snap.Stats}
		row := raid.CurrentProfileRecord{CharKey: member.CharID, Channel: byte(state.RaidKey >> 16), Server: byte(state.RaidKey >> 24), Level: uint16(character.Level), Job: byte(job), Grow: characterGrowTypeByte(character), Name: character.Name}
		// Missing/oversized names must not be replaced by a synthetic character.
		if _, err := raid.BuildCurrentRaidProfilesBody([]raid.CurrentProfileRecord{row}); err != nil {
			continue
		}
		rowsByMember[member.CharID] = row
		rows = append(rows, row)
	}
	if len(rows) == 0 {
		return nil, nil
	}
	body, err := raid.BuildCurrentRaidProfilesBody(rows)
	if err != nil {
		return nil, err
	}
	return body, nil
}

func currentRaidProfileBodyMemberSet(body []byte) map[uint16]struct{} {
	members := make(map[uint16]struct{})
	if len(body) < 4 {
		return members
	}
	count := int(binary.LittleEndian.Uint32(body[:4]))
	if len(body) != 4+57*count {
		return members
	}
	for index := 0; index < count; index++ {
		members[binary.LittleEndian.Uint16(body[4+57*index:])] = struct{}{}
	}
	return members
}
