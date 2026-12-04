package main

import (
	"testing"

	"dnf100remote/internal/gateway"
)

func TestAuthenticatedChannelRequiresOrdinaryAccountsAndLocalLookup(t *testing.T) {
	for _, test := range []struct {
		name          string
		sessionListen string
		gamePilot     string
		pilotOnly     bool
		certOnly      bool
		wantError     bool
	}{
		{name: "IPv4 lookup", sessionListen: "127.0.0.1:18448"},
		{name: "IPv6 lookup", sessionListen: "[::1]:18448"},
		{name: "missing lookup", wantError: true},
		{name: "public lookup", sessionListen: "0.0.0.0:18448", wantError: true},
		{name: "ephemeral lookup port", sessionListen: "127.0.0.1:0", wantError: true},
		{name: "pilot allowlist", sessionListen: "127.0.0.1:18448", gamePilot: "100001", wantError: true},
		{name: "pilot only", sessionListen: "127.0.0.1:18448", pilotOnly: true, wantError: true},
		{name: "certificate only", sessionListen: "127.0.0.1:18448", certOnly: true, wantError: true},
	} {
		t.Run(test.name, func(t *testing.T) {
			for _, raidRecruitment := range []bool{false, true} {
				mids, err := validateSessionRouting(gateway.AuthenticatedChannelPort, test.gamePilot,
					test.pilotOnly, test.sessionListen, test.certOnly, raidRecruitment)
				if (err != nil) != test.wantError || mids != nil {
					t.Fatalf("validateSessionRouting with raid recruitment %v returned %v, %v", raidRecruitment, mids, err)
				}
			}
		})
	}
}

func TestExistingSessionRoutingConfiguration(t *testing.T) {
	for _, port := range []int{0, 10011, 27122} {
		if mids, err := validateSessionRouting(port, "", false, "", false, false); err != nil || mids != nil {
			t.Fatalf("ordinary route %d returned %v, %v", port, mids, err)
		}
		if _, err := validateSessionRouting(port, "", false, "127.0.0.1:18448", false, true); err == nil {
			t.Fatalf("route %d accepted ordinary raid recruitment", port)
		}
	}
	mids, err := validateSessionRouting(27122, "100001,100002", true, "127.0.0.1:18447", false, false)
	if err != nil || len(mids) != 2 {
		t.Fatalf("pilot route returned %v, %v", mids, err)
	}
	if _, err := validateSessionRouting(10011, "100001", false, "", false, false); err == nil {
		t.Fatal("legacy route accepted the pilot allowlist")
	}
}
