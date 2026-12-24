package clientlogin

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"testing"
)

// Exercise both public endpoints, including restoration of the original policy.
func TestReleaseCheckPolicy(t *testing.T) {
	for _, tc := range []struct {
		name    string
		policy  map[string]any
		skipped bool
		force   bool
	}{
		{"skip", map[string]any{"check_skipped": true, "force": false}, true, false},
		{"skip_overrides_force", map[string]any{"check_skipped": true, "force": true}, true, false},
		{"restored_strict", map[string]any{"check_skipped": false, "force": true}, false, true},
		{"restored_optional", map[string]any{"check_skipped": false, "force": false}, false, false},
		{"legacy", map[string]any{}, false, true},
	} {
		t.Run(tc.name, func(t *testing.T) {
			srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
				if r.URL.Path != "/api/launcher/pvf/check" && r.URL.Path != "/api/launcher/self-update" {
					t.Errorf("unexpected path: %s", r.URL.Path)
				}
				w.Header().Set("Content-Type", "application/json")
				if err := json.NewEncoder(w).Encode(tc.policy); err != nil {
					t.Error(err)
				}
			}))
			defer srv.Close()
			api, err := NewAPIClient(srv.URL)
			if err != nil {
				t.Fatal(err)
			}
			for _, fetch := range []func(context.Context) (*ReleaseInfo, error){api.PVFCheck, api.SelfUpdateCheck} {
				rel, err := fetch(context.Background())
				if err != nil {
					t.Fatal(err)
				}
				if rel.CheckSkipped != tc.skipped || rel.Force != tc.force {
					t.Fatalf("skipped=%v force=%v; want skipped=%v force=%v", rel.CheckSkipped, rel.Force, tc.skipped, tc.force)
				}
			}
		})
	}
}
