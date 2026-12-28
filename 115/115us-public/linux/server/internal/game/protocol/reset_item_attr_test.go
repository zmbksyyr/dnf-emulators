package protocol

import (
	"encoding/binary"
	"strings"
	"testing"
)

// CMD81 协议层用例：包格式必须逐字节对上客户端 sub_145AE9DA0（发送）与 sub_145292FF0（接收），
// 品级换算必须对上 sub_145A797E0。

func TestDecodeResetItemAttrReadsClientLayout(t *testing.T) {
	p := make([]byte, resetItemAttrBodyLen)
	binary.LittleEndian.PutUint16(p[0:], 25)         // 目标装备槽位
	binary.LittleEndian.PutUint32(p[2:], 0x12345678) // 目标装备模板
	p[6] = 3                                         // 容器：已穿戴
	binary.LittleEndian.PutUint16(p[7:], 77)         // 品级箱槽位
	p[9] = 0                                         // 恒 0
	p[10] = 2                                        // 工具类别
	binary.LittleEndian.PutUint32(p[11:], 0xDEAD)    // 恒 0（透传，不参与判定）

	r, e := DecodeResetItemAttr(p)
	if e != nil {
		t.Fatal(e)
	}
	if r.Slot != 25 || r.Template != 0x12345678 || r.ListType != 3 || r.MaterialSlot != 77 || r.Flag != 2 {
		t.Fatalf("解析结果与客户端布局不符：%+v", r)
	}
}

func TestDecodeResetItemAttrRejectsBadFrames(t *testing.T) {
	good := func() []byte {
		p := make([]byte, resetItemAttrBodyLen)
		binary.LittleEndian.PutUint16(p[0:], 25)
		binary.LittleEndian.PutUint32(p[2:], 900000002)
		binary.LittleEndian.PutUint16(p[7:], 77)
		return p
	}
	cases := []struct {
		name   string
		body   []byte
		reason string
	}{
		{name: "长度不足", body: good()[:14], reason: "长度不足"},
		{name: "没有目标模板", body: func() []byte {
			p := good()
			p[2] = 0
			p[3] = 0
			p[4] = 0
			p[5] = 0
			return p
		}(),
			reason: "有效的目标装备模板"},
		// 时装/宠物/秘宝空间（7）的行里 [6:10] 是实例键，客户端允许发、服务端必须挡。
		{name: "容器是秘宝空间", body: func() []byte { p := good(); p[6] = 7; return p }(), reason: "只支持背包(0)或穿戴栏(3)"},
	}
	for _, tc := range cases {
		if _, e := DecodeResetItemAttr(tc.body); e == nil || !strings.Contains(e.Error(), tc.reason) {
			t.Fatalf("%s：期望被拒并说明 %q，实际 %v", tc.name, tc.reason, e)
		}
	}
}

func TestResetItemAttrReplyShape(t *testing.T) {
	got := ResetItemAttrReply(25, 0x11223344, ResetItemAttrModeReadjusted)
	want := []byte{1, 25, 0, 0x44, 0x33, 0x22, 0x11, 2, 0}
	if string(got) != string(want) {
		t.Fatalf("回包 %x，期望 %x（u8 状态|槽位|种子|模式）", got, want)
	}
}

func TestQualityGradeForSeedFixedTable(t *testing.T) {
	for seed, want := range resetItemAttrFixedGrades {
		if got := QualityGradeForSeed(seed); got != want {
			t.Fatalf("定值种子 %d 品级 %d，期望 %d", seed, got, want)
		}
	}
	if QualityGradeForSeed(ResetItemAttrMasterSeed) != 4 {
		t.Fatalf("太初种子必须落在顶级")
	}
}

// 服务端只生成 [floor, ceiling] 区间的种子，必须永远不会踩进客户端未取证的预留区。
func TestQualityGradeForSeedStaysClearOfReservedBand(t *testing.T) {
	if ResetItemAttrSeedCeiling >= 999999894 {
		t.Fatalf("种子上界 %d 已进入预留区", ResetItemAttrSeedCeiling)
	}
	for _, seed := range []uint32{ResetItemAttrSeedFloor, 12345, ResetItemAttrSeedCeiling} {
		grade := QualityGradeForSeed(seed)
		if grade > 4 {
			t.Fatalf("种子 %d 品级 %d 超出 0..4", seed, grade)
		}
		if want := lcgPercent(seed) / 20; grade != byte(want) {
			t.Fatalf("种子 %d 品级 %d，与 LCG 分位 %d 不一致", seed, grade, want)
		}
	}
}

// 品级分布必须铺得开：客户端按品级着色，全 0 或全 4 说明换算写错了。
func TestQualityGradeForSeedCoversAllGrades(t *testing.T) {
	seen := map[byte]int{}
	for seed := uint32(1); seed <= 200000; seed++ {
		seen[QualityGradeForSeed(seed)]++
	}
	for grade := byte(0); grade <= 4; grade++ {
		if seen[grade] == 0 {
			t.Fatalf("20 万个连续种子里一个 %d 级都没有，换算可疑：%v", grade, seen)
		}
	}
}
