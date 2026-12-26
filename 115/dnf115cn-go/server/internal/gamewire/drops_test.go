package gamewire

import (
	"encoding/binary"
	"testing"
)

func TestSceneDropRecordsKeepDistinctSlots(t *testing.T) {
	gold := SceneGoldRecord(7, 60)
	item := EquipmentRecord(8, 12345, 9)
	body := MonsterDrops(4096, []SceneItem{
		{Object: 8192, Owner: 9, Record: gold},
		{Object: 8193, Owner: 9, Record: item},
	})
	const recordSize = 224
	first := 4
	second := first + recordSize
	if got := binary.LittleEndian.Uint16(body[first+4:]); got != 7 {
		t.Fatalf("first scene slot=%d, want 7", got)
	}
	if got := binary.LittleEndian.Uint16(body[second+4:]); got != 8 {
		t.Fatalf("second scene slot=%d, want 8", got)
	}
	if got := binary.LittleEndian.Uint32(body[first+10:]); got != 60 {
		t.Fatalf("gold amount=%d, want 60", got)
	}
}

func TestGoldPickupNoticeMatchesCurrentCNReadOrder(t *testing.T) {
	// 【§8 防复发锁】当前处理器对 8 个队伍位无条件各读 u8+u32(14572a1cf/1dd),
	// 本地成员再读 u8 明细数 + count×u32 明细 + u32 额外金额;明细数 0 时 145ed1fe0
	// 路径没有场景物弱引用,145f3fb70 直接返回,不产生 coin01/coin05 飘字(v68 实测);
	// 旧60字节把本次金额读成0,19/23字节越界触发 CMD217。
	b := GoldPickupNotice(0x44332211, 401, 23)
	if len(b) != 55 {
		t.Fatalf("gold pickup body=%d, want 55", len(b))
	}
	if binary.LittleEndian.Uint32(b[0:4]) != 0x44332211 || binary.LittleEndian.Uint16(b[4:6]) != 401 {
		t.Fatal("object or picker shifted")
	}
	if b[6] != 1 {
		t.Fatal("local party membership missing")
	}
	if binary.LittleEndian.Uint32(b[7:11]) != 23 || b[11] != 1 || binary.LittleEndian.Uint32(b[12:16]) != 0 || binary.LittleEndian.Uint32(b[16:20]) != 0 {
		t.Fatalf("local award row shifted=%x", b)
	}
	for slot := 1; slot < 8; slot++ {
		at := 20 + (slot-1)*5
		if b[at] != 0 || binary.LittleEndian.Uint32(b[at+1:]) != 0 {
			t.Fatalf("unexpected party membership at slot %d: %x", slot, b)
		}
	}
	discard := GoldDiscardScene(401, 455, 247, 0x44332211, 7, 23)
	if len(discard) != 225 || binary.LittleEndian.Uint16(discard) != 401 || binary.LittleEndian.Uint16(discard[2:]) != 455 || binary.LittleEndian.Uint16(discard[4:]) != 247 || binary.LittleEndian.Uint32(discard[6:]) != 0x44332211 || binary.LittleEndian.Uint16(discard[10:]) != 7 || binary.LittleEndian.Uint32(discard[16:]) != 23 || discard[222] != 0 || binary.LittleEndian.Uint16(discard[223:]) != 401 {
		t.Fatalf("gold discard scene=%x", discard)
	}
}
