package gamewire

import (
	"bytes"
	"encoding/binary"
	"testing"
)

func TestRefreshActorDetail565PublishesXPAndCompleteWornSection(t *testing.T) {
	attrs := map[string]float32{"[hp max]": 520, "[mp max]": 480}
	base, err := UserInfoAddition565(10, attrs)
	if err != nil {
		t.Fatal(err)
	}
	before := append([]byte(nil), base...)
	rows := []SpaceRow{
		{Record: EquipmentRecord(3, 412500081, 0), TableTypeAtMostEleven: true},
		{Record: EquipmentRecord(10, 412600242, 0), TableTypeAtMostEleven: true},
		{Record: EquipmentRecord(12, 101010373, 20)},
	}
	wantSection, err := EquipmentDetailSection(rows)
	if err != nil {
		t.Fatal(err)
	}
	const xp uint64 = 0x1122334455667788
	got, err := RefreshActorDetail565(base, 10, xp, rows)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(base, before) {
		t.Fatal("refresh mutated its cached base template")
	}
	if !IsEntry565ActorDetail(got) {
		t.Fatal("refreshed variable-length actor_detail565 not recognized")
	}
	if len(got) != len(base)-15+len(wantSection) {
		t.Fatalf("refreshed len=%d want %d", len(got), len(base)-15+len(wantSection))
	}
	if !bytes.Equal(got[:259], base[:259]) {
		t.Fatal("252-byte state, actorID or outer envelope changed")
	}
	if binary.LittleEndian.Uint64(got[259:267]) != xp {
		t.Fatalf("XP at wire 259:267 = %d want %d", binary.LittleEndian.Uint64(got[259:267]), xp)
	}
	if !bytes.Equal(got[267:ActorDetail565EquipmentOffset], base[267:ActorDetail565EquipmentOffset]) {
		t.Fatal("combat block length or accepted 87-byte combat block changed")
	}
	if got[ActorDetail565EquipmentOffset] != byte(len(rows)) {
		t.Fatalf("equipment count=%d want %d", got[ActorDetail565EquipmentOffset], len(rows))
	}
	sectionStart := ActorDetail565EquipmentOffset
	sectionEnd := sectionStart + len(wantSection)
	if !bytes.Equal(got[sectionStart:sectionEnd], wantSection) {
		t.Fatal("worn section differs from complete EquipmentDetailSection rows")
	}
	if !bytes.Equal(got[sectionEnd:], base[5+369:]) {
		t.Fatal("tail after equipment section changed")
	}
	// Namespace stamping must still touch only actor envelope bytes 3 and 4;
	// the shifted variable-length tail must not confuse structural routing.
	stamped, err := WithActorChannel565(got, 9, 22)
	if err != nil {
		t.Fatal(err)
	}
	if stamped[3] != 9 || stamped[4] != 22 {
		t.Fatal("namespace not written at 56.5 actor_detail offsets")
	}
	if !bytes.Equal(stamped[:3], got[:3]) || !bytes.Equal(stamped[5:], got[5:]) {
		t.Fatal("namespace stamping changed bytes outside server/channel")
	}
}

func TestRefreshActorDetail565RejectsMismatchAndUnsafeRows(t *testing.T) {
	base, err := UserInfoAddition565(10, map[string]float32{"[hp max]": 520, "[mp max]": 480})
	if err != nil {
		t.Fatal(err)
	}
	if _, err := RefreshActorDetail565(base, 9, 0, nil); err == nil {
		t.Fatal("wrong actor accepted")
	}
	if _, err := RefreshActorDetail565(base[:len(base)-1], 10, 0, nil); err == nil {
		t.Fatal("truncated base accepted")
	}
	legacy, err := UserInfoAddition(10, make([]byte, 91), [2][]Skill{})
	if err != nil {
		t.Fatal(err)
	}
	if IsEntry565ActorDetail(legacy) {
		t.Fatal("legacy 55.9 body misidentified as 56.5 actor_detail")
	}
	if _, err := RefreshActorDetail565(legacy, 10, 0, nil); err == nil {
		t.Fatal("legacy base accepted by 565 refresh")
	}
	badRows := []SpaceRow{
		{Record: EquipmentRecord(12, 101010373, 20)},
		{Record: EquipmentRecord(12, 101010374, 20)},
	}
	if _, err := RefreshActorDetail565(base, 10, 0, badRows); err == nil {
		t.Fatal("duplicate worn slot accepted")
	}
	// A body carrying rows is output, not a baseline to append to repeatedly.
	once, err := RefreshActorDetail565(base, 10, 1, []SpaceRow{{Record: EquipmentRecord(12, 101010373, 20)}})
	if err != nil {
		t.Fatal(err)
	}
	if _, err := RefreshActorDetail565(once, 10, 2, nil); err == nil {
		t.Fatal("non-empty refreshed output accepted as an empty baseline")
	}
}

func TestRefreshActorDetail565ReplacesBothSkillPages(t *testing.T) {
	attrs := map[string]float32{"[hp max]": 520, "[mp max]": 480}
	oldTrees := [2][]Skill{
		{{ID: 169, Level: 1, Slot: 0}, {ID: 179, Level: 7, Slot: 14}},
		{{ID: 46, Level: 1, Slot: 1}},
	}
	newTrees := [2][]Skill{
		{{ID: 5, Level: 3, Slot: 3}, {ID: 190, Level: 2, Slot: 2}},
		{{ID: 511, Level: 4, Slot: 16}},
	}
	base, err := UserInfoAddition565(10, attrs, oldTrees)
	if err != nil {
		t.Fatal(err)
	}
	body, err := RefreshActorDetail565(base, 10, 99, nil, newTrees)
	if err != nil {
		t.Fatal(err)
	}
	// The refreshed tail must match a fresh builder using the new trees, not
	// the stale learned skills carried by the cached entry template.
	want, err := UserInfoAddition565(10, attrs, newTrees)
	if err != nil {
		t.Fatal(err)
	}
	gotTail := body[5+369:]
	wantTail := want[5+369:]
	if bytes.Equal(gotTail, base[5+369:]) {
		t.Fatal("refresh replayed the stale skill pages from the entry template")
	}
	if !bytes.Equal(gotTail, wantTail) {
		t.Fatal("refresh skill pages differ from current skill trees")
	}
	if gotTail[19] != 255 || gotTail[20] != 2 || binary.LittleEndian.Uint16(gotTail[21:23]) != 5 || gotTail[23] != 3 {
		t.Fatal("refresh lost active page index or new page-0 skills")
	}
	off := 21 + 6 + 53
	if gotTail[off] != 1 || binary.LittleEndian.Uint16(gotTail[off+1:off+3]) != 511 || gotTail[off+3] != 4 {
		t.Fatal("refresh lost new page-1 skills")
	}
	if _, err := RefreshActorDetail565(base, 10, 99, nil, [2][]Skill{{{ID: 0, Level: 1}}}); err == nil {
		t.Fatal("invalid zero-ID learned skill accepted")
	}
}
