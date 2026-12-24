package clientlogin

import (
	"context"
	"encoding/json"
	"testing"
)

func TestWardrobeRejectsAdminMethodsBeforeStartingResources(t *testing.T) {
	s := &Service{lastLogin: &LoginResult{AccountID: 1}}
	for _, method := range []string{"manage", "character.edit", "difficulty.apply", "appearance.profile"} {
		raw, _ := json.Marshal(map[string]any{"method": method})
		if _, err := s.WardrobeLocal(context.Background(), raw, nil); err == nil {
			t.Fatalf("accepted %s", method)
		}
	}
	for _, action := range []string{"../admin/wardrobe/config", "/gm/api/desktop/call", "logout"} {
		raw, _ := json.Marshal(map[string]any{"action": action})
		if _, err := s.WardrobeCloud(context.Background(), raw); err == nil {
			t.Fatalf("accepted cloud %s", action)
		}
	}
}
func TestWardrobeTokenNeverAppearsInSnapshotOrJSON(t *testing.T) {
	s := &Service{lastLogin: &LoginResult{AccountID: 1, WardrobeToken: "secret"}}
	_, snapshot := s.Snapshot()
	if snapshot.WardrobeToken != "" {
		t.Fatal("token exposed in snapshot")
	}
	raw, err := json.Marshal(s.lastLogin)
	if err != nil {
		t.Fatal(err)
	}
	var fields map[string]any
	if err = json.Unmarshal(raw, &fields); err != nil {
		t.Fatal(err)
	}
	if _, ok := fields["WardrobeToken"]; ok {
		t.Fatal("token exposed in JSON")
	}
	s.Logout()
	if s.lastLogin != nil {
		t.Fatal("logout retained session")
	}
}
