package buildenv

// 「源码同步之后走哪条路」的判据（业主 2026-10-05 口径；2026-10-05 追加"本地包就地解压"）。
//
// 为什么把它单独放在这里而不是写在 cmd/launcher：`cmd/launcher` 带一份要求提权的 rsrc.syso，
// 它的测试二进制在普通权限下根本起不来（见 cmd/launcher/buildsource.go 的注释），所以那条判据
// 放在那里就永远测不到。判据本身是纯 stat/读清单、零副作用、零网络，放本包既能被测，也和
// Inventory 同源（同一个 Probe，不会再出现"界面说能编、编译时说不能"）。
//
// 真正的编排（记录选了哪条路、调 Ensure/Build、切换 server_binary）仍在 cmd/launcher
// （syncbuild.go 的 ensureServerProgram）—— 本文件只说"该不该走编译那条路"。

import (
	"dfolauncher/internal/toolchain"
)

// CompileEnvPresent 报告"本机是否**已经**备齐编译环境"：Go 工具链 + 依赖模块缓存都在盘上（已解压）。
//
// 判据刻意只看这两件（与业主口径逐字一致）：它们同时存在说明这台机器本来就具备从源码编译的
// 条件（编译环境由发布仓库的 go / gopath-mod 两个预编译包提供，普通玩家的整合包里没有），
// 于是这一轮编译不需要再下载一个字节。只看 HaveGo 会被"下载解压到一半"骗过去，
// 所以依赖模块缓存必须一起看（与 modCacheDir / 清单里 gopath-mod 包的 check 同源）。
//
// 注意它**不是** Ready()：Ready() 还要求源码（go.mod）在盘上 —— 那是 buildenv.Ensure 的职责
// （缺源码时它会按发布清单取 server-src），不该混进"要不要编译"这条判据里。
//
// 保留它是因为它表达的是"已经解压好了"这一件事；"要不要编译"的闸门现在看 CompileEnvAvailable。
func CompileEnvPresent(root string) bool {
	iv := Probe(root)
	return iv.HaveGo && iv.HaveModCache
}

// CompileEnvAvailable 报告"编译环境能不能**物化**"：要么已经解压好，要么发布方随包放的那几个
// 预编译包就在整合包内（整包或两位补零的分片）、且与清单 size+sha256 逐字节一致 —— 后者由
// buildenv.Ensure（→ internal/toolchain）就地解压，**一个字节都不下载**。
//
// 为什么必须有它（业主 2026-10-05 原话：「按规则，这种情况下点「更新到最新」仍会取预编译程序。
// 请先跑一次：**这个在点击编译的时候检查到就应该自动解压**」）：现场形态正是
// 「tools\ 下躺着 tools-go.zip / tools-gopath-mod.zip（+ 4 个分片）/ tools-server-src.zip，
// 但一个都没解压」。旧判据只问"解压好了吗"，于是判否 → 改去网上取预编译服务端程序，
// 而编译包明明就在手边。
//
// 判据来源与边界：
//   - 只看 go 与 gopath-mod 两件（与 CompileEnvPresent 同一口径，保持"该不该编译"这一件事
//     只有一处判据）；源码（server-src）缺不缺交给 buildenv.Ensure 兜 —— 它同样会优先用
//     整合包内那份，真缺才联网；
//   - 清单取**整合包自带的** tools\manifest.json（零网络）：断网时这是唯一能校验本地文件的
//     口径，也是"网络只补真正缺的"能成立的原因。整合包里没有这份清单 → 只能按"已解压"判；
//   - 校验是 size+sha256（整包读一遍哈希；只有分片时按名称顺序流式拼起来算哈希，不落盘）。
//     所以"盘上有个同名但内容不对的文件"不会被误判成可用 —— 那种情况会落到网络那条路。
//
// **只有显式动作**会问它：更新页的「更新到最新 / 切换 / 回退」与「编译服务端」按钮
// （见 cmd/launcher/syncbuild.go）。玩家路径（打开启动器 / 开始游戏 → internal/prebuilt.Ensure）
// 一个字都不问，继续永不编译。
func CompileEnvAvailable(root string) bool {
	if root == "" {
		return false
	}
	iv := Probe(root)
	if iv.HaveGo && iv.HaveModCache {
		return true // 已经解压好了（旧判据的形态：零下载、零解压）
	}
	// 还没解压：看随包的包文件能不能补齐缺的那几件。
	var need []string
	if !iv.HaveGo {
		need = append(need, GoPackage)
	}
	if !iv.HaveModCache {
		need = append(need, GopathPackage)
	}
	if len(need) == 0 {
		return true
	}
	m, err := toolchain.LoadLocalManifest(root)
	if err != nil {
		// 整合包里没有清单（普通玩家的形态）：无法校验本地文件 → 不能声称"可物化"。
		return false
	}
	return len(toolchain.LocalAvailableNames(root, m, need)) == 0
}

// ProgramRoute 是"源码刚同步完（或刚被判为程序/配置不一致）之后，把服务端程序弄到位"该走哪条路。
//
// 为什么要有它：这段判据以前写在 cmd/launcher/syncbuild.go 的 ensureServerProgram 里，
// 而那个包带一份要求提权的 rsrc.syso，测试二进制在普通权限下起不来 —— "环境在不在 → 走哪条路"
// 一直没有测试。判据挪到这里（与 decide.go 的既有口径同一处）之后，两种环境形态都能钉住。
type ProgramRoute int

const (
	// RouteCompile：编译环境可物化 ⇒ 按源码就地编译。
	//
	// 为什么优先它（业主 2026-10-05/06 口径）：源码刚换新，只有按**同一份源码**编出来的程序
	// 才必然认识新配置 —— 这是唯一能"修好"程序⇄配置这一对的动作。
	RouteCompile ProgramRoute = iota
	// RoutePrebuilt：物化不了（普通玩家）⇒ 按发布清单取回预编译程序，本机零编译。
	RoutePrebuilt
)

// DecideProgramRoute 是那条判据的**唯一实现**（cmd/launcher/syncbuild.go 的 ensureServerProgram 调它）。
//
// ⚠️ 走到 RoutePrebuilt 并不意味着"这一对一定匹配"：发布方的预编译程序可能比盘上的配置旧
// （2026-10-06 01:54/02:02 现场就是这种形态，而且重编也修不好 —— 配置比源码还新）。
// 所以调用方必须在"程序弄到位"之后用 check.ProfileMismatch 复核这一对，不一致就大声报出来，
// 绝不留"新配置 + 旧程序"的静默状态。
func DecideProgramRoute(root string) ProgramRoute {
	if CompileEnvAvailable(root) {
		return RouteCompile
	}
	return RoutePrebuilt
}
