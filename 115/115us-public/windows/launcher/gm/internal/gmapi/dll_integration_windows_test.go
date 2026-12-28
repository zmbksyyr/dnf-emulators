//go:build windows

package gmapi

import (
	"dfolauncher/gm/internal/gmrules"
	"dfolauncher/gm/internal/mempatch"
	"encoding/json"
	"net/http"
	"os"
	"path/filepath"
	"testing"
)

// The synthetic host is the only allowed target; no account database is opened.
func TestDLLControllerHarness(t *testing.T) {
	root := os.Getenv("DFO_DLL_TEST_ROOT")
	port := os.Getenv("DFO_DLL_TEST_PORT")
	if root == "" || port == "" {
		t.Skip("optional native integration harness")
	}
	client := filepath.Join(root, "DFO.exe")
	mempatch.SetClientPathHint(client)
	provider := func() (gmrules.Catalog, error) {
		return gmrules.NewCatalog([]gmrules.CatalogDungeon{{ID: 3, MinLevel: 1, MinLevelKnown: true}}), nil
	}
	s, e := NewIntegrated(root, filepath.Join(root, "server/work/dfo-lan/runtime/storage/local.json"), root, provider)
	if e != nil {
		t.Fatal(e)
	}
	mux := http.NewServeMux()
	mux.HandleFunc("/api", func(w http.ResponseWriter, r *http.Request) {
		var req Request
		json.NewDecoder(r.Body).Decode(&req)
		v, e := s.Call(req)
		if e != nil {
			v = map[string]any{"error": e.Error()}
		}
		json.NewEncoder(w).Encode(v)
	})
	t.Fatal(http.ListenAndServe("127.0.0.1:"+port, mux))
}
