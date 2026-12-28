package modkit

// modgen_drift_test.go —— 端到端证据：在**服务端仓当前那份提交**上重算一次，到底会改动什么。
//
// 前面 support_gen_test.go 用的是"干净形态基准"（testdata 里那份 golden）。那一条回答的是
// "生成器的空形态对不对"；本文件回答另一个问题 —— **服务端仓现在提交的那一份**（它 import 着
// 本机装过的 mod）被引擎重算以后，注释会不会被改回去？
//
// 判据是"只许丢注释之后的正文（import 列表 + RegisterMods 的调用），注释必须逐字节不变"。
// 这条一旦绿，"生成器把文档改回去"就不可能再从注释这一侧发生。
//
// 现场来自整合包（`<整合包根>/115/server/work/dfo-lan`，或启动器仓的兄弟目录 `../115`）；
// 找不到就 Skip —— 本仓的单测不该硬依赖另一个仓库在不在盘上。

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// serverRepoModuleDir 找整合包里的服务端模块目录（找到才返回，找不到返回空串）。
func serverRepoModuleDir() string {
	candidates := []string{
		`C:\Game\dof\115us\115\server\work\dfo-lan`,
		filepath.Join("..", "115", "server", "work", "dfo-lan"),
		filepath.Join("..", "..", "115", "server", "work", "dfo-lan"),
	}
	for _, c := range candidates {
		if isServerModule(c) {
			return c
		}
	}
	return ""
}

// TestCommittedLoaderOnlyLosesItsImportBody：把服务端仓当前那份加载器拷进临时模块，
// 按"本机 mods/ 现状"重算一次，然后逐字节比对：
//
//   - 注释头（干净形态的那段说明）必须**一个字节都不变**；
//   - 正文（import 块与 RegisterMods() 调用）按现场真实存在的 mod 目录重写。
func TestCommittedLoaderOnlyLosesItsImportBody(t *testing.T) {
	realModule := serverRepoModuleDir()
	if realModule == "" {
		t.Skip("整合包里没有服务端模块（另一个仓库不在盘上）：这条端到端证据跳过")
	}
	committed, err := os.ReadFile(filepath.Join(realModule, ServerModsDir, serverModsGenFile))
	if err != nil {
		t.Skipf("服务端仓那份加载器读不到（%v）：跳过", err)
	}
	// 服务端仓里那份也是 git 管的，换行按内容归一（生成物永远是 LF）。
	committedText := normalizeEOL(string(committed))
	// 判据：这份文件里 import 了 `dfolan/mods/<id>` 吗？没有（干净形态）就没有"改回去"的风险。
	if !strings.Contains(committedText, `"dfolan/mods/`) {
		t.Skip("服务端仓提交的已经是干净形态（没有 import 任何 mod）：这条用例只对『import 着 mod 的那一份』有意义")
	}

	module := t.TempDir()
	modsDir := filepath.Join(module, ServerModsDir)
	if err := os.MkdirAll(modsDir, 0o755); err != nil {
		t.Fatal(err)
	}
	genPath := filepath.Join(modsDir, serverModsGenFile)
	if err := os.WriteFile(genPath, []byte(committedText), 0o644); err != nil {
		t.Fatal(err)
	}

	// 本机装了哪些 mod：这里刻意**照搬服务端仓现场**（目录里有什么就是什么），
	// 因为要证明的正是"同一份现场，重算前后注释不变"。
	ids, err := installedServerModIDs(module)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := rewriteServerModsGen(module, ids); err != nil {
		t.Fatal(err)
	}
	got, err := os.ReadFile(genPath)
	if err != nil {
		t.Fatal(err)
	}

	// 注释头 = 干净形态里"空形态正文"之前的那一段。
	empty := renderServerModsGen(nil)
	commentHead := empty[:strings.Index(empty, serverModsGenEmptyTail)]

	// 怎么在这份"非空"结果里定位注释头？它的长度就是 commentHead 的长度 ——
	// 两种形态的注释头完全相同（TestServerModsGenNonEmptyKeepsCommittedCommentHead 钉过）。
	if len(got) < len(commentHead) {
		t.Fatalf("重算后的文件比注释头还短：\n%s", got)
	}
	if head := string(got[:len(commentHead)]); head != commentHead {
		t.Fatalf("重算把提交里那份的注释改回去了（这正是本次要修的 bug）：\n"+
			"--- 生成器要写的注释头 ---\n%s\n--- 重算后的文件开头 ---\n%s", commentHead, head)
	}
	// 反面确认：这次重算**确实**动了正文（否则"注释没变"可能只是因为整个文件都没被碰）。
	if string(got) == committedText {
		t.Fatalf("前置条件不成立：重算后与提交那份完全相同，证不了『只动正文』\n%s", got)
	}
	// 而且正文按现场真实存在的目录写（这里现场没有装任何 mod ⇒ 回到干净形态）。
	if !strings.Contains(string(got), serverModsGenEmptyTail) {
		t.Fatalf("空 mods/ 上重算应当回到干净形态的正文：\n%s", got)
	}
}

// TestCommittedReadmeIsNeverTouched：服务端仓那份 `mods/README.md`（人工维护）在引擎眼里
// 必须是"已存在 ⇒ 一个字节都不动"。这是"install 把别人新加的文档节覆盖掉"那半个 bug 的
// 端到端证据（单测层面的判据在 support_gen_test.go）。
func TestCommittedReadmeIsNeverTouched(t *testing.T) {
	realModule := serverRepoModuleDir()
	if realModule == "" {
		t.Skip("整合包里没有服务端模块：这条端到端证据跳过")
	}
	readme := filepath.Join(realModule, ServerModsDir, serverModsDocFile)
	before, err := os.ReadFile(readme)
	if err != nil {
		t.Skipf("服务端仓那份 README 读不到（%v）：跳过", err)
	}

	// 直接在**真实**模块上调用：这个函数对已存在的 README 是纯读（连目录都不建、不写盘）。
	// 之所以敢这么调：它的唯一写路径在"文件不存在"分支里，上面刚确认过文件存在。
	if err := ensureServerModsReadme(realModule); err != nil {
		t.Fatal(err)
	}
	after, err := os.ReadFile(readme)
	if err != nil {
		t.Fatalf("调用后 README 读不到了：%v", err)
	}
	if string(before) != string(after) {
		t.Fatalf("引擎改动了服务端仓的 mods/%s（这就是『把别人写的文档改回去』）：\n"+
			"--- 之前 ---\n%s\n--- 之后 ---\n%s", serverModsDocFile, before, after)
	}
}
