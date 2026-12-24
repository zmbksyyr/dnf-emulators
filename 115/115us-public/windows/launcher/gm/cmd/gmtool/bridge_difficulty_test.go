package main

import (
	"dfolauncher/gm/internal/gmrules"
	"encoding/json"
	"fmt"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestDifficultyMethodBoundary(t *testing.T) {
	for _, method := range []string{"rules.get", "rules.save", "rules.catalog", "patch.liveStart", "patch.liveStop", "patch.dllRemove"} {
		if !isDifficultyMethod(method) {
			t.Fatal(method)
		}
	}
	for _, method := range []string{"patch.install", "patch.uninstall", "patch.liveElevate", "rules.arbitrary", "character.edit"} {
		if isDifficultyMethod(method) {
			t.Fatal(method)
		}
	}
}

func TestDungeonReferenceName(t *testing.T) {
	names := map[string]string{"name_100": "幽暗密林"}
	if dungeonReferenceName("<2::name_100>", "2", names) != "幽暗密林" {
		t.Fatal("valid reference missing")
	}
	for _, ref := range []string{"<3::name_100>", "name_100", "<2::missing>", "<2::name_100"} {
		if dungeonReferenceName(ref, "2", names) != "" {
			t.Fatal("accepted wrong text domain or malformed reference")
		}
	}
}

// Manual browser verification harness. Real rule APIs, isolated temporary
// storage, and no access to game memory or the user's account database.
func TestDifficultyUI(t *testing.T) {
	port := os.Getenv("DFO_DIFFICULTY_UI_PORT")
	if port == "" {
		t.Skip("optional local browser verification")
	}
	client := os.Getenv("DFO_DIFFICULTY_TEST_CLIENT")
	dir := t.TempDir()
	s := &server{paths: paths{root: dir, storage: filepath.Join(dir, "runtime", "storage", "local.json"), clientPVF: filepath.Join(client, "Script.pvf")}}
	if _, err := s.difficultyCatalog(); err != nil {
		t.Fatal(err)
	}
	ui := filepath.Join("..", "..", "..", "internal", "appui", "ui")
	raw, err := os.ReadFile(filepath.Join(ui, "index.html"))
	if err != nil {
		t.Fatal(err)
	}
	html := strings.Replace(string(raw), `<script src="app.js"></script>`, `<script>window.__dfol={on(){},call:async(method,params)=>{if(method!=='gm.call')return {};const r=await fetch('/api',{method:'POST',body:JSON.stringify(params)});return r.json();}};</script>`, 1)
	mux := http.NewServeMux()
	mux.HandleFunc("/index.html", func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Type", "text/html; charset=utf-8")
		_, _ = w.Write([]byte(html))
	})
	mux.Handle("/", http.FileServer(http.Dir(ui)))
	mux.HandleFunc("/api", func(w http.ResponseWriter, r *http.Request) {
		var req bridgeRequest
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			http.Error(w, err.Error(), 400)
			return
		}
		var result any
		var e error
		switch req.Method {
		case "prepare", "overview":
			result = map[string]any{"root": dir, "data_source": "pvf", "items": 599770, "accounts": []any{}, "types": []any{}}
		case "patch.liveStatus":
			result = map[string]any{"available": true, "gameRunning": false, "attached": false}
		case "patch.liveStart", "patch.liveStop", "patch.dllRemove":
			e = fmt.Errorf("browser harness does not modify the game")
		default:
			if !isDifficultyMethod(req.Method) {
				e = fmt.Errorf("unsupported harness method")
			} else {
				result, e = s.callDifficulty(req)
			}
		}
		if e != nil {
			result = map[string]any{"error": e.Error()}
		}
		w.Header().Set("Content-Type", "application/json")
		_ = json.NewEncoder(w).Encode(result)
	})
	stopped := make(chan struct{})
	mux.HandleFunc("/test-stop", func(w http.ResponseWriter, r *http.Request) { close(stopped) })
	httpServer := &http.Server{Addr: "127.0.0.1:" + port, Handler: mux}
	go func() { _ = httpServer.ListenAndServe() }()
	defer httpServer.Close()
	t.Logf("isolated UI verification: http://127.0.0.1:%s/index.html#gm", port)
	<-stopped
}

// Optional integration check uses the real selected client's PVF, but all
// generated cache and rule files are isolated in t.TempDir. No game writes.
func TestDifficultyCurrentPVF(t *testing.T) {
	client := os.Getenv("DFO_DIFFICULTY_TEST_CLIENT")
	if client == "" {
		t.Skip("set DFO_DIFFICULTY_TEST_CLIENT for the real PVF check")
	}
	dir := t.TempDir()
	s := &server{paths: paths{root: dir, storage: filepath.Join(dir, "runtime", "storage", "local.json"), clientPVF: filepath.Join(client, "Script.pvf")}}
	catalog, err := s.difficultyCatalog()
	if err != nil {
		t.Fatal(err)
	}
	if len(catalog.Dungeons) < 3000 {
		t.Fatalf("unexpected dungeon count: %d", len(catalog.Dungeons))
	}
	zh, below110 := 0, 0
	for _, d := range catalog.Dungeons {
		if d.NameZH != "" {
			zh++
		}
		if d.MinLevelKnown && d.MinLevel >= 1 && d.MinLevel < 110 {
			below110++
		}
	}
	if zh < 2500 {
		t.Fatalf("Chinese names missing: %d", zh)
	}
	cached, err := s.difficultyCatalog()
	if err != nil || cached.Version != catalog.Version {
		t.Fatalf("cache mismatch: %v", err)
	}
	// A valid but stale checksum must cause rebuilding, rather than reuse.
	cachePath := filepath.Join(filepath.Dir(s.paths.storage), "dungeons.gm-difficulty.catalog.json")
	raw, _ := json.Marshal(difficultyCache{Schema: 2, Checksum: "wrong-client", Catalog: catalog})
	if err = os.WriteFile(cachePath, raw, 0600); err != nil {
		t.Fatal(err)
	}
	rebuilt, err := s.difficultyCatalog()
	if err != nil || rebuilt.Version != catalog.Version {
		t.Fatalf("rebuild mismatch: %v", err)
	}
	if _, err := s.callDifficulty(bridgeRequest{Method: "rules.get"}); err != nil {
		t.Fatal(err)
	}
	if _, err := os.Stat(filepath.Join(filepath.Dir(s.paths.storage), "dungeon-rules.json")); !os.IsNotExist(err) {
		t.Fatalf("reading created rules: %v", err)
	}
	fixtures := map[string]any{}
	for _, method := range []string{"rules.catalog", "rules.meta", "rules.get", "rules.blank", "rules.caps", "rules.selfcheck"} {
		result, e := s.callDifficulty(bridgeRequest{Method: method})
		if e != nil {
			t.Fatalf("%s: %v", method, e)
		}
		fixtures[method] = result
	}
	// Reuse standalone rules: same field shape, revision checks and persistence.
	set := gmrules.NewSet(catalog.Version)
	rule := gmrules.Blank("PVF integration check")
	rule.Name = "PVF integration check"
	rule.Enabled = true
	rule.Mode = "levels"
	rule.MinLevel = 1
	rule.MaxLevel = 109
	set.Rules = append(set.Rules, rule)
	body, _ := json.Marshal(set)
	if _, err := s.callDifficulty(bridgeRequest{Method: "rules.save", Body: body}); err != nil {
		t.Fatal(err)
	}
	if _, err := os.Stat(filepath.Join(filepath.Dir(s.paths.storage), "dungeon-rules.json")); err != nil {
		t.Fatal(err)
	}
	if output := os.Getenv("DFO_DIFFICULTY_TEST_FIXTURE"); output != "" {
		raw, _ := json.Marshal(fixtures)
		if err := os.WriteFile(output, raw, 0600); err != nil {
			t.Fatal(err)
		}
	}
	t.Logf("PVF dungeons=%d Chinese=%d levels1-109=%d fingerprint=%s", len(catalog.Dungeons), zh, below110, catalog.Version)
}
