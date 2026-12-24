// Package startgate 是「开始游戏」之前的**端口闸门**：判断"现在这一秒能不能真的绑上
// 网关端口"，并在挡路的是"能证明属于本项目自己的残留"时先清掉、再复测。
//
// 为什么单独一个包，而不是写在 cmd/launcher 里：那份 main 包带着 rsrc.syso 里的
// `requestedExecutionLevel="highestAvailable"` 清单（probe 的 WFP 回环隔离需要管理员），
// 它的**测试二进制**在非管理员终端里根本起不来（CreateProcess 直接
// ERROR_ELEVATION_REQUIRED）—— 判定写在那里就等于永远测不到。闸门与它的注入点单独放一个包，
// 测试才真的跑得起来（这也是 cmd/launcher 至今没有测试文件的原因）。
//
// 分工：**分类与"哪些进程能清"全部由 internal/portguard 决定**（见 portguard.AutoCleanOwn），
// 本包只负责"什么时候咨询它、清完复测、界面该收到什么事件、日志怎么写"这一层接线。
package startgate

import (
	"fmt"
	"strings"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/portguard"
)

// 闸门的两处注入点：单测替换掉它们，既不依赖本机真实的端口占用，也不会真的去结束任何进程
// （默认实现见 internal/portguard）。
var (
	checkHook     = portguard.Check
	autoCleanHook = portguard.AutoCleanOwn
)

// Run 是闸门本体。
//
// 返回 nil = 网关端口可用，调用方继续拉起会话；返回 error = 挡住启动（原样交给玩家）。
// emit 把"是谁占着、能不能清"推给界面，界面据此弹「强制清理并继续」（事件名与载荷不变）。
//
// 为什么要有自动清理这一档（Fix 1，2026-10-05 现场日志 21:08:55~21:08:58）：上一轮停止留下的
// wireprobe-listenfix.exe（PID 26048）还占着网关端口时，玩家点「开始游戏」被这里挡住，
// 必须再点一次「强制清理并继续」才进得去 —— 挡路的明明是我们自己的残留，却让玩家替我们做决定。
// 业主因此授权：**只在这条路径上**免掉那次确认（v1.6.7 的规则不被推翻）。
//
// 边界（其余照旧）：
//   - 只有 portguard 能**证明**是本项目自己残留的占用者才会被自动清（外人、探测不到进程名的、
//     玩家自己开着的客户端一律不动手，见 portguard.AutoCleanOwn）；
//   - 自动清只做一次 reconcile，清完立刻复测；复测还挡着就照旧报「启动前校验未通过」
//     并把占用者清单推给界面 —— 绝不宣称一个没验证过的"已清干净"；
//   - 停止页那条「强制清理」确认流程一个字都没改。
func Run(root string, log *logbus.Bus, emit func(string, any)) error {
	rep := checkHook(root)
	if rep.BlockedNow() {
		if cleaned, acted := autoCleanHook(root); acted {
			if len(cleaned.Killed) > 0 && log != nil {
				log.OK("启动前清理本项目残留进程 PID %v", cleaned.Killed)
			}
			if len(cleaned.Failed) > 0 && log != nil {
				log.Warn("启动前清理：有 %d 个残留进程没能结束：%s",
					len(cleaned.Failed), strings.Join(cleaned.Failed, "、"))
			}
			rep = cleaned
		}
	}
	if rep.BlockedNow() {
		hint := portguard.CleanupHint(root, rep)
		if log != nil {
			log.Error("启动前校验未通过：%s", rep.Summary)
			log.Error("%s", hint)
		}
		if emit != nil {
			// 结构化阻塞信息：界面据此弹「强制清理并继续」的确认框（同一条结论也写进日志）。
			emit("game.portBlocked", map[string]any{
				"where":  "start",
				"report": rep,
				"hint":   hint,
			})
		}
		return fmt.Errorf("启动前校验未通过：%s", rep.Summary)
	}
	if len(rep.Leftovers) > 0 && log != nil {
		// 没占端口但有自己人的残留：同样报出来（它可能马上就绑上端口）。
		log.Warn("启动前校验：%s", rep.Summary)
	}
	return nil
}
