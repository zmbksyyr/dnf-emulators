package gamewire

import (
	"encoding/binary"
	"testing"
)

// 形状来自类 1 分发器与处理器 0x1456B6B20 的读取序:
// 外层成功 u8 + 购买模式 u8 + 5×u32 + u16 行数 + 每行(u32,u32) + 3×u32 + u8。
// 第 1 个 u32 是分类下标(0x144F9A930 拿它当分区向量下标),第 2 个是商品号;
// 尾部第 3 个 u32 是本次成交数量,客户端靠它结清购物车表项,否则 +0x1420 非零、
// 成功处理器会跳过 E7C 等待窗关闭与 E77 结果窗创建(见 cerashop.go 的取证注释)。
func TestCeraPurchaseAckCarriesCategoryCommodityQuantity(t *testing.T) {
	body := CeraPurchaseAck(CeraCategoryAll, 106976, 1, nil)
	if len(body) != 37 {
		t.Fatalf("length = %d, want exactly 37 (zero reward rows, 3×u32 + u8 tail)", len(body))
	}
	if body[0] != 1 {
		t.Fatalf("outer success byte = %d", body[0])
	}
	if body[1] != 0 {
		t.Fatalf("purchase mode = %d, want 0 (ordinary checkout)", body[1])
	}
	if got := int32(binary.LittleEndian.Uint32(body[2:])); got != CeraCategoryAll {
		t.Fatalf("category = %d, want %d", got, CeraCategoryAll)
	}
	if got := binary.LittleEndian.Uint32(body[6:]); got != 106976 {
		t.Fatalf("commodity = %d, want 106976", got)
	}
	for _, off := range []int{10, 14, 18} {
		if got := binary.LittleEndian.Uint32(body[off:]); got != 0 {
			t.Fatalf("head field at %d = %d, want 0", off, got)
		}
	}
	// 普通商品没有"商城购物奖励"赠品行:把购买物本身塞进这一行是错的形状。
	if got := binary.LittleEndian.Uint16(body[22:]); got != 0 {
		t.Fatalf("reward rows = %d, want 0 for an ordinary item", got)
	}
	if got := binary.LittleEndian.Uint32(body[24:]); got != 0 {
		t.Fatalf("tail field 1 = %d, want 0", got)
	}
	if got := binary.LittleEndian.Uint32(body[28:]); got != 0 {
		t.Fatalf("tail field 2 = %d, want 0", got)
	}
	if got := binary.LittleEndian.Uint32(body[32:]); got != 1 {
		t.Fatalf("tail quantity = %d, want 1 (the client clears its cart entry with it)", got)
	}
	if body[36] != 0xff {
		t.Fatalf("trailing flag = %#x, want 0xff (the reader default)", body[36])
	}
}

// 赠品行是 (物品号, 数量),插在行数字段之后,尾部三字段仍在整包末尾。
func TestCeraPurchaseAckBonusRowsShiftTheTail(t *testing.T) {
	body := CeraPurchaseAck(CeraCategoryAll, 106976, 1, []CeraRewardRow{{ItemID: 490720175, Count: 2}})
	if len(body) != 37+8 {
		t.Fatalf("length = %d, want 45 with one bonus row", len(body))
	}
	if got := binary.LittleEndian.Uint16(body[22:]); got != 1 {
		t.Fatalf("reward rows = %d, want 1", got)
	}
	if got := binary.LittleEndian.Uint32(body[24:]); got != 490720175 {
		t.Fatalf("bonus item = %d", got)
	}
	if got := binary.LittleEndian.Uint32(body[28:]); got != 2 {
		t.Fatalf("bonus count = %d", got)
	}
	if got := binary.LittleEndian.Uint32(body[40:]); got != 1 {
		t.Fatalf("tail quantity behind a bonus row = %d, want 1", got)
	}
	if body[44] != 0xff {
		t.Fatalf("trailing flag = %#x, want 0xff", body[44])
	}
}

// 分类必须是 0..34 的分区下标或负值:-1 时客户端走全表扫描,把商品号当下标会读到向量外。
func TestCeraPurchaseAckNeverPutsTheCommodityInTheCategorySlot(t *testing.T) {
	const commodity = 628002
	body := CeraPurchaseAck(CeraCategoryAll, commodity, 1, nil)
	if got := binary.LittleEndian.Uint32(body[2:]); got == commodity {
		t.Fatalf("category slot holds the commodity (%d) again", got)
	}
	if got := int32(binary.LittleEndian.Uint32(body[2:])); got >= 0 && got > 34 {
		t.Fatalf("category %d is outside the 35-section vector", got)
	}
}

func TestCeraPurchaseFailureStartsWithZero(t *testing.T) {
	body := CeraPurchaseFailure()
	if len(body) == 0 || body[0] != 0 {
		t.Fatalf("failure body must start with 0: % x", body)
	}
}
