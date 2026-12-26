package gamewire

import (
	"bytes"
	"dnflocal/internal/characters"
	"testing"
)

func TestActorIdentityMatchesBootstrapAcrossEntryAndRefresh(t *testing.T) {
	basic, e := UserInfoBasic(10, "ca666", 11, 0, 19, 0)
	if e != nil {
		t.Fatal(e)
	}
	detail, e := UserInfoAddition(10, make([]byte, 91), [2][]Skill{})
	if e != nil {
		t.Fatal(e)
	}
	roster, e := characters.List([]characters.Role{{ID: 10, Name: "ca666", Profession: 11, Level: 19}})
	if e != nil {
		t.Fatal(e)
	}
	for _, p := range [][]byte{basic, detail, roster} {
		before := append([]byte(nil), p...)
		got, e := WithActorChannel(p, 1, 10)
		if e != nil {
			t.Fatal(e)
		}
		offset := 3
		if p[0] == 2 {
			offset = 1
		}
		if got[offset] != 1 || got[offset+1] != 10 {
			t.Fatalf("mode%d identity=%x", p[0], got[:5])
		}
		if !bytes.Equal(p, before) {
			t.Fatal("mutated shared snapshot")
		}
		expected := append([]byte(nil), before...)
		expected[offset] = 1
		expected[offset+1] = 10
		if !bytes.Equal(got, expected) {
			t.Fatal("changed unrelated fields")
		}
	}
	if _, e := WithActorChannel(basic, 1, 256); e == nil {
		t.Fatal("byte truncation accepted")
	}
	if _, e := WithActorChannel([]byte{0, 2, 0, 0, 0}, 1, 10); e == nil {
		t.Fatal("unsupported multi-actor accepted")
	}
	if _, e := WithActorChannel([]byte{1}, 1, 10); e == nil {
		t.Fatal("short accepted")
	}
}
