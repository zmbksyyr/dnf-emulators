package modkit

import (
	"errors"
	"os"
	"path/filepath"
	"strings"
)

// SyncServerModsGen 按 <moduleDir>/mods/ 的**现状**重写服务端侧的 mod 加载器
// `mods/zz_mods_gen.go`（幂等）。
//
// 它**不是**数据清单，而是**编译期的加载代码**：把各已装 mod 的 Go 包 import 进来，并暴露
// `RegisterMods()`（服务端 `cmd/wireprobe/main.go` 调它，各 mod 的 `Register()` 由此在编译期
// 接上）。所以它有两条硬性质：
//
//  1. 它决定**哪些 mod 被编进这份服务端程序** —— 只有本机知道，与别人无关；
//  2. 它必须是**合法的 Go 源文件**：一个 mod 都没有时也要能编（写 `func RegisterMods() {}`）。
//
// **它照常进版本库**（业主 2026-10-06）—— 不提交的话服务端连 `mods.RegisterMods()` 都没有，
// 谁都别想用 mod。仓库里那份提交的是**干净形态**（没有任何 mod 的合法加载器），装了什么 mod
// 由引擎写进本机这份：`modkit install/uninstall` 会写，编译前这里再按目录现状重算一次。
//
// 返回 changed 表示这次是否真的改写了文件；mods/ 目录不存在时**什么都不做**（不建目录、
// 不写文件）—— 那不是这套布局的树，别往里塞东西。
//
// # 为什么编译前还要重算一次
//
// 现场（2026-10-06）：加载器里 import 着 `dfolan/mods/giveaway.random-equipment`，而那个目录
// 已经不在盘上，于是 `go build` 报
//
//	mods\zz_mods_gen.go:9:2: package dfolan/mods/giveaway.random-equipment is not in std
//
// （模块里找不到这个导入路径时，Go 会把它当标准库候选去 GOROOT 找，报错因此长得不像"缺文件"）。
// 反方向同样致命：本机装了别人没有的 mod、而加载器又被推了上去 —— 别人一编就断。
//
// 判据只有一条：加载器必须与 mods/ 下**真实存在的** mod 目录一致。所以在编译入口重算一次，
// 「谁的本机就写谁的」；于是仓库里那份（或别人推上来的那份）写成什么内容，都不影响本机的构建。
func SyncServerModsGen(moduleDir string) (changed bool, err error) {
	if strings.TrimSpace(moduleDir) == "" {
		return false, errors.New("没有服务端模块目录，无法重算 mod 加载器")
	}
	modsDir := filepath.Join(moduleDir, ServerModsDir)
	if st, statErr := os.Stat(modsDir); statErr != nil || !st.IsDir() {
		return false, nil
	}
	ids, err := installedServerModIDs(moduleDir)
	if err != nil {
		return false, err
	}
	return rewriteServerModsGen(moduleDir, ids)
}
