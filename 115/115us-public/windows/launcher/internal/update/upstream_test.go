package update

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"testing"
)

// git 的已知 blob 哈希，用来锁死算法（核对 `git hash-object` 的结果）。
func TestBlobSHA(t *testing.T) {
	if got := blobSHA([]byte("")); got != "e69de29bb2d1d6434b8b29ae775ad8c2e48c5391" {
		t.Errorf("空文件 blob SHA 不对：%s", got)
	}
	if got := blobSHA([]byte("hello\n")); got != "ce013625030ba8dba906f756967f9e9ca394464a" {
		t.Errorf("hello\\n 的 blob SHA 不对：%s", got)
	}
}

// CRLF 不算改动：Windows 上的工具会把源码改成 CRLF，原样哈希必然不同，但内容其实等价。
func TestBlobSHACRLFNormalized(t *testing.T) {
	lf := blobSHA([]byte("package a\n\nfunc f() {}\n"))
	crlf := blobSHA(normalizeLF([]byte("package a\r\n\r\nfunc f() {}\r\n")))
	if lf != crlf {
		t.Errorf("CRLF 规范化后应与 LF 一致：%s vs %s", lf, crlf)
	}
}

// tree 分页拉全：一次更新上百个文件时，清单必须**完整**（GitLab 的 compare 接口会截断 diffs，
// 玩家就是因此卡在"detail.go 没更新、编译一直失败"）。
func TestUpstreamTreePagesThroughAllFiles(t *testing.T) {
	total := 250 // 超过 compare 的 100 条上限
	files := map[string]string{}
	for i := 0; i < total; i++ {
		files[fmt.Sprintf("server/internal/p%03d/x.go", i)] = fmt.Sprintf("%040d", i)
	}
	srv := httptest.NewServer(treeServer(files))
	defer srv.Close()

	got, err := UpstreamTree(context.Background(), srv.Client(), API{Base: srv.URL}, "main", "server")
	if err != nil {
		t.Fatalf("UpstreamTree 失败：%v", err)
	}
	if len(got) != total {
		t.Fatalf("应当取到全部 %d 个文件，实际 %d 个", total, len(got))
	}
}

// 本地缺失 / 内容不同 → 分别判为新增 / 更新；内容相同则不动。
// 文本类（含 .json）全部参与比对（9/25 训练房事故后从 .go 扩开）；二进制不参与。
func TestDiffTextFiles(t *testing.T) {
	root := t.TempDir()
	writeFile(t, root, "server/a.go", "package a\n")
	writeFile(t, root, "server/b.go", "package b\n") // 本地是旧内容
	writeFile(t, root, "server/bin/ignored.go", "package bin\n")
	writeFile(t, root, "server/runtime/ignored.go", "package rt\n")

	files := map[string]string{
		"server/a.go":                blobSHA([]byte("package a\n")), // 一致
		"server/b.go":                blobSHA([]byte("package b // new\n")),
		"server/c.go":                blobSHA([]byte("package c\n")), // 本地没有
		"server/bin/ignored.go":      blobSHA([]byte("whatever\n")),
		"server/runtime/x.go":        blobSHA([]byte("whatever\n")),
		"server/configs/x.json":      blobSHA([]byte("{}\n")),     // 文本：本地缺失 → add（旧版不参与，训练房事故后改为参与）
		"server/configs/big.data":    blobSHA([]byte("binary")),   // 二进制：不参与内容比对
		"server/launcher.local.json": blobSHA([]byte("template")), // 本地维护文件：永不拉取
	}
	srv := httptest.NewServer(treeServer(files))
	defer srv.Close()

	got, degraded, err := DiffTextFiles(context.Background(), srv.Client(), API{Base: srv.URL}, "main", root)
	if err != nil {
		t.Fatalf("DiffTextFiles 失败：%v", err)
	}
	if degraded {
		t.Fatalf("清单完整时不应标记降级：%v", got)
	}
	sort.Slice(got, func(i, j int) bool { return got[i].Path < got[j].Path })
	want := []string{"server/b.go(update)", "server/c.go(add)", "server/configs/x.json(add)"}
	var lines []string
	for _, c := range got {
		lines = append(lines, fmt.Sprintf("%s(%s)", c.Path, c.Action))
	}
	if strings.Join(lines, ",") != strings.Join(want, ",") {
		t.Fatalf("差异清单不对：%v，期望 %v", lines, want)
	}
}

// 合并：tree 管文本类、compare 管其余（含删除）；同路径 tree 判断优先，删除最强。
func TestMergeChanges(t *testing.T) {
	tree := []FileChange{{Path: "server/a.go", Action: ActionUpdate}}
	cmp := []FileChange{
		{Path: "server/gone.go", Action: ActionDelete},
		{Path: "server/configs/x.json", Action: ActionUpdate}, // 文本已由 tree 覆盖，compare 同报时去重
		{Path: "server/a.go", Action: ActionAdd},              // tree 已判 update，保持 update
	}
	got := MergeChanges(tree, cmp)
	m := map[string]FileAction{}
	for _, c := range got {
		m[c.Path] = c.Action
	}
	if m["server/gone.go"] != ActionDelete {
		t.Errorf("gone.go 应当删除：%v", m)
	}
	if m["server/a.go"] != ActionUpdate {
		t.Errorf("a.go 应保持 tree 的判断（update）：%v", m)
	}
	if m["server/configs/x.json"] != ActionUpdate {
		t.Errorf("compare 带来的非 tree 变更不能丢：%v", m)
	}
}

// 同路径上 compare 说删除时要覆盖 tree 的写动作。
func TestMergeChangesDeleteWins(t *testing.T) {
	tree := []FileChange{{Path: "server/a.go", Action: ActionUpdate}}
	cmp := []FileChange{{Path: "server/a.go", Action: ActionDelete}}
	m := map[string]FileAction{}
	for _, c := range MergeChanges(tree, cmp) {
		m[c.Path] = c.Action
	}
	if m["server/a.go"] != ActionDelete {
		t.Errorf("删除应当覆盖 tree 的写动作：%v", m)
	}
}

// 对账（Apply 之后的第二道保险）：
//   - 文本类：缺失 / 内容不一致（含 CRLF 规范化后一致的情形）→ 返回 / 忽略；
//   - 二进制：只查存在性，缺失才返回，内容不同不覆盖；
//   - 本地维护的运行时文件（存档配置 local.json）永不参与；runtime/ 下的玩家本地
//     文件（含旧整合包残留的 redis.conf）同样不参与。
func TestReconcileTree(t *testing.T) {
	root := t.TempDir()
	writeFile(t, root, "server/work/dfo-lan/configs/same.json", "{}\n")
	writeFile(t, root, "server/work/dfo-lan/configs/crlf.json", "new\r\n") // LF 规范化后一致
	writeFile(t, root, "server/work/dfo-lan/configs/old.json", "old\n")
	writeFile(t, root, "server/work/dfo-lan/configs/changed.data", "local-binary")
	// 玩家本地可能残留旧整合包的 redis.conf：上游已删除该模板，所以它既不在上游 tree 里、
	// 也不该出现在对账清单里（既不会被覆盖，也不会被删除）。
	writeFile(t, root, "server/work/dfo-lan/runtime/storage/redis.conf", "player-local\n")

	files := map[string]string{
		"server/work/dfo-lan/configs/same.json":    blobSHA([]byte("{}\n")),
		"server/work/dfo-lan/configs/crlf.json":    blobSHA([]byte("new\n")),
		"server/work/dfo-lan/configs/old.json":     blobSHA([]byte("new\n")),
		"server/work/dfo-lan/configs/missing.json": blobSHA([]byte("{}")),
		"server/work/dfo-lan/configs/missing.data": blobSHA([]byte("big")),
		"server/work/dfo-lan/configs/changed.data": blobSHA([]byte("upstream-binary")),
	}
	srv := httptest.NewServer(treeServer(files))
	defer srv.Close()

	got, err := ReconcileTree(context.Background(), srv.Client(), API{Base: srv.URL}, "main", root)
	if err != nil {
		t.Fatalf("ReconcileTree 失败：%v", err)
	}
	want := []string{
		"server/work/dfo-lan/configs/missing.data(add)",
		"server/work/dfo-lan/configs/missing.json(add)",
		"server/work/dfo-lan/configs/old.json(update)",
	}
	var lines []string
	for _, c := range got {
		lines = append(lines, fmt.Sprintf("%s(%s)", c.Path, c.Action))
	}
	if strings.Join(lines, ",") != strings.Join(want, ",") {
		t.Fatalf("对账清单不对：%v，期望 %v", lines, want)
	}
}

// ---- 测试辅助 ----

// githubTreeServer 模拟 GitHub 的 git/trees：一次返回全树 + truncated 标志。
func githubTreeServer(truncated bool) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		if !strings.Contains(r.URL.Path, "/git/trees/") {
			http.NotFound(w, r)
			return
		}
		w.Header().Set("Content-Type", "application/json")
		_ = json.NewEncoder(w).Encode(map[string]any{
			"tree":      []map[string]string{{"path": "server/a.go", "type": "blob", "sha": "abc"}},
			"truncated": truncated,
		})
	}
}

// 上游文件树被截断（GitHub 的 truncated=true）：清单不完整。
//
// 三种调用方的态度必须分开（2026-10-04）：
//   - 内容比对（DiffTextFiles）：降级为"没有清单"并标记 degraded，让本次更新退回 compare，
//     不报错 —— 否则大仓库上玩家会彻底无法更新；
//   - 全量对账（ReconcileTree）：如实上报 ErrTreeTruncated，由 Apply 侧决定跳过而不是回滚；
//   - 残留源文件对账（sourcecheck.FindExtra）：也必须看到错误并中止 —— 它的结论是"可以删"，
//     清单不完整时给结论会误删玩家文件。
func TestUpstreamTreeTruncatedDegrades(t *testing.T) {
	srv := httptest.NewServer(githubTreeServer(true))
	defer srv.Close()
	api := API{Base: srv.URL, GitHub: true, RawBase: srv.URL}
	root := t.TempDir()
	writeFile(t, root, "server/a.go", "package a\n")

	if _, err := UpstreamTree(context.Background(), srv.Client(), api, "main", "server"); !errors.Is(err, ErrTreeTruncated) {
		t.Fatalf("应返回 ErrTreeTruncated，实际：%v", err)
	}
	files, degraded, err := DiffTextFiles(context.Background(), srv.Client(), api, "main", root)
	if err != nil {
		t.Fatalf("内容比对不应因截断而失败：%v", err)
	}
	if !degraded || len(files) != 0 {
		t.Fatalf("截断时应降级为空清单：files=%v degraded=%v", files, degraded)
	}
	if _, err := ReconcileTree(context.Background(), srv.Client(), api, "main", root); !errors.Is(err, ErrTreeTruncated) {
		t.Fatalf("对账应上报 ErrTreeTruncated，实际：%v", err)
	}
	if _, err := DivergedTextFiles(context.Background(), srv.Client(), api, "main", root); !errors.Is(err, ErrTreeTruncated) {
		t.Fatalf("诊断应上报 ErrTreeTruncated，实际：%v", err)
	}
}

// 未截断的 GitHub 树正常参与比对（防止降级逻辑把正常路径一起吞掉）。
func TestUpstreamTreeGitHubNotTruncated(t *testing.T) {
	srv := httptest.NewServer(githubTreeServer(false))
	defer srv.Close()
	api := API{Base: srv.URL, GitHub: true, RawBase: srv.URL}
	root := t.TempDir()

	got, degraded, err := DiffTextFiles(context.Background(), srv.Client(), api, "main", root)
	if err != nil || degraded {
		t.Fatalf("不应降级：degraded=%v err=%v", degraded, err)
	}
	if len(got) != 1 || got[0].Path != "server/a.go" || got[0].Action != ActionAdd {
		t.Fatalf("本地缺失的文本类文件应判为新增：%+v", got)
	}
}

// ---- 测试辅助 ----

// dirFirstTreeServer 模拟 GitLab 的真实形态：**目录条目也占页**，而且排在最前面
// （server/reference、server/analysis-tools…），于是一页 100 条里可能一条 blob 都没有。
//
// 这是 2026-10-04 实测踩到的坑：并发改版后用"本页 blob 数 < 100"判断末页，第 1 页只含目录
// → 直接当成"只有一页"返回空清单，更新功能静默失效（Check 显示"已是最新"，什么都不更新）。
// 末页判断必须看**原始条目数**。
func dirFirstTreeServer(pages [][]string, blobs map[string]string, totalPages int) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		if !strings.Contains(r.URL.Path, "/repository/tree") {
			http.NotFound(w, r)
			return
		}
		page := 1
		if v := r.URL.Query().Get("page"); v != "" {
			_, _ = fmt.Sscanf(v, "%d", &page)
		}
		type entry struct {
			Path string `json:"path"`
			Type string `json:"type"`
			ID   string `json:"id"`
		}
		out := []entry{}
		if page >= 1 && page <= len(pages) {
			for _, p := range pages[page-1] {
				if id, ok := blobs[p]; ok {
					out = append(out, entry{Path: p, Type: "blob", ID: id})
					continue
				}
				out = append(out, entry{Path: p, Type: "tree", ID: "d:" + p}) // 目录条目
			}
		}
		if totalPages > 0 {
			w.Header().Set("X-Total-Pages", fmt.Sprintf("%d", totalPages))
		}
		w.Header().Set("Content-Type", "application/json")
		_ = json.NewEncoder(w).Encode(out)
	}
}

// 第 1 页装满但全是目录条目时，必须继续按 x-total-pages 拉完其余页（回归：清单变空）。
func TestUpstreamTreeSkipsDirectoryOnlyFirstPage(t *testing.T) {
	dirs := make([]string, 0, 100)
	for i := 0; i < 100; i++ {
		dirs = append(dirs, fmt.Sprintf("server/dir%03d", i))
	}
	blobs := map[string]string{
		"server/a.go": blobSHA([]byte("package a\n")),
		"server/b.go": blobSHA([]byte("package b\n")),
	}
	pages := [][]string{dirs, {"server/a.go", "server/b.go"}} // 第 1 页 100 条目录，第 2 页 2 个文件
	srv := httptest.NewServer(dirFirstTreeServer(pages, blobs, 2))
	defer srv.Close()

	got, err := UpstreamTree(context.Background(), srv.Client(), API{Base: srv.URL}, "main", "server")
	if err != nil {
		t.Fatalf("UpstreamTree 失败：%v", err)
	}
	if len(got) != 2 {
		t.Fatalf("第 1 页只含目录时不能提前收工，应拿到 2 个文件，实际 %d 个：%v", len(got), got)
	}
}

// 没有 x-total-pages 时走串行翻页，末页判据同样必须按原始条目数（目录也占页）。
func TestUpstreamTreeSerialFallbackDirOnlyPage(t *testing.T) {
	dirs := make([]string, 0, 100)
	for i := 0; i < 100; i++ {
		dirs = append(dirs, fmt.Sprintf("server/dir%03d", i))
	}
	blobs := map[string]string{"server/a.go": blobSHA([]byte("package a\n"))}
	pages := [][]string{dirs, {"server/a.go"}}
	srv := httptest.NewServer(dirFirstTreeServer(pages, blobs, 0)) // 不给 x-total-pages
	defer srv.Close()

	got, err := UpstreamTree(context.Background(), srv.Client(), API{Base: srv.URL}, "main", "server")
	if err != nil {
		t.Fatalf("UpstreamTree 失败：%v", err)
	}
	if len(got) != 1 || got["server/a.go"] == "" {
		t.Fatalf("串行兜底漏页：%v", got)
	}
}

// 任意一页失败 → 整体报错（清单不完整时的结论会误删玩家文件，绝不允许"尽量返回"）。
func TestUpstreamTreeFailsWhenAnyPageFails(t *testing.T) {
	dirs := make([]string, 0, 100)
	for i := 0; i < 100; i++ {
		dirs = append(dirs, fmt.Sprintf("server/dir%03d", i))
	}
	inner := dirFirstTreeServer([][]string{dirs, {"server/a.go"}}, map[string]string{"server/a.go": "x"}, 3)
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if strings.Contains(r.URL.Path, "/repository/tree") && r.URL.Query().Get("page") == "3" {
			w.WriteHeader(http.StatusInternalServerError) // 第 3 页炸
			return
		}
		inner(w, r)
	}))
	defer srv.Close()

	if _, err := UpstreamTree(context.Background(), srv.Client(), API{Base: srv.URL}, "main", "server"); err == nil {
		t.Fatal("任一页失败时必须整体报错，不能返回不完整清单")
	}
}

// 传提交 SHA 时同一份清单只拉一次（一次更新里 Check / 重查 / 对账会各要一次）。
func TestUpstreamTreeCachesByCommitSHA(t *testing.T) {
	files := map[string]string{"server/a.go": blobSHA([]byte("package a\n"))}
	var hits int
	inner := treeServer(files)
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		hits++
		inner(w, r)
	}))
	defer srv.Close()

	sha := strings.Repeat("a", 40)
	api := API{Base: srv.URL}
	if _, err := UpstreamTree(context.Background(), srv.Client(), api, sha, "server"); err != nil {
		t.Fatal(err)
	}
	first := hits
	if _, err := UpstreamTree(context.Background(), srv.Client(), api, sha, "server"); err != nil {
		t.Fatal(err)
	}
	if hits != first {
		t.Fatalf("同一提交 SHA 的清单应命中缓存：首次 %d 次请求，第二次后又变成 %d 次", first, hits)
	}

	// 分支名不是不可变 ref：每次都真联网（分支会移动，缓存它会拿到过期清单）。
	branchHits := hits
	if _, err := UpstreamTree(context.Background(), srv.Client(), api, "main", "server"); err != nil {
		t.Fatal(err)
	}
	if hits == branchHits {
		t.Fatal("分支名不应走缓存")
	}
}

// blobSHAs：无 CRLF 时两个值相同（只算一次 SHA-1），有 CRLF 时给出 LF 规范化结果。
func TestBlobSHAs(t *testing.T) {
	lf := []byte("package a\n")
	got := blobSHAs(lf)
	if got[0] != got[1] || got[0] != blobSHA(lf) {
		t.Fatalf("无 CRLF 时应给出同一个值：%v", got)
	}
	if v := blobSHAs([]byte("package a\r\n")); v[0] == v[1] || v[1] != blobSHA(lf) {
		t.Fatalf("有 CRLF 时应给出原样值 + LF 规范化值：%v", v)
	}
}

func writeFile(t *testing.T, root, rel, content string) {
	t.Helper()
	p := filepath.Join(root, filepath.FromSlash(rel))
	if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(p, []byte(content), 0o644); err != nil {
		t.Fatal(err)
	}
}

// treeServer 模拟 GitLab 的 /repository/tree：100/页分页，条目带 blob id。
func treeServer(files map[string]string) http.HandlerFunc {
	paths := make([]string, 0, len(files))
	for p := range files {
		paths = append(paths, p)
	}
	sort.Strings(paths)
	return func(w http.ResponseWriter, r *http.Request) {
		if !strings.Contains(r.URL.Path, "/repository/tree") {
			w.WriteHeader(http.StatusNotFound)
			return
		}
		page := 1
		if v := r.URL.Query().Get("page"); v != "" {
			_, _ = fmt.Sscanf(v, "%d", &page)
		}
		const perPage = 100
		start := (page - 1) * perPage
		end := start + perPage
		if start > len(paths) {
			start = len(paths)
		}
		if end > len(paths) {
			end = len(paths)
		}
		type entry struct {
			Path string `json:"path"`
			Type string `json:"type"`
			ID   string `json:"id"`
		}
		out := []entry{}
		for _, p := range paths[start:end] {
			out = append(out, entry{Path: p, Type: "blob", ID: files[p]})
		}
		w.Header().Set("Content-Type", "application/json")
		_ = json.NewEncoder(w).Encode(out)
	}
}
