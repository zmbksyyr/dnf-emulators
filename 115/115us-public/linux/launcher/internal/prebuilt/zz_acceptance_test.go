//go:build acceptprebuilt

// zz_acceptance_test.go —— 临时验收测试（带 acceptprebuilt 构建标签，默认不参与 go test）。
//
// 2026-10-05 业主视角实测；2026-10-07 按"更新源固定为主源、其它源删除、不再支持自动回退"改写：
//  1. "只有一个 exe 的空目录"能不能自己发现发布仓库、拉清单、下载并解包出
//     server/work/dfo-lan/bin/* 与 configs —— 这里用**真实**的 tools-server-bin.zip /
//     tools-server-configs.zip（本仓 tools\ 下那两份，sha256 与清单一致）+ 真实的
//     dfolauncher.exe --help 能力探测，全程没有替身（除了更新源指向本地 HTTP 服务）；
//  2. 源取不到时**如实报错**（点明源与原因），且不编译、不留半成品；
//  3. 真机（不打替身）：真实唯一源取一次清单，如实报告有没有 server-bin。
//
// 用法：go test ./internal/prebuilt/ -tags acceptprebuilt -count=1 -v -run TestAccept -timeout 20m
package prebuilt

import (
	"encoding/json"
	"fmt"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"dfolauncher/internal/config"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/serverbuild"
)

// realZip 读取本仓 tools\ 下的真实预编译包。
func realZip(t *testing.T, name string) []byte {
	t.Helper()
	p := filepath.Join("..", "..", "tools", name)
	data, err := os.ReadFile(p)
	if err != nil {
		// 大包不入库（.gitignore）：克隆里可能没有，跳过而不是失败。
		t.Skipf("本仓没有真实预编译包 %s（%v）：这个用例只在打包机上跑", p, err)
	}
	return data
}

// poisonGo 在 root 下摆一份"一执行就失败"的 Go 替身，并返回它的路径。
//
// 这是"没有编译调用"的行为证据：能编译的条件（Go + 模块目录）全都成立，而这次调用成功。
func poisonGo(t *testing.T, root string) string {
	t.Helper()
	goExe := filepath.Join(root, "tools", "go", "bin", "go.exe")
	if err := os.MkdirAll(filepath.Dir(goExe), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(goExe, []byte("NOT-A-PE-POISON"), 0o755); err != nil {
		t.Fatal(err)
	}
	mod := filepath.Join(root, "server", "work", "dfo-lan", "go.mod")
	if err := os.MkdirAll(filepath.Dir(mod), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(mod, []byte("module dfo\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	return goExe
}

// TestAcceptEmptyRootRealZips 是"玩家手里只有一个 exe"的实测版。
func TestAcceptEmptyRootRealZips(t *testing.T) {
	root := t.TempDir()
	stubResources(t)
	fakeExe := filepath.Join(root, "DFO-115US单机一键启动器.exe")
	if err := os.WriteFile(fakeExe, []byte("MZ fake launcher"), 0o755); err != nil {
		t.Fatal(err)
	}
	poison := poisonGo(t, root)
	if _, ok := serverbuild.Available(root); !ok {
		t.Fatal("测试前提没凑齐：毒化工具链应当让「能编译」成立")
	}

	serverBin := realZip(t, "tools-server-bin.zip")
	configs := realZip(t, "tools-server-configs.zip")
	t.Logf("真实预编译包：server-bin=%d 字节 configs=%d 字节", len(serverBin), len(configs))

	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/-/raw/master/tools/manifest.json":
			m := map[string]any{"schema": 1, "packages": []map[string]any{
				{"name": "server-bin", "url": "tools/tools-server-bin.zip", "size": len(serverBin),
					"sha256": sha256Hex(serverBin), "files": 3,
					"check": "server/work/dfo-lan/bin/wireprobe-pvf.exe", "target": "server"},
				{"name": "server-configs", "url": "tools/tools-server-configs.zip", "size": len(configs),
					"sha256": sha256Hex(configs), "files": 69,
					"check": RequiredConfigRel, "target": "server/work/dfo-lan"},
			}}
			_ = json.NewEncoder(w).Encode(m)
		case "/-/raw/master/tools/tools-server-bin.zip":
			_, _ = w.Write(serverBin)
		case "/-/raw/master/tools/tools-server-configs.zip":
			_, _ = w.Write(configs)
		default:
			http.NotFound(w, r)
		}
	}))
	defer srv.Close()

	settings := fmt.Sprintf(`{"selfupdate":{"endpoint":%q,"branch":"master"}}`, srv.URL)
	if err := os.WriteFile(config.SettingsPath(root), []byte(settings), 0o644); err != nil {
		t.Fatal(err)
	}
	// 空包根上"自动发现发布仓库地址"（无设置时的默认值）也必须成立。
	if ep, br := config.ReleaseSource(t.TempDir()); ep == "" || br == "" {
		t.Fatalf("默认发布仓库地址没发现：%q %q", ep, br)
	}

	log := logbus.New(200)
	start := time.Now()
	// 注意：这里**不**替换 defaultProbeCLI —— 用的是真的 `dfolauncher.exe --help` 能力探测。
	ready, installed, err := Ensure(root, log, Hooks{}, "验收：空包根")
	elapsed := time.Since(start)
	if err != nil {
		t.Fatalf("空包根上补齐失败（耗时 %s）：%v\n日志：\n%s", elapsed, err, logText(log))
	}
	if !ready || !installed {
		t.Fatalf("ready=%v installed=%v，应当都是 true", ready, installed)
	}
	for _, rel := range []string{
		"server/work/dfo-lan/bin/dfolauncher.exe",
		"server/work/dfo-lan/bin/wireprobe-pvf.exe",
		"server/work/dfo_probe_tools/probe.exe",
		RequiredConfigRel,
	} {
		p := filepath.Join(root, filepath.FromSlash(rel))
		st, serr := os.Stat(p)
		if serr != nil {
			t.Fatalf("解压后应当存在 %s：%v", rel, serr)
		}
		t.Logf("落地：%s (%d 字节)", rel, st.Size())
	}
	t.Logf("真实能力探测命中的编排 CLI：%s", Probe(root, nil).CLI)
	// 没有编译：毒化的 go.exe 原样还在（内容未变），而这次补齐成功了。
	if data, rerr := os.ReadFile(poison); rerr != nil || string(data) != "NOT-A-PE-POISON" {
		t.Fatalf("毒化 go.exe 被动过了（说明有编译调用）：%v %q", rerr, string(data))
	}
	// 包根两个标志都长出来了 → 启动器把 exe 放在这个目录里时，下次启动就直接拿它当包根
	// （2026-10-05 起不再向上查找、也不再用"上次记住的目录"）。
	if !isDir(filepath.Join(root, "server")) || !isDir(filepath.Join(root, "tools")) {
		t.Fatal("落地后应当同时长出 server/ 与 tools/")
	}
	if !strings.Contains(logText(log), "sha256 校验通过") {
		t.Fatalf("日志里应当有 sha256 校验通过的结论：\n%s", logText(log))
	}
	// 幂等：第二次零开销。
	ready2, installed2, err2 := Ensure(root, log, Hooks{}, "验收：第二次")
	if err2 != nil || !ready2 || installed2 {
		t.Fatalf("第二次应当零开销 no-op：ready=%v installed=%v err=%v", ready2, installed2, err2)
	}
	t.Logf("耗时：首次补齐 %s（含下载 23 MB + 真实 --help 探测）", elapsed)
}

// TestAcceptNetworkUnreachable 是"网络不可用"分支的实测版。
//
// 业主 2026-10-07 起**不再支持源自动回退**（备用源与源切换整体移除），所以这里只把唯一的源
// 指到不可达地址即可，验的是"源取不到 → 如实报错（点明源与原因）、且不编译、不留半成品"。
func TestAcceptNetworkUnreachable(t *testing.T) {
	root := t.TempDir()
	stubResources(t)
	if err := os.WriteFile(filepath.Join(root, "DFO-115US单机一键启动器.exe"), []byte("MZ"), 0o755); err != nil {
		t.Fatal(err)
	}
	poisonGo(t, root)
	settings := `{"update":{"endpoint":"http://127.0.0.1:1","branch":"main","enabled":true},` +
		`"selfupdate":{"endpoint":"http://127.0.0.1:1","branch":"master"}}`
	if err := os.WriteFile(config.SettingsPath(root), []byte(settings), 0o644); err != nil {
		t.Fatal(err)
	}
	log := logbus.New(200)
	ready, installed, err := Ensure(root, log, Hooks{}, "验收：网络不可达")
	if err == nil {
		t.Fatal("源连不上时必须报错")
	}
	if ready || installed {
		t.Fatalf("失败时 ready/installed 应为 false：ready=%v installed=%v", ready, installed)
	}
	msg := err.Error()
	// 报错必须说清是哪个源、什么原因（没有备用源可换）。
	for _, want := range []string{
		"127.0.0.1:1", "取不到", "不会在本机编译",
	} {
		if !strings.Contains(msg, want) {
			t.Fatalf("报错里应当有 %q，实际：\n%s", want, msg)
		}
	}
	// 失败时不该留下**下载**来的东西（服务端程序/编排 CLI 都没有）。
	//
	// 注意 RequiredConfigRel 不在此列：2026-10-05 起 configs/** 与网关探针文件是**内置**在
	// 启动器 exe 里的（internal/embedded），Ensure 的第一步就按需释放它们 —— 这是有意的，
	// 与"网络取包失败"无关，所以这里只断言服务端程序没落地。
	for _, rel := range []string{"server/work/dfo-lan/bin/dfolauncher.exe"} {
		if isFile(filepath.Join(root, filepath.FromSlash(rel))) {
			t.Fatalf("失败时不该留下 %s", rel)
		}
	}
	// 内置内容确实就地释放了（这正是"玩家首次启动不再必须下载 server-configs"的依据）。
	if !isFile(filepath.Join(root, filepath.FromSlash(RequiredConfigRel))) {
		t.Fatalf("网络不可达时，内置的服务端配置仍应被就地释放到 %s", RequiredConfigRel)
	}
	t.Logf("网络不可达时的报错（原样）：\n%s", msg)
	t.Logf("日志：\n%s", logText(log))
}

// TestAcceptRealReleaseEndpoint 打真实发布仓库，看"当前发布的清单"能不能支撑自动补齐。
//
// 这不是替身：走的是 config 里的缺省地址（业主 2026-10-07 定稿的唯一服务端源
// gitgud.io/fuckworld/115 @ main —— 它的 tools/manifest.json 实测 HTTP 200，含 server-bin）。
func TestAcceptRealReleaseEndpoint(t *testing.T) {
	root := t.TempDir()
	stubResources(t)
	if err := os.WriteFile(filepath.Join(root, "DFO-115US单机一键启动器.exe"), []byte("MZ"), 0o755); err != nil {
		t.Fatal(err)
	}
	poisonGo(t, root)
	ep, br := config.ReleaseSource(root)
	t.Logf("真实源（缺省值，无需任何配置）：endpoint=%s branch=%s", ep, br)

	log := logbus.New(200)
	ready, installed, err := Ensure(root, log, Hooks{}, "验收：真实发布仓库")
	t.Logf("真实结果的 ready=%v installed=%v", ready, installed)
	if err != nil {
		t.Logf("真实报错（原样）：\n%v", err)
	} else {
		t.Logf("真实补齐成功（说明发布仓库已经带上 server-bin）")
	}
	// 无论成功失败，都必须是"没有编译"的结局：毒化 go.exe 原样。
	if data, rerr := os.ReadFile(filepath.Join(root, "tools", "go", "bin", "go.exe")); rerr != nil || string(data) != "NOT-A-PE-POISON" {
		t.Fatalf("毒化 go.exe 被动过了：%v", rerr)
	}
	t.Logf("日志：\n%s", logText(log))
}
