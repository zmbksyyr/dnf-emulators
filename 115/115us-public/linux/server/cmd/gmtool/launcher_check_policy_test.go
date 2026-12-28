package main

import (
	"encoding/json"
	"net/http/httptest"
	"os"
	"path/filepath"
	"testing"
)

func TestClientVersionSkipCompatibility(t *testing.T) {
	old, err := os.Getwd()
	if err != nil {
		t.Fatal(err)
	}
	if err = os.Chdir(t.TempDir()); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = os.Chdir(old) })
	if skipClientVersionChecks() {
		t.Fatal("missing policy must retain checks")
	}
	if err = os.MkdirAll("data", 0700); err != nil {
		t.Fatal(err)
	}
	if err = atomicWriteJSON(clientCheckPolicyPath, clientCheckPolicy{SkipVersionChecks: true}); err != nil {
		t.Fatal(err)
	}
	s := &server{}
	for _, handler := range []func(*httptest.ResponseRecorder){
		func(w *httptest.ResponseRecorder) { s.handlePVFCheck(w, httptest.NewRequest("GET", "/", nil)) },
		func(w *httptest.ResponseRecorder) { s.handleSelfUpdateCheck(w, httptest.NewRequest("GET", "/", nil)) },
	} {
		w := httptest.NewRecorder()
		handler(w)
		var got map[string]any
		if err = json.Unmarshal(w.Body.Bytes(), &got); err != nil {
			t.Fatal(err)
		}
		if w.Code != 200 || got["force"] != false || got["check_skipped"] != true || got["md5"] != "" || got["version"] != "" || got["url"] != "" {
			t.Fatalf("old client bypass contract: %s", w.Body.String())
		}
	}
	if err = os.WriteFile(filepath.FromSlash(clientCheckPolicyPath), []byte("{"), 0600); err != nil {
		t.Fatal(err)
	}
	if skipClientVersionChecks() {
		t.Fatal("invalid policy must retain checks")
	}
	if err = atomicWriteJSON(clientCheckPolicyPath, clientCheckPolicy{}); err != nil {
		t.Fatal(err)
	}
	if skipClientVersionChecks() {
		t.Fatal("disabled policy must restore checks")
	}
}
