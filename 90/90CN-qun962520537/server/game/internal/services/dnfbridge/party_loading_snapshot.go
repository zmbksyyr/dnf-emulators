package dnfbridge

import (
	"context"
	"strconv"
	"sync"

	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

type partyLoadingSnapshotKey struct{}
type partyLoadingInitializationKey struct{}
type partyLoadingRead[T any] struct {
	done   chan struct{}
	record T
	found  bool
	err    error
}
type partyLoadingPeerSource struct {
	identity    boundGameSessionCharacter
	revision    uint64
	initialized bool
}
type partyLoadingSnapshots struct {
	mu         sync.Mutex
	owners     map[*gameSession]uint64           // immutable placement epochs, published with the cache
	preloaded  map[uint16]partyLoadingPeerSource // published after both reads, retired per owner
	characters map[string]*partyLoadingRead[dnfrepo.CharacterRecord]
	equipment  map[string]*partyLoadingRead[dnfrepo.EquipmentRecord]
}

func newPartyLoadingSnapshots() *partyLoadingSnapshots {
	return &partyLoadingSnapshots{owners: make(map[*gameSession]uint64), characters: make(map[string]*partyLoadingRead[dnfrepo.CharacterRecord]), equipment: make(map[string]*partyLoadingRead[dnfrepo.EquipmentRecord])}
}

// One loader owns each key. Waiters never hold the cache mutex during IO or
// waiting, and each caller receives its own detached mutable record.
func readPartyLoadingSnapshot[T any](ctx context.Context, mu *sync.Mutex, entries map[string]*partyLoadingRead[T], id string, load func(context.Context, string) (T, bool, error), clone func(T) T) (T, bool, error) {
	mu.Lock()
	e, exists := entries[id]
	if !exists {
		e = &partyLoadingRead[T]{done: make(chan struct{})}
		entries[id] = e
	}
	mu.Unlock()
	if exists {
		select {
		case <-e.done:
		case <-ctx.Done():
			var zero T
			return zero, false, ctx.Err()
		}
	} else {
		e.record, e.found, e.err = load(ctx, id)
		mu.Lock()
		if e.err != nil && entries[id] == e {
			delete(entries, id)
		}
		close(e.done)
		mu.Unlock()
	}
	return clone(e.record), e.found, e.err
}

func (c *partyLoadingSnapshots) invalidate() {
	c.mu.Lock()
	clear(c.preloaded)
	clear(c.characters)
	clear(c.equipment)
	c.mu.Unlock()
}

type partyLoadingCharacterRepository struct {
	dnfrepo.CharacterRepository
	cache *partyLoadingSnapshots
}

func (r partyLoadingCharacterRepository) Load(ctx context.Context, id string) (dnfrepo.CharacterRecord, bool, error) {
	return readPartyLoadingSnapshot(ctx, &r.cache.mu, r.cache.characters, id, r.CharacterRepository.Load, dnfrepo.CloneCharacter)
}
func (r partyLoadingCharacterRepository) Save(ctx context.Context, row dnfrepo.CharacterRecord) error {
	r.cache.invalidate()
	err := r.CharacterRepository.Save(ctx, row)
	r.cache.invalidate()
	return err
}

type partyLoadingEquipmentRepository struct {
	dnfrepo.EquipmentRepository
	cache *partyLoadingSnapshots
}

func (r partyLoadingEquipmentRepository) Load(ctx context.Context, id string) (dnfrepo.EquipmentRecord, bool, error) {
	return readPartyLoadingSnapshot(ctx, &r.cache.mu, r.cache.equipment, id, r.EquipmentRepository.Load, dnfrepo.CloneEquipment)
}
func (r partyLoadingEquipmentRepository) Save(ctx context.Context, row dnfrepo.EquipmentRecord) error {
	r.cache.invalidate()
	err := r.EquipmentRepository.Save(ctx, row)
	r.cache.invalidate()
	return err
}
func (c *partyLoadingSnapshots) wrap(repos dnfrepo.Group) dnfrepo.Group {
	if repos.Character != nil {
		repos.Character = partyLoadingCharacterRepository{repos.Character, c}
	}
	if repos.Equipment != nil {
		repos.Equipment = partyLoadingEquipmentRepository{repos.Equipment, c}
	}
	return repos
}

func (s *Service) withPartyLoadingSnapshot(ctx context.Context, session *gameSession) context.Context {
	if ctx == nil {
		ctx = context.Background()
	}
	if ctx.Value(partyLoadingSnapshotKey{}) != nil || session == nil {
		return ctx
	}
	cache := session.partyLoadingSnapshots.Load()
	if cache != nil && cache.owners[session] != session.dungeonPlacementEpoch.Load() {
		return ctx
	}
	if cache == nil {
		return ctx
	}
	return context.WithValue(ctx, partyLoadingSnapshotKey{}, cache)
}

func (s *Service) preloadPartyLoadingSnapshots(cache *partyLoadingSnapshots, owners map[uint16]partyDungeonLoadingOwner) {
	repos, ok := s.repositoryGroup()
	if !ok {
		return
	}
	repos = cache.wrap(repos)
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	var wg sync.WaitGroup
	preloaded := make(map[uint16]partyLoadingPeerSource, len(owners))
	for id, owner := range owners {
		// Capture before reading so a concurrent gear change also invalidates the pair.
		if identity := owner.route.canonical; owner.session != nil && identity.session == owner.session && identity.character == id {
			preloaded[id] = partyLoadingPeerSource{identity: identity, revision: currentCrossSceneAppearanceRevision(owner.session)}
		}
		wg.Add(1)
		go func(id uint16) {
			defer wg.Done()
			key := strconv.Itoa(int(id))
			if repos.Character != nil {
				_, _, _ = repos.Character.Load(ctx, key)
			}
			if repos.Equipment != nil {
				_, _, _ = repos.Equipment.Load(ctx, key)
			}
		}(id)
	}
	wg.Wait()
	cache.mu.Lock()
	cache.preloaded = preloaded
	cache.mu.Unlock()
}

// Only frozen, still-loading owners may seed a read-only peer projection.
// An auxiliary socket, a replacement binding or the next visit reads live data.
func (c *partyLoadingSnapshots) currentLocked(identity boundGameSessionCharacter) bool {
	p := identity.session
	epoch, owner := c.owners[p]
	return p != nil && owner && c.preloaded[identity.character].identity == identity && p.visualCharacter.Load() == identity.generation &&
		p.partyLoadingSnapshots.Load() == c && p.dungeonPlacementEpoch.Load() == epoch
}

// Copy into the existing per-projection memo. Inventory, manual inspections,
// later recovery rounds and unrelated repository callers keep their live reads.
func (s *Service) seedPartyLoadingPeerMemo(ctx context.Context, receiver, actor boundGameSessionCharacter) context.Context {
	c, _ := ctx.Value(partyLoadingSnapshotKey{}).(*partyLoadingSnapshots)
	if c == nil {
		return ctx
	}
	id := strconv.Itoa(int(actor.character))
	c.mu.Lock()
	character, equipment := c.characters[id], c.equipment[id]
	revision := c.preloaded[actor.character].revision
	ready := c.currentLocked(receiver) && c.currentLocked(actor) && character != nil && equipment != nil
	c.mu.Unlock()
	if !ready || !character.found || !equipment.found || character.record.CharacterID != id || equipment.record.CharacterID != id {
		return ctx
	}
	if revision != currentCrossSceneAppearanceRevision(actor.session) || character.record.AccountID == "" || character.record.AccountID != s.accountIDForSession(actor.session) {
		return ctx
	}
	ctx, memo := withEquipMode0RepositoryMemo(ctx)
	memo.loading = c
	memo.character = map[string]memoCharacterEntry{id: {record: dnfrepo.CloneCharacter(character.record), found: true}}
	memo.equipment = map[string]memoEquipmentEntry{id: {record: dnfrepo.CloneEquipment(equipment.record), found: true}}
	return context.WithValue(ctx, partyLoadingInitializationKey{}, actor)
}

// A loading context by itself is also used for unrelated inventory and profile
// reads. Only the admitted local callback and the verified peer projection above
// may share proof that all six legacy initialization records already exist.
func (s *Service) withPartyLoadingOwnerSnapshot(ctx context.Context, session *gameSession) context.Context {
	ctx = s.withPartyLoadingSnapshot(ctx, session)
	if session == nil || session.partyLoadingPrepared == nil || ctx.Value(partyLoadingSnapshotKey{}) == nil {
		return ctx
	}
	owner := session.partyLoadingPrepared.owner
	if owner.session != session || owner.route.canonical.session != session || !s.partyDungeonLoadingOwnerCurrent(owner) {
		return ctx
	}
	return context.WithValue(ctx, partyLoadingInitializationKey{}, owner.route.canonical)
}

// Remember only a successful presence check. Skill points, experience,
// inventory, equipment and settings contents keep their own live reads. A
// missing or failed check stays on the original initialization/repair path.
func (s *Service) partyLoadingInitializationComplete(ctx context.Context, record dnfrepo.CharacterRecord, publish bool) bool {
	if s == nil || ctx == nil || ctx.Err() != nil {
		return false
	}
	identity, ok := ctx.Value(partyLoadingInitializationKey{}).(boundGameSessionCharacter)
	if !ok || identity.session == nil || record.CharacterID != strconv.Itoa(int(identity.character)) ||
		record.AccountID == "" || record.AccountID != s.accountIDForSession(identity.session) || !s.boundGameSessionCharacterCurrent(identity) {
		return false
	}
	c, _ := ctx.Value(partyLoadingSnapshotKey{}).(*partyLoadingSnapshots)
	if c == nil {
		return false
	}
	revision := currentCrossSceneAppearanceRevision(identity.session)
	c.mu.Lock()
	defer c.mu.Unlock()
	source := c.preloaded[identity.character]
	if !c.currentLocked(identity) || source.revision != revision {
		return false
	}
	if publish {
		source.initialized = true
		c.preloaded[identity.character] = source
	}
	return source.initialized
}

// The adjacent op9 has its own deadline and memo. Seed the remaining rows only
// from this same cycle. The batch still verifies identity and account ownership.
func (c *partyLoadingSnapshots) seedPeerRoster(batch *partyFrameCharacterBatch, characterID uint16) {
	id := strconv.Itoa(int(characterID))
	c.mu.Lock()
	source := c.preloaded[characterID]
	identity := source.identity
	entry := c.characters[id]
	ready := c.currentLocked(identity) && entry != nil
	c.mu.Unlock()
	if !ready || !entry.found || source.revision != currentCrossSceneAppearanceRevision(identity.session) {
		return
	}
	name := entry.record.Name
	if name == "" {
		name = csharpSelectCharacterName(identity.character)
	}
	batch.seedProjectionCharacter(identity, name, entry.record, true)
}

func (s *Service) finishPartyLoadingSnapshot(partyID uint16, cycle *partyDungeonLoadingCycle, id uint16) {
	s.partyDungeonLoadingMu.Lock()
	defer s.partyDungeonLoadingMu.Unlock()
	if s.partyDungeonLoadingCycles[partyID] != cycle {
		return
	}
	if cycle.snapshotFinished == nil {
		cycle.snapshotFinished = make(map[uint16]bool)
	}
	cycle.snapshotFinished[id] = true
	if cache := cycle.snapshots; cache != nil {
		cache.mu.Lock()
		delete(cache.preloaded, id)
		cache.mu.Unlock()
	}
	for member := range cycle.preparing {
		if !cycle.snapshotFinished[member] {
			return
		}
	}
	clearPartyLoadingSnapshotLocked(cycle)
	cycle.preparing = nil
	cycle.snapshotFinished = nil
	if cycle.retireAfterActivation {
		s.retirePartyDungeonLoadingCycleLocked(partyID)
	}
}

func (r partyLoadingCharacterRepository) LoadCharacterMirrorStats(ctx context.Context, id string, keys ...string) (dnfrepo.CharacterMirrorStats, bool, error) {
	if ctx != nil {
		if err := ctx.Err(); err != nil {
			return dnfrepo.CharacterMirrorStats{}, false, err
		}
	}
	r.cache.mu.Lock()
	entry := r.cache.characters[id]
	r.cache.mu.Unlock()
	if entry != nil {
		select {
		case <-entry.done:
			return dnfrepo.SelectCharacterMirrorStats(entry.record, keys...), entry.found, entry.err
		default:
		}
	}
	return dnfrepo.LoadCharacterMirrorStats(ctx, r.CharacterRepository, id, keys...)
}

func (r partyLoadingCharacterRepository) LoadCharacterExtraStats(ctx context.Context, id string, keys ...string) (dnfrepo.CharacterMirrorStats, bool, error) {
	if ctx != nil {
		if err := ctx.Err(); err != nil {
			return dnfrepo.CharacterMirrorStats{}, false, err
		}
	}
	r.cache.mu.Lock()
	entry := r.cache.characters[id]
	r.cache.mu.Unlock()
	if entry != nil {
		select {
		case <-entry.done:
			return dnfrepo.SelectCharacterMirrorStats(entry.record, keys...), entry.found, entry.err
		default:
		}
	}
	return dnfrepo.LoadCharacterExtraStats(ctx, r.CharacterRepository, id, keys...)
}
