package inventory

import (
	"encoding/json"
	"strings"
	"testing"
)

// GM 的背包是 struct 往返（ReadBag 解 → SaveBag 再编），服务端写进存档的字段
// 只要这里的结构体没有，**任何一次 GM 写入都会把它悄悄抹掉**。
//
// 这条用例专门守 `refine`（锻造等级，服务端 internal/inventory/equipment.go:113-129
// 定义、refine.go:155-180 读写）：玩家锻出来的等级不能在"GM 看了一眼背包"之后消失。
func TestReadSaveBagPreservesRefine(t *testing.T) {
	state := json.RawMessage(`{"level":1,"inventory":{"version":"ordinary-bag-v1","items":[],"equipment":[
		{"slot":9,"template":1001,"durability":100,"record":null,"refine":8},
		{"slot":10,"template":1002,"durability":100}
	]}}`)
	bag, err := ReadBag(state)
	if err != nil {
		t.Fatalf("解析背包失败：%v", err)
	}
	if len(bag.Equipment) != 2 || bag.Equipment[0].Refine != 8 || bag.Equipment[1].Refine != 0 {
		t.Fatalf("读回的锻造等级不对：%+v", bag.Equipment)
	}

	next, err := SaveBag(state, bag)
	if err != nil {
		t.Fatalf("保存背包失败：%v", err)
	}
	var fields map[string]json.RawMessage
	if err = json.Unmarshal(next, &fields); err != nil {
		t.Fatal(err)
	}
	var saved Bag
	if err = json.Unmarshal(fields["inventory"], &saved); err != nil {
		t.Fatal(err)
	}
	if saved.Equipment[0].Refine != 8 {
		t.Fatalf("GM 写入后锻造等级被抹掉了：%+v", saved.Equipment[0])
	}
	// 0 值不写盘（与服务端 json tag 的 omitempty 一致）：第二件装备不应出现 refine 键。
	if raw := string(fields["inventory"]); !strings.Contains(raw, `"refine":8`) {
		t.Fatalf("存档里应保留 refine:8：%s", raw)
	} else if strings.Count(raw, `"refine"`) != 1 {
		t.Fatalf("空锻造等级不该写进存档：%s", raw)
	}
}
