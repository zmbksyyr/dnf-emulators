package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
	"testing"
)

// id 13 的头 = u8 列表类型 + u16 值(空间 1 是扩展等级)+ u16 条数;容器行不带记录。
// 读序:0x14572D623(u8)→ 0x14572D941(u16,空间 1 分支)→ 0x14572D9B0(u16 条数,所有类型共用)。
func TestAvatarInventoryInitIsSpaceValueAndEmptyRowCount(t *testing.T) {
	body := AvatarInventoryInit(0)
	if len(body) != 5 {
		t.Fatalf("length = %d, want 5 (u8 space + u16 value + u16 rows)", len(body))
	}
	if body[0] != 1 {
		t.Fatalf("space = %d, want 1", body[0])
	}
	if got := binary.LittleEndian.Uint16(body[1:]); got != 0 {
		t.Fatalf("value = %d, want 0", got)
	}
	if got := binary.LittleEndian.Uint16(body[3:]); got != 0 {
		t.Fatalf("row count = %d, want 0 (container row carries no records)", got)
	}
}

// id 14 的处理器 0x14573FC40:u8 空间号 → u16 条数 → 每条 212 字节记录
// → `0x14573FDC5 call 0x145E50B70` 第一段长度前缀块
// → `0x14573FDE5 call 0x145E50BB0` 第二段长度前缀块
// → `0x14573FDF4 call 0x145F17180 / 0x14573FE02 call 0x1472442F0` 尾部 u32(仅当物品表类型 ≤ 11)。
//
// 两段块的开关是"空间 + 类型"(spaceCarriesAvatarBlocks):空间 1/0x32 恒带,空间 3 只有
// 类型 ≤ 11 才带,其余空间不带。所以**时装行(空间 1)是 224 字节**。
// 客户端原生游标复验:`noti14-row-full-227.bin`(3 + 224)→ `CURSOR 14 227 reads 6`。
func TestSpaceItemUpdateEmitsTheTwoLengthPrefixedBlocksAndTheTrailingU32(t *testing.T) {
	avatar := SpaceRow{Record: StoredItemRecord(characters.Item{Space: 1, Slot: 0, Template: 412600242}), TableTypeAtMostEleven: true}
	second := SpaceRow{Record: StoredItemRecord(characters.Item{Space: 1, Slot: 7, Template: 39032}), TableTypeAtMostEleven: true}
	gear := SpaceRow{Record: StoredItemRecord(characters.Item{Space: 0, Slot: 12, Template: 1000, Quantity: 3})}

	body := SpaceItemUpdate(1, []SpaceRow{avatar, second})
	if body[0] != 1 {
		t.Fatalf("space byte = %d, want 1", body[0])
	}
	if got := binary.LittleEndian.Uint16(body[1:]); got != 2 {
		t.Fatalf("row count = %d, want 2", got)
	}
	const rowStart = 3
	// 表头 1+2 + 2 × (212 记录 + 4 块长度 + 4 块长度 + 4 扩展)。
	if len(body) != rowStart+2*(212+4+4+4) {
		t.Fatalf("length = %d, want %d", len(body), rowStart+2*(212+4+4+4))
	}
	if got := binary.LittleEndian.Uint16(body[rowStart:]); got != 0 {
		t.Fatalf("first row slot = %d, want 0", got)
	}
	if got := binary.LittleEndian.Uint32(body[rowStart+2:]); got != 412600242 {
		t.Fatalf("first row template = %d", got)
	}
	// 记录之后是两段空块(各一个 u32 0),最后才是扩展 u32。
	for _, off := range []int{212, 216, 220} {
		if got := binary.LittleEndian.Uint32(body[rowStart+off:]); got != 0 {
			t.Fatalf("first row +%d = %d, want 0", off, got)
		}
	}
	// 第二条记录必须正好落在 224 的整数倍处,否则客户端整条流错位。
	if got := binary.LittleEndian.Uint16(body[rowStart+224:]); got != 7 {
		t.Fatalf("second row slot = %d, want 7 (rows must not be shifted)", got)
	}
	if got := binary.LittleEndian.Uint32(body[rowStart+224+2:]); got != 39032 {
		t.Fatalf("second row template = %d", got)
	}

	// 空间 0(主背包)不带块、也不带尾部 u32(类型 > 11)。
	plain := SpaceItemUpdate(0, []SpaceRow{gear})
	if len(plain) != 3+212 {
		t.Fatalf("space-0 length = %d, want %d", len(plain), 3+212)
	}
	// 空间 0 里的时装:不带块,但 NOTI14 的尾部 u32 开关是类型 ≤ 11 → 216。
	spaceZeroAvatar := SpaceItemUpdate(0, []SpaceRow{{Record: avatar.Record, TableTypeAtMostEleven: true}})
	if len(spaceZeroAvatar) != 3+212+4 {
		t.Fatalf("space-0 avatar length = %d, want %d", len(spaceZeroAvatar), 3+212+4)
	}
	// 空间 3 的普通装备:既不带块也不带 u32 → 212。
	spaceThreeGear := SpaceItemUpdate(3, []SpaceRow{gear})
	if len(spaceThreeGear) != 3+212 {
		t.Fatalf("space-3 gear length = %d, want %d", len(spaceThreeGear), 3+212)
	}
	// 空间 3 的时装:带两段块 + 尾部 u32 → 224。
	spaceThreeAvatar := SpaceItemUpdate(3, []SpaceRow{{Record: avatar.Record, TableTypeAtMostEleven: true}})
	if len(spaceThreeAvatar) != 3+224 {
		t.Fatalf("space-3 avatar length = %d, want %d", len(spaceThreeAvatar), 3+224)
	}
	// 非空块 = u32 长度 + 该长度字节。
	withBlocks := SpaceItemUpdate(1, []SpaceRow{{Record: avatar.Record, TableTypeAtMostEleven: true, BlockA: []byte{1, 2, 3}}})
	if len(withBlocks) != 3+212+(4+3)+4+4 {
		t.Fatalf("non-empty block length = %d, want %d", len(withBlocks), 3+212+(4+3)+4+4)
	}
	if got := binary.LittleEndian.Uint32(withBlocks[3+212:]); got != 3 {
		t.Fatalf("block A length = %d, want 3", got)
	}
	// A/B 对照开关:SuppressBlocks 重现修正前的 216 形状。
	legacy := SpaceItemUpdate(1, []SpaceRow{{Record: avatar.Record, TableTypeAtMostEleven: true, SuppressBlocks: true}})
	if len(legacy) != 3+212+4 {
		t.Fatalf("legacy length = %d, want %d", len(legacy), 3+212+4)
	}

	// 空空间也要给出合法包体。
	empty := SpaceItemUpdate(1, nil)
	if len(empty) != 3 || binary.LittleEndian.Uint16(empty[1:]) != 0 {
		t.Fatalf("empty space-1 update = % x", empty)
	}
}

// NOTI13 的列表体(list 1)头 = u8 1 + u16 扩展等级 + u16 条数,每条行与 NOTI14 同形(224)。
func TestAvatarInventoryListHeaderAndRows(t *testing.T) {
	row := SpaceRow{Record: StoredItemRecord(characters.Item{Space: 1, Slot: 3, Template: 412600242}), TableTypeAtMostEleven: true}
	body := AvatarInventoryList(0, []SpaceRow{row})
	if len(body) != 5+224 {
		t.Fatalf("length = %d, want %d", len(body), 5+224)
	}
	if body[0] != 1 || binary.LittleEndian.Uint16(body[1:]) != 0 || binary.LittleEndian.Uint16(body[3:]) != 1 {
		t.Fatalf("header = % x", body[:5])
	}
	if got := binary.LittleEndian.Uint16(body[5:]); got != 3 {
		t.Fatalf("slot = %d, want 3", got)
	}
	if got := binary.LittleEndian.Uint32(body[5+212:]); got != 0 {
		t.Fatalf("block A length = %d, want 0", got)
	}
	if got := binary.LittleEndian.Uint32(body[5+220:]); got != 0 {
		t.Fatalf("trailing u32 = %d, want 0", got)
	}
}
