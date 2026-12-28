package workflow

import (
	"context"
	"errors"
	"fmt"
	"strings"
	"testing"
	"time"

	"dfolan/internal/catalog"
	"dfolan/internal/database"
	"dfolan/internal/savecontract"
)

// Storage transaction tests live in database/guild_test.go. This fake makes
// connection/window orchestration failures observable before persistence calls.
type guildCreationFake struct {
	requests                 map[string]database.GuildCreationRequest
	nameAvailable            bool
	cancelErr                error
	commits, charges, starts int
}

func (f *guildCreationFake) GuildNameAvailable(context.Context, string) (bool, error) {
	return f.nameAvailable, nil
}
func (f *guildCreationFake) BeginGuildCreation(_ context.Context, a, b database.GuildIdentity, name, intro, source string, expires time.Time) (database.GuildCreationRequest, error) {
	f.starts++
	r := database.GuildCreationRequest{Token: fmt.Sprintf("request-%d", f.starts), Founder: a, Approver: b, Name: name, Introduction: intro, SourceChecksum: source, Status: "pending", ExpiresAt: expires.UnixMilli()}
	f.requests[r.Token] = r
	return r, nil
}
func (f *guildCreationFake) ResolveGuildCreation(_ context.Context, actor database.GuildIdentity, token string, accept bool) (database.GuildCreationRequest, error) {
	r, ok := f.requests[token]
	if !ok || r.Approver != actor || r.Status != "pending" {
		return r, database.ErrGuildApproval
	}
	r.Status = "rejected"
	if accept {
		r.Status = "approved"
	}
	f.requests[token] = r
	return r, nil
}
func (f *guildCreationFake) CancelGuildCreation(_ context.Context, _ database.GuildIdentity, token string) error {
	if f.cancelErr != nil {
		return f.cancelErr
	}
	r := f.requests[token]
	r.Status = "cancelled"
	f.requests[token] = r
	return nil
}
func (f *guildCreationFake) CancelOtherGuildSessions(_ context.Context, actor database.GuildIdentity) ([]database.GuildCreationRequest, error) {
	var events []database.GuildCreationRequest
	for token, r := range f.requests {
		if (r.Status == "pending" || r.Status == "approved") &&
			((r.Founder.CharacterID == actor.CharacterID && r.Founder.Session != actor.Session) || (r.Approver.CharacterID == actor.CharacterID && r.Approver.Session != actor.Session)) {
			r.Status = "cancelled"
			f.requests[token] = r
			events = append(events, r)
		}
	}
	return events, nil
}
func (f *guildCreationFake) CommitGuildCreation(_ context.Context, a, b database.GuildIdentity, token string, _ catalog.GuildRules) (database.Guild, database.Character, bool, error) {
	f.commits++
	r := f.requests[token]
	replay := r.Status == "created"
	if a != r.Founder || b != r.Approver || (!replay && r.Status != "approved") {
		return database.Guild{}, database.Character{}, false, database.ErrGuildApproval
	}
	if !replay {
		f.charges++
	}
	r.Status = "created"
	r.GuildID = 1
	f.requests[token] = r
	return database.Guild{ID: 1, Name: r.Name}, database.Character{ID: a.CharacterID, AccountID: a.AccountID}, replay, nil
}

func guildServiceFixture(t *testing.T) (*GuildCreationService, *guildCreationFake, *GuildConnection, *GuildConnection) {
	t.Helper()
	f := &guildCreationFake{requests: make(map[string]database.GuildCreationRequest), nameAvailable: true}
	rules := catalog.GuildRules{CreateGold: 37, SourceChecksum: strings.Repeat("a", 64), ScriptSHA256: strings.Repeat("b", 64)}
	// This is a deliberately synthetic test policy, not production gameplay data.
	p := GuildCreationPolicy{
		ValidateName: func(n string) error {
			if n == "bad" || n == "" {
				return database.ErrGuildName
			}
			return nil
		},
		ValidateIntroduction: func(n string) error {
			if n == "bad" {
				return ErrGuildWindow
			}
			return nil
		},
		ApprovalDeadline: func(now time.Time) (time.Time, error) { return now.Add(time.Hour), nil },
	}
	s, err := NewGuildCreationService(f, rules, p)
	if err != nil {
		t.Fatal(err)
	}
	attach := func(id int64) *GuildConnection {
		c, _, e := s.Attach(context.Background(), database.Character{ID: id, AccountID: id, ConfigVersion: savecontract.Identity()})
		if e != nil {
			t.Fatal(e)
		}
		return c
	}
	return s, f, attach(1), attach(2)
}

func guildPrepareRequest(t *testing.T, s *GuildCreationService, a, b *GuildConnection) database.GuildCreationRequest {
	t.Helper()
	ok, _, err := s.CheckName(context.Background(), a, "checked")
	if err != nil || !ok {
		t.Fatalf("name: %v %v", ok, err)
	}
	if err = s.ValidateIntroduction(a, "intro"); err != nil {
		t.Fatal(err)
	}
	r, err := s.RequestApproval(context.Background(), a, b)
	if err != nil {
		t.Fatal(err)
	}
	return r
}

func TestGuildCreationWindowAndApproverAssociation(t *testing.T) {
	s, f, a, b := guildServiceFixture(t)
	ctx := context.Background()
	if _, err := s.RequestApproval(ctx, a, b); !errors.Is(err, ErrGuildWindow) {
		t.Fatalf("unchecked name: %v", err)
	}
	ok, _, err := s.CheckName(ctx, a, "checked")
	if err != nil || !ok {
		t.Fatal(err)
	}
	if _, err = s.RequestApproval(ctx, a, b); !errors.Is(err, ErrGuildWindow) {
		t.Fatalf("unchecked introduction: %v", err)
	}
	r := guildPrepareRequest(t, s, a, b)
	if _, err = s.PendingCreation(a); !errors.Is(err, database.ErrGuildApproval) {
		t.Fatalf("pending approval became creatable: %v", err)
	}
	if _, err = s.Resolve(ctx, a, r.Token, true); !errors.Is(err, database.ErrGuildIdentity) {
		t.Fatalf("founder self-approval: %v", err)
	}
	if _, err = s.Resolve(ctx, b, "old-token", true); !errors.Is(err, database.ErrGuildIdentity) {
		t.Fatalf("old queued approval: %v", err)
	}
	if _, err = s.Resolve(ctx, b, r.Token, true); err != nil {
		t.Fatal(err)
	}
	if captured, e := s.PendingCreation(a); e != nil || captured.Token != r.Token {
		t.Fatalf("capture create: %+v %v", captured, e)
	}
	if _, e := s.PendingCreation(b); !errors.Is(e, database.ErrGuildApproval) {
		t.Fatalf("approver captured founder create: %v", e)
	}
	g, _, replay, err := s.Create(ctx, a, r.Token)
	if err != nil || replay || g.ID == 0 {
		t.Fatalf("create: %+v %v %v", g, replay, err)
	}
	_, _, replay, err = s.Create(ctx, a, r.Token)
	if err != nil || !replay || f.charges != 1 {
		t.Fatalf("replay=%v charges=%d error=%v", replay, f.charges, err)
	}
}

func TestGuildDisconnectInvalidatesApprovalAndOldHandle(t *testing.T) {
	s, f, a, b := guildServiceFixture(t)
	ctx := context.Background()
	r := guildPrepareRequest(t, s, a, b)
	if _, err := s.Resolve(ctx, b, r.Token, true); err != nil {
		t.Fatal(err)
	}
	if _, err := s.Detach(ctx, b); err != nil {
		t.Fatal(err)
	}
	if _, _, _, err := s.Create(ctx, a, r.Token); err == nil {
		t.Fatal("created after approver disconnected")
	}
	if f.commits != 0 {
		t.Fatal("offline creation reached database")
	}
	replacement, _, err := s.Attach(ctx, database.Character{ID: 2, AccountID: 2, ConfigVersion: savecontract.Identity()})
	if err != nil {
		t.Fatal(err)
	}
	if replacement.identity.Session == b.identity.Session {
		t.Fatal("reconnect reused session identity")
	}
	if _, err = s.Detach(ctx, b); err != nil {
		t.Fatal(err)
	}
	if !s.active(replacement) {
		t.Fatal("late old disconnect removed new connection")
	}
	if _, err = s.Resolve(ctx, b, r.Token, true); !errors.Is(err, ErrGuildOffline) {
		t.Fatalf("retired handle: %v", err)
	}
}

func TestGuildCancellationFailureQuarantinesBothParticipants(t *testing.T) {
	s, f, a, b := guildServiceFixture(t)
	ctx := context.Background()
	r := guildPrepareRequest(t, s, a, b)
	if _, err := s.Resolve(ctx, b, r.Token, true); err != nil {
		t.Fatal(err)
	}
	f.cancelErr = errors.New("storage unavailable")
	if _, err := s.ResetWindow(ctx, a); !errors.Is(err, ErrGuildCleanup) {
		t.Fatalf("cancellation failure: %v", err)
	}
	if _, _, _, err := s.Create(ctx, a, r.Token); !errors.Is(err, ErrGuildCleanup) {
		t.Fatalf("dirty request reused: %v", err)
	}
	if _, err := s.PendingApproval(b); !errors.Is(err, ErrGuildCleanup) {
		t.Fatalf("other participant not quarantined: %v", err)
	}
	if f.commits != 0 {
		t.Fatal("quarantined request reached commit")
	}
	f.cancelErr = nil
	events, err := s.Sweep(ctx)
	if err != nil || len(events) != 1 || events[0].Token != r.Token || events[0].Status != "cancelled" {
		t.Fatalf("retry: %+v %v", events, err)
	}
	if _, err = s.RequestApproval(ctx, a, b); !errors.Is(err, ErrGuildWindow) {
		t.Fatalf("reset reused checked name: %v", err)
	}
	next := guildPrepareRequest(t, s, a, b)
	if next.Token == r.Token {
		t.Fatal("new request reused token")
	}
}

func TestGuildFailedRecheckCannotReuseOldSuccess(t *testing.T) {
	s, f, a, b := guildServiceFixture(t)
	ctx := context.Background()
	guildPrepareRequest(t, s, a, b)
	f.nameAvailable = false
	ok, event, err := s.CheckName(ctx, a, "new-name")
	if err != nil || ok || event == nil {
		t.Fatalf("recheck: %v %+v %v", ok, event, err)
	}
	if err = s.ValidateIntroduction(a, "intro"); !errors.Is(err, ErrGuildWindow) {
		t.Fatalf("cached success survived failure: %v", err)
	}
	if _, err = s.RequestApproval(ctx, a, b); !errors.Is(err, ErrGuildWindow) {
		t.Fatalf("cached name reused: %v", err)
	}
}

func TestGuildPolicyIsRequiredAndExpiredRequestIsCancelled(t *testing.T) {
	s, _, a, b := guildServiceFixture(t)
	if _, err := NewGuildCreationService(s.store, s.rules, GuildCreationPolicy{}); err == nil {
		t.Fatal("missing policy silently defaulted")
	}
	r := guildPrepareRequest(t, s, a, b)
	r.ExpiresAt = time.Now().Add(-time.Second).UnixMilli()
	s.requests[r.Token] = r
	events, err := s.Sweep(context.Background())
	if err != nil || len(events) != 1 {
		t.Fatalf("expiry: %+v %v", events, err)
	}
	if _, err = s.PendingApproval(b); err == nil {
		t.Fatal("expired approval remains answerable")
	}
}

func TestGuildNewServiceRecoversPriorSessionRequests(t *testing.T) {
	s, f, a, b := guildServiceFixture(t)
	r := guildPrepareRequest(t, s, a, b)
	if _, err := s.Resolve(context.Background(), b, r.Token, true); err != nil {
		t.Fatal(err)
	}
	// Simulate losing in-memory sessions without a clean Detach (process crash).
	restarted, err := NewGuildCreationService(f, s.rules, s.policy)
	if err != nil {
		t.Fatal(err)
	}
	c, events, err := restarted.Attach(context.Background(), database.Character{ID: 1, AccountID: 1, ConfigVersion: savecontract.Identity()})
	if err != nil || c == nil || len(events) != 1 || events[0].Token != r.Token {
		t.Fatalf("restart recovery: %+v %v", events, err)
	}
	if f.requests[r.Token].Status != "cancelled" {
		t.Fatal("old approval persisted across new login")
	}
}
