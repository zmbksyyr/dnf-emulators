// [115US-NEW:raid-delezie] 二开新增（上游基线无此文件）
package main

import (
	"dfolan/internal/catalog"
	"dfolan/internal/catalog/pvf"
	"dfolan/internal/game/protocol"
	"testing"
)

// 说明：本文件合并自参考更新包 R7 cmd/wireprobe/raid_delezie_mode_test.go。
// 其中 TestDelezieModeAdmissionFollowsSourceBinding 为纯源绑定测试，直接
// 保留；R7 的另外两个用例（无效创建拒绝/开始重校验）依赖 R7 的通用
// dispatchRaidEntrance + raidTeams 基建，而当前体系是自有 bakal 分发路径，
// 该接线在当前体系落地时应按当前基建重写等价用例（见 merge-records
// 2026-10-18-R7 参考更新包合并）。

func delezieModeEntryFixture(t *testing.T) catalog.RaidEntrance {
	t.Helper()
	rules := &catalog.DelezieRaidRules{
		Modes: map[catalog.DelezieDifficulty]*catalog.DelezieModeRules{},
		ChannelModes: map[uint32][]catalog.DelezieDifficulty{
			112: {catalog.DelezieNormal, catalog.DelezieHard},
			120: {catalog.DelezieSingle, catalog.DelezieMatch},
		},
	}
	for difficulty := catalog.DelezieNormal; difficulty <= catalog.DelezieMatch; difficulty++ {
		tree, err := pvf.NewCTPTree(&pvf.CTPTable{Path: "fixture/delezieraid." + difficulty.Name() + ".ctp"})
		if err != nil {
			t.Fatal(err)
		}
		rules.Modes[difficulty] = &catalog.DelezieModeRules{Difficulty: difficulty, Phase: tree}
	}
	return catalog.RaidEntrance{Path: "fixture/delezieraid.normal.ctp", MemberMax: 12, StartMinimum: 1, PartyMax: 3, Delezie: rules,
		Waiting: catalog.TownArea{TownID: 228, AreaID: 2, Walkable: [][4]int32{{10, 20, 300, 400}}}}
}

func TestDelezieModeAdmissionFollowsSourceBinding(t *testing.T) {
	entry := delezieModeEntryFixture(t)
	request := protocol.RaidCreateRequest{Kind: 14, Options: [6]byte{0, 0, 0, 7, 2}}
	if _, err := delezieModeForTeam(entry, 112, request); err == nil {
		t.Fatal("single mode borrowed normal channel rules")
	}
	mode, err := delezieModeForTeam(entry, 120, request)
	if err != nil || mode != entry.Delezie.Modes[catalog.DelezieSingle] {
		t.Fatal("single channel did not select its own source", err)
	}
	// Change the parsed source binding. Admission must change without a
	// second hard-coded channel/difficulty table in the gateway.
	entry.Delezie.ChannelModes[112] = []catalog.DelezieDifficulty{catalog.DelezieSingle}
	if _, err = delezieModeForTeam(entry, 112, request); err != nil {
		t.Fatal("changed source binding ignored", err)
	}
	delete(entry.Delezie.Modes, catalog.DelezieSingle)
	if _, err = delezieModeForTeam(entry, 112, request); err == nil {
		t.Fatal("missing mode silently fell back")
	}
	entry.Delezie.Modes[catalog.DelezieSingle] = entry.Delezie.Modes[catalog.DelezieNormal]
	if _, err = delezieModeForTeam(entry, 112, request); err == nil {
		t.Fatal("mismatched mode identity accepted")
	}
	entry.Delezie = nil
	if _, err = delezieModeForTeam(entry, 112, request); err == nil {
		t.Fatal("missing source accepted")
	}
}
