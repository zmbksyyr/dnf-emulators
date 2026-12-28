package toolchain

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"sync/atomic"
	"testing"
	"time"
)

// InspectManifest 是**只读探测**（资源检查的版本 ID 闸门靠它），只有一个源。
//
// 业主 2026-10-07 定稿"不再支持源自动回退"之后，这里不再有两源并发抢答
// （sources.Race 已删除）：探测就是对着唯一源取一次清单，失败如实报错。
// 这条用例钉住两件事：请求确实打在**唯一源**上，且请求次数恰好是 1（没有多余的试探）。
func TestInspectManifestProbesTheSingleSource(t *testing.T) {
	root := t.TempDir()

	m := Manifest{Schema: 1, Packages: []Package{{
		Name: "server-bin", URL: "tools/tools-server-bin.zip", Size: 123, SHA256: "ab", Files: 1,
		Check: "server/work/dfo-lan/bin/wireprobe-pvf.exe", Target: "server",
	}}}
	body, err := json.Marshal(m)
	if err != nil {
		t.Fatal(err)
	}

	var hits int32
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/-/raw/master/"+ManifestRel {
			http.NotFound(w, r)
			return
		}
		atomic.AddInt32(&hits, 1)
		_, _ = w.Write(body)
	}))
	defer srv.Close()

	settings := `{"selfupdate":{"endpoint":"` + srv.URL + `","branch":"master"},` +
		`"update":{"endpoint":"` + srv.URL + `","branch":"master"}}`
	if err := os.WriteFile(filepath.Join(root, "launcher.settings.json"), []byte(settings), 0o644); err != nil {
		t.Fatal(err)
	}

	got, src, err := InspectManifest(context.Background(), root, nil)
	if err != nil {
		t.Fatalf("唯一源可用时不该报错：%v", err)
	}
	if len(got.Packages) != 1 || got.Packages[0].Name != "server-bin" {
		t.Fatalf("拿到的清单不对：%+v", got)
	}
	if src.Repo != srv.URL {
		t.Fatalf("提供清单的源应当是唯一源 %q，实际 %+v", srv.URL, src)
	}
	if n := atomic.LoadInt32(&hits); n != 1 {
		t.Fatalf("只读探测应当恰好请求唯一源 1 次（没有第二源可试），实际 %d 次", n)
	}
}

// 预算本身也要有上界：源挂住时，探测不能把启动链拖满 FetchManifest 的 60 秒客户端上限。
//
// 这里把 ManifestProbeBudget 临时改到 400ms —— 它是运行期没人碰的 var，只留这一个测试接缝，
// 否则这条用例每次都要真等 12 秒。
func TestInspectManifestHonorsProbeBudget(t *testing.T) {
	old := ManifestProbeBudget
	ManifestProbeBudget = 400 * time.Millisecond
	defer func() { ManifestProbeBudget = old }()

	root := t.TempDir()
	hang := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		<-r.Context().Done() // 永不回包，直到客户端超时/取消
	}))
	defer hang.Close()

	settings := `{"selfupdate":{"endpoint":"` + hang.URL + `","branch":"master"},` +
		`"update":{"endpoint":"` + hang.URL + `","branch":"master"}}`
	if err := os.WriteFile(filepath.Join(root, "launcher.settings.json"), []byte(settings), 0o644); err != nil {
		t.Fatal(err)
	}

	start := time.Now()
	_, _, err := InspectManifest(context.Background(), root, nil)
	elapsed := time.Since(start)
	if err == nil {
		t.Fatal("源挂住时必须报错（没有备用源可换）")
	}
	if elapsed > ManifestProbeBudget+2*time.Second {
		t.Fatalf("探测超时没有收在预算内：耗时 %v，预算 %v", elapsed, ManifestProbeBudget)
	}
}
