package main

import (
	"dfolauncher/gm/internal/servercompat/catalog"
	"encoding/json"
	"net/url"
	"testing"
)

func desktopAppearanceFixture() *server {
	return &server{resourcesOnly: true, index: &ItemIndex{}, avatarMap: &avatarMapFile{}, paths: paths{
		resources: &gmResourceCatalogs{professions: catalog.Characters{Professions: map[byte]catalog.Profession{
			0:  {ID: 0, Job: "[swordman]", Path: "character/swordman/swordman.chr", DefaultAppearance: []int32{100}},
			11: {ID: 11, Job: "[at swordman]", Path: "character/swordman/atswordman.chr", DefaultAppearance: []int32{200}},
		}}},
	}}
}

// No database or resource archive is opened: browsing must not require pixel decoding.
// Execution remains deferred at the user's request.
func TestDesktopAvatarCatalogDoesNotDecodeOutfits(t *testing.T) {
	s := desktopAppearanceFixture()
	s.index.items = []ItemEntry{{ID: 700001, Kind: "avatar", Name: "local outfit", Path: "equipment/character/swordman/avatar/hair/sample.equ"}}
	s.index.byID = map[uint32]int{700001: 0}
	s.avatarMap.Items = map[string]avatarMapEntry{"700001": {Job: "swordman", Family: "avatar", Part: "hair"}}
	result, err := s.bridgeCall(bridgeRequest{Method: "items", Query: url.Values{
		"category": {"avatar"}, "preview_profession": {"0"}, "preview_grow_type": {"3"},
	}})
	if err != nil {
		t.Fatal(err)
	}
	if result.(map[string]any)["total"] != 1 || s.icons != nil || s.anims != nil {
		t.Fatal("catalog failed to return its item without outfit decoding")
	}
}

func TestDesktopAppearanceUsesLocalProfessionDefinitions(t *testing.T) {
	s := desktopAppearanceFixture()
	for _, tc := range []struct {
		body, family string
		grow         int
		firstDefault int32
	}{
		{`{"profession":0,"grow_type":3}`, "avatar", 3, 100},
		{`{"profession":11,"grow_type":5}`, "at_avatar", 5, 200},
		{`{"profession":0,"grow_type":3,"job":"at swordman"}`, "at_avatar", 0, 200},
	} {
		p, err := s.localAppearanceProfile(bridgeRequest{Method: "appearance.preview", Body: json.RawMessage(tc.body), Profile: &appearanceProfile{Job: "forged", Defaults: []int32{999}}})
		if err != nil {
			t.Fatal(err)
		}
		if p.Job != "swordman" || p.Family != tc.family || p.GrowType != tc.grow || len(p.Defaults) == 0 || p.Defaults[0] != tc.firstDefault {
			t.Fatalf("unexpected local profile: %+v", p)
		}
	}
	for _, body := range []string{`{}`, `{"profession":256}`, `{"profession":0,"grow_type":-1}`, `{"job":"missing"}`} {
		if _, err := s.localAppearanceProfile(bridgeRequest{Method: "appearance.preview", Body: json.RawMessage(body)}); err == nil {
			t.Fatalf("accepted invalid hints %s", body)
		}
	}
}
