package characters

import (
	"bytes"
	"crypto/sha256"
	"encoding/binary"
	"fmt"
	"os"
	"testing"
	"time"
)

func TestCNSelectLayoutAgainstNativeReadOffsets(t *testing.T) {
	p, e := SelectSuccess(Role{ID: 9, CreatedAt: "2026-09-12T11:47:57Z", Fatigue: 156})
	if e != nil {
		t.Fatal(e)
	}
	// Offsets counted from native read calls, including the nested four-field
	// loop and tutorial reader. The DFO shape is one byte shorter at the tail.
	if len(p) != 241 {
		t.Fatalf("CN expects 241 bytes with empty lists: %d", len(p))
	}
	if p[0] != 1 || binary.LittleEndian.Uint16(p[9:]) != 9 || binary.LittleEndian.Uint16(p[13:]) != 156 {
		t.Fatal("identity/fatigue offset")
	}
	for off := 22; off < 202; off += 6 {
		if binary.LittleEndian.Uint16(p[off:]) != 65535 {
			t.Fatal("missing empty-quest sentinel")
		}
	}
	if p[236] != 0 || binary.LittleEndian.Uint32(p[237:]) != 0 {
		t.Fatal("CN premium flag / final list shifted")
	}
}

func TestSelectionProjectsOnlyLastStableOwnedGuideFlag(t *testing.T) {
	p, e := SelectSuccess(Role{ID: 9, CreatedAt: "2026-09-12T11:47:57Z", Fatigue: 156, TutorialFlags: []byte{1, 30, 31, 36, 38}})
	if e != nil {
		t.Fatal(e)
	}
	if len(p) != 242 || p[227] != 1 || p[228] != 31 {
		t.Fatalf("guide flag insertion %d: %x", len(p), p[222:])
	}
}

func TestCompletedTutorialSelectionDoesNotInventStage31(t *testing.T) {
	p, e := SelectSuccess(Role{ID: 9, CreatedAt: "2026-09-12T11:47:57Z", Fatigue: 156})
	if e != nil {
		t.Fatal(e)
	}
	if len(p) != 241 || p[227] != 0 {
		t.Fatalf("empty persisted guide state changed: %d %x", len(p), p[222:])
	}
}

func TestUnstableGuideFlagsRemainStoredButAreNotProjected(t *testing.T) {
	p, e := SelectSuccess(Role{ID: 9, CreatedAt: "2026-09-12T11:47:57Z", Fatigue: 156, TutorialFlags: []byte{1, 30}})
	if e != nil {
		t.Fatal(e)
	}
	if len(p) != 241 || p[227] != 0 {
		t.Fatalf("unsafe guide flags reached selection wire: %d %x", len(p), p[222:])
	}
}

func TestRole9SelectionMatchesLastStableV56Capture(t *testing.T) {
	p, err := SelectSuccess(Role{
		ID:            9,
		CreatedAt:     "2026-09-13T07:41:20.3280831Z",
		FatigueUsed:   12,
		Fatigue:       156,
		TutorialFlags: []byte{1, 30, 31, 36, 38, 66},
	})
	if err != nil {
		t.Fatal(err)
	}
	want, err := os.ReadFile("testdata/role9-v56-selection.bin")
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(p, want) {
		t.Fatalf("selection diverged from stable v56 capture: got=%d want=%d", len(p), len(want))
	}
}

// The earlier static 222-byte vector was disproved by live run5 Frida value
// tracing. This pins the corrected 241-byte wire layout: one framework status
// byte followed by the 240 bytes consumed by the real CMD4 handler.
func TestSelectSuccess565MatchesLiveCorrectedWireLayout(t *testing.T) {
	r := Role{ID: 1, CreatedAt: time.Unix(0x6B292CE3, 0).UTC().Format(time.RFC3339Nano), Fatigue: 156}
	p, e := SelectSuccess565(r)
	if e != nil {
		t.Fatal(e)
	}
	if len(p) != 241 {
		t.Fatalf("selection565 length=%d want241", len(p))
	}
	if got := fmt.Sprintf("%x", sha256.Sum256(p)); got != "2e6e4399826b8a5a237a58d16ae57a7b11b2e77c222f5e702b90d6abee3ad0a2" {
		t.Fatalf("selection565 differs from live-corrected layout: sha256=%s", got)
	}
	if p[0] != 1 || binary.LittleEndian.Uint32(p[1:]) != 0 || binary.LittleEndian.Uint32(p[5:]) != 0x6B292CE3 ||
		binary.LittleEndian.Uint16(p[9:]) != 1 || binary.LittleEndian.Uint16(p[11:]) != 0 ||
		binary.LittleEndian.Uint16(p[13:]) != 156 || binary.LittleEndian.Uint16(p[15:]) != 0 ||
		p[17] != 0 || binary.LittleEndian.Uint32(p[18:]) != 0 {
		t.Fatal("selection565 fixed offsets")
	}
	for off := 22; off < 202; off += 6 {
		if binary.LittleEndian.Uint16(p[off:]) != 0xffff || binary.LittleEndian.Uint32(p[off+2:]) != 0 {
			t.Fatalf("selection565 empty quest slot at %d", off)
		}
	}
	if !bytes.Equal(p[202:], make([]byte, 39)) {
		t.Fatal("selection565 empty-list tail")
	}
}

func TestSelectSuccess565RejectsInvalidInput(t *testing.T) {
	valid := "2026-09-12T11:47:57Z"
	for _, r := range []Role{{ID: 0, CreatedAt: valid}, {ID: 65535, CreatedAt: valid}, {ID: 1, CreatedAt: "bad"}} {
		if _, e := SelectSuccess565(r); e == nil {
			t.Fatalf("invalid role accepted: %+v", r)
		}
	}
}

func TestSelectSuccess565CompletedCarriesAllTutorialFlags(t *testing.T) {
	r := Role{ID: 2, CreatedAt: time.Unix(0x6B292CE3, 0).UTC().Format(time.RFC3339Nano), Fatigue: 156}
	fresh, err := SelectSuccess565Completed(r, false)
	if err != nil {
		t.Fatal(err)
	}
	legacyFresh, err := SelectSuccess565(r)
	if err != nil || !bytes.Equal(fresh, legacyFresh) || len(fresh) != 241 {
		t.Fatal("incomplete role selection changed")
	}
	completed, err := SelectSuccess565Completed(r, true)
	if err != nil {
		t.Fatal(err)
	}
	if len(completed) != 241+78 {
		t.Fatalf("completed selection length=%d want=%d", len(completed), 241+78)
	}
	if !bytes.Equal(completed[:227], fresh[:227]) {
		t.Fatal("completed selection changed prefix/context/flag-count position")
	}
	if completed[226] != 0 || completed[227] != 78 {
		t.Fatalf("completed flags prefix=%d count=%d", completed[226], completed[227])
	}
	for i := 0; i < 78; i++ {
		if completed[228+i] != byte(i) {
			t.Fatalf("completed tutorial flag[%d]=%d", i, completed[228+i])
		}
	}
	if !bytes.Equal(completed[306:], make([]byte, 13)) {
		t.Fatal("completed selection options/last-slots/extensions are not the preserved zero tail")
	}
}
