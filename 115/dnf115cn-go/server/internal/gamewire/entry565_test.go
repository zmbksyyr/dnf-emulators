package gamewire

import (
	"bytes"
	"crypto/sha256"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"encoding/binary"
	"encoding/hex"
	"fmt"
	"testing"
)

var entry565SwordmanAttributes = map[string]float32{
	"[attack speed]": 850, "[cast speed]": 700, "[dark resistance]": 20,
	"[hit recovery]": 600, "[hp max]": 520, "[inventory limit]": 48000,
	"[jump power]": 430, "[light resistance]": -20, "[magical attack]": 98.5,
	"[magical defense]": 98.5, "[move speed]": 850, "[mp max]": 480,
	"[mp regen speed]": 50, "[physical attack]": 101.5,
	"[physical defense]": 101.5, "[weight]": 50000,
}

// Digests pin the live-probed layouts. CMD4's digest was corrected by run5/6
// (241 bytes); actor_basic's by run7 (457 bytes). The older static vectors in
// newclient-entry-reverse undercounted both nested reader tails.
func TestEntry565StructuralVectorsMatchIndependentDigests(t *testing.T) {
	basic, e := UserInfoBasic565(1, "LocalTest", 0, 0, 1)
	if e != nil {
		t.Fatal(e)
	}
	if len(basic) != actorBasic565Len {
		t.Fatalf("actor_basic565 length=%d want%d", len(basic), actorBasic565Len)
	}
	if got := fmt.Sprintf("%x", sha256.Sum256(basic)); got != "3234e71ba78135fbef47b05b9de130a98ee960a2baf45895b16f1a1899660f9d" {
		t.Fatalf("actor_basic565 diagnostic profile layout changed: sha256=%s", got)
	}
	if !IsEntry565ActorBasic(basic) || binary.LittleEndian.Uint16(basic[183:]) != 1 {
		t.Fatal("actor_basic565 identity offsets")
	}
	if !bytes.Equal(basic[5:183], make([]byte, 178)) || binary.LittleEndian.Uint32(basic[185:]) != 9 ||
		string(basic[189:198]) != "LocalTest" || basic[198] != 0 || basic[199] != 0 || basic[200] != 1 {
		t.Fatal("actor_basic565 zero-placeholder invariant changed")
	}

	detail, e := UserInfoAddition565(1, entry565SwordmanAttributes)
	if e != nil {
		t.Fatal(e)
	}
	if got := fmt.Sprintf("%x", sha256.Sum256(detail)); got != "845dbec43a1e34615ceda48efa7edd3ac406586aa27c48aa84de5b34af8a1797" {
		t.Fatalf("actor_detail565 stats layout changed: sha256=%s", got)
	}
	if !IsEntry565ActorDetail(detail) || binary.LittleEndian.Uint16(detail[257:]) != 1 {
		t.Fatal("actor_detail565 identity offsets")
	}
	state, _ := hex.DecodeString(townStatsState565Hex)
	stats, e := PackedStats(entry565SwordmanAttributes)
	if e != nil {
		t.Fatal(e)
	}
	if !bytes.Equal(detail[5:257], state) || !bytes.Equal(detail[271:358], stats[:87]) {
		t.Fatal("actor_detail565 captured state or real combat stats changed")
	}
	if binary.LittleEndian.Uint32(detail[267:]) != 87 ||
		!bytes.Equal(detail[259:267], make([]byte, 8)) ||
		!bytes.Equal(detail[358:ActorDetail565EquipmentOffset+15], make([]byte, ActorDetail565EquipmentOffset+15-358)) {
		t.Fatal("actor_detail565 experience, combat length or empty equipment section changed")
	}
	if detail[actorDetail565SkillPageIndexOffset] != 255 ||
		detail[ActorDetail565EquipmentOffset+15+20] != 0 ||
		!bytes.Equal(detail[ActorDetail565EquipmentOffset+15+149:], make([]byte, actorDetail565Len-(ActorDetail565EquipmentOffset+15+149))) {
		t.Fatal("actor_detail565 empty skill-page tail shape changed")
	}
	if _, e := UserInfoBasic565(0, "LocalTest", 0, 0, 1); e == nil {
		t.Fatal("zero actor accepted in basic565")
	}
	if _, e := UserInfoAddition565(65535, entry565SwordmanAttributes); e == nil {
		t.Fatal("sentinel actor accepted in detail565")
	}
}

func TestUserInfoAddition565PublishesTwoSkillPages(t *testing.T) {
	trees := [2][]Skill{
		{{ID: 169, Level: 1, Slot: 0}, {ID: 179, Level: 7, Slot: 14}},
		{{ID: 46, Level: 2, Slot: 1}},
	}
	detail, err := UserInfoAddition565(1, entry565SwordmanAttributes, trees)
	if err != nil {
		t.Fatal(err)
	}
	if len(detail) != actorDetail565Len {
		t.Fatalf("len=%d want %d", len(detail), actorDetail565Len)
	}
	const tail = 5 + 369
	if !bytes.Equal(detail[tail:tail+19], make([]byte, 19)) || detail[tail+19] != 255 {
		t.Fatal("actor_detail565 skill page index is not 255 after 19 preserved bytes")
	}
	off := tail + 20
	for page, skills := range trees {
		if int(detail[off]) != len(skills) {
			t.Fatalf("page %d count=%d want %d", page, detail[off], len(skills))
		}
		off++
		for _, skill := range skills {
			if gotID := binary.LittleEndian.Uint16(detail[off:]); gotID != skill.ID || detail[off+2] != skill.Level {
				t.Fatalf("page %d skill at %d: id=%d level=%d want id=%d level=%d", page, off, gotID, detail[off+2], skill.ID, skill.Level)
			}
			off += 3
		}
		if !bytes.Equal(detail[off:off+53], make([]byte, 53)) {
			t.Fatalf("page %d 53-byte extension is not zero-filled", page)
		}
		off += 53
	}
	if !bytes.Equal(detail[off:off+21], make([]byte, 21)) ||
		!bytes.Equal(detail[off+21:], make([]byte, actorDetail565Len-(off+21))) {
		t.Fatal("actor_detail565 skill footer or trailing padding changed")
	}
}

func TestEntry565ActorNamespaceUsesNewOffsetsWithoutMutation(t *testing.T) {
	basic, _ := UserInfoBasic565(7, "LocalTest", 0, 0, 1)
	detail, _ := UserInfoAddition565(7, entry565SwordmanAttributes)
	for _, tc := range []struct {
		name         string
		body         []byte
		serverOffset int
	}{
		{"basic", basic, 3},
		{"detail", detail, 3},
	} {
		before := append([]byte(nil), tc.body...)
		got, e := WithActorChannel565(tc.body, 9, 22)
		if e != nil {
			t.Fatalf("%s: %v", tc.name, e)
		}
		if !bytes.Equal(tc.body, before) {
			t.Fatalf("%s: caller body mutated", tc.name)
		}
		if got[tc.serverOffset] != 9 || got[tc.serverOffset+1] != 22 {
			t.Fatalf("%s: namespace not written at @%d/@%d", tc.name, tc.serverOffset, tc.serverOffset+1)
		}
		expected := append([]byte(nil), before...)
		expected[tc.serverOffset], expected[tc.serverOffset+1] = 9, 22
		if !bytes.Equal(got, expected) {
			t.Fatalf("%s: changed bytes outside namespace", tc.name)
		}
	}
	if _, e := WithActorChannel565(basic, 256, 22); e == nil {
		t.Fatal("truncating namespace accepted")
	}
	if _, e := WithActorChannel565(detail[:actorDetail565Len-1], 9, 22); e == nil {
		t.Fatal("short detail565 accepted")
	}
}

func TestLegacyOffsetPatchersRefuseEntry565Bodies(t *testing.T) {
	basic, _ := UserInfoBasic565(1, "LocalTest", 0, 0, 1)
	if _, e := BasicWithEquipment(basic, "LocalTest", []characters.Item{{Space: 3, Slot: 12, Template: 101010912}}); e == nil {
		t.Fatal("legacy appearance splice accepted 56.5 actor_basic")
	}
	if _, e := WithExpertJob(basic, catalog.ExpertInitial{Type: 4, Experience: 133}); e == nil {
		t.Fatal("legacy expert-job splice accepted 56.5 actor_basic")
	}
}
