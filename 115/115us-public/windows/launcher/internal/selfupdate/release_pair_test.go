package selfupdate

import (
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"io"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"testing"
)

// 这两个用例钉的是**发布对**：仓库根目录的 version.json 与它点名的那颗 exe。
//
// 为什么要钉：1.6.10 被同名重发过一次不同字节（64,896,512 / `54632948…` 换成
// 60,227,072 / `01087e08…`，版本串没动），而自更新是按版本串比对的 —— 清单与 exe 一旦配错，
// 取到旧字节的人永远不会被提示更新，取到新字节的人按清单校验会判"不符"。业主 2026-10-06 补的
// 这句版本号 1.7.0 也踩过同一类坑：exe 已经自报 1.7.0，清单还写着 1.6.10。
//
// 判据一律来自清单自己写的 exe_url，不硬编码文件名（根目录另有一颗入库的 launcher.exe，
// 按 glob 找"唯一 exe"会找错）。缺文件是 FAIL 而不是 Skip —— 那颗 exe 是入库产物，
// 取不到就说明这条交付本身有问题，静默跳过等于没有守门。

func repoRoot(t *testing.T) string {
	t.Helper()
	root, err := filepath.Abs(filepath.Join("..", ".."))
	if err != nil {
		t.Fatalf("绝对化仓库根失败：%v", err)
	}
	if _, err := os.Stat(filepath.Join(root, "version.json")); err != nil {
		t.Fatalf("找不到仓库根的 version.json（%s）：%v", root, err)
	}
	return root
}

func loadReleaseManifest(t *testing.T, root string) Manifest {
	t.Helper()
	raw, err := os.ReadFile(filepath.Join(root, "version.json"))
	if err != nil {
		t.Fatalf("读 version.json 失败：%v", err)
	}
	var m Manifest
	if err := json.Unmarshal(raw, &m); err != nil {
		t.Fatalf("version.json 解析失败（自更新读的正是这个结构体）：%v", err)
	}
	return m
}

// TestReleaseManifestMatchesTrackedExe 断言清单里的 size 与 sha256 就是仓库里那颗 exe。
func TestReleaseManifestMatchesTrackedExe(t *testing.T) {
	root := repoRoot(t)
	m := loadReleaseManifest(t, root)

	if strings.TrimSpace(m.ExeURL) == "" {
		t.Fatal("清单没有 exe_url")
	}
	if filepath.IsAbs(m.ExeURL) || strings.Contains(m.ExeURL, "..") {
		t.Fatalf("清单的 exe_url 不是仓库内相对路径：%q", m.ExeURL)
	}
	exe := filepath.Join(root, filepath.FromSlash(m.ExeURL))
	st, err := os.Stat(exe)
	if err != nil {
		t.Fatalf("清单点名的 exe 取不到：%v", err)
	}
	if st.Size() != m.ExeSize {
		t.Errorf("size 不符：exe 实际 %d，清单写 %d", st.Size(), m.ExeSize)
	}

	f, err := os.Open(exe)
	if err != nil {
		t.Fatalf("打开 exe 失败：%v", err)
	}
	defer f.Close()
	h := sha256.New()
	if _, err := io.Copy(h, f); err != nil {
		t.Fatalf("摘要 exe 失败：%v", err)
	}
	got := hex.EncodeToString(h.Sum(nil))
	want := strings.ToLower(strings.TrimSpace(m.ExeSHA256))
	if len(want) != 64 {
		t.Fatalf("清单的 exe_sha256 不是 64 个十六进制字符：%q", m.ExeSHA256)
	}
	if got != want {
		t.Errorf("sha256 不符：exe 实际 %s，清单写 %s", got, m.ExeSHA256)
	}
}

// TestReleaseManifestVersionMatchesAppVersion 断言清单的版本串与编译进 exe 的那个同源。
// 版本号唯一手写来源是 cmd/launcher/main.go 的 appVersion 常量（build.ps1 也从那里反读喂
// goversioninfo），清单是发布侧的另一半，两边对不上就等于玩家看不到这次更新。
func TestReleaseManifestVersionMatchesAppVersion(t *testing.T) {
	root := repoRoot(t)
	m := loadReleaseManifest(t, root)

	raw, err := os.ReadFile(filepath.Join(root, "cmd", "launcher", "main.go"))
	if err != nil {
		t.Fatalf("读 cmd/launcher/main.go 失败：%v", err)
	}
	src := strings.ReplaceAll(string(raw), "\r\n", "\n") // 检出成 CRLF 时也要能命中
	got := regexp.MustCompile(`(?m)^\s*appVersion\s*=\s*"([^"]+)"`).FindStringSubmatch(src)
	if len(got) != 2 {
		t.Fatal("在 cmd/launcher/main.go 里没找到 appVersion 常量 —— 这条守门就此失效，必须查")
	}
	if got[1] != m.Version {
		t.Errorf("版本串不一致：exe 里的 appVersion=%q，version.json 写 %q", got[1], m.Version)
	}
}
