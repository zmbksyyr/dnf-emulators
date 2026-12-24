package serverbuild

import (
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"strings"
)

// gapFillerMarker 是「本地补齐件」在文件头里自指的标记词。
//
// 判据认这个词而不是认一张文件清单：补齐件自己声明自己，新增一份不必回头改这个包 ——
// 漏改一处的后果是诊断悄悄失效，而没人会去查一条不报错的提示。
const gapFillerMarker = "gap-filler"

// redeclareLine 匹配 go 的重复定义报错，形如：
//
//	cmd/wireprobe/listen_group.go:26:6: openGameListeners redeclared in this block
var redeclareLine = regexp.MustCompile(`^(\S+\.go):\d+:\d+: (\w+) redeclared in this block`)

// otherDeclLine 匹配它下面那条缩进的"另一处声明"，形如：
//
//	internal/reward/bundled.go:20:6: other declaration of BundledScripts
//
// 为什么必须认这一条（2026-10-06 真机）：go 报的是它**先看到的那一份**，而两处的先后
// 由包内文件的编译顺序决定 —— 上游 internal/reward/reward.go 里补上 BundledScripts 之后，
// 报错头一行点的是上游文件、真正的本地补齐件 bundled.go 只出现在这条 other declaration 里。
// 只看头一行就会把补齐件漏掉，诊断静默失效，玩家看到的还是那句"原因在上方 [go] 日志行里"。
var otherDeclLine = regexp.MustCompile(`^(\S+\.go):\d+:\d+: other declaration of (\w+)`)

// gapFillerHits 从 go build 的输出里认出"被点名的本地补齐件"。
//
// 返回顺序稳定（首次出现的顺序），每个命中带它补的符号名 —— 只报第一个会让人以为删了还差一个
// （listen_group.go 一次补了 openGameListeners 与 closeGameListeners 两个符号）。
func gapFillerHits(moduleDir, output string) []gapFillerHit {
	var order []string
	syms := map[string][]string{}
	add := func(rel, sym string) {
		if !isGapFiller(moduleDir, rel) {
			// 两份都是上游的：那是上游自己的重复定义，不在这里替它下结论。
			return
		}
		key := filepath.ToSlash(strings.TrimSpace(rel))
		if _, ok := syms[key]; !ok {
			order = append(order, key)
		}
		if !containsSym(syms[key], sym) {
			syms[key] = append(syms[key], sym)
		}
	}
	for _, line := range strings.Split(strings.ReplaceAll(output, "\r\n", "\n"), "\n") {
		trimmed := strings.TrimSpace(line)
		if m := redeclareLine.FindStringSubmatch(trimmed); m != nil {
			add(m[1], m[2])
			continue
		}
		if m := otherDeclLine.FindStringSubmatch(trimmed); m != nil {
			add(m[1], m[2])
		}
	}
	out := make([]gapFillerHit, 0, len(order))
	for _, rel := range order {
		out = append(out, gapFillerHit{rel: rel, syms: syms[rel]})
	}
	return out
}

// gapFillerHit 是一份"被 go 报重复定义的本地补齐件"。
type gapFillerHit struct {
	rel  string   // 相对服务端模块根的路径（正斜杠）
	syms []string // 它补的符号（用于说明"上游把什么发下来了"）
}

// diagnoseRedeclare 从 go build 的输出里认出「重复定义」，并判断其中一份是不是本地补齐件。
// 命中就返回一句可行动的处置；没命中返回 ""，让 go 的原文照出去。
//
// 为什么要单独认这一类：上游 fuckworld/115@main 8e6c6bab 只发了调用方、没发定义方
// （openGameListeners / closeGameListeners / reward.BundledScripts），本包根上补了两份带
// gapFillerMarker 的文件把它们补齐。上游哪天把定义发在**别的文件名**里，玩家点一次
// 「更新服务端」之后这个包就会 redeclared —— 那句报错长得像"本地补齐件把编译搞坏了"，
// 而真该做的是让补齐件退场。这件事不该让玩家自己去猜。
//
// 2026-10-06 起这条诊断**会被真的执行**（见 RemoveGapFillers 与 internal/buildenv 的自修复）：
// 措辞仍然给"手工也能做"的处置，但玩家不必自己动手了。
func diagnoseRedeclare(moduleDir, output string) string {
	hits := gapFillerHits(moduleDir, output)
	if len(hits) == 0 {
		return ""
	}
	var parts []string
	for _, h := range hits {
		parts = append(parts, fmt.Sprintf("%s（它补的是上游漏发的 %s）", h.rel, strings.Join(h.syms, " / ")))
	}
	return "\n其中一份是**本地补齐件**：" + strings.Join(parts, "、") +
		"。\n处置：删掉上面这些文件，再编一次即可 —— 上游已经把定义发下来了，补齐件该退场。" +
		"每份补齐件的开头注释都写着这条（认 " + gapFillerMarker + " 这个标记词）。"
}

// RemoveGapFillers 把 go build 输出里点名、且**自报为本地补齐件**的源文件删掉，返回删掉的相对路径。
//
// 为什么由引擎真的删（业主 2026-10-06：「针对编译失败增加删除错误文件的自我修复能力」）：
// 从前 diagnoseRedeclare 只把"删掉这些文件再编一次"写在报错里 —— 玩家得自己找到
// `cmd/wireprobe/listen_group.go` 这种路径去删，而删错一个文件就是编译不过+功能缺失。
// 判据本来就已经是**文件自己声明自己**（gapFillerMarker + 必须在模块根之内 + 必须是普通文件），
// 所以"删"这件事可以安全地由引擎做：
//
//   - 只删 go 自己点名、且文件头带标记词的那几份，别的一个字都不动；
//   - 命中时**必须**留一行日志说清删了什么、为什么（放行不等于假装没发生）；
//   - 第一次删不动（文件被占用等）就原样返回错误，绝不"删一半继续编"。
func RemoveGapFillers(moduleDir, output string) ([]string, error) {
	hits := gapFillerHits(moduleDir, output)
	if len(hits) == 0 {
		return nil, nil
	}
	var removed []string
	for _, h := range hits {
		full := filepath.Join(moduleDir, filepath.FromSlash(h.rel))
		if err := os.Remove(full); err != nil {
			if os.IsNotExist(err) {
				continue // 已经不在了：视为完成
			}
			return removed, fmt.Errorf("撤掉本地补齐件 %s 失败：%w", h.rel, err)
		}
		removed = append(removed, h.rel)
	}
	return removed, nil
}

func containsSym(list []string, s string) bool {
	for _, x := range list {
		if x == s {
			return true
		}
	}
	return false
}

// isGapFiller 读 moduleDir 下那个相对路径，看它有没有自报为本地补齐件。
// 只接受模块根之下的相对路径：报错里的路径来自子进程输出，不能拿它去读任意位置。
func isGapFiller(moduleDir, rel string) bool {
	rel = strings.TrimSpace(filepath.ToSlash(rel))
	if rel == "" || strings.HasPrefix(rel, "/") || filepath.IsAbs(rel) {
		return false
	}
	for _, seg := range strings.Split(rel, "/") {
		if seg == ".." {
			return false
		}
	}
	full := filepath.Join(moduleDir, filepath.FromSlash(rel))
	st, err := os.Stat(full)
	if err != nil || !st.Mode().IsRegular() || st.Size() > 4<<20 {
		return false
	}
	b, err := os.ReadFile(full)
	if err != nil {
		return false
	}
	return strings.Contains(string(b), gapFillerMarker)
}
