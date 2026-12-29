package main

import (
	"crypto/rand"
	"fmt"
	"io"
	"math"
	"time"

	"dnflocal/internal/channel"
	"dnflocal/internal/gamewire"
)

// channelInfo565Delivery describes one NOTI1 CHANNELINFO payload sent after the
// 56.5 login handshake, before character selection/entry packets.
type channelInfo565Delivery struct {
	Body       []byte
	Seed       uint32
	ServerTime uint32
}

// channelInfo565Session tracks the per-connection 56.5 CHANNELINFO delivery.
// The 56.5 handler at RVA 0x50dc7d0 installs the 334-byte 14-slot session keys
// from field3, sets the server/channel/type globals from fields7/8/9, and
// activates that channel. The keys must be the exact bootstrap keys used for
// every encrypted game frame on this connection.
type channelInfo565Session struct {
	cfg    channel.Config
	keys   []byte
	sent   bool
	now    func() time.Time
	random io.Reader
}

func newChannelInfo565Session(cfg channel.Config, keys []byte) *channelInfo565Session {
	return &channelInfo565Session{
		cfg:    cfg,
		keys:   append([]byte(nil), keys...),
		now:    time.Now,
		random: rand.Reader,
	}
}

// SendOnce sends NOTI1 CHANNELINFO at most once for this connection. It returns
// alreadySent=true without invoking send on repeated calls. It deliberately
// leaves field12/30001 STUN lists empty (client defaults to 0.0.0.0), zero
// ports omitted, and field30005 absent (default-off network flag) pending 56.5
// live verification.
func (s *channelInfo565Session) SendOnce(send func(kind byte, id uint16, payload []byte) error) (channelInfo565Delivery, bool, error) {
	if s == nil {
		return channelInfo565Delivery{}, false, fmt.Errorf("channelinfo565 session is nil")
	}
	if s.sent {
		return channelInfo565Delivery{}, true, nil
	}
	if send == nil {
		return channelInfo565Delivery{}, false, fmt.Errorf("channelinfo565 send callback is nil")
	}
	if len(s.keys) < gamewire.ChannelInfoSessionKeyBytes {
		return channelInfo565Delivery{}, false, fmt.Errorf("channelinfo565 session keys: got %d bytes, want at least %d", len(s.keys), gamewire.ChannelInfoSessionKeyBytes)
	}
	nowFn := s.now
	if nowFn == nil {
		nowFn = time.Now
	}
	unix := nowFn().Unix()
	if unix <= 0 || unix > math.MaxUint32 {
		return channelInfo565Delivery{}, false, fmt.Errorf("channelinfo565 time %d outside u32 range", unix)
	}
	r := s.random
	if r == nil {
		r = rand.Reader
	}
	var raw [4]byte
	if _, err := io.ReadFull(r, raw[:]); err != nil {
		return channelInfo565Delivery{}, false, fmt.Errorf("channelinfo565 seed: %w", err)
	}
	seed := uint32(raw[0])<<24 | uint32(raw[1])<<16 | uint32(raw[2])<<8 | uint32(raw[3])
	body, err := gamewire.ChannelInfo565(gamewire.ChannelInfo565Input{
		SessionKeys: s.keys[:gamewire.ChannelInfoSessionKeyBytes],
		ServerTime:  uint32(unix),
		RandomSeed:  seed,
		ServerID:    s.cfg.ServerID,
		ChannelID:   s.cfg.ChannelID,
		ServerType:  s.cfg.SourceType,
		TimeSync:    uint64(unix),
	})
	if err != nil {
		return channelInfo565Delivery{}, false, err
	}
	if err := send(0, 1, body); err != nil {
		return channelInfo565Delivery{}, false, err
	}
	s.sent = true
	return channelInfo565Delivery{Body: body, Seed: seed, ServerTime: uint32(unix)}, false, nil
}
