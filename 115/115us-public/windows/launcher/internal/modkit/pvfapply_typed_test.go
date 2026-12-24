package modkit

import (
	"bytes"
	"encoding/binary"
	"os"
	"path/filepath"
	"testing"
	"unicode/utf16"
)

func TestApplyPVFEditsScriptStringsHavePersistentWideStorage(t *testing.T) {
	src := pvfFixture(t)
	dst := filepath.Join(t.TempDir(), "persistent.pvf")
	// More than the native converter's ten TLS buffers: a retained narrow
	// path must not become a later script tag after repeated resolutions.
	texts := []string{"ATPriest/Tension.skl", "[name]", "女蓝拳", "[pvp]",
		"a.ani", "b.ani", "c.ani", "d.ani", "e.ani", "f.ani", "g.ani", "h.ani"}
	cells := make([]byte, 5*len(texts))
	var fixups []PVFPoolFixup
	for i, s := range texts {
		cells[i*5] = 6
		fixups = append(fixups, PVFPoolFixup{Offset: i*5 + 1, Text: s})
	}
	if _, err := ApplyPVFEdits(src, dst, []PVFEdit{{Path: "skill/paths.lst", Cells: cells, PoolFixups: fixups}}); err != nil {
		t.Fatal(err)
	}
	raw, ok := pvfReadEntryAt(t, dst, "skill/paths.lst")
	if !ok {
		t.Fatal("missing script")
	}
	v, closeSrc, err := openPVFView(dst)
	if err != nil {
		t.Fatal(err)
	}
	defer closeSrc()
	for i, want := range texts {
		magic := int(int32(binary.LittleEndian.Uint32(raw[i*5+1:])))
		if magic&1 == 0 {
			t.Fatalf("script string %q uses temporary narrow conversion storage", want)
		}
		if got := v.resolve(magic); got != want {
			t.Fatalf("script string: got %q, want %q", got, want)
		}
	}
}

func TestApplyPVFEditsLocalizationAndEmptyLayers(t *testing.T) {
	src := pvfFixture(t)
	original, err := os.ReadFile(src)
	if err != nil {
		t.Fatal(err)
	}
	text := func(s string) []byte {
		units := utf16.Encode([]rune(s))
		data := make([]byte, len(units)*2)
		for i, u := range units {
			binary.LittleEndian.PutUint16(data[i*2:], u)
		}
		return data
	}
	first := filepath.Join(t.TempDir(), "first.pvf")
	want := text("fi115_name>女蓝拳\r\n")
	_, err = ApplyPVFEdits(src, first, []PVFEdit{
		{Path: "String/Skill.uv.str", DataType: 3, Cells: want},
		{Path: "Character/empty.ani.als", Cells: nil},
	})
	if err != nil {
		t.Fatal(err)
	}
	for _, p := range []string{"String/Skill.uv.str", "Character/empty.ani.als"} {
		got, ok := pvfReadEntryAt(t, first, p)
		if !ok {
			t.Fatalf("missing %s", p)
		}
		if p == "String/Skill.uv.str" && !bytes.Equal(got, want) {
			t.Fatal("localization body changed")
		}
		if p == "Character/empty.ani.als" && len(got) != 0 {
			t.Fatal("empty layers were fabricated")
		}
	}
	second := filepath.Join(t.TempDir(), "second.pvf")
	want = append(want, text("fi115_more>追加\r\n")...)
	_, err = ApplyPVFEdits(first, second, []PVFEdit{{Path: "String/Skill.uv.str", DataType: 3, Cells: want}})
	if err != nil {
		t.Fatal(err)
	}
	got, ok := pvfReadEntryAt(t, second, "String/Skill.uv.str")
	if !ok || !bytes.Equal(got, want) {
		t.Fatal("covered text changed")
	}
	v, closeSrc, err := openPVFView(second)
	if err != nil {
		t.Fatal(err)
	}
	idx := v.pvfPathIndex()["string/skill.uv.str"]
	typ := binary.LittleEndian.Uint32(v.table[idx*pvfFileItemSize+20:])
	closeSrc()
	if typ != 3 {
		t.Fatalf("text data type = %d", typ)
	}
	_, err = ApplyPVFEdits(second, filepath.Join(t.TempDir(), "invalid.pvf"), []PVFEdit{{Path: "String/Skill.uv.str", Cells: make([]byte, 5)}})
	if err == nil {
		t.Fatal("accepted type conversion")
	}
	after, err := os.ReadFile(src)
	if err != nil || !bytes.Equal(original, after) {
		t.Fatal("original archive changed")
	}
}

func TestApplyPVFEditsRejectsInvalidTypedBodies(t *testing.T) {
	src := pvfFixture(t)
	for _, edit := range []PVFEdit{
		{Path: "x.skl", Cells: nil},
		{Path: "x.str", DataType: 3, Cells: []byte{1}},
		{Path: "x.str", DataType: 3, Cells: []byte{1, 0}, PoolFixups: []PVFPoolFixup{{Offset: 1, Text: "x"}}},
		{Path: "x.bin", DataType: 4, Cells: make([]byte, 5)},
	} {
		out := filepath.Join(t.TempDir(), "invalid.pvf")
		if _, err := ApplyPVFEdits(src, out, []PVFEdit{edit}); err == nil {
			t.Fatalf("accepted %+v", edit)
		}
		if _, err := os.Stat(out); !os.IsNotExist(err) {
			t.Fatal("invalid output exists")
		}
	}
}
