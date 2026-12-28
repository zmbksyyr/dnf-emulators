package main

import (
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
)

// No storage is configured: rejection must happen before dispatch reaches it.
func TestDesktopRejectsUntrustedCalls(t *testing.T) {
	s := &server{token: "desktop-test-token"}
	for _, tc := range []struct {
		name, token, lock, body string
		status                  int
	}{
		{"no token", "", "", `{"method":"manage"}`, 401},
		{"wrong token", "wrong", "", `{"method":"manage"}`, 401},
		{"self service", "desktop-test-token", "42", `{"method":"manage"}`, 403},
		{"malformed lock", "desktop-test-token", "invalid", `{"method":"overview"}`, 403},
		{"local patch forbidden", "desktop-test-token", "", `{"method":"patch.liveStart"}`, 400},
		{"local rules forbidden", "desktop-test-token", "", `{"method":"rules.import"}`, 400},
		{"forged appearance", "desktop-test-token", "", `{"method":"appearance.profile","profile":{"Job":"swordman"}}`, 400},
		{"unknown fields", "desktop-test-token", "", `{"method":"overview","path":"arbitrary"}`, 400},
		{"trailing body", "desktop-test-token", "", `{"method":"overview"} {}`, 400},
	} {
		t.Run(tc.name, func(t *testing.T) {
			r := httptest.NewRequest(http.MethodPost, "/api/desktop/call", strings.NewReader(tc.body))
			r.Header.Set("X-GM-Token", tc.token)
			r.Header.Set("X-GM-Account-Lock", tc.lock)
			w := httptest.NewRecorder()
			s.auth(s.desktopCall)(w, r)
			if w.Code != tc.status {
				t.Fatalf("status=%d want=%d body=%s", w.Code, tc.status, w.Body.String())
			}
		})
	}
}
func TestResourcePipeRejectsArchiveWrites(t *testing.T) {
	s := &server{resourcesOnly: true}
	for _, method := range []string{"manage", "character.edit", "grant", "equipment.send", "equipment.send.batch", "overview", "characters", "character", "appearance.profile"} {
		if _, err := s.bridgeCall(bridgeRequest{Method: method}); err == nil {
			t.Errorf("resource pipe accepted %s", method)
		}
	}
}
