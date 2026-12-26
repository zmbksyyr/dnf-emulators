package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
	"testing"
)

func TestGoldPickupUsesCurrentCurrencyAwardRows(t *testing.T) {
	// 【§8 防复发锁】金币拾取按当前处理器 14572a1c0 逐成员无条件读 u8+u32,
	// 本地成员再读 u8 明细数;明细数必须为 1(带 u32 明细0 + u32 额外金额),
	// 否则 145ed1fe0 路径没有场景物弱引用,145f3fb70 不生成金币飘字(v68 47 字节实测)。
	// 单人单明细固定 55 字节。19/23 字节实测触发 CMD217。
	b := GoldPickupNotice(8194, 9, 73)
	if GoldPickupNoticeSize != 55 || len(b) != GoldPickupNoticeSize || binary.LittleEndian.Uint32(b) != 8194 || binary.LittleEndian.Uint16(b[4:]) != 9 || b[6] != 1 || binary.LittleEndian.Uint32(b[7:]) != 73 {
		t.Fatalf("gold pickup header=%x", b)
	}
	if b[11] != 1 || binary.LittleEndian.Uint32(b[12:]) != 0 || binary.LittleEndian.Uint32(b[16:]) != 0 {
		t.Fatalf("local member must carry one zero detail and zero extra=%x", b)
	}
	for i := 20; i < 55; i++ {
		if b[i] != 0 {
			t.Fatalf("unexpected nonlocal party row=%x", b)
		}
	}
	normal := PickupNotice(8194, 9, 65)
	if normal[6] != 0 || normal[18] != 0 || binary.LittleEndian.Uint16(normal[16:]) != 65 {
		t.Fatalf("ordinary pickup envelope changed=%x", normal)
	}
}

func TestStoredItemRecordUsesCurrentRandomOptionArrays(t *testing.T) {
	item := characters.Item{
		Slot: 10, Template: 101040191, Durability: 48, RandomOptionCount: 2,
		RandomOptionTypes: [3]byte{15, 41, 0}, RandomOptionValue1: [3]byte{9, 1, 0}, RandomOptionValue2: [3]byte{57, 2, 0},
	}
	record := StoredItemRecord(item)
	if record[0x47] != 2 || record[0x48] != 15 || record[0x49] != 41 || record[0x4b] != 9 || record[0x4c] != 1 || record[0x4e] != 57 || record[0x4f] != 2 || record[0x51] != 0 || record[0x52] != 0xff {
		t.Fatalf("random-option window=%x", record[0x47:0x57])
	}
}
