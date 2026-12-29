package testutil

import (
	"os"
	"testing"
	"time"
)

// TempDir creates a temporary directory under os.TempDir (which the build/test
// scripts point at launcher\tmp). Cleanup retries briefly because endpoint
// scanners on Windows can hold newly created files as delete-pending; a
// leftover directory in launcher\tmp is harmless and never fails the test.
func TempDir(t *testing.T) string {
	t.Helper()
	dir, err := os.MkdirTemp(os.TempDir(), "dnflocal-launcher-test-")
	if err != nil {
		t.Fatalf("MkdirTemp: %v", err)
	}
	t.Cleanup(func() {
		for i := 0; i < 10; i++ {
			if err := os.RemoveAll(dir); err == nil {
				return
			}
			time.Sleep(100 * time.Millisecond)
		}
		t.Logf("note: temp dir left in place after cleanup retries: %s", dir)
	})
	return dir
}
