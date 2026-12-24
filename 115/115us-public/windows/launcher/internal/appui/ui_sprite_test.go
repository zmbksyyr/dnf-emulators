package appui

import (
	"fmt"
	"regexp"
	"sort"
	"strings"
	"testing"
)

// 界面资源的两条硬约束（2026-10-04 用户要求"emoji 全部换成离线 SVG 矢量图标"）：
//
//  1. 引用的图标必须在 sprite 里有定义 —— 拼错一个 id 不会报错，只是图标**静默消失**，
//     这种问题在实机上很难被注意到，所以用测试锁住；
//  2. UI 资源里不得再出现 emoji —— 它们由系统字体渲染（Windows 上是彩色字形），
//     颜色不受 CSS 控制，在深色标题栏/导航上跟主题打架，且各机器渲染不一致。

// >>> [115US-MOD:ui-sprite-test] UI精灵扫描规则
// 内嵌界面有两棵树（第四十四批「两套界面并存」）：ui/ = 简洁版（默认档），
// ui/intuitive/ = 直观版（合并进来的上游那套）。两棵树各自在自己的 index.html 里定义图标
// sprite，所以凡按"一棵树的界面资源"判定的用例都得逐棵跑 —— 只查 ui/ 的话，另一棵树拼错的
// 图标 id、静默失效的元素 id 与混进来的 emoji 全都查不到。
type uiTree struct {
	variant string // 档位名，与 config.UiVariantSimple / UiVariantIntuitive 对齐
	dir     string // 内嵌路径前缀
}

// uiTrees 只放**主启动器**的两棵档位树。
//
// 别把独立 exe 那两棵（clientlogin / launchergen）并进来：主启动器那几组守卫用例
//（MOD 页、GM 表单、切档、安装回报）断言的是主启动器专有的接线，扫到登录器/生成器
// 的树只会误报"接线被摘掉了"。
var uiTrees = []uiTree{
	{"simple", "ui"},
	{"intuitive", "ui/intuitive"},
}

// uiSpriteTrees 是"图标 sprite 与 emoji 这类资源卫生"用例的扫描范围：
// 在主启动器两棵树之外，再算上独立 exe 的两棵树，共四棵。
var uiSpriteTrees = []uiTree{
	{"simple", "ui"},
	{"intuitive", "ui/intuitive"},
	{"clientlogin", "ui/clientlogin"},
	{"launchergen", "ui/launchergen"},
}

// uiTreeFiles 返回一棵树里参与校验的文本资源（内嵌后由 WebView2 以 file:// 加载）。
// <<< [115US-MOD:ui-sprite-test]
//
// 新增 UI 脚本/样式时要一起加进来 —— 这份清单就是"界面资源"的定义域，
// >>> [115US-MOD:ui-sprite-test] UI精灵扫描规则
// 漏掉的文件既不会查引用，也不会查 emoji，也不会查元素 id。
func uiTreeFiles(dir string) []string {
	base := []string{
		"index.html",
		"icons.js",
		"app.js",
		"gm.js",
		"gm-window.js",
		"gm-difficulty.js",
		"gm-difficulty-live.js",
		"app.css",
		"gm.css",
		"gm-difficulty.css",
	}
	out := make([]string, 0, len(base))
	for _, f := range base {
		// clientlogin / launchergen 树没有 GM 相关文件和独立 icons.js（图标内联在 index.html），跳过它们
		if (dir == "ui/clientlogin" || dir == "ui/launchergen") && (f == "gm.js" || f == "gm-window.js" || f == "gm-difficulty.js" || f == "gm-difficulty-live.js" || f == "gm.css" || f == "gm-difficulty.css" || f == "icons.js") {
			continue
		}
		out = append(out, dir+"/"+f)
	}
	return out
// <<< [115US-MOD:ui-sprite-test]
}

func readUI(t *testing.T, name string) string {
	t.Helper()
	data, err := uiFS.ReadFile(name)
	if err != nil {
		t.Fatalf("读取内嵌资源 %s 失败：%v", name, err)
	}
	return string(data)
}

// 每个 <use href="#i-xxx"> 都要有对应的 <symbol id="i-xxx">。
func TestUISpriteReferencesAreDefined(t *testing.T) {
	// >>> [115US-MOD:ui-sprite-test] UI精灵扫描规则
	for _, tree := range uiSpriteTrees {
		tree := tree
		t.Run(tree.variant, func(t *testing.T) {
			html := readUI(t, tree.dir+"/index.html")

			defined := map[string]bool{}
			for _, m := range regexp.MustCompile(`<symbol\s+id="([^"]+)"`).FindAllStringSubmatch(html, -1) {
				defined[m[1]] = true
			}
			if len(defined) == 0 {
				t.Fatalf("%s/index.html 里没有找到任何 <symbol>：图标 sprite 丢了？", tree.dir)
			}

			used := map[string]bool{}
			useRx := regexp.MustCompile(`#i-([a-z0-9-]+)`)
			// JS 里也有"动态拼 id"的用法（icoNode('warn') → '#i-warn'），一并按字面量收集。
			callRx := regexp.MustCompile(`ico(?:Node|HTML)\(\s*'([a-z0-9-]+)'`)
			for _, f := range uiTreeFiles(tree.dir) {
				text := readUI(t, f)
				for _, m := range useRx.FindAllStringSubmatch(text, -1) {
					used["i-"+m[1]] = true
				}
				for _, m := range callRx.FindAllStringSubmatch(text, -1) {
					used["i-"+m[1]] = true
				}
			}
			if len(used) == 0 {
				t.Fatal("没有找到任何 #i-* 图标引用：替换没生效，或 sprite 用法变了")
			}

			var missing []string
			for id := range used {
				if !defined[id] {
					missing = append(missing, id)
				}
			}
			sort.Strings(missing)
			if len(missing) > 0 {
				t.Fatalf("%s：引用了 sprite 里不存在的图标：%s（已定义：%s）",
					tree.dir, strings.Join(missing, ", "), strings.Join(sortedKeys(defined), ", "))
			}

			// 反向也看一遍：定义了却没人用，多半是替换到一半留下的残骸。
			var unused []string
			for id := range defined {
				if !used[id] {
					unused = append(unused, id)
				}
			}
			sort.Strings(unused)
			if len(unused) > 0 {
				t.Errorf("%s：sprite 里定义了但没人引用的图标（要么补用，要么删掉）：%s",
					tree.dir, strings.Join(unused, ", "))
			}
		})
	// <<< [115US-MOD:ui-sprite-test]
	}
}

// 每个 symbol 必须带 24×24 viewBox（.ico 的尺寸/描边是按它标定的）。
func TestUISpriteSymbolsHaveViewBox(t *testing.T) {
	// >>> [115US-MOD:ui-sprite-test] UI精灵扫描规则
	for _, tree := range uiSpriteTrees {
		tree := tree
		t.Run(tree.variant, func(t *testing.T) {
			html := readUI(t, tree.dir+"/index.html")
			syms := regexp.MustCompile(`(?s)<symbol\s+id="([^"]+)"([^>]*)>`).FindAllStringSubmatch(html, -1)
			if len(syms) == 0 {
				t.Fatalf("%s/index.html 里没有找到任何 <symbol>", tree.dir)
			}
			for _, m := range syms {
				if !strings.Contains(m[2], `viewBox="0 0 24 24"`) {
					t.Errorf("%s：图标 %s 缺少标准的 viewBox=\"0 0 24 24\"（实际属性：%s）",
						tree.dir, m[1], strings.TrimSpace(m[2]))
				}
			}
		})
	// <<< [115US-MOD:ui-sprite-test]
	}
}

// UI 资源里不得再出现 emoji（含 HTML 数字实体写法）。
//
// 被排除的写法都是"排版字符"而不是表情：箭头（→ 用于文案里描述流程）、中点分隔符（·）、
// 乘号（× 用于 "名称 × 数量"）、≤、以及说明文字里的破折号。
func TestUINoEmojiLeft(t *testing.T) {
	// 允许保留的排版字符（箭头、中点、乘号、数学关系符、星号、圈码数字）：
	// 这些是"文字符号"而不是表情，出现在文案里是有意义的（如 "数据库 → 服务端"、"名称 × 数量"）。
	allowed := map[rune]bool{
		'→': true, '←': true, '↑': true, '↓': true, '↔': true,
		'·': true, '×': true, '−': true, '≤': true, '≥': true, '≈': true, '≠': true, '∈': true,
		'★': true, '☆': true, '─': true, '—': true, '–': true, '…': true, '′': true, '″': true,
	}
	for _, r := range []rune{'①', '②', '③', '④', '⑤', '⑥', '⑦', '⑧', '⑨', '⑩'} {
		allowed[r] = true
	}

	isEmoji := func(r rune) bool {
		switch {
		case r >= 0x1F000 && r <= 0x1FAFF, // emoji 主体（💾 🧩 🔧 …）
			r >= 0x2600 && r <= 0x27BF, // 杂项符号与装饰符（⚠ ✓ ✕ ☀ …）
			r >= 0x2B00 && r <= 0x2BFF, // 补充箭头与符号（⬛ ⭐ …）
			r == 0xFE0F, r == 0x200D: // 变体选择符 / 零宽连接符
			return true
		}
		return false
	}

	// >>> [115US-MOD:ui-sprite-test] UI精灵扫描规则
	allFiles := []string{}
	for _, tree := range uiSpriteTrees {
		allFiles = append(allFiles, uiTreeFiles(tree.dir)...)
	}
	for _, f := range allFiles {
	// <<< [115US-MOD:ui-sprite-test]
		for i, line := range strings.Split(readUI(t, f), "\n") {
			for _, r := range line {
				if isEmoji(r) && !allowed[r] {
					t.Errorf("%s:%d 仍含 emoji 字符 %q（U+%04X）：%s", f, i+1, string(r), r, strings.TrimSpace(line))
				}
			}
		}
	}

	// HTML 数字实体写法（&#x1F4BE; 等）同样要查：源码里看不见字符本体。
	entRx := regexp.MustCompile(`&#x([0-9A-Fa-f]{4,6});`)
	// >>> [115US-MOD:ui-sprite-test] UI精灵扫描规则
	for _, f := range allFiles {
	// <<< [115US-MOD:ui-sprite-test]
		for _, m := range entRx.FindAllStringSubmatch(readUI(t, f), -1) {
			var cp int
			_, err := fmt.Sscanf(m[1], "%x", &cp)
			if err != nil {
				continue
			}
			if isEmoji(rune(cp)) && !allowed[rune(cp)] {
				t.Errorf("%s 仍含 emoji 实体 %s（U+%04X）", f, m[0], cp)
			}
		}
	}
}

func sortedKeys(m map[string]bool) []string {
	out := make([]string, 0, len(m))
	for k := range m {
		out = append(out, k)
	}
	sort.Strings(out)
	return out
}
