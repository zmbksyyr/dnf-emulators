// resource_gate_test.go —— 「受管资源那一步不许在本地齐备时下载」的端到端验收（走真的 prebuilt.Ensure）。
//
// 业主口径（2026-10-05 收紧）：「并且不是每次启动都校验，而是我刚才说的，版本id对比，
// 只要版本ID存在且没变，不管本地文件怎么样都不要重新下载编译」。
//
// 为什么必须在 prebuilt 里再测一遍：玩家点的是「开始游戏」，走的是 Ensure ——
// 它除了受管资源校验（第 ② 步）还有内置内容释放（第 ① 步）与老旧资源清理（收尾），
// 三处都可能动盘上的东西。这里连续启动多次，逐字节比对整个包根（含账本），
// 并统计两处网络入口（取包 / 拉清单）的调用次数：稳态启动必须是 0 / 0。
package prebuilt

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/resources"
	"dfolauncher/internal/toolchain"
)

// resourceLedgerRel 是受管资源账本在包根的文件名（internal/resources 里的 cacheRel；
// 那边没导出，测试里照名字读 —— 这条用例正是要断言"账本一个字节都没被写"）。
const resourceLedgerRel = ".launcher-resource-cache.json"

// gateProbe 记录"受管资源那一步"的两处网络入口被调用了几次。
type gateProbe struct {
	syncCalls int // 取包（Syncer）次数
	manifest  int // 拉清单指纹次数
}

// stubGate 把受管资源的两处网络入口换成计数替身：一个包都不真下载，只数次数。
//
// 传进来的源指纹是"源上当前的清单指纹"（分支 C 拿它跟账本里的比）；取包替身返回空包集 ——
// 本文件的用例都建立在"盘上齐备"上，一旦它被调用就说明有回归（断言 syncCalls==0）。
func stubGate(t *testing.T, sourceFingerprint string) *gateProbe {
	t.Helper()
	p := &gateProbe{}
	restore := resources.StubForTest(
		func(context.Context, string) (string, error) {
			p.manifest++
			return sourceFingerprint, nil
		},
		func(context.Context, string, string, []string, *logbus.Bus, func(string, int64, int64)) (toolchain.Outcome, []toolchain.Package, error) {
			p.syncCalls++
			return toolchain.Outcome{}, nil, nil
		}, true)
	t.Cleanup(restore)
	return p
}

// setupReadyRoot 造一个"套件齐备"的包根：程序 + 编排 CLI + 内置释放的 configs/探针文件，
// 外加一份 server-bin 里也会有的探针程序（probe.exe）—— 它是"非起始必需"的受管文件，
// 正好用来验证"玩家删掉它，常规启动也不再自动补"。
func setupReadyRoot(t *testing.T) string {
	t.Helper()
	root := t.TempDir()
	useCLIProbe(t)
	installProgramAndCLI(t, root)
	releaseInto(t, root)
	if err := os.MkdirAll(filepath.Join(root, "server", "work", "dfo_probe_tools"), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "server", "work", "dfo_probe_tools", "probe.exe"), []byte("MZ probe"), 0o644); err != nil {
		t.Fatal(err)
	}
	// 取预编译包那一路：本文件的用例都不该走到它。
	stubInstall(t, func(string, bool) (toolchain.Outcome, error) {
		t.Fatal("套件已在盘上，不该再去取预编译包")
		return toolchain.Outcome{}, nil
	})
	return root
}

// editLedger 改一行账本（source / local），返回改完之后的**逐字节**内容。
//
// 用 UseNumber 解码：账本里的 mtime 是 19 位的纳秒整数，按 float64 过一遍会丢精度，
// 那样"账本没被写"的断言就变成假的（自己先改了它）。
func editLedger(t *testing.T, root string, edit func(doc map[string]any)) string {
	t.Helper()
	p := filepath.Join(root, resourceLedgerRel)
	raw, err := os.ReadFile(p)
	if err != nil {
		t.Fatalf("读账本失败：%v", err)
	}
	dec := json.NewDecoder(bytes.NewReader(raw))
	dec.UseNumber()
	var doc map[string]any
	if err := dec.Decode(&doc); err != nil {
		t.Fatalf("账本解析失败：%v", err)
	}
	edit(doc)
	out, err := json.Marshal(doc)
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(p, out, 0o644); err != nil {
		t.Fatal(err)
	}
	return string(out)
}

// 稳态启动（版本 ID 已记录且没变）：玩家改过 / 删过受管文件也不许有任何动作 ——
// 零取包、零清单请求、零写入（整棵包根逐字节一样，含账本）。
//
// 玩家改过的补丁与删掉的文件都**保持原样**：修它们是显式动作（自检 / 更新页）的事。
func TestEnsureSteadyStateNeverDownloadsOrWrites(t *testing.T) {
	root := setupReadyRoot(t)
	gate := stubGate(t, "resource-gate-fp-v1")
	log := logbus.New(400)

	// 第一次启动：账本还是空的 → 这一步什么都不做（首次/过渡之外没有可核的东西），
	// 套件已经齐备，于是只种一次账本（零网络）。
	ready, installed, err := Ensure(root, log, Hooks{}, "单测：首次启动")
	if err != nil || !ready {
		t.Fatalf("首次启动应当齐备：ready=%v err=%v\n日志：\n%s", ready, err, logText(log))
	}
	if installed {
		t.Error("首次启动不该安装任何东西（盘上已经齐备）")
	}
	if gate.syncCalls != 0 || gate.manifest != 0 {
		t.Fatalf("首次启动不该发网络请求：取包 %d 次、清单 %d 次", gate.syncCalls, gate.manifest)
	}

	// 玩家把本地弄乱：改一个受管配置、再删掉一个非起始必需的受管文件。
	if err := os.WriteFile(filepath.Join(root, filepath.FromSlash(playerPatchRel)),
		[]byte(`{"drop":"我自己调过的掉落率"}`), 0o644); err != nil {
		t.Fatal(err)
	}
	probeRel := "server/work/dfo_probe_tools/probe.exe"
	if err := os.Remove(filepath.Join(root, filepath.FromSlash(probeRel))); err != nil {
		t.Fatal(err)
	}
	before := snapRoot(t, root)
	ledgerBefore, err := os.ReadFile(filepath.Join(root, resourceLedgerRel))
	if err != nil {
		t.Fatal(err)
	}

	// 第二、三次启动（版本 ID 已记下且没变）：一步都不许动。
	for i := 2; i <= 3; i++ {
		logI := logbus.New(400)
		ready, installed, err := Ensure(root, logI, Hooks{}, fmt.Sprintf("单测：第 %d 次启动", i))
		if err != nil || !ready {
			t.Fatalf("第 %d 次启动应当齐备：ready=%v err=%v\n日志：\n%s", i, ready, err, logText(logI))
		}
		if installed {
			t.Errorf("第 %d 次启动不该安装任何东西", i)
		}
		if gate.syncCalls != 0 || gate.manifest != 0 {
			t.Errorf("第 %d 次启动不该发任何网络请求：取包 %d 次、清单 %d 次", i, gate.syncCalls, gate.manifest)
		}
		if text := logText(logI); !strings.Contains(text, "版本 ID 未变") {
			t.Errorf("第 %d 次启动的日志要说明为什么跳过校验：\n%s", i, text)
		}
	}

	// 逐字节核对：整个包根（含账本）一个字节都没被写。
	requireSameState(t, before, snapRoot(t, root))
	if after, err := os.ReadFile(filepath.Join(root, resourceLedgerRel)); err != nil || !bytes.Equal(after, ledgerBefore) {
		t.Errorf("账本不该被重写（版本 ID 没变）：err=%v", err)
	}
	// 玩家删掉的那个受管文件不许被补回来（那是显式动作的事）。
	if isFile(filepath.Join(root, filepath.FromSlash(probeRel))) {
		t.Errorf("常规启动不许把被删的受管文件补回来：%s", probeRel)
	}
	if got := string(mustReadFile(t, filepath.Join(root, filepath.FromSlash(playerPatchRel)))); got != `{"drop":"我自己调过的掉落率"}` {
		t.Errorf("玩家改过的受管文件必须逐字节保留，实际：%q", got)
	}
}

// 过渡路径（老账本：有受管文件记录、却没有版本 ID）→ 完整校验一次并盖上版本 ID；
// 从第二次启动起就是稳态的零网络、零写入。
//
// 现场那份 .launcher-resource-cache.json 正是这个状态（files 一大堆、source 与 local 都是空串）：
// 启动器刚重建过时它会走这一条，**只走一次**。
func TestEnsureTransitionLedgerStampsVersionIDThenGoesOffline(t *testing.T) {
	root := setupReadyRoot(t)
	gate := stubGate(t, "resource-gate-fp-v1")
	log := logbus.New(400)

	if ready, _, err := Ensure(root, log, Hooks{}, "单测：首次启动"); err != nil || !ready {
		t.Fatalf("首次启动应当齐备：ready=%v err=%v\n日志：\n%s", ready, err, logText(log))
	}
	if gate.syncCalls != 0 || gate.manifest != 0 {
		t.Fatalf("首次启动不该发网络请求：取包 %d 次、清单 %d 次", gate.syncCalls, gate.manifest)
	}

	// 把版本 ID 抹掉：等价于"升级前的账本"（受管文件记录还在，版本 ID 一个都没有）。
	editLedger(t, root, func(doc map[string]any) {
		doc["source"] = ""
		doc["local"] = ""
	})

	// 第二次启动：没有版本 ID → 完整校验一次（取包替身被调用一次；不额外拉清单）并盖上版本 ID。
	log2 := logbus.New(400)
	ready, _, err := Ensure(root, log2, Hooks{}, "单测：过渡轮")
	if err != nil || !ready {
		t.Fatalf("过渡轮应当齐备：ready=%v err=%v\n日志：\n%s", ready, err, logText(log2))
	}
	if gate.syncCalls != 1 {
		t.Fatalf("没有版本 ID 时应当完整校验一次（取包恰好 1 次），实际 %d 次", gate.syncCalls)
	}
	if gate.manifest != 0 {
		t.Errorf("完整校验自己会拉清单，闸门不该再先问一次：清单 %d 次", gate.manifest)
	}
	// 过渡轮不改受管文件本身（盘上本来就与发布版本一致），只盖版本 ID 与启动器指纹。
	raw, err := os.ReadFile(filepath.Join(root, resourceLedgerRel))
	if err != nil {
		t.Fatal(err)
	}
	var stamped map[string]any
	if err := json.Unmarshal(raw, &stamped); err != nil {
		t.Fatal(err)
	}
	if s, _ := stamped["source"].(string); s == "" {
		t.Errorf("过渡轮必须把清单指纹盖上（下一次启动才能走零网络分支）：%s", raw)
	}
	if l, _ := stamped["local"].(string); l == "" {
		t.Errorf("过渡轮必须把启动器指纹盖上：%s", raw)
	}

	// 第三次启动：稳态 —— 零取包、零清单、零写入（整棵包根逐字节一样）。
	after := snapRoot(t, root)
	log3 := logbus.New(400)
	ready, installed, err := Ensure(root, log3, Hooks{}, "单测：过渡轮之后")
	if err != nil || !ready || installed {
		t.Fatalf("过渡轮之后应当是零开销 no-op：ready=%v installed=%v err=%v\n日志：\n%s",
			ready, installed, err, logText(log3))
	}
	if gate.syncCalls != 1 || gate.manifest != 0 {
		t.Errorf("过渡轮之后不该再有网络：取包 %d 次（期望 1）、清单 %d 次（期望 0）", gate.syncCalls, gate.manifest)
	}
	requireSameState(t, after, snapRoot(t, root))
}

// 分支 C：账本里记着版本 ID、但启动器本体被换过（账本里的启动器指纹 ≠ 当前这份 exe）——
// 源上若已发新版，常规启动只**报告**，绝不下载、绝不替换、也不改账本。
//
// 这正是业主现场的形态：启动器刚重建过（版本 ID 因此"变了"），老实现会做完整校验并重新下载
// server-configs + server-bin；新口径下它只是一句"有新版可用"，应用它是显式动作。
func TestEnsureReportsAvailableUpdateWithoutDownloading(t *testing.T) {
	root := setupReadyRoot(t)
	gate := stubGate(t, "resource-gate-fp-v2")
	log := logbus.New(400)

	if ready, _, err := Ensure(root, log, Hooks{}, "单测：首次启动"); err != nil || !ready {
		t.Fatalf("首次启动应当齐备：ready=%v err=%v\n日志：\n%s", ready, err, logText(log))
	}
	// 账本记着"上一版启动器 + 上一版清单"，而源上已经是新版清单。
	ledgerBefore := editLedger(t, root, func(doc map[string]any) {
		doc["source"] = "resource-gate-fp-v1"
		doc["local"] = "旧启动器的指纹"
	})
	before := snapRoot(t, root)

	for i := 2; i <= 3; i++ {
		logI := logbus.New(400)
		ready, installed, err := Ensure(root, logI, Hooks{}, "单测：有新版可用")
		if err != nil || !ready {
			t.Fatalf("第 %d 次启动应当齐备（只报告，不阻断）：ready=%v err=%v\n日志：\n%s", i, ready, err, logText(logI))
		}
		if installed {
			t.Errorf("第 %d 次启动不该安装任何东西", i)
		}
		if gate.syncCalls != 0 {
			t.Errorf("第 %d 次启动一次包都不许取：%d 次", i, gate.syncCalls)
		}
		if text := logText(logI); !strings.Contains(text, "新版受管资源可用") {
			t.Errorf("第 %d 次启动必须报告有新版可用（要应用走「自检」/「更新」页）：\n%s", i, text)
		}
	}
	// 受管文件与账本都一个字节没动（没盖新版本 ID：盘上那份并没跟新版本核过）。
	requireSameState(t, before, snapRoot(t, root))
	if after, err := os.ReadFile(filepath.Join(root, resourceLedgerRel)); err != nil || string(after) != ledgerBefore {
		t.Errorf("这一轮不该写账本：err=%v", err)
	}
}
