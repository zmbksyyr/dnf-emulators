package update

import (
	"context"
	"encoding/json"
	"fmt"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"testing"
	"time"

	"dfolauncher/internal/logbus"
)

// mockGitLab 模拟 GitLab API 的端点（commits / compare / tree / files raw）。
//
// tree 端点由 files 生成：它的 blob id 就是文件内容的 git blob SHA，和真实 GitLab 一致，
// 于是 Check 里的"tree 比对"能直接看到这份 mock 仓库的内容。
type mockGitLab struct {
	latestSHA string
	commits   []map[string]any
	diffs     []map[string]any
	files     map[string]string // 仓库路径 → 文件内容（= 目标提交那一侧）
	failPaths map[string]bool   // 这些路径的 raw 请求返回 404（测回滚）

	// baseFiles 是**基线提交**那一侧的内容：tree 请求带 ref=<基线 SHA> 时返回它。
	//
	// 为什么需要它（2026-10-06 加）：本地改动保护（localguard.go）判"本地这份内容是不是
	// 启动器同步下来的原样"时，会拿**基线提交的清单**比对。只有一份 files 的旧替身无法
	// 表达"基线 = v1、目标 = v2"，于是会被判成"本地改过"而放过 —— 那正是新行为，但
	// 这些用例要验的是"本地就是基线内容 ⇒ 照常更新"。留空表示基线侧与 files 相同
	//（单版本替身的老口径）。
	baseFiles map[string]string

	// treeFailAfter > 0 时，tree 请求在前 N 次成功后开始返回 500（测对账失败回滚）。
	// Check 与 Apply 的对账各消耗一次：设 1 表示 Check 正常、对账失败。
	treeFailAfter int
	treeCalls     int
}

func (m *mockGitLab) handler(t *testing.T) http.Handler {
	t.Helper()
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		p := r.URL.Path
		switch {
		case strings.HasSuffix(p, "/repository/commits"):
			_ = json.NewEncoder(w).Encode(m.commits)
		case strings.HasSuffix(p, "/repository/compare"):
			_ = json.NewEncoder(w).Encode(map[string]any{"commits": m.commits, "diffs": m.diffs})
		case strings.Contains(p, "/repository/tree"):
			if m.treeFailAfter > 0 {
				m.treeCalls++
				if m.treeCalls > m.treeFailAfter {
					w.WriteHeader(http.StatusInternalServerError)
					return
				}
			}
			src := m.files
			if ref := r.URL.Query().Get("ref"); ref != "" && ref != m.latestSHA && m.baseFiles != nil {
				src = m.baseFiles
			}
			paths := make([]string, 0, len(src))
			for fp := range src {
				if strings.HasPrefix(fp, "server/") {
					paths = append(paths, fp)
				}
			}
			sort.Strings(paths)
			page := 1
			if v := r.URL.Query().Get("page"); v != "" {
				_, _ = fmt.Sscanf(v, "%d", &page)
			}
			const perPage = 100
			start := (page - 1) * perPage
			if start > len(paths) {
				start = len(paths)
			}
			end := start + perPage
			if end > len(paths) {
				end = len(paths)
			}
			type treeEntry struct {
				Path string `json:"path"`
				Type string `json:"type"`
				ID   string `json:"id"`
			}
			out := []treeEntry{}
			for _, fp := range paths[start:end] {
				out = append(out, treeEntry{Path: fp, Type: "blob", ID: blobSHA([]byte(src[fp]))})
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
			if m.failPaths[path] {
				http.NotFound(w, r)
				return
			}
			content, ok := m.files[path]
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

func newMockServer(t *testing.T, m *mockGitLab) (*httptest.Server, Options, string) {
	t.Helper()
	srv := httptest.NewServer(m.handler(t))
	t.Cleanup(srv.Close)
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server", "work"), 0o755); err != nil {
		t.Fatal(err)
	}
	// 模拟真实 url：https://host/<user>/<repo>（apiBase 会拼 /api/v4/projects/...）
	endpoint := srv.URL + "/user/repo"
	return srv, Options{Endpoint: endpoint, Branch: "main", Root: root}, root
}

func commit(sha, title string) map[string]any {
	return map[string]any{
		"id": sha, "short_id": sha[:8], "title": title,
		"author_name": "upstream", "created_at": "2026-09-18T14:37:45.000+08:00",
	}
}

// 无基线时应提示先建立基线，不做任何比较。
func TestCheckNoBaseline(t *testing.T) {
	m := &mockGitLab{latestSHA: "aaaaaaaa", commits: []map[string]any{commit("aaaaaaaa", "init")}}
	_, opt, _ := newMockServer(t, m)

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatalf("Check 失败：%v", err)
	}
	if !res.NoBaseline || res.HasUpdate {
		t.Fatalf("期望 NoBaseline=true 且无更新，实际 %+v", res)
	}

	// 建立基线后再查：应视为最新
	if _, err := SetBaselineNow(context.Background(), opt); err != nil {
		t.Fatalf("SetBaselineNow 失败：%v", err)
	}
	res2, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatal(err)
	}
	if res2.HasUpdate || res2.NoBaseline {
		t.Fatalf("建立基线后应无更新：%+v", res2)
	}
}

// 有更新：只应用 server/ 下变化；应用后基线推进；非 server 变化被计入 Ignored。
func TestCheckAndApply(t *testing.T) {
	m := &mockGitLab{
		latestSHA: "bbbbbbbb",
		commits:   []map[string]any{commit("bbbbbbbb", "fix(server): 改动")},
		diffs: []map[string]any{
			{"new_path": "server/work/dfo-lan/a.go", "old_path": "server/work/dfo-lan/a.go"},
			{"new_path": "server/work/dfo-lan/new.txt", "old_path": "server/work/dfo-lan/new.txt", "new_file": true},
			{"new_path": "启动游戏.cmd", "old_path": "启动游戏.cmd", "new_file": true}, // 非 server → 忽略
		},
		files: map[string]string{
			"server/work/dfo-lan/a.go":    "package a // v2",
			"server/work/dfo-lan/new.txt": "hello",
		},
		// 基线那一侧：a.go 是 v1（= 本地现在这份）。本地改动保护据此判"本地没人动过 → 照常更新"。
		baseFiles: map[string]string{
			"server/work/dfo-lan/a.go": "package a // v1",
		},
	}
	_, opt, root := newMockServer(t, m)

	// 建立基线（旧 SHA），并铺一个旧文件
	if err := SetBaseline(root, opt.Endpoint, "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "server", "work", "dfo-lan", "a.go"), []byte("package a // v1"), 0o644); err != nil {
		t.Fatal(err)
	}

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatalf("Check 失败：%v", err)
	}
	if !res.HasUpdate || len(res.Files) != 2 || res.Ignored != 1 {
		t.Fatalf("期望 2 个 server 变更 + 1 个忽略，实际 %+v", res)
	}

	out, err := Apply(context.Background(), opt, res)
	if err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	if out.Updated != 1 || out.Added != 1 {
		t.Fatalf("应用计数不符：%+v", out)
	}
	// 文件内容已更新
	got, _ := os.ReadFile(filepath.Join(root, "server", "work", "dfo-lan", "a.go"))
	if string(got) != "package a // v2" {
		t.Fatalf("文件未更新：%q", got)
	}
	// 非 server 文件不应被创建
	if _, err := os.Stat(filepath.Join(root, "启动游戏.cmd")); !os.IsNotExist(err) {
		t.Fatal("server/ 之外的文件不应被写入")
	}
	// 备份存在
	if _, err := os.Stat(filepath.Join(root, "server", "work", "dfo-lan", "runtime", "update-backup")); err != nil {
		t.Fatalf("应生成备份目录：%v", err)
	}
	// 基线已推进
	st, _ := LoadState(root)
	if st.BaselineSHA != "bbbbbbbb" {
		t.Fatalf("基线未推进：%q", st.BaselineSHA)
	}
}

// 上游新增一个目录时，目录里的新文件必须能落地（本地还没有那个目录）。
//
// 2026-09-23 玩家实测：internal/legion/ 是上游新加的目录，更新在这里失败并整体回滚，
// 玩家怎么重试都拿不到新目录里的文件（写入前没有创建父目录）。
func TestApplyCreatesNewDir(t *testing.T) {
	m := &mockGitLab{
		latestSHA: "bbbbbbbb",
		commits:   []map[string]any{commit("bbbbbbbb", "feat(server): 新增 legion 包")},
		diffs: []map[string]any{
			{"new_path": "server/work/dfo-lan/internal/legion/session_test.go",
				"old_path": "server/work/dfo-lan/internal/legion/session_test.go", "new_file": true},
		},
		files: map[string]string{
			"server/work/dfo-lan/internal/legion/session_test.go": "package legion // v1",
		},
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	// 本地连 server/work/dfo-lan 都不存在（新目录里的文件是第一批 server 文件）
	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatalf("Check 失败：%v", err)
	}
	if len(res.Files) != 1 || res.Files[0].Action != ActionAdd {
		t.Fatalf("期望 1 个新增文件，实际 %+v", res.Files)
	}
	out, err := Apply(context.Background(), opt, res)
	if err != nil {
		t.Fatalf("写入新目录下的文件不应失败：%v", err)
	}
	if out.Added != 1 {
		t.Fatalf("应用计数不符：%+v", out)
	}
	got, err := os.ReadFile(filepath.Join(root, "server", "work", "dfo-lan", "internal", "legion", "session_test.go"))
	if err != nil {
		t.Fatalf("新目录下的文件未落地：%v", err)
	}
	if string(got) != "package legion // v1" {
		t.Fatalf("内容不符：%q", got)
	}
}

// 删除与重命名：旧文件被删、新文件写入。
func TestApplyDeleteAndRename(t *testing.T) {
	m := &mockGitLab{
		latestSHA: "cccccccc",
		commits:   []map[string]any{commit("cccccccc", "cleanup")},
		diffs: []map[string]any{
			{"new_path": "server/old.txt", "old_path": "server/old.txt", "deleted_file": true},
			{"new_path": "server/new.txt", "old_path": "server/renamed.txt", "renamed_file": true},
		},
		files: map[string]string{"server/new.txt": "renamed"},
		// 基线那一侧：两个待删的旧文件都在（内容与本地那份一致 = 没人动过 → 允许删除）。
		baseFiles: map[string]string{"server/old.txt": "x", "server/renamed.txt": "x"},
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	for _, p := range []string{"server/old.txt", "server/renamed.txt"} {
		if err := os.WriteFile(filepath.Join(root, filepath.FromSlash(p)), []byte("x"), 0o644); err != nil {
			t.Fatal(err)
		}
	}

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := Apply(context.Background(), opt, res); err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	for _, p := range []string{"server/old.txt", "server/renamed.txt"} {
		if _, err := os.Stat(filepath.Join(root, filepath.FromSlash(p))); !os.IsNotExist(err) {
			t.Fatalf("旧文件应被删除：%s", p)
		}
	}
	if got, _ := os.ReadFile(filepath.Join(root, "server", "new.txt")); string(got) != "renamed" {
		t.Fatalf("重命名目标内容不符：%q", got)
	}
}

// 下载失败应回滚：原文件内容恢复，基线不推进。
func TestApplyRollbackOnFailure(t *testing.T) {
	m := &mockGitLab{
		latestSHA: "dddddddd",
		commits:   []map[string]any{commit("dddddddd", "broken")},
		diffs: []map[string]any{
			{"new_path": "server/ok.txt", "old_path": "server/ok.txt"},
			{"new_path": "server/missing.bin", "old_path": "server/missing.bin", "new_file": true},
		},
		files:     map[string]string{"server/ok.txt": "new-content"},
		baseFiles: map[string]string{"server/ok.txt": "old-content"}, // 本地那份 = 基线内容
		failPaths: map[string]bool{"server/missing.bin": true},
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "server", "ok.txt"), []byte("old-content"), 0o644); err != nil {
		t.Fatal(err)
	}

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := Apply(context.Background(), opt, res); err == nil {
		t.Fatal("下载失败时应报错")
	}
	got, _ := os.ReadFile(filepath.Join(root, "server", "ok.txt"))
	if string(got) != "old-content" {
		t.Fatalf("失败后应回滚原内容，实际：%q", got)
	}
	st, _ := LoadState(root)
	if st.BaselineSHA != "aaaaaaaa" {
		t.Fatalf("失败后基线不应推进：%q", st.BaselineSHA)
	}
}

// 基线已在最新提交、但本地缺文件（1.4.6 时代被 compare 截断丢掉的配置）：
// "已是最新"的检查也必须做文本类对账，把漏网文件找回来 —— 否则卡住的玩家
// 升级新启动器后点"检查更新"仍显示"已是最新"，永远发现不了缺失。
func TestCheckSelfHealsWhenUpToDate(t *testing.T) {
	m := &mockGitLab{
		latestSHA: "bbbbbbbb",
		commits:   []map[string]any{commit("bbbbbbbb", "feat: training room")},
		files: map[string]string{
			"server/work/dfo-lan/configs/training.json": "{\n}",
		},
	}
	_, opt, root := newMockServer(t, m)
	// 基线直接推到最新：模拟"更新成功但配置没落地"的玩家现场
	if err := SetBaseline(root, opt.Endpoint, "main", "bbbbbbbb"); err != nil {
		t.Fatal(err)
	}

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatal(err)
	}
	if !res.HasUpdate || len(res.Files) != 1 || res.Files[0].Action != ActionAdd {
		t.Fatalf("已是最新也应发现缺失文件：%+v", res)
	}

	out, err := Apply(context.Background(), opt, res)
	if err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	if out.Added != 1 {
		t.Fatalf("应补齐 1 个文件：%+v", out)
	}
	if _, err := os.Stat(filepath.Join(root, "server", "work", "dfo-lan", "configs", "training.json")); err != nil {
		t.Fatalf("缺失文件未补齐：%v", err)
	}
	st, _ := LoadState(root)
	if st.BaselineSHA != "bbbbbbbb" {
		t.Fatalf("基线应保持不变：%q", st.BaselineSHA)
	}
}

// compare 截断漏掉的二进制文件（不在 Files 清单里），应用完成后的对账必须补齐。
//
// 2026-09-25 玩家现场：一次 227~383 个文件的更新里，configs/dungeons.training-room.json
// 排在 compare diffs 第 203 位（上限 100 条）被静默丢弃。文本类现已由 tree 比对兜住
// （不会进不了清单），本用例用二进制文件验证对账这道最后的保险：上游有、本地没有 → 补。
func TestApplyReconcilesMissingFile(t *testing.T) {
	m := &mockGitLab{
		latestSHA: "bbbbbbbb",
		commits:   []map[string]any{commit("bbbbbbbb", "feat: training room")},
		// diffs 故意只给 a.go：模拟 compare 截断（hero.data 排在其后被丢弃）
		diffs: []map[string]any{
			{"new_path": "server/work/dfo-lan/a.go", "old_path": "server/work/dfo-lan/a.go"},
		},
		files: map[string]string{
			"server/work/dfo-lan/a.go":              "package a // v2",
			"server/work/dfo-lan/configs/hero.data": "hero-binary",
		},
		baseFiles: map[string]string{"server/work/dfo-lan/a.go": "package a // v1"},
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "server", "work", "dfo-lan", "a.go"), []byte("package a // v1"), 0o644); err != nil {
		t.Fatal(err)
	}

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatalf("Check 失败：%v", err)
	}
	// hero.data 是二进制：不进 tree 清单，compare 又截断了它 → 清单里只有 a.go
	if len(res.Files) != 1 || res.Files[0].Path != "server/work/dfo-lan/a.go" {
		t.Fatalf("清单应只含 a.go：%+v", res.Files)
	}

	out, err := Apply(context.Background(), opt, res)
	if err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	if out.Updated != 1 || out.Added != 1 || out.Reconciled != 1 {
		t.Fatalf("a.go 更新 + 对账补齐 hero.data，实际：%+v", out)
	}
	got, err := os.ReadFile(filepath.Join(root, "server", "work", "dfo-lan", "configs", "hero.data"))
	if err != nil || string(got) != "hero-binary" {
		t.Fatalf("漏网文件未被对账补齐：%q, %v", got, err)
	}
	st, _ := LoadState(root)
	if st.BaselineSHA != "bbbbbbbb" {
		t.Fatalf("基线应推进：%q", st.BaselineSHA)
	}
}

// 对账失败（tree 接口 500）必须中止、**活树一个字节都不动**、基线不推进：
// "成功返回 = 本地与上游一致"这条承诺没变，但失败现在发生在**暂存阶段**（对账已挪到应用之前，
// 见 stage.go 的 addReconcileExtras）—— 所以连"先改再回滚"那个窗口都不存在了。
func TestApplyRollbackOnReconcileFailure(t *testing.T) {
	m := &mockGitLab{
		latestSHA: "bbbbbbbb",
		commits:   []map[string]any{commit("bbbbbbbb", "feat")},
		diffs: []map[string]any{
			{"new_path": "server/ok.txt", "old_path": "server/ok.txt"},
		},
		files: map[string]string{"server/ok.txt": "new-content"},
		// Check 用掉第 1 次（文本类清单）、暂存的校验基准用掉第 2 次；对账（第 3 次）开始失败。
		treeFailAfter: 2,
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "server", "ok.txt"), []byte("old-content"), 0o644); err != nil {
		t.Fatal(err)
	}

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatal(err)
	}
	_, err = Apply(context.Background(), opt, res)
	if err == nil {
		t.Fatal("对账失败时应报错")
	}
	if !strings.Contains(err.Error(), "对账失败") {
		t.Fatalf("错误应说明是对账阶段：%v", err)
	}
	got, _ := os.ReadFile(filepath.Join(root, "server", "ok.txt"))
	if string(got) != "old-content" {
		t.Fatalf("失败后活树必须原样（旧实现是改完再回滚，现在是根本没动），实际：%q", got)
	}
	st, _ := LoadState(root)
	if st.BaselineSHA != "aaaaaaaa" {
		t.Fatalf("失败后基线不应推进：%q", st.BaselineSHA)
	}
}

// compare 截断时（diffs 达到上限），Check 必须给出截断标记。
func TestCheckFlagsTruncation(t *testing.T) {
	m := &mockGitLab{
		latestSHA: "bbbbbbbb",
		commits:   []map[string]any{commit("bbbbbbbb", "big update")},
		files:     map[string]string{},
	}
	for i := 0; i < CompareDiffLimit; i++ {
		p := fmt.Sprintf("server/work/dfo-lan/f%03d.txt", i)
		m.diffs = append(m.diffs, map[string]any{"new_path": p, "old_path": p})
		m.files[p] = fmt.Sprintf("content-%d", i)
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatal(err)
	}
	if !res.DiffsTruncated {
		t.Fatalf("diffs 达到上限应标记截断：%+v", res)
	}
}

// 截断判据取**接口原始条数**（过滤 server/ 之前）：玩家实际受害的正是那些被丢掉的条目，
// 若按过滤后的条数判断，一次"100 条变更全在 server/ 之外"的截断会被漏报成"清单完整"。
func TestCheckFlagsTruncationBeforeScopeFilter(t *testing.T) {
	m := &mockGitLab{
		latestSHA: "cccccccc",
		commits:   []map[string]any{commit("cccccccc", "huge non-server update")},
		files:     map[string]string{},
	}
	for i := 0; i < CompareDiffLimit; i++ {
		p := fmt.Sprintf("docs/f%03d.md", i)
		m.diffs = append(m.diffs, map[string]any{"new_path": p, "old_path": p})
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatal(err)
	}
	if len(res.Files) != 0 {
		t.Fatalf("变化都在 server/ 之外，清单应为空：%+v", res.Files)
	}
	if !res.DiffsTruncated {
		t.Fatalf("原始 diffs 达到上限就应标记截断（与过滤结果无关）：%+v", res)
	}
	// 补不成就别装成补成了：这个替身的目标侧清单是**空的**（server/ 下一个文件都没有），
	// 拿空清单去比会得出"上游什么都没动"，那是伪造的结论 —— 必须留着截断标记、
	// 由界面/日志如实提示"这次清单可能少几条"。
	if res.DiffsHealed {
		t.Fatalf("清单为空时不得标记为已补齐：%+v", res)
	}
}

// 截断不再漏判（业主 2026-10-12 判定要修的①）：compare 的 diffs 到了 100 条上限时，
// "上游本次动过哪些文件"与"上游删了哪些文件"改由**两份完整清单**（基线 tree vs 目标 tree）
// 自己比出来。
//
// 为什么这两样非补不可：它们只有 compare 这一个来源（文本类的"新增/更新"早已不靠它 ——
// 走的是 tree vs 本地内容比对）。于是截断丢的正是这两样：
//   - UpstreamTouched 少一条 ⇒ 排在上限之外那个"上游也改了"的文件被判成本地改动而保留，
//     与其余已更新的文件混在一起 ⇒ 更新完编译失败；
//   - 删除动作少一条 ⇒ 上游删掉的源码留在活树上、引用方已更新 ⇒ undefined。
//
// 这个 fixture 故意把 compare 那一份填成**全在 server/ 之外**的 100 条：真实的现场是
// "上限被别的变更占满、真正的 server/ 改动一条没进来"。这样下面每一条断言都只能由
// 补齐那一步给出，改坏了立刻红。
func TestTruncatedCompareIsHealedFromTrees(t *testing.T) {
	const (
		baseSHA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
		tipSHA  = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
		hidden  = "server/work/dfo-lan/hidden.go"  // 上游改了它，而这条 diff 被截断丢了
		dropped = "server/work/dfo-lan/dropped.go" // 上游删了它，同样被截断丢了
		fresh   = "server/work/dfo-lan/fresh.go"   // 上游新增
	)
	m := &mockGitLab{
		latestSHA: tipSHA,
		commits:   []map[string]any{commit(tipSHA, "big release")},
		files: map[string]string{
			hidden: "package a // v2",
			fresh:  "package fresh",
		},
		baseFiles: map[string]string{
			hidden:  "package a // v1",
			dropped: "package dropped // 基线里有、目标里没有 ⇒ 上游删的",
		},
	}
	for i := 0; i < CompareDiffLimit; i++ {
		p := fmt.Sprintf("docs/f%03d.md", i)
		m.diffs = append(m.diffs, map[string]any{"new_path": p, "old_path": p})
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", baseSHA); err != nil {
		t.Fatal(err)
	}
	// 本地这份既不是基线内容也不是目标内容 ⇒ 真正的"两边都改"，只有补齐后才不会被误判成纯本地改动。
	writeFile(t, root, hidden, "package a // 本地也改过这一份")
	writeFile(t, root, dropped, "package dropped // 基线里有、目标里没有 ⇒ 上游删的")

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatalf("Check 失败：%v", err)
	}
	// 截断是接口那一层发生过的事实，不因为补齐而撤销；补齐与否另有标记。
	// 这里用 Errorf 而不是 Fatalf：少了补齐，后面每一条都会跟着红，那些才是玩家真正受害的现场。
	if !res.DiffsTruncated {
		t.Fatalf("截断标记必须留着：%+v", res)
	}
	if !res.DiffsHealed {
		t.Errorf("diffs 已到上限，就必须报「已用两份完整清单补齐」：%+v", res)
	}
	// 补齐后的 UpstreamTouched 是全量：三个文件都在，尽管 compare 一条 server/ 都没给。
	for _, p := range []string{hidden, dropped, fresh} {
		if !res.UpstreamTouched[p] {
			t.Errorf("上游动过的 %s 必须在 UpstreamTouched 里（截断漏判就是从这里长出来的），实际 %+v", p, res.UpstreamTouched)
		}
	}
	// 删除动作也只有补齐这一步能给出来：compare 那份里没有 dropped。
	gotAction := map[string]FileAction{}
	for _, f := range res.Files {
		gotAction[f.Path] = f.Action
	}
	if gotAction[dropped] != ActionDelete {
		t.Errorf("清单里必须有上游删除 %s 的条目，实际 %q（%q=没有这条）", dropped, gotAction[dropped], FileAction(""))
	}
	for _, f := range res.Files {
		if strings.HasPrefix(f.Path, "docs/") {
			t.Fatalf("server/ 之外的变更不得进清单：%+v", f)
		}
	}

	out, err := Apply(context.Background(), opt, res)
	if err != nil {
		t.Fatalf("Apply 失败：%v", err)
	}
	// 现场①的前半：上游删掉的源码真的从活树上下去了，而不是留在树上把编译拖崩。
	if _, err := os.Stat(filepath.Join(root, filepath.FromSlash(dropped))); !os.IsNotExist(err) {
		t.Errorf("回退/更新后活树仍留着上游已删除的 %s（Deleted=%d）", dropped, out.Deleted)
	}
	// 现场①的后半：那个"上游也改了、本地也改了"的文件按上游对齐，不再被当纯本地改动静默保留。
	if got := readLive(t, root, hidden); got != "package a // v2" {
		t.Errorf("hidden.go 应已按上游目标对齐，实际 %q（被保留就说明 UpstreamTouched 又漏了它）", got)
	}
	if len(out.Preserved) != 0 {
		t.Errorf("补齐后不该有任何文件被当成纯本地改动放过：%+v", out.Preserved)
	}
	foundAligned := false
	for _, p := range out.Aligned {
		if p == hidden {
			foundAligned = true
		}
	}
	if !foundAligned {
		t.Errorf("两边都改的 %s 应记进对齐清单（本地版靠 update-backup 兜底），实际 %+v", hidden, out.Aligned)
	}
	if got := readLive(t, root, fresh); got != "package fresh" {
		t.Errorf("上游新增的 %s 应照常落地，实际 %q", fresh, got)
	}
}

// 补齐这一步**不能**把"查不出来"变成"上游没动"：基线清单取不到（这里让它返回 500）时，
// 必须保持 compare 的结果、留着截断标记、不伪造任何删除动作。
//
// 这条是上一条的另一半。少了它，"补不上就当没变化"这种写法也能让上一条绿 —— 而那正是
// 拿一份可疑的清单去整批删玩家本地文件的开始。
func TestTruncationHealNeedsBothTrees(t *testing.T) {
	const (
		baseSHA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
		tipSHA  = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
		dropped = "server/work/dfo-lan/dropped.go"
	)
	m := &mockGitLab{
		latestSHA: tipSHA,
		commits:   []map[string]any{commit(tipSHA, "big release")},
		files:     map[string]string{"server/work/dfo-lan/kept.go": "package a"},
		baseFiles: map[string]string{dropped: "package dropped"},
		// 第 1 次 tree 请求（Check 里的目标清单）成功，第 2 次（补齐要用的基线清单）失败。
		treeFailAfter: 1,
	}
	for i := 0; i < CompareDiffLimit; i++ {
		p := fmt.Sprintf("docs/f%03d.md", i)
		m.diffs = append(m.diffs, map[string]any{"new_path": p, "old_path": p})
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", baseSHA); err != nil {
		t.Fatal(err)
	}
	writeFile(t, root, dropped, "package dropped")

	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatalf("取不到基线清单只是补不成，不该把整轮检查判失败：%v", err)
	}
	if res.DiffsHealed {
		t.Errorf("清单取不到却报已补齐：%+v", res)
	}
	if !res.DiffsTruncated {
		t.Errorf("截断标记必须留着，界面/日志据此提示这次清单可能少几条：%+v", res)
	}
	for _, f := range res.Files {
		if f.Path == dropped && f.Action == ActionDelete {
			t.Fatalf("没取到基线清单就伪造出删除动作，等于拿玩家本地文件去赌：%+v", f)
		}
	}
}

// 对账遇到"清单被截断"（ErrTreeTruncated）时：跳过对账、**不失败**、主清单照常应用。
//
// 与"对账失败"（TestApplyRollbackOnReconcileFailure）的区别：截断是"这次没法复核"，
// 不是"复核发现不一致" —— 主清单已经暂存好，为了没法复核把整轮更新判失败，
// 玩家下一次重试照样截断，只是白重下一遍。
func TestReconcileSkipsWhenTreeTruncated(t *testing.T) {
	srv := httptest.NewServer(githubTreeServer(true))
	defer srv.Close()
	a := API{Base: srv.URL, GitHub: true, RawBase: srv.URL}

	log := logbus.New(20)
	extras, skipped, err := reconcileExtras(context.Background(), srv.Client(), a,
		Options{Root: t.TempDir(), Log: log}, "deadbeef", 3)
	if err != nil {
		t.Fatalf("清单截断不该让更新失败：%v", err)
	}
	if !skipped {
		t.Fatal("清单截断必须报告 skipped=true（跳过对账、继续应用主清单）")
	}
	if len(extras) != 0 {
		t.Fatalf("截断时不该给出任何补取清单：%+v", extras)
	}
	var warned bool
	for _, l := range log.Snapshot() {
		if l.Level == "warn" && strings.Contains(l.Text, "截断") {
			warned = true
		}
	}
	if !warned {
		t.Fatalf("跳过对账必须留下警告，实际日志：%+v", log.Snapshot())
	}
}

// 变化全在 server/ 之外：跳过应用但推进基线（避免每次都重复计算）。
func TestApplySkipsNonServerChanges(t *testing.T) {
	m := &mockGitLab{
		latestSHA: "eeeeeeee",
		commits:   []map[string]any{commit("eeeeeeee", "docs only")},
		diffs: []map[string]any{
			{"new_path": "README.md", "old_path": "README.md"},
		},
	}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, opt.Endpoint, "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatal(err)
	}
	if !res.HasUpdate || len(res.Files) != 0 || res.Ignored != 1 {
		t.Fatalf("期望仅 1 个被忽略的变化：%+v", res)
	}
	out, err := Apply(context.Background(), opt, res)
	if err != nil {
		t.Fatal(err)
	}
	if !out.Skipped {
		t.Fatalf("应标记为跳过：%+v", out)
	}
	st, _ := LoadState(root)
	if st.BaselineSHA != "eeeeeeee" {
		t.Fatalf("基线应推进：%q", st.BaselineSHA)
	}
}

// 基线来源不一致（换了源或分支）应视为无基线。
func TestBaselineSourceMismatch(t *testing.T) {
	m := &mockGitLab{latestSHA: "ffffffff", commits: []map[string]any{commit("ffffffff", "x")}}
	_, opt, root := newMockServer(t, m)
	if err := SetBaseline(root, "https://gitgud.io/other/repo", "main", "aaaaaaaa"); err != nil {
		t.Fatal(err)
	}
	res, err := Check(context.Background(), opt)
	if err != nil {
		t.Fatal(err)
	}
	if !res.NoBaseline {
		t.Fatalf("换了源应视为无基线：%+v", res)
	}
}

// 真实上游端到端（默认跟随源）：检查 → 建基线 → 模拟落后 → 增量应用。
//
//	$env:DFO_UPDATE_LIVE=1; go test ./internal/update -run TestFollowLive -v
func TestFollowLive(t *testing.T) {
	if os.Getenv("DFO_UPDATE_LIVE") == "" {
		t.Skip("设置 DFO_UPDATE_LIVE=1 启用（需要网络）")
	}
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	opt := Options{Root: root}
	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Minute)
	defer cancel()

	// 1) 首次：应提示建立基线，并给出远端最新提交
	res, err := Check(ctx, opt)
	if err != nil {
		t.Fatalf("真实检查失败：%v", err)
	}
	t.Logf("远端最新：%s | %s | %s", res.Remote.ShortSHA, res.Remote.Title, res.Remote.When)
	if !res.NoBaseline {
		t.Fatalf("首次应无基线：%+v", res)
	}

	// 2) 建立基线（以下游当前版本为起点）
	c, err := SetBaselineNow(ctx, opt)
	if err != nil {
		t.Fatalf("建立基线失败：%v", err)
	}
	t.Logf("基线已建立：%s", c.ShortSHA)

	// 3) 再查：应视为最新
	res2, err := Check(ctx, opt)
	if err != nil {
		t.Fatal(err)
	}
	if res2.HasUpdate {
		t.Fatalf("刚建立基线不应有更新：%+v", res2)
	}

	// 4) 模拟落后两个提交：把基线设为更早的已知提交，应检测到更新
	if err := SetBaseline(root, DefaultEndpoint, DefaultBranch, "fd17fa0"); err != nil {
		t.Fatal(err)
	}
	res3, err := Check(ctx, opt)
	if err != nil {
		t.Fatalf("检查落后状态失败：%v", err)
	}
	if !res3.HasUpdate {
		t.Fatalf("落后提交应检测到更新：%+v", res3)
	}
	t.Logf("相对 fd17fa0：%d 个提交，server/ 下 %d 个文件待更新（忽略 %d 个非 server 变化）",
		len(res3.Commits), len(res3.Files), res3.Ignored)

	// 5) 真正应用（下载真实文件到临时目录）
	if len(res3.Files) == 0 {
		t.Log("本次对比没有 server/ 变化，跳过应用步骤")
		return
	}
	out, err := Apply(ctx, opt, res3)
	if err != nil {
		t.Fatalf("真实应用失败（应已回滚）：%v", err)
	}
	t.Logf("应用完成：新增 %d / 更新 %d / 删除 %d", out.Added, out.Updated, out.Deleted)
	for _, f := range res3.Files[:min(3, len(res3.Files))] {
		full := filepath.Join(root, filepath.FromSlash(f.Path))
		if st, err := os.Stat(full); err == nil {
			t.Logf("  %s [%s] → %d 字节", f.Path, f.Action, st.Size())
		}
	}
}
