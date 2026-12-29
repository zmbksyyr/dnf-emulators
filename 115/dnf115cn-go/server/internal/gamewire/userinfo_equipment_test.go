package gamewire

import (
	"bytes"
	"encoding/binary"
	"testing"
)

// 装备段 = `u8 条数 + 条数 × 142 字节 + 14 字节尾部`,行首是部位号、+1 是模板、+10 是耐久。
// 142 = 固定 40 + 两段空长度前缀块 8 + 尾部 94,包括两个嵌套读取器的 u16/u8。
func TestAvatarEquipmentSectionRowLayout(t *testing.T) {
	rows := []WornAvatar{
		{Part: 3, Template: 412500081, Instance: 41, Durability: 7},
		{Part: 10, Template: 412600242, Instance: 42},
	}
	body := AvatarEquipmentSection(rows)
	if len(body) != 1+2*WornAvatarRowSize+14 {
		t.Fatalf("length = %d, want %d", len(body), 1+2*WornAvatarRowSize+14)
	}
	if WornAvatarRowSize != 142 {
		t.Fatalf("row size = %d, want 142", WornAvatarRowSize)
	}
	if body[0] != 2 {
		t.Fatalf("row count = %d, want 2", body[0])
	}
	if body[1] != 3 || binary.LittleEndian.Uint32(body[2:]) != 412500081 || binary.LittleEndian.Uint16(body[11:]) != 7 {
		t.Fatalf("first row = % x, want part 3 / template 412500081 / durability 7", body[1:41])
	}
	if binary.LittleEndian.Uint32(body[6:]) != 41 || binary.LittleEndian.Uint32(body[1+WornAvatarRowSize+5:]) != 42 {
		t.Fatalf("instance ids not encoded")
	}
	// 两段块的位置必须留给客户端:块长度(各 4 字节)在行内偏移 40 与 44,空块就是 0。
	if got := binary.LittleEndian.Uint32(body[1+40:]); got != 0 {
		t.Fatalf("block A length = %d, want 0", got)
	}
	if got := binary.LittleEndian.Uint32(body[1+44:]); got != 0 {
		t.Fatalf("block B length = %d, want 0", got)
	}
	second := body[1+WornAvatarRowSize:]
	if second[0] != 10 || binary.LittleEndian.Uint32(second[1:]) != 412600242 {
		t.Fatalf("second row = % x", second[:8])
	}
	if !bytes.Equal(body[len(body)-14:], make([]byte, 14)) {
		t.Fatalf("tail must stay zero: % x", body[len(body)-14:])
	}
}

// The current EXE reads two manager-owned fields at row+54 before it
// continues with the row tail: 145842d35 reads u16, then 1455f4205 reads
// u8 count. The previous oracle stubbed both helpers and incorrectly
// accepted 139-byte rows. Keep independent literal boundaries so a shared
// wrong constant cannot make both producer and test agree again.
func TestAvatarEquipmentSectionThreeRowsKeepNativeBoundaries(t *testing.T) {
	rows := []WornAvatar{
		{Part: 3, Template: 412500081, Instance: 171},
		{Part: 8, Template: 412580072, Instance: 168},
		{Part: 10, Template: 412600241, Instance: 189},
	}
	body := AvatarEquipmentSection(rows)
	if len(body) != 441 {
		t.Fatalf("section length = %d, want 441 (1+3*142+14)", len(body))
	}
	for i, off := range []int{1, 143, 285} {
		if body[off] != rows[i].Part || binary.LittleEndian.Uint32(body[off+1:]) != rows[i].Template {
			t.Fatalf("row %d at native offset %d = % x", i, off, body[off:off+9])
		}
		if binary.LittleEndian.Uint16(body[off+54:]) != 0 || body[off+56] != 0 {
			t.Fatalf("row %d missing empty manager fields at +54/+56", i)
		}
	}
}

// 没有已穿时装时,这一段必须还是改动前那 15 字节(1 个条数 + 14 字节尾部)。
// 入口正文的形状不能因为这次改动漂移:多一个字节就会让后面所有段落错位。
func TestAvatarEquipmentSectionEmptyKeepsThePreviousFifteenBytes(t *testing.T) {
	body := AvatarEquipmentSection(nil)
	if len(body) != 15 {
		t.Fatalf("empty section length = %d, want 15", len(body))
	}
	if !bytes.Equal(body, make([]byte, 15)) {
		t.Fatalf("empty section = % x, want all zero", body)
	}
}

// 带时装之后,正文只在装备段变长;装备段之前与之后必须逐字节不变。
func TestUserInfoAdditionWithWornOnlyGrowsTheEquipmentSection(t *testing.T) {
	stats := make([]byte, 91)
	trees := [2][]Skill{{{ID: 1, Level: 2}}, {{ID: 3, Level: 1}}}
	plain, err := UserInfoAddition(1, stats, trees)
	if err != nil {
		t.Fatalf("plain addition: %v", err)
	}
	worn, err := UserInfoAdditionWithWorn(1, stats, trees, []WornAvatar{{Part: 8, Template: 412580072}})
	if err != nil {
		t.Fatalf("worn addition: %v", err)
	}
	const offset, emptySection = 363, 15
	if len(worn) != len(plain)-emptySection+1+WornAvatarRowSize+14 {
		t.Fatalf("length = %d, want %d", len(worn), len(plain)-emptySection+1+WornAvatarRowSize+14)
	}
	if !bytes.Equal(worn[:offset], plain[:offset]) {
		t.Fatalf("bytes before the equipment section changed")
	}
	if !bytes.Equal(worn[offset+1+WornAvatarRowSize+14:], plain[offset+emptySection:]) {
		t.Fatalf("bytes after the equipment section changed")
	}
	if worn[offset] != 1 || worn[offset+1] != 8 || binary.LittleEndian.Uint32(worn[offset+2:]) != 412580072 {
		t.Fatalf("equipment row = % x", worn[offset:offset+6])
	}
}

// 超过 255 件时装是编码上办不到的事(行首是 u8),必须如实报错而不是回绕。
func TestUserInfoAdditionWithWornRejectsOverflowingRows(t *testing.T) {
	rows := make([]WornAvatar, 256)
	if _, err := UserInfoAdditionWithWorn(1, make([]byte, 91), [2][]Skill{}, rows); err == nil {
		t.Fatalf("256 worn avatars must be refused")
	}
}
