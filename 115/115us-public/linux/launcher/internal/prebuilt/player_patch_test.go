// player_patch_test.go —— 「玩家自己写的补丁每次启动都会失效」的验收（业主 2026-10-05 现场）。
//
// 现场症状（业主原话）：玩家自己写的补丁**每次**点「开始游戏」都会失效。最可能的补丁位置是
// configs/**（掉落率 / 强化 / 商店这类策略文件就是玩家改的东西）。
//
// 这里走启动器真正的那条路（prebuilt.Ensure —— 「开始游戏」与开机静默准备都是它），连续启动多次：
//
//	① 版本 ID 未变时，玩家的补丁逐字节不变（内容 + mtime 都不动）；
//	② 一个字节都不写（比对整个包根的文件内容/大小/mtime —— 含启动器自己的账本）；
//	③ 一次网络请求都不发（取包替身与清单指纹替身都不被调用）。
//
// 为什么必须用 Ensure 而不是只测 internal/resources：业主看到的是"点开始游戏"这条路，
// 而 Ensure 里除了受管资源校验（第 ② 步）还有内置内容释放（第 ① 步）与老旧资源清理（收尾），
// 三条都可能动玩家的文件 —— 只有把整条路跑两遍才能证明补丁真的不会失效。
package prebuilt

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/resources"
	"dfolauncher/internal/toolchain"
)

// playerPatchRel 是玩家改过的受管文件（发布包里的策略文件）。
const playerPatchRel = "server/work/dfo-lan/configs/pvf-drop-policy.json"

// playerAddedRel 是玩家在受管目录里**新增**的文件（发布包里没有它）。
const playerAddedRel = "server/work/dfo-lan/configs/我的补丁.json"

// fileState 是一个文件的"一个字节都没被写"证据：大小 + mtime + 内容哈希。
type fileState struct {
	size  int64
	mtime int64
	sum   string
}

// snapRoot 记录包根下每个文件的状态（用于"零写入"的整体比对）。
func snapRoot(t *testing.T, root string) map[string]fileState {
	t.Helper()
	out := map[string]fileState{}
	err := filepath.WalkDir(root, func(p string, d fs.DirEntry, err error) error {
		if err != nil || d.IsDir() {
			return err
		}
		rel, relErr := filepath.Rel(root, p)
		if relErr != nil {
			return relErr
		}
		info, statErr := d.Info()
		if statErr != nil {
			return statErr
		}
		raw, readErr := os.ReadFile(p)
		if readErr != nil {
			return readErr
		}
		sum := sha256.Sum256(raw)
		out[filepath.ToSlash(rel)] = fileState{size: info.Size(), mtime: info.ModTime().UnixNano(), sum: hex.EncodeToString(sum[:])}
		return nil
	})
	if err != nil {
		t.Fatalf("遍历 %s 失败：%v", root, err)
	}
	return out
}

// requireSameState 断言两份快照逐文件一致（内容 / 大小 / mtime 都一样 = 一个字节都没写）。
func requireSameState(t *testing.T, before, after map[string]fileState) {
	t.Helper()
	for rel, b := range before {
		a, ok := after[rel]
		if !ok {
			t.Errorf("文件被删了：%s", rel)
			continue
		}
		if a != b {
			t.Errorf("文件被写了：%s（大小 %d→%d，mtime %d→%d，sha %s→%s）",
				rel, b.size, a.size, b.mtime, a.mtime, b.sum[:12], a.sum[:12])
		}
	}
	for rel := range after {
		if _, ok := before[rel]; !ok {
			t.Errorf("多出了文件（不该写任何东西）：%s", rel)
		}
	}
}

// 验收：玩家改了 configs/** 里的策略文件、又在同一个目录里加了自己的补丁之后，
// 反复「开始游戏」（Ensure）绝不能再把它换掉或删掉。
func TestEnsureKeepsPlayerPatchAcrossRepeatedStarts(t *testing.T) {
	root := t.TempDir()
	useCLIProbe(t)                // 造不出一份可执行的 PE，只替换"程序的回答"
	installProgramAndCLI(t, root) // 判定"套件齐备"要服务端程序 + 编排 CLI
	releaseInto(t, root)          // 生产同一条路：内置 configs/** 与网关探针文件就地释放

	// 取包替身一调用就失败：本用例的前提是"盘上齐备"，任何一次取预编译包都说明有回归。
	stubInstall(t, func(string, bool) (toolchain.Outcome, error) {
		t.Fatal("版本 ID 未变时不该去取预编译包（那就是「每次启动都重下/重写」）")
		return toolchain.Outcome{}, nil
	})

	// 受管资源校验的替身：清单指纹固定 + 取包替身只计数（发布版本里就有玩家改的那份 configs 文件，
	// 所以"旧实现"一旦跑完整校验，就会把玩家的补丁换成发布版本 —— 这正是现场症状）。
	published := []byte(`{"drop":"release-version"}`)
	syncCalls, manifestProbes := 0, 0
	restore := resources.StubForTest(
		func(context.Context, string) (string, error) {
			manifestProbes++
			return "player-patch-manifest-fp", nil
		},
		func(_ context.Context, _, destRoot string, _ []string, _ *logbus.Bus, _ func(string, int64, int64)) (toolchain.Outcome, []toolchain.Package, error) {
			syncCalls++
			dst := filepath.Join(destRoot, filepath.FromSlash(playerPatchRel))
			if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
				return toolchain.Outcome{}, nil, err
			}
			if err := os.WriteFile(dst, published, 0o644); err != nil {
				return toolchain.Outcome{}, nil, err
			}
			pkgs := []toolchain.Package{{
				Name: "server-configs", URL: "tools/tools-server-configs.zip", Size: 456,
				Target: "server/work/dfo-lan", Check: playerPatchRel,
			}}
			return toolchain.Outcome{Installed: true}, pkgs, nil
		}, true)
	t.Cleanup(restore)

	// ① 第一次启动：套件齐备 → 只种账本，零网络、零写入。
	log := logbus.New(400)
	ready, installed, err := Ensure(root, log, Hooks{}, "单测：首次启动")
	if err != nil || !ready {
		t.Fatalf("首次启动应当齐备：ready=%v err=%v\n日志：\n%s", ready, err, logText(log))
	}
	if installed {
		t.Error("首次启动不该安装任何东西（盘上已经齐备）")
	}
	if syncCalls != 0 || manifestProbes != 0 {
		t.Fatalf("首次启动不该发网络请求：取包 %d 次、清单 %d 次", syncCalls, manifestProbes)
	}

	// 玩家自己写补丁：改一个受管策略文件 + 在同一个目录里加一个新文件。
	if err := os.WriteFile(filepath.Join(root, filepath.FromSlash(playerPatchRel)),
		[]byte(`{"drop":"我自己调过的掉落率"}`), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, filepath.FromSlash(playerAddedRel)),
		[]byte(`{"note":"玩家自己加的文件"}`), 0o644); err != nil {
		t.Fatal(err)
	}
	before := snapRoot(t, root)
	callsBefore, probesBefore := syncCalls, manifestProbes

	// ② 再启动两次（玩家反复点「开始游戏」）：一个字节都不许写、一次网络都不许发。
	for i := 1; i <= 2; i++ {
		logI := logbus.New(400)
		ready, installed, err := Ensure(root, logI, Hooks{}, fmt.Sprintf("单测：第 %d 次再启动", i+1))
		if err != nil || !ready {
			t.Fatalf("第 %d 次启动应当齐备：ready=%v err=%v\n日志：\n%s", i+1, ready, err, logText(logI))
		}
		if installed {
			t.Errorf("第 %d 次启动不该安装任何东西", i+1)
		}
		if syncCalls != callsBefore {
			t.Errorf("第 %d 次启动不该再去取受管资源包（零下载）：%d → %d", i+1, callsBefore, syncCalls)
		}
		if manifestProbes != probesBefore {
			t.Errorf("第 %d 次启动不该问源（零网络）：清单请求 %d → %d", i+1, probesBefore, manifestProbes)
		}
		if text := logText(logI); !strings.Contains(text, "版本 ID 未变") {
			t.Errorf("第 %d 次启动的日志要说明为什么跳过校验：\n%s", i+1, text)
		}
	}

	// ③ 逐字节核对：补丁与新增文件都原样，且整个包根（含账本）没有任何文件被写。
	requireSameState(t, before, snapRoot(t, root))
	for _, rel := range []string{playerPatchRel, playerAddedRel} {
		raw, err := os.ReadFile(filepath.Join(root, filepath.FromSlash(rel)))
		if err != nil {
			t.Fatalf("玩家的文件不见了：%s（%v）", rel, err)
		}
		if strings.Contains(string(raw), "release-version") {
			t.Errorf("玩家的文件被发布版本覆盖了：%s = %q", rel, raw)
		}
	}
	if got := string(mustReadFile(t, filepath.Join(root, filepath.FromSlash(playerPatchRel)))); got != `{"drop":"我自己调过的掉落率"}` {
		t.Errorf("玩家改过的策略文件必须逐字节保留，实际：%q", got)
	}
}

// mustReadFile 读一个文件，失败即 Fatal。
func mustReadFile(t *testing.T, p string) []byte {
	t.Helper()
	raw, err := os.ReadFile(p)
	if err != nil {
		t.Fatal(err)
	}
	return raw
}
