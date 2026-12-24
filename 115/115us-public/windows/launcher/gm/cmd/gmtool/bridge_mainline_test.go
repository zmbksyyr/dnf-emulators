package main

// 回归用例：`一键完成主线任务` 不得同时走完互斥分支。
//
// 现场症状（2026-10-06）：79 级以上的角色点一次「一键完成主线任务」，寂静城
// （3868/3869 两个问答任务）的三条阵营分支 3870 / 3871 / 3873 会一起变成
// completed，角色同时走完三条本该只选一条的剧情线。
//
// 根因：这 14 个由答案控制的分支任务**都没有** [pre required quest]，门槛只写在
// [pre required quest answer] 里；而源数据的互斥边又是残缺的（3870 完全没有
// [collision quest]、3873 只指向自己、3874→3873 单向）。于是纯前向闭包把它们全部
// 当作"无前置"立刻勾选。
//
// 修法就是 resolveMainlineQuests 里的两把闸：互斥（Collisions）与答案门
// （同一问答任务只取最小答案索引）。这里是那条决策逻辑的真值表。
//
// 为什么可以单测：决策已经被抽成纯函数，只看 index + 目录定义 + 已完成集合，
// 不读 PVF、不碰数据库。

import (
	"dfolauncher/gm/internal/servercompat/catalog"
	"dfolauncher/gm/internal/servercompat/quest"
	"reflect"
	"sort"
	"testing"
)

func qa(question, index uint32) []catalog.QuestAnswer {
	return []catalog.QuestAnswer{{Question: question, Index: index}}
}

// mainlineIndex 按"目录定义 → 索引"的方式造一个最小索引，字段语义与 BuildIndex
// 一致（互斥与答案门都是目录导入时烘焙好的）。
func mainlineIndex(defs map[uint32]catalog.QuestDefinition) *quest.Index {
	x := &quest.Index{Source: "test-source", Entries: map[uint32]*quest.Entry{}}
	for id, d := range defs {
		groups := d.PrerequisiteGroups
		if len(groups) == 0 && len(d.Prerequisites) > 0 {
			groups = [][]uint32{d.Prerequisites}
		}
		x.Entries[id] = &quest.Entry{
			ID: id, Implemented: true, GrowUsable: true, RewardUsable: true,
			Prerequisites: d.Prerequisites, PrerequisiteGroups: groups,
			Collisions: d.Collisions, Answers: d.Answers,
		}
		x.Ordered = append(x.Ordered, id)
	}
	sort.Slice(x.Ordered, func(i, j int) bool { return x.Ordered[i] < x.Ordered[j] })
	return x
}

func sortedU16(in []uint16) []uint16 {
	out := append([]uint16(nil), in...)
	sort.Slice(out, func(i, j int) bool { return out[i] < out[j] })
	return out
}

func containsU16(in []uint16, v uint16) bool {
	for _, x := range in {
		if x == v {
			return true
		}
	}
	return false
}

// 寂静城阵营：三个分支的互斥边是残缺的（3870 无边、3873 自环），
// 所以这一组**只能**靠答案门挡住 —— 正是答案门必须与互斥一起做的理由。
func TestMainlineAnswerGateKeepsOneSilentCityBranch(t *testing.T) {
	defs := map[uint32]catalog.QuestDefinition{
		3870: {ID: 3870, Answers: qa(3868, 0)},
		3871: {ID: 3871, Answers: qa(3868, 1), Collisions: []uint32{3872}},
		3872: {ID: 3872, Answers: qa(3869, 0), Collisions: []uint32{3871}},
		3873: {ID: 3873, Answers: qa(3868, 2), Collisions: []uint32{3873}}, // 源自环
		3874: {ID: 3874, Answers: qa(3869, 1), Collisions: []uint32{3873}}, // 源单向
	}
	index := mainlineIndex(defs)
	completed := map[uint32]bool{}
	eligible := []uint32{3870, 3871, 3872, 3873, 3874} // 升序，与 mainlinePlan 一致

	got, blocked, picks := resolveMainlineQuests(index, defs, eligible, completed)

	// 口径 A：3868 选最小索引 0 → 只有 3870；3869 选 0 → 只有 3872。
	// 3873 因为自环被自己的互斥边挡掉（源数据怪癖，行为正确）。
	if want := []uint16{3870, 3872}; !reflect.DeepEqual(sortedU16(got), want) {
		t.Fatalf("选中的分支 = %v，应为 %v（不得同时选 3870/3871/3873）", sortedU16(got), want)
	}
	if want := []uint16{3871, 3873, 3874}; !reflect.DeepEqual(sortedU16(blocked), want) {
		t.Fatalf("被挡下的分支 = %v，应为 %v", sortedU16(blocked), want)
	}
	if want := map[uint32]uint32{3868: 0, 3869: 0}; !reflect.DeepEqual(picks, want) {
		t.Fatalf("答案口径 = %v，应为 %v", picks, want)
	}
	// 这一组的关键断言：三条寂静城阵营主线里只能出现一条。
	for _, trio := range [][2]uint16{{3870, 3871}, {3870, 3873}, {3871, 3873}} {
		if containsU16(got, trio[0]) && containsU16(got, trio[1]) {
			t.Fatalf("互斥分支 %d 与 %d 被同时完成：%v", trio[0], trio[1], got)
		}
	}
}

// 22987 那一组的源数据是**完整**的互斥边（22988/22991/22994 两两互指），
// 所以互斥闸单独就该挡住 —— 这条用例把"互斥有效"与"答案门必须补"区分开。
func TestMainlineCollisionsBlockSameQuestionPeers(t *testing.T) {
	defs := map[uint32]catalog.QuestDefinition{
		22988: {ID: 22988, Answers: qa(22987, 0), Collisions: []uint32{22991, 22994}},
		22991: {ID: 22991, Answers: qa(22987, 1), Collisions: []uint32{22988, 22994}},
		22994: {ID: 22994, Answers: qa(22987, 2), Collisions: []uint32{22988, 22991}},
	}
	index := mainlineIndex(defs)
	completed := map[uint32]bool{}
	got, blocked, _ := resolveMainlineQuests(index, defs, []uint32{22988, 22991, 22994}, completed)

	if want := []uint16{22988}; !reflect.DeepEqual(sortedU16(got), want) {
		t.Fatalf("选中 = %v，应为 %v", sortedU16(got), want)
	}
	if want := []uint16{22991, 22994}; !reflect.DeepEqual(sortedU16(blocked), want) {
		t.Fatalf("被挡 = %v，应为 %v", sortedU16(blocked), want)
	}
}

// 库里已经完成的同伴必须挡住其余分支：服务端的 available.go 会永久藏掉它们，
// GM 再写一条 completed 进去就是造出"两个互斥分支都完成"的存档。
func TestMainlineCompletedPeerBlocksSiblings(t *testing.T) {
	defs := map[uint32]catalog.QuestDefinition{
		3871: {ID: 3871, Answers: qa(3868, 1), Collisions: []uint32{3872}},
		3872: {ID: 3872, Answers: qa(3869, 0), Collisions: []uint32{3871}},
	}
	index := mainlineIndex(defs)
	completed := map[uint32]bool{3871: true} // 玩家已经走过这一支
	got, blocked, _ := resolveMainlineQuests(index, defs, []uint32{3871, 3872}, completed)

	if len(got) != 0 {
		t.Fatalf("不该再选任何分支，实际 = %v", got)
	}
	if want := []uint16{3872}; !reflect.DeepEqual(blocked, want) {
		t.Fatalf("被挡 = %v，应为 %v", blocked, want)
	}
}

// 前置链闭合不能被这次改动改坏：未满足前置的任务仍然留下，
// 满足后逐个放行，且完成集合会被就地扩充。
func TestMainlinePrerequisiteClosureStillWorks(t *testing.T) {
	defs := map[uint32]catalog.QuestDefinition{
		100: {ID: 100},
		101: {ID: 101, Prerequisites: []uint32{100}, PrerequisiteGroups: [][]uint32{{100}}},
		102: {ID: 102, Prerequisites: []uint32{101}, PrerequisiteGroups: [][]uint32{{101}}},
		103: {ID: 103, Prerequisites: []uint32{999}, PrerequisiteGroups: [][]uint32{{999}}},
	}
	index := mainlineIndex(defs)
	completed := map[uint32]bool{}
	got, blocked, picks := resolveMainlineQuests(index, defs, []uint32{100, 101, 102, 103}, completed)

	if want := []uint16{100, 101, 102}; !reflect.DeepEqual(sortedU16(got), want) {
		t.Fatalf("选中 = %v，应为 %v", sortedU16(got), want)
	}
	if want := []uint16{103}; !reflect.DeepEqual(blocked, want) {
		t.Fatalf("被挡 = %v，应为 %v（前置 999 不在目录里）", blocked, want)
	}
	if len(picks) != 0 {
		t.Fatalf("没有答案门时不该产出答案口径，实际 %v", picks)
	}
	for _, id := range []uint32{100, 101, 102} {
		if !completed[id] {
			t.Fatalf("完成集合应被就地扩充，缺少 %d", id)
		}
	}
}

// 多个可选前置段：满足任一段即可（源脚本用重复的 [pre required quest] 段表达分支）。
// 3924 的两段是 {3883,3871} 与 {3883,3872} —— 共同项 3883 必须完成，两个分支任选其一。
func TestMainlineAlternativePrerequisiteGroups(t *testing.T) {
	defs := map[uint32]catalog.QuestDefinition{
		3883: {ID: 3883},
		3871: {ID: 3871},
		3872: {ID: 3872},
		3924: {ID: 3924, PrerequisiteGroups: [][]uint32{{3883, 3871}, {3883, 3872}}},
	}
	eligible := []uint32{3871, 3872, 3883, 3924}

	// 只满足第 2 段（3883 + 3872）→ 应当放行。
	index := mainlineIndex(defs)
	got, _, _ := resolveMainlineQuests(index, defs, eligible, map[uint32]bool{})
	if !containsU16(sortedU16(got), 3924) {
		t.Fatalf("第 2 段满足时应放行 3924，实际 %v", sortedU16(got))
	}

	// 共同项 3883 缺一个都不能放行：只满足 3871 不足以打开 3924。
	no3883 := map[uint32]catalog.QuestDefinition{
		3871: defs[3871],
		3872: defs[3872],
		3924: defs[3924],
	}
	index = mainlineIndex(no3883)
	got, blocked, _ := resolveMainlineQuests(index, no3883, []uint32{3871, 3872, 3924}, map[uint32]bool{})
	if containsU16(got, 3924) {
		t.Fatalf("共同项 3883 缺席时不该放行 3924，实际 %v", sortedU16(got))
	}
	if !containsU16(blocked, 3924) {
		t.Fatalf("3924 应进 Blocked，实际 %v", blocked)
	}
}
