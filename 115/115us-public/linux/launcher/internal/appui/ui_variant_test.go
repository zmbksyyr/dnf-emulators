package appui

// ui_variant_test.go —— 「两套界面并存 + 设置页来回切」的守门（第四十四批）。
//
// 业主口径：本地这套叫简洁版（默认档），上游那套叫直观版，两棵树都进同一颗 exe，
// 设置页那一行「界面」切过去也切得回来。这一批最容易走回去的四件事，逐条钉住：
//
//	① 默认档被改掉 —— 已装机器的界面骨架不该因为一次升级被换成另一版；
//	② 只有一棵树带切换入口 —— 切过去就出不来，只能靠手改设置文件；
//	③ 直观版那棵树没进内嵌 / 没被释放到盘上 —— 切换那一下只会报「界面资源还没就绪」；
//	④ 入口路径拼错 —— 页面直接白屏（file:// 下没有服务器错误页可看）。
//
// 另外钉一条账号入口（同批把简洁版的账号选择做进直观版）：两棵树都要有可点的下拉，
// 且页面里不许再写死某个账号名 —— 写死的那一处永远显示旧名字。

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// ①：入口路径按档位分叉，未知值一律回落简洁版那一棵。
func TestEntryRelFallsBackToSimpleTree(t *testing.T) {
	if got := entryRel(UiVariantSimple); got != "index.html" {
		t.Errorf("简洁版入口应为 ui 根的那一页，实际 %q", got)
	}
	if got := entryRel(UiVariantIntuitive); got != intuitiveDir+"/index.html" {
		t.Errorf("直观版入口应落在子目录那一棵，实际 %q", got)
	}
	for _, bad := range []string{"", "  ", "简洁版", "Simple", "intuitive ", "postgres"} {
		if got := entryRel(bad); got != "index.html" {
			t.Errorf("未知档位 %q 应回落简洁版入口，实际 %q", bad, got)
		}
	}
}

// ①：内置动态背景只释放一份，直观版那一页住在子目录里，相对路径必须往上退一层。
func TestLiveBGRelPerVariant(t *testing.T) {
	const rel = "assets/live-bg.webm"
	if got := liveBGRelFor(UiVariantSimple, rel); got != rel {
		t.Errorf("简洁版的背景相对路径必须与升级前逐字节相同（这一档的入口页还在原位），实际 %q", got)
	}
	if got := liveBGRelFor(UiVariantIntuitive, rel); got != "../"+rel {
		t.Errorf("直观版的入口页在子目录里，背景路径要往上退一层，否则播不出来，实际 %q", got)
	}
	// 没释放成功时（素材缺失 / 写盘失败）返回空串：界面据此不挂背景，不能拼出一个 "../" 的假路径。
	if got := liveBGRelFor(UiVariantIntuitive, ""); got != "" {
		t.Errorf("背景未释放时应返回空串，实际 %q", got)
	}
}

// ③：两棵树的文本资源都必须真的在内嵌 FS 里（少一个文件就是那棵树缺一块，
// 页面照常打开、缺的那块静默不显示）。
func TestBothUiTreesAreEmbedded(t *testing.T) {
	if len(uiTrees) < 2 {
		t.Fatalf("界面树清单只剩 %d 棵：并存结构被拆了？", len(uiTrees))
	}
	for _, tree := range uiTrees {
		for _, f := range uiTreeFiles(tree.dir) {
			data, err := uiFS.ReadFile(f)
			if err != nil {
				t.Errorf("%s 没进内嵌：%v", f, err)
				continue
			}
			if len(data) == 0 {
				t.Errorf("%s 内嵌内容是空的", f)
			}
		}
	}
}

// ③④：释放出来的两棵树都要能被各自的入口页 stat 到（extractUI 走的是递归 walk，
// 子目录那棵一旦被漏掉，切换那一下拿到的就是一个不存在的 file:// 地址）。
func TestExtractUIWritesBothTrees(t *testing.T) {
	dir, err := extractUI(t.TempDir())
	if err != nil {
		t.Fatalf("释放界面资源失败：%v", err)
	}
	for _, tree := range uiTrees {
		entry := filepath.Join(dir, entryRel(tree.variant))
		if _, err := os.Stat(entry); err != nil {
			t.Errorf("档位 %s 的入口页没被释放出来（%s）：%v", tree.variant, entry, err)
		}
	}
	// 背景素材只放一份，位置由简洁版那一侧决定（见 liveBGRelFor 的口径）。
	if _, err := os.Stat(filepath.Join(dir, "assets")); err != nil {
		t.Errorf("assets 目录没建出来：%v", err)
	}
}

// ②：两棵树的顶栏都必须自带「界面」那两颗（第四十五批把入口从设置页搬进顶栏），
// 而且切过去用的是同一条后端 RPC。
//
// 只钉"有没有"，不钉文案与图标形状：那些会被业主逐轮改，而"另一棵树切不回来"是结构缺陷。
// 钉三件事：两颗都在（缺一颗就是只能切过去切不回来）、点当前这一颗要重载本页（顶栏是常驻的，
// 没有"重载本档"这条路时玩家会以为点亮状态是坏的）、档位显示读的是后端而不是界面自己的记忆。
func TestBothTreesOfferTheUiSwitch(t *testing.T) {
	for _, tree := range uiTrees {
		html := readUI(t, tree.dir+"/index.html")
		for _, id := range []string{`id="btnUiSimple"`, `id="btnUiIntuitive"`} {
			if !strings.Contains(html, id) {
				t.Errorf("%s 的顶栏里没有 %s：这一档切过来就切不回去", tree.dir, id)
			}
		}
		js := readUI(t, tree.dir+"/app.js")
		if !strings.Contains(js, "'config.setUiVariant'") {
			t.Errorf("%s 没有走后端那条切档 RPC：档位写不进设置文件，下次启动还是旧版", tree.dir)
		}
		// 导航必须由页面自己做（Go 在 RPC 回调里发导航是互相等的形状，见 app.go SwitchUIVariant）。
		if !strings.Contains(js, "location.href = r.url") {
			t.Errorf("%s 切档后没有按后端给的地址跳过去：写盘成功但界面不变", tree.dir)
		}
		if !strings.Contains(js, "uiVariant = c.uiVariant") {
			t.Errorf("%s 的 config.get 刷新没读档位：顶栏亮着的会是界面自己的旧记忆", tree.dir)
		}
		// 点已经亮着的那一颗 = 重新加载本页（业主口径：直观版自己重加载自己）。
		if !strings.Contains(js, "variant === uiVariant") || !strings.Contains(js, "location.reload()") {
			t.Errorf("%s 点当前档位那颗没有重载本页：顶栏看着像坏了", tree.dir)
		}
	}
}

// 账号入口（同批）：两棵树都要有可点的下拉与那条共用的 RPC，且页面里不许再写死账号名。
func TestBothTreesOfferTheAccountEntry(t *testing.T) {
	for _, tree := range uiTrees {
		html := readUI(t, tree.dir+"/index.html")
		if !strings.Contains(html, `id="selAccount"`) {
			t.Errorf("%s 的界面里没有账号下拉：这一版选不了登录账号", tree.dir)
		}
		if strings.Contains(html, ">probe<") {
			t.Errorf("%s 的页面里还写死着一个账号名：选了别的账号之后那一处永远显示旧名字", tree.dir)
		}
		js := readUI(t, tree.dir+"/app.js")
		for _, want := range []string{"'config.setAccount'", "ACCOUNT_NEW", "renderAccount()"} {
			if !strings.Contains(js, want) {
				t.Errorf("%s 缺少 %s：账号选择与新建做不全", tree.dir, want)
			}
		}
		// 清单来源（GM 工具连接概览时把服务端已有账号报上来）也必须在两棵树里都接上，
		// 否则直观版的下拉只能列出默认账号，"已有账号不用新建"这一句就不成立。
		gm := readUI(t, tree.dir+"/gm.js")
		if !strings.Contains(gm, "'account.remember'") {
			t.Errorf("%s/gm.js 没有把服务端账号清单报给启动器：下拉列不出旧账号", tree.dir)
		}
	}
}

// SwitchUIVariant 只改状态并返回新入口地址，绝不自己发导航。
//
// 为什么值得单独钉：这条 RPC 跑在 UI 线程上，Go 侧在这里再排一次导航就是"处理这条消息的
// 同时等另一条 UI 线程消息"，那是会把窗口钉住的形状；界面上看着只是"点了没反应"。
func TestSwitchUIVariantReturnsEntryWithoutNavigating(t *testing.T) {
	a := New(Options{UIVariant: UiVariantIntuitive})
	if got := a.UIVariant(); got != UiVariantIntuitive {
		t.Fatalf("构造时的档位没记住：%q", got)
	}
	// 界面还没释放（uiDir 为空，Run 之前）时必须返回空串：调用方据此报错，
	// 而不是跳去一个空地址（那是白屏）。
	if got := a.SwitchUIVariant(UiVariantSimple); got != "" {
		t.Fatalf("界面未释放时应返回空串，实际 %q", got)
	}
	if got := a.UIVariant(); got != UiVariantSimple {
		t.Errorf("切档后状态应跟着变，实际 %q", got)
	}

	a.uiDir = filepath.Join(t.TempDir(), "ui")
	a.pageHash = ""
	want := "file:///" + toSlash(a.uiDir) + "/" + intuitiveDir + "/index.html"
	if got := a.SwitchUIVariant(UiVariantIntuitive); got != want {
		t.Fatalf("切到直观版应返回那一棵的入口地址，got %q want %q", got, want)
	}
	if got := a.UIVariant(); got != UiVariantIntuitive {
		t.Errorf("状态应与返回的地址一致，实际 %q", got)
	}

	// GM 工具窗那一页：入口地址要带着它自己的 hash，否则开窗落在首页而不是 GM 面板。
	a.pageHash = "#gm"
	if got := a.SwitchUIVariant(UiVariantSimple); !strings.HasSuffix(got, "/index.html#gm") {
		t.Errorf("GM 页切档后的入口地址应保留页内 hash，实际 %q", got)
	}

	// 背景：素材只释放一份，路径按档位给（直观版那一页在子目录里，要往上退一层）。
	a.liveBG = liveBGRel
	a.uiVariant = UiVariantSimple
	if got := a.LiveBG(); got != liveBGRel {
		t.Errorf("简洁版应拿到原位的那份背景，实际 %q", got)
	}
	a.uiVariant = UiVariantIntuitive
	if got := a.LiveBG(); got != "../"+liveBGRel {
		t.Errorf("直观版的背景路径应往上退一层，实际 %q", got)
	}
	a.liveBG = ""
	if got := a.LiveBG(); got != "" {
		t.Errorf("背景没释放出来时应返回空串（界面留在静态原画），实际 %q", got)
	}
}
