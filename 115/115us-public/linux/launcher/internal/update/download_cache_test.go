package update

import (
	"context"
	"fmt"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"testing"
)

// 中途失败后再重试：已经下好并**校验过**的文件必须零请求复用（一个请求都不发），
// 半截文件从断点续传，只有没下到的那部分才真的去碰上游。
//
// 为什么这条是硬要求（业主 2026-10-06 现场 + 追加口径「并且增加错误断点续传功能」）：
// 那次一次同步要取 2158 个文件，而玩家网络上 raw.githubusercontent.com **根本不解析**，
// 逐个文件的 raw GET 必然失败；旧实现虽然有个 update-cache，但它躺在
// server/work/dfo-lan/runtime/ 里 —— 正是 cacheclean（整目录删 update-cache）与
// resources.Cleanup（删 *.part 形态）的受管目录，一次启动清理就把续传依据吃光，
// 每次重试都得从头再打一遍。现在以"暂存区 + 台账"为准（包根 runtime/update-staging/），
// 两个清理器都不碰，所以这里断言的是"零请求复用"本身。
func TestStageResumeMakesZeroRequestsForStagedFiles(t *testing.T) {
	speedUpRetries(t)
	disableSystemProxyForTest(t)

	const (
		aBody = "body-a"
	)
	bBody := strings.Repeat("B", 200)

	var mu sync.Mutex
	hits := map[string]int{}
	truncateB := true // 第一次：b.txt 每次都只发一半就断线（半截文件留下）

	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if strings.Contains(r.URL.Path, "/repository/tree") {
			// 本用例只验证"复用/续传的请求数"：清单给空，跳过内容比对。
			_, _ = w.Write([]byte("[]"))
			return
		}
		name, body := "", ""
		switch {
		case strings.Contains(r.URL.Path, "a.txt"):
			name, body = "a.txt", aBody
		case strings.Contains(r.URL.Path, "b.txt"):
			name, body = "b.txt", bBody
		default:
			w.WriteHeader(http.StatusNotFound)
			return
		}
		mu.Lock()
		hits[name]++
		trunc := name == "b.txt" && truncateB
		mu.Unlock()
		if trunc {
			// 声明整份长度、只发前 40 字节就掐断连接（模拟 TLS/EOF 与中间层插话）：
			// 客户端会把半截内容留在 <目标>.part，下一次带 Range 续传。
			w.Header().Set("Content-Length", strconv.Itoa(len(body)))
			w.WriteHeader(http.StatusOK)
			_, _ = w.Write([]byte(body[:40]))
			if f, ok := w.(http.Flusher); ok {
				f.Flush()
			}
			panic(http.ErrAbortHandler)
		}
		// 第二次起：老老实实支持 Range。
		if v := r.Header.Get("Range"); strings.HasPrefix(v, "bytes=") {
			start := 0
			_, _ = fmt.Sscanf(v, "bytes=%d-", &start)
			if start > 0 && start < len(body) {
				w.WriteHeader(http.StatusPartialContent)
				_, _ = w.Write([]byte(body[start:]))
				return
			}
		}
		_, _ = w.Write([]byte(body))
	}))
	defer srv.Close()

	root := t.TempDir()
	opt := Options{Root: root, client: srv.Client()}
	const sha = "deadbeef"
	res := CheckResult{
		Endpoint: srv.URL + "/owner/repo",
		Branch:   "main",
		Remote:   Commit{SHA: sha},
		Files: []FileChange{
			{Path: "server/a.txt", Action: ActionAdd},
			{Path: "server/b.txt", Action: ActionAdd},
		},
	}

	// 第一次：b.txt 一直断在半截 → 暂存失败；活树必须一个字节都没动。
	stage, err := Stage(context.Background(), opt, res)
	if err == nil {
		t.Fatal("b.txt 一直失败时应报错")
	}
	if fileExists(filepath.Join(root, "server", "a.txt")) || fileExists(filepath.Join(root, "server", "b.txt")) {
		t.Error("暂存阶段绝不许碰活树")
	}
	if !fileExists(stagePath(root, sha, "server/a.txt")) {
		t.Fatalf("a.txt 应当已暂存：%s", stagePath(root, sha, "server/a.txt"))
	}
	if !fileExists(stageStatePath(root, sha)) {
		t.Fatal("暂存台账必须落盘（断点续传与零请求复用的依据）")
	}
	// 台账里必须有 a.txt 的 blob SHA 与大小：这就是"哪些文件已经备好并校验过"的记录。
	st := loadStageState(root, sha)
	entry, ok := st.Files["server/a.txt"]
	if !ok || entry.Size != int64(len(aBody)) {
		t.Fatalf("台账里应当有 a.txt 的大小：%+v", st.Files)
	}
	if !hasPartial(stagePath(root, sha, "server/b.txt")) {
		t.Fatal("b.txt 的半截文件应当保留（下次从断点续传）")
	}
	if stage.Dir == "" || !strings.Contains(stage.Dir, filepath.Join("runtime", "update-staging")) {
		t.Fatalf("暂存目录应当在包根 runtime/update-staging 下：%q", stage.Dir)
	}

	mu.Lock()
	aHitsAfterFail := hits["a.txt"]
	mu.Unlock()
	if aHitsAfterFail != 1 {
		t.Fatalf("a.txt 第一次应当只请求 1 次，实际 %d", aHitsAfterFail)
	}

	// 第二次：模拟"关掉启动器再打开"——进程内缓存（清单/配额/分支）全部清空，只靠盘上的暂存区。
	resetUpdateMemCachesForTest()
	mu.Lock()
	truncateB = false
	mu.Unlock()

	stage2, err := Stage(context.Background(), opt, res)
	if err != nil {
		t.Fatalf("第二次应当成功（续传）：%v", err)
	}
	mu.Lock()
	aHitsFinal := hits["a.txt"]
	mu.Unlock()
	if aHitsFinal != aHitsAfterFail {
		t.Errorf("a.txt 第二次不该再请求上游（暂存命中，零请求），请求数 %d → %d", aHitsAfterFail, aHitsFinal)
	}
	if !stage2.Complete {
		t.Fatalf("第二次应当暂存完整：%+v", stage2)
	}
	if stage2.Reused != 1 {
		t.Errorf("应当复用 1 个已备好的文件，实际 Reused=%d（%+v）", stage2.Reused, stage2)
	}
	if stage2.Resumed != 1 {
		t.Errorf("b.txt 有半截文件，应当算续传，实际 Resumed=%d（%+v）", stage2.Resumed, stage2)
	}
	if got, _ := os.ReadFile(stagePath(root, sha, "server/b.txt")); string(got) != bBody {
		t.Fatalf("b.txt 续传后的内容不完整：%d 字节（期望 %d）", len(got), len(bBody))
	}

	// 落地：活树拿到两份内容，暂存目录按规则清掉。
	out, err := ApplyStaged(context.Background(), opt, res, stage2)
	if err != nil {
		t.Fatalf("落地失败：%v", err)
	}
	if out.Added != 2 {
		t.Fatalf("应当新增 2 个文件，实际 %+v", out)
	}
	if got, _ := os.ReadFile(filepath.Join(root, "server", "a.txt")); string(got) != aBody {
		t.Fatalf("a.txt 内容不对：%q", got)
	}
	if dirExists(StagingDir(root, sha)) {
		t.Error("落地成功后，本次修订的暂存目录应当被清掉")
	}
}
