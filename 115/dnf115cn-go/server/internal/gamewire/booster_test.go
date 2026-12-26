package gamewire

import (
	"dnflocal/internal/characters"
	"encoding/binary"
	"testing"
)

// 头字段顺序来自处理器 0x1456EE4F0 的读取序(u16,u32,u16,u32,u32,u16),
// 行内是 u32 模板 + u32 数量 + u8 + u8 + u32 + u8。
func TestUsedBoosterCarriesTheUsedItemAndOneRewardRow(t *testing.T) {
	body := UsedBooster(4, 10002616, []characters.BoosterGranted{{Slot: 123, Template: 2660671, Count: 3}})
	if body[0] != 1 {
		t.Fatalf("success byte = %d", body[0])
	}
	if got := binary.LittleEndian.Uint16(body[1:]); got != 0 {
		t.Fatalf("result code = %d, want 0 (normal)", got)
	}
	if got := binary.LittleEndian.Uint32(body[3:]); got != 10002616 {
		t.Fatalf("used template = %d, want the box that was consumed", got)
	}
	if got := binary.LittleEndian.Uint16(body[7:]); got != 4 {
		t.Fatalf("used slot = %d, want the request slot", got)
	}
	if got := binary.LittleEndian.Uint32(body[9:]); got != 0 {
		t.Fatalf("message parameter = %d, want 0", got)
	}
	if got := binary.LittleEndian.Uint32(body[13:]); got != UsedBoosterResultItems {
		t.Fatalf("result type = %d, want %d", got, UsedBoosterResultItems)
	}
	if got := binary.LittleEndian.Uint16(body[17:]); got != 1 {
		t.Fatalf("row count = %d, want 1", got)
	}
	row := body[19:]
	if got := binary.LittleEndian.Uint32(row); got != 2660671 {
		t.Fatalf("row template = %d", got)
	}
	if got := binary.LittleEndian.Uint32(row[4:]); got != 3 {
		t.Fatalf("row quantity = %d, want 3", got)
	}
	if row[8] != 0 || row[9] != 0 || binary.LittleEndian.Uint32(row[10:]) != 0 || row[14] != 0 {
		t.Fatalf("row trailer = % x, want the neutral zeros", row[8:])
	}
	if len(body) != 19+usedBoosterRowBytes {
		t.Fatalf("length = %d, want %d", len(body), 19+usedBoosterRowBytes)
	}
}

func TestUsedBoosterRowCountMatchesTheRewards(t *testing.T) {
	body := UsedBooster(9, 10002616, []characters.BoosterGranted{
		{Template: 1, Count: 2},
		{Template: 2, Count: 1},
	})
	if got := binary.LittleEndian.Uint16(body[17:]); got != 2 {
		t.Fatalf("row count = %d, want 2", got)
	}
	if len(body) != 19+2*usedBoosterRowBytes {
		t.Fatalf("length = %d, want %d", len(body), 19+2*usedBoosterRowBytes)
	}
	if got := binary.LittleEndian.Uint32(body[19+usedBoosterRowBytes:]); got != 2 {
		t.Fatalf("second row template = %d, want 2", got)
	}
}

func TestUsedBoosterWithNoRewardStillAnswersWithZeroRows(t *testing.T) {
	body := UsedBooster(4, 10002616, nil)
	if got := binary.LittleEndian.Uint16(body[17:]); got != 0 {
		t.Fatalf("row count = %d, want 0", got)
	}
	if len(body) != 19 {
		t.Fatalf("length = %d, want 19", len(body))
	}
}
