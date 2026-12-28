package catalog

// 回归用例：目录导入必须读出 [collision quest] 与 [pre required quest answer] 两段。
//
// 现场症状（2026-10-06）：GM 的「一键完成主线任务」会把寂静城（3868/3869）的三条
// 阵营分支 3870 / 3871 / 3873 一次全部完成，角色同时走完三条互斥剧情线。
//
// 根因不是筛选写错，而是**数据没读进来**：这 14 个由答案控制的分支任务**都没有**
// [pre required quest]，它们的门槛只写在 [pre required quest answer] 里；而互斥边
// 又是残缺的（3870 完全没有 [collision quest]，3873 只指向自己，3874→3873 单向）。
// 两个解析器都不存在时，这些任务在计划里就是"无前置、无互斥"，必然全部命中。
//
// 这里只钉解析器本身。计划侧的行为见 cmd/gmtool 的 resolveMainlineQuests 用例。
//
// 实测（用服务端 fixture 里那份真实目录，2,844 条任务，源校验 7ef2db59…）：
// 两个解析器各读到 14 条答案门与 69 条互斥边；3870 的互斥段确实是空的、
// 3873 确实指向自己、3874 确实只单向指向 3873。下面的合成用例按同样的形状构造。

import (
	"dfolauncher/gm/internal/servercompat/catalog/pvf"
	"reflect"
	"testing"
)

func tag(text string) pvf.Token { return pvf.Token{Type: 3, Text: text} }
func num(v int32) pvf.Token     { return pvf.Token{Type: 0, Value: v} }
func word(s string) pvf.Token   { return pvf.Token{Type: 6, Text: s} }

// 段落边界是这次改动最容易踩的地方：两个解析器共用同一批 cells，任何 Type-3 标签
// 都必须结束上一段。否则 [pre required quest answer] 的两个数字会被前面的
// [pre required quest] 段吞掉，读出一个错误的"前置 3867"。
func TestQuestSectionsDoNotLeakAcrossParsers(t *testing.T) {
	cells := []pvf.Token{
		tag("[level]"), num(79), num(10000),
		tag("[pre required quest]"), num(3867),
		tag("[pre required quest answer]"), num(3868), num(1),
		tag("[collision quest]"), num(3872),
		tag("[type]"), word("[meet npc]"),
	}
	groups, flat, err := parsePrerequisiteGroups(cells)
	if err != nil {
		t.Fatalf("前置解析失败：%v", err)
	}
	if want := [][]uint32{{3867}}; !reflect.DeepEqual(groups, want) {
		t.Fatalf("前置分组 = %v，应为 %v（答案段的数字不得混入）", groups, want)
	}
	if want := []uint32{3867}; !reflect.DeepEqual(flat, want) {
		t.Fatalf("前置平铺 = %v，应为 %v", flat, want)
	}
	if got, want := parseCollisionQuests(cells), []uint32{3872}; !reflect.DeepEqual(got, want) {
		t.Fatalf("互斥 = %v，应为 %v", got, want)
	}
	want := []QuestAnswer{{Question: 3868, Index: 1}}
	if got := parsePrerequisiteAnswers(cells); !reflect.DeepEqual(got, want) {
		t.Fatalf("答案门 = %v，应为 %v", got, want)
	}
}

// 3870 的互斥段是空的、3873 指向自己、3874 → 3873 没有反向边：这些都是源数据怪癖，
// 解析器必须原样尊重，不能"顺手修正"（服务端有专门的对称性审计用例钉住单向边）。
func TestParseCollisionQuestsHonoursSourceQuirks(t *testing.T) {
	cases := []struct {
		name  string
		cells []pvf.Token
		want  []uint32
	}{
		{"空段等于无约束", []pvf.Token{tag("[collision quest]"), tag("[type]"), word("[meet npc]")}, nil},
		{"3873 自环原样保留", []pvf.Token{tag("[collision quest]"), num(3873)}, []uint32{3873}},
		{"3874 单向指向 3873", []pvf.Token{tag("[collision quest]"), num(3873)}, []uint32{3873}},
		{"22988 的两个同伴", []pvf.Token{tag("[collision quest]"), num(22991), num(22994)}, []uint32{22991, 22994}},
		{"非正数不算同伴", []pvf.Token{tag("[collision quest]"), num(0), num(-5)}, nil},
		{"段落结束后不再收集", []pvf.Token{tag("[collision quest]"), num(3871), tag("[type]"), num(3870)}, []uint32{3871}},
		{"没有该段", []pvf.Token{tag("[level]"), num(79)}, nil},
	}
	for _, c := range cases {
		if got := parseCollisionQuests(c.cells); !reflect.DeepEqual(got, c.want) {
			t.Fatalf("%s：互斥 = %v，应为 %v", c.name, got, c.want)
		}
	}
}

// 段落形状固定就是两个数 (questionQuestID, answerIndex)。形状不符时整段丢弃，
// 而不是按偏移硬读 —— 读错位会把任务挂到无关的问答上，比"当作无门"更糟。
// 注意索引 0 是合法答案（第一个答案），所以不能把 0 当空值。
func TestParsePrerequisiteAnswersRejectsMalformedSections(t *testing.T) {
	cases := []struct {
		name  string
		cells []pvf.Token
		want  []QuestAnswer
	}{
		{
			"正常两数",
			[]pvf.Token{tag("[pre required quest answer]"), num(3868), num(0)},
			[]QuestAnswer{{Question: 3868, Index: 0}},
		},
		{
			"只有问答 id",
			[]pvf.Token{tag("[pre required quest answer]"), num(3868)},
			nil,
		},
		{
			"多一个数字",
			[]pvf.Token{tag("[pre required quest answer]"), num(3868), num(1), num(2)},
			nil,
		},
		{
			"问答 id 非正",
			[]pvf.Token{tag("[pre required quest answer]"), num(0), num(0)},
			nil,
		},
		{
			"空段",
			[]pvf.Token{tag("[pre required quest answer]")},
			nil,
		},
		{
			"两段各自成立",
			[]pvf.Token{
				tag("[pre required quest answer]"), num(3868), num(2),
				tag("[collision quest]"), num(3873),
				tag("[pre required quest answer]"), num(3869), num(1),
			},
			[]QuestAnswer{{Question: 3868, Index: 2}, {Question: 3869, Index: 1}},
		},
		{
			"没有该段",
			[]pvf.Token{tag("[level]"), num(79)},
			nil,
		},
	}
	for _, c := range cases {
		if got := parsePrerequisiteAnswers(c.cells); !reflect.DeepEqual(got, c.want) {
			t.Fatalf("%s：答案门 = %v，应为 %v", c.name, got, c.want)
		}
	}
}
