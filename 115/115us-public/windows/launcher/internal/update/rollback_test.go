package update

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"testing"
)

// 本文件验证用户 2026-10-04 纠正后的语义：**本地回退**。
//
//	Options.TargetRef = 某个更旧的提交 → Check 以它为远端目标，Apply 把本地源码恢复成那一版
//	（该提交之后新增的文件被删除、改动的文件回退），**跟随目标（Branch）保持不变**，
//	于是回退之后照旧"检查更新"就能再往前走回最新。
//
// ⚠️ 其中"该提交之后新增的文件被删除"这一半只有一个来源：compare(基线 → 目标)。
// GitLab 的 compare 默认是三点比较，反向请求（from=较新的基线、to=较旧的目标）回的是
// commits 0 / diffs 0，所以 checkOne 认下这个空集并补一枪 straight=true —— 删除动作与
// UpstreamTouched（v1.8.3 那条"两边都改"判据的唯一来源）都靠这一枪回来。
// 本文件的 mock 因此按接口的**方向语义**建模（见 rollbackMock.compareDiffs），不是无条件
// 双向对称：那样会像以前一样"用例绿、真机坏"。护栏见 TestRollbackMustSeeDeletionsAndUpstreamTouched
// 与 TestForwardUpdateDoesNotRefetchCompare（正向不许补这一枪）。

// rollbackMock 是一个只有两个提交的迷你仓库：
//
//	main(N)：a.txt=A-new、keep.txt=K、added.txt=NEW
//	O      ：a.txt=A-old、keep.txt=K（没有 added.txt）
type rollbackMock struct {
	shaNew string
	shaOld string
	// extraDiffs 追加到 compare 的 diffs 里，用于构造"上游删除了某个路径"这类场景。
	extraDiffs []map[string]any
	// compareStraights 记录每次 compare 请求带来的 straight 参数（空串 = 没带，走默认三点比较）。
	// 用来钉住"正向只打一枪、反向才补两点比较"这条预算约束 —— 检查更新那条路的 ctx 只有 60 秒。
	compareStraights []string
}

func (m *rollbackMock) commit(ref string) map[string]any {
	sha, msg := m.shaOld, "旧提交"
	if strings.EqualFold(ref, "main") || ref == m.shaNew {
		sha, msg = m.shaNew, "新提交"
	}
	return map[string]any{"id": sha, "short_id": sha[:8], "title": msg,
		"author_name": "upstream", "created_at": "2026-10-04T20:00:00.000+08:00"}
}

func (m *rollbackMock) snap(ref string) map[string]string {
	if strings.EqualFold(ref, "main") || ref == m.shaNew {
		return map[string]string{
			"server/a.txt":     "A-new\n",
			"server/keep.txt":  "K\n",
			"server/added.txt": "NEW\n",
		}
	}
	return map[string]string{
		"server/a.txt":    "A-old\n",
		"server/keep.txt": "K\n",
	}
}

// isTip 判断一个 ref 解析出来是不是较新那笔提交（main / shaNew）。
// 与 snap、commit 两处的判据保持同一写法：本 mock 里 shaOld 是 shaNew 的祖先，一条直线。
func (m *rollbackMock) isTip(ref string) bool {
	return strings.EqualFold(ref, "main") || ref == m.shaNew
}

// compareDiffs 按 **GitLab compare 接口的真实方向语义**产出 diffs。
//
// 旧实现无条件做双向对称差异（凡是两边内容不同就报一条，反向也报），比真实接口宽容，
// 于是"回退时 compare 回空"这件事在用例里永远不复现 —— 下面这两条才是接口本来的行为：
//
//   - 默认（不带 straight）是三点比较 `from...to`：只报 to 相对 merge base 的变化。
//     from=新、to=旧（回退 / 切到旧版本）时 to 本身就是 merge base ⇒ **commits 0 / diffs 0**。
//     2026-10-12 实测 gitgud.io/fuckworld/115：from=2bec94ba&to=e487a5fd ⇒ 0 条。
//   - straight=true 是两点比较 `from to`：两个方向都报完整差异（同一对 SHA ⇒ 24 条，其中 14 条 deleted_file）。
//
// 正向（from=旧、to=新）时两点与三点等价（from 是 to 的祖先），所以下面只在"反向且没带 straight"
// 这一格收回差异，其余路径照旧。
func (m *rollbackMock) compareDiffs(fromRef, toRef string, straight bool) []map[string]any {
	if !straight && m.isTip(fromRef) && !m.isTip(toRef) {
		return nil
	}
	from, to := m.snap(fromRef), m.snap(toRef)
	diffs := []map[string]any{}
	for path := range to {
		old, existed := from[path]
		switch {
		case !existed:
			diffs = append(diffs, map[string]any{"new_path": path, "old_path": path, "new_file": true})
		case old != to[path]:
			diffs = append(diffs, map[string]any{"new_path": path, "old_path": path})
		}
	}
	for path := range from {
		if _, ok := to[path]; !ok {
			diffs = append(diffs, map[string]any{"new_path": path, "old_path": path, "deleted_file": true})
		}
	}
	return diffs
}

func (m *rollbackMock) handler(t *testing.T) http.Handler {
	t.Helper()
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		p, q := r.URL.Path, r.URL.Query()
		switch {
		case strings.HasSuffix(p, "/repository/commits"):
			_ = json.NewEncoder(w).Encode([]map[string]any{m.commit(q.Get("ref_name"))})
		case strings.HasSuffix(p, "/repository/compare"):
			m.compareStraights = append(m.compareStraights, q.Get("straight"))
			diffs := m.compareDiffs(q.Get("from"), q.Get("to"), q.Get("straight") == "true")
			// extraDiffs 是"响应里就是这几条"的人工注入（用来构造某条 diff 落在
			// localMaintained 闸门上的场景），不参与上面那套方向规则。
			diffs = append(diffs, m.extraDiffs...)
			_ = json.NewEncoder(w).Encode(map[string]any{"commits": []map[string]any{}, "diffs": diffs})
		case strings.Contains(p, "/repository/tree"):
			snap := m.snap(q.Get("ref"))
			paths := make([]string, 0, len(snap))
			for path := range snap {
				paths = append(paths, path)
			}
			sort.Strings(paths)
			type treeEntry struct {
				Path string `json:"path"`
				Type string `json:"type"`
				ID   string `json:"id"`
			}
			out := []treeEntry{}
			for _, path := range paths {
				out = append(out, treeEntry{Path: path, Type: "blob", ID: blobSHA([]byte(snap[path]))})
			}
			_ = json.NewEncoder(w).Encode(out)
		case strings.Contains(p, "/repository/files/"):
			rest := p[strings.Index(p, "/repository/files/")+len("/repository/files/"):]
			rest = strings.TrimSuffix(rest, "/raw")
			path, err := url.PathUnescape(rest)
			if err != nil {
				http.Error(w, "bad path", http.StatusBadRequest)
				return
			}
			content, ok := m.snap(q.Get("ref"))[path]
			if !ok {
				http.NotFound(w, r)
				return
			}
			_, _ = w.Write([]byte(content))
		default:
			http.NotFound(w, r)
		}
	})
}

func TestTargetRefRollsBackLocalSource(t *testing.T) {
	m := &rollbackMock{
		shaNew: "1111111111111111111111111111111111111111",
		shaOld: "2222222222222222222222222222222222222222",
	}
	srv := httptest.NewServer(m.handler(t))
	t.Cleanup(srv.Close)
	root := t.TempDir()
	srcDir := filepath.Join(root, "server", "work", "dfo-lan")
	if err := os.MkdirAll(srcDir, 0o755); err != nil {
		t.Fatal(err)
	}
	opt := Options{Endpoint: srv.URL + "/user/repo", Branch: "main", Root: root}

	// 本地当前状态 = 新提交（main 的最新）
	local := map[string]string{
		"server/a.txt":     "A-new\n",
		"server/keep.txt":  "K\n",
		"server/added.txt": "NEW\n",
	}
	for path, content := range local {
		full := filepath.Join(root, filepath.FromSlash(path))
		if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(full, []byte(content), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	if err := SetBaseline(root, opt.Endpoint, "main", m.shaNew); err != nil {
		t.Fatal(err)
	}

	// ---- 回退：目标 = 旧提交 ----
	rb := opt
	rb.TargetRef = m.shaOld
	res, err := Check(context.Background(), rb)
	if err != nil {
		t.Fatalf("Check(回退) 失败：%v", err)
	}
	if res.Remote.SHA != m.shaOld {
		t.Fatalf("目标应为旧提交，实际 %s", res.Remote.SHA)
	}
	if res.Branch != "main" {
		t.Errorf("跟随目标不应被改动，实际 %q", res.Branch)
	}
	if res.TargetRef != m.shaOld {
		t.Errorf("TargetRef 应记录所选提交，实际 %q", res.TargetRef)
	}
	if !res.HasUpdate {
		t.Fatal("回退应当被识别为有变化")
	}
	var updated, deleted []string
	for _, f := range res.Files {
		switch {
		case f.Action == ActionDelete:
			deleted = append(deleted, f.Path)
		default:
			updated = append(updated, f.Path)
		}
	}
	if strings.Join(updated, ",") != "server/a.txt" {
		t.Errorf("应只回退 a.txt，实际更新清单 %v", updated)
	}
	if strings.Join(deleted, ",") != "server/added.txt" {
		t.Errorf("应删除新提交才有的 added.txt，实际删除清单 %v", deleted)
	}

	out, err := Apply(context.Background(), rb, res)
	if err != nil {
		t.Fatalf("Apply(回退) 失败：%v", err)
	}
	if out.Updated != 1 || out.Deleted != 1 {
		t.Errorf("回退结果应为 更新1/删除1，实际 更新%d/删除%d", out.Updated, out.Deleted)
	}
	gotA, _ := os.ReadFile(filepath.Join(root, "server", "a.txt"))
	if string(gotA) != "A-old\n" {
		t.Errorf("a.txt 应回退成旧内容，实际 %q", string(gotA))
	}
	if _, err := os.Stat(filepath.Join(root, "server", "added.txt")); !os.IsNotExist(err) {
		t.Error("added.txt 应当被删除（它是所选提交之后才有的文件）")
	}

	st, _ := LoadState(root)
	if st.BaselineSHA != m.shaOld {
		t.Errorf("基线应落到所选提交，实际 %s", st.BaselineSHA)
	}
	if st.Branch != "main" {
		t.Errorf("回退不应改动跟随目标，实际 %q", st.Branch)
	}

	// ---- 回退之后仍能往前走回最新 ----
	fwd, err := Check(context.Background(), opt) // 不带 TargetRef：按跟随分支 main 取最新
	if err != nil {
		t.Fatalf("Check(前进) 失败：%v", err)
	}
	if !fwd.HasUpdate {
		t.Fatal("回退之后应能再检测到「可以更新回最新」")
	}
	if fwd.Remote.SHA != m.shaNew {
		t.Fatalf("前进目标应为 main 最新，实际 %s", fwd.Remote.SHA)
	}
	if _, err := Apply(context.Background(), opt, fwd); err != nil {
		t.Fatalf("Apply(前进) 失败：%v", err)
	}
	gotA, _ = os.ReadFile(filepath.Join(root, "server", "a.txt"))
	if string(gotA) != "A-new\n" {
		t.Errorf("前进后 a.txt 应为新内容，实际 %q", string(gotA))
	}
	if _, err := os.Stat(filepath.Join(root, "server", "added.txt")); err != nil {
		t.Errorf("前进后 added.txt 应被重新下载：%v", err)
	}
}

// 回退/切换到**更旧的提交**时，必须仍然拿到两件事，而它们共同的唯一来源是 compare(基线 → 目标)：
//
//	① 目标里不存在的文件的删除动作；
//	② UpstreamTouched —— v1.8.3 立的那条判据：localguard 判"两边都改"只看它，不许拿清单里的 action 反推。
//
// GitLab 的 compare 默认是**三点**比较，反向请求的真实响应是 commits 0 / diffs 0（2026-10-12 实测
// fuckworld/115：from=2bec94ba&to=e487a5fd ⇒ 0 条，同一对带 straight=true ⇒ 24 条、其中 14 条
// deleted_file；证据与取舍写在 compareURL 的注释里）。那时候这两件事在回退这一路同时踩空：
//   - 没有删除动作 ⇒ 新一代新增的源码留在活树上、引用方已回退 ⇒ undefined / redeclared；
//   - UpstreamTouched 是空集 ⇒ isUpstreamConflict 一律 false ⇒ 本地改过的文件整批静默停在新一代。
//
// 两个症状汇成同一句话：**更新完编译失败**。本用例钉的就是这两条不再回来；
// TestTargetRefRollsBackLocalSource 与 TestRefRenameKeepsBaseline 是同一条机制的另外两个断面。
func TestRollbackMustSeeDeletionsAndUpstreamTouched(t *testing.T) {
	const addedOnNew = "server/added.txt" // 只有新提交才有它：回退后它不该留在活树上
	m := &rollbackMock{
		shaNew: "1111111111111111111111111111111111111111",
		shaOld: "2222222222222222222222222222222222222222",
	}
	srv := httptest.NewServer(m.handler(t))
	t.Cleanup(srv.Close)
	root := t.TempDir()
	for path, content := range m.snap("main") {
		writeFile(t, root, path, content)
	}
	opt := Options{Endpoint: srv.URL + "/user/repo", Branch: "main", Root: root}
	if err := SetBaseline(root, opt.Endpoint, "main", m.shaNew); err != nil {
		t.Fatal(err)
	}

	rb := opt
	rb.TargetRef = m.shaOld

	// fixture 的保真度自检：反向请求不带 straight 就回空、带 straight 就回得到删除动作。
	// 它挡的是"把 mock 改回双向对称、于是这条复现悄悄变成绿的"那种走法；
	// 真实接口的方向语义本身记在本函数头部注释里（2026-10-12 实测那三行）。
	if got := m.compareDiffs(m.shaNew, m.shaOld, false); len(got) != 0 {
		t.Fatalf("不带 straight 的反向 compare 应当回空（真实接口 commits 0 / diffs 0），实际 %d 条", len(got))
	}
	foundDelete := false
	for _, d := range m.compareDiffs(m.shaNew, m.shaOld, true) {
		if d["new_path"] == addedOnNew && d["deleted_file"] == true {
			foundDelete = true
		}
	}
	if !foundDelete {
		t.Fatal("straight=true 时反向 compare 应当回得到 added.txt 的删除条目，否则这个 fixture 证明不了任何事")
	}

	res, err := Check(context.Background(), rb)
	if err != nil {
		t.Fatalf("Check(回退) 失败：%v", err)
	}
	// 补枪确实发生了：第一枪默认三点、第二枪才是两点。少了第二枪，下面三条断言必然一起红；
	// 多了别的组合就说明有人把 straight 改成无条件带 —— 那会让上游改写历史时多报删除动作。
	if strings.Join(m.compareStraights, "|") != "|true" {
		t.Fatalf("回退应是「默认一枪 + 两点比较补一枪」，实际 straight 参数序列 %q", strings.Join(m.compareStraights, ","))
	}
	if !res.HasUpdate {
		t.Fatal("回退应当被识别为有变化")
	}
	deleted := []string{}
	for _, f := range res.Files {
		if f.Action == ActionDelete {
			deleted = append(deleted, f.Path)
		}
	}
	if strings.Join(deleted, ",") != addedOnNew {
		t.Errorf("回退清单里必须有目标里没有的 %s 的删除动作，实际删除条目 %v", addedOnNew, deleted)
	}
	if !res.UpstreamTouched[addedOnNew] {
		t.Errorf("回退时 UpstreamTouched 必须认得新一代才有的 %s，实际 %+v（空集=localguard 把一切本地改动判成无冲突）",
			addedOnNew, res.UpstreamTouched)
	}

	out, err := Apply(context.Background(), rb, res)
	if err != nil {
		t.Fatalf("Apply(回退) 失败：%v", err)
	}
	if _, err := os.Stat(filepath.Join(root, filepath.FromSlash(addedOnNew))); !os.IsNotExist(err) {
		t.Errorf("回退后活树上仍留着新一代才有的文件（本次 Deleted=%d）", out.Deleted)
	}
}

// 正向更新（基线是目标的祖先，也就是最常见的"更新到最新"）**只许打一枪 compare，且不带 straight**。
//
// 补两点比较那一枪的代价要算清楚：「检查更新」那条 RPC 的 ctx 只有 60 秒，而 gitgud.io 单请求实测
// 2–40 秒（AGENTS.md §2），白送一枪就是把这条路的超时风险翻倍。而且正向时两点≡三点（基线是祖先），
// 补了也拿不到新东西；真正会拿到不同结果的只有上游改写历史那一面 —— 那一面用两点比较会**多报删除**，
// 所以正向必须保持默认三点。
func TestForwardUpdateDoesNotRefetchCompare(t *testing.T) {
	m := &rollbackMock{
		shaNew: "1111111111111111111111111111111111111111",
		shaOld: "2222222222222222222222222222222222222222",
	}
	srv := httptest.NewServer(m.handler(t))
	t.Cleanup(srv.Close)
	root := t.TempDir()
	// 活树与基线都停在旧提交，跟随目标是 main（新提交）⇒ 这一枪是正向。
	for path, content := range m.snap(m.shaOld) {
		writeFile(t, root, path, content)
	}
	opt := Options{Endpoint: srv.URL + "/user/repo", Branch: "main", Root: root}
	if err := SetBaseline(root, opt.Endpoint, "main", m.shaOld); err != nil {
		t.Fatal(err)
	}

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatalf("Check(前进) 失败：%v", err)
	}
	if !res.HasUpdate {
		t.Fatal("正向应检出有新提交")
	}
	if len(m.compareStraights) != 1 || m.compareStraights[0] != "" {
		t.Fatalf("正向只该打一枪默认三点比较，实际 %q", strings.Join(m.compareStraights, ","))
	}
	// 三点比较在这一路上本来就是完整的：删除动作照样拿得到（若有人把这一路改成两点，
	// 上游改写历史时这里会多报删除，判据方向就反了）。
	if !res.UpstreamTouched["server/added.txt"] {
		t.Errorf("正向更新的 UpstreamTouched 应认得新增文件，实际 %+v", res.UpstreamTouched)
	}
}

// "当前"标记认本地基线优先：回退之后跟随目标仍是 main，但当前必须是那个旧提交。
func TestRefsCurrentPrefersBaselineOnRollback(t *testing.T) {
	m := &refsMock{
		defaultBranch: "main",
		commits: []map[string]any{
			devCommit("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "新提交", "2026-10-04T20:00:00.000+08:00"),
			devCommit("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "旧提交", "2026-10-03T20:00:00.000+08:00"),
		},
		perPage: 50,
	}
	opt, root := newRefsCase(t, m)
	// 跟随目标 = main，但本地已回退到第二笔提交
	if err := SetBaseline(root, opt.Endpoint, "main", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"); err != nil {
		t.Fatal(err)
	}
	res, err := Refs(context.Background(), opt, ChannelDev, 1, 50)
	if err != nil {
		t.Fatal(err)
	}
	if !res.Entries[1].Current {
		t.Error("第二项（本地实际所在的提交）应标为当前")
	}
	if res.Entries[0].Current {
		t.Error("第一项（分支最新）不该标为当前：本地已经回退")
	}
	if !res.Entries[0].Latest {
		t.Error("第一项仍应是「最新」")
	}
}

// 落后一个提交 ≠ 回退：2026-10-04 用户实测 bug 的回归测试。
//
// 他的真实状态：20:32 更新到 main 的 5c6fb951，上游 20:48 又推了 44476491 —— 于是"本地不在
// 最新提交上"。旧实现据此把「跟随最新」勾选自动取消（把它当成回退），这是错的：
//   - 条目层面：第一项【最新】、第二项【当前】、BehindLatest=true（界面只应提示"可更新到最新"）；
//   - 模式层面：FollowLatest 仍为 true（模式由设置持久化决定，不由本地进度推断）。
func TestRefsBehindLatestIsNotRollback(t *testing.T) {
	tip := "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
	second := "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
	m := &refsMock{
		defaultBranch: "main",
		commits: []map[string]any{
			devCommit(tip, "上游 20:48 新推的提交", "2026-10-04T20:48:00+08:00"),
			devCommit(second, "本地 20:32 更新到的提交", "2026-10-04T20:32:00+08:00"),
		},
		perPage: 50,
	}
	opt, root := newRefsCase(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", second); err != nil {
		t.Fatal(err)
	}
	res, err := Refs(context.Background(), opt, ChannelDev, 1, 50)
	if err != nil {
		t.Fatal(err)
	}
	if !res.Entries[0].Latest || res.Entries[0].Current {
		t.Errorf("第一项应只是「最新」：latest=%v current=%v", res.Entries[0].Latest, res.Entries[0].Current)
	}
	if !res.Entries[1].Current {
		t.Error("第二项（本地所在）应标为「当前」")
	}
	if !res.BehindLatest {
		t.Error("本地落后于最新时应置 BehindLatest，供界面提示「可更新到最新」")
	}
	if !res.FollowLatest {
		t.Error("跟随模式不能被本地落后影响：模式只由设置里的 follow_latest 决定")
	}

	// 对照：本地就在最新提交上 → 无"落后"，当前与最新同一项
	if err := SetBaseline(root, opt.Endpoint, "main", tip); err != nil {
		t.Fatal(err)
	}
	res2, err := Refs(context.Background(), opt, ChannelDev, 1, 50)
	if err != nil {
		t.Fatal(err)
	}
	if res2.BehindLatest {
		t.Error("本地已是最新时不该置 BehindLatest")
	}
	if !res2.Entries[0].Current || !res2.Entries[0].Latest {
		t.Errorf("本地在最新上时第一项应同时是当前与最新：current=%v latest=%v",
			res2.Entries[0].Current, res2.Entries[0].Latest)
	}
}

// LatestRef：Dev 通道解析默认分支；Release 通道解析最新的发布版本。
func TestLatestRef(t *testing.T) {
	m := &refsMock{
		defaultBranch: "main",
		tags: []map[string]any{
			refTag("v1.0.2", "1111111111111111111111111111111111111111", "旧标签", "2026-09-18T10:00:00.000+08:00"),
			refTag("v1.0.7", "2222222222222222222222222222222222222222", "新标签", "2026-09-21T16:24:58.000+00:00"),
		},
		commits: []map[string]any{
			devCommit("3333333333333333333333333333333333333333", "main 最新", "2026-10-04T20:00:00.000+08:00"),
		},
	}
	opt, _ := newRefsCase(t, m)
	ctx := context.Background()

	ref, label, err := LatestRef(ctx, opt, ChannelDev)
	if err != nil {
		t.Fatal(err)
	}
	if ref != "main" {
		t.Errorf("Dev 最新应为默认分支 main，实际 %q", ref)
	}
	if !strings.Contains(label, "默认分支") {
		t.Errorf("标签文案应说明是默认分支最新，实际 %q", label)
	}

	ref, label, err = LatestRef(ctx, opt, ChannelRelease)
	if err != nil {
		t.Fatal(err)
	}
	if ref != "v1.0.7" {
		t.Errorf("Release 最新应为提交时间最新的标签 v1.0.7，实际 %q", ref)
	}
	if !strings.Contains(label, "v1.0.7") {
		t.Errorf("标签文案应带上版本名，实际 %q", label)
	}

	if _, _, err := LatestRef(ctx, opt, "不存在的通道"); err != nil {
		t.Errorf("未知通道应回退到 Dev 而不是报错：%v", err)
	}
}

// 只有标签、没有 release 分支时，Release 通道的"最新"就是最新标签。
func TestLatestRefReleaseOnlyTags(t *testing.T) {
	m := &refsMock{
		defaultBranch: "main",
		tags: []map[string]any{
			refTag("v2.0", "4444444444444444444444444444444444444444", "旧", "2026-09-01T00:00:00.000+08:00"),
			refTag("v2.1", "5555555555555555555555555555555555555555", "新", "2026-09-02T00:00:00.000+08:00"),
		},
	}
	opt, _ := newRefsCase(t, m)
	ref, _, err := LatestRef(context.Background(), opt, ChannelRelease)
	if err != nil {
		t.Fatal(err)
	}
	if ref != "v2.1" {
		t.Errorf("应为 v2.1，实际 %q", ref)
	}
}

// 换 ref 名（同一个仓库）不能被当成"换了更新源"：否则 Release 通道的版本切换会被拒绝，
// 而界面给出的补救动作（以此为起点）会在不下载任何东西的情况下把新 ref 的 tip 记成基线，
// 于是本地明明还是 main 的内容却被判定成"已同步到该版本"，删除与二进制回退永远不会发生。
func TestRefRenameKeepsBaseline(t *testing.T) {
	m := &rollbackMock{
		shaNew: "1111111111111111111111111111111111111111",
		shaOld: "2222222222222222222222222222222222222222",
	}
	srv := httptest.NewServer(m.handler(t))
	t.Cleanup(srv.Close)
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server", "work"), 0o755); err != nil {
		t.Fatal(err)
	}
	opt := Options{Endpoint: srv.URL + "/user/repo", Branch: "main", Root: root}
	if err := SetBaseline(root, opt.Endpoint, "main", m.shaNew); err != nil {
		t.Fatal(err)
	}

	// 同一个仓库，跟随目标改成一个标签名（Release 通道 / 回退切换都是这个形态）
	switched := opt
	switched.Branch = "v1.0.7"
	res, err := Check(context.Background(), switched)
	if err != nil {
		t.Fatal(err)
	}
	if res.NoBaseline {
		t.Fatal("同一仓库换 ref 名不该被判定为没有基线")
	}
	if !res.HasUpdate || res.Remote.SHA != m.shaOld {
		t.Fatalf("应能同步到新 ref 的目标提交 %s，实际 hasUpdate=%v remote=%s",
			m.shaOld, res.HasUpdate, res.Remote.SHA)
	}
	var deleted []string
	for _, f := range res.Files {
		if f.Action == ActionDelete {
			deleted = append(deleted, f.Path)
		}
	}
	if strings.Join(deleted, ",") != "server/added.txt" {
		t.Fatalf("切到旧版本应删除目标里没有的文件，实际删除清单 %v", deleted)
	}
}

// 上游在区间内删除/改动"本地维护的运行时文件"时，不得真的删掉或覆盖玩家本地的文件。
//
// 用存档配置（local.json）当样本：业主 2026-10-05「彻底移除 pgsql 支持」之后，
// 这一条从 pgdata/postgresql.conf 换成了它 —— 里面写着 sqlite_path，被覆盖就等于打坏存档。
func TestLocalMaintainedFileSurvivesCompareDelete(t *testing.T) {
	const kept = "server/work/dfo-lan/runtime/storage/local.json"
	m := &rollbackMock{
		shaNew: "1111111111111111111111111111111111111111",
		shaOld: "2222222222222222222222222222222222222222",
		extraDiffs: []map[string]any{
			{"new_path": kept, "old_path": kept, "deleted_file": true},
		},
	}
	srv := httptest.NewServer(m.handler(t))
	t.Cleanup(srv.Close)
	root := t.TempDir()
	full := filepath.Join(root, filepath.FromSlash(kept))
	if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
		t.Fatal(err)
	}
	const mine = "{\n    \"driver\": \"sqlite\",\n    \"sqlite_path\": \"D:\\\\saves\\\\dfolan.sqlite3\"\n}\n"
	if err := os.WriteFile(full, []byte(mine), 0o644); err != nil {
		t.Fatal(err)
	}
	// 本地源码内容 = 新提交（与 rollbackMock 的 main 快照一致）
	for path, content := range m.snap("main") {
		p := filepath.Join(root, filepath.FromSlash(path))
		if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(p, []byte(content), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	opt := Options{Endpoint: srv.URL + "/user/repo", Branch: "main", Root: root}
	if err := SetBaseline(root, opt.Endpoint, "main", m.shaNew); err != nil {
		t.Fatal(err)
	}

	rb := opt
	rb.TargetRef = m.shaOld
	res, err := Check(context.Background(), rb)
	if err != nil {
		t.Fatal(err)
	}
	for _, f := range res.Files {
		if f.Path == kept {
			t.Fatalf("本地维护的运行时文件不该进入更新清单：%+v", f)
		}
	}
	if _, err := Apply(context.Background(), rb, res); err != nil {
		t.Fatal(err)
	}
	got, err := os.ReadFile(full)
	if err != nil {
		t.Fatalf("本地维护的运行时文件被更新流程删掉了：%v", err)
	}
	if string(got) != mine {
		t.Fatalf("本地维护的运行时文件被上游内容覆盖了：%q", string(got))
	}
}
