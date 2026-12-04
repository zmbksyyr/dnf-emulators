package gateway

import (
	"bytes"
	"crypto/tls"
	"dnf100remote/internal/accounts"
	"encoding/json"
	"io"
	"net/http"
	"net/http/httptest"
	"path/filepath"
	"testing"
	"testing/synctest"
	"time"
)

func TestActiveRaidAcrossLauncherExpiry(t *testing.T) {
	synctest.Test(t, func(t *testing.T) {
		api := New(nil)
		expires := time.Now().UTC().Add(2 * time.Hour)
		for _, token := range []string{"playing", "idle", "public", "revoked", "other-route"} {
			api.sessions[token] = session{Mid: 100003, ExpiresAt: expires,
				GameChannelPort: AuthenticatedChannelPort, AuthenticatedRaidRecruitment: token != "other-route"}
		}
		request := func(token, method string, game bool, status int) session {
			t.Helper()
			r := httptest.NewRequest(method, "https://127.0.0.1/launcher/v1/session", nil)
			r.Header.Set("Authorization", "Bearer "+token)
			w := httptest.NewRecorder()
			if game {
				api.SessionLookup(w, r)
			} else {
				api.ServeHTTP(w, r)
			}
			if w.Code != status {
				t.Fatalf("%s %s game=%v: got %d, want %d", token, method, game, w.Code, status)
			}
			var value session
			if status == http.StatusOK {
				if err := json.Unmarshal(w.Body.Bytes(), &value); err != nil || value.Mid != 100003 {
					t.Fatal("wrong session identity", err)
				}
			}
			return value
		}
		time.Sleep(2*time.Hour - time.Second)
		for _, token := range []string{"playing", "revoked"} {
			if got := request(token, http.MethodGet, true, 200); !got.ExpiresAt.Equal(time.Now().Add(activeGameSessionGrace)) {
				t.Fatal("active raid did not gain its reconnect window")
			}
		}
		if !request("public", http.MethodGet, false, 200).ExpiresAt.Equal(expires) ||
			!request("other-route", http.MethodGet, true, 200).ExpiresAt.Equal(expires) {
			t.Fatal("unrelated lookups renewed the game session")
		}
		request("revoked", http.MethodDelete, false, 204)
		time.Sleep(2 * time.Second)
		for _, token := range []string{"revoked", "idle", "public", "other-route"} {
			request(token, http.MethodGet, true, 401)
		}
		for range 15 {
			time.Sleep(activeGameSessionGrace - time.Minute)
			request("playing", http.MethodGet, true, 200)
		}
		// The offline interval includes the native raid's five-minute rejoin period.
		time.Sleep(5 * time.Minute)
		request("playing", http.MethodGet, false, 200)
		time.Sleep(activeGameSessionGrace - 5*time.Minute)
		request("playing", http.MethodGet, true, 401)
	})
}

func TestAccountSessionLifecycle(t *testing.T) {
	s, e := accounts.Open(filepath.Join(t.TempDir(), "accounts.json"))
	if e != nil {
		t.Fatal(e)
	}
	api := New(s)
	api.GameChannelPort = 27122
	server := httptest.NewTLSServer(api)
	defer server.Close()
	client := server.Client()
	request := func(method, path, body, token string) (int, map[string]any) {
		r, _ := http.NewRequest(method, server.URL+path, bytes.NewBufferString(body))
		r.Header.Set("Content-Type", "application/json")
		if token != "" {
			r.Header.Set("Authorization", "Bearer "+token)
		}
		resp, e := client.Do(r)
		if e != nil {
			t.Fatal(e)
		}
		defer resp.Body.Close()
		b, _ := io.ReadAll(resp.Body)
		var v map[string]any
		if len(b) > 0 {
			if e = json.Unmarshal(b, &v); e != nil {
				t.Fatal(e)
			}
		}
		return resp.StatusCode, v
	}
	status, meta := request("GET", "/launcher/v1/meta", "", "")
	if status != 200 || meta["gameReady"] != false {
		t.Fatal("unverified game advertised ready")
	}
	body := `{"username":"integration_player","password":"test-password-123"}`
	if status, _ = request("POST", "/launcher/v1/accounts", body, ""); status != 201 {
		t.Fatal(status)
	}
	if status, _ = request("POST", "/launcher/v1/accounts", body, ""); status != 409 {
		t.Fatal(status)
	}
	if status, _ = request("POST", "/launcher/v1/sessions", `{"username":"integration_player","password":"incorrect-password"}`, ""); status != 401 {
		t.Fatal(status)
	}
	status, session := request("POST", "/launcher/v1/sessions", body, "")
	if status != 200 {
		t.Fatal(status)
	}
	token := session["token"].(string)
	if len(token) != 64 {
		t.Fatal("weak token")
	}
	if status, identity := request("GET", "/launcher/v1/session", "", token); status != 200 || identity["mid"] != session["mid"] || identity["gameChannelPort"] != float64(27122) {
		t.Fatal("authenticated game route was not returned with the verified identity")
	}
	_, replacement := request("POST", "/launcher/v1/sessions", body, "")
	if status, _ = request("GET", "/launcher/v1/session", "", token); status != 401 {
		t.Fatal("old session retained")
	}
	token = replacement["token"].(string)
	if status, _ = request("DELETE", "/launcher/v1/session", "", token); status != 204 {
		t.Fatal(status)
	}
	if status, _ = request("GET", "/launcher/v1/session", "", token); status != 401 {
		t.Fatal("logout ineffective")
	}
}

func TestPilotRouteAndReadOnlySessionLookup(t *testing.T) {
	store, err := accounts.Open(filepath.Join(t.TempDir(), "accounts.json"))
	if err != nil {
		t.Fatal(err)
	}
	const password = "local-fixture-password"
	listed, err := store.Register("pilot_listed", password)
	if err != nil {
		t.Fatal(err)
	}
	other, err := store.Register("pilot_other", password)
	if err != nil {
		t.Fatal(err)
	}
	a := New(store)
	a.GameChannelPort = 27122
	a.GamePilotMIDs = map[uint32]struct{}{listed: {}}
	login := func(username string) string {
		t.Helper()
		body := `{"username":"` + username + `","password":"` + password + `"}`
		r := httptest.NewRequest(http.MethodPost, "https://127.0.0.1/launcher/v1/sessions", bytes.NewBufferString(body))
		r.Header.Set("Content-Type", "application/json")
		w := httptest.NewRecorder()
		a.ServeHTTP(w, r)
		var result struct {
			Token           string
			GameChannelPort *int
		}
		if err := json.Unmarshal(w.Body.Bytes(), &result); err != nil || w.Code != 200 ||
			result.Token == "" || result.GameChannelPort != nil {
			t.Fatalf("pilot login response changed for %s", username)
		}
		return result.Token
	}
	listedToken := login("pilot_listed")
	otherToken := login("pilot_other")
	lookup := func(method, path, token string) *httptest.ResponseRecorder {
		r := httptest.NewRequest(method, "https://127.0.0.1"+path, nil)
		r.Header.Set("Authorization", "Bearer "+token)
		w := httptest.NewRecorder()
		a.SessionLookup(w, r)
		return w
	}
	for _, test := range []struct {
		token string
		mid   uint32
		port  int
	}{{listedToken, listed, 27122}, {otherToken, other, 0}} {
		w := lookup(http.MethodGet, "/launcher/v1/session", test.token)
		var result struct {
			Mid             uint32
			GameChannelPort int
		}
		if err := json.Unmarshal(w.Body.Bytes(), &result); err != nil || w.Code != 200 || result.Mid != test.mid || result.GameChannelPort != test.port {
			t.Fatalf("pilot route is incorrect for MID %d", test.mid)
		}
	}
	if lookup(http.MethodDelete, "/launcher/v1/session", listedToken).Code != 404 ||
		lookup(http.MethodGet, "/launcher/v1/session", listedToken).Code != 200 ||
		lookup(http.MethodPost, "/launcher/v1/accounts", listedToken).Code != 404 ||
		lookup(http.MethodGet, "/launcher/v1/session", "invalid").Code != 401 {
		t.Fatal("session-only listener exposed writes or accepted an invalid session")
	}
}

func TestAuthenticatedChannelSessionRoute(t *testing.T) {
	store, err := accounts.Open(filepath.Join(t.TempDir(), "accounts.json"))
	if err != nil {
		t.Fatal(err)
	}
	a := New(store)
	a.GameChannelPort = AuthenticatedChannelPort
	lookup := http.HandlerFunc(a.SessionLookup)
	request := func(t *testing.T, handler http.Handler, method, path, body, token string) (int, map[string]any) {
		t.Helper()
		r := httptest.NewRequest(method, "https://127.0.0.1/launcher/v1/"+path, bytes.NewBufferString(body))
		r.Header.Set("Content-Type", "application/json")
		if token != "" {
			r.Header.Set("Authorization", "Bearer "+token)
		}
		w := httptest.NewRecorder()
		handler.ServeHTTP(w, r)
		var result map[string]any
		if w.Body.Len() > 0 {
			if err := json.Unmarshal(w.Body.Bytes(), &result); err != nil {
				t.Fatal(err)
			}
		}
		return w.Code, result
	}
	if status, result := request(t, a, http.MethodGet, "meta", "", ""); status != 200 ||
		result["authenticatedChannelAvailable"] != true || result["registrationEnabled"] != true ||
		result["authenticatedRaidRecruitmentAvailable"] != nil {
		t.Fatal("authenticated channel capability or ordinary registrations missing")
	}
	credentials := `{"username":"ordinary_user","password":"local-fixture-password"`
	status, registered := request(t, a, http.MethodPost, "accounts", credentials+"}", "")
	if status != 201 {
		t.Fatalf("ordinary registration returned %d", status)
	}
	if status, _ := request(t, a, http.MethodPost, "accounts", credentials+`,"useAuthenticatedChannel":true}`, ""); status != 400 {
		t.Fatalf("registration accepted a login-only option, status %d", status)
	}
	if status, _ := request(t, a, http.MethodPost, "accounts", credentials+`,"useAuthenticatedRaidRecruitment":false}`, ""); status != 400 {
		t.Fatalf("registration accepted a raid choice, status %d", status)
	}
	const channelOn = `,"useAuthenticatedChannel":true`
	const raidOn = `,"useAuthenticatedRaidRecruitment":true`
	const raidOff = `,"useAuthenticatedRaidRecruitment":false`
	if status, _ := request(t, a, http.MethodPost, "sessions", credentials+channelOn+raidOn+"}", ""); status != 400 {
		t.Fatalf("disabled raid recruitment accepted opt-in, status %d", status)
	}
	a.AuthenticatedRaidRecruitment = true
	if status, result := request(t, a, http.MethodGet, "meta", "", ""); status != 200 ||
		result["authenticatedChannelAvailable"] != true || result["authenticatedRaidRecruitmentAvailable"] != true {
		t.Fatal("ordinary authenticated raid recruitment capability missing")
	}
	for _, option := range []string{`,"useAuthenticatedChannel":"true"`, `,"useAuthenticatedChannel":null`, `,"useAuthenticatedChannel":1`} {
		if status, _ := request(t, a, http.MethodPost, "sessions", credentials+option+"}", ""); status != 400 {
			t.Fatalf("session creation accepted a non-Boolean option %s, status %d", option, status)
		}
	}
	for _, option := range []string{
		raidOn,
		`,"useAuthenticatedChannel":false` + raidOn,
		channelOn + `,"useAuthenticatedRaidRecruitment":"true"`,
		channelOn + `,"useAuthenticatedRaidRecruitment":null`,
		channelOn + `,"useAuthenticatedRaidRecruitment":1`,
	} {
		if status, _ := request(t, a, http.MethodPost, "sessions", credentials+option+"}", ""); status != 400 {
			t.Fatalf("session creation accepted invalid raid choice %s, status %d", option, status)
		}
	}
	wrong := `{"username":"ordinary_user","password":"wrong-fixture-password"` + channelOn + raidOn + "}"
	if status, _ := request(t, a, http.MethodPost, "sessions", wrong, ""); status != 401 {
		t.Fatalf("authenticated channel login accepted an incorrect password, status %d", status)
	}

	token := ""
	for _, test := range []struct {
		name, option string
		wantRoute    any
		wantRaid     bool
	}{
		{name: "legacy"},
		{name: "channel only", option: channelOn, wantRoute: float64(AuthenticatedChannelPort)},
		{name: "opt in to raid", option: channelOn + raidOn, wantRoute: float64(AuthenticatedChannelPort), wantRaid: true},
		{name: "opt out of raid", option: channelOn + raidOff, wantRoute: float64(AuthenticatedChannelPort)},
		{name: "raid false without channel", option: raidOff},
		{name: "explicitly disabled", option: `,"useAuthenticatedChannel":false`},
	} {
		t.Run(test.name, func(t *testing.T) {
			status, result := request(t, a, http.MethodPost, "sessions", credentials+test.option+"}", "")
			if status != 200 || result["mid"] != registered["mid"] {
				t.Fatalf("login returned %d or changed the native MID", status)
			}
			checkRoute := func(result map[string]any) {
				t.Helper()
				if route, present := result["gameChannelPort"]; route != test.wantRoute || present != (test.wantRoute != nil) {
					t.Fatalf("game channel route = %v, present = %v, want %v", route, present, test.wantRoute)
				}
				if claimed, present := result["authenticatedRaidRecruitment"]; present != test.wantRaid || present && claimed != true {
					t.Fatalf("raid recruitment = %v, present = %v, want %v", claimed, present, test.wantRaid)
				}
			}
			checkRoute(result)
			if token != "" {
				if status, _ := request(t, lookup, http.MethodGet, "session", "", token); status != 401 {
					t.Fatal("replacement login left the previous session active")
				}
			}
			newToken, ok := result["token"].(string)
			if !ok || len(newToken) != 64 {
				t.Fatal("missing login token")
			}
			token = newToken
			for _, handler := range []http.Handler{a, lookup} {
				status, result = request(t, handler, http.MethodGet, "session?useAuthenticatedChannel=true&useAuthenticatedRaidRecruitment=true", "", token)
				if status != 200 || result["mid"] != registered["mid"] {
					t.Fatalf("session lookup returned %d or wrong MID", status)
				}
				checkRoute(result)
			}
		})
	}
	if status, _ := request(t, a, http.MethodDelete, "session", "", token); status != 204 {
		t.Fatalf("logout returned %d", status)
	}
	if status, _ := request(t, lookup, http.MethodGet, "session", "", token); status != 401 {
		t.Fatal("session lookup accepted a logged-out token")
	}
}

func TestPilotOnlyDisablesRegistrationAndExactMIDLogin(t *testing.T) {
	s, err := accounts.Open(filepath.Join(t.TempDir(), "accounts.json"))
	if err != nil {
		t.Fatal(err)
	}
	const password = "local-fixture-password"
	first, err := s.Register("pilot_first", password)
	if err != nil {
		t.Fatal(err)
	}
	second, err := s.Register("pilot_second", password)
	if err != nil {
		t.Fatal(err)
	}
	allowed := map[uint32]struct{}{first: {}, second: {}}
	if err := s.ValidatePilotMIDs(allowed); err != nil {
		t.Fatal(err)
	}
	if s.ValidatePilotMIDs(map[uint32]struct{}{first: {}}) == nil ||
		s.ValidatePilotMIDs(map[uint32]struct{}{first: {}, second + 1: {}}) == nil {
		t.Fatal("pilot service could start with an account store that differs from its allowlist")
	}
	a := New(s)
	a.PilotOnly = true
	a.GameChannelPort = 27122
	a.GamePilotMIDs = map[uint32]struct{}{first: {}}
	request := func(method, path, user string) *httptest.ResponseRecorder {
		body, _ := json.Marshal(map[string]string{"username": user, "password": password})
		r := httptest.NewRequest(method, "https://127.0.0.1"+path, bytes.NewReader(body))
		r.Header.Set("Content-Type", "application/json")
		w := httptest.NewRecorder()
		a.ServeHTTP(w, r)
		return w
	}
	meta := request(http.MethodGet, "/launcher/v1/meta", "")
	var details struct{ RegistrationEnabled *bool }
	if err := json.Unmarshal(meta.Body.Bytes(), &details); err != nil || meta.Code != 200 ||
		details.RegistrationEnabled == nil || *details.RegistrationEnabled {
		t.Fatal("pilot advertised registration")
	}
	if request(http.MethodPost, "/launcher/v1/accounts", "pilot_new").Code != 403 ||
		request(http.MethodPost, "/launcher/v1/sessions", "pilot_second").Code != 401 ||
		request(http.MethodPost, "/launcher/v1/sessions", "pilot_first").Code != 200 {
		t.Fatal("pilot account restrictions were not enforced")
	}
}

func TestTransportAndInputGuards(t *testing.T) {
	s, _ := accounts.Open(filepath.Join(t.TempDir(), "a.json"))
	a := New(s)
	r := httptest.NewRequest("GET", "http://local/launcher/v1/meta", nil)
	w := httptest.NewRecorder()
	a.ServeHTTP(w, r)
	if w.Code != 400 {
		t.Fatal("plaintext accepted")
	}
	r = httptest.NewRequest("GET", "https://local/launcher/v1/meta", nil)
	r.TLS = &tls.ConnectionState{}
	r.Header.Set("Origin", "https://untrusted.example")
	w = httptest.NewRecorder()
	a.ServeHTTP(w, r)
	if w.Code != 403 {
		t.Fatal("browser origin accepted")
	}
	r = httptest.NewRequest("POST", "https://local/launcher/v1/accounts", bytes.NewBufferString(`{"username":"safe","password":"password123","mid":1}`))
	r.TLS = &tls.ConnectionState{}
	r.Header.Set("Content-Type", "application/json")
	w = httptest.NewRecorder()
	a.ServeHTTP(w, r)
	if w.Code != 400 {
		t.Fatal("client assigned MID accepted")
	}
}
