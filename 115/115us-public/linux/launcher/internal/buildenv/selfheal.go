// selfheal.go —— 编译失败之后的**自我修复**（业主 2026-10-06：
// 「针对编译失败增加删除错误文件的自我修复能力」）。
//
// 这一层只做一件事：把"引擎能**证明**该退场的文件"删掉，然后让调用方（build.go 的 Build）
// 自动重编一次。判据一律是"文件自己声明自己"或"这个形态只由启动器产生"，不做任何推测 ——
// 删玩家的源码、删 mod 的内容、删别人手写的文件都不在这一层的能力范围里（见每一条的注释）。
//
// 四类动作，各自都有独立的、可单独测试的判据：
//
//	① 编译残骸：受管目录里的 `*.part` / `*.building` / `*.old` / `*.bak` / `*~`
//	   （上一次跑到一半留下的半成品；**不碰** `*.previous-<时间戳>` 那种回滚锚点）——
//	   见 internal/resources.CleanBuildResidue；
//	② 本地补齐件：go 报"重复定义"、且被点名的文件**自己带 gap-filler 标记**（上游把定义发下来
//	   之后它们就该退场）—— 见 internal/serverbuild.RemoveGapFillers；
//	③ 半截产物：本次编译留下的 0 字节候选/编排 CLI（写了一半就断了，不是任何东西的备份）；
//	④ mod 加载器：按 mods/ 目录现状重算（import 着已经不存在的 mod 时，go 会报
//	   `package … is not in std`，整个服务端编不出来）—— 见 modkit.SyncServerModsGen。
//
// 只在**编译器真的跑过并失败**之后调用（build.go 里那一处）：编译前的闸门（环境没备齐、
// 目标被占用、源码缺命令目录）失败时一个字节都不该动 —— 那些失败与"盘上有坏文件"无关。
package buildenv

import (
	"os"
	"path/filepath"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/modkit"
	"dfolauncher/internal/resources"
	"dfolauncher/internal/serverbuild"
)

// selfHealAfterFailure 在编译失败之后删掉该退场的文件；返回**是否真的改动了盘**。
//
// 返回值的含义就是"要不要重编一次"：没改动就说明盘上那份状态与刚才失败时一模一样，
// 再编一次只会得到同一句报错，白等一次编译时间（大整合包里那是几分钟）。
//
// goOut 是刚才那颗 go 的逐行输出（可为空）：判断"哪份本地补齐件该退场"要靠它的原话。
func selfHealAfterFailure(root string, log *logbus.Bus, goOut string) bool {
	if root == "" {
		return false
	}
	changed := false

	// ① 编译残骸（半成品文件）：形态判据与"清理老旧资源"同源，只是**不动回滚锚点**。
	if res := resources.CleanBuildResidue(root, log); len(res.Removed) > 0 {
		changed = true
		if log != nil {
			log.Info("自修复：清掉 %d 个编译残骸（释放 %s），下一次编译不会被半成品绊住",
				len(res.Removed), resources.HumanMB(res.Freed))
		}
	}

	// ② 本地补齐件：上游把定义发下来之后，这些带 gap-filler 标记的文件会让 go 报"重复定义"。
	//    只删 go 自己点名、且文件头带标记词的那几份（判据在 serverbuild 里，可单测）。
	//    注意传的是**服务端模块根**（判据按模块根解析相对路径），不是启动器根。
	moduleDir := serverbuild.ModuleDir(root)
	if removed, err := serverbuild.RemoveGapFillers(moduleDir, goOut); err != nil {
		if log != nil {
			log.Warn("自修复：撤掉本地补齐件失败（现场保留，请人工核对）：%v", err)
		}
	} else if len(removed) > 0 {
		changed = true
		if log != nil {
			log.Warn("自修复：已撤掉 %d 份本地补齐件（上游已经把定义发下来了，它们该退场）：%v",
				len(removed), removed)
		}
	}

	// ③ 半截产物：0 字节的候选 / 编排 CLI 是"写了一半就断了"的东西，既不是程序也不是备份。
	//    刻意**不碰**已发布的 PVF 直读程序：它可能是上一轮成功编出来、玩家正在用的那一份
	//    （被安全软件清零成 0 字节时也不该由这里悄悄删掉 —— 那条路有 prebuilt/配对修复兜着）。
	for _, p := range []string{serverbuild.CandidatePath(root), CLIExePath(root)} {
		st, err := os.Stat(p)
		if err != nil || st.IsDir() || st.Size() != 0 {
			continue
		}
		if rmErr := os.Remove(p); rmErr != nil {
			if log != nil {
				log.Warn("自修复：删掉 0 字节的 %s 失败：%v", filepath.Base(p), rmErr)
			}
			continue
		}
		changed = true
		if log != nil {
			log.Warn("自修复：已删掉 0 字节的半截产物 %s", filepath.Base(p))
		}
	}

	// ④ mod 加载器按 mods/ 现状重算：它 import 着已经不存在的包时，go 会报
	//    `package … is not in std`（2026-10-06 现场），整个服务端都编不出来。
	//    编译前已经算过一次，这里是"失败之后再确认一次"——幂等，没变就不算改动。
	if moduleDir != "" {
		if done, err := modkit.SyncServerModsGen(moduleDir); err != nil {
			if log != nil {
				log.Warn("自修复：重算 mod 加载器失败（按盘上那份继续）：%v", err)
			}
		} else if done {
			changed = true
			if log != nil {
				log.Warn("自修复：已按 mods/ 目录现状重写 mod 加载器（mods/zz_mods_gen.go）")
			}
		}
	}

	return changed
}
