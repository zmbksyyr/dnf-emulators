// versiongate_test.go —— 「常规启动只做版本 ID 比对」的验收（业主 2026-10-05 再次收紧口径）。
//
// 业主原话：「并且不是每次启动都校验，而是我刚才说的，版本id对比，只要版本ID存在且没变，
// 不管本地文件怎么样都不要重新下载编译」。
//
// 这里逐分支钉住 gateByVersionID（常规启动的唯一闸门）：
//
//	分支 A  版本 ID 已记录且未变 → 零网络、零取包、零哈希、零写入，**根本不看盘**
//	        （玩家改过 / 删过 / 改坏了受管文件也不管 —— 那是显式动作的事）
//	空账本  盘上还没有任何受管文件的记录 → 零网络、零写入（首次补齐是 internal/prebuilt 的事）
//	分支 B  账本里有受管文件记录、却没有版本 ID（升级前的老账本）→ 完整校验一次并盖上版本 ID
//	分支 C  记着版本 ID、但启动器本体被换过 → 只拉一次源上的清单指纹（几 KB）：
//	        一致 ⇒ 记下新的启动器指纹；不一致 ⇒ 只报告"有新版可用"；拿不到 ⇒ 按一致处理
//
// "零写入"的判据是**整个包根的逐文件快照**（内容 + 大小 + mtime，含账本 .launcher-resource-cache.json），
// 与 internal/prebuilt/player_patch_test.go 的 snapRoot 同法：只有这样才能证明"一个字节都没写"。
package resources

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"io/fs"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/logbus"
)

// fileSnapshot 是一个文件的"没被写过"证据：内容哈希 + 大小 + mtime。
type fileSnapshot struct {
	Sum   string
	Size  int64
	MTime int64
}

// snapTree 记录包根下每个文件的状态（含账本本身）。
func snapTree(t *testing.T, root string) map[string]fileSnapshot {
	t.Helper()
	out := map[string]fileSnapshot{}
	if err := filepath.WalkDir(root, func(p string, d fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		if d.IsDir() {
			return nil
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
		out[filepath.ToSlash(rel)] = fileSnapshot{Sum: hex.EncodeToString(sum[:]), Size: info.Size(), MTime: info.ModTime().UnixNano()}
		return nil
	}); err != nil {
		t.Fatalf("遍历包根失败：%v", err)
	}
	return out
}

// requireSameTree 断言两份快照逐文件一致（内容 / 大小 / mtime 都一样 = 一个字节都没写）。
func requireSameTree(t *testing.T, before, after map[string]fileSnapshot) {
	t.Helper()
	requireSameTreeIgnoring(t, before, after)
}

// requireSameTreeIgnoring 同 requireSameTree，但放行几个"按口径允许被写"的路径（账本）。
func requireSameTreeIgnoring(t *testing.T, before, after map[string]fileSnapshot, ignore ...string) {
	t.Helper()
	skip := map[string]bool{}
	for _, rel := range ignore {
		skip[rel] = true
	}
	for rel, b := range before {
		if skip[rel] {
			continue
		}
		a, ok := after[rel]
		if !ok {
			t.Errorf("文件被删了：%s", rel)
			continue
		}
		if a != b {
			t.Errorf("文件被写了：%s（大小 %d→%d，mtime %d→%d，sha %s→%s）",
				rel, b.Size, a.Size, b.MTime, a.MTime, short(b.Sum), short(a.Sum))
		}
	}
	for rel := range after {
		if skip[rel] {
			continue
		}
		if _, ok := before[rel]; !ok {
			t.Errorf("多出了文件（不该写任何东西）：%s", rel)
		}
	}
}

// ledgerBytes 读账本原样字节（"账本一个字节都没动"的判据）。
func ledgerBytes(t *testing.T, root string) string {
	t.Helper()
	raw, err := os.ReadFile(filepath.Join(root, cacheRel))
	if err != nil {
		t.Fatalf("读账本失败：%v", err)
	}
	return string(raw)
}

// countLocalHashes 统计"本地受管文件被真算哈希"的次数（分支 A 必须是 0：连盘都不看）。
func countLocalHashes(t *testing.T) *int {
	t.Helper()
	old := hashLocalHook
	n := 0
	hashLocalHook = func(string) { n++ }
	t.Cleanup(func() { hashLocalHook = old })
	return &n
}

// clearVersionID 把账本里的版本 ID 抹掉（source/local 都清空），模拟"升级前的老账本"：
// 受管文件记录还在（有东西可核），但没有任何版本 ID 可比 —— 现场那份 .launcher-resource-cache.json
// 就是这个状态（files 一大堆、source 与 local 都是空串）。
func clearVersionID(t *testing.T, root string) {
	t.Helper()
	doc := loadCache(root)
	if len(doc.Files) == 0 {
		t.Fatal("用例前提：账本里应当已经有受管文件记录")
	}
	doc.Source, doc.Local = "", ""
	doc.save(root)
}

// newGateFixture 造好"版本 ID 已记录"的常规启动现场（与既有用例同一套替身）。
func newGateFixture(t *testing.T) (root string, src *fakeSource, vs *versionStub) {
	t.Helper()
	root = t.TempDir()
	src = newFakeSource()
	vs = &versionStub{manifest: src.manifestFingerprint(), launcher: "launcher-fp-v1"}
	withVersionStub(t, src, vs)
	establishVersionID(t, root, src)
	return root, src, vs
}

// 分支 A：版本 ID 已记录且没变 → **一步都不做**。
//
// 业主原话：「只要版本ID存在且没变，不管本地文件怎么样都不要重新下载编译」。
// 用例故意把本地弄成最坏的样子：一个受管文件被玩家改过、一个被删了、一个被改坏（内容不同）。
// 这三件在分支 A 上都**不许**被碰：不看盘、不算哈希、不取包、不补、不换。
func TestAutoStartBranchAIgnoresMissingCorruptAndEditedFiles(t *testing.T) {
	root, src, vs := newGateFixture(t)
	callsBefore, probesBefore := src.calls, vs.probes

	// ① 玩家改过 ② 被删了（杀软 / 玩家自己清的）③ 被改坏（同 size、内容不同）。
	const editedRel = "server/work/dfo-lan/configs/pvf-default.json"
	const deletedRel = "server/work/dfo_probe_tools/probe.exe"
	const corruptRel = "server/work/dfo-lan/bin/dfolauncher.exe"
	playerBody := `{"binary":"bin/wireprobe-pvf.exe","player":"我自己调过的掉落率"}`
	edited := writeLocal(t, root, editedRel, playerBody)
	if err := os.Remove(filepath.Join(root, filepath.FromSlash(deletedRel))); err != nil {
		t.Fatal(err)
	}
	writeLocal(t, root, corruptRel, strings.Repeat("X", len(src.files[corruptRel])))

	before := snapTree(t, root)
	hashes := countLocalHashes(t)
	log := logbus.New(50)
	rep, ran, err := SyncIfNeeded(context.Background(), root, root, false, log, Hooks{}, nil)
	if err != nil {
		t.Fatalf("常规启动不该报错：%v", err)
	}
	if ran {
		t.Errorf("版本 ID 未变时不该做任何校验（ran=true）：%+v", rep)
	}
	if src.calls != callsBefore {
		t.Errorf("版本 ID 未变时一次包都不该取（零下载）：%d → %d", callsBefore, src.calls)
	}
	if vs.probes != probesBefore {
		t.Errorf("版本 ID 未变时连清单都不该问（零网络）：%d → %d", probesBefore, vs.probes)
	}
	if *hashes != 0 {
		t.Errorf("版本 ID 未变时不该算任何本地哈希（不看盘），实际算了 %d 次", *hashes)
	}
	if rep.Changed() || strings.Contains(rep.Detail(), "新版受管资源可用") {
		t.Errorf("版本 ID 未变时不该有写入、也不该报有新版：%+v", rep)
	}
	if got := string(mustRead(t, edited)); got != playerBody {
		t.Errorf("玩家自己改过的受管文件必须原样保留，实际：%q", got)
	}
	if _, err := os.Stat(filepath.Join(root, filepath.FromSlash(deletedRel))); !os.IsNotExist(err) {
		t.Errorf("被删掉的受管文件在分支 A 上不许被补回来（那是显式动作的事），stat=%v", err)
	}
	// 零写入：整棵包根（含账本）逐文件、逐字节、逐 mtime 都没动。
	requireSameTree(t, before, snapTree(t, root))
	// 只许有一条日志，且必须说清"为什么跳过"。
	if lines := log.Snapshot(); len(lines) != 1 {
		t.Errorf("分支 A 只该留一条日志，实际 %d 条：\n%s", len(lines), logText(log))
	}
	if text := logText(log); !strings.Contains(text, "版本 ID 未变") || !strings.Contains(text, "跳过") {
		t.Errorf("日志必须说明为什么跳过这一步，实际：\n%s", text)
	}
}

// 空账本（盘上还没有任何受管文件的记录）→ 零网络、零写入，连账本都不建。
//
// 这是"只有一个 exe / 刚解压出来"的路线：首次补齐由 internal/prebuilt 的存在性链路负责
// （它有进度遮罩、DefaultStatus 与"清单里没有这个包"的说法），这一步不该替它先下载一轮，
// 否则"本地有环境"的玩家会被重复下载一次。
//
// 说明：这条是**回归守卫** —— 它钉住的是"空账本绝不能变成完整校验"，改动前后都成立。
func TestAutoStartEmptyLedgerIsOfflineNoOp(t *testing.T) {
	root := t.TempDir()
	src := newFakeSource()
	vs := &versionStub{manifest: src.manifestFingerprint(), launcher: "launcher-fp-v1"}
	withVersionStub(t, src, vs)
	// 盘上齐备，但账本一个都没有（刚解压出来 / 账本被清掉）。
	for rel, body := range src.files {
		writeLocal(t, root, rel, body)
	}

	before := snapTree(t, root)
	log := logbus.New(50)
	rep, ran, err := SyncIfNeeded(context.Background(), root, root, false, log, Hooks{}, nil)
	if err != nil || ran {
		t.Fatalf("空账本上不该做校验：ran=%v err=%v", ran, err)
	}
	if src.calls != 0 || vs.probes != 0 {
		t.Fatalf("空账本上不该发任何网络请求：取包 %d 次、清单 %d 次", src.calls, vs.probes)
	}
	if rep.Changed() {
		t.Fatalf("空账本上不该写任何受管文件：%+v", rep)
	}
	// 连账本都不该被这一步建出来（那是 prebuilt 补齐之后的 Seed 的事）。
	requireSameTree(t, before, snapTree(t, root))
	if _, err := os.Stat(filepath.Join(root, cacheRel)); !os.IsNotExist(err) {
		t.Errorf("这一步不该建账本，stat=%v", err)
	}
}

// 分支 B：账本里有受管文件记录、却没有版本 ID（升级前的老账本）→ 完整校验一次并盖上版本 ID。
//
// 这是**过渡路径**：只走这一次，走完账本里就有了版本 ID，之后每次启动都是分支 A 的零网络。
// 同时断言这一轮**不额外问源上的清单指纹**：完整校验本来就要拉清单，再先问一次纯属白发一个请求。
func TestAutoStartBranchBStampsVersionIDThenGoesOffline(t *testing.T) {
	root, src, vs := newGateFixture(t)
	clearVersionID(t, root) // 老账本：文件记录还在，版本 ID 没了
	callsBefore, probesBefore := src.calls, vs.probes

	log := logbus.New(200)
	rep, ran, err := SyncIfNeeded(context.Background(), root, root, false, log, Hooks{}, nil)
	if err != nil {
		t.Fatalf("过渡路径不该报错：%v", err)
	}
	if !ran {
		t.Fatalf("账本里没有版本 ID 时必须完整校验一次，实际 ran=false：%+v", rep)
	}
	if src.calls != callsBefore+1 {
		t.Errorf("没有版本 ID 时应当完整校验一次（取包替身恰好被调用一次）：%d → %d", callsBefore, src.calls)
	}
	if vs.probes != probesBefore {
		t.Errorf("完整校验自己会拉清单，闸门不该再先问一次（零多余网络）：%d → %d", probesBefore, vs.probes)
	}
	cache := loadCache(root)
	if cache.Source == "" || cache.Local == "" {
		t.Fatalf("完整校验后必须把版本 ID 盖上（清单指纹 + 启动器指纹）：source=%q local=%q", cache.Source, cache.Local)
	}
	after := snapTree(t, root)

	// 第二次启动：分支 A —— 零取包、零清单请求、零写入（含账本逐字节一样）。
	log2 := logbus.New(200)
	rep2, ran2, err2 := SyncIfNeeded(context.Background(), root, root, false, log2, Hooks{}, nil)
	if err2 != nil || ran2 {
		t.Fatalf("第二次启动应当是「跳过」：ran=%v err=%v %+v", ran2, err2, rep2)
	}
	if src.calls != callsBefore+1 || vs.probes != probesBefore {
		t.Errorf("第二次启动不该再有网络：取包 %d（期望 %d）、清单 %d（期望 %d）",
			src.calls, callsBefore+1, vs.probes, probesBefore)
	}
	requireSameTree(t, after, snapTree(t, root))
	if text := logText(log2); !strings.Contains(text, "版本 ID 未变") {
		t.Errorf("第二次启动的日志要说明版本 ID 已记下、跳过校验：\n%s", text)
	}
}

// 分支 C·清单指纹一致：记着版本 ID，但启动器本体被换过（发布方只换了 exe、没换包定义）
// → 只拉一次清单指纹（几 KB），顺手把新的启动器指纹记下，**别的什么都不做**：
// 不取包、不算本地哈希、不动盘上任何受管文件（缺的也不补）。
func TestAutoStartBranchCStampsNewLocalFingerprintWhenManifestMatches(t *testing.T) {
	root, src, vs := newGateFixture(t)

	// 本地缺一个受管文件（不是起始必需的那几件），并且启动器换了一版。
	const missingRel = "server/work/dfo_probe_tools/probe.exe"
	if err := os.Remove(filepath.Join(root, filepath.FromSlash(missingRel))); err != nil {
		t.Fatal(err)
	}
	vs.launcher = "launcher-fp-v2"
	callsBefore := src.calls
	hashes := countLocalHashes(t)
	before := snapTree(t, root)

	log := logbus.New(200)
	rep, ran, err := SyncIfNeeded(context.Background(), root, root, false, log, Hooks{}, nil)
	if err != nil {
		t.Fatalf("常规启动不该报错：%v", err)
	}
	if ran {
		t.Errorf("清单指纹一致 ⇒ 版本 ID 未变 ⇒ 不该做完整校验：%+v", rep)
	}
	if vs.probes != 1 {
		t.Errorf("启动器换过 → 这一轮应当问一次源上的清单指纹，实际 %d 次", vs.probes)
	}
	if src.calls != callsBefore {
		t.Errorf("清单指纹一致时不该取包（零下载）：%d → %d", callsBefore, src.calls)
	}
	if *hashes != 0 {
		t.Errorf("清单指纹一致时不该算本地哈希（不看盘），实际算了 %d 次", *hashes)
	}
	if _, err := os.Stat(filepath.Join(root, filepath.FromSlash(missingRel))); !os.IsNotExist(err) {
		t.Errorf("分支 C 上缺失的受管文件不许被补回来（那是显式动作的事），stat=%v", err)
	}
	// 受管文件零写入；账本是允许写的那一处（要记下新的启动器指纹）。
	requireSameTreeIgnoring(t, before, snapTree(t, root), cacheRel)
	cache := loadCache(root)
	if cache.Local != vs.launcher {
		t.Errorf("应当把新的启动器指纹记进账本（下次省掉这次清单请求），实际 local=%q", cache.Local)
	}
	if cache.Source != vs.manifest {
		t.Errorf("清单指纹没变，账本里的版本 ID 不许被改：%q → %q", vs.manifest, cache.Source)
	}
	if text := logText(log); !strings.Contains(text, "版本 ID 未变") {
		t.Errorf("日志要说明为什么跳过：\n%s", text)
	}

	// 第二次启动：启动器指纹已记下 → 连清单请求都不该发（零网络）。
	after := snapTree(t, root)
	log2 := logbus.New(200)
	if rep2, ran2, err2 := SyncIfNeeded(context.Background(), root, root, false, log2, Hooks{}, nil); err2 != nil || ran2 {
		t.Fatalf("第二次启动应当同样是「跳过」：ran=%v err=%v %+v", ran2, err2, rep2)
	}
	if vs.probes != 1 || src.calls != callsBefore {
		t.Errorf("第二次启动不该再有网络：清单 %d 次（期望 1）、取包 %d 次（期望 %d）", vs.probes, src.calls, callsBefore)
	}
	requireSameTree(t, after, snapTree(t, root))
}

// 分支 C·清单指纹不一致：发布方发了新版，而**本地齐备** → 只报告，不下载、不替换、不盖新版本 ID。
//
// 这正是业主现场那条：启动器刚重建过，于是版本 ID 变了 —— 老实现会做完整校验并重新下载
// server-configs + server-bin（29 MB+），即使盘上什么都不缺。新口径：报一句"有新版可用"，
// 应用它是显式动作（自检 / 更新页 / SyncForced）。
func TestAutoStartVersionChangedReportsOnlyWithoutFetchOrReplace(t *testing.T) {
	root, src, vs := newGateFixture(t)

	// 玩家自己改过一份受管文件（补丁）—— 分支 C 上绝不能被换成发布版本。
	const rel = "server/work/dfo-lan/configs/pvf-default.json"
	playerBody := `{"binary":"bin/wireprobe-pvf.exe","player":"我的补丁"}`
	edited := writeLocal(t, root, rel, playerBody)

	// 发布方发了新版：包定义变了（清单指纹变）+ 启动器 exe 被替换（指纹变）。
	src.version = 2
	vs.manifest = src.manifestFingerprint()
	vs.launcher = "launcher-fp-v2"
	recordedSource := loadCache(root).Source
	if recordedSource == vs.manifest {
		t.Fatal("用例前提：新版清单指纹必须与账本里记的不同")
	}

	callsBefore := src.calls
	ledgerBefore := ledgerBytes(t, root)
	before := snapTree(t, root)
	log := logbus.New(200)
	rep, ran, err := SyncIfNeeded(context.Background(), root, root, false, log, Hooks{}, nil)
	if err != nil {
		t.Fatalf("常规启动不该报错：%v", err)
	}
	if ran {
		t.Errorf("有新版可用也不该在常规启动里做完整校验：%+v", rep)
	}
	if vs.probes != 1 {
		t.Errorf("启动器换过 → 应当问一次源上的清单指纹，实际 %d 次", vs.probes)
	}
	if src.calls != callsBefore {
		t.Errorf("有新版可用时**一次包都不许取**（业主：本地有环境就不该重新下载）：%d → %d", callsBefore, src.calls)
	}
	if len(rep.Replaced) != 0 || rep.Changed() {
		t.Errorf("常规启动不许替换/补齐任何文件：%+v", rep)
	}
	if got := string(mustRead(t, edited)); got != playerBody {
		t.Errorf("玩家改过的文件必须原样保留（要换成发布版本得走显式动作），实际：%q", got)
	}
	if loadCache(root).Source != recordedSource {
		t.Errorf("盘上那份并没有跟新版本核过，账本里的版本 ID 不许被改成新版：%q → %q",
			recordedSource, loadCache(root).Source)
	}
	if ledgerBytes(t, root) != ledgerBefore {
		t.Errorf("这一轮不该写账本（新版本 ID 没盖、启动器指纹也没记）：\n前：%s\n后：%s", ledgerBefore, ledgerBytes(t, root))
	}
	requireSameTree(t, before, snapTree(t, root))
	// 必须报告出来（日志一行 + 报告字段），否则「有新版」这件事玩家永远不知道。
	if text := logText(log); !strings.Contains(text, "新版受管资源可用") {
		t.Errorf("日志必须报告「有新版受管资源可用」，实际：\n%s", text)
	}
	if detail := rep.Detail(); !strings.Contains(detail, "新版受管资源可用") {
		t.Errorf("报告里也要能看出「有新版可用」（应用它走「自检」/「更新」页），实际：%q", detail)
	}

	// 第二次启动：状态没变 → 还是不取包、不写盘（账本逐字节一样）。
	log2 := logbus.New(200)
	if rep2, ran2, err2 := SyncIfNeeded(context.Background(), root, root, false, log2, Hooks{}, nil); err2 != nil || ran2 {
		t.Fatalf("第二次启动应当同样只报告：ran=%v err=%v %+v", ran2, err2, rep2)
	}
	if src.calls != callsBefore {
		t.Errorf("第二次启动仍然一次包都不许取：%d → %d", callsBefore, src.calls)
	}
	if ledgerBytes(t, root) != ledgerBefore {
		t.Errorf("第二次启动也不该写账本：\n前：%s\n后：%s", ledgerBefore, ledgerBytes(t, root))
	}
	requireSameTree(t, before, snapTree(t, root))
}

// 分支 C·清单拿不到（离线 / 源不可用）：按"一致"处理 —— 跳过，不报错、不阻断启动。
//
// 顺带记下启动器指纹：否则离线玩家每次启动都要白等一次清单请求超时
// （现场口径：常规启动不该每次都去校验）。真漏掉的新版由显式动作兜住。
func TestAutoStartUnreachableManifestSkipsWithoutError(t *testing.T) {
	root, src, vs := newGateFixture(t)

	// 本地缺一个受管文件、并且启动器换过 —— 两者都不该改变"拿不到清单 ⇒ 跳过"的结论。
	const missingRel = "server/work/dfo_probe_tools/probe.exe"
	if err := os.Remove(filepath.Join(root, filepath.FromSlash(missingRel))); err != nil {
		t.Fatal(err)
	}
	vs.err = errors.New("dial tcp 10.0.0.1:443: connectex: 由于目标计算机积极拒绝，无法连接")
	vs.launcher = "launcher-fp-v2"
	callsBefore := src.calls
	before := snapTree(t, root)

	log := logbus.New(200)
	rep, ran, err := SyncIfNeeded(context.Background(), root, root, false, log, Hooks{}, nil)
	if err != nil {
		t.Fatalf("拿不到清单绝不能阻断启动：%v", err)
	}
	if ran {
		t.Errorf("拿不到清单时不该做完整校验：%+v", rep)
	}
	if vs.probes != 1 {
		t.Errorf("启动器换过 → 这一轮问一次清单（拿不到是它自己的事），实际 %d 次", vs.probes)
	}
	if src.calls != callsBefore {
		t.Errorf("拿不到清单时一次包都不该取：%d → %d", callsBefore, src.calls)
	}
	if _, err := os.Stat(filepath.Join(root, filepath.FromSlash(missingRel))); !os.IsNotExist(err) {
		t.Errorf("这一轮不该补任何文件，stat=%v", err)
	}
	requireSameTreeIgnoring(t, before, snapTree(t, root), cacheRel)
	if cache := loadCache(root); cache.Local != vs.launcher {
		t.Errorf("按「一致」处理时应当记下启动器指纹（免得下次又白等一次超时），实际 local=%q", cache.Local)
	}
	if text := logText(log); !strings.Contains(text, "拿不到发布清单指纹") {
		t.Errorf("日志要如实说明拿不到清单、这一轮跳过了：\n%s", text)
	}

	// 第二次启动：启动器指纹已记下 → 不再请求清单（离线玩家每次启动都白等一次超时是不能接受的）。
	log2 := logbus.New(200)
	if _, ran2, err2 := SyncIfNeeded(context.Background(), root, root, false, log2, Hooks{}, nil); err2 != nil || ran2 {
		t.Fatalf("第二次启动应当同样是「跳过」：ran=%v err=%v", ran2, err2)
	}
	if vs.probes != 1 {
		t.Errorf("第二次启动不该再问清单：%d 次（期望 1）", vs.probes)
	}
}

// 日志里那句"核对 N 个受管文件：缺失补下 a 个、过期替换 b 个、保持一致 c 个"必须自己加得起来。
//
// 2026-10-05 现场：日志打出"核对 224 个受管文件：缺失补下 27 个、过期替换 2 个、保持一致 83 个"，
// 27+2+83=112，224 恰好是它的两倍 —— 因为 syncAll 的 WalkDir 回调与 syncOne 各自给
// rep.Checked 加了一次，同一个文件被数了两遍。这条钉住不变式：
//
//	Checked == Missing + Replaced + StaleKept + Unchanged
func TestReportTallyCountsEachExaminedFileOnce(t *testing.T) {
	root := t.TempDir()
	src := newFakeSource()
	withFakeSource(t, src, true)

	// 五个受管文件：三个与发布版本逐字节一致、一个过期、一个缺失。
	const staleRel = "server/work/dfo-lan/bin/wireprobe-pvf.exe"
	const missingRel = "server/work/dfo_probe_tools/probe.exe"
	writeLocal(t, root, staleRel, "MZ-OLD-BYTES")
	for rel, body := range src.files {
		if rel == staleRel || rel == missingRel {
			continue
		}
		writeLocal(t, root, rel, body)
	}

	log := logbus.New(200)
	rep, err := Sync(context.Background(), root, root, log, Hooks{}, nil)
	if err != nil {
		t.Fatalf("完整校验失败：%v", err)
	}
	total := len(src.files)
	if rep.Checked != total {
		t.Errorf("这一轮真正看过 %d 个受管文件，Checked 应当就是 %d（每个文件只能数一次）", total, total)
	}
	sum := len(rep.Missing) + len(rep.Replaced) + len(rep.StaleKept) + len(rep.Unchanged)
	if sum != rep.Checked {
		t.Errorf("那行日志必须自己加得起来：Checked=%d，而 缺失 %d + 替换 %d + 保留 %d + 一致 %d = %d",
			rep.Checked, len(rep.Missing), len(rep.Replaced), len(rep.StaleKept), len(rep.Unchanged), sum)
	}
	detail := rep.Detail()
	if !strings.Contains(detail, "核对 5 个受管文件") || !strings.Contains(detail, "缺失补下 1 个") ||
		!strings.Contains(detail, "过期替换 1 个") || !strings.Contains(detail, "保持一致 3 个") {
		t.Errorf("摘要那句话不对：%q", detail)
	}
}

// 关掉自动替换时，"过期保留"的那一类也必须有名字 —— 否则那行日志同样会加不起来
// （现场那行只列了缺失/替换/一致三类）。
func TestReportTallyNamesStaleKeptSoTheLineAddsUp(t *testing.T) {
	root := t.TempDir()
	src := newFakeSource()
	withFakeSource(t, src, false) // autoReplace=false

	const staleRel = "server/work/dfo-lan/bin/wireprobe-pvf.exe"
	writeLocal(t, root, staleRel, "MZ-OLD-BYTES")
	for rel, body := range src.files {
		if rel == staleRel {
			continue
		}
		writeLocal(t, root, rel, body)
	}

	rep, err := Sync(context.Background(), root, root, logbus.New(200), Hooks{}, nil)
	if err != nil {
		t.Fatalf("完整校验失败：%v", err)
	}
	if len(rep.StaleKept) != 1 || len(rep.Replaced) != 0 {
		t.Fatalf("关掉自动替换时不该替换，且应当记下 1 个过期保留：%+v", rep)
	}
	sum := len(rep.Missing) + len(rep.Replaced) + len(rep.StaleKept) + len(rep.Unchanged)
	if sum != rep.Checked {
		t.Errorf("那行日志必须自己加得起来：Checked=%d，而 缺失 %d + 替换 %d + 保留 %d + 一致 %d = %d",
			rep.Checked, len(rep.Missing), len(rep.Replaced), len(rep.StaleKept), len(rep.Unchanged), sum)
	}
	if detail := rep.Detail(); !strings.Contains(detail, "过期保留 1 个") {
		t.Errorf("摘要那句话必须点名「过期保留」这一类，否则数字对不上：%q", detail)
	}
}
