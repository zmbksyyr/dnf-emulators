package characters

import (
	"dnflocal/internal/catalog"
	"testing"
)

// 页位规则不许漂移:已实测的两条 + 参考实现的默认页 + 明确不采信的四个特殊种类。
func TestStackableSlotRangeKeepsTheMeasuredPagesAndTheSourcedDefault(t *testing.T) {
	cases := []struct {
		kind     string
		min, max uint16
		ok       bool
	}{
		{"[material]", 121, 176, true},            // 客户端实测
		{"[waste]", 65, 120, true},                // 客户端实测
		{"[etc]", 65, 120, true},                  // 参考实现的默认页
		{"[compass]", 65, 120, true},              // 参考实现的默认页
		{"[booster]", 65, 120, true},              // 开箱道具自身也是可堆叠消耗品
		{"", 65, 120, true},                       // 读不到 [stackable type] 时同样按默认页,不拒绝
		{"[quest]", 177, 232, true},               // 当前55 EXE type8→0xb1，下一页0xe9
		{"[flag gem]", 0, 0, false},               // 参考实现给 49-97,同上
		{"[material expert job]", 233, 288, true}, // V5辅助参考 ExpertMaterialFirst/Last
		{"[avatar emblem]", 0, 0, false},
	}
	for _, c := range cases {
		min, max, ok := StackableSlotRange(c.kind)
		if ok != c.ok || min != c.min || max != c.max {
			t.Fatalf("kind %q -> (%d,%d,%v), want (%d,%d,%v)", c.kind, min, max, ok, c.min, c.max, c.ok)
		}
	}
}

// 快捷栏 3-8 不按页限制种类(客户端实测会把材料拖进去);分页格位只认该种类自己的页。
func TestCompatibleBagSlotFollowsThePageOfTheKind(t *testing.T) {
	stackable := func(kind string) catalog.Item {
		return catalog.Item{ID: 1, Kind: kind, Stackable: true, StackLimit: 100}
	}
	material, waste, quest := stackable("[material]"), stackable("[waste]"), stackable("[quest]")
	if !compatibleBagSlot(material, 130) || compatibleBagSlot(material, 70) {
		t.Fatal("[material] must live in 121-176 only")
	}
	if !compatibleBagSlot(material, 5) || !compatibleBagSlot(waste, 70) {
		t.Fatal("quick slots 3-8 accept any stackable, and [waste] lives in 65-120")
	}
	if !compatibleBagSlot(quest, 200) || compatibleBagSlot(quest, 70) {
		t.Fatal("quest item must use the exact55 quest page")
	}
	expertMaterial := stackable("[material expert job]")
	if !compatibleBagSlot(expertMaterial, 233) || !compatibleBagSlot(expertMaterial, 288) || compatibleBagSlot(expertMaterial, 232) || compatibleBagSlot(expertMaterial, 289) {
		t.Fatal("expert job material must use the V5-sourced 233-288 page only")
	}
}
