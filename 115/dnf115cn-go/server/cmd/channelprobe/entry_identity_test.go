package main

import (
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/binary"
	"encoding/json"
	"os"
	"testing"
)

func loadIdentityFixture(t *testing.T) (characters.Role, characters.InitialState, catalog.Starter, catalog.Hotbar) {
	t.Helper()
	var fixture struct {
		Starter catalog.Starter
		State   characters.InitialState
		Role    characters.Role
		Hotbar  catalog.Hotbar
	}
	raw, err := os.ReadFile("testdata/birth-v21/source.json")
	if err != nil {
		t.Fatal(err)
	}
	if err = json.Unmarshal(raw, &fixture); err != nil {
		t.Fatal(err)
	}
	fixture.Role.Growth = fixture.State.Preset
	return fixture.Role, fixture.State, fixture.Starter, fixture.Hotbar
}

func namespaceBodyOf(t *testing.T, plan []entryPacket) []byte {
	t.Helper()
	if len(plan) == 0 || plan[0].ID != 2435 || plan[0].Name != "namespace_identity" || plan[0].Kind != 0 {
		t.Fatalf("namespace identity prefix malformed: %+v", plan)
	}
	if len(plan[0].Body) != 16 {
		t.Fatalf("namespace identity body length=%d want 16", len(plan[0].Body))
	}
	return plan[0].Body
}

// NOTI2435 overwrites the client's current server/channel globals, so its
// leading u32 values must follow the connection identity (CHANNELINFO and the
// actor namespace use the same pair). The fourth u32 carries the channel row's
// declared type (CN 56.5.15.0 channelIdentity writes ch.Type at offset 12).
func TestPrepareEntryForUsesConnectionIdentity(t *testing.T) {
	role, state, starter, hotbar := loadIdentityFixture(t)
	for _, tc := range []struct{ server, channel, channelType uint32 }{{1, 10, 22}, {1, 11, 76}, {10, 38, 3}} {
		plan, err := prepareEntryFor(tc.server, tc.channel, tc.channelType, role, state, starter, hotbar)
		if err != nil {
			t.Fatalf("identity %d/%d type %d: %v", tc.server, tc.channel, tc.channelType, err)
		}
		body := namespaceBodyOf(t, plan)
		for i, want := range []uint32{tc.server, tc.channel, 0, tc.channelType} {
			if got := binary.LittleEndian.Uint32(body[i*4:]); got != want {
				t.Fatalf("identity %d/%d type %d: namespace u32[%d]=%d want %d", tc.server, tc.channel, tc.channelType, i, got, want)
			}
		}
	}
}

func TestPrepareEntryDefaultIdentityUnchanged(t *testing.T) {
	role, state, starter, hotbar := loadIdentityFixture(t)
	plan, err := prepareEntry(role, state, starter, hotbar)
	if err != nil {
		t.Fatal(err)
	}
	body := namespaceBodyOf(t, plan)
	for i, want := range []uint32{1, 10, 0, 0} {
		if got := binary.LittleEndian.Uint32(body[i*4:]); got != want {
			t.Fatalf("default namespace u32[%d]=%d want %d", i, got, want)
		}
	}
}
