package toolchain

// 「整合包内随包放的包文件 → 就地解压」这条路的单测（业主 2026-10-05 口径：
// 「这个在点击编译的时候检查到就应该自动解压」）。
//
// 现场形态（业主的盘）：tools\ 下躺着 tools-go.zip、tools-gopath-mod.zip（+ 4 个分片）、
// tools-server-src.zip，但一个都没解压，tools\go\bin\go.exe 与 tools\gopath\pkg\mod 都不存在。
// 改前：判据只问"解压好了吗" → 判否 → 改去网上取预编译服务端程序；即使走到取包那一步，
// 下载落点是 tools\<包名>.zip（tools/go.zip），与清单 url 的文件名（tools\tools-go.zip）不是
// 同一个路径，盘上那份包从来没被看过一眼。
//
// 这几条用例全部对着本地替身源（httptest）与**访问计数器**：本地包可用时请求数必须是 0 ——
// 这是"就地解压"与"又偷偷联网了"之间唯一的机器可验证区别。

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

	"dfolauncher/internal/logbus"
)

// writeLocalManifestForTest 把清单写成"整合包自带的那份"（tools\manifest.json）。
func writeLocalManifestForTest(t *testing.T, root string, m Manifest) {
	t.Helper()
	data, err := json.Marshal(m)
	if err != nil {
		t.Fatal(err)
	}
	writeBytesAt(t, LocalManifestPath(root), data)
}

// writeLocalFileForTest 按清单 url 的名字把一份包文件放进整合包（发布方随包放的那种形态）。
func writeLocalFileForTest(t *testing.T, root string, p Package, body []byte) {
	t.Helper()
	path := LocalPackagePath(root, p)
	if path == "" {
		t.Fatalf("包 %s 的 url %q 没有可用的本地路径", p.Name, p.URL)
	}
	writeBytesAt(t, path, body)
}

// writeBytesAt 建目录并写文件（测试专用，失败直接 Fatal）。
func writeBytesAt(t *testing.T, path string, body []byte) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, body, 0o644); err != nil {
		t.Fatal(err)
	}
}

// isDirForTest 判断路径是不是一个存在的目录。
func isDirForTest(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.IsDir()
}

// readBytes 读原始字节（与 readFile 的 string 版互补：校验"文件一个字节都没被动过"用得上）。
func readBytes(t *testing.T, p string) []byte {
	t.Helper()
	b, err := os.ReadFile(p)
	if err != nil {
		t.Fatalf("读 %s 失败：%v", p, err)
	}
	return b
}

// localSource 是一个"要什么有什么"的替身发布源：files 的键是 raw 路径（含 /-/raw/master/ 前缀），
// 返回值里的计数器统计一共被打了几次（本地这条路必须是 0）。
func localSource(t *testing.T, files map[string][]byte) (*httptest.Server, *int) {
	t.Helper()
	return serveSource(t, func(w http.ResponseWriter, r *http.Request) {
		if body, ok := files[r.URL.Path]; ok {
			_, _ = w.Write(body)
			return
		}
		http.NotFound(w, r)
	})
}

// TestEnsurePackagesExtractsLocalWholePackageWithoutAnyFetch：
// 整包就在整合包里（与清单 size+sha256 一致）、什么都没解压、发布源**只回 404** ⇒
// 就地解压成功，且一个网络请求都不发。
func TestEnsurePackagesExtractsLocalWholePackageWithoutAnyFetch(t *testing.T) {
	root := t.TempDir()
	goZip := buildZipBytes(t, map[string]string{"go/bin/go.exe": "stub-go", "go/VERSION": "go1.26.0"})
	modZip := gopathModZip(t)
	goPkg := Package{Name: "go", URL: "tools/tools-go.zip", Size: int64(len(goZip)), SHA256: sha256Hex(goZip),
		Files: 2, Check: "tools/go/bin/go.exe", Target: "tools"}
	modPkg := shardPkg(modZip) // Name=gopath-mod、url=tools/tools-gopath-mod.zip、check=tools/gopath/pkg/mod
	writeLocalManifestForTest(t, root, Manifest{Schema: 1, Packages: []Package{goPkg, modPkg}})
	writeLocalFileForTest(t, root, goPkg, goZip)
	writeLocalFileForTest(t, root, modPkg, modZip)

	// 替身源对所有路径 404（模拟"源不可达/源上没有整包"），同时统计请求数。
	srv, hits := serveSource(t, func(w http.ResponseWriter, r *http.Request) { http.NotFound(w, r) })
	writeSources(t, root, srv.URL)

	log := logbus.New(200)
	out, err := EnsurePackagesForce(context.Background(), root, []string{"go", "gopath-mod"}, log, nil)
	if err != nil {
		t.Fatalf("随包的整包可用时就地解压必须成功：%v\n日志：\n%s", err, logText(log))
	}
	if !out.Installed {
		t.Fatal("应当真的解压过东西（Installed=true）")
	}
	if *hits != 0 {
		t.Fatalf("本地包可用时**一个网络请求都不该发**（连清单都不该拉），实际 %d 次", *hits)
	}
	if out.Source.Label != LocalSource.Label {
		t.Fatalf("结果里应当标明这一轮由整合包内的文件提供：%+v", out.Source)
	}
	// 解压到位：清单里两个包的 check 都成立（buildenv 的 HaveGo / HaveModCache 看的就是它们）。
	if got := readFile(t, filepath.Join(root, "tools", "go", "bin", "go.exe")); got != "stub-go" {
		t.Fatalf("go 包解压内容不符：%q", got)
	}
	if got := readFile(t, filepath.Join(root, "tools", "gopath", "pkg", "mod", "example.com", "x@v1.0.0", "go.mod")); !strings.Contains(got, "example.com/x") {
		t.Fatalf("依赖缓存解压内容不符：%q", got)
	}
	// 随包放的那两份文件绝不能被删/被改：它们是发布方的资产，也是下一轮"零下载"的依据。
	if got := readBytes(t, LocalPackagePath(root, goPkg)); sha256Hex(got) != goPkg.SHA256 {
		t.Error("随包的整包被改动了（它必须原样保留）")
	}
	if got := readBytes(t, LocalPackagePath(root, modPkg)); sha256Hex(got) != modPkg.SHA256 {
		t.Error("随包的依赖缓存被改动了")
	}
	text := logText(log)
	for _, want := range []string{"就地解压", "零下载", "tools/tools-go.zip"} {
		if !strings.Contains(text, want) {
			t.Errorf("日志里应当有 %q：\n%s", want, text)
		}
	}
}

// TestEnsurePackagesAssemblesLocalShardsWithoutAnyFetch：
// 依赖缓存只有 4 个**本地分片**（整包不在，发布源上也只回 404）⇒ 就地拼装、按清单校验、解压，
// 零请求；拼装产物是一次性中间物（用完即收），分片本身原样保留。
func TestEnsurePackagesAssemblesLocalShardsWithoutAnyFetch(t *testing.T) {
	root := t.TempDir()
	modZip := gopathModZip(t)
	modPkg := shardPkg(modZip)
	writeLocalManifestForTest(t, root, Manifest{Schema: 1, Packages: []Package{modPkg}})
	parts := splitBlob(modZip, 4)
	local := LocalPackagePath(root, modPkg)
	for i, part := range parts {
		writeBytesAt(t, local+partName(i+1), part)
	}

	srv, hits := serveSource(t, func(w http.ResponseWriter, r *http.Request) { http.NotFound(w, r) })
	writeSources(t, root, srv.URL)

	log := logbus.New(200)
	out, err := EnsurePackagesForce(context.Background(), root, []string{modPkg.Name}, log, nil)
	if err != nil {
		t.Fatalf("只有本地分片时也该装成功：%v\n日志：\n%s", err, logText(log))
	}
	if !out.Installed {
		t.Fatal("应当真的拼装并解压过东西")
	}
	if *hits != 0 {
		t.Fatalf("本地分片可用时一个请求都不该发，实际 %d 次", *hits)
	}
	if !isDirForTest(filepath.Join(root, "tools", "gopath", "pkg", "mod")) {
		t.Fatal("拼装解压后应当有 tools/gopath/pkg/mod")
	}
	if got := readFile(t, filepath.Join(root, "tools", "gopath", "pkg", "mod", "example.com", "x@v1.0.0", "go.mod")); !strings.Contains(got, "example.com/x") {
		t.Fatalf("解压内容不符：%q", got)
	}
	// 拼装产物（下载落点那一份）是一次性中间物：与网络取回的那份同等对待，用完即收。
	if isFileForTest(filepath.Join(root, "tools", modPkg.Name+".zip")) {
		t.Error("就地拼装产物应当在解压后被收掉（它只是一次性中间物）")
	}
	// 分片是发布方随包放的，一个都不许删。
	for i := range parts {
		if !isFileForTest(local + partName(i+1)) {
			t.Errorf("随包的分片 %s 不该被删", partName(i+1))
		}
	}
	text := logText(log)
	for _, want := range []string{"就地拼装", "4 个分片", "零下载"} {
		if !strings.Contains(text, want) {
			t.Errorf("日志里应当有 %q：\n%s", want, text)
		}
	}
}

// TestEnsurePackagesRejectsCorruptLocalFileAndReportsExpectedActual：
// 盘上那份包**校验不符**时绝不能被静默拿去解压 ——
//
//	① 源可用 → 报出期望/实际，按既有策略改从源上取回（落地的是源上那份完整包）；
//	② 源不可达 → 明确失败，日志里照样有期望/实际，且什么都没解压。
func TestEnsurePackagesRejectsCorruptLocalFileAndReportsExpectedActual(t *testing.T) {
	goZip := buildZipBytes(t, map[string]string{"go/bin/go.exe": "REAL-GO"})
	goPkg := Package{Name: "go", URL: "tools/tools-go.zip", Size: int64(len(goZip)), SHA256: sha256Hex(goZip),
		Files: 1, Check: "tools/go/bin/go.exe", Target: "tools"}
	// 长度一样、内容翻一位：大小这关过得去，必须由 sha256 拦下。
	corrupt := append([]byte(nil), goZip...)
	corrupt[len(corrupt)/2] ^= 0xFF
	corruptSHA := sha256Hex(corrupt)
	if corruptSHA == goPkg.SHA256 {
		t.Fatal("测试自身有问题：翻一位后的哈希不该与清单相同")
	}

	t.Run("源可用时改从源上取回", func(t *testing.T) {
		root := t.TempDir()
		writeLocalManifestForTest(t, root, Manifest{Schema: 1, Packages: []Package{goPkg}})
		writeLocalFileForTest(t, root, goPkg, corrupt)
		doc, err := json.Marshal(Manifest{Schema: 1, Packages: []Package{goPkg}})
		if err != nil {
			t.Fatal(err)
		}
		srv, hits := localSource(t, map[string][]byte{
			"/-/raw/master/tools/manifest.json": doc,
			"/-/raw/master/tools/tools-go.zip":  goZip,
		})
		writeSources(t, root, srv.URL)

		log := logbus.New(200)
		out, err := EnsurePackagesForce(context.Background(), root, []string{"go"}, log, nil)
		if err != nil {
			t.Fatalf("本地校验不符时应当按既有策略从源上取回：%v\n日志：\n%s", err, logText(log))
		}
		if !out.Installed {
			t.Fatal("应当真的下载并解压过东西")
		}
		if *hits < 2 {
			t.Fatalf("本地那份不可用时应当走网络（清单 + 整包），实际请求 %d 次", *hits)
		}
		// 落地内容必须来自源上那份完整包 —— 坏的那份绝不能被解压。
		if got := readFile(t, filepath.Join(root, "tools", "go", "bin", "go.exe")); got != "REAL-GO" {
			t.Fatalf("解压内容应当来自源上的完整包，实际 %q", got)
		}
		text := logText(log)
		for _, want := range []string{
			"校验不过，不采用", goPkg.SHA256, corruptSHA,
			fmt.Sprintf("期望 size=%d", len(goZip)), fmt.Sprintf("实际 size=%d", len(corrupt)),
			"改按既有策略从发布源取回",
		} {
			if !strings.Contains(text, want) {
				t.Errorf("日志里应当有 %q（期望/实际必须说清）：\n%s", want, text)
			}
		}
		// 坏的那份原样保留：不删（它是排查证据），也不许被"修好"。
		if got := readBytes(t, LocalPackagePath(root, goPkg)); sha256Hex(got) != corruptSHA {
			t.Error("校验不符的本地文件必须原样保留（不删不改）")
		}
	})

	t.Run("源不可达时明确失败", func(t *testing.T) {
		root := t.TempDir()
		writeLocalManifestForTest(t, root, Manifest{Schema: 1, Packages: []Package{goPkg}})
		writeLocalFileForTest(t, root, goPkg, corrupt)
		// 主源与备用源同址（127.0.0.1:1 必然连不上）→ 没有可用源。
		writeSources(t, root, "http://127.0.0.1:1")

		log := logbus.New(200)
		_, err := EnsurePackagesForce(context.Background(), root, []string{"go"}, log, nil)
		if err == nil {
			t.Fatal("本地校验不符且源不可达时必须报错（绝不拿坏文件解压）")
		}
		text := logText(log)
		for _, want := range []string{"校验不过，不采用", goPkg.SHA256, corruptSHA} {
			if !strings.Contains(text, want) {
				t.Errorf("日志里应当有 %q：\n%s", want, text)
			}
		}
		if isFileForTest(filepath.Join(root, "tools", "go", "bin", "go.exe")) {
			t.Error("校验不符时不该解压出任何东西")
		}
	})
}

// TestEnsurePackagesWithoutLocalFilesStillDownloads：
// 本地这条路用不上时行为与改前**一字不差**：
//
//	① 连本地清单都没有（"只有一个 exe"的玩家）→ 拉清单、下载、解压，日志里不出现"就地解压"；
//	② 整合包自带清单、但包文件都在源上（普通玩家的常规形态）→ 同样下载，且不多说废话；
//	③ 玩家路径点的 server-bin（**非**编译路径）→ 照样从源上取回预编译程序，一个字节都不编译。
func TestEnsurePackagesWithoutLocalFilesStillDownloads(t *testing.T) {
	bin := buildZipBytes(t, map[string]string{
		"work/dfo-lan/bin/wireprobe-pvf.exe": "MZ-server",
		"work/dfo-lan/bin/dfolauncher.exe":   "MZ-cli",
	})
	binPkg := Package{Name: "server-bin", URL: "tools/tools-server-bin.zip", Size: int64(len(bin)),
		SHA256: sha256Hex(bin), Files: 2, Check: "server/work/dfo-lan/bin/wireprobe-pvf.exe", Target: "server"}
	binDoc, err := json.Marshal(Manifest{Schema: 1, Packages: []Package{binPkg}})
	if err != nil {
		t.Fatal(err)
	}

	t.Run("没有本地清单", func(t *testing.T) {
		root := t.TempDir()
		srv, hits := localSource(t, map[string][]byte{
			"/-/raw/master/tools/manifest.json":        binDoc,
			"/-/raw/master/tools/tools-server-bin.zip": bin,
		})
		writeSources(t, root, srv.URL)

		log := logbus.New(200)
		out, err := EnsurePackages(context.Background(), root, []string{"server-bin"}, log, nil)
		if err != nil {
			t.Fatalf("没有本地文件时应当按发布源取回：%v\n日志：\n%s", err, logText(log))
		}
		if !out.Installed || *hits < 2 {
			t.Fatalf("应当真的下载（清单 + 包），实际 installed=%v hits=%d", out.Installed, *hits)
		}
		if got := readFile(t, filepath.Join(root, "server", "work", "dfo-lan", "bin", "wireprobe-pvf.exe")); got != "MZ-server" {
			t.Fatalf("预编译程序落地内容不符：%q", got)
		}
		if strings.Contains(logText(log), "就地解压") {
			t.Errorf("没有本地文件时不该说「就地解压」：\n%s", logText(log))
		}
	})

	t.Run("有本地清单但包文件都在源上", func(t *testing.T) {
		root := t.TempDir()
		writeLocalManifestForTest(t, root, Manifest{Schema: 1, Packages: []Package{binPkg}})
		srv, hits := localSource(t, map[string][]byte{
			"/-/raw/master/tools/manifest.json":        binDoc,
			"/-/raw/master/tools/tools-server-bin.zip": bin,
		})
		writeSources(t, root, srv.URL)

		log := logbus.New(200)
		out, err := EnsurePackages(context.Background(), root, []string{"server-bin"}, log, nil)
		if err != nil {
			t.Fatalf("包文件都在源上时应当照常下载：%v\n日志：\n%s", err, logText(log))
		}
		if !out.Installed || *hits < 2 {
			t.Fatalf("应当真的下载，实际 installed=%v hits=%d", out.Installed, *hits)
		}
		text := logText(log)
		if strings.Contains(text, "就地解压") || strings.Contains(text, "不符") {
			t.Errorf("包文件都在源上时不该出现本地那条路的说法：\n%s", text)
		}
		// 玩家路径（非编译）：取回的是**预编译程序**，一个字节都没编译。
		if got := readFile(t, filepath.Join(root, "server", "work", "dfo-lan", "bin", "dfolauncher.exe")); got != "MZ-cli" {
			t.Fatalf("编排 CLI 落地内容不符：%q", got)
		}
	})
}

// TestEnsurePackagesAlreadyExtractedNoReExtractNoDownload：
// 已经解压好了 ⇒ 不重解压、不下载（与改前一致），**盘上已有的字节一个都不动**。
func TestEnsurePackagesAlreadyExtractedNoReExtractNoDownload(t *testing.T) {
	goZip := buildZipBytes(t, map[string]string{"go/bin/go.exe": "FROM-LOCAL-ZIP"})
	modZip := gopathModZip(t)
	goPkg := Package{Name: "go", URL: "tools/tools-go.zip", Size: int64(len(goZip)), SHA256: sha256Hex(goZip),
		Files: 1, Check: "tools/go/bin/go.exe", Target: "tools"}
	modPkg := shardPkg(modZip)
	doc, err := json.Marshal(Manifest{Schema: 1, Packages: []Package{goPkg, modPkg}})
	if err != nil {
		t.Fatal(err)
	}

	t.Run("有随包包文件也照样不动", func(t *testing.T) {
		root := t.TempDir()
		// 已经解压好的形态：go.exe 的内容与随包 zip 里的那份**不同**（证明没被重新解压覆盖）。
		writeBytesAt(t, filepath.Join(root, "tools", "go", "bin", "go.exe"), []byte("ALREADY-EXTRACTED"))
		if err := os.MkdirAll(filepath.Join(root, "tools", "gopath", "pkg", "mod"), 0o755); err != nil {
			t.Fatal(err)
		}
		writeLocalManifestForTest(t, root, Manifest{Schema: 1, Packages: []Package{goPkg, modPkg}})
		writeLocalFileForTest(t, root, goPkg, goZip)
		writeLocalFileForTest(t, root, modPkg, modZip)
		srv, hits := serveSource(t, func(w http.ResponseWriter, r *http.Request) { http.NotFound(w, r) })
		writeSources(t, root, srv.URL)

		log := logbus.New(120)
		out, err := EnsurePackages(context.Background(), root, []string{"go", "gopath-mod"}, log, nil)
		if err != nil {
			t.Fatalf("已解压时不该报错：%v", err)
		}
		if out.Installed {
			t.Error("已解压时不该再解压一遍（Installed 必须为 false）")
		}
		if *hits != 0 {
			t.Fatalf("已解压时一个请求都不该发，实际 %d 次", *hits)
		}
		if got := readFile(t, filepath.Join(root, "tools", "go", "bin", "go.exe")); got != "ALREADY-EXTRACTED" {
			t.Fatalf("盘上已有的 go.exe 被覆盖了：%q", got)
		}
	})

	t.Run("没有本地清单时只拉一次清单", func(t *testing.T) {
		root := t.TempDir()
		writeBytesAt(t, filepath.Join(root, "tools", "go", "bin", "go.exe"), []byte("ALREADY-EXTRACTED"))
		if err := os.MkdirAll(filepath.Join(root, "tools", "gopath", "pkg", "mod"), 0o755); err != nil {
			t.Fatal(err)
		}
		srv, hits := localSource(t, map[string][]byte{"/-/raw/master/tools/manifest.json": doc})
		writeSources(t, root, srv.URL)

		out, err := EnsurePackages(context.Background(), root, []string{"go", "gopath-mod"}, logbus.New(50), nil)
		if err != nil {
			t.Fatalf("已解压时不该报错：%v", err)
		}
		if out.Installed {
			t.Error("已解压时不该再解压一遍")
		}
		if *hits != 1 {
			t.Fatalf("已解压时只该拉一次清单（确认版本/来源），实际 %d 次", *hits)
		}
	})
}

// TestRefreshPackagesToPrefersPublishedManifestNotLocalOne：「取发布版本真值」这条路
// （internal/resources 的受管资源校验）**不许**拿整合包自带的清单当权威 ——
// 它的返回值就是"发布方这轮有没有更新"的判据，拿本地清单当权威会让新版永远看不出来。
//
// 但单个包仍然优先用盘上那份**与（发布）清单一致**的文件 ⇒ "本地有、且就是发布版本"时零下载。
func TestRefreshPackagesToPrefersPublishedManifestNotLocalOne(t *testing.T) {
	binZip := func(body string) []byte {
		return buildZipBytes(t, map[string]string{
			"work/dfo-lan/bin/wireprobe-pvf.exe": body,
			"work/dfo-lan/bin/dfolauncher.exe":   body,
		})
	}
	localZip := binZip("LOCAL-OLD")
	remoteZip := binZip("REMOTE-NEW")
	localPkg := Package{Name: "server-bin", URL: "tools/tools-server-bin.zip", Size: int64(len(localZip)),
		SHA256: sha256Hex(localZip), Files: 2,
		Check: "server/work/dfo-lan/bin/wireprobe-pvf.exe", Target: "server"}
	remotePkg := localPkg
	remotePkg.Size, remotePkg.SHA256 = int64(len(remoteZip)), sha256Hex(remoteZip)
	remoteDoc, err := json.Marshal(Manifest{Schema: 1, Packages: []Package{remotePkg}})
	if err != nil {
		t.Fatal(err)
	}

	t.Run("本地那份与发布清单不符时如实报出并取源上的", func(t *testing.T) {
		root := t.TempDir()
		writeLocalManifestForTest(t, root, Manifest{Schema: 1, Packages: []Package{localPkg}})
		writeLocalFileForTest(t, root, localPkg, localZip)
		srv, hits := localSource(t, map[string][]byte{
			"/-/raw/master/tools/manifest.json":        remoteDoc,
			"/-/raw/master/tools/tools-server-bin.zip": remoteZip,
		})
		writeSources(t, root, srv.URL)
		dest := filepath.Join(t.TempDir(), "authoritative")

		log := logbus.New(200)
		out, pkgs, err := RefreshPackagesTo(context.Background(), root, dest, []string{"server-bin"}, log, nil)
		if err != nil {
			t.Fatalf("取发布版本真值不该失败：%v\n日志：\n%s", err, logText(log))
		}
		if !out.Installed {
			t.Fatal("应当真的从源上取过一次")
		}
		if len(pkgs) != 1 || !strings.EqualFold(pkgs[0].SHA256, remotePkg.SHA256) {
			t.Fatalf("返回的包元数据必须来自**发布清单**（这才是「真值」）：%+v", pkgs)
		}
		if *hits < 2 {
			t.Fatalf("本地那份与发布清单不符时应当走网络（清单 + 包），实际 %d 次", *hits)
		}
		if got := readFile(t, filepath.Join(dest, "server", "work", "dfo-lan", "bin", "wireprobe-pvf.exe")); got != "REMOTE-NEW" {
			t.Fatalf("落地到临时目录的应当是发布源那份字节，实际 %q", got)
		}
		if text := logText(log); !strings.Contains(text, "校验不过") || !strings.Contains(text, remotePkg.SHA256) {
			t.Errorf("本地那份与发布清单不符时必须说清期望/实际：\n%s", text)
		}
	})

	t.Run("本地那份就是发布版本时只拉一次清单、零下载", func(t *testing.T) {
		root := t.TempDir()
		// 本地那份与**发布清单**一致（本地清单也一致）：包文件不该再下。
		writeLocalManifestForTest(t, root, Manifest{Schema: 1, Packages: []Package{remotePkg}})
		writeLocalFileForTest(t, root, remotePkg, remoteZip)
		srv, hits := localSource(t, map[string][]byte{
			"/-/raw/master/tools/manifest.json":        remoteDoc,
			"/-/raw/master/tools/tools-server-bin.zip": remoteZip,
		})
		writeSources(t, root, srv.URL)
		dest := filepath.Join(t.TempDir(), "authoritative")

		log := logbus.New(200)
		out, pkgs, err := RefreshPackagesTo(context.Background(), root, dest, []string{"server-bin"}, log, nil)
		if err != nil {
			t.Fatalf("不该失败：%v\n日志：\n%s", err, logText(log))
		}
		if !out.Installed {
			t.Fatal("应当解压过（用盘上那份）")
		}
		if *hits != 1 {
			t.Fatalf("本地那份就是发布版本时只该拉一次清单，实际 %d 次", *hits)
		}
		if len(pkgs) != 1 || !strings.EqualFold(pkgs[0].SHA256, remotePkg.SHA256) {
			t.Fatalf("包元数据必须来自发布清单：%+v", pkgs)
		}
		if got := readFile(t, filepath.Join(dest, "server", "work", "dfo-lan", "bin", "wireprobe-pvf.exe")); got != "REMOTE-NEW" {
			t.Fatalf("落地内容不符：%q", got)
		}
		if text := logText(log); !strings.Contains(text, "使用整合包内自带的") {
			t.Errorf("日志里应当写明这次用的是整合包内那份：\n%s", text)
		}
	})
}

// TestLocalPackageAvailableAndAvailableNames 钉住"能不能只用本地文件满足"这条判据的每一种形态。
func TestLocalPackageAvailableAndAvailableNames(t *testing.T) {
	root := t.TempDir()
	zip := buildZipBytes(t, map[string]string{"go/bin/go.exe": "stub-go"})
	pkg := Package{Name: "go", URL: "tools/tools-go.zip", Size: int64(len(zip)), SHA256: sha256Hex(zip), Files: 1}
	m := &Manifest{Schema: 1, Packages: []Package{pkg}}

	// ① 盘上什么都没有。
	if LocalPackageAvailable(root, pkg) {
		t.Error("文件不在盘上时不该算可用")
	}
	if got := LocalAvailableNames(root, m, []string{"go", "gopath-mod"}); len(got) != 2 {
		t.Errorf("两个包都不该算可用，实际还缺 %v", got)
	}

	// ② 整包在、且与清单一致。
	writeLocalFileForTest(t, root, pkg, zip)
	if !LocalPackageAvailable(root, pkg) {
		t.Fatal("整包在且一致时应当算可用")
	}
	if got := LocalAvailableNames(root, m, []string{"go"}); len(got) != 0 {
		t.Errorf("整包可用时不该报缺失，实际 %v", got)
	}
	if got := LocalAvailableNames(root, m, []string{"gopath-mod"}); len(got) != 1 || got[0] != "gopath-mod" {
		t.Errorf("清单里没有的包应当算缺失，实际 %v", got)
	}

	// ③ 整包翻一位（长度不变）→ 必须判否（否则"同名但内容不对"会被拿去解压）。
	corrupt := append([]byte(nil), zip...)
	corrupt[0] ^= 0xFF
	writeLocalFileForTest(t, root, pkg, corrupt)
	if LocalPackageAvailable(root, pkg) {
		t.Error("哈希不符时不该算可用")
	}

	// ④ 只有分片（整包不在）→ 按名称顺序拼起来一致就算可用。
	if err := os.Remove(LocalPackagePath(root, pkg)); err != nil {
		t.Fatal(err)
	}
	parts := splitBlob(zip, 3)
	for i, part := range parts {
		writeBytesAt(t, LocalPackagePath(root, pkg)+partName(i+1), part)
	}
	if !LocalPackageAvailable(root, pkg) {
		t.Fatal("分片按清单口径拼得出来时应当算可用")
	}

	// ⑤ 分片不全（去掉最后一片）→ 判否。
	if err := os.Remove(LocalPackagePath(root, pkg) + partName(len(parts))); err != nil {
		t.Fatal(err)
	}
	if LocalPackageAvailable(root, pkg) {
		t.Error("分片不全时不该算可用")
	}

	// ⑥ 分片够片数、但其中一片被改一位 → 判否（必须由 sha256 拦下）。
	bad := append([]byte(nil), parts[1]...)
	bad[0] ^= 0xFF
	writeBytesAt(t, LocalPackagePath(root, pkg)+partName(2), bad)
	if LocalPackageAvailable(root, pkg) {
		t.Error("分片内容被改一位时必须判否")
	}

	// ⑦ 清单没给 size 时无法校验分片：宁可不认（走网络），也不拿一堆字节拼起来就用。
	noSize := Package{Name: "go", URL: "tools/tools-go.zip", SHA256: sha256Hex(zip)}
	if LocalPackageAvailable(root, noSize) {
		t.Error("清单没给 size 时分片不该被认作可用")
	}
}

// TestLocalPackagePathRejectsEscapingURL：本地文件路径只能落在包根内 —— 清单是外部输入，
// 绝不能被它带出包根（越界读毫无必要）。
func TestLocalPackagePathRejectsEscapingURL(t *testing.T) {
	root := t.TempDir()
	for _, bad := range []string{"", "   ", "/abs/tools-go.zip", "C:/x/tools-go.zip", "../outside.zip", "tools/../../outside.zip"} {
		if got := LocalPackagePath(root, Package{URL: bad}); got != "" {
			t.Errorf("url %q 不该解析出本地路径，得到 %q", bad, got)
		}
	}
	got := LocalPackagePath(root, Package{URL: "tools/tools-go.zip"})
	if want := filepath.Join(root, "tools", "tools-go.zip"); got != want {
		t.Fatalf("本地路径 = %q，期望 %q", got, want)
	}
}

// TestLoadLocalManifest：整合包自带清单的三种坏形态都要能识别（否则"本地够不够用"会判错）。
func TestLoadLocalManifest(t *testing.T) {
	root := t.TempDir()
	if _, err := LoadLocalManifest(root); err == nil {
		t.Error("没有清单时应当报错")
	}
	writeBytesAt(t, LocalManifestPath(root), []byte("{不是 JSON"))
	if _, err := LoadLocalManifest(root); err == nil {
		t.Error("清单格式错误时应当报错")
	}
	writeBytesAt(t, LocalManifestPath(root), []byte(`{"schema":1,"packages":[]}`))
	if _, err := LoadLocalManifest(root); err == nil {
		t.Error("空清单应当报错（它多半是写坏的占位文件）")
	}
	if _, err := LoadLocalManifest(""); err == nil {
		t.Error("没有包根时应当报错")
	}
	writeLocalManifestForTest(t, root, Manifest{Schema: 1, Packages: []Package{{Name: "go", URL: "tools/tools-go.zip"}}})
	m, err := LoadLocalManifest(root)
	if err != nil || len(m.Packages) != 1 || m.Packages[0].Name != "go" {
		t.Fatalf("正常清单应当读得出来：%+v %v", m, err)
	}
}
