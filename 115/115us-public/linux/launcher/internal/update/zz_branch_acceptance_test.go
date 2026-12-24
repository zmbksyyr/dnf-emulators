//go:build acceptbranch

// zz_branch_acceptance_test.go —— 更新页「分支/清单取不到」这条业主口径的验收
//（带 acceptbranch 构建标签，默认不参与 go test）。
//
// 2026-10-05 业主真机截图：设置里 `update.branch=master`（那是**启动器自身仓库**的分支名），
// 更新页甩出一句裸 `HTTP 404`。2026-10-07 业主又定稿"更新源固定为主源、不再支持自动回退"，
// 于是这里要验的变成三件事：
//
//	① 服务端侧读到 master 不再照用 → 改用 main（并留一句人话提示）；
//	② 源上取不到配置的分支时**如实报错**（点明源与原因），不再整轮改用别的源；
//	③ 报错必须是**可执行的人话**，而不是裸状态码。
//
// 用法：go test ./internal/update/ -tags acceptbranch -count=1 -v -run TestAcceptBranch -timeout 5m
package update

import (
	"context"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"testing"

	"dfolauncher/internal/config"
	"dfolauncher/internal/logbus"
)

var shaLike = regexp.MustCompile(`^[0-9a-fA-F]{7,40}$`)

// refGate 把一个替身仓库包成"只认这些分支"的仓库：别的 ref 一律 404（GitLab 的真实行为）。
//
// 为什么必须加它：既有替身（mockGitLab）忽略 ref，于是"分支不存在"这条路径根本走不到 ——
// 而业主看到的正是它。
func refGate(allowed ...string) func(http.Handler) http.Handler {
	allow := map[string]bool{}
	for _, b := range allowed {
		allow[b] = true
	}
	return func(inner http.Handler) http.Handler {
		return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
			ref := r.URL.Query().Get("ref_name") // GitLab commits
			if ref == "" {
				ref = r.URL.Query().Get("ref") // GitLab tree / files
			}
			if ref == "" {
				ref = r.URL.Query().Get("sha") // GitHub commits
			}
			// 提交 SHA 一律放行：它由别处的 ref 解析而来，不是"用户填的分支名"。
			if ref != "" && !allow[ref] && !shaLike.MatchString(ref) {
				http.NotFound(w, r)
				return
			}
			inner.ServeHTTP(w, r)
		})
	}
}

// writeBranchAcceptanceSettings 写一份"服务端跟随更新"设置（**唯一源**；没有 fallback_*）。
func writeBranchAcceptanceSettings(t *testing.T, root, endpoint, branch string) {
	t.Helper()
	body := `{"update":{"endpoint":"` + endpoint + `","branch":"` + branch + `","enabled":true}}`
	if err := os.WriteFile(config.SettingsPath(root), []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
}

// acceptanceRoot 造一个带 server/work 的临时根（更新基线文件写在它下面）。
func acceptanceRoot(t *testing.T) string {
	t.Helper()
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server", "work"), 0o755); err != nil {
		t.Fatal(err)
	}
	return root
}

// TestAcceptBranchMasterUsesMain 是业主截图那一幕的正面复验：
// 设置里写 master → 服务端侧改用 main → 检查更新**正常拿到结论**（不再是 404）。
func TestAcceptBranchMasterUsesMain(t *testing.T) {
	m := &mockGitLab{latestSHA: "aaaaaaaa", commits: []map[string]any{commit("aaaaaaaa", "init")}}
	srv := httptest.NewServer(refGate("main")(m.handler(t)))
	defer srv.Close()
	root := acceptanceRoot(t)

	endpoint := srv.URL + "/user/repo"
	writeBranchAcceptanceSettings(t, root, endpoint, "master")

	config.ServerBranchNoticeReset()
	ep, branch, enabled := config.UpdateSource(root)
	if branch != "main" {
		t.Fatalf("master 不该被照用：期望 main，实际 %q", branch)
	}
	log := logbus.New(80)
	if notice := config.ServerBranchNotice(); notice != "" {
		log.Warn("%s", notice) // 与 cmd/launcher 的 update.check 同一条口径
	}

	res, err := Check(context.Background(), Options{
		Endpoint: ep, Branch: branch, Root: root, Log: log,
	})
	text := logText(log)
	t.Logf("设置：update.branch=master → 实际使用 endpoint=%s branch=%s（enabled=%v）", ep, branch, enabled)
	t.Logf("日志（原样）：\n%s", text)
	if err != nil {
		t.Fatalf("master 被改写成 main 之后检查不该失败：%v", err)
	}
	if !strings.Contains(text, "已改用 main") {
		t.Fatalf("日志里应当写明分支被改写：\n%s", text)
	}
	if strings.Contains(text, "HTTP 404") {
		t.Fatalf("不该出现 404：\n%s", text)
	}
	t.Logf("结论：远端 %s（NoBaseline=%v HasUpdate=%v），全程没有 404", res.Remote.ShortSHA, res.NoBaseline, res.HasUpdate)
}

// TestAcceptUnknownBranchFailsHonestly：配置的分支在源上不存在（真实 404）→ 如实报错。
//
// 业主 2026-10-07 起没有备用源可换，所以这里的正确行为是"报错"，而不是"整轮改用别的源"。
func TestAcceptUnknownBranchFailsHonestly(t *testing.T) {
	// 源：只有 main，"release-9" 不存在。
	m := &mockGitLab{latestSHA: "aaaaaaaa", commits: []map[string]any{commit("aaaaaaaa", "init")}}
	srv := httptest.NewServer(refGate("main")(m.handler(t)))
	defer srv.Close()

	root := acceptanceRoot(t)
	endpoint := srv.URL + "/user/repo"
	writeBranchAcceptanceSettings(t, root, endpoint, "release-9")
	log := logbus.New(120)

	ep, branch, _ := config.UpdateSource(root)
	if branch != "release-9" {
		t.Fatalf("非 master 的其它分支应原样保留（不硬挡），实际 %q", branch)
	}
	_, err := Check(context.Background(), Options{
		Endpoint: ep, Branch: branch, Root: root, Log: log,
	})
	text := logText(log)
	t.Logf("设置：update.branch=%s（源上没有这个分支）", branch)
	t.Logf("日志（原样）：\n%s", text)
	if err == nil {
		t.Fatal("分支不存在时必须如实报错（没有备用源可换）")
	}
	msg := err.Error()
	for _, want := range []string{"取不到服务端源码清单", "release-9", "launcher.settings.json", "处理："} {
		if !strings.Contains(msg, want) {
			t.Fatalf("报错里应当有 %q，实际：\n%s", want, msg)
		}
	}
	if strings.Contains(msg, "备用源") || strings.Contains(msg, "fallback_endpoint") {
		t.Fatalf("报错不该再指路一个被删掉的设置项：\n%s", msg)
	}
	t.Logf("结论（原样）：\n%s", msg)
}

// TestAcceptUnknownBranchErrorIsHumanReadable：
// 源取不到 → 报错必须是可执行的人话（不是裸 HTTP 404），且指到设置文件与分支口径。
func TestAcceptUnknownBranchErrorIsHumanReadable(t *testing.T) {
	m := &mockGitLab{latestSHA: "aaaaaaaa", commits: []map[string]any{commit("aaaaaaaa", "init")}}
	srv := httptest.NewServer(refGate("main")(m.handler(t)))
	defer srv.Close()

	root := acceptanceRoot(t)
	writeBranchAcceptanceSettings(t, root, srv.URL+"/user/repo", "release-9")
	log := logbus.New(120)

	_, err := Check(context.Background(), Options{
		Endpoint: srv.URL + "/user/repo", Branch: "release-9", Root: root, Log: log,
	})
	if err == nil {
		t.Fatal("分支不存在时必须报错")
	}
	msg := err.Error()
	t.Logf("设置：update.branch=release-9；唯一源上没有这个分支")
	t.Logf("报错（原样）：\n%s", msg)
	for _, want := range []string{"取不到服务端源码清单", "处理：", "launcher.settings.json", "release-9"} {
		if !strings.Contains(msg, want) {
			t.Fatalf("人话报错里应当有 %q，实际：\n%s", want, msg)
		}
	}
	if strings.HasPrefix(strings.TrimSpace(msg), "HTTP") || strings.TrimSpace(msg) == "HTTP 404" {
		t.Fatalf("不许把裸状态码甩给玩家：\n%s", msg)
	}
	t.Logf("（首行是人话，状态码只作为细节出现在原始信息里）")
}
