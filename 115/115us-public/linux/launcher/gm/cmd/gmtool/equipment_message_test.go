package main

import (
	"dfolauncher/gm/internal/servercompat/admin"
	"strings"
	"testing"
)

func bytePtr(v byte) *byte { return &v }

// TestEquipmentInstanceMessageOrthogonalRefine 锁定发放文案把锻造与方式**分开**说：
// 业主核定「强化锻造是可以共存的」，所以一件「强化 +12 且锻造 +8」的武器不能只报强化 +12 ——
// 那会让操作者以为锻造没写进去（回执里其实是有的）。
func TestEquipmentInstanceMessageOrthogonalRefine(t *testing.T) {
	msg := equipmentInstanceMessage(true, []admin.EquipmentInstanceReceipt{
		{Mode: "reinforce", Level: 12, RefineLevel: bytePtr(8), RefineStateWritten: true},
	})
	if !strings.Contains(msg, "强化 +12") || !strings.Contains(msg, "锻造 +8") {
		t.Fatalf("强化+锻造的文案应两件事都说：%q", msg)
	}

	// 纯锻造（方式留空）：只报锻造，不报"强化 +0"。
	only := equipmentInstanceMessage(true, []admin.EquipmentInstanceReceipt{
		{Mode: "", RefineLevel: bytePtr(5), RefineStateWritten: true},
	})
	if !strings.Contains(only, "锻造 +5") || strings.Contains(only, "强化") {
		t.Fatalf("纯锻造文案不对：%q", only)
	}

	// 只写强化：文案里不能冒出锻造。
	plain := equipmentInstanceMessage(true, []admin.EquipmentInstanceReceipt{{Mode: "reinforce", Level: 12}})
	if strings.Contains(plain, "锻造") {
		t.Fatalf("没锻造的行不该出现锻造字样：%q", plain)
	}
}

// TestEquipmentInstanceNoteCountsRefineByState 锁定说明文案按 refine_state_written 判定锻造，
// 而不是按 mode（mode=reinforce 的行也可能是「强化 +12 且锻造 +8」）。
func TestEquipmentInstanceNoteCountsRefineByState(t *testing.T) {
	note := equipmentInstanceNote([]admin.EquipmentInstanceReceipt{
		{Mode: "reinforce", Level: 12, RefineLevel: bytePtr(8), RefineStateWritten: true},
	})
	if !strings.Contains(note, "锻造等级已写入") {
		t.Fatalf("强化+锻造的行必须说明锻造写了：%q", note)
	}
	if strings.Contains(note, "只写了服务端状态字段") {
		t.Fatalf("偏移正常时不该报「只写了状态字段」：%q", note)
	}

	// 回执里 refine_offset = -1（配置里的 record_offset 越界）：必须点出"行内那格没写"。
	off := -1
	stateOnly := equipmentInstanceNote([]admin.EquipmentInstanceReceipt{
		{Mode: "reinforce", Level: 12, RefineLevel: bytePtr(8), RefineOffset: &off, RefineStateWritten: true},
	})
	if !strings.Contains(stateOnly, "只写了服务端状态字段") {
		t.Fatalf("偏移越界时说明文案应点出来：%q", stateOnly)
	}
}
