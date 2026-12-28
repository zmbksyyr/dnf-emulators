package update

import (
	"context"
	"errors"
	"io"
	"net/http"
	"net/http/httptest"
	"os"
	"strings"
	"testing"
	"time"

	"dfolauncher/internal/nethealth"
)

// 解析与降级的单测（不打网络）：atom 内容照 GitHub 真实格式截取，非 200 必须报"不可用"
// 让调用方退回 API，而不是把空提交当成"没有更新"。
func TestLatestCommitAtomParsing(t *testing.T) {
	const feed = `<?xml version="1.0" encoding="UTF-8"?>
<feed xmlns="http://www.w3.org/2005/Atom" xmlns:media="http://search.yahoo.com/mrss/">
  <id>tag:github.com,2008:/KinkOwO/115/commits/main</id>
  <title>Recent Commits to 115:main</title>
  <updated>2026-10-04T16:53:24Z</updated>
  <entry>
    <id>tag:github.com,2008:Grit::Commit/6fc705714c08a679ff5c52b501dc7c91940410d5</id>
    <link type="text/html" rel="alternate" href="https://github.com/KinkOwO/115/commit/6fc705714c08a679ff5c52b501dc7c91940410d5"/>
    <title>Merge branch 'main' into 'main'</title>
    <updated>2026-10-04T16:53:24Z</updated>
    <author><name>RicardoLz</name></author>
  </entry>
</feed>`
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if !strings.HasSuffix(r.URL.Path, "/commits/main.atom") {
			http.NotFound(w, r)
			return
		}
		w.Header().Set("Content-Type", "application/atom+xml; charset=utf-8")
		_, _ = io.WriteString(w, feed)
	}))
	defer srv.Close()

	// 让取 atom 的地址指向替身（生产里由 API.atomURL 给出 github.com 上的订阅地址）。
	old := commitAtom
	commitAtom = func(API, string) string { return srv.URL + "/KinkOwO/115/commits/main.atom" }
	t.Cleanup(func() { commitAtom = old })

	a := API{Base: "https://api.github.com/repos/KinkOwO/115", GitHub: true,
		RawBase: "https://raw.githubusercontent.com/KinkOwO/115"}
	c, err := latestCommitAtom(context.Background(), srv.Client(), a, "main")
	if err != nil {
		t.Fatalf("解析真实格式的 atom 失败：%v", err)
	}
	if c.SHA != "6fc705714c08a679ff5c52b501dc7c91940410d5" || c.ShortSHA != "6fc70571" {
		t.Fatalf("SHA 解析不对：%+v", c)
	}
	if c.Title != "Merge branch 'main' into 'main'" || c.Author != "RicardoLz" || c.When == "" {
		t.Fatalf("标题/作者/时间解析不对：%+v", c)
	}
}

// 非 200（订阅关闭 / 分支不存在 / 被限流）必须报 errAtomUnavailable，让调用方退回 API。
func TestLatestCommitAtomUnavailable(t *testing.T) {
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		http.Error(w, "403", http.StatusForbidden)
	}))
	defer srv.Close()
	old := commitAtom
	commitAtom = func(API, string) string { return srv.URL + "/x/commits/main.atom" }
	t.Cleanup(func() { commitAtom = old })

	a := API{Base: "https://api.github.com/repos/KinkOwO/115", GitHub: true}
	if _, err := latestCommitAtom(context.Background(), srv.Client(), a, "main"); !errors.Is(err, errAtomUnavailable) {
		t.Fatalf("非 200 应报 errAtomUnavailable，实际 %v", err)
	}
}

// 现场（2026-10-05 18:51）：把上游最新提交记成基线的动作报
//
//	建立更新基线失败：读取上游提交失败：HTTP 403
//
// 原因是 GitHub **未登录 API** 的 60 次/小时/**每 IP** 配额被用光（超限回 403，且响应体
// 里什么都不解释）。这一段把它挪到**不计入该配额**的提交 Atom 订阅上：
// https://github.com/<用户>/<仓库>/commits/<分支>.atom
//
// 下面这条用例真的打网络（只读、不写任何状态），用 -run 单独跑：
//
//	$env:DFO_UPDATE_LIVE=1; go test ./internal/update -run TestLatestCommitAtomLive -v
func TestLatestCommitAtomLive(t *testing.T) {
	if os.Getenv("DFO_UPDATE_LIVE") == "" {
		t.Skip("设置 DFO_UPDATE_LIVE=1 启用（需要网络）")
	}
	a, err := apiBase("https://github.com/KinkOwO/115")
	if err != nil {
		t.Fatal(err)
	}
	if u := a.atomURL("main"); u != "https://github.com/KinkOwO/115/commits/main.atom" {
		t.Fatalf("atom 地址不对：%q", u)
	}
	client := nethealth.Client(60 * time.Second)
	c, err := latestCommitAtom(context.Background(), client, a, "main")
	if err != nil {
		t.Fatalf("atom 取最新提交失败：%v", err)
	}
	if len(c.SHA) != 40 {
		t.Fatalf("应拿到完整 40 位 SHA，实际 %q", c.SHA)
	}
	if c.Title == "" || c.When == "" {
		t.Fatalf("标题/时间不该为空：%+v", c)
	}
	t.Logf("atom 最新提交：%s | %s | %s | %s", c.SHA, c.ShortSHA, c.Title, c.When)

	// 与 API 路径对照：两者必须是同一个提交（证明 atom 这份数据可以当基线用）。
	apiCommit, err := latestCommitAPI(context.Background(), client, a, "main")
	if err != nil {
		t.Skipf("对照用的 API 路径这次取不到（很可能正是 403/限流）：%v", err)
	}
	if apiCommit.SHA != c.SHA {
		t.Fatalf("atom 与 API 给出的最新提交不一致：atom=%s api=%s", c.SHA, apiCommit.SHA)
	}
	t.Logf("与 API 对照一致：%s", apiCommit.ShortSHA)
}
