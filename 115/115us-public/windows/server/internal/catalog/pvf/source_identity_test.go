package pvf

import (
	"crypto/sha256"
	"encoding/hex"
	"os"
	"path/filepath"
	"testing"
	"time"

	"dfolan/internal/derivedcache"
)

// writeIdentityArchive writes a small regular file to act as an archive stand-in:
// the identity decision happens before the format check, so a stub is enough to
// exercise the whole trust path.
func writeIdentityArchive(t *testing.T, path string, size int) string {
	t.Helper()
	body := make([]byte, size)
	for i := range body {
		body[i] = byte(i * 7)
	}
	if err := os.WriteFile(path, body, 0o644); err != nil {
		t.Fatal(err)
	}
	return path
}

func newIdentityArchive(t *testing.T, size int) string {
	t.Helper()
	return writeIdentityArchive(t, filepath.Join(t.TempDir(), "Script.inner.pvf"), size)
}

// verifyOnce opens the stand-in the way OpenReadOnlyCached does and reports the
// checksum plus which path was taken.
func verifyOnce(t *testing.T, path, cacheDir, pin string, maxAge time.Duration) (string, string) {
	t.Helper()
	f, err := os.Open(path)
	if err != nil {
		t.Fatal(err)
	}
	defer f.Close()
	info, err := f.Stat()
	if err != nil {
		t.Fatal(err)
	}
	options := Options{Path: path, VerifyMaxAge: maxAge}
	checksum, mode, err := verifySourceChecksum(f, info, options, pin, cacheDir)
	if err != nil {
		t.Fatalf("verifySourceChecksum: %v", err)
	}
	return checksum, mode
}

func expectedChecksumOf(t *testing.T, path string) string {
	t.Helper()
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	sum := sha256.Sum256(data)
	return hex.EncodeToString(sum[:])
}

func TestSourceIdentityTrustsRepeatOpenUntilStale(t *testing.T) {
	path := newIdentityArchive(t, 64<<10)
	cache := filepath.Join(t.TempDir(), "pvf-cache")
	want := expectedChecksumOf(t, path)

	if checksum, mode := verifyOnce(t, path, cache, "", 0); mode != identityVerified || checksum != want {
		t.Fatalf("first open: mode=%s checksum=%s, want %s", mode, checksum, want)
	}
	if _, mode := verifyOnce(t, path, cache, "", 0); mode != identityTrusted {
		t.Fatalf("second open: mode=%s, want %s", mode, identityTrusted)
	}
	// The periodic fallback re-reads once the record is older than the window,
	// and refreshes it so the next open is cheap again.
	if _, mode := verifyOnce(t, path, cache, "", time.Nanosecond); mode != identityVerified {
		t.Fatalf("expired record: mode=%s, want %s", mode, identityVerified)
	}
	if _, mode := verifyOnce(t, path, cache, "", time.Hour); mode != identityTrusted {
		t.Fatalf("refreshed record: mode=%s, want %s", mode, identityTrusted)
	}
}

func TestSourceIdentityFollowsTheFile(t *testing.T) {
	path := newIdentityArchive(t, 64<<10)
	cache := filepath.Join(t.TempDir(), "pvf-cache")
	verifyOnce(t, path, cache, "", 0)

	// Same bytes, new mtime: the cheap key says "touched", so the archive is
	// re-read even though nothing else changed.
	stamp := time.Now().Add(2 * time.Second)
	if err := os.Chtimes(path, stamp, stamp); err != nil {
		t.Fatal(err)
	}
	if _, mode := verifyOnce(t, path, cache, "", 0); mode != identityVerified {
		t.Fatalf("after mtime change: mode=%s, want %s", mode, identityVerified)
	}

	// Different bytes: the recorded checksum must not survive them.
	if err := os.WriteFile(path, make([]byte, 32<<10), 0o644); err != nil {
		t.Fatal(err)
	}
	if checksum, mode := verifyOnce(t, path, cache, "", 0); mode != identityVerified {
		t.Fatalf("after rewrite: mode=%s, want %s", mode, identityVerified)
	} else if checksum != expectedChecksumOf(t, path) {
		t.Fatalf("after rewrite: checksum %s is stale", checksum)
	}
}

// TestSourceIdentityIgnoresPathSpelling keeps a relative -pvf-archive from
// costing a full re-read on every start.
func TestSourceIdentityIgnoresPathSpelling(t *testing.T) {
	dir := t.TempDir()
	path := writeIdentityArchive(t, filepath.Join(dir, "Script.inner.pvf"), 32<<10)
	cache := filepath.Join(t.TempDir(), "pvf-cache")
	verifyOnce(t, path, cache, "", 0)
	t.Chdir(dir)
	if _, mode := verifyOnce(t, filepath.Base(path), cache, "", 0); mode != identityTrusted {
		t.Fatalf("relative spelling: mode=%s, want %s", mode, identityTrusted)
	}
}

func TestSourceIdentityHonoursPinsAndDisabling(t *testing.T) {
	path := newIdentityArchive(t, 64<<10)
	cache := filepath.Join(t.TempDir(), "pvf-cache")
	recorded := expectedChecksumOf(t, path)

	// A trusted record still has to agree with an explicit pin.
	if _, err := os.Stat(sourceIdentityPath(cache, path)); err != nil {
		t.Fatal("expected a record after the first verify")
	}
	f, err := os.Open(path)
	if err != nil {
		t.Fatal(err)
	}
	info, err := f.Stat()
	if err != nil {
		t.Fatal(err)
	}
	if _, _, err := verifySourceChecksum(f, info, Options{Path: path}, "0000000000000000000000000000000000000000000000000000000000000000", cache); err == nil {
		t.Fatal("a pinned mismatch against a trusted record must fail")
	}
	f.Close()

	// "-"/empty cache and a negative window both restore verify-on-every-open.
	for _, disabled := range []struct {
		dir    string
		maxAge time.Duration
	}{{"-", 0}, {"", 0}, {cache, -1}} {
		if _, mode := verifyOnce(t, path, disabled.dir, "", disabled.maxAge); mode != identityVerified {
			t.Fatalf("dir=%q maxAge=%s: mode=%s, want %s", disabled.dir, disabled.maxAge, mode, identityVerified)
		}
	}

	// A corrupt or foreign-versioned record falls back to reading, never to a
	// guessed checksum.
	if err := os.WriteFile(sourceIdentityPath(cache, path), []byte("{not json"), 0o644); err != nil {
		t.Fatal(err)
	}
	if checksum, mode := verifyOnce(t, path, cache, "", 0); mode != identityVerified || checksum != recorded {
		t.Fatalf("damaged record: mode=%s checksum=%s, want %s %s", mode, checksum, identityVerified, recorded)
	}
}

// TestSourceIdentitySurvivesCachePrune guards the reason the record is a .json
// beside the .pvfc files: derived-cache retention must never delete it, or every
// boot pays for the full re-read again.
func TestSourceIdentitySurvivesCachePrune(t *testing.T) {
	path := newIdentityArchive(t, 64<<10)
	cache := filepath.Join(t.TempDir(), "pvf-cache")
	verifyOnce(t, path, cache, "", 0)
	record := sourceIdentityPath(cache, path)

	families := []derivedcache.Family{{Prefix: "archive-meta-", Magic: metadataCacheMagic}}
	result, err := derivedcache.Prune(cache, families, map[string]bool{}, derivedcache.Retention{MaxBytes: 1, KeepPerFamily: 1, Grace: 0}, time.Now())
	if err != nil {
		t.Fatal(err)
	}
	if result.Removed != 0 {
		t.Fatalf("prune removed %d entries; the identity record is not a cache family", result.Removed)
	}
	if _, err := os.Stat(record); err != nil {
		t.Fatalf("identity record vanished after prune: %v", err)
	}
}
