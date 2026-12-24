package main

import (
	"bytes"
	"context"
	"dfolan/internal/database"
	"dfolan/internal/game/wire"
	"encoding/binary"
	"reflect"
	"testing"
)

func TestRealPartyLeaderNativeSelectionSentinel(t *testing.T) {
	f := newRealPartyFixture(t)
	p := &townParty{id: 42, owner: f.pA, members: []*lanPeer{f.pA, f.pB}}
	f.fleet.parties[f.pA] = p
	f.fleet.membership[f.pA], f.fleet.membership[f.pB] = p, p
	w := f.c.worldState
	if w.ownsRealParty(65535) != p || w.ownsRealParty(42) != p {
		t.Fatal("native captain selection lost the authoritative party")
	}
	if w.ownsRealParty(0) != nil || w.ownsRealParty(43) != nil {
		t.Fatal("accepted an unrelated explicit party ID")
	}
	w.peer = f.pB
	if w.ownsRealParty(65535) != nil || w.ownsRealParty(42) != nil {
		t.Fatal("member gained captain authority")
	}
	w.peer = f.pA
	delete(f.fleet.membership, f.pA)
	if w.ownsRealParty(65535) != nil {
		t.Fatal("stale owner gained captain authority")
	}
}

func TestPlayerInspectUsesNativeNotificationAndRealIdentity(t *testing.T) {
	for _, isolation := range []string{"none", "channel", "private", "departed", "unverified", "synthetic"} {
		t.Run(isolation, func(t *testing.T) {
			w, _ := adventureTestWorld(t)
			ctx := context.Background()
			robots := robotManagementFixture(t)
			seed := robots.manager.records[1].Role
			account, err := w.store.DevelopmentAccount(ctx, "inspected-player")
			if err != nil {
				t.Fatal(err)
			}
			role, err := w.store.CreateCharacter(ctx, database.Character{AccountID: account, Name: "Inspected", Profession: seed.Profession, ConfigVersion: seed.ConfigVersion, Request: []byte{}, State: seed.State}, 100)
			if err != nil {
				t.Fatal(err)
			}
			c, out, _ := newDispatchTestClient()
			h := newLanHub()
			self := &lanPeer{roleID: w.role.ID, actorID: w.role.WireID, info: []byte{0, 1, 0, 1, 10}}
			peer := &lanPeer{roleID: role.ID, actorID: 9, info: []byte{0, 1, 0, 3, 86}}
			h.add(self)
			h.add(peer)
			h.publish(self, 1, 38, 0, 500, 200, false)
			h.publish(peer, 1, 38, 0, 600, 200, false)
			w.hub, w.peer = h, self
			c.hub, c.worldState, c.characters, c.selectedCharacterID = h, w, robots.manager.characters, w.role.ID
			q := &clientRequest{frame: wire.Frame{Type: 1, ID: 8}, plaintext: []byte{9, 0, 3, 0, 0, 0, 0, 0}, verified: true}
			switch isolation {
			case "channel":
				peer.channel = 2
			case "private":
				peer.private = true
			case "departed":
				delete(h.peers, peer)
			case "unverified":
				q.verified = false
			case "synthetic":
				peer.robot = true
			}
			c.dispatchOtherUserInfo(q)
			if isolation != "none" {
				if out.Len() != 0 {
					t.Fatal("out-of-scope player information disclosed")
				}
				return
			}
			frames := walkServerFrames(t, out.Bytes())
			if len(frames) != 1 || frames[0].id != 2 || frames[0].kind != 0 {
				t.Fatal("wrong notification for CMD8 mode3")
			}
			body := frames[0].payload
			if len(body) < 279 || body[0] != 3 || !bytes.Equal(body[3:5], []byte{3, 86}) || binary.LittleEndian.Uint16(body[277:]) != 9 {
				t.Fatal("lost introduced player identity")
			}
			after, err := w.store.AdminCharacter(ctx, role.ID)
			if err != nil || !bytes.Equal(after.State, role.State) {
				t.Fatal("inspection changed player storage", err)
			}
		})
	}
}

func TestOtherAdventureReadsTargetWithoutCreatingOrMutating(t *testing.T) {
	w, _ := adventureTestWorld(t)
	ctx := context.Background()
	account, err := w.store.DevelopmentAccount(ctx, "public-adventure-target")
	if err != nil {
		t.Fatal(err)
	}
	role, err := w.store.CreateCharacter(ctx, database.Character{AccountID: account, Name: "Target", Profession: 0, ConfigVersion: w.role.ConfigVersion, Request: []byte{}, State: w.role.State}, 100)
	if err != nil {
		t.Fatal(err)
	}
	h := newLanHub()
	self := &lanPeer{roleID: w.role.ID, actorID: w.role.WireID, info: []byte{0, 1, 0, 1, 10}}
	peer := &lanPeer{roleID: role.ID, actorID: 9, info: []byte{0, 1, 0, 3, 86}}
	h.add(self)
	h.add(peer)
	h.publish(self, 1, 38, 0, 500, 200, false)
	h.publish(peer, 1, 38, 0, 600, 200, false)
	w.hub, w.peer = h, self
	request := []byte{9, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0}
	if _, err = w.handleAdventure(ctx, w.role.ID, request); err == nil {
		t.Fatal("inspection silently created missing profile")
	}
	if _, err = w.store.ReadAdventure(ctx, account, role.ID); err == nil {
		t.Fatal("inspection created target profile")
	}
	before, err := w.store.LoadAdventure(ctx, account, role.ID, "TargetGroup")
	if err != nil {
		t.Fatal(err)
	}
	for _, kind := range []byte{0, 2} {
		request[2] = kind
		body, err := w.handleAdventure(ctx, w.role.ID, request)
		if err != nil {
			t.Fatal(err)
		}
		if len(body) < 12 || body[0] != 1 || body[1] != kind || body[5] != 3 || binary.LittleEndian.Uint32(body[6:]) != 86 || binary.LittleEndian.Uint16(body[10:]) != 9 {
			t.Fatal("wrong target adventure identity")
		}
	}
	after, err := w.store.ReadAdventure(ctx, account, role.ID)
	if err != nil || !reflect.DeepEqual(after, before) {
		t.Fatal("inspection changed target adventure", err)
	}
	request[2] = 1
	if _, err = w.handleAdventure(ctx, w.role.ID, request); err == nil {
		t.Fatal("unverified public kind accepted")
	}
	request[2] = 0
	peer.private = true
	if _, err = w.handleAdventure(ctx, w.role.ID, request); err == nil {
		t.Fatal("private target disclosed")
	}
}
