package config

import "testing"

// "是否跟随最新"必须持久化：2026-10-04 用户实测 —— 上游推了新提交、本地只是落后一个提交，
// 界面却把「跟随最新」勾选自动取消了。根因是把"模式"和"本地进度"混在一起推断，
// 所以模式要单独存，且缺省为 true（跟随最新）。
func TestUpdateFollowLatestRoundTrip(t *testing.T) {
	root := t.TempDir()

	if !UpdateFollowLatest(root) {
		t.Error("缺省应为「跟随最新」（true）")
	}
	if err := SetUpdateFollowLatest(root, false); err != nil {
		t.Fatalf("写入失败：%v", err)
	}
	if UpdateFollowLatest(root) {
		t.Error("写 false 后应读到 false（本地回退模式）")
	}

	// 与更新源/通道互不覆盖
	if err := SetUpdateSource(root, "https://gitgud.io/fuckworld/115", "main"); err != nil {
		t.Fatal(err)
	}
	if err := SetUpdateChannel(root, UpdateChannelDev); err != nil {
		t.Fatal(err)
	}
	if UpdateFollowLatest(root) {
		t.Error("写更新源/通道不应清掉模式")
	}
	ep, br, _ := UpdateSource(root)
	if ep != "https://gitgud.io/fuckworld/115" || br != "main" {
		t.Errorf("更新源被破坏：%q / %q", ep, br)
	}

	if err := SetUpdateFollowLatest(root, true); err != nil {
		t.Fatal(err)
	}
	if !UpdateFollowLatest(root) {
		t.Error("写 true 后应读到 true")
	}
	if UpdateChannel(root) != UpdateChannelDev {
		t.Error("写模式不应清掉通道")
	}
}
