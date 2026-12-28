package appui

// ui_mods_test.go —— 「MOD 工具」页（mod 库管理器）的接线守门。
//
// 为什么值得单独钉一条：这一页的界面在 internal/appui/ui，后端在 cmd/launcher/modlib.go，
// 两边的名字（元素 id、RPC 名）**在编译期谁也看不见谁** —— 少注册一个 RPC，界面只会得到
// 「未知方法: mods.xxx」；id 拼错则是一个点了没反应的死按钮。两种都不会让编译失败，
// 实机上也很容易被当成"功能没做"。
//
// 业主 2026-10-06 的界面口径也一并钉住：列 = 复选框 / mod 名称 / 添加日期 / 安装状态（**只读**）/
// 生效 / 制作人；工具栏 = 导入 mod / 导出选中 / 安装选中 / 卸载选中 / 删除选中 + 预演；
// 原来那个「汉化补丁」勾选框与 mods.status / mods.set 必须不在这一页上。
// 2026-10-07 业主追加：**「简介」单独一列**（界面同时拉宽、行高缩减）。
// 2026-10-11 业主追加：**与 115us 配套的 mod 热加载模式** —— 「生效」列每行一枚开关
// （mods.setEnabled 写服务端启用清单，服务端每秒读一次：不重启、不重新编译），
// 安装 / 卸载仍留在工具栏，两者不许混成同一个控件。
//
// 更彻底的做法是沙箱起一次真 exe 看页面（台账 §21.3 那种），但那条路要人盯着 GUI；
// 这里用"界面调用的 RPC ⇒ 后端确实注册了"的静态对照，把最容易悄悄坏掉的那一环钉住。

import (
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strings"
	"testing"
)

// launcherSource 读 cmd/launcher 下的源文件（界面接线就在那里）。
func launcherSource(t *testing.T, name string) string {
	t.Helper()
	path := filepath.Join("..", "..", "cmd", "launcher", name)
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatalf("读 %s 失败（界面这里的接线守门依赖它）：%v", path, err)
	}
	return string(data)
}

// TestUIModPageHasTheAgreedColumns：列表列与工具栏按钮按定稿口径存在。
func TestUIModPageHasTheAgreedColumns(t *testing.T) {
	html := readUI(t, "ui/index.html")

	// 页面容器与列头：复选框（一个 th 里的 input）/ mod 名称 / **简介** / 添加日期 /
	// 安装状态 / 生效 / **操作** / 制作人。
	// 「简介」是业主 2026-10-07 加的：界面拉宽、简介单独一列、行高缩减（那一列一行截断，
	// 列宽与截断规则挂在 ml-table-mods 这个**列表专用**表类下，别写成通用 .ml-table 规则）。
	// 「操作」是业主 2026-10-11 加的：生效与制作人之间，只放「编辑」按钮（自带管理页的 mod）。
	for _, want := range []string{
		`id="page-mods"`,
		`id="modCheckAll"`, `id="modRows"`,
		`class="ml-table ml-table-mods"`,
		`class="ml-name-col"`, `class="ml-desc"`,
		`class="ml-date"`, `class="ml-state"`, `class="ml-ops"`, `class="ml-author"`,
		"mod 名称", "简介", "添加日期", "安装状态", "操作", "制作人",
	} {
		if !strings.Contains(html, want) {
			t.Errorf("MOD 工具页缺少 %q（列头/容器按业主 2026-10-06 的口径固定）", want)
		}
	}
	// 工具栏五件事 + 预演 + 打开库目录
	for _, want := range []string{
		`id="btnModImport"`, `id="btnModExport"`, `id="btnModInstall"`,
		`id="btnModUninstall"`, `id="btnModDelete"`, `id="modDryRun"`, `id="btnModOpenDir"`,
		"导入 mod", "导出选中", "安装选中", "卸载选中", "删除选中",
	} {
		if !strings.Contains(html, want) {
			t.Errorf("MOD 工具页工具栏缺少 %q", want)
		}
	}
	// 分页条
	for _, want := range []string{`id="modPager"`, `id="modPageSize"`, `id="modPrev"`, `id="modNext"`, `id="modCount"`} {
		if !strings.Contains(html, want) {
			t.Errorf("分页条缺少 %q（这一页是分页列表）", want)
		}
	}
	// 那一列**只读**：页面上不许再有启停开关（业主定的"安装状态仅展示"）。
	// 只按结构判（元素 id），不看文案 —— 页面注释里会提到"汉化补丁下线"这件事本身。
	for _, gone := range []string{`id="modLocalization"`, `id="modStatus"`, `id="modProgress"`} {
		if strings.Contains(html, gone) {
			t.Errorf("%s 必须已从这一页移除（业主 2026-10-06：连后端 RPC 一起删）", gone)
		}
	}
}

// TestUIModPageCallsOnlyRegisteredRPCs：界面上调的每个 mods.* 都在 cmd/launcher 里注册了。
//
// 逐棵树判"没注册"（另一棵树里有同样的调用不能替它兜底：两棵树各自是完整的一页）；
// "注册了没人调"则按两棵树的并集判（只有一棵树接了也算接了）。
func TestUIModPageCallsOnlyRegisteredRPCs(t *testing.T) {
	backend := launcherSource(t, "modlib.go")
	callRx := regexp.MustCompile(`(?:api\.call|modRunOp)\(\s*'(mods\.[A-Za-z.]+)'`)

	used := map[string]bool{}
	for _, tree := range uiTrees {
		tree := tree
		t.Run(tree.variant, func(t *testing.T) {
			js := readUI(t, tree.dir+"/app.js")

			local := map[string]bool{}
			// 两种调用形态都要收：直接调的，以及经 modRunOp 的（安装/卸载共用一条路径）。
			// 刻意不收 api.on('mods.progress') 那类**事件名** —— 它们不是 RPC，不走 app.Handle。
			for _, m := range callRx.FindAllStringSubmatch(js, -1) {
				local[m[1]] = true
				used[m[1]] = true
			}
			if len(local) == 0 {
				t.Fatalf("%s/app.js 里一个 mods.* 调用都没找到：这一页的接线被摘掉了？", tree.dir)
			}

			var missing []string
			for method := range local {
				if !strings.Contains(backend, `"`+method+`"`) {
					missing = append(missing, method)
				}
			}
			sort.Strings(missing)
			if len(missing) > 0 {
				t.Errorf("界面调用了 cmd/launcher/modlib.go 里没注册的 RPC：%s（玩家只会看到「未知方法」）",
					strings.Join(missing, ", "))
			}
		})
	}

	// 反向：注册了就该有人调（否则是半截接线，RPC 永远没人用）。
	var unused []string
	for _, m := range regexp.MustCompile(`app\.Handle(?:Async)?\("(mods\.[A-Za-z.]+)"`).FindAllStringSubmatch(backend, -1) {
		if !used[m[1]] {
			unused = append(unused, m[1])
		}
	}
	sort.Strings(unused)
	if len(unused) > 0 {
		t.Errorf("cmd/launcher/modlib.go 注册了但界面从不调用的 RPC：%s", strings.Join(unused, ", "))
	}
}

// TestUIModHotSwitchIsWired：热加载模式的每行开关在两棵树里都得接好。
//
// 为什么钉这一条：业主 2026-10-11 把这一页定成"翻开关不重启、不重编译"，界面上就三个必须同时
// 成立的事实 —— ① 有开关、② 只给服务端启用清单管得着的行（否则按下去无事发生）、
// ③ 写失败必须把勾选弹回去（否则界面在宣称"已经改了"而清单一个字没动）。
// ②③ 都是"看不见的正确"，实机上只会表现为"点了没反应"或"显示开了其实没开"。
func TestUIModHotSwitchIsWired(t *testing.T) {
	backend := launcherSource(t, "modlib.go")
	if !strings.Contains(backend, `app.HandleAsync("mods.setEnabled"`) {
		t.Error(`cmd/launcher/modlib.go 没有注册 mods.setEnabled：这一页的热开关就没有后端`)
	}

	for _, tree := range uiTrees {
		tree := tree
		t.Run(tree.variant, func(t *testing.T) {
			js := readUI(t, tree.dir+"/app.js")
			css := readUI(t, tree.dir+"/app.css")

			for _, want := range []string{`'mods.setEnabled'`, `m.switchable`, `ml-switch`, `ml-switch-track`} {
				if !strings.Contains(js, want) {
					t.Errorf("%s/app.js 缺少 %q（热开关的渲染条件与控件本身）", tree.dir, want)
				}
			}
			for _, want := range []string{`.ml-switch {`, `.ml-switch-track {`, `input:checked + .ml-switch-track`} {
				if !strings.Contains(css, want) {
					t.Errorf("%s/app.css 缺少 %q：开关没有轨道样式，只会剩下一个裸勾选框", tree.dir, want)
				}
			}
			// 写失败必须回滚：box.checked = !want 这一句是唯一的"没改成"证据。
			if !regexp.MustCompile(`(?s)mods\.setEnabled.*?box\.checked = !want`).MatchString(js) {
				t.Errorf("%s/app.js 里 mods.setEnabled 失败后没有回滚勾选态", tree.dir)
			}
		})
	}
}

// TestUIModEnableColumnIsSeparate：「启用」必须是**独立一列**，而且开关只住在这一列里。
//
// 为什么钉这一条：业主 2026-10-11 在实机上两次说"没有那个按钮"——开关当时挨着「生效」列的徽章，
// 而那一列的语义是"现在到底生不生效"。列错位不是审美问题：玩家瞄的是结论那一格，落点却是凭据
// 那一格，"点了没反应"到底该怪谁就永远说不清。这里钉四件事：
//
//	① MOD 表头是九列，「启用」夹在「安装状态」与「生效」之间；
//	② 全棵树里开关只挂一处，且挂在「启用」格（不是「生效」格）；
//	③ 这一格的取值判据是后端给的 switchable / enableScope / clientFlagNote —— 界面不自己猜
//	  哪一行该有开关，也不自己拼"为什么要重启"那句话；
//	④ 两列各自的宽度规则都在（「生效」列要容得下徽章 + 说明行，「启用」列只放一枚开关）。
func TestUIModEnableColumnIsSeparate(t *testing.T) {
	headClasses := []string{
		`class="ml-state"`, `class="ml-enable"`, `class="ml-effective"`, `class="ml-ops"`,
	}
	for _, tree := range uiTrees {
		tree := tree
		t.Run(tree.variant, func(t *testing.T) {
			html := readUI(t, tree.dir+"/index.html")
			js := readUI(t, tree.dir+"/app.js")
			css := readUI(t, tree.dir+"/app.css")

			start := strings.Index(html, "ml-table-mods")
			if start < 0 {
				t.Fatalf("%s/index.html 找不到 MOD 列表的表类", tree.dir)
			}
			rel := strings.Index(html[start:], "</thead>")
			if rel < 0 {
				t.Fatalf("%s/index.html MOD 表头没有收口", tree.dir)
			}
			head := html[start : start+rel]

			if n := strings.Count(head, "<th "); n != 9 {
				t.Errorf("%s/index.html MOD 表头有 %d 列，应为 9 列（复选框 / 名称 / 简介 / 添加日期 / "+
					"安装状态 / 启用 / 生效 / 操作 / 制作人）", tree.dir, n)
			}
			last := -1
			for _, want := range headClasses {
				if n := strings.Count(head, want); n != 1 {
					t.Errorf("%s/index.html 表头里 %s 出现 %d 次，应恰好一次", tree.dir, want, n)
					continue
				}
				at := strings.Index(head, want)
				if at < last {
					t.Errorf("%s/index.html 表头列序不对：%s 排在了上一列之前", tree.dir, want)
				}
				last = at
			}
			if !strings.Contains(head, `>启用</th>`) {
				t.Errorf("%s/index.html 表头没有「启用」这个列名（业主 2026-10-11 定：单独一列）", tree.dir)
			}

			// ② 开关只挂一处，且挂在「启用」格里。
			if n := strings.Count(js, "appendChild(modEnableSwitch(m))"); n != 1 {
				t.Errorf("%s/app.js 里开关挂了 %d 处：业主定的是「启用」列独占一处，"+
					"多出来的那一处就是把开关又塞回了别的列", tree.dir, n)
			}
			enableCell := strings.Index(js, `className = 'ml-enable'`)
			switchAt := strings.Index(js, "appendChild(modEnableSwitch(m))")
			effCell := strings.Index(js, `className = 'ml-effective'`)
			if enableCell < 0 || effCell < 0 || !(enableCell < switchAt && switchAt < effCell) {
				t.Errorf("%s/app.js 的开关不在「启用」格与「生效」格之间（启用 %d / 开关 %d / 生效 %d）",
					tree.dir, enableCell, switchAt, effCell)
			}

			// ③ 判据与文案都来自后端。
			for _, want := range []string{`m.switchable`, `m.enableScope`, `m.clientFlagNote`} {
				if !strings.Contains(js, want) {
					t.Errorf("%s/app.js 缺少 %s：这一列有没有开关、写的是哪一半凭据、"+
						"读不出旗子时为什么没有开关，都必须由后端说", tree.dir, want)
				}
			}

			// ④ 宽度规则。
			for _, want := range []string{`.ml-table-mods .ml-enable {`, `.ml-table-mods .ml-effective {`} {
				if !strings.Contains(css, want) {
					t.Errorf("%s/app.css 缺少 %q：新列没有宽度规则，整表会被挤成一团", tree.dir, want)
				}
			}
		})
	}
}

// TestModLocalizationRPCsAreGone：「汉化补丁」那两个 RPC 不许再出现在界面上。
//
// 判据按**调用形态**取方法名再逐字比对，不做子串匹配：2026-10-11 加的热开关 RPC 名字里
// 正好含着 "mods.set" 这一段，子串判会把新功能一起判红。
func TestModLocalizationRPCsAreGone(t *testing.T) {
	callRx := regexp.MustCompile(`(?:api\.call|modRunOp)\(\s*'(mods\.[A-Za-z.]+)'`)
	for _, tree := range uiTrees {
		tree := tree
		t.Run(tree.variant, func(t *testing.T) {
			js := readUI(t, tree.dir+"/app.js")
			for _, m := range callRx.FindAllStringSubmatch(js, -1) {
				if m[1] == "mods.status" || m[1] == "mods.set" {
					t.Errorf("%s/app.js 还在调用 %q：那一页已经改成 mod 库管理器了", tree.dir, m[1])
				}
			}
		})
	}
}
