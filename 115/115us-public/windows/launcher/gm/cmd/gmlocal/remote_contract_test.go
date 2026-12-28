package main

import (
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// These tests use synthetic responses and temporary directories only.
// They do not open a game database or start the application/WebView2.
func Test5051CharacterContract(t *testing.T) {
	var ch remoteCharacter
	if err := json.Unmarshal([]byte(`{"id":71,"name":"role","level":115,"gold":300,"deleted_at":"2026-10-22T00:00:00Z"}`), &ch); err != nil {
		t.Fatal(err)
	}
	if ch.CharacterID != 71 || !ch.Deleted || ch.Name != "role" || ch.Level != 115 || ch.Gold != 300 {
		t.Fatalf("lost server identity: %+v", ch)
	}
}

func mockRemote(t *testing.T, mutate http.HandlerFunc) *remoteClient {
	t.Helper()
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "application/json")
		if r.URL.Path == "/api/gm/characters" {
			if r.URL.Query().Get("account_id") != "19" {
				http.Error(w, `{"error":"wrong account"}`, 400)
				return
			}
			w.Write([]byte(`{"ok":true,"cera":0,"characters":[{"id":71,"name":"active"},{"id":72,"deleted_at":"2026-10-22T00:00:00Z"}]}`))
			return
		}
		mutate(w, r)
	}))
	t.Cleanup(srv.Close)
	c := newRemoteClient()
	c.base = srv.URL
	c.loggedIn = true
	c.username = "test-admin"
	return c
}

func TestVaultUsesNumericAccountAndRejectsDeletedTarget(t *testing.T) {
	calls := 0
	c := mockRemote(t, func(w http.ResponseWriter, r *http.Request) {
		calls++
		if r.URL.Path != "/api/vault/send" {
			t.Errorf("wrong endpoint %s", r.URL.Path)
		}
		var body struct {
			Account   int64 `json:"account"`
			Character int64 `json:"character"`
		}
		if err := json.NewDecoder(r.Body).Decode(&body); err != nil {
			t.Error(err)
		}
		if body.Account != 19 || body.Character != 71 {
			t.Errorf("wrong target %+v", body)
		}
		w.Write([]byte(`{"ok":true,"message":"saved"}`))
	})
	p := map[string]any{"account": float64(19), "character": float64(71), "template": float64(100), "amount": float64(1)}
	if _, err := c.mutate("vaultSend", p); err != nil {
		t.Fatal(err)
	}
	p["character"] = float64(72)
	if _, err := c.mutate("vaultSend", p); err == nil {
		t.Fatal("deleted target accepted")
	}
	if calls != 1 {
		t.Fatalf("deleted character reached mutation: %d", calls)
	}
}

func TestGameMailUsesBridgeAndDurableOperationIdentity(t *testing.T) {
	old := appDir
	appDir = t.TempDir()
	t.Cleanup(func() { appDir = old })
	calls := 0
	c := mockRemote(t, func(w http.ResponseWriter, r *http.Request) {
		calls++
		if r.URL.Path != "/gm/api/grant" {
			t.Errorf("mail must not use management queue: %s", r.URL.Path)
		}
		var p map[string]any
		if err := json.NewDecoder(r.Body).Decode(&p); err != nil {
			t.Error(err)
		}
		if p["delivery"] != "mail" || !operationIDPattern.MatchString(str(p, "id")) {
			t.Errorf("bad mail contract: %+v", p)
		}
		w.Write([]byte(`{"ok":true,"message":"delivered","receipt":{"mail_ids":[8]}}`))
	})
	id, _ := newOperationID()
	p := map[string]any{"id": id, "account": float64(19), "character": float64(71), "delivery": "mail", "gold": float64(0), "cera": float64(0), "items": []any{map[string]any{"template": float64(100), "amount": float64(1)}}}
	if _, err := c.grantOperation("grant", p); err != nil {
		t.Fatal(err)
	}
	if _, err := c.grantOperation("grant", p); err != nil {
		t.Fatal(err)
	}
	if calls != 1 {
		t.Fatalf("completed operation resent: %d", calls)
	}
	p["gold"] = float64(10)
	if _, err := c.grantOperation("grant", p); err == nil {
		t.Fatal("changed payload reused operation ID")
	}
	if calls != 1 {
		t.Fatal("changed payload reached server")
	}
}

func TestIndexCleanupLeavesWebViewAndOtherClients(t *testing.T) {
	base := t.TempDir()
	root := filepath.Join(base, "indexes-v2")
	target := filepath.Join(root, strings.Repeat("a", 24))
	other := filepath.Join(root, strings.Repeat("b", 24))
	web := filepath.Join(base, "webview2")
	for _, dir := range []string{target, other, web} {
		if err := os.MkdirAll(dir, 0700); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(filepath.Join(dir, "sentinel"), []byte("keep"), 0600); err != nil {
			t.Fatal(err)
		}
	}
	if err := removeIndexCache(root, web); err == nil {
		t.Fatal("allowed deletion of WebView2")
	}
	if err := removeIndexCache(root, target); err != nil {
		t.Fatal(err)
	}
	for _, dir := range []string{other, web} {
		if _, err := os.Stat(filepath.Join(dir, "sentinel")); err != nil {
			t.Fatal(err)
		}
	}
	if _, err := os.Stat(target); !os.IsNotExist(err) {
		t.Fatalf("current index not removed: %v", err)
	}
}

func TestServerURLValidation(t *testing.T) {
	for _, addr := range []string{"https://example.test/path", "https://demo:example@example.test", "file:///tmp/a", "https://example.test/?token=x"} {
		if _, err := serverURL(addr, "5051"); err == nil {
			t.Errorf("accepted %q", addr)
		}
	}
	if got, err := serverURL("https://example.test:8443", "5051"); err != nil || got != "https://example.test:8443" {
		t.Fatalf("got %q: %v", got, err)
	}
}
