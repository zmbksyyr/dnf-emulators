package main

import (
	"errors"
	"fmt"
	"net/http"
	"net/http/httptest"
	"testing"
)

// Isolated regression cases; running these requires the user's test approval.
func TestRemoteUnauthorizedBoundary(t *testing.T) {
	for _, tc := range []struct {
		name       string
		path       string
		meStatus   int
		wantLogin  bool
		wantBridge bool
		wantProbe  int
	}{
		{"bridge token rejected", "/gm/api/desktop/call", 200, true, true, 1},
		{"login expired", "/gm/api/desktop/call", 401, false, false, 1},
		{"session probe unavailable", "/gm/api/desktop/call", 503, true, false, 1},
		{"direct login expired", "/api/gm/character/level", 200, false, false, 0},
	} {
		t.Run(tc.name, func(t *testing.T) {
			writes, probes := 0, 0
			srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
				if r.URL.Path == "/api/account/me" {
					probes++
					if r.Method != http.MethodGet {
						t.Error("session check must be read-only")
					}
					w.Header().Set("Content-Type", "application/json")
					w.WriteHeader(tc.meStatus)
					fmt.Fprint(w, `{"ok":true}`)
					return
				}
				writes++
				http.Error(w, "unauthorized", http.StatusUnauthorized)
			}))
			defer srv.Close()
			client := newRemoteClient()
			client.base, client.loggedIn = srv.URL, true
			var out map[string]any
			err := client.call(http.MethodPost, tc.path, map[string]any{}, &out)
			if err == nil {
				t.Fatal("rejected operation must fail")
			}
			if errors.Is(err, errBridgeUnauthorized) != tc.wantBridge || client.loggedInOK() != tc.wantLogin {
				t.Fatalf("error=%v loggedIn=%v", err, client.loggedInOK())
			}
			if writes != 1 || probes != tc.wantProbe {
				t.Fatalf("must not retry writes: writes=%d probes=%d", writes, probes)
			}
		})
	}
}
