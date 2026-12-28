package modkit

import (
	"encoding/binary"
	"os"
	"path/filepath"
	"sort"
	"testing"
)

// Reproduce the client's two lookup gates, without using pvfPathIndex.
func nativeLookupTest(t *testing.T, archive, path string) bool {
	t.Helper()
	v, closeSrc, err := openPVFView(archive)
	if err != nil {
		t.Fatal(err)
	}
	defer closeSrc()
	f, err := os.Open(archive)
	if err != nil {
		t.Fatal(err)
	}
	defer f.Close()
	h := make([]byte, v.hashSize)
	if _, err = f.ReadAt(h, v.hashOff); err != nil {
		t.Fatal(err)
	}
	pvfDecryptProtected("HSrm", h)
	n := int(binary.LittleEndian.Uint32(h))
	at := 4 + 8*n
	m := int(binary.LittleEndian.Uint32(h[at:]))
	ids := make([]uint32, m)
	for i := range ids {
		ids[i] = binary.LittleEndian.Uint32(h[at+4+4*i:])
	}
	find := func(s string) (uint32, bool) {
		i := sort.Search(len(ids), func(i int) bool { return pvfUTF16Compare(v.resolve(int(ids[i])), s) >= 0 })
		if i == len(ids) || v.resolve(int(ids[i])) != s {
			return 0, false
		}
		return ids[i], true
	}
	dir, name := pvfSplitPath(path)
	nameID, ok := find(name)
	if !ok {
		return false
	}
	dirID := uint32(0xffffffff)
	if dir != "" {
		dirID, ok = find(dir)
		if !ok {
			return false
		}
	}
	key := uint64(dirID)<<32 | uint64(nameID)
	for i := 0; i < n; i++ {
		if binary.LittleEndian.Uint64(h[4+8*i:]) == key {
			for r := 0; r < v.fileCount; r++ {
				if binary.LittleEndian.Uint64(v.table[r*24:]) == key {
					return true
				}
			}
		}
	}
	return false
}

func TestNativeIndexRepairsLegacyAndIndexesNewFiles(t *testing.T) {
	src := pvfFixture(t)
	if nativeLookupTest(t, src, "Dir/a.stk") {
		t.Fatal("legacy fixture unexpectedly has native index")
	}
	dst := filepath.Join(t.TempDir(), "indexed.pvf")
	_, err := ApplyPVFEdits(src, dst, []PVFEdit{{Path: "skill/atpriest/tension.skl", Cells: []byte{0, 1, 0, 0, 0}}, {Path: "skill/atpriest/other.skl", Cells: []byte{0, 2, 0, 0, 0}}, {Path: "root.etc", Cells: []byte{0, 1, 0, 0, 0}}})
	if err != nil {
		t.Fatal(err)
	}
	for _, p := range []string{"Dir/a.stk", "Dir/b.stk", "skill/atpriest/tension.skl", "skill/atpriest/other.skl", "root.etc"} {
		if !nativeLookupTest(t, dst, p) {
			t.Fatalf("native lookup fails: %s", p)
		}
	}
	if nativeLookupTest(t, dst, "skill/atpriest/missing.skl") {
		t.Fatal("missing path accepted")
	}
	again := filepath.Join(t.TempDir(), "again.pvf")
	if _, err = ApplyPVFEdits(dst, again, []PVFEdit{{Path: "skill/atpriest/tension.skl", Cells: []byte{0, 3, 0, 0, 0}}}); err != nil {
		t.Fatal(err)
	}
	a, ca, err := openPVFView(dst)
	if err != nil {
		t.Fatal(err)
	}
	defer ca()
	b, cb, err := openPVFView(again)
	if err != nil {
		t.Fatal(err)
	}
	defer cb()
	if a.hashSize != b.hashSize {
		t.Fatal("cover-only update grew native index")
	}
	if !nativeLookupTest(t, again, "skill/atpriest/tension.skl") {
		t.Fatal("cover broke native lookup")
	}
}
