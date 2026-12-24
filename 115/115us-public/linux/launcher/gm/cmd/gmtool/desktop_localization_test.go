package main

import (
	"bytes"
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"errors"
	"os"
	"path/filepath"
	"testing"
)

// Isolated fixtures only. Execution remains deferred at the user's request.
func TestDesktopOptionalLocalization(t *testing.T) {
	for _, tc := range []struct {
		name         string
		optional     bool
		header       []byte
		wantWarning  bool
		wantError    bool
		wantMismatch bool
	}{
		{"desktop mismatch", true, append([]byte("DFOLOC02"), make([]byte, 32)...), true, false, false},
		{"cloud remains strict", false, append([]byte("DFOLOC02"), make([]byte, 32)...), false, true, true},
		{"invalid header remains error", true, []byte("invalid"), false, true, false},
	} {
		t.Run(tc.name, func(t *testing.T) {
			path := filepath.Join(t.TempDir(), "Script.pvf")
			source := []byte("isolated source identity fixture")
			if err := os.WriteFile(path, source, 0600); err != nil {
				t.Fatal(err)
			}
			dict := localizationPath(path)
			if err := os.MkdirAll(filepath.Dir(dict), 0700); err != nil {
				t.Fatal(err)
			}
			if err := os.WriteFile(dict, tc.header, 0600); err != nil {
				t.Fatal(err)
			}
			warning, err := loadGMArchiveLocalization(&pvf.Archive{}, path, tc.optional)
			if (warning != "") != tc.wantWarning || (err != nil) != tc.wantError || errors.Is(err, pvf.ErrLocalizationSourceMismatch) != tc.wantMismatch {
				t.Fatalf("warning=%q error=%v", warning, err)
			}
			for p, original := range map[string][]byte{path: source, dict: tc.header} {
				data, err := os.ReadFile(p)
				if err != nil || !bytes.Equal(data, original) {
					t.Fatalf("source changed: %s", p)
				}
			}
		})
	}
}
