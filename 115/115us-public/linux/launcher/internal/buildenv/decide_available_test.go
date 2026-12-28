package buildenv

// 「编译环境能不能**物化**」这条判据的单测（业主 2026-10-05 口径：
// 「这个在点击编译的时候检查到就应该自动解压」）。
//
// 旧判据（CompileEnvPresent）只问"解压好了吗"：业主盘上 tools\go 与 tools\gopath 都不存在，
// 于是判否 → 点「更新到最新」/「编译服务端」时改去网上取预编译服务端程序，
// 而发布方随包放的 tools-go.zip / tools-gopath-mod.zip（+ 4 个分片）就躺在 tools\ 下。
//
// 新判据（CompileEnvAvailable）把"能物化"拆成两种：
//
//	① 已经解压好（= 旧判据的形态，零下载）；
//	② 还没解压，但整合包自带的 tools\manifest.json 里那几个包，盘上都有**校验一致**的文件
//	   （整包或两位补零的分片）→ buildenv.Ensure 就地解压，同样零下载。
//
// 这几条用例全程不联网（连 settings 都指向必然连不上的地址）：判据本身必须是纯本地读。

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/toolchain"
)

// writeLocalPackManifest 把一份清单写成"整合包自带的那份"（tools\manifest.json）。
func writeLocalPackManifest(t *testing.T, root string, pkgs ...toolchain.Package) {
	t.Helper()
	doc, err := json.Marshal(toolchain.Manifest{Schema: 1, Packages: pkgs})
	if err != nil {
		t.Fatal(err)
	}
	mkfile(t, toolchain.LocalManifestPath(root), string(doc))
}

// writeLocalPackFile 按清单 url 的名字把某个包的字节放进整合包（发布方随包放的那种形态）。
func writeLocalPackFile(t *testing.T, root string, p toolchain.Package, body []byte) {
	t.Helper()
	path := toolchain.LocalPackagePath(root, p)
	if path == "" {
		t.Fatalf("包 %s 的 url %q 没有可用的本地路径", p.Name, p.URL)
	}
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, body, 0o644); err != nil {
		t.Fatal(err)
	}
}

// localPackPkg 造一个"随包的包"定义：名字/url/check/target 取真实形态，size+sha256 取真值。
func localPackPkg(name, url, check, target string, body []byte, files int) toolchain.Package {
	return toolchain.Package{
		Name: name, URL: url, Size: int64(len(body)), SHA256: sha256HexForTest(body),
		Files: files, Check: check, Target: target,
	}
}

// unreachableSettings 把两个源都指向必然连不上的地址：判据要是偷偷联网，结论必然为假。
func unreachableSettings(t *testing.T, root string) {
	t.Helper()
	settings := `{"selfupdate":{"endpoint":"http://127.0.0.1:1","branch":"master","fallback_endpoint":"http://127.0.0.1:1","fallback_branch":"master"},` +
		`"update":{"endpoint":"http://127.0.0.1:1","branch":"master","fallback_endpoint":"http://127.0.0.1:1","fallback_branch":"master"}}`
	mkfile(t, filepath.Join(root, "launcher.settings.json"), settings)
}

// TestCompileEnvAvailableJudgesEveryShape 钉住判据的每一种形态。
func TestCompileEnvAvailableJudgesEveryShape(t *testing.T) {
	t.Setenv("DFO_TOOLS", "")

	goZip := testZip(t, map[string]string{"go/bin/go.exe": "stub-go"})
	modZip := testZip(t, map[string]string{"gopath/pkg/mod/example.com/x@v1.0.0/go.mod": "module example.com/x\n"})
	goPkg := localPackPkg(GoPackage, "tools/tools-go.zip", "tools/go/bin/go.exe", "tools", goZip, 1)
	modPkg := localPackPkg(GopathPackage, "tools/tools-gopath-mod.zip", "tools/gopath/pkg/mod", "tools", modZip, 1)

	cases := []struct {
		name        string
		setup       func(t *testing.T, root string)
		want        bool
		wantExtract bool // 旧判据（"已经解压好了"）的答案
	}{
		{
			name: "两件都已解压（开发者机器）",
			setup: func(t *testing.T, root string) {
				mkfile(t, GoExePath(root), "stub-go")
				if err := os.MkdirAll(ModCacheDir(root), 0o755); err != nil {
					t.Fatal(err)
				}
			},
			want: true, wantExtract: true,
		},
		{
			name:  "一个都没解压、连清单都没有（普通玩家的空包）",
			setup: func(t *testing.T, root string) {},
			want:  false, wantExtract: false,
		},
		{
			name: "有清单但包文件都在源上（普通玩家的常规形态）",
			setup: func(t *testing.T, root string) {
				writeLocalPackManifest(t, root, goPkg, modPkg)
			},
			want: false, wantExtract: false,
		},
		{
			name: "两个整包都在、且与清单一致（业主盘上的形态：什么都没解压）",
			setup: func(t *testing.T, root string) {
				writeLocalPackManifest(t, root, goPkg, modPkg)
				writeLocalPackFile(t, root, goPkg, goZip)
				writeLocalPackFile(t, root, modPkg, modZip)
			},
			want: true, wantExtract: false,
		},
		{
			name: "Go 已解压、依赖缓存只有随包的整包",
			setup: func(t *testing.T, root string) {
				mkfile(t, GoExePath(root), "stub-go")
				writeLocalPackManifest(t, root, goPkg, modPkg)
				writeLocalPackFile(t, root, modPkg, modZip)
			},
			want: true, wantExtract: false,
		},
		{
			name: "依赖缓存只有 4 个随包分片（整包不在）",
			setup: func(t *testing.T, root string) {
				mkfile(t, GoExePath(root), "stub-go")
				writeLocalPackManifest(t, root, goPkg, modPkg)
				writeLocalShards(t, root, modPkg, modZip, 4)
			},
			want: true, wantExtract: false,
		},
		{
			name: "随包的整包被改坏（长度一样、哈希不符）",
			setup: func(t *testing.T, root string) {
				writeLocalPackManifest(t, root, goPkg, modPkg)
				corrupt := append([]byte(nil), goZip...)
				corrupt[len(corrupt)/2] ^= 0xFF
				writeLocalPackFile(t, root, goPkg, corrupt)
				writeLocalPackFile(t, root, modPkg, modZip)
			},
			want: false, wantExtract: false,
		},
		{
			name: "分片不全（只放前两片）",
			setup: func(t *testing.T, root string) {
				mkfile(t, GoExePath(root), "stub-go")
				writeLocalPackManifest(t, root, goPkg, modPkg)
				writeLocalShards(t, root, modPkg, modZip, 4, 2) // 只写前 2 片
			},
			want: false, wantExtract: false,
		},
		{
			name: "清单里没有依赖缓存这个包",
			setup: func(t *testing.T, root string) {
				writeLocalPackManifest(t, root, goPkg) // 只声明 go
				writeLocalPackFile(t, root, goPkg, goZip)
			},
			want: false, wantExtract: false,
		},
	}

	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			root := t.TempDir()
			unreachableSettings(t, root) // 判据要是联网，结论必然为假
			c.setup(t, root)
			if got := CompileEnvAvailable(root); got != c.want {
				t.Fatalf("CompileEnvAvailable = %v，want %v", got, c.want)
			}
			if got := CompileEnvPresent(root); got != c.wantExtract {
				t.Errorf("CompileEnvPresent = %v，want %v（旧判据的语义不能被改松：它只表示「已解压」）", got, c.wantExtract)
			}
		})
	}

	// 空包根：一律不能编（不能因为 root=="" 就出现"零条件通过"）。
	if CompileEnvAvailable("") {
		t.Fatal("没有包根时 CompileEnvAvailable 必须是 false")
	}
}

// TestCompileEnvAvailableDoesNotNeedNetwork：判据是纯本地读 —— 源必然连不上时，
// "随包包文件校验一致"依然要判成可用（这正是"断网也编得起来"的依据）。
func TestCompileEnvAvailableDoesNotNeedNetwork(t *testing.T) {
	t.Setenv("DFO_TOOLS", "")
	root := t.TempDir()
	unreachableSettings(t, root)
	goZip := testZip(t, map[string]string{"go/bin/go.exe": "stub-go"})
	modZip := testZip(t, map[string]string{"gopath/pkg/mod/lock": "lock"})
	goPkg := localPackPkg(GoPackage, "tools/tools-go.zip", "tools/go/bin/go.exe", "tools", goZip, 1)
	modPkg := localPackPkg(GopathPackage, "tools/tools-gopath-mod.zip", "tools/gopath/pkg/mod", "tools", modZip, 1)
	writeLocalPackManifest(t, root, goPkg, modPkg)
	writeLocalPackFile(t, root, goPkg, goZip)
	writeLocalPackFile(t, root, modPkg, modZip)

	if !CompileEnvAvailable(root) {
		t.Fatal("随包的包文件校验一致时，判据不该依赖网络")
	}
	// 缺件说明（界面/日志用）仍按**已解压**的口径说：它说的是"盘上现在有什么"。
	if missing := Probe(root).MissingText(); !strings.Contains(missing, "Go 工具链") {
		t.Errorf("还没解压时缺件说明应当照实说缺 Go 工具链：%s", missing)
	}
}

// writeLocalShards 把整包切成 n 片写到整合包内（only>0 时只写前 only 片，用来造"分片不全"）。
func writeLocalShards(t *testing.T, root string, p toolchain.Package, body []byte, n int, only ...int) {
	t.Helper()
	parts := splitParts(body, n)
	limit := len(parts)
	if len(only) > 0 {
		limit = only[0]
	}
	for i := 0; i < limit && i < len(parts); i++ {
		path := toolchain.LocalPackagePath(root, p) + fmt.Sprintf(".part%02d", i+1)
		if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(path, parts[i], 0o644); err != nil {
			t.Fatal(err)
		}
	}
}
