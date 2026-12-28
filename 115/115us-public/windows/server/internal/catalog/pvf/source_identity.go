package pvf

// The inner PVF is a ~760 MB local artifact. Every archive open used to stream
// all of it through SHA-256 before the parsed caches were consulted, so an
// archive that had not changed still cost a full read on every single boot.
//
// The sidecar below records the checksum that a previous full verification
// produced together with the (size, mtime_ns) pair of the file it was computed
// from, so a repeat open can reuse it. This is the same two-tier comparison
// internal/launcher/innerpvf.go already applies to the client triple: compare
// cheap stat fields first, and only pay for the big hash when they disagree.
//
// The trust is bounded rather than open-ended:
//   - the recorded size and mtime_ns must still match the file being opened;
//   - the last *real* verification must be younger than Options.VerifyMaxAge,
//     after which the whole archive is hashed again and the record refreshed.
//
// What that deliberately gives up: a program that rewrites the archive while
// preserving both size and mtime_ns stays invisible until the periodic check
// comes due. Operators who want the old per-start guarantee set a negative
// VerifyMaxAge (the gateway flag spells that "0"), which hashes the whole file
// every time. Callers that disable the derived cache directory never write a
// record and always verify, so audit tools keep their strict reading.

import (
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"log"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"time"
)

// DefaultSourceVerifyMaxAge is how long a recorded verification stays trusted
// before the whole archive is hashed again.
const DefaultSourceVerifyMaxAge = 7 * 24 * time.Hour

const (
	// sourceIdentityVersion invalidates every record when the comparison rules
	// change; older records are ignored rather than guessed about.
	sourceIdentityVersion = 1
	// sourceIdentityPrefix is deliberately not a ".pvfc" name: derivedcache
	// retention only recognises its own families, and this record must survive
	// cache pruning because it is what lets a boot skip the full read.
	sourceIdentityPrefix = "source-identity-"
	sourceIdentityTemp   = "source-identity-*.tmp"

	// identityVerified / identityTrusted name the two ways an open can learn the
	// source checksum; they are logged so a stale-cache report can tell them apart.
	identityVerified = "verified"
	identityTrusted  = "trusted"
)

// sourceIdentityRecord is the on-disk form of one verified archive.
type sourceIdentityRecord struct {
	Version    int       `json:"version"`
	Path       string    `json:"path"`
	Size       int64     `json:"size"`
	MtimeNS    int64     `json:"mtime_ns"`
	SHA256     string    `json:"sha256"`
	VerifiedAt time.Time `json:"verified_at"`
}

// verifyMaxAge resolves the caller's setting. Zero means "not configured" and
// takes the default; anything negative means "never trust a record".
func (o Options) verifyMaxAge() time.Duration {
	switch {
	case o.VerifyMaxAge == 0:
		return DefaultSourceVerifyMaxAge
	case o.VerifyMaxAge < 0:
		return -1
	default:
		return o.VerifyMaxAge
	}
}

// sourceIdentityAbs resolves an archive path once, so a relative and an absolute
// spelling of the same file share one record instead of silently missing it.
func sourceIdentityAbs(path string) string {
	if abs, err := filepath.Abs(path); err == nil {
		return abs
	}
	return filepath.Clean(path)
}

// sourceIdentityPath keys a record by the resolved archive path, so two spellings
// of the same file share one record and a different file never borrows one.
func sourceIdentityPath(dir, path string) string {
	key := sha256.Sum256([]byte(fmt.Sprintf("%s\x00%d\x00%s", sourceIdentityPrefix, sourceIdentityVersion, sourceIdentityAbs(path))))
	return filepath.Join(dir, fmt.Sprintf("%s%x.json", sourceIdentityPrefix, key[:16]))
}

// trustedSourceChecksum returns the checksum a previous verification recorded for
// this exact file. A negative result means "hash the whole archive", which is
// also what happens whenever the derived cache directory is disabled.
func trustedSourceChecksum(dir, path string, info os.FileInfo, maxAge time.Duration, now time.Time) (string, bool) {
	if dir == "" || dir == "-" || maxAge < 0 || info == nil {
		return "", false
	}
	body, err := os.ReadFile(sourceIdentityPath(dir, path))
	if err != nil {
		return "", false
	}
	var record sourceIdentityRecord
	if err := json.Unmarshal(body, &record); err != nil || record.Version != sourceIdentityVersion {
		return "", false
	}
	if record.Size != info.Size() || record.MtimeNS != info.ModTime().UnixNano() {
		return "", false
	}
	if !sameSourcePath(record.Path, sourceIdentityAbs(path)) {
		return "", false
	}
	if len(record.SHA256) != hex.EncodedLen(32) || !isLowerHex(record.SHA256) {
		return "", false
	}
	if record.VerifiedAt.IsZero() || now.Sub(record.VerifiedAt.UTC()) > maxAge {
		return "", false
	}
	return strings.ToLower(record.SHA256), true
}

// rememberSourceChecksum stores the verification result. Failure here is only an
// optimisation failure: the caller keeps the checksum it just computed.
func rememberSourceChecksum(dir, path string, info os.FileInfo, checksum string, now time.Time) error {
	if dir == "" || dir == "-" || info == nil {
		return nil
	}
	if err := os.MkdirAll(dir, 0o755); err != nil {
		return err
	}
	abs := sourceIdentityAbs(path)
	body, err := json.MarshalIndent(sourceIdentityRecord{
		Version:    sourceIdentityVersion,
		Path:       abs,
		Size:       info.Size(),
		MtimeNS:    info.ModTime().UnixNano(),
		SHA256:     strings.ToLower(checksum),
		VerifiedAt: now.UTC(),
	}, "", "  ")
	if err != nil {
		return err
	}
	body = append(body, '\n')
	temp, err := os.CreateTemp(dir, sourceIdentityTemp)
	if err != nil {
		return err
	}
	defer func() { temp.Close(); os.Remove(temp.Name()) }()
	n, err := temp.Write(body)
	if err != nil {
		return err
	}
	if n != len(body) {
		return fmt.Errorf("short write of PVF source identity")
	}
	if err := temp.Sync(); err != nil {
		return err
	}
	if err := temp.Close(); err != nil {
		return err
	}
	if err := os.Chmod(temp.Name(), 0o644); err != nil {
		return err
	}
	return os.Rename(temp.Name(), sourceIdentityPath(dir, path))
}

// verifySourceChecksum is the one place that decides whether the archive has to
// be re-read. It also enforces an explicit expectedChecksum pin, which stays
// meaningful without reading: a record that disagrees with the pin fails just
// like a hashed archive would.
func verifySourceChecksum(f *os.File, info os.FileInfo, options Options, expectedChecksum, cacheDir string) (checksum, mode string, err error) {
	maxAge := options.verifyMaxAge()
	if trusted, ok := trustedSourceChecksum(cacheDir, options.Path, info, maxAge, time.Now().UTC()); ok {
		if expectedChecksum != "" && trusted != strings.ToLower(expectedChecksum) {
			return "", "", fmt.Errorf("inner PVF source mismatch: got %s expected %s", trusted, expectedChecksum)
		}
		log.Printf("PVF source identity reused path=%s bytes=%d sha256=%s next_full_verification=%s",
			options.Path, info.Size(), trusted[:12], maxAge)
		return trusted, identityTrusted, nil
	}
	started := time.Now()
	hasher := sha256.New()
	read, err := io.CopyBuffer(hasher, f, make([]byte, 1<<20))
	if err != nil {
		return "", "", err
	}
	checksum = hex.EncodeToString(hasher.Sum(nil))
	if read != info.Size() {
		return "", "", fmt.Errorf("PVF size changed during verification")
	}
	if expectedChecksum != "" && checksum != strings.ToLower(expectedChecksum) {
		return "", "", fmt.Errorf("inner PVF source mismatch: got %s expected %s", checksum, expectedChecksum)
	}
	if cacheDir != "" && cacheDir != "-" {
		log.Printf("PVF source verified path=%s bytes=%d sha256=%s elapsed=%s",
			options.Path, info.Size(), checksum[:12], time.Since(started))
	}
	if err := rememberSourceChecksum(cacheDir, options.Path, info, checksum, time.Now().UTC()); err != nil {
		// Report it, but never let the record decide whether the archive is usable.
		// The next boot simply pays for the full read again.
		log.Printf("PVF source identity not recorded path=%s; every start will re-verify: %v", options.Path, err)
	}
	return checksum, identityVerified, nil
}

func sameSourcePath(recorded, current string) bool {
	a, b := filepath.Clean(recorded), filepath.Clean(current)
	if runtime.GOOS == "windows" {
		return strings.EqualFold(a, b)
	}
	return a == b
}

func isLowerHex(text string) bool {
	for _, r := range text {
		if !((r >= '0' && r <= '9') || (r >= 'a' && r <= 'f')) {
			return false
		}
	}
	return true
}
