package main

import (
	"bytes"
	"dnflocal/internal/catalog"
	"dnflocal/internal/characters"
	"dnflocal/internal/gamewire"
	"testing"
)

// stubWornClassifiers 只为这一组测试装上一个认得出时装部位的目录:三个号都是本机 PVF 里
// 真买得到的时装(商城 589081 上衣 / 609047 皮肤 / 628002 武器装扮),外加一件普通装备。
func stubWornClassifiers(t *testing.T) {
	t.Helper()
	kinds := map[uint32]string{
		412500081: "[coat avatar]",
		412580072: "[skin avatar]",
		412600242: "[weapon avatar]",
		1000:      "[weapon]",
	}
	previous := itemByTemplate
	itemByTemplate = func(template uint32) (catalog.Item, bool) {
		kind, ok := kinds[template]
		if !ok {
			return catalog.Item{}, false
		}
		return catalog.Item{ID: template, Kind: kind}, true
	}
	t.Cleanup(func() { itemByTemplate = previous })
}

// 装备段的行首是**部位号**,不是空间 3 的格号:上衣 3、皮肤 8、武器装扮 10。
// 这三个号同时是客户端在 CMD19 里自己用的 to_slot(实测 3 / 8 / 10),两者一致才对得上。
func TestWornAvatarsForUsesTheAvatarPartIndex(t *testing.T) {
	stubWornClassifiers(t)
	items := []characters.Item{
		{ID: 13, Space: 3, Slot: 10, Template: 412600242},
		{ID: 11, Space: 3, Slot: 3, Template: 412500081},
		{ID: 12, Space: 3, Slot: 8, Template: 412580072},
		{Space: 3, Slot: 12, Template: 1000},     // 普通装备:部位号是另一张表,这一轮不发
		{Space: 1, Slot: 1, Template: 412600242}, // 装扮栏存货,不是身上的
	}
	rows := wornAvatarsFor(items)
	if len(rows) != 3 {
		t.Fatalf("rows = %+v, want the three avatars only", rows)
	}
	got := []byte{rows[0].Part, rows[1].Part, rows[2].Part}
	if !bytes.Equal(got, []byte{3, 8, 10}) {
		t.Fatalf("parts = %v, want sorted 3/8/10", got)
	}
	if rows[2].Template != 412600242 {
		t.Fatalf("weapon row = %+v, want template 412600242", rows[2])
	}
	if rows[0].Instance != 11 || rows[1].Instance != 12 || rows[2].Instance != 13 {
		t.Fatalf("instance ids = %d,%d,%d, want persisted ids 11,12,13", rows[0].Instance, rows[1].Instance, rows[2].Instance)
	}
}

// 目录里查不到部位号的行必须被丢掉:宁可少发,也不能把物品塞进错的部位格。
func TestWornAvatarsForSkipsRowsWithoutAPartIndex(t *testing.T) {
	stubWornClassifiers(t)
	items := []characters.Item{
		{Space: 3, Slot: 4, Template: 987654321},
		{Space: 3, Slot: 5, Template: ^uint32(0)},
	}
	if rows := wornAvatarsFor(items); len(rows) != 0 {
		t.Fatalf("rows = %+v, want none", rows)
	}
}

// withAvatarEquipment 只替换 [363, 378) 那 15 字节:之前的字节与之后的字节必须原样保留。
func TestWithAvatarEquipmentReplacesOnlyTheFifteenByteSection(t *testing.T) {
	body := make([]byte, 611)
	for i := range body {
		body[i] = byte(i%251 + 1)
	}
	rows := []gamewire.WornAvatar{{Part: 10, Template: 412600242}}
	out := withAvatarEquipment(body, rows)
	if len(out) != len(body)-15+1+gamewire.WornAvatarRowSize+14 {
		t.Fatalf("length = %d, want %d", len(out), len(body)-15+1+gamewire.WornAvatarRowSize+14)
	}
	if !bytes.Equal(out[:363], body[:363]) {
		t.Fatalf("prefix changed")
	}
	if !bytes.Equal(out[363+1+gamewire.WornAvatarRowSize+14:], body[378:]) {
		t.Fatalf("suffix changed")
	}
	if out[363] != 1 {
		t.Fatalf("row count = %d, want 1", out[363])
	}
	// 行从 364 开始:行内偏移 0 是部位号,偏移 1 是模板。
	if out[364] != 10 || !bytes.Equal(out[365:369], []byte{0xb2, 0xc7, 0x97, 0x18}) {
		t.Fatalf("first row head = % x, want part 10 / template 412600242", out[364:369])
	}
}

// 身子太短的正文不许被越界切:保持原样返回,让调用方按现状发。
func TestWithAvatarEquipmentLeavesShortBodiesAlone(t *testing.T) {
	body := make([]byte, 300)
	if out := withAvatarEquipment(body, []gamewire.WornAvatar{{Part: 3, Template: 412500081}}); len(out) != 300 {
		t.Fatalf("short body changed: %d", len(out))
	}
}
