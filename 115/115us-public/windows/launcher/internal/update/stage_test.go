package update

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"sync"
	"testing"
	"time"

	"dfolauncher/internal/logbus"
)

/* ------------------------------------------------------------------ 替身与工具 */

// stageSource 是一个最小的替身更新源（GitLab 方言）：tree 由 files 生成 blob SHA，
// raw 按路径返回内容。与 follow_test.go 的 mockGitLab 的区别：这里只关心"暂存/落地"两段，
// CheckResult 由用例直接构造，不需要 commits/compare。
type stageSource struct {
	mu     sync.Mutex
	files  map[string]string // 仓库路径 → 内容
	rawGot map[string]int    // 各路径的 raw 请求次数（断言"零请求复用"用）

	// block 非 nil 时，raw 请求到达后先关掉 started，再等 block 关闭才回内容 ——
	// 用来把"下载在途"这一刻钉住（那是本次改动的核心窗口）。
	block   chan struct{}
	started chan struct{}
	once    sync.Once
}

func (s *stageSource) hits(p string) int {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.rawGot[p]
}

func (s *stageSource) handler(t *testing.T) http.Handler {
	t.Helper()
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch {
		case strings.Contains(r.URL.Path, "/repository/tree"):
			paths := make([]string, 0, len(s.files))
			for p := range s.files {
				if strings.HasPrefix(p, "server/") {
					paths = append(paths, p)
				}
			}
			sort.Strings(paths)
			type treeEntry struct {
				Path string `json:"path"`
				Type string `json:"type"`
				ID   string `json:"id"`
			}
			out := []treeEntry{}
			for _, p := range paths {
				out = append(out, treeEntry{Path: p, Type: "blob", ID: blobSHA([]byte(s.files[p]))})
			}
			_ = writeJSON(w, out)
		case strings.Contains(r.URL.Path, "/repository/files/"):
			rest := r.URL.Path[strings.Index(r.URL.Path, "/repository/files/")+len("/repository/files/"):]
			rest = strings.TrimSuffix(rest, "/raw")
			p, err := url.PathUnescape(rest)
			if err != nil {
				http.Error(w, "bad path", http.StatusBadRequest)
				return
			}
			s.mu.Lock()
			if s.rawGot == nil {
				s.rawGot = map[string]int{}
			}
			s.rawGot[p]++
			content, ok := s.files[p]
			s.mu.Unlock()
			if !ok {
				http.NotFound(w, r)
				return
			}
			if s.block != nil {
				s.once.Do(func() { close(s.started) })
				<-s.block
			}
			_, _ = w.Write([]byte(content))
		default:
			http.NotFound(w, r)
		}
	})
}

func writeJSON(w http.ResponseWriter, v any) error {
	w.Header().Set("Content-Type", "application/json")
	data, err := json.Marshal(v)
	if err != nil {
		return err
	}
	_, err = w.Write(data)
	return err
}

// roundTripFunc 让用例注入"只在这一层失败"的传输层：DNS 不解析、TLS/EOF 断流、玩家取消
// 都能精确复现，且不会打到真网络。
type roundTripFunc func(*http.Request) (*http.Response, error)

func (f roundTripFunc) RoundTrip(r *http.Request) (*http.Response, error) { return f(r) }

// isRawRequest 判断是不是"取单个文件内容"的 raw 请求（GitLab 方言）。
func isRawRequest(r *http.Request) bool {
	return strings.Contains(r.URL.Path, "/repository/files/")
}

// disableSystemProxyForTest 关掉"直连失败 → Windows 系统代理兜底"这条路。
//
// 为什么必须：失败类用例要求结果与机器配置无关；开着系统代理时，DNS 不解析会真的去连一遍代理。
func disableSystemProxyForTest(t *testing.T) {
	t.Helper()
	sysProxyOnce.Do(func() {}) // 让 loadSystemProxy 不再读注册表
	sysProxyPlain, sysProxyMap = "", map[string]string{}
}

// resetUpdateMemCachesForTest 清掉进程内的清单/配额/分支缓存，模拟"关掉启动器再打开"：
// 续传必须只依赖盘上的暂存区与台账。
func resetUpdateMemCachesForTest() {
	treeCache.Lock()
	treeCache.m = map[string]map[string]string{}
	treeCache.Unlock()
	resetRefsCache()
	resetQuotaStates()
}

// snapshotLiveTree 把"活树"读成 相对路径 → 内容哈希 的快照。
//
// 刻意排除暂存区（包根 runtime/）与更新运行目录（server/work/dfo-lan/runtime：备份、
// 旧下载缓存）：那些是更新自己的产物、本来就该变；"活树"指玩家那套源码与运行数据。
func snapshotLiveTree(t *testing.T, root string) map[string]string {
	t.Helper()
	out := map[string]string{}
	err := filepath.WalkDir(root, func(p string, d os.DirEntry, err error) error {
		if err != nil {
			return err
		}
		rel, rerr := filepath.Rel(root, p)
		if rerr != nil {
			return rerr
		}
		rel = filepath.ToSlash(rel)
		if d.IsDir() {
			switch rel {
			case ".git", "runtime", "server/work/dfo-lan/runtime":
				return filepath.SkipDir
			}
			return nil
		}
		data, rerr := os.ReadFile(p)
		if rerr != nil {
			return nil
		}
		sum := sha256.Sum256(data)
		out[rel] = hex.EncodeToString(sum[:])
		return nil
	})
	if err != nil {
		t.Fatalf("遍历活树失败：%v", err)
	}
	return out
}

// diffTrees 返回两棵"活树"快照的第一处差异（空串 = 完全一致）。
func diffTrees(before, after map[string]string) string {
	for p, h := range before {
		if after[p] != h {
			return fmt.Sprintf("文件被改动或删除了：%s", p)
		}
	}
	for p := range after {
		if _, ok := before[p]; !ok {
			return fmt.Sprintf("多出了文件：%s", p)
		}
	}
	return ""
}

func readLive(t *testing.T, root, rel string) string {
	t.Helper()
	data, err := os.ReadFile(filepath.Join(root, filepath.FromSlash(rel)))
	if err != nil {
		t.Fatalf("读 %s 失败：%v", rel, err)
	}
	return string(data)
}

// dirExists 报告目录是否存在（fileExists 只认文件，暂存目录本身是目录）。
func dirExists(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.IsDir()
}

// seedStaged 预置一个"上次已经备好并校验过"的文件 + 台账条目，模拟"上一次运行留下的进度"。
func seedStaged(t *testing.T, root, sha, rel, content string) {
	t.Helper()
	dst := stagePath(root, sha, rel)
	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(dst, []byte(content), 0o644); err != nil {
		t.Fatal(err)
	}
	st := loadStageState(root, sha)
	if st.Files == nil {
		st.Files = map[string]stageEntry{}
	}
	st.SHA = sha
	st.Files[rel] = stageEntry{BlobSHA: blobSHA([]byte(content)), Size: int64(len(content)), At: "2026-10-06T01:00:00+08:00"}
	if err := saveStageState(root, sha, st); err != nil {
		t.Fatal(err)
	}
}

/* ------------------------------------------------------------------ before/after 判据 */

// TestApplyKeepsLiveTreeUntouchedWhileDownloading 是本次改动的 before/after 判据。
//
// 旧实现（apply 里先备份、先做删除、再逐个下载覆盖）在**下载还在途**的时候活树就已经被改了一半：
// 删除类已经落地、更新类还没写完 —— 正是业主现场"更新跑在服务端运行期间、失败后回滚"
// 那个长窗口。现在 Apply 也走"先暂存、再落地"，所以下载在途时活树必须一个字节都没变。
//
// 【before】旧实现：`server/gone.txt` 在下载在途时已经被删掉 → 本断言失败。
// 【after】现在：删除与覆盖都发生在暂存完成之后的落地阶段 → 通过。
func TestApplyKeepsLiveTreeUntouchedWhileDownloading(t *testing.T) {
	src := &stageSource{
		files:   map[string]string{"server/keep.txt": "new-keep"},
		block:   make(chan struct{}),
		started: make(chan struct{}),
	}
	srv := httptest.NewServer(src.handler(t))
	defer srv.Close()

	root := t.TempDir()
	writeFile(t, root, "server/gone.txt", "gone")
	writeFile(t, root, "server/keep.txt", "old-keep")
	// 这两份都是上一次同步写下的 ⇒ 本地改动保护认下它们，本用例要验的"暂存在途不动活树"
	// 才走得到下载那一步（否则它们会被当成本地改动放过，根本没有下载在途这一刻）。
	seedAppliedLedgerFiles(t, root, map[string]string{
		"server/gone.txt": "gone",
		"server/keep.txt": "old-keep",
	})
	res := CheckResult{
		Endpoint: srv.URL + "/owner/repo",
		Branch:   "main",
		Remote:   Commit{SHA: "deadbeef"},
		Files: []FileChange{
			{Path: "server/gone.txt", Action: ActionDelete},
			{Path: "server/keep.txt", Action: ActionUpdate},
		},
	}
	opt := Options{Root: root, client: srv.Client()}

	done := make(chan error, 1)
	go func() {
		_, err := Apply(context.Background(), opt, res)
		done <- err
	}()

	select {
	case <-src.started:
	case <-time.After(5 * time.Second):
		close(src.block)
		t.Fatal("raw 下载请求没有到达（用例前提不成立）")
	}
	if !fileExists(filepath.Join(root, "server", "gone.txt")) {
		t.Error("下载在途时删除类不许先落地 —— 旧实现就是在这里留下半更新的树")
	}
	if got := readLive(t, root, "server/keep.txt"); got != "old-keep" {
		t.Errorf("下载在途时活树内容不许变，实际 %q", got)
	}
	if fileExists(filepath.Join(root, "server", "work", "dfo-lan", "runtime", "update-backup")) {
		t.Error("备份只许在落地阶段做（暂存阶段不碰活树，也就不需要回滚点）")
	}
	close(src.block)
	if err := <-done; err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	if fileExists(filepath.Join(root, "server", "gone.txt")) {
		t.Error("落地之后删除类应当生效")
	}
	if got := readLive(t, root, "server/keep.txt"); got != "new-keep" {
		t.Errorf("落地之后内容应当是新版，实际 %q", got)
	}
}

/* ------------------------------------------------------------------ 空闲窗口 */

// 暂存成功之后：会话在跑 ⇒ **什么都不落地**、暂存完整、日志说明"在等空闲"；
// 只有空闲钩子（与编译挂在同一个收口上）触发时才落地。
func TestStagedUpdateAppliesOnlyAfterIdleHook(t *testing.T) {
	src := &stageSource{files: map[string]string{"server/a.txt": "new-a"}}
	srv := httptest.NewServer(src.handler(t))
	defer srv.Close()

	root := t.TempDir()
	writeFile(t, root, "server/a.txt", "old-a")
	// 本地那份是上一次同步写下的（应用台账）⇒ 本地改动保护放行，本用例要验的是"等空闲窗口"。
	seedAppliedLedgerFiles(t, root, map[string]string{"server/a.txt": "old-a"})
	const sha = "deadbeef"
	res := CheckResult{
		Endpoint: srv.URL + "/owner/repo",
		Branch:   "main",
		Remote:   Commit{SHA: sha},
		Files:    []FileChange{{Path: "server/a.txt", Action: ActionUpdate}},
	}
	log := logbus.New(50)
	opt := Options{Root: root, client: srv.Client(), Log: log}

	stage, err := Stage(context.Background(), opt, res)
	if err != nil {
		t.Fatalf("暂存失败：%v", err)
	}
	if !stage.Complete || stage.Total != 1 {
		t.Fatalf("暂存应当完整：%+v", stage)
	}
	if got := readLive(t, root, "server/a.txt"); got != "old-a" {
		t.Fatalf("暂存阶段绝不许改活树，实际 %q", got)
	}

	// 会话在跑：只排队，不落地。
	q := NewApplyQueue()
	if got := DecideAfterStage(true); got != QueueUntilIdle {
		t.Fatalf("会话在跑时必须排队等空闲窗口，实际决定 %v", got)
	}
	if !q.EnqueueForIdle(log, stage) {
		t.Fatal("第一次排队应当返回 true")
	}
	if !q.Pending() {
		t.Fatal("应当留下排队标记")
	}
	if !strings.Contains(logText(log), "等游戏会话空闲后自动应用") {
		t.Fatalf("日志必须让玩家看出在等空闲：\n%s", logText(log))
	}
	if got := readLive(t, root, "server/a.txt"); got != "old-a" {
		t.Fatalf("排队期间活树不许变，实际 %q", got)
	}

	// 空闲钩子：唯一的落地触发点（launcher 里与编译共用 onSessionIdle）。
	if !q.Begin() {
		t.Fatal("空闲钩子应当能拿到单飞位")
	}
	if !q.TakePending() {
		t.Fatal("钩子应当看到排队的更新")
	}
	out, err := ApplyStaged(context.Background(), opt, res, stage)
	q.End()
	if err != nil {
		t.Fatalf("落地失败：%v", err)
	}
	if out.Updated != 1 {
		t.Fatalf("落地计数不符：%+v", out)
	}
	if got := readLive(t, root, "server/a.txt"); got != "new-a" {
		t.Fatalf("落地后内容应当是新版，实际 %q", got)
	}
	if q.Pending() || q.Applying() {
		t.Fatal("落地之后队列应当清空")
	}
	if got := DecideAfterStage(false); got != ApplyNow {
		t.Fatalf("会话空闲时应当立刻落地，实际决定 %v", got)
	}
	if dirExists(StagingDir(root, sha)) {
		t.Error("落地成功后本次修订的暂存目录应当被清掉")
	}
}

/* ------------------------------------------------------------------ 应用前核验 */

// 暂存不完整（成品被删 / 只剩半截）⇒ 拒绝应用，并**点名**缺哪些文件；活树一个字节都不动。
func TestApplyStagedRefusesIncompleteStage(t *testing.T) {
	src := &stageSource{files: map[string]string{
		"server/a.txt": "new-a",
		"server/b.txt": "new-b",
	}}
	srv := httptest.NewServer(src.handler(t))
	defer srv.Close()

	root := t.TempDir()
	writeFile(t, root, "server/a.txt", "old-a")
	writeFile(t, root, "server/b.txt", "old-b")
	// 两份都是上一次同步写下的 ⇒ 本轮清单才真的含它们（本用例要验"暂存不完整就拒绝应用"）。
	seedAppliedLedgerFiles(t, root, map[string]string{
		"server/a.txt": "old-a",
		"server/b.txt": "old-b",
	})
	const sha = "deadbeef"
	res := CheckResult{
		Endpoint: srv.URL + "/owner/repo",
		Branch:   "main",
		Remote:   Commit{SHA: sha},
		Files: []FileChange{
			{Path: "server/a.txt", Action: ActionUpdate},
			{Path: "server/b.txt", Action: ActionUpdate},
		},
	}
	opt := Options{Root: root, client: srv.Client()}
	stage, err := Stage(context.Background(), opt, res)
	if err != nil || !stage.Complete {
		t.Fatalf("暂存应当成功：%+v（%v）", stage, err)
	}
	before := snapshotLiveTree(t, root)

	// 模拟"暂存盘上的东西不再是完整的"：a.txt 成品没了、b.txt 只剩半截。
	if err := os.Remove(stagePath(root, sha, "server/a.txt")); err != nil {
		t.Fatal(err)
	}
	if err := os.Remove(stagePath(root, sha, "server/b.txt")); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(stagePath(root, sha, "server/b.txt")+".part", []byte("new-"), 0o644); err != nil {
		t.Fatal(err)
	}

	_, err = ApplyStaged(context.Background(), opt, res, stage)
	if err == nil {
		t.Fatal("暂存不完整时必须拒绝应用")
	}
	msg := err.Error()
	for _, want := range []string{"拒绝应用", "server/a.txt", "server/b.txt"} {
		if !strings.Contains(msg, want) {
			t.Fatalf("报错必须点名缺哪些文件（缺少 %q）：%v", want, msg)
		}
	}
	if diff := diffTrees(before, snapshotLiveTree(t, root)); diff != "" {
		t.Fatalf("拒绝应用时活树不许变：%s", diff)
	}
	st, _ := LoadState(root)
	if st.BaselineSHA != "" {
		t.Fatalf("拒绝应用时基线不许推进：%q", st.BaselineSHA)
	}
	if !dirExists(StagingDir(root, sha)) {
		t.Error("拒绝应用时不许清暂存区（要能接着补下）")
	}
}

/* ------------------------------------------------------------------ 落地失败回滚 */

// 落地中途失败：必须整体回滚（已经删掉的文件被恢复），基线不推进，暂存区保留可重试。
//
// 造法：第二个落地目标没法写 —— 它的父路径在活树里是一个**普通文件**（`server/sub`），
// 于是 MkdirAll 必失败；而它前面那个删除动作已经生效，正好检验回滚把前者恢复回来。
// （不用"只读文件删除失败"：Windows 10 起的 POSIX 删除语义对只读文件也放行，用例会不稳。）
func TestApplyStagedRollsBackOnMidwayFailure(t *testing.T) {
	src := &stageSource{files: map[string]string{"server/sub/bad.txt": "bad-new"}}
	srv := httptest.NewServer(src.handler(t))
	defer srv.Close()

	root := t.TempDir()
	writeFile(t, root, "server/del1.txt", "one")
	writeFile(t, root, "server/sub", "this is a file, not a directory") // 障碍：父路径不是目录
	// 待删的那份是上一次同步写下的 ⇒ 删除动作真的会执行，本用例的"删除已生效再回滚"才成立。
	seedAppliedLedgerFiles(t, root, map[string]string{"server/del1.txt": "one"})

	const sha = "deadbeef"
	res := CheckResult{
		Endpoint: srv.URL + "/owner/repo",
		Branch:   "main",
		Remote:   Commit{SHA: sha},
		Files: []FileChange{
			{Path: "server/del1.txt", Action: ActionDelete},
			{Path: "server/sub/bad.txt", Action: ActionAdd},
		},
	}
	opt := Options{Root: root, client: srv.Client()}
	stage, err := Stage(context.Background(), opt, res)
	if err != nil || !stage.Complete {
		t.Fatalf("暂存应当成功（父路径的障碍只影响落地）：%+v（%v）", stage, err)
	}

	_, err = ApplyStaged(context.Background(), opt, res, stage)
	if err == nil {
		t.Fatal("写入被挡住时必须失败（不许报成功）")
	}
	if !strings.Contains(err.Error(), "写入 server/sub/bad.txt 失败") {
		t.Fatalf("报错应当点名写不进去的文件：%v", err)
	}
	if got := readLive(t, root, "server/del1.txt"); got != "one" {
		t.Fatalf("回滚必须把已经删掉的文件恢复回原内容，实际 %q", got)
	}
	if got := readLive(t, root, "server/sub"); got != "this is a file, not a directory" {
		t.Fatalf("障碍文件必须原样保留，实际 %q", got)
	}
	st, _ := LoadState(root)
	if st.BaselineSHA != "" {
		t.Fatalf("失败后基线不许推进：%q", st.BaselineSHA)
	}
	if !dirExists(StagingDir(root, sha)) {
		t.Error("落地失败时不许清暂存区（重试要用）")
	}
}

/* ------------------------------------------------------------------ 记账与清理 */

// 落地后的记账（新增/更新/删除/未变）与清理规则：成功之后本次修订的暂存目录、
// 被取代的其它修订暂存目录、旧 update-cache 都要清掉。
func TestApplyStagedAccountingAndCleanup(t *testing.T) {
	src := &stageSource{files: map[string]string{
		"server/a.txt":    "new-a",
		"server/same.txt": "same",
		"server/new.txt":  "new",
	}}
	srv := httptest.NewServer(src.handler(t))
	defer srv.Close()

	root := t.TempDir()
	writeFile(t, root, "server/a.txt", "old-a")
	writeFile(t, root, "server/same.txt", "same") // 已经与目标一致 ⇒ 计"未变"
	writeFile(t, root, "server/gone.txt", "gone")
	// 三份本地都存在的内容都是上一次同步写下的 ⇒ 更新与删除都照常执行（本用例要验记账口径）。
	seedAppliedLedgerFiles(t, root, map[string]string{
		"server/a.txt":    "old-a",
		"server/same.txt": "same",
		"server/gone.txt": "gone",
	})
	const sha = "deadbeef"

	// 被取代的修订的暂存目录 + 旧实现的 update-cache：都属于"过期资源"，要清掉。
	writeFile(t, StagingDir(root, "oldrevision"), "server/a.txt", "stale")
	writeFile(t, legacyCacheDir(root), filepath.ToSlash(filepath.Join(sha, "a.txt")), "stale")

	res := CheckResult{
		Endpoint: srv.URL + "/owner/repo",
		Branch:   "main",
		Remote:   Commit{SHA: sha},
		Files: []FileChange{
			{Path: "server/a.txt", Action: ActionUpdate},
			{Path: "server/same.txt", Action: ActionUpdate},
			{Path: "server/new.txt", Action: ActionAdd},
			{Path: "server/gone.txt", Action: ActionDelete},
		},
	}
	log := logbus.New(50)
	opt := Options{Root: root, client: srv.Client(), Log: log}

	stage, err := Stage(context.Background(), opt, res)
	if err != nil || !stage.Complete {
		t.Fatalf("暂存应当成功：%+v（%v）", stage, err)
	}
	// 规则①：暂存区只保留本次目标修订这一份。
	if dirExists(StagingDir(root, "oldrevision")) {
		t.Error("被取代的修订暂存目录应当在暂存开始时就清掉")
	}
	if dirExists(legacyCacheDir(root)) {
		t.Error("被暂存区取代的旧 update-cache 应当清掉")
	}
	if !dirExists(StagingDir(root, sha)) {
		t.Fatal("本次修订的暂存目录必须还在（还没落地）")
	}

	out, err := ApplyStaged(context.Background(), opt, res, stage)
	if err != nil {
		t.Fatalf("落地失败：%v", err)
	}
	if out.Added != 1 || out.Updated != 1 || out.Deleted != 1 || out.Unchanged != 1 {
		t.Fatalf("记账不符（期望 新增1/更新1/删除1/未变1）：%+v", out)
	}
	if out.Reconciled != 0 {
		t.Errorf("对账没有漏网文件可补：%+v", out)
	}
	if out.Backup == "" || !dirExists(out.Backup) {
		t.Errorf("落地必须有备份目录：%+v", out)
	}
	if fileExists(filepath.Join(root, "server", "gone.txt")) {
		t.Error("删除类应当生效")
	}
	if got := readLive(t, root, "server/new.txt"); got != "new" {
		t.Errorf("新增文件内容不对：%q", got)
	}
	// 规则②：落地成功之后连本次修订的暂存目录也清掉。
	if dirExists(StagingDir(root, sha)) {
		t.Error("落地成功后应当清掉本次修订的暂存目录")
	}
	if len(out.Cleaned) == 0 {
		t.Error("清理结果应当报给调用方（日志/排查要用）")
	}
	st, _ := LoadState(root)
	if st.BaselineSHA != sha {
		t.Fatalf("成功后基线应当推进到 %s，实际 %q", sha, st.BaselineSHA)
	}
}

/* ------------------------------------------------------------------ 失败类 */

// 业主现场那几种失败（DNS 不解析、TLS/EOF 断流、某个文件 404、玩家取消）都必须满足同一件事：
// **活树一个字节都不动**，而且暂存进度（已备好的成品、半截 .part、台账）全部留着，下次接着来。
func TestStageFailureClassesKeepLiveTreeAndProgress(t *testing.T) {
	speedUpRetries(t) // 失败类用例会走满 4 次重试退避，退避设 0 免得白等十几秒
	const sha = "deadbeef"
	newCase := func(t *testing.T) (Options, CheckResult, *logbus.Bus, string) {
		t.Helper()
		root := t.TempDir()
		writeFile(t, root, "server/live.txt", "live") // 活树哨兵
		// 上一次运行留下的进度：done.txt 已备好并校验过；half.txt 只剩半截。
		seedStaged(t, root, sha, "server/done.txt", "done-content")
		if err := os.WriteFile(stagePath(root, sha, "server/half.txt")+".part", []byte("half"), 0o644); err != nil {
			t.Fatal(err)
		}
		srv := httptest.NewServer((&stageSource{}).handler(t)) // 清单为空：本用例只关心失败与进度
		t.Cleanup(srv.Close)
		res := CheckResult{
			Endpoint: srv.URL + "/owner/repo",
			Branch:   "main",
			Remote:   Commit{SHA: sha},
			Files: []FileChange{
				{Path: "server/done.txt", Action: ActionAdd},
				{Path: "server/half.txt", Action: ActionAdd},
				{Path: "server/fail.txt", Action: ActionAdd},
			},
		}
		log := logbus.New(80)
		return Options{Root: root, client: srv.Client(), Log: log}, res, log, root
	}

	// DNS 不解析（业主真机现场：lookup raw.githubusercontent.com … no data of the requested type）。
	t.Run("DNS不解析", func(t *testing.T) {
		opt, res, log, root := newCase(t)
		disableSystemProxyForTest(t)
		base := opt.client
		opt.client = &http.Client{Transport: roundTripFunc(func(r *http.Request) (*http.Response, error) {
			if isRawRequest(r) {
				return nil, &net.DNSError{Err: "no such host", Name: "raw.githubusercontent.com", IsNotFound: true}
			}
			return base.Transport.RoundTrip(r)
		})}
		before := snapshotLiveTree(t, root)

		stage, err := Stage(context.Background(), opt, res)
		if err == nil {
			t.Fatal("主机不解析时必须报错")
		}
		var dns *net.DNSError
		if !errors.As(err, &dns) {
			t.Fatalf("错误链里应当保留 DNS 原文（玩家现场取证要看它）：%v", err)
		}
		assertNonDestructive(t, root, sha, before, stage)
		if !strings.Contains(logText(log), "暂存") {
			t.Errorf("日志应当说清这是暂存阶段：\n%s", logText(log))
		}
	})

	// TLS/EOF 断流（半截内容留在 .part，重试从断点续传）。
	t.Run("TLS断流", func(t *testing.T) {
		opt, res, _, root := newCase(t)
		disableSystemProxyForTest(t)
		base := opt.client
		opt.client = &http.Client{Transport: roundTripFunc(func(r *http.Request) (*http.Response, error) {
			if isRawRequest(r) {
				return &http.Response{
					StatusCode:    http.StatusOK,
					Header:        http.Header{},
					Body:          io.NopCloser(&errAfterReader{data: []byte("part-of-body")}),
					ContentLength: -1,
					Request:       r,
				}, nil
			}
			return base.Transport.RoundTrip(r)
		})}
		before := snapshotLiveTree(t, root)

		stage, err := Stage(context.Background(), opt, res)
		if err == nil {
			t.Fatal("连接被掐断时必须报错")
		}
		if !strings.Contains(err.Error(), "半截文件保留在") {
			t.Fatalf("断流报错必须保留既有措辞（可续传）：%v", err)
		}
		assertNonDestructive(t, root, sha, before, stage)
		if !hasPartial(stagePath(root, sha, "server/fail.txt")) {
			t.Error("断流必须留下半截文件（下次从断点续传）")
		}
	})

	// 某个文件 404（确定性错误，不重试；进度照旧保留）。
	t.Run("单个文件404", func(t *testing.T) {
		opt, res, _, root := newCase(t)
		disableSystemProxyForTest(t)
		base := opt.client
		opt.client = &http.Client{Transport: roundTripFunc(func(r *http.Request) (*http.Response, error) {
			if isRawRequest(r) {
				return &http.Response{
					StatusCode: http.StatusNotFound,
					Header:     http.Header{},
					Body:       io.NopCloser(strings.NewReader("")),
					Request:    r,
				}, nil
			}
			return base.Transport.RoundTrip(r)
		})}
		before := snapshotLiveTree(t, root)
		partPath := stagePath(root, sha, "server/half.txt") + ".part"
		partBefore, beforeErr := os.Stat(partPath)

		stage, err := Stage(context.Background(), opt, res)
		if err == nil {
			t.Fatal("上游没有这个文件时必须报错")
		}
		if !strings.Contains(err.Error(), "上游不存在该文件") {
			t.Fatalf("404 报错必须说清「上游没有这个文件」：%v", err)
		}
		assertNonDestructive(t, root, sha, before, stage)
		partAfter, afterErr := os.Stat(partPath)
		if beforeErr != nil || afterErr != nil || partAfter.Size() != partBefore.Size() {
			t.Error("404 是确定性错误，不该动已有的半截文件")
		}
	})

	// 玩家取消（关掉启动器/点了取消）：不是"下载失败"，是"这次没做完"，进度全在。
	t.Run("玩家取消", func(t *testing.T) {
		opt, res, _, root := newCase(t)
		disableSystemProxyForTest(t)
		ctx, cancel := context.WithCancel(context.Background())
		defer cancel()
		base := opt.client
		opt.client = &http.Client{Transport: roundTripFunc(func(r *http.Request) (*http.Response, error) {
			if isRawRequest(r) {
				cancel()
				return nil, context.Canceled
			}
			return base.Transport.RoundTrip(r)
		})}
		before := snapshotLiveTree(t, root)

		stage, err := Stage(ctx, opt, res)
		if err == nil {
			t.Fatal("取消时必须报错")
		}
		if !errors.Is(err, context.Canceled) {
			t.Fatalf("取消的错误链应当保留 context.Canceled：%v", err)
		}
		if !strings.Contains(err.Error(), "已中断") {
			t.Fatalf("取消的措辞应当说清是中断而可续传：%v", err)
		}
		assertNonDestructive(t, root, sha, before, stage)
	})
}

// assertNonDestructive 断言"这次失败没有破坏活树，也没有毁掉续传依据"。
func assertNonDestructive(t *testing.T, root, sha string, before map[string]string, stage StageResult) {
	t.Helper()
	if diff := diffTrees(before, snapshotLiveTree(t, root)); diff != "" {
		t.Fatalf("失败时活树必须一个字节都不变：%s", diff)
	}
	if !fileExists(stagePath(root, sha, "server/done.txt")) {
		t.Error("已经备好的文件不许被删（零请求复用的依据）")
	}
	st := loadStageState(root, sha)
	if _, ok := st.Files["server/done.txt"]; !ok {
		t.Error("台账里已备好的条目不许被删（跨进程续传的依据）")
	}
	if !hasPartial(stagePath(root, sha, "server/half.txt")) {
		t.Error("半截文件不许被删（断点续传的依据）")
	}
	if !stage.Complete && len(stage.Missing) == 0 {
		t.Error("失败时应当如实报出还没备齐的文件")
	}
}

// errAfterReader 先给一段内容、再报错 —— 复现"TLS/代理把连接掐在半截"。
type errAfterReader struct {
	data []byte
	done bool
}

func (r *errAfterReader) Read(p []byte) (int, error) {
	if !r.done {
		r.done = true
		return copy(p, r.data), nil
	}
	return 0, io.ErrUnexpectedEOF
}

/* ------------------------------------------------------------------ 接线处的源码级守门 */

// 把"落地必须挂在会话空闲的那个收口上"钉在**接线处**（cmd/launcher/main.go）。
//
// 与 syncbaseline_test.go 的 TestLauncherKeepsItemSwitchBaselineExplicit 同一手法：
// cmd/launcher 带一份要求提权的 rsrc.syso，测试二进制在普通权限下起不来（本仓既有约定），
// 所以调度规则本身在 internal/update 里单测（DecideAfterStage/ApplyQueue），
// 而"接线接在哪一行"用源码断言钉住。
func TestLauncherAppliesStagedUpdateOnlyInIdleHook(t *testing.T) {
	const rel = "../../cmd/launcher/main.go"
	src, err := os.ReadFile(rel)
	if err != nil {
		t.Skipf("找不到启动器源码 %s（单测只保证同仓可跑）：%v", rel, err)
	}
	text := string(src)

	// ① 会话变空闲的收口（onSessionIdle）必须接着做"已暂存更新的落地"。
	i := strings.Index(text, "onSessionIdle = func() {")
	if i < 0 {
		t.Fatal("cmd/launcher/main.go 里找不到 onSessionIdle 的定义")
	}
	idle := text[i:]
	if j := strings.Index(idle, "\n\t}\n"); j >= 0 {
		idle = idle[:j]
	}
	if !strings.Contains(idle, "runQueuedUpdate(triggerStop)") {
		t.Errorf("会话变空闲时必须接着落地已暂存的更新（与编译共用同一个收口）：\n%s", idle)
	}

	// ② 暂存完成后按会话状态分流：会话在跑 ⇒ 排队并**直接返回**（什么都不落地）。
	k := strings.Index(text, "if update.DecideAfterStage(sessionBusy()) == update.QueueUntilIdle {")
	if k < 0 {
		t.Fatal("runServerUpdate 里找不到「按会话状态决定落地时机」的分流")
	}
	branch := text[k:]
	if j := strings.Index(branch, "\n\t\t}\n"); j >= 0 {
		branch = branch[:j]
	}
	for _, want := range []string{"updateTask.EnqueueForIdle(log, stage)", "pendingUpdate = u", "return"} {
		if !strings.Contains(branch, want) {
			t.Errorf("会话在跑时必须「排队 + 直接返回」（缺少 %q）：\n%s", want, branch)
		}
	}

	// ③ 落地是"先暂存、再落地"两段：在 runServerUpdate 这一个闭包内，Stage 必须出现在
	//    applyStaged 之前；而落地本身只有 applyStaged 这一个执行体。
	if !strings.Contains(text, "applyStaged = func(u *stagedUpdate) {") ||
		!strings.Contains(text, "update.ApplyStaged(ctx, u.opt, u.res, u.stage)") {
		t.Error("落地必须只有 applyStaged 这一个执行体（内部调 update.ApplyStaged）")
	}
	ru := text[strings.Index(text, "runServerUpdate := func("):]
	if j := strings.Index(ru, "\n\t}\n"); j >= 0 {
		ru = ru[:j]
	}
	si, ai := strings.Index(ru, "update.Stage(ctx, opt, res)"), strings.Index(ru, "applyStaged(u)")
	if si < 0 || ai < 0 || si > ai {
		t.Errorf("必须先暂存（update.Stage）再落地（applyStaged）：暂存可以与会话并行，落地不行\n%s", ru)
	}

	// ④ 落地期间/有排队时不许启动会话（绝不让会话跑在正在被替换的源码树上）。
	g := strings.Index(text, `app.Handle("game.start"`)
	if g < 0 {
		t.Fatal("找不到 game.start 的处理函数")
	}
	start := text[g:]
	if j := strings.Index(start, "beforeSessionStart(repoRoot(), log, app, buildTask)"); j >= 0 {
		start = start[:j]
	}
	for _, want := range []string{"updateTask.Applying()", "updateTask.Pending()", "runQueuedUpdate(triggerStart)"} {
		if !strings.Contains(start, want) {
			t.Errorf("game.start 必须先处理「更新正在落地 / 已暂存待落地」（缺少 %q）", want)
		}
	}
}
