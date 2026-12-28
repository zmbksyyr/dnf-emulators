package main

import (
	"dfolan/internal/catalog"
	"dfolan/internal/loot"
	"testing"
)

// 征讨计数快照的频道判别：源里标了 SemiRaid 且带 [guide dungeon index] 才发，
// 军团/团队/预团队频道与已有专属路径的 101/102 一律不发。
func TestConquestCountsSnapshotChannelSelection(t *testing.T) {
	dir := catalog.ChannelDirectory{ByType: map[uint32]catalog.ChannelAttributes{
		100: {Type: 100, IsSemiRaid: true, Town: 208, GuideDungeon: 100004196},
		101: {Type: 101, IsSemiRaid: true, Town: 215, GuideDungeon: 100004137, SlotDungeon: 100004137, Panel: "conquestDungeonPanel"},
		102: {Type: 102, IsSemiRaid: true, Town: 213, GuideDungeon: 100004131},
		104: {Type: 104, IsSemiRaid: true, Town: 216, GuideDungeon: 100004193},
		108: {Type: 108, IsSemiRaid: true, Town: 220, GuideDungeon: 100004520},
		113: {Type: 113, IsSemiRaid: true, Town: 230},
		116: {Type: 116, IsSemiRaid: true, Town: 240, GuideDungeon: 100005013},
		119: {Type: 119, IsSemiRaid: true, IsLegion: true, Town: 239, GuideDungeon: 100004994},
		96:  {Type: 96, IsSemiRaid: true, IsLegion: true, Town: 198},
	}}
	for _, tc := range []struct {
		channelType uint32
		guide       uint32
		want        bool
	}{
		{channelType: 104, guide: 100004193, want: true},
		{channelType: 108, guide: 100004520, want: true},
		{channelType: 116, guide: 100005013, want: true},
		{channelType: 100, guide: 100004196, want: true},
		// 没有 [guide dungeon index] 的频道组不出快照，不该走到发送分支。
		{channelType: 113},
		// 军团频道与 101/102 各有自己的路径。
		{channelType: 119, guide: 100004994},
		{channelType: 102, guide: 100004131},
		{channelType: 101, guide: 100004137},
		// 目录里没有的频道类型。
		{channelType: 22, guide: 100004193},
	} {
		w := &worldSession{channelType: tc.channelType, channelGuideDungeon: tc.guide, eliteChannelDirectory: &dir}
		if tc.channelType == 101 {
			w.moonConfig = &moonSoloConfig{Channel: 101, SourceRewards: loot.MoonSourcePolicy{Source: "test-archive"}}
		}
		if got := w.conquestCountsSnapshotChannel(); got != tc.want {
			t.Errorf("channelType %d: 快照判别 = %v，期望 %v", tc.channelType, got, tc.want)
		}
	}
	// 目录未绑定（普通频道启动路径）时不得 panic。
	if (&worldSession{channelType: 104, channelGuideDungeon: 100004193}).conquestCountsSnapshotChannel() {
		t.Error("目录未绑定时不该发快照")
	}
}
