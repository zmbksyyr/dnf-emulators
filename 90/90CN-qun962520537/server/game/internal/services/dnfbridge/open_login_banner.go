package dnfbridge

import (
	"crypto/sha256"
	"sync/atomic"
	"time"
)

// One immutable launch identity shared across channel handoffs, separate from
// character selection and assistant tickets. The table shares accountLogins.mu.
type openLoginBanner struct {
	flow    [32]byte
	expires time.Time
	ready   atomic.Bool
}

func (p *accountLoginSessions) issueOpenBanner(account, token string, now time.Time) {
	if p.openBanners == nil {
		p.openBanners = make(map[string]*openLoginBanner)
	}
	for id, item := range p.openBanners {
		if !now.Before(item.expires) {
			delete(p.openBanners, id)
		}
	}
	p.openBanners[account] = &openLoginBanner{flow: sha256.Sum256([]byte(token)), expires: now.Add(loginTokenTTL)}
}

func (p *accountLoginSessions) openBannerFor(account, token string, now time.Time) *openLoginBanner {
	item := p.openBanners[account]
	if item == nil || !now.Before(item.expires) || item.flow != sha256.Sum256([]byte(token)) {
		return nil
	}
	return item
}

// The client draws the banner on its own game window. Mode 11 of NOTI118
// is a chat message in this client and must never be used for this notice.
func (session *gameSession) loginBannerBound() bool {
	b := session.openBanner
	return b != nil && !session.loginRevoked.Load() && session.accountFromToken &&
		session.selectedCharacterID != 0 && b.flow == session.loginChannelFlowKey
}

func (session *gameSession) markLoginBannerReady() {
	if !session.loginBannerBound() || session.openBanner.ready.Load() {
		return
	}
	session.wireMu.Lock()
	defer session.wireMu.Unlock()
	if !session.channelExitWireClosed && session.channelSceneBatch == nil &&
		session.nativeResultDelivery == nil && !session.loginRevoked.Load() {
		session.openBanner.ready.Store(true)
	}
}

// Polling must be idempotent. The first successful response can be lost, or
// the assistant may ask before the launcher. The client consumes it once per PID.
func (session *gameSession) loginBannerReady() bool {
	return session.loginBannerBound() && session.openBanner.ready.Load()
}
