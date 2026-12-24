package update

import (
	"context"
	"encoding/json"
	"fmt"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// refsMock 模拟服务端源码仓库的 GitLab 接口：project（默认分支）、tags、branches、commits。
//
// 时间故意给成"标签旧、分支新"，用来验证两条通道都按提交时间**从新到旧**排序。
type refsMock struct {
	defaultBranch string
	tags          []map[string]any
	branches      []map[string]any
	commits       []map[string]any // 按新→旧给
	perPage       int
}

func (m *refsMock) handler(t *testing.T) http.Handler {
	t.Helper()
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		p := r.URL.Path
		w.Header().Set("Content-Type", "application/json")
		switch {
		case strings.HasSuffix(p, "/repository/tags"):
			_ = json.NewEncoder(w).Encode(m.tags)
		case strings.HasSuffix(p, "/repository/branches"):
			_ = json.NewEncoder(w).Encode(m.branches)
		case strings.HasSuffix(p, "/repository/commits"):
			perPage := m.perPage
			if perPage <= 0 {
				perPage = 50
			}
			page := 1
			if v := r.URL.Query().Get("page"); v != "" {
				_, _ = fmt.Sscanf(v, "%d", &page)
			}
			start := (page - 1) * perPage
			end := start + perPage
			if start > len(m.commits) {
				start = len(m.commits)
			}
			if end > len(m.commits) {
				end = len(m.commits)
			}
			_ = json.NewEncoder(w).Encode(m.commits[start:end])
		default: // 仓库信息本身
			_ = json.NewEncoder(w).Encode(map[string]any{"default_branch": m.defaultBranch})
		}
	})
}

func refTag(name, sha, title, when string) map[string]any {
	return map[string]any{"name": name, "commit": map[string]any{
		"id": sha, "short_id": sha[:8], "title": title, "author_name": "upstream",
		"committed_date": when, "created_at": when,
	}}
}

func refBranch(name, sha, title, when string) map[string]any {
	return map[string]any{"name": name, "commit": map[string]any{
		"id": sha, "short_id": sha[:8], "title": title, "author_name": "upstream",
		"committed_date": when, "created_at": when,
	}}
}

func devCommit(sha, title, when string) map[string]any {
	return map[string]any{"id": sha, "short_id": sha[:8], "title": title,
		"author_name": "upstream", "created_at": when}
}

func newRefsCase(t *testing.T, m *refsMock) (Options, string) {
	t.Helper()
	srv := httptest.NewServer(m.handler(t))
	t.Cleanup(srv.Close)
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server", "work"), 0o755); err != nil {
		t.Fatal(err)
	}
	return Options{Endpoint: srv.URL + "/user/repo", Branch: "main", Root: root}, root
}

// Release 通道：列出标签 + 发布线分支，且从新到旧；第一项标为"最新"。
func TestRefsReleaseChannelNewestFirst(t *testing.T) {
	m := &refsMock{
		defaultBranch: "main",
		tags: []map[string]any{
			refTag("v1.0.2", "1111111111111111111111111111111111111111", "旧标签", "2026-09-18T10:00:00.000+08:00"),
			refTag("v1.0.7", "2222222222222222222222222222222222222222", "新标签", "2026-09-21T16:24:58.000+00:00"),
		},
		branches: []map[string]any{
			refBranch("release/1.1", "3333333333333333333333333333333333333333", "发布分支", "2026-10-01T09:00:00.000+08:00"),
			refBranch("main", "4444444444444444444444444444444444444444", "主干", "2026-10-04T20:48:00.000+08:00"),
			refBranch("pvf-direct", "5555555555555555555555555555555555555555", "开发分支", "2026-10-01T03:30:10.000+01:00"),
		},
	}
	opt, _ := newRefsCase(t, m)
	res, err := Refs(context.Background(), opt, ChannelRelease, 1, 50)
	if err != nil {
		t.Fatalf("Refs 失败：%v", err)
	}
	var names []string
	for _, e := range res.Entries {
		names = append(names, e.Name)
	}
	// 期望：发布分支(10-01) → v1.0.7(09-21 UTC=09-22 北京) → v1.0.2(09-18)；main / pvf-direct 不属于发布通道
	want := []string{"release/1.1", "v1.0.7", "v1.0.2"}
	if strings.Join(names, ",") != strings.Join(want, ",") {
		t.Fatalf("发布通道清单不对：%v，期望 %v", names, want)
	}
	if !res.Entries[0].Latest {
		t.Error("第一项应标为最新")
	}
	if res.Entries[0].Kind != "branch" || res.Entries[1].Kind != "tag" {
		t.Errorf("条目类型不对：%+v", res.Entries)
	}
}

// Dev 通道：默认分支的提交记录，分页；第一项代表"跟随最新"（Follow=true），只有第一页标。
func TestRefsDevChannelPaginationAndFollow(t *testing.T) {
	var commits []map[string]any
	for i := 0; i < 5; i++ {
		commits = append(commits, devCommit(fmt.Sprintf("%040d", i), fmt.Sprintf("提交 %d", i), "2026-10-04T20:00:00.000+08:00"))
	}
	m := &refsMock{defaultBranch: "main", commits: commits, perPage: 2}
	opt, _ := newRefsCase(t, m)

	res, err := Refs(context.Background(), opt, ChannelDev, 1, 2)
	if err != nil {
		t.Fatalf("Refs 失败：%v", err)
	}
	if len(res.Entries) != 2 || !res.HasMore {
		t.Fatalf("第一页应有 2 项且还有下一页：%d 项 hasMore=%v", len(res.Entries), res.HasMore)
	}
	if !res.Entries[0].Follow {
		t.Error("开发通道第一项应表示「跟随默认分支」")
	}
	if res.Entries[1].Follow {
		t.Error("只有第一项才是「跟随最新」")
	}
	if res.DefaultBranch != "main" {
		t.Errorf("默认分支应解析为 main，实际 %q", res.DefaultBranch)
	}

	// 第二页：不应再标 Follow
	res2, err := Refs(context.Background(), opt, ChannelDev, 2, 2)
	if err != nil {
		t.Fatal(err)
	}
	if len(res2.Entries) != 2 {
		t.Fatalf("第二页应有 2 项，实际 %d", len(res2.Entries))
	}
	for _, e := range res2.Entries {
		if e.Follow {
			t.Error("第二页不该有「跟随最新」标记")
		}
	}
}

// "当前"标记：跟随目标同名，或本地已同步到的提交与条目一致。
func TestRefsMarksCurrent(t *testing.T) {
	m := &refsMock{
		defaultBranch: "main",
		tags: []map[string]any{
			refTag("v1.0.7", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "发布", "2026-09-21T16:24:58.000+00:00"),
			refTag("v1.0.2", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "旧发布", "2026-09-18T10:00:00.000+08:00"),
		},
	}
	opt, root := newRefsCase(t, m)
	// 跟随目标= v1.0.2 这个标签
	if err := SetBaseline(root, opt.Endpoint, "v1.0.2", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"); err != nil {
		t.Fatal(err)
	}
	opt.Branch = "v1.0.2"
	res, err := Refs(context.Background(), opt, ChannelRelease, 1, 50)
	if err != nil {
		t.Fatal(err)
	}
	var marked []string
	for _, e := range res.Entries {
		if e.Current {
			marked = append(marked, e.Name)
		}
	}
	if len(marked) != 1 || marked[0] != "v1.0.2" {
		t.Fatalf("应只把 v1.0.2 标为当前，实际 %v", marked)
	}
}

// 未知通道回退到 dev；通道合法性判断。
func TestRefsUnknownChannelFallsBackToDev(t *testing.T) {
	if IsChannel("nope") {
		t.Error("IsChannel(未知) 应为 false")
	}
	m := &refsMock{defaultBranch: "main", commits: []map[string]any{devCommit("cccccccccccccccccccccccccccccccccccccccc", "c1", "2026-10-04T20:00:00.000+08:00")}}
	opt, _ := newRefsCase(t, m)
	res, err := Refs(context.Background(), opt, "nope", 1, 50)
	if err != nil {
		t.Fatal(err)
	}
	if res.Channel != ChannelDev {
		t.Errorf("未知通道应回退 dev，实际 %q", res.Channel)
	}
	if len(res.Entries) != 1 {
		t.Errorf("应返回 dev 通道的提交，实际 %d 项", len(res.Entries))
	}
}

// 分页的第二页不能标"最新"：markLatestAndCurrent 曾对"传入切片的第 0 项"一律打标，
// 于是翻到第 2 页时，一屏历史提交的第一条会被界面显示成【最新】（误导玩家）。
func TestRefsSecondPageDoesNotMarkLatest(t *testing.T) {
	var commits []map[string]any
	for i := 0; i < 4; i++ {
		commits = append(commits, devCommit(fmt.Sprintf("%040d", i), fmt.Sprintf("提交 %d", i), "2026-10-04T20:00:00+08:00"))
	}
	m := &refsMock{defaultBranch: "main", commits: commits, perPage: 2}
	opt, _ := newRefsCase(t, m)

	first, err := Refs(context.Background(), opt, ChannelDev, 1, 2)
	if err != nil {
		t.Fatal(err)
	}
	if !first.Entries[0].Latest {
		t.Error("第一页第一项应是「最新」")
	}

	second, err := Refs(context.Background(), opt, ChannelDev, 2, 2)
	if err != nil {
		t.Fatal(err)
	}
	for i, e := range second.Entries {
		if e.Latest {
			t.Errorf("第二页第 %d 项不该标「最新」（它是历史提交）：%s %s", i+1, e.Short, e.Title)
		}
		if e.Follow {
			t.Errorf("第二页第 %d 项不该标「跟随分支」", i+1)
		}
	}
}
