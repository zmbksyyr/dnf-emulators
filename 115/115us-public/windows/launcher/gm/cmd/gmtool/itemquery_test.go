package main

import (
	"reflect"
	"testing"
)

// TestMatchWildcard 锁定 '*' 的匹配算法本身（两端锚定、'*' 匹配任意长度、纯字面量）。
func TestMatchWildcard(t *testing.T) {
	cases := []struct {
		pattern string
		text    string
		want    bool
		why     string
	}{
		{"*", "", true, "'*' 匹配空串"},
		{"*", "巨剑", true, "'*' 匹配任意串"},
		{"**", "巨剑", true, "连续 '*' 等价于一个"},
		{"*巨剑*", "太初之星巨剑（史诗）", true, "两端 '*' = 子串"},
		{"巨剑*", "巨剑·星陨", true, "只有尾随 '*' = 前缀"},
		{"巨剑*", "太初巨剑", false, "锚定头部：模式不以 '*' 开头就必须从头匹配"},
		{"*巨剑", "太初巨剑", true, "只有前导 '*' = 后缀"},
		{"*巨剑", "巨剑·星陨", false, "锚定尾部：模式不以 '*' 结尾就必须匹配到结尾"},
		{"100*", "100123456", true, "ID 前缀形式"},
		{"*100*", "9100123456", true, "'*100*' 含 100 即可"},
		{"a*b", "ab", true, "'*' 可以吞 0 个字符"},
		{"a*b", "axxxb", true, "'*' 吞中间任意内容"},
		{"a*b", "abx", false, "尾随锚定"},
		{"a*b*c", "a1b2c", true, "多个 '*' 按顺序分段"},
		{"a*b*c", "a1c2b", false, "分段顺序不能颠倒"},
		{"", "任意", false, "空模式只匹配空串，不匹配非空文本"},
		{"", "", true, "空模式匹配空串"},
		{"巨剑", "太古巨剑", false, "没有 '*' 的模式在算法层就是全等（调用方另有子串语义）"},
		{"巨剑", "巨剑", true, "全等"},
		// 字面量里的正则元字符必须按字面处理（实现里没有 regexp）
		{"a.b", "axb", false, "'.' 是普通字符，不是正则的通配"},
		{"a.b", "a.b", true, "'.' 匹配自身"},
		{"+12*", "+123", true, "'+' 是普通字符（增幅等级那种写法）"},
		{"(A)*", "(A)", true, "括号按字面匹配"},
	}
	for _, c := range cases {
		if got := matchWildcard(c.pattern, c.text); got != c.want {
			t.Errorf("matchWildcard(%q, %q) = %v, 期望 %v（%s）", c.pattern, c.text, got, c.want, c.why)
		}
	}
}

// TestMatchWildcardUTF8 确认逐字节实现不会把多字节汉字切坏。
func TestMatchWildcardUTF8(t *testing.T) {
	if !matchWildcard("巨*", "巨剑") {
		t.Fatal("多字节字符前缀匹配失败")
	}
	if !matchWildcard("*剑", "巨剑") {
		t.Fatal("多字节字符后缀匹配失败")
	}
	if matchWildcard("巨剑", "巨剑士") {
		t.Fatal("锚定尾部时多字节文本被误命中")
	}
	if !matchWildcard("*巨*剑*", "太初巨剑（史诗）") {
		t.Fatal("多段通配在多字节文本上失败")
	}
}

func testEntry(id uint32, name, nameEN, original string) ItemEntry {
	return ItemEntry{ID: id, Name: name, NameEN: nameEN, NameOriginal: original}
}

// TestItemQuerySemantics 锁定搜索框的对外语义（含无 '*' 时的旧行为）。
func TestItemQuerySemantics(t *testing.T) {
	sword := testEntry(100123456, "太初之星巨剑", "Primeval Greatsword", "primeval_greatsword")
	cube := testEntry(3037, "无色小晶块", "Clear Cube", "clear_cube")

	cases := []struct {
		q    string
		item ItemEntry
		want bool
		why  string
	}{
		// 1) 不含 '*'：与旧行为逐字一致（子串、大小写不敏感、ID 子串）
		{"巨剑", sword, true, "中文子串"},
		{"巨剑", cube, false, "无关物品不命中"},
		{"primeval", sword, true, "英文名子串"},
		{"PRIMEVAL", sword, true, "ASCII 不区分大小写"},
		{"clear cube", cube, true, "英文名含空格"},
		{"clearcube", cube, false, "空格不能被忽略（旧的拼串/子串行为）"},
		{"晶块", cube, true, "中文子串"},
		{"1234", sword, true, "纯数字按 ID 子串命中（旧行为）"},
		{"037", cube, true, "ID 中段子串也命中（旧行为）"},
		{"", sword, true, "空搜索词不筛任何东西"},
		{"   ", sword, true, "纯空白等于空搜索词"},

		// 2) 含 '*'：两端锚定
		{"*巨剑*", sword, true, "含巨剑"},
		{"巨剑*", sword, false, "锚定头部：名字不以巨剑开头"},
		{"*巨剑", sword, true, "锚定尾部：名字以巨剑结尾"},
		{"太初*", sword, true, "以名字开头匹配"},
		{"*巨剑", testEntry(1, "上古巨剑", "", ""), true, "以名字结尾匹配"},
		{"*primeval*", sword, true, "英文名同样支持 '*'"},
		{"100*", sword, true, "ID 前缀"},
		{"*3456", sword, true, "ID 后缀"},
		{"*1234*", sword, true, "ID 中段"},
		{"999*", sword, false, "ID 不匹配"},
		{"*+12*", sword, false, "名字里没有 +12 就不命中"},

		// 3) 只有 '*' = 没有约束
		{"*", sword, true, "'*' 单独使用等于不筛"},
		{"**", cube, true, "'**' 同上"},
		{"***", sword, true, "'***' 同上"},
	}
	for _, c := range cases {
		got := parseItemQuery(c.q).matchesItem(&c.item)
		if got != c.want {
			t.Errorf("parseItemQuery(%q).matchesItem(%d %q) = %v, 期望 %v（%s）",
				c.q, c.item.ID, c.item.Name, got, c.want, c.why)
		}
	}
}

// TestItemQueryWildcardDoesNotSpanFields 通配匹配不允许跨字段边界
// （旧的拼串子串匹配只保留在非通配分支里）。
func TestItemQueryWildcardDoesNotSpanFields(t *testing.T) {
	it := testEntry(7, "巨剑", "Axe", "")
	q := parseItemQuery("*剑 a*")
	if !q.wildcard {
		t.Fatal("该搜索词应被识别为通配")
	}
	if q.matchesItem(&it) {
		t.Fatal("'剑 a' 跨过「中文名 / 英文名」边界命中了实际不含该串的物品")
	}
}

// TestParseItemQueryShape 锁定解析结果（调用方与界面提示依赖这几个标志）。
func TestParseItemQueryShape(t *testing.T) {
	cases := []struct {
		in       string
		wildcard bool
		empty    bool
		needle   string
		pattern  string
	}{
		{"", false, true, "", ""},
		{"   ", false, true, "", ""},
		{"*", false, true, "", ""},
		{"**", false, true, "", ""},
		{"巨剑", false, false, "巨剑", ""},
		{"Primeval", false, false, "primeval", ""},
		{"*巨剑*", true, false, "", "*巨剑*"},
		{"100*", true, false, "", "100*"},
		{"a*B", true, false, "", "a*b"},
	}
	for _, c := range cases {
		got := parseItemQuery(c.in)
		if got.wildcard != c.wildcard || got.empty != c.empty || got.needle != c.needle || got.pattern != c.pattern {
			t.Errorf("parseItemQuery(%q) = %+v, 期望 wildcard=%v empty=%v needle=%q pattern=%q",
				c.in, got, c.wildcard, c.empty, c.needle, c.pattern)
		}
	}
}

// TestSearchWildcard 验证 /api/items 的 Search 在通配查询下按同一语义命中，
// 且"只有 '*'"退回"没给关键字"的旧路径。
//
// 这里的条目等级/品级都取得高于默认档门槛，于是"没给关键字"的结果为空；
// 一旦 '*' 被当成通配枚举（不套默认档），就会列出全部条目 —— 两种结果可区分。
func TestSearchWildcard(t *testing.T) {
	ix := &ItemIndex{
		items: []ItemEntry{
			{ID: 100123456, Kind: "equipment", Name: "太初之星巨剑", NameEN: "Primeval Greatsword", Slot: "武器", TypeKey: "武器", TypeLabel: "武器", Group: "武器", Rarity: 8, Level: 110, Grade: 5},
			{ID: 100999999, Kind: "equipment", Name: "上古巨剑", NameEN: "Ancient Greatsword", Slot: "武器", TypeKey: "武器", TypeLabel: "武器", Group: "武器", Rarity: 4, Level: 110, Grade: 5},
			{ID: 3037, Kind: "stackable", Name: "无色小晶块", NameEN: "Clear Cube", TypeKey: typeMaterial, TypeLabel: "材料", Rarity: 0, Level: 110, Grade: 5},
		},
		byID: map[uint32]int{100123456: 0, 100999999: 1, 3037: 2},
	}
	names := func(items []ItemEntry) []uint32 {
		out := make([]uint32, 0, len(items))
		for _, it := range items {
			out = append(out, it.ID)
		}
		return out
	}

	cases := []struct {
		q    string
		want []uint32
		why  string
	}{
		{"*巨剑*", []uint32{100123456, 100999999}, "两端 '*' = 子串，两件都命中"},
		{"太初*", []uint32{100123456}, "锚定头部"},
		{"*之星*", []uint32{100123456}, "中段通配只命中一件"},
		{"巨剑*", []uint32{}, "锚定头部：没有名字以巨剑开头"},
		{"100*", []uint32{100123456, 100999999}, "ID 前缀"},
		{"3037", []uint32{3037}, "无 '*' 的纯数字仍走原来的 ID 前缀语义"},
		{"无色", []uint32{3037}, "无 '*' 仍是子串匹配"},
	}
	for _, c := range cases {
		got := names(ix.Search(ItemFilter{Q: c.q, Limit: 60}))
		if !reflect.DeepEqual(got, c.want) {
			t.Errorf("Search(q=%q) 命中 %v, 期望 %v（%s）", c.q, got, c.want, c.why)
		}
	}

	// 只有 '*'：必须与空搜索词完全一致（默认档），不能退化成通配枚举。
	empty := names(ix.Search(ItemFilter{Q: "", Limit: 60}))
	if len(empty) != 0 {
		t.Fatalf("用例前提被破坏：空搜索词默认档应排除这些高等级条目，实际 %v", empty)
	}
	for _, q := range []string{"*", "**", "***", "  *  "} {
		if got := names(ix.Search(ItemFilter{Q: q, Limit: 60})); !reflect.DeepEqual(got, empty) {
			t.Errorf("Search(q=%q) 应等同于空搜索词（默认档），实际 %v", q, got)
		}
	}

	// 字面量星号也要能被搜到：'星号*' 锚定头部且 '*' 可吞 0 个字符。
	ix.items = append(ix.items, ItemEntry{ID: 5, Kind: "stackable", Name: "星号*道具", TypeKey: typeMaterial, TypeLabel: "材料", Level: 110, Grade: 5})
	ix.byID[5] = 3
	if got := names(ix.Search(ItemFilter{Q: "星号*", Limit: 60})); !reflect.DeepEqual(got, []uint32{5}) {
		t.Errorf("Search(q=%q) 命中 %v, 期望 [5]", "星号*", got)
	}
}
