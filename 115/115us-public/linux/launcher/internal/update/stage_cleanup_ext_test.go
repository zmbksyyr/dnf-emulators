// 本文件是**外部测试包**（package update_test），因为它要 import 两个清理器，
// 而 internal/resources 会（经 internal/toolchain）反向依赖 internal/update ——
// 包内测试文件一 import 就成环，只有外部测试包能这么测。
package update_test

import (
	"os"
	"path/filepath"
	"testing"

	"dfolauncher/internal/cacheclean"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/resources"
	"dfolauncher/internal/update"
)

// 暂存区（含 .part 半截文件与台账）必须对两个清理器免疫 —— 这是"不要把可断点续传的状态
// 放在会被清理吃掉的地方"这条要求的机械保证（业主 2026-10-06 追加口径点名了这一条）：
//
//	cacheclean.Prune   每次启动/更新后整目录删 server/work/dfo-lan/runtime/update-cache，
//	                   只留最近几份 update-backup；
//	resources.Cleanup  在受管目录（dfo-lan/runtime、dfo-lan/bin、dfo_probe_tools、server/runtime）
//	                   里删掉一切 *.part / *.old / *.bak / *.building / *~ 形态的文件。
//
// 所以续传状态放在**包根** runtime/update-staging/：两个清理器的受管根都不覆盖它。
// 用例同时验证"放在旧位置（runtime/update-cache）就会被吃掉"，把这条理由钉在代码里。
func TestStagingAreaSurvivesResourceAndCacheCleanup(t *testing.T) {
	root := t.TempDir()
	log := logbus.New(80)

	const sha = "deadbeef"
	staged := update.StagingDir(root, sha)
	writeAt := func(p, content string) string {
		t.Helper()
		if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(p, []byte(content), 0o644); err != nil {
			t.Fatal(err)
		}
		return p
	}

	// 续传状态：一个已备好的成品、一个半截 .part、一份台账。
	resumeState := []string{
		writeAt(filepath.Join(staged, "server", "work", "dfo-lan", "a.go"), "package a"),
		writeAt(filepath.Join(staged, "server", "work", "dfo-lan", "a.go.part"), "half"),
		writeAt(filepath.Join(staged, ".stage-state.json"), `{"sha":"deadbeef","files":{}}`),
	}
	// 对照：旧实现的下载缓存位置 —— 那两个清理器正好管着它。
	legacy := writeAt(filepath.Join(root, "server", "work", "dfo-lan", "runtime", "update-cache", sha, "a.go.part"), "half")

	cacheclean.Prune(cacheclean.Options{Root: root, Log: log})
	resources.Cleanup(resources.CleanupOptions{Root: root, Log: log})

	for _, p := range resumeState {
		if _, err := os.Stat(p); err != nil {
			t.Errorf("暂存区里的 %s 不该被清理器删掉（否则断点续传就是空话）：%v", p, err)
		}
	}
	if _, err := os.Stat(legacy); !os.IsNotExist(err) {
		t.Errorf("对照：旧位置 runtime/update-cache 下的半截文件应当被清理器吃掉（这正是不能放那里的原因）")
	}
}
