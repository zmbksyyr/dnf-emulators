package modkit

import (
	"bytes"
	"encoding/binary"
	"path/filepath"
	"testing"
)

func TestPVFTreeTypedPackageReadAndApply(t *testing.T) {
	manifest := map[string]any{
		"schema": 2, "id": "test.typed-tree", "version": "1.0.0", "name": "typed tree",
		"permissions": []string{"pvf.merge"},
		"layers":      map[string]any{"pvf": map[string]any{"ops": []map[string]any{{"kind": "tree"}}}},
	}
	text := []byte{'k', 0, '>', 0, 0x73, 0x59, 0, 0}
	cells := []byte{6, 0, 0, 0, 0}
	zipPath := buildModZip(t, manifest, []pkgFile{
		{"pvf/String/Skill.uv.str", text},
		{"pvf/String/Skill.uv.str.datatype", []byte("3\n")},
		{"pvf/Character/empty.ani.als", nil},
		{"pvf/Skill/test.skl", cells},
		{"pvf/Skill/test.skl.fixups", []byte("1\tline\\nnext\\tvalue\\\\n\n")},
	})
	pkg, err := OpenPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	defer pkg.Close()
	frags, err := PVFMembers(pkg)
	if err != nil || len(frags) != 3 {
		t.Fatalf("fragments = %v, %v", frags, err)
	}
	edits, err := ReadPVFEdits(pkg)
	if err != nil {
		t.Fatal(err)
	}
	for _, edit := range edits {
		if edit.Path == "Skill/test.skl" && (len(edit.PoolFixups) != 1 || edit.PoolFixups[0].Text != "line\nnext\tvalue\\n") {
			t.Fatalf("fixup changed: %+v", edit)
		}
	}
	out := filepath.Join(t.TempDir(), "typed.pvf")
	if _, err = ApplyPVFEdits(pvfFixture(t), out, edits); err != nil {
		t.Fatal(err)
	}
	got, ok := pvfReadEntryAt(t, out, "String/Skill.uv.str")
	if !ok || !bytes.Equal(got, text) {
		t.Fatal("UTF-16 payload changed")
	}
	v, closeSrc, err := openPVFView(out)
	if err != nil {
		t.Fatal(err)
	}
	defer closeSrc()
	idx := v.pvfPathIndex()["string/skill.uv.str"]
	if binary.LittleEndian.Uint32(v.table[idx*pvfFileItemSize+20:]) != 3 {
		t.Fatal("lost native data type")
	}
}

func TestPVFTreeRejectsInvalidDataTypeSidecars(t *testing.T) {
	for _, tc := range []struct{ name, owner, value string }{
		{"unsupported", "x.str", "4"}, {"zero", "x.str", "0"},
		{"malformed", "x.str", "three"}, {"orphan", "other.str", "3"},
		{"duplicate", "X.STR", "3"},
	} {
		t.Run(tc.name, func(t *testing.T) {
			files := []pkgFile{{"pvf/x.str", []byte{0, 0}}, {"pvf/" + tc.owner + ".datatype", []byte(tc.value)}}
			if tc.name == "duplicate" {
				files = append(files, pkgFile{"pvf/x.str.datatype", []byte("3")})
			}
			path := buildModZip(t, map[string]any{"id": "test.invalid-type", "version": "1.0.0", "name": "invalid"}, files)
			pkg, err := OpenPackage(path, false)
			if err != nil {
				t.Fatal(err)
			}
			defer pkg.Close()
			if _, err := ReadPVFEdits(pkg); err == nil {
				t.Fatal("accepted invalid datatype")
			}
		})
	}
}
