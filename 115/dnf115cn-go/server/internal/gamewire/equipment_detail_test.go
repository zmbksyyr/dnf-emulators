package gamewire

import (
	"bytes"
	"dnflocal/internal/characters"
	"encoding/binary"
	"testing"
)

func TestEquipmentDetailSectionMixedNativeBoundaries(t *testing.T) {
	rows := []SpaceRow{
		{Record: EquipmentRecord(3, 412500081, 0), TableTypeAtMostEleven: true},
		{Record: EquipmentRecord(8, 412580072, 0), TableTypeAtMostEleven: true},
		{Record: EquipmentRecord(12, 101010373, 20)},
	}
	b, err := EquipmentDetailSection(rows)
	if err != nil {
		t.Fatal(err)
	}
	if len(b) != 433 || b[0] != 3 {
		t.Fatalf("mixed section: bytes=%d count=%d", len(b), b[0])
	}
	for i, offset := range []int{1, 143, 285} {
		if b[offset] != byte(binary.LittleEndian.Uint16(rows[i].Record[:2])) || binary.LittleEndian.Uint32(b[offset+1:]) != binary.LittleEndian.Uint32(rows[i].Record[2:6]) {
			t.Fatalf("lost row %d", i)
		}
	}
}

func TestEquipmentDetailPreservesMagicSealTriples(t *testing.T) {
	item := characters.Item{Slot: 12, Template: 101010373, Durability: 20, RandomOptionCount: 1,
		RandomOptionTypes: [3]byte{27}, RandomOptionValue1: [3]byte{1}, RandomOptionValue2: [3]byte{11}}
	b, err := EquipmentDetailSection([]SpaceRow{{Record: StoredItemRecord(item)}})
	if err != nil {
		t.Fatal(err)
	}
	// Gear +48 count; +49..51 triple; +52 selector; +53 no-selection.
	if len(b) != 154 || b[49] != 1 || b[50] != 27 || b[51] != 1 || b[52] != 11 || b[53] != 0 || b[54] != 255 {
		t.Fatalf("magic seal lost: bytes=%d data=%x", len(b), b[49:55])
	}
}

func TestEquipmentDetailRejectsLossyFields(t *testing.T) {
	for _, off := range []int{13, 0x16, 0x38, 0x53, 0x60, 211} {
		r := EquipmentRecord(12, 101010373, 20)
		r[off] = 1
		if _, err := EquipmentDetailSection([]SpaceRow{{Record: r}}); err == nil {
			t.Fatalf("silently dropped record +%x", off)
		}
	}
}

func TestEquipmentDetailProjectsGrowthFieldsAndRefreshesActorDetail(t *testing.T) {
	state := make([]byte, 212)
	binary.LittleEndian.PutUint16(state[0:2], 14)
	binary.LittleEndian.PutUint32(state[2:6], 100050240)
	state[10] = 3
	binary.LittleEndian.PutUint32(state[14:18], 0)
	state[18] = 0
	state[19] = 3
	binary.LittleEndian.PutUint16(state[20:22], 5)
	item := characters.Item{ID: 35, Space: 3, Slot: 14, Template: 100050240, Durability: 60, State: state}
	rec := StoredItemRecord(item)
	if rec[10]&0x1f != 3 || rec[19] != 3 || binary.LittleEndian.Uint16(rec[20:22]) != 5 {
		t.Fatalf("stored record growth = rein %d type %d value %d", rec[10]&0x1f, rec[19], binary.LittleEndian.Uint16(rec[20:22]))
	}
	rows := []SpaceRow{{Record: rec}}
	section, err := EquipmentDetailSection(rows)
	if err != nil {
		t.Fatalf("EquipmentDetailSection growth row: %v", err)
	}
	if len(section) != 149 || section[0] != 1 {
		t.Fatalf("section len=%d count=%d, want 149/1", len(section), section[0])
	}
	head := section[1:41]
	if head[0] != 14 || binary.LittleEndian.Uint32(head[1:5]) != 100050240 {
		t.Fatalf("head identity changed: slot=%d template=%d", head[0], binary.LittleEndian.Uint32(head[1:5]))
	}
	if head[37] != 3 || binary.LittleEndian.Uint16(head[38:40]) != 5 {
		t.Fatalf("projected worn prefix type=%d value=%d, want 3/5", head[37], binary.LittleEndian.Uint16(head[38:40]))
	}
	base, err := UserInfoAddition565(10, map[string]float32{"[hp max]": 520, "[mp max]": 480})
	if err != nil {
		t.Fatal(err)
	}
	body, err := RefreshActorDetail565(base, 10, 42, rows)
	if err != nil {
		t.Fatalf("RefreshActorDetail565 growth row: %v", err)
	}
	if !IsEntry565ActorDetail(body) {
		t.Fatal("refreshed actor_detail565 rejected after growth row")
	}
	off := ActorDetail565EquipmentOffset
	if body[off] != 1 || !bytes.Equal(body[off+1:off+41], head) {
		t.Fatalf("refreshed actor_detail head differs at offset %d", off)
	}
	bad := rec
	binary.LittleEndian.PutUint32(bad[14:18], 0xffffffff)
	if _, err := EquipmentDetailSection([]SpaceRow{{Record: bad}}); err == nil {
		t.Fatal("invalid growth card 0xffffffff accepted")
	}
}

func TestEquipmentDetailProjectsForgingLevel(t *testing.T) {
	base := EquipmentRecord(12, 401040095, 48)
	base[10] = 3 // reinforcement must survive untouched
	binary.LittleEndian.PutUint32(base[14:18], 0x04030201)
	base[19] = 3
	binary.LittleEndian.PutUint16(base[20:22], 5)

	for _, tc := range []struct {
		name       string
		options    bool
		tailOffset int // section index of tail[0]
	}{
		{"ordinary", false, 1 + 40 + 8 + 1},
		{"magic option", true, 1 + 40 + 8 + 1 + 3 + 2},
	} {
		t.Run(tc.name, func(t *testing.T) {
			zero := base
			if tc.options {
				zero[0x47] = 1
				zero[0x48], zero[0x4b], zero[0x4e] = 27, 1, 11
				zero[0x51], zero[0x52] = 0, 0xff
			}
			forged := zero
			forged[87] = 8
			a, err := EquipmentDetailSection([]SpaceRow{{Record: zero}})
			if err != nil {
				t.Fatalf("state[87]=0 rejected: %v", err)
			}
			b, err := EquipmentDetailSection([]SpaceRow{{Record: forged}})
			if err != nil {
				t.Fatalf("state[87]=8 rejected: %v", err)
			}
			if len(a) != len(b) || len(b) != 149+5*boolInt(tc.options) {
				t.Fatalf("section lengths zero=%d forged=%d options=%v", len(a), len(b), tc.options)
			}
			diffs := 0
			for i := range a {
				if a[i] == b[i] {
					continue
				}
				diffs++
				if i != tc.tailOffset || b[i] != 8 || a[i] != 0 {
					t.Fatalf("unexpected difference at section[%d]: %02x -> %02x", i, a[i], b[i])
				}
			}
			if diffs != 1 {
				t.Fatalf("state[87] projection changed %d bytes, want 1 (offset %d)", diffs, tc.tailOffset)
			}
			head := b[1:41]
			if head[37] != 3 || binary.LittleEndian.Uint16(head[38:40]) != 5 {
				t.Fatalf("growth prefix regressed: type=%d value=%d", head[37], binary.LittleEndian.Uint16(head[38:40]))
			}
			if tc.options && (b[49] != 1 || b[50] != 27 || b[51] != 1 || b[52] != 11 || b[53] != 0 || b[54] != 0xff) {
				t.Fatalf("magic-seal bytes regressed: %x", b[49:55])
			}
		})
	}
}

func boolInt(v bool) int {
	if v {
		return 1
	}
	return 0
}
