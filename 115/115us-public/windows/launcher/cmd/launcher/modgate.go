package main

// modgate.go —— 「装了服务端层的 mod，但当前服务端程序里没有它」这条检查在两条路上的接法：
//
//	① 安装回报（cmd/launcher/modlib.go 的 runModOp）：把结论作为事实写进 OpResult；
//	② 起前闸门（game.start）：拒绝把会话拉起来撞服务端的 fail-closed 退出，改成让业主定过的那颗
//	  「编译并继续 / 取消」确认框。
//
// 两条路共用 internal/modlib 里那一份判据（ReportServerBinary → 与 MOD 列表「生效」列同一条），
// 这里只负责变成载荷与说话，**不自己发明第二套判定** —— 一旦分叉，实机表现就是
// "界面写着未生效、点开始游戏却直接放行"，或反过来把没问题的会话挡在门外。

import (
	"strings"

	"dfolauncher/internal/config"
	"dfolauncher/internal/modlib"
)

// modGateRPC 是「编译并继续」要点下去的那个 RPC（与更新页那颗「强制编译服务端」同一个后端）。
// 载荷里带上它，界面就不自己拼方法名（与 server.pairRepair 那条约定一致）。
const modGateRPC = "server.rebuild"

// modCompileGaps 判一次"当前服务端程序里缺哪几项"。
//
// 判据要读一遍服务端程序（30 MB 级，一次调用只读一遍），这是「开始游戏」路径上多出来的开销；
// 换来的是"绝不把会话起在一个必然 fail-closed 退出的树上"。
func modCompileGaps(root string) (modlib.ServerBinaryReport, error) {
	var rep modlib.ServerBinaryReport
	s, err := modlib.New(modlib.DefaultDir(root), config.ClientDir(root), root)
	if err != nil {
		return rep, err
	}
	return s.ReportServerBinary(nil)
}

// modGateIDs 把缺口的 id 串成日志里那一串（日志只列名字，判据与处置都在载荷里）。
func modGateIDs(gaps []modlib.CompileGap) string {
	names := make([]string, 0, len(gaps))
	for _, gap := range gaps {
		names = append(names, gap.ID)
	}
	return strings.Join(names, "、")
}

// modGatePayload 把缺口变成"要玩家决定"的载荷（界面据此弹「编译并继续 / 取消」）。
//
// 字段与「修复 / 取消」那颗框同一套口径：title / mods / summary / consequence 全是后端给的原话，
// rebuild 是点主按钮要调的那个 RPC（界面不自己拼方法名）。
func modGatePayload(rep *modlib.ServerBinaryReport) map[string]any {
	mods := make([]map[string]any, 0, len(rep.Gaps))
	for _, gap := range rep.Gaps {
		mods = append(mods, map[string]any{
			"id": gap.ID, "name": gap.Name, "note": gap.Note,
		})
	}
	return map[string]any{
		"needsDecision": true,
		"kind":          "mod-compile",
		"title":         "服务端程序里没有这些 mod",
		"mods":          mods,
		"summary":       modlib.GapSummary(rep.Gaps),
		"consequence": "服务端进程在启动时会因「mod 声明与注册不一致」（声明了却没注册）直接退出，" +
			"这是它自带的 fail-closed 守卫 —— 带着这份缺口启动，客户端只会停在连接界面。",
		"rebuild": modGateRPC,
		"where":   "start",
	}
}
