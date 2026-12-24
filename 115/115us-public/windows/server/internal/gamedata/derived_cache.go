package gamedata

import (
	"crypto/sha256"
	"dfolan/internal/derivedcache"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"runtime/debug"
	"sort"
	"strings"
	"sync"
	"sync/atomic"
)

const derivedCacheMagic = "PVFJNT01"
const derivedHeaderSize = 88
const maxDerivedPacked = 256 << 20
const maxDerivedRaw = 512 << 20

type derivedCacheCounters struct{ hits, misses, invalid, writes, writeErrors atomic.Uint64 }
type DerivedCacheStats struct{ Hits, Misses, Invalid, Writes, WriteErrors uint64 }

func (s *Source) DerivedCacheStats() DerivedCacheStats {
	c := &s.cacheStats
	return DerivedCacheStats{c.hits.Load(), c.misses.Load(), c.invalid.Load(), c.writes.Load(), c.writeErrors.Load()}
}

// derivedCacheParserVersion is the manual lever that says "what the projections
// on this disk mean has changed".
//
// The identity used to be the SHA-256 of the whole executable, so every rebuild
// re-derived all nine cache classes (~34 seconds) and left a fresh ~200MB set of
// orphans behind — including rebuilds that changed nothing but a commit
// timestamp, because Go stamps vcs.revision/vcs.time/vcs.modified into the
// binary. The identity is now this version plus the toolchain and dependency
// fingerprint read from the binary's own build info, which stays put as long as
// nothing that can change a cached answer changed.
//
// Bump it (date plus sequence, e.g. "pvf-derived-2026-11-03.1") whenever the
// meaning of a cached value changes while its on-disk layout stays readable:
//   - PVF reading and parsing under internal/catalog/pvf, internal/catalog and
//     internal/gamedata (item, equipment, quest, dungeon, warp, season readers);
//   - derivation rules under internal/inventory, internal/character,
//     internal/adventure, internal/cashshop, internal/loot, internal/modpolicy;
//   - a server mod whose output lands in one of those caches.
//
// What this deliberately gives up is the automatic part of the old binding: an
// un-bumped change to the code above can keep serving a projection computed by
// the previous rules. The recorded archive checksum still has to match the inner
// PVF, so a stale cache is always "this archive, old rules", never "another
// archive". When in doubt, delete <root>/runtime/pvf-cache or start once with
// DFO_PVF_CACHE_IDENTITY set to anything new.
const derivedCacheParserVersion = "pvf-derived-2026-10-27.1"

// derivedParserIdentity is stable across rebuilds of unchanged sources and
// changes on its own when the toolchain or a dependency version changes. Tests
// and one-off cold starts may override it with DFO_PVF_CACHE_IDENTITY.
var derivedParserIdentity = sync.OnceValues(func() (string, error) {
	if id := strings.TrimSpace(os.Getenv("DFO_PVF_CACHE_IDENTITY")); id != "" {
		return id, nil
	}
	info, ok := debug.ReadBuildInfo()
	if !ok || info == nil || len(info.Deps) == 0 {
		// A binary with no usable build info gets the historical, maximally
		// conservative identity: the digest of the executable itself.
		return executableIdentity()
	}
	h := sha256.New()
	fmt.Fprintf(h, "%s\x00%s\x00", derivedCacheParserVersion, info.GoVersion)
	for _, setting := range info.Settings {
		// Only settings that can change generated code. vcs.* and the linker
		// flags are deliberately left out: they move on every commit without
		// touching a single parsed byte.
		switch setting.Key {
		case "-compiler", "-tags", "CGO_ENABLED", "GOEXPERIMENT", "GOARCH", "GOOS":
			fmt.Fprintf(h, "%s=%s\x00", setting.Key, setting.Value)
		}
	}
	deps := make([]*debug.Module, len(info.Deps))
	copy(deps, info.Deps)
	sort.Slice(deps, func(i, j int) bool { return deps[i].Path < deps[j].Path })
	for _, dep := range deps {
		fmt.Fprintf(h, "%s %s %s\x00", dep.Path, dep.Version, dep.Sum)
	}
	return fmt.Sprintf("%s-%x", derivedCacheParserVersion, h.Sum(nil)[:16]), nil
})

// executableIdentity is the pre-2026-10 digest of the running binary, kept as
// the fallback so an unusual link degrades to the old behaviour, not to a
// possibly stale cache.
func executableIdentity() (string, error) {
	p, err := os.Executable()
	if err != nil {
		return "", err
	}
	f, err := os.Open(p)
	if err != nil {
		return "", err
	}
	defer f.Close()
	h := sha256.New()
	if _, err = io.Copy(h, f); err != nil {
		return "", err
	}
	return fmt.Sprintf("%x", h.Sum(nil)), nil
}

// PVFCacheIdentity reports the identity the nine derived cache classes are keyed
// with. It exists so "why did this boot re-derive everything" can be answered
// from two binaries instead of from guesswork.
func PVFCacheIdentity() (string, error) { return derivedParserIdentity() }

// shortIdentity trims a cache identity for log lines: enough to tell two
// identities apart when someone asks why a boot re-derived everything.
func shortIdentity(id string) string {
	if len(id) <= 20 {
		return id
	}
	return id[:20] + "…"
}

func derivedPath(dir string, key [32]byte) string {
	return filepath.Join(dir, fmt.Sprintf("joint-items-%x.pvfc", key))
}

var itemCacheFormat = derivedcache.Format{Magic: derivedCacheMagic, PackedLimit: maxDerivedPacked, RawLimit: maxDerivedRaw}

func loadDerived(path string, key [32]byte, decode func(*json.Decoder) error) (bool, error) {
	return derivedcache.Load(path, key, itemCacheFormat, func(r io.Reader) error {
		d := json.NewDecoder(r)
		if err := decode(d); err != nil {
			return err
		}
		var extra any
		if err := d.Decode(&extra); err != io.EOF {
			return fmt.Errorf("derived cache trailing or damaged content: %v", err)
		}
		return nil
	})
}

func saveDerived(path string, key [32]byte, encode func(*json.Encoder) error) error {
	return derivedcache.Save(path, key, itemCacheFormat, func(w io.Writer) error { return encode(json.NewEncoder(w)) })
}
