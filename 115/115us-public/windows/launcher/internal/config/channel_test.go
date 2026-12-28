package config

import "testing"

// 更新通道的读写：缺省 dev（跟随最新）；改通道不影响更新源与跟随目标。
func TestUpdateChannelRoundTrip(t *testing.T) {
	root := t.TempDir()

	if got := UpdateChannel(root); got != UpdateChannelDev {
		t.Errorf("缺省通道应为 dev，实际 %q", got)
	}
	if err := SetUpdateChannel(root, UpdateChannelRelease); err != nil {
		t.Fatalf("写 release 通道失败：%v", err)
	}
	if got := UpdateChannel(root); got != UpdateChannelRelease {
		t.Errorf("通道应为 release，实际 %q", got)
	}

	// 切版本走的是"改跟随目标（可以是标签名/提交 SHA）+ 记通道"，两者必须互不覆盖。
	if err := SetUpdateSource(root, "https://gitgud.io/fuckworld/115", "v1.0.7"); err != nil {
		t.Fatalf("写更新源失败：%v", err)
	}
	if got := UpdateChannel(root); got != UpdateChannelRelease {
		t.Errorf("SetUpdateSource 不应清掉通道，实际 %q", got)
	}
	ep, br, enabled := UpdateSource(root)
	if ep != "https://gitgud.io/fuckworld/115" || br != "v1.0.7" || !enabled {
		t.Errorf("更新源/跟随目标不符：%q / %q / enabled=%v", ep, br, enabled)
	}

	// 再切回开发通道，跟随目标同样要保持
	if err := SetUpdateChannel(root, UpdateChannelDev); err != nil {
		t.Fatal(err)
	}
	if _, br2, _ := UpdateSource(root); br2 != "v1.0.7" {
		t.Errorf("SetUpdateChannel 不应清掉跟随目标，实际 %q", br2)
	}

	if err := SetUpdateChannel(root, "bogus"); err == nil {
		t.Error("非法通道应报错，而不是静默写入")
	}
}
