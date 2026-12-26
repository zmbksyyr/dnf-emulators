package cnlogin56515

import (
	"errors"
	"testing"
)

// runProviderSequence drives the three official login steps with the given
// CMD1 provider byte and returns the error of the third step plus its summary.
func runProviderSequence(t *testing.T, provider byte) (error, StepSummary, *OfficialSession) {
	t.Helper()
	keys := testSessionKeys(t)
	s, err := NewOfficialSession(keys, 22)
	if err != nil {
		t.Fatal(err)
	}
	steps := []struct {
		id    uint16
		plain []byte
	}{
		{2496, buildGate2496Plain(capturedToken)},
		{1554, buildGate1554Plain("local-dev-account", 0, 64, 11)},
		{1, buildLogin1PlainWithProvider("local-dev-account", provider)},
	}
	var summary StepSummary
	for i, req := range steps {
		reply, sum, err := s.Process(sealTestClient(t, keys, req.id, req.plain))
		if i < 2 {
			if err != nil {
				t.Fatalf("gate step %d id=%d: %v", i, req.id, err)
			}
			if len(reply) == 0 {
				t.Fatalf("gate step %d produced no reply", i)
			}
			continue
		}
		return err, sum, s
	}
	t.Fatal("unreachable")
	return nil, summary, s
}

// The official 56.5.15.0 client sends provider=254 on first login and
// provider=255 when it reconnects after choosing another channel. Both must be
// accepted; every other CMD1 field is still checked strictly.
func TestOfficialSessionAcceptsProvider254And255(t *testing.T) {
	for _, provider := range []byte{ExpectedProvider, ReconnectProvider} {
		err, sum, s := runProviderSequence(t, provider)
		if err != nil {
			t.Fatalf("provider %d rejected: %v", provider, err)
		}
		if sum.Provider != provider {
			t.Fatalf("summary provider=%d want %d", sum.Provider, provider)
		}
		if sum.LoginFlag != 0 || sum.ContextCode != DevelopmentServerCode || sum.FinalFlag != 0 {
			t.Fatalf("provider %d summary=%+v", provider, sum)
		}
		if sum.VersionWords != [2]uint32{OfficialVersionMajor, OfficialVersionMinor} {
			t.Fatalf("provider %d version=%v", provider, sum.VersionWords)
		}
		if s.State() != "login-reply-sent" {
			t.Fatalf("provider %d state=%s", provider, s.State())
		}
	}
}

func TestOfficialSessionRejectsOtherProviders(t *testing.T) {
	for _, provider := range []byte{0, 1, 253} {
		err, _, s := runProviderSequence(t, provider)
		if err == nil {
			t.Fatalf("provider %d unexpectedly accepted", provider)
		}
		if !errors.Is(err, ErrPolicy) {
			t.Fatalf("provider %d error=%v want ErrPolicy", provider, err)
		}
		if s.State() == "login-reply-sent" {
			t.Fatalf("provider %d reached login-reply-sent", provider)
		}
	}
}

// The CN 56.5.15.0 reference edge writes the selected channel row's declared
// type into login reply payload[3] (channelLoginResponse: p[3] = channelType).
// Ordinary towns are 22, PvP is 8, raid/legion rows carry their own types
// (for example ozma raid row type 76). Every nonzero byte must be accepted and
// echoed; only type 8 sets the PvP discriminator at payload[4].
func TestOfficialSessionCarriesRowChannelType(t *testing.T) {
	for _, channelType := range []byte{8, 22, 45, 76, 111, 119, 121} {
		keys := testSessionKeys(t)
		s, err := NewOfficialSession(keys, channelType)
		if err != nil {
			t.Fatalf("channel type %d rejected: %v", channelType, err)
		}
		steps := []struct {
			id    uint16
			plain []byte
		}{
			{2496, buildGate2496Plain(capturedToken)},
			{1554, buildGate1554Plain("local-dev-account", 0, 64, 11)},
			{1, buildLogin1Plain("local-dev-account")},
		}
		for _, req := range steps {
			reply, _, err := s.Process(sealTestClient(t, keys, req.id, req.plain))
			if err != nil {
				t.Fatalf("type %d step %d: %v", channelType, req.id, err)
			}
			if req.id != 1 {
				continue
			}
			_, plain := decryptServerReply(t, keys, reply)
			if len(plain) != 4096 || plain[0] != 1 || plain[3] != channelType {
				t.Fatalf("type %d login reply head=%x", channelType, plain[:8])
			}
			wantPvP := byte(0)
			if channelType == 8 {
				wantPvP = 1
			}
			if plain[4] != wantPvP {
				t.Fatalf("type %d pvp discriminator=%d want %d", channelType, plain[4], wantPvP)
			}
		}
	}
	if _, err := NewOfficialSession(testSessionKeys(t), 0); err == nil {
		t.Fatal("channel type 0 accepted")
	}
}
