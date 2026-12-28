package workflow

import (
	"context"
	"crypto/rand"
	"encoding/hex"
	"errors"
	"fmt"
	"sync"
	"time"

	"dfolan/internal/catalog"
	"dfolan/internal/database"
	"dfolan/internal/savecontract"
)

var (
	ErrGuildOffline = errors.New("guild participant is no longer connected")
	ErrGuildWindow  = errors.New("guild name/introduction must be validated in this window")
	ErrGuildCleanup = errors.New("previous guild request cancellation must finish first")
)

// GuildCreationStore keeps network/session logic out of the persistence layer.
type GuildCreationStore interface {
	GuildNameAvailable(context.Context, string) (bool, error)
	BeginGuildCreation(context.Context, database.GuildIdentity, database.GuildIdentity, string, string, string, time.Time) (database.GuildCreationRequest, error)
	ResolveGuildCreation(context.Context, database.GuildIdentity, string, bool) (database.GuildCreationRequest, error)
	CancelGuildCreation(context.Context, database.GuildIdentity, string) error
	CancelOtherGuildSessions(context.Context, database.GuildIdentity) ([]database.GuildCreationRequest, error)
	CommitGuildCreation(context.Context, database.GuildIdentity, database.GuildIdentity, string, catalog.GuildRules) (database.Guild, database.Character, bool, error)
}

var _ GuildCreationStore = (*database.Store)(nil)

// GuildCreationPolicy is supplied only after the native name/filter and timeout
// contracts are verified. There is deliberately no permissive/default policy.
// Hooks must be pure, bounded and must not call back into this service.
type GuildCreationPolicy struct {
	ValidateName         func(string) error
	ValidateIntroduction func(string) error
	ApprovalDeadline     func(time.Time) (time.Time, error)
}

// GuildConnection is an opaque capability created from an authenticated role.
// Do not reconstruct it from a wire_id, character name or client-provided token.
type GuildConnection struct {
	identity     database.GuildIdentity
	checkedName  string
	introduction string
	introChecked bool
	request      string
}

// GuildCreationService is shared by all game connections in one gateway. Its
// mutex serializes disconnect/name invalidation against the two-person commit.
// Network writes happen AFTER these methods return; no send callback is invoked
// while holding either the service lock or a database transaction.
type GuildCreationService struct {
	mu          sync.Mutex
	store       GuildCreationStore
	rules       catalog.GuildRules
	policy      GuildCreationPolicy
	connections map[int64]*GuildConnection
	requests    map[string]database.GuildCreationRequest
	cleanup     map[string]database.GuildCreationRequest
}

func NewGuildCreationService(store GuildCreationStore, rules catalog.GuildRules, policy GuildCreationPolicy) (*GuildCreationService, error) {
	if store == nil || rules.CreateGold == 0 || !guildSourceHash(rules.SourceChecksum) || !guildSourceHash(rules.ScriptSHA256) {
		return nil, fmt.Errorf("guild creation requires storage and verified PVF rules")
	}
	if policy.ValidateName == nil || policy.ValidateIntroduction == nil || policy.ApprovalDeadline == nil {
		return nil, fmt.Errorf("guild creation requires verified text and deadline policies")
	}
	return &GuildCreationService{store: store, rules: rules, policy: policy, connections: make(map[int64]*GuildConnection),
		requests: make(map[string]database.GuildCreationRequest), cleanup: make(map[string]database.GuildCreationRequest)}, nil
}

func guildSourceHash(value string) bool {
	if len(value) != 64 {
		return false
	}
	_, err := hex.DecodeString(value)
	return err == nil
}

// Attach is called after acquiring the exclusive authenticated role login lease.
// It recovers approvals left by older sessions, including a gateway crash.
// Changing characters or reconnecting requires Detach first; an old disconnect
// cannot evict a new handle.
func (s *GuildCreationService) Attach(ctx context.Context, role database.Character) (*GuildConnection, []database.GuildCreationRequest, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if role.ID <= 0 || role.AccountID <= 0 || role.ConfigVersion != savecontract.Identity() {
		return nil, nil, database.ErrGuildIdentity
	}
	if s.connections[role.ID] != nil {
		return nil, nil, database.ErrGuildBusy
	}
	var nonce [32]byte
	if _, err := rand.Read(nonce[:]); err != nil {
		return nil, nil, err
	}
	c := &GuildConnection{identity: database.GuildIdentity{AccountID: role.AccountID, CharacterID: role.ID, Session: hex.EncodeToString(nonce[:])}}
	events, err := s.store.CancelOtherGuildSessions(ctx, c.identity)
	if err != nil {
		return nil, nil, err
	}
	for _, event := range events {
		s.release(event)
	}
	s.connections[role.ID] = c
	return c, events, nil
}

func (s *GuildCreationService) active(c *GuildConnection) bool {
	return c != nil && s.connections[c.identity.CharacterID] == c
}

func (s *GuildCreationService) pending(c *GuildConnection) (database.GuildCreationRequest, error) {
	if !s.active(c) {
		return database.GuildCreationRequest{}, ErrGuildOffline
	}
	if _, dirty := s.cleanup[c.request]; dirty {
		return database.GuildCreationRequest{}, ErrGuildCleanup
	}
	r, ok := s.requests[c.request]
	if !ok {
		return r, database.ErrGuildApproval
	}
	return r, nil
}

func (s *GuildCreationService) release(r database.GuildCreationRequest) {
	for _, id := range []database.GuildIdentity{r.Founder, r.Approver} {
		if c := s.connections[id.CharacterID]; c != nil && c.identity == id && c.request == r.Token {
			c.request = ""
		}
	}
	delete(s.requests, r.Token)
	delete(s.cleanup, r.Token)
}

// invalidate cancels durable approval before either party can use it again. On
// storage failure the token remains quarantined and is retried by Sweep.
func (s *GuildCreationService) invalidate(ctx context.Context, c *GuildConnection) (*database.GuildCreationRequest, error) {
	c.checkedName = ""
	c.introduction = ""
	c.introChecked = false
	r, ok := s.requests[c.request]
	if !ok {
		c.request = ""
		return nil, nil
	}
	if r.Status == "created" {
		s.release(r)
		return nil, nil
	}
	s.cleanup[r.Token] = r
	if err := s.store.CancelGuildCreation(ctx, r.Founder, r.Token); err != nil {
		return nil, errors.Join(ErrGuildCleanup, err)
	}
	s.release(r)
	r.Status = "cancelled"
	return &r, nil
}

// ResetWindow covers closing/reopening or changing the checked name. A returned
// cancellation is an event for the adapter to notify; it is not a wire packet.
func (s *GuildCreationService) ResetWindow(ctx context.Context, c *GuildConnection) (*database.GuildCreationRequest, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if !s.active(c) {
		return nil, ErrGuildOffline
	}
	return s.invalidate(ctx, c)
}

// Detach marks the connection offline even if SQLite cancellation fails. Sweep
// retains the exact old identities for retry without resurrecting the session.
func (s *GuildCreationService) Detach(ctx context.Context, c *GuildConnection) (*database.GuildCreationRequest, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if !s.active(c) {
		return nil, nil
	}
	delete(s.connections, c.identity.CharacterID)
	return s.invalidate(ctx, c)
}

// CheckName never leaves a previous successful name cached after a failed check.
func (s *GuildCreationService) CheckName(ctx context.Context, c *GuildConnection, name string) (bool, *database.GuildCreationRequest, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if !s.active(c) {
		return false, nil, ErrGuildOffline
	}
	cancelled, err := s.invalidate(ctx, c)
	if err != nil {
		return false, cancelled, err
	}
	if err = s.policy.ValidateName(name); err != nil {
		return false, cancelled, err
	}
	ok, err := s.store.GuildNameAvailable(ctx, name)
	if err != nil || !ok {
		return false, cancelled, err
	}
	c.checkedName = name
	return true, cancelled, nil
}

// ValidateIntroduction is the CMD731 prerequisite. Updating it while an approval
// exists is refused: the adapter must first reset/check the creation window.
func (s *GuildCreationService) ValidateIntroduction(c *GuildConnection, introduction string) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	if !s.active(c) {
		return ErrGuildOffline
	}
	if c.request != "" {
		return database.ErrGuildBusy
	}
	c.introChecked = false
	c.introduction = ""
	if c.checkedName == "" {
		return ErrGuildWindow
	}
	if err := s.policy.ValidateIntroduction(introduction); err != nil {
		return err
	}
	c.introduction = introduction
	c.introChecked = true
	return nil
}

// RequestApproval receives an already resolved, authenticated target connection.
// It does not guess the native server selector-to-character lookup contract.
func (s *GuildCreationService) RequestApproval(ctx context.Context, founder, approver *GuildConnection) (database.GuildCreationRequest, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	var zero database.GuildCreationRequest
	if !s.active(founder) || !s.active(approver) {
		return zero, ErrGuildOffline
	}
	if founder.identity.AccountID == approver.identity.AccountID {
		return zero, database.ErrGuildIdentity
	}
	if founder.request != "" || approver.request != "" {
		return zero, database.ErrGuildBusy
	}
	if founder.checkedName == "" || !founder.introChecked {
		return zero, ErrGuildWindow
	}
	now := time.Now()
	expires, err := s.policy.ApprovalDeadline(now)
	if err != nil {
		return zero, err
	}
	if !expires.After(now) {
		return zero, database.ErrGuildApproval
	}
	r, err := s.store.BeginGuildCreation(ctx, founder.identity, approver.identity, founder.checkedName, founder.introduction, s.rules.SourceChecksum, expires)
	if err != nil {
		return zero, err
	}
	s.requests[r.Token] = r
	founder.request = r.Token
	approver.request = r.Token
	return r, nil
}

// PendingApproval captures the server token for a dispatch job. Resolve checks
// it again when the job executes. CMD734 itself contains no token: same-session
// late wire replies still require an ordering/cancellation barrier in the adapter.
func (s *GuildCreationService) PendingApproval(c *GuildConnection) (database.GuildCreationRequest, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	r, err := s.pending(c)
	if err != nil {
		return r, err
	}
	if r.Approver != c.identity || r.Status != "pending" || r.ExpiresAt <= time.Now().UnixMilli() {
		return database.GuildCreationRequest{}, database.ErrGuildApproval
	}
	return r, nil
}

// PendingCreation captures the founder's token when CMD68 is dispatched. CMD68
// carries neither a name nor a token, so callers must not resolve a fresh token
// later when an asynchronous job runs. Create rechecks this captured identity.
// Like CMD734, late wire messages still require adapter ordering evidence.
func (s *GuildCreationService) PendingCreation(c *GuildConnection) (database.GuildCreationRequest, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	r, err := s.pending(c)
	if err != nil {
		return r, err
	}
	if r.Founder != c.identity || (r.Status != "approved" && r.Status != "created") {
		return database.GuildCreationRequest{}, database.ErrGuildApproval
	}
	if r.Status != "created" && r.ExpiresAt <= time.Now().UnixMilli() {
		return database.GuildCreationRequest{}, database.ErrGuildApproval
	}
	return r, nil
}

func (s *GuildCreationService) Resolve(ctx context.Context, approver *GuildConnection, token string, accept bool) (database.GuildCreationRequest, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	r, err := s.pending(approver)
	if err != nil {
		return r, err
	}
	if token != r.Token || r.Approver != approver.identity {
		return database.GuildCreationRequest{}, database.ErrGuildIdentity
	}
	if c := s.connections[r.Founder.CharacterID]; c == nil || c.identity != r.Founder {
		return r, ErrGuildOffline
	}
	r, err = s.store.ResolveGuildCreation(ctx, approver.identity, token, accept)
	if err != nil {
		return database.GuildCreationRequest{}, err
	}
	if accept {
		s.requests[token] = r
	} else {
		s.release(r)
	}
	return r, nil
}

// Create is serialized with both participants' Detach/ResetWindow calls. A
// successful replay reads fresh stored gold rather than returning cached state.
func (s *GuildCreationService) Create(ctx context.Context, founder *GuildConnection, token string) (database.Guild, database.Character, bool, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	var g database.Guild
	var role database.Character
	r, err := s.pending(founder)
	if err != nil {
		return g, role, false, err
	}
	if r.Token != token || r.Founder != founder.identity {
		return g, role, false, database.ErrGuildIdentity
	}
	if r.Name != founder.checkedName || !founder.introChecked || r.Introduction != founder.introduction {
		return g, role, false, ErrGuildWindow
	}
	if r.Status != "created" {
		if c := s.connections[r.Approver.CharacterID]; c == nil || c.identity != r.Approver {
			return g, role, false, ErrGuildOffline
		}
	}
	g, role, replay, err := s.store.CommitGuildCreation(ctx, r.Founder, r.Approver, token, s.rules)
	if err != nil {
		return g, role, replay, err
	}
	r.Status = "created"
	r.GuildID = g.ID
	s.requests[token] = r
	if c := s.connections[r.Approver.CharacterID]; c != nil && c.identity == r.Approver && c.request == token {
		c.request = ""
	}
	return g, role, replay, nil
}

// Sweep is invoked by gateway lifecycle scheduling, not an owned background
// goroutine. It retries durable cancellations and expires requests, returning
// events only after successful persistence. No arbitrary timeout is introduced.
func (s *GuildCreationService) Sweep(ctx context.Context) ([]database.GuildCreationRequest, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	for token, r := range s.requests {
		if (r.Status == "pending" || r.Status == "approved") && r.ExpiresAt <= time.Now().UnixMilli() {
			s.cleanup[token] = r
		}
	}
	var events []database.GuildCreationRequest
	var errs []error
	for _, r := range s.cleanup {
		if err := s.store.CancelGuildCreation(ctx, r.Founder, r.Token); err != nil {
			errs = append(errs, err)
			continue
		}
		s.release(r)
		r.Status = "cancelled"
		events = append(events, r)
	}
	return events, errors.Join(errs...)
}
