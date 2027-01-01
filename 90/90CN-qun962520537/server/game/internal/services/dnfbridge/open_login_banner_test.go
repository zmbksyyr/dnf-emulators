package dnfbridge

import (
	"bytes"
	"crypto/sha256"
	"net"
	"testing"
	"time"
)

func TestOpenLoginBannerBinding(t *testing.T) {
	var p accountLoginSessions
	now := time.Now()
	if p.openBannerFor("one", "first", now) != nil {
		t.Fatal("a reconnect after restart has no pending banner")
	}
	p.issueOpenBanner("one", "first", now)
	first := p.openBannerFor("one", "first", now)
	if first == nil || p.openBannerFor("two", "first", now) != nil || p.openBannerFor("one", "wrong", now) != nil {
		t.Fatal("launch not bound to validated token and account")
	}
	p.issueOpenBanner("one", "second", now)
	second := p.openBannerFor("one", "second", now)
	if second == nil || first == second || second.ready.Load() || p.openBannerFor("one", "first", now) != nil ||
		p.openBannerFor("one", "second", now.Add(loginTokenTTL)) != nil {
		t.Fatal("replacement or expiration mismatch")
	}
}

type openBannerConn struct {
	net.Conn
	wire bytes.Buffer
}

func (c *openBannerConn) SetWriteDeadline(time.Time) error { return nil }
func (c *openBannerConn) Write(data []byte) (int, error)  { return c.wire.Write(data) }

func TestOpenLoginBannerTownReadiness(t *testing.T) {
	var s Service
	s.packetLogDisabled.Store(true)
	now := time.Now()
	p := &s.accountLogins
	p.issueOpenBanner("one", "first", now)
	newSession := func(conn *openBannerConn) *gameSession {
		session := &gameSession{
			conn:                      conn,
			accountID:                 "one",
			accountFromToken:          true,
			loginPacketSeen:           true,
			loginChannelFlowKey:       sha256.Sum256([]byte("first")),
			openBanner:                p.openBannerFor("one", "first", now),
			selectedCharacterID:       42,
			townSceneReadyCharacterID: 42,
			townPositionSnapshot:      currentTownPositionSnapshot{CharacterID: 42},
		}
		session.channel.ID = 11
		return session
	}
	position := func(session *gameSession) {
		t.Helper()
		if err := s.handleTownSetUserPosition(session, []byte{1, 0, 2, 0, 0, 0, 0}); err != nil {
			t.Fatal(err)
		}
	}
	oldConn, nextConn := &openBannerConn{}, &openBannerConn{}
	old, next := newSession(oldConn), newSession(nextConn)
	old.townSceneReadyCharacterID = 0
	position(old)
	old.townSceneReadyCharacterID = 42
	old.channelExitWireClosed = true
	position(old)
	if oldConn.wire.Len() != 0 || next.openBanner.ready.Load() {
		t.Fatal("unready town or closed channel consumed the banner")
	}
	next.loginRevoked.Store(true)
	position(next)
	next.loginRevoked.Store(false)
	next.loginChannelFlowKey = sha256.Sum256([]byte("other"))
	position(next)
	if nextConn.wire.Len() != 0 || next.openBanner.ready.Load() {
		t.Fatal("revoked or mismatched login consumed the banner")
	}
	next.loginChannelFlowKey = sha256.Sum256([]byte("first"))
	position(next)
	position(next)
	if !next.loginBannerReady() || !next.loginBannerReady() || nextConn.wire.Len() != 0 {
		t.Fatal("town readiness must survive status reads without writing to chat")
	}
	otherConn := &openBannerConn{}
	other := newSession(otherConn)
	position(other)
	if !other.loginBannerReady() || otherConn.wire.Len() != 0 {
		t.Fatal("channel handoff lost town readiness or emitted a chat packet")
	}
	other.loginRevoked.Store(true)
	if other.loginBannerReady() {
		t.Fatal("revoked login still exposes the banner")
	}
	p.issueOpenBanner("one", "new", now)
	if current := p.openBannerFor("one", "new", now); current == nil || current.ready.Load() {
		t.Fatal("a new launch must wait for its own town position")
	}
}
