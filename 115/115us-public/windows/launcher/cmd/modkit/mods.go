package main

import (
	"encoding/json"
	"fmt"
	"os"
	"strings"

	"dfolauncher/internal/modkit"
)

// 本文件实现 mod 管理器需要的三个稳定子命令：
//
//	modkit mods list    [--root <启动器根>] [--json]
//	modkit mods enable  --id <mod-id> [--root <根>] [--by <调用者>]
//	modkit mods disable --id <mod-id> [--root <根>] [--by <调用者>]
//
// 退出码：0 成功；1 参数/IO 错误；2 目标 mod 不存在或依赖不满足。
//
// 管理器**不要**直接改 enabled.json：绕过依赖检查、也容易把 JSON 写坏。
// 契约见 mods/MOD-MANAGER-INTEGRATION.md。
//
// # 为什么不用 flag 包
//
// 两个实际原因：
//  1. --root 是**可选**的（能自动定位），flag 包无法表达"可选带值"；
//  2. 人很容易敲出 `mods list --root`（忘记给值）。flag 包会直接以
//     `flag needs an argument: -root` 退出，体验很差。
//     这里改成"没给值就自动定位"，并把定位到的模块**回显**出来便于确认。
//
// 手写解析（parseModsOpts）与 modsUsage() 的对应关系同样由 usage_flags_test.go
// 机械校验：mods 段落里出现的每个 `--flag` 都必须在 modsFlagNames 里。
const (
	modsExitOK      = 0
	modsExitError   = 1
	modsExitBlocked = 2
)

// modsFlagNames 是 `modkit mods` 三个子命令共同支持的选项清单（手写解析的"契约表"）。
//
// 存在的意义是**可测**：mods 不用 flag 包（原因见文件头），所以没有 FlagSet 可供
// VisitAll 比对；这张表就是它的等价物，由 usage_flags_test.go 与 modsUsage() 对齐。
var modsFlagNames = []string{"--root", "--id", "--by", "--json"}

// cmdMods 是 mods 子命令入口，直接返回退出码。
func cmdMods(args []string) int {
	if len(args) == 0 {
		modsUsage()
		return modsExitError
	}
	switch args[0] {
	case "list":
		return cmdModsList(args[1:])
	case "enable":
		return cmdModsSet(args[1:], true)
	case "disable":
		return cmdModsSet(args[1:], false)
	case "help", "-h", "--help":
		modsUsage()
		return modsExitOK
	default:
		fmt.Fprintf(os.Stderr, "错误：未知 mods 子命令 %s（可用 list / enable / disable）\n", args[0])
		modsUsage()
		return modsExitError
	}
}

func modsUsage() { fmt.Fprint(os.Stderr, modsUsageText()) }

// modsUsageText 是 `modkit mods` 的帮助文案（唯一文案真源；modsUsage 只负责打印）。
// 拆成函数是为了让 usage_flags_test.go 能把它与 modsFlagNames 对照。
func modsUsageText() string {
	return `用法：
  modkit mods list    [--root <启动器根或服务端模块根>] [--json]
  modkit mods enable  --id <mod-id> [--root <根>] [--by <调用者>]
  modkit mods disable --id <mod-id> [--root <根>] [--by <调用者>]

--root 可省略（自动定位）；也可以直接 cd 到服务端模块根后运行。
退出码：0 成功 / 1 参数或 IO 错误 / 2 目标不存在或被依赖。
`
}

// modsOpts 是三个子命令共用的选项。
type modsOpts struct {
	root    string
	rootSet bool // 是否显式给了 --root 的值
	id      string
	by      string
	asJSON  bool
	// positional 收集非选项参数（允许 `mods list <root>`、`mods enable <root> <id>`）。
	positional []string
}

// parseModsOpts 手写解析：支持 `--k v` 与 `--k=v`，并**容忍 `--root` 不带值**。
func parseModsOpts(args []string) (modsOpts, error) {
	var o modsOpts
	takeValue := func(i int) (string, bool) {
		if i+1 >= len(args) {
			return "", false
		}
		next := args[i+1]
		// 下一个还是选项 → 本次没给值（别把 "--json" 当成路径）
		if strings.HasPrefix(next, "-") {
			return "", false
		}
		return next, true
	}
	for i := 0; i < len(args); i++ {
		a := args[i]
		name, inline, hasInline := a, "", false
		if strings.HasPrefix(a, "--") {
			if k := strings.IndexByte(a, '='); k >= 0 {
				name, inline, hasInline = a[:k], a[k+1:], true
			}
		}
		switch name {
		case "--json":
			o.asJSON = true
		case "--root":
			if hasInline {
				o.root, o.rootSet = inline, inline != ""
				continue
			}
			if v, ok := takeValue(i); ok {
				o.root, o.rootSet = v, true
				i++
			}
			// 没给值：留空，后面自动定位
		case "--id":
			if hasInline {
				o.id = inline
				continue
			}
			if v, ok := takeValue(i); ok {
				o.id = v
				i++
			}
		case "--by":
			if hasInline {
				o.by = inline
				continue
			}
			if v, ok := takeValue(i); ok {
				o.by = v
				i++
			}
		default:
			if strings.HasPrefix(a, "-") {
				return o, fmt.Errorf("未知选项：%s", a)
			}
			o.positional = append(o.positional, a)
		}
	}
	// 位置参数兜底：`mods list <root>` / `mods enable <root> <id>`
	if !o.rootSet && len(o.positional) > 0 {
		o.root, o.rootSet = o.positional[0], true
		if len(o.positional) > 1 && o.id == "" {
			o.id = o.positional[1]
		}
	}
	return o, nil
}

// layoutFor 解析根并返回模块布局；失败时给出可操作提示。
func layoutFor(o modsOpts) (modkit.ServerMods, error) {
	root, err := modkit.FindRoot(o.root)
	if err != nil {
		return modkit.ServerMods{}, err
	}
	layout, err := modkit.ServerModsLayout(root)
	if err != nil {
		return modkit.ServerMods{}, fmt.Errorf(
			"在 %s 下找不到服务端模块\n"+
				"  提示：用 --root 指定启动器根（含 server/work/dfo-lan），"+
				"或先 cd 到服务端模块根再运行", root)
	}
	return layout, nil
}

func cmdModsList(args []string) int {
	o, err := parseModsOpts(args)
	if err != nil {
		fmt.Fprintln(os.Stderr, "错误："+err.Error())
		return modsExitError
	}
	layout, err := layoutFor(o)
	if err != nil {
		fmt.Fprintln(os.Stderr, "错误："+err.Error())
		return modsExitError
	}
	mods, note, err := modkit.ListInstalledMods(layout.ModuleDir)
	if err != nil {
		fmt.Fprintln(os.Stderr, "错误："+err.Error())
		return modsExitError
	}
	if o.asJSON {
		payload := map[string]any{
			"moduleDir":   layout.ModuleDir,
			"modsDir":     layout.ModsDir,
			"enabledFile": modkit.EnabledListPath(layout.ModuleDir),
			"count":       len(mods),
			"mods":        mods,
		}
		if note != "" {
			payload["note"] = note
		}
		b, err := json.MarshalIndent(payload, "", "  ")
		if err != nil {
			fmt.Fprintln(os.Stderr, "错误："+err.Error())
			return modsExitError
		}
		fmt.Println(string(b))
		return modsExitOK
	}
	// 回显用的是哪个模块：--root 省略时这一点很重要。
	fmt.Printf("服务端模块：%s\n", layout.ModuleDir)
	if len(mods) == 0 {
		fmt.Println("没有已安装的服务端 mod。")
	} else {
		fmt.Printf("%-34s %-8s %-10s %s\n", "ID", "启用", "版本", "层")
		for _, m := range mods {
			state := "✓"
			if !m.Enabled {
				state = "✗ 禁用"
			}
			ver := m.Version
			if ver == "" {
				ver = "?"
			}
			fmt.Printf("%-34s %-8s %-10s %s\n", m.ID, state, ver, strings.Join(m.Layers, ","))
			if m.Drift != "" {
				fmt.Printf("%-34s   ⚠ %s\n", "", m.Drift)
			}
		}
	}
	if note != "" {
		fmt.Println("提示：" + note)
	}
	fmt.Println("改动启用状态后需重启服务端生效（不需要重新编译）。")
	return modsExitOK
}

func cmdModsSet(args []string, enabled bool) int {
	verb := "disable"
	if enabled {
		verb = "enable"
	}
	o, err := parseModsOpts(args)
	if err != nil {
		fmt.Fprintln(os.Stderr, "错误："+err.Error())
		return modsExitError
	}
	if strings.TrimSpace(o.id) == "" {
		fmt.Fprintf(os.Stderr, "错误：缺少 --id（要%s哪个 mod）\n", verb)
		modsUsage()
		return modsExitError
	}
	if o.by == "" {
		o.by = "modkit"
	}
	layout, err := layoutFor(o)
	if err != nil {
		fmt.Fprintln(os.Stderr, "错误："+err.Error())
		return modsExitError
	}
	// 先确认这个 mod 真的装着：对不存在的 id 写 enabled.json 只会留下僵尸记录。
	mods, _, err := modkit.ListInstalledMods(layout.ModuleDir)
	if err != nil {
		fmt.Fprintln(os.Stderr, "错误："+err.Error())
		return modsExitError
	}
	found := false
	for _, m := range mods {
		if m.ID == o.id {
			found = true
			break
		}
	}
	if !found {
		var have []string
		for _, m := range mods {
			have = append(have, m.ID)
		}
		msg := fmt.Sprintf("mod %s 未安装（在 %s 下找不到）", o.id, layout.ModsDir)
		if len(have) > 0 {
			msg += "；已装的有：" + strings.Join(have, ", ")
		} else {
			msg += "；当前没有任何已装的 mod"
		}
		fmt.Fprintln(os.Stderr, "错误："+msg)
		return modsExitBlocked
	}
	// 依赖把关：禁止禁用"被别的启用 mod 依赖"的 mod——最容易把别人弄坏的方向。
	if !enabled {
		var dependents []string
		for _, m := range mods {
			if m.ID == o.id || !m.Enabled {
				continue
			}
			for _, dep := range m.Requires {
				if dep == o.id {
					dependents = append(dependents, m.ID)
				}
			}
		}
		if len(dependents) > 0 {
			fmt.Fprintf(os.Stderr,
				"错误：mod %s 被 %s 依赖，禁止禁用；请先禁用/卸载依赖它的 mod\n",
				o.id, strings.Join(dependents, ", "))
			return modsExitBlocked
		}
	}
	if err := modkit.SetModEnabled(layout.ModuleDir, o.id, enabled, o.by); err != nil {
		fmt.Fprintln(os.Stderr, "错误："+err.Error())
		return modsExitError
	}
	state := "禁用"
	if enabled {
		state = "启用"
	}
	fmt.Printf("已%s %s\n", state, o.id)
	fmt.Printf("清单：%s\n", modkit.EnabledListPath(layout.ModuleDir))
	fmt.Println("重启服务端后生效（不需要重新编译）。")
	return modsExitOK
}
