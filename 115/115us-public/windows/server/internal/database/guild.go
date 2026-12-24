package database

import (
	"context"
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"strings"
	"time"
	"unicode"
	"unicode/utf8"

	"dfolan/internal/catalog"
	"dfolan/internal/database/sqlcgen"
	"dfolan/internal/savecontract"
)

var (
	ErrGuildMember   = errors.New("character already belongs to a guild")
	ErrGuildBusy     = errors.New("character has a pending guild creation")
	ErrGuildName     = errors.New("guild name is unavailable")
	ErrGuildApproval = errors.New("guild approval is absent, expired or no longer valid")
	ErrGuildIdentity = errors.New("guild request identity or session mismatch")
	ErrGuildGold     = errors.New("insufficient guild creation gold")
)

// GuildIdentity is a server-authenticated character and connection incarnation.
// Session must change after reconnect; it is never a client-supplied wire ID.
type GuildIdentity struct {
	AccountID   int64
	CharacterID int64
	Session     string
}

func (i GuildIdentity) valid() bool {
	return i.AccountID > 0 && i.CharacterID > 0 && strings.TrimSpace(i.Session) != ""
}

type Guild struct {
	ID             int64
	Name           string
	Introduction   string
	LeaderID       int64
	SourceChecksum string
	CreateGold     uint32
	CreatedAt      int64 // Unix milliseconds; independent of legacy SQL timestamp codecs.
}

type GuildMember struct {
	CharacterID int64
	AccountID   int64
	Name        string
	JoinedAt    int64
}

type GuildCreationRequest struct {
	Token          string
	Founder        GuildIdentity
	Approver       GuildIdentity
	Name           string
	Introduction   string
	SourceChecksum string
	Status         string // Internal state, not the native approval enum.
	GuildID        int64
	CreatedAt      int64
	ExpiresAt      int64
}

// Name validation here is structural only. Native length/filter/case semantics
// belong to the protocol adapter once proven; do not silently rename input.
func guildTextValid(s string, nonempty bool) bool {
	if !utf8.ValidString(s) || (nonempty && (s == "" || strings.TrimSpace(s) != s)) {
		return false
	}
	for _, r := range s {
		if unicode.IsControl(r) {
			return false
		}
	}
	return true
}

func guildHashValid(s string) bool {
	if len(s) != 64 {
		return false
	}
	_, err := hex.DecodeString(s)
	return err == nil
}

func (s *Store) GuildNameAvailable(ctx context.Context, name string) (bool, error) {
	if !guildTextValid(name, true) {
		return false, ErrGuildName
	}
	exists, err := s.queries.GuildNameExists(ctx, name)
	return !exists, err
}

func guildEligible(ctx context.Context, tx txHandle, who GuildIdentity) (Character, error) {
	role, err := lockCharacter(ctx, tx, who.AccountID, who.CharacterID)
	if err != nil {
		return role, storageError(err)
	}
	_, err = tx.queries().GuildForCharacter(ctx, who.CharacterID)
	if err == nil {
		return role, ErrGuildMember
	}
	if !errors.Is(err, ErrNotFound) {
		return role, err
	}
	return role, nil
}

// BeginGuildCreation persists a server-issued token and reserves both characters.
// The caller supplies a deadline from verified rules/policy; storage invents no
// gameplay timeout. It must also hold both live session leases while calling.
func (s *Store) BeginGuildCreation(ctx context.Context, founder, approver GuildIdentity, name, introduction, source string, expires time.Time) (GuildCreationRequest, error) {
	var r GuildCreationRequest
	if !founder.valid() || !approver.valid() || founder.AccountID == approver.AccountID || founder.CharacterID == approver.CharacterID {
		return r, ErrGuildIdentity
	}
	if !guildTextValid(name, true) || !guildTextValid(introduction, false) {
		return r, ErrGuildName
	}
	now := time.Now().UnixMilli()
	if !guildHashValid(source) || expires.UnixMilli() <= now {
		return r, ErrGuildApproval
	}
	var token [32]byte
	if _, err := rand.Read(token[:]); err != nil {
		return r, err
	}
	r = GuildCreationRequest{Token: hex.EncodeToString(token[:]), Founder: founder, Approver: approver, Name: name, Introduction: introduction,
		SourceChecksum: source, Status: "pending", CreatedAt: now, ExpiresAt: expires.UnixMilli()}
	tx, err := s.engine.begin(ctx)
	if err != nil {
		return GuildCreationRequest{}, err
	}
	defer tx.rollback(ctx)
	q := tx.queries()
	if err = q.GuildExpireRequests(ctx, now); err != nil {
		return GuildCreationRequest{}, err
	}
	for _, who := range []GuildIdentity{founder, approver} {
		role, eligibleErr := guildEligible(ctx, tx, who)
		if eligibleErr != nil {
			return GuildCreationRequest{}, eligibleErr
		}
		if role.ConfigVersion != savecontract.Identity() {
			return GuildCreationRequest{}, fmt.Errorf("guild character save contract mismatch")
		}
		busy, e := q.GuildParticipantBusy(ctx, who.CharacterID)
		if e != nil {
			return GuildCreationRequest{}, e
		}
		if busy {
			return GuildCreationRequest{}, ErrGuildBusy
		}
	}
	exists, err := q.GuildNameExists(ctx, name)
	if err != nil {
		return GuildCreationRequest{}, err
	}
	if exists {
		return GuildCreationRequest{}, ErrGuildName
	}
	if err = q.GuildInsertRequest(ctx, r); err != nil {
		return GuildCreationRequest{}, err
	}
	if err = tx.commit(ctx); err != nil {
		return GuildCreationRequest{}, err
	}
	return r, nil
}

// ResolveGuildCreation accepts only the approver bound to this exact token and
// session. The one-byte CMD734 must be associated by the gateway, never by name.
func (s *Store) ResolveGuildCreation(ctx context.Context, actor GuildIdentity, token string, accept bool) (GuildCreationRequest, error) {
	var r GuildCreationRequest
	tx, err := s.engine.begin(ctx)
	if err != nil {
		return r, err
	}
	defer tx.rollback(ctx)
	q := tx.queries()
	r, err = q.GuildRequest(ctx, token)
	if err != nil {
		return r, err
	}
	if actor != r.Approver || !actor.valid() {
		return r, ErrGuildIdentity
	}
	want := "rejected"
	if accept {
		want = "approved"
	}
	if r.ExpiresAt <= time.Now().UnixMilli() {
		return r, ErrGuildApproval
	}
	if r.Status == want {
		return r, nil
	}
	if r.Status != "pending" {
		return r, ErrGuildApproval
	}
	for _, who := range []GuildIdentity{r.Founder, r.Approver} {
		role, eligibleErr := guildEligible(ctx, tx, who)
		if eligibleErr != nil {
			return r, eligibleErr
		}
		if role.ConfigVersion != savecontract.Identity() {
			return r, fmt.Errorf("guild character save contract mismatch")
		}
	}
	if err = q.GuildRequestStatus(ctx, token, want, nil); err != nil {
		return r, err
	}
	if !accept {
		if err = q.GuildReleaseParticipants(ctx, token); err != nil {
			return r, err
		}
	}
	if err = tx.commit(ctx); err != nil {
		return r, err
	}
	r.Status = want
	return r, nil
}

func cancelGuildRequest(ctx context.Context, q querySet, r GuildCreationRequest) error {
	if r.Status != "pending" && r.Status != "approved" {
		return nil
	}
	if err := q.GuildRequestStatus(ctx, r.Token, "cancelled", nil); err != nil {
		return err
	}
	return q.GuildReleaseParticipants(ctx, r.Token)
}

func (s *Store) CancelGuildCreation(ctx context.Context, actor GuildIdentity, token string) error {
	tx, err := s.engine.begin(ctx)
	if err != nil {
		return err
	}
	defer tx.rollback(ctx)
	r, err := tx.queries().GuildRequest(ctx, token)
	if err != nil {
		return err
	}
	if !actor.valid() || (actor != r.Founder && actor != r.Approver) {
		return ErrGuildIdentity
	}
	if err = cancelGuildRequest(ctx, tx.queries(), r); err != nil {
		return err
	}
	return tx.commit(ctx)
}

// CancelGuildSession is for window teardown/disconnect. Returning the affected
// requests lets the caller notify the other party after commit, without holding
// a database transaction while sending network data.
func (s *Store) CancelGuildSession(ctx context.Context, actor GuildIdentity) ([]GuildCreationRequest, error) {
	if !actor.valid() {
		return nil, ErrGuildIdentity
	}
	tx, err := s.engine.begin(ctx)
	if err != nil {
		return nil, err
	}
	defer tx.rollback(ctx)
	if _, err = lockCharacter(ctx, tx, actor.AccountID, actor.CharacterID); err != nil {
		return nil, storageError(err)
	}
	requests, err := tx.queries().GuildSessionRequests(ctx, actor.CharacterID, actor.Session)
	if err != nil {
		return nil, err
	}
	for i := range requests {
		if err = cancelGuildRequest(ctx, tx.queries(), requests[i]); err != nil {
			return nil, err
		}
		requests[i].Status = "cancelled"
	}
	if err = tx.commit(ctx); err != nil {
		return nil, err
	}
	return requests, nil
}

// CancelOtherGuildSessions recovers pending approvals after reconnect/crash.
// The caller must first own the exclusive authenticated character login lease.
// Only requests involving this owned character on a different session are
// cancelled; no global startup reset or cross-account cleanup is permitted.
func (s *Store) CancelOtherGuildSessions(ctx context.Context, actor GuildIdentity) ([]GuildCreationRequest, error) {
	if !actor.valid() {
		return nil, ErrGuildIdentity
	}
	tx, err := s.engine.begin(ctx)
	if err != nil {
		return nil, err
	}
	defer tx.rollback(ctx)
	if _, err = lockCharacter(ctx, tx, actor.AccountID, actor.CharacterID); err != nil {
		return nil, storageError(err)
	}
	requests, err := tx.queries().GuildOtherSessionRequests(ctx, actor.CharacterID, actor.Session)
	if err != nil {
		return nil, err
	}
	for i := range requests {
		if err = cancelGuildRequest(ctx, tx.queries(), requests[i]); err != nil {
			return nil, err
		}
		requests[i].Status = "cancelled"
	}
	if err = tx.commit(ctx); err != nil {
		return nil, err
	}
	return requests, nil
}

// debitGuildGold updates only inventory.gold and preserves all unknown fields.
// It works on the transaction's freshly locked state, never a session snapshot.
func debitGuildGold(raw json.RawMessage, cost uint32) (json.RawMessage, error) {
	var state, bag map[string]json.RawMessage
	if err := json.Unmarshal(raw, &state); err != nil {
		return nil, err
	}
	if err := json.Unmarshal(state["inventory"], &bag); err != nil {
		return nil, err
	}
	var gold uint32
	if err := json.Unmarshal(bag["gold"], &gold); err != nil {
		return nil, err
	}
	if gold < cost {
		return nil, ErrGuildGold
	}
	bag["gold"], _ = json.Marshal(gold - cost)
	encoded, err := json.Marshal(bag)
	if err != nil {
		return nil, err
	}
	state["inventory"] = encoded
	return json.Marshal(state)
}

// CommitGuildCreation atomically consumes approval, charges the PVF fee, creates
// the guild and joins both founders. Caller holds authenticated live leases for
// both identities across this call (including the approver's online check).
// Retransmission of the same token returns the receipt without another charge.
func (s *Store) CommitGuildCreation(ctx context.Context, founder, approver GuildIdentity, token string, rules catalog.GuildRules) (Guild, Character, bool, error) {
	var g Guild
	var role Character
	if !founder.valid() || !approver.valid() || rules.CreateGold == 0 || !guildHashValid(rules.SourceChecksum) || !guildHashValid(rules.ScriptSHA256) {
		return g, role, false, ErrGuildApproval
	}
	tx, err := s.engine.begin(ctx)
	if err != nil {
		return g, role, false, err
	}
	defer tx.rollback(ctx)
	q := tx.queries()
	r, err := q.GuildRequest(ctx, token)
	if err != nil {
		return g, role, false, err
	}
	if r.Founder != founder || r.Approver != approver {
		return g, role, false, ErrGuildIdentity
	}
	role, err = lockCharacter(ctx, tx, founder.AccountID, founder.CharacterID)
	if err != nil {
		return g, role, false, storageError(err)
	}
	if r.Status == "created" {
		g, err = q.GuildForCharacter(ctx, founder.CharacterID)
		if err == nil && g.ID != r.GuildID {
			err = ErrGuildApproval
		}
		return g, role, true, err
	}
	if r.Status != "approved" || r.ExpiresAt <= time.Now().UnixMilli() {
		return g, role, false, ErrGuildApproval
	}
	// Approval binds the rule snapshot; character identity binds the server save
	// contract. An archive hash must never be compared to ConfigVersion.
	if r.SourceChecksum != rules.SourceChecksum {
		return g, role, false, fmt.Errorf("guild approval rule snapshot changed")
	}
	for _, who := range []GuildIdentity{founder, approver} {
		participant, eligibleErr := guildEligible(ctx, tx, who)
		if eligibleErr != nil {
			return g, role, false, eligibleErr
		}
		if participant.ConfigVersion != savecontract.Identity() {
			return g, role, false, fmt.Errorf("guild character save contract mismatch")
		}
	}
	exists, err := q.GuildNameExists(ctx, r.Name)
	if err != nil {
		return g, role, false, err
	}
	if exists {
		return g, role, false, ErrGuildName
	}
	state, err := debitGuildGold(role.State, rules.CreateGold)
	if err != nil {
		return g, role, false, err
	}
	g = Guild{Name: r.Name, Introduction: r.Introduction, LeaderID: founder.CharacterID, SourceChecksum: rules.SourceChecksum, CreateGold: rules.CreateGold, CreatedAt: time.Now().UnixMilli()}
	g.ID, err = q.GuildInsert(ctx, g)
	if err != nil {
		return Guild{}, role, false, err
	}
	for _, who := range []GuildIdentity{founder, approver} {
		if err = q.GuildAddMember(ctx, g.ID, who.CharacterID, g.CreatedAt); err != nil {
			return Guild{}, role, false, err
		}
	}
	if err = q.UpdateCharacterState(ctx, sqlcgen.UpdateCharacterStateParams{CharacterID: role.ID, State: state}); err != nil {
		return Guild{}, role, false, err
	}
	if err = q.GuildRequestStatus(ctx, token, "created", &g.ID); err != nil {
		return Guild{}, role, false, err
	}
	if err = q.GuildReleaseParticipants(ctx, token); err != nil {
		return Guild{}, role, false, err
	}
	if err = tx.commit(ctx); err != nil {
		return Guild{}, role, false, err
	}
	role.State = state
	return g, role, false, nil
}

// LoadCharacterGuild restores the membership aggregate independently of the
// character JSON, so older character writers cannot erase guild membership.
func (s *Store) LoadCharacterGuild(ctx context.Context, account, character int64) (Guild, []GuildMember, error) {
	var g Guild
	tx, err := s.engine.begin(ctx)
	if err != nil {
		return g, nil, err
	}
	defer tx.rollback(ctx)
	if _, err = lockCharacter(ctx, tx, account, character); err != nil {
		return g, nil, storageError(err)
	}
	g, err = tx.queries().GuildForCharacter(ctx, character)
	if err != nil {
		return g, nil, err
	}
	members, err := tx.queries().GuildMembers(ctx, g.ID)
	return g, members, err
}
