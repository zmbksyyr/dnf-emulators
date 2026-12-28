package selfupdate

import (
	"context"
	"net/http"
	"os"
	"path/filepath"
	"testing"
	"time"

	"dfolauncher/internal/update"
)

// 真实网络连通性测试（验证 GitLab raw 直链格式与自更新全链路）。
//
//	$env:DFO_SELFUPDATE_LIVE=1; go test ./internal/selfupdate -run TestRawURLReachable -v
func TestRawURLReachable(t *testing.T) {
	if os.Getenv("DFO_SELFUPDATE_LIVE") == "" {
		t.Skip("设置 DFO_SELFUPDATE_LIVE=1 启用（需要网络）")
	}
	ctx, cancel := context.WithTimeout(context.Background(), 30*time.Second)
	defer cancel()

	url := rawURL(DefaultEndpoint, DefaultBranch, "README.md")
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, url, nil)
	if err != nil {
		t.Fatal(err)
	}
	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		t.Fatalf("raw 直链不可达：%v", err)
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("raw 直链返回 HTTP %d（%s）", resp.StatusCode, url)
	}
	t.Logf("raw 直链格式可用：%s", url)

	// version.json 已发布时，顺带验证 Check 全链路
	st, err := Check(ctx, DefaultEndpoint, DefaultBranch, "1.0.0-beta2")
	if err != nil {
		t.Logf("version.json 尚未发布或不可读（非失败）：%v", err)
		return
	}
	t.Logf("Check 成功：latest=%s has_update=%v endpoint=%s", st.Latest, st.HasUpdate, st.Endpoint)
}

// 全链路：真实下载新版 exe 并校验 SHA256 与版本清单一致（需网络，约几秒/8MB）。
func TestLiveDownloadMatchesManifest(t *testing.T) {
	if os.Getenv("DFO_SELFUPDATE_LIVE") == "" {
		t.Skip("设置 DFO_SELFUPDATE_LIVE=1 启用（需要网络）")
	}
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Minute)
	defer cancel()

	st, err := Check(ctx, DefaultEndpoint, DefaultBranch, "1.0.0-beta2")
	if err != nil {
		t.Fatalf("Check 失败：%v", err)
	}
	t.Logf("远端最新：%s（has_update=%v，声明体积 %d 字节）", st.Latest, st.HasUpdate, st.Size)
	if !st.HasUpdate {
		t.Fatalf("期望检测到更新（远端 %s 应高于 1.0.0-beta2）", st.Latest)
	}

	dir := t.TempDir()
	dst := filepath.Join(dir, "DFOLauncher.exe")
	dl := update.NewDownloader()
	var last int64
	dl.Progress = func(done, total int64) { last = done }
	url := rawURL(DefaultEndpoint, DefaultBranch, st.Manifest.ExeURL)
	if err := dl.Fetch(ctx, url, dst, st.Manifest.ExeSHA256, st.Manifest.ExeSize); err != nil {
		t.Fatalf("下载/校验失败：%v", err)
	}
	fi, err := os.Stat(dst)
	if err != nil {
		t.Fatal(err)
	}
	t.Logf("下载完成：%d 字节（进度回调末值 %d），SHA256 与清单一致 ✓", fi.Size(), last)
}
