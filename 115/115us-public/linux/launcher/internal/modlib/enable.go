package modlib

// 「启用」列的落点判定与写入（业主 2026-10-11：MOD 页改成热加载模式，并且客户端层也要真开关）。
//
// 这一档存在的原因：一个 mod 的"启不启用"在这套架构里**不是一件事**。
//
//	difficulty.rules 那类纯客户端 mod 的启停凭据是它的插件自己读的那把旗子（一份 JSON 的顶层键），
//	服务端启用清单里根本没有它的条目；odyssey.hardcore 那类两半都有；
//	newchar-kit 那类只有服务端半；只动资源层的 mod 两半都不认。
//
// 所以开关的落点必须由**数据**决定，而不是由界面猜：这一档把"这一行归谁管"算成 EnableScope，
// 写入按 scope 走，某一半读不出来就照实把开关收窄成只覆盖能覆盖的那一半。
// 界面对这一列只做两件事：画这枚开关、把这里给的句子显示出来。

import (
	"fmt"
	"path/filepath"
	"strings"

	"dfolauncher/internal/modkit"
)

// EnableScope 的取值（与 Mod.EnableScope 同域）。
const (
	EnableScopeServer = "server"
	EnableScopeClient = "client"
	EnableScopeBoth   = "both"
)

// joinEnableScope 把两半合成 scope。两半都有 ⇒ both：一次点击必须同时落两处，
// 否则界面上的"已停用"只说了半件事（服务端停了、客户端那半还在跑）。
func joinEnableScope(cur, add string) string {
	switch {
	case cur == "":
		return add
	case add == "":
		return cur
	case cur == add:
		return cur
	default:
		return EnableScopeBoth
	}
}

// clientEnableSpec 在 mod 库里按 id 找这个 mod 自己声明的客户端旗子。
//
// 认的是**库里的清单**，不是安装记录：注册表里的 ModRecord 不存清单正文，而旗子的位置与键名
// 是 mod 作者写的契约，跟着清单走才不会在"装完之后库里更新了清单"时拿着旧契约去改文件。
// 没有 client 层、没声明 enable、清单读不动 —— 一律 nil（这一半没有开关）。
func (s *Store) clientEnableSpec(id string) *modkit.ClientEnableSpec {
	if strings.TrimSpace(id) == "" {
		return nil
	}
	rels, err := s.scanModDirs()
	if err != nil {
		return nil
	}
	for _, rel := range rels {
		m, err := modkit.LoadPackage(filepath.Join(s.Dir, filepath.FromSlash(rel)), true)
		if err != nil || !strings.EqualFold(m.ID, id) {
			continue
		}
		if m.Layers.Client == nil {
			return nil
		}
		return m.Layers.Client.Enable
	}
	return nil
}

// EnablePlan 说清"这一行的开关到底要写哪几处"。
type EnablePlan struct {
	ID        string
	ModuleDir string // "" = 服务端清单不管这一行（纯客户端 / 只动资源层的 mod）
	ClientDir string
	// ClientEnable 是 mod 自己声明的旗子；nil = 客户端这一半没有可写的凭据。
	ClientEnable *modkit.ClientEnableSpec
	// NeedsRestart 为 true ⇒ 翻完至少有一半要重启对应进程（服务端或游戏）才与新状态一致。
	NeedsRestart bool
	// Scope 与列表里那一行同源（"" = 这一行根本不该有开关）。
	Scope string
}

// EnablePlanBy 按 mod id 定位开关落点。
//
// 与列表同一套判据：服务端半认 ListInstalledMods（清单里没有的 id 一律拒绝，
// 写进去就是一条僵尸记录），客户端半认库里的 enable 声明，并且**要求现场读得出来**——
// 旗子文件还没生成时给一枚开关，按下去只会失败，比不给更糟。
// 两半都没有 ⇒ 明确报错，绝不返回一个"调用成功但什么都没写"的结果。
func (s *Store) EnablePlanBy(id string) (EnablePlan, error) {
	plan := EnablePlan{ID: id, ClientDir: s.Client, ClientEnable: s.clientEnableSpec(id)}
	flagErr := ""
	if layout, err := modkit.ServerModsLayout(s.Root); err == nil {
		if installed, _, err := modkit.ListInstalledMods(layout.ModuleDir); err == nil {
			for _, e := range installed {
				if strings.EqualFold(e.ID, id) {
					plan.ModuleDir = layout.ModuleDir
					plan.Scope = joinEnableScope(plan.Scope, EnableScopeServer)
					break
				}
			}
		}
	}
	if plan.ClientEnable != nil {
		if _, err := modkit.GetClientFlag(plan.ClientDir, plan.ClientEnable); err != nil {
			flagErr = err.Error()
			plan.ClientEnable = nil
		} else {
			plan.NeedsRestart = plan.ClientEnable.Restart
			plan.Scope = joinEnableScope(plan.Scope, EnableScopeClient)
		}
	}
	if plan.Scope != "" {
		return plan, nil
	}
	if flagErr != "" {
		return plan, fmt.Errorf("%s 的客户端旗子现在写不了：%s", id, flagErr)
	}
	return plan, fmt.Errorf("%s 既不在服务端启用清单里，也没有声明客户端启用旗子："+
		"这一行没有可写的启停凭据", id)
}

// EnableWrite 是一次开关的实际落点。界面按它给的话显示，不自己猜写了哪几处。
type EnableWrite struct {
	ID           string
	Enabled      bool
	WroteServer  bool
	WroteClient  bool
	FlagSynced   bool
	NeedsRestart bool
	// RestartHint 是"这一半为什么要重启"的人话（来自 mod 声明的 note，没写就用通用说法）。
	RestartHint string
}

// SetEnabled 按 plan 写开关。
//
// 顺序是**先客户端旗子、后服务端清单**：旗子那一写才是会失败的（文件还没生成、键名不符、
// 现场不是合法 JSON）。先做它，失败时服务端清单保持原样，不会出现"清单说停了、旗子还开着"；
// 反过来（清单成功、旗子失败）只剩"玩家再点一次"这一条补救路。
func (s *Store) SetEnabled(plan EnablePlan, enabled bool, updatedBy string) (EnableWrite, error) {
	res := EnableWrite{ID: plan.ID, Enabled: enabled, NeedsRestart: plan.NeedsRestart}
	if plan.Scope == "" {
		return res, fmt.Errorf("%s 没有可写的启停凭据", plan.ID)
	}
	if spec := plan.ClientEnable; spec != nil {
		changed, err := modkit.SetClientFlag(plan.ClientDir, spec, enabled)
		if err != nil {
			return res, fmt.Errorf("写客户端旗子失败：%w", err)
		}
		res.WroteClient = true
		if spec.Restart {
			res.RestartHint = strings.TrimSpace(spec.Note)
			if res.RestartHint == "" {
				res.RestartHint = "插件在游戏启动时读这份旗子：重启游戏才与新状态一致"
			}
		}
		if changed {
			// 旗子文件如果是包内落位件，登记必须跟着改（否则卸载被逐字节比对拒掉、
			// 状态页报「现场被改动」）。不是落位件时这是空操作。
			synced, err := modkit.SyncFlagEntryHash(plan.ClientDir, plan.ID, spec)
			if err != nil {
				return res, fmt.Errorf("客户端旗子已改成 %v，但更新安装登记的哈希失败：%v —— "+
					"这一行的状态页可能把它报成现场被改动，卸载要强制；开关本身已经写进去了", enabled, err)
			}
			res.FlagSynced = synced
		}
	}
	if plan.ModuleDir != "" {
		if err := modkit.SetModEnabled(plan.ModuleDir, plan.ID, enabled, updatedBy); err != nil {
			if res.WroteClient {
				return res, fmt.Errorf("客户端旗子已改成 %v，但服务端启用清单没写成（%v）："+
					"这一行现在两半不一致，再点一次这个开关即可", enabled, err)
			}
			return res, err
		}
		res.WroteServer = true
	}
	return res, nil
}

// Describe 是给玩家看的一句话：这枚开关点下去**实际**落了哪几处、要不要重启。
func (w EnableWrite) Describe() string {
	what := "停用"
	if w.Enabled {
		what = "启用"
	}
	var parts []string
	if w.WroteServer {
		parts = append(parts, "服务端启用清单")
	}
	if w.WroteClient {
		parts = append(parts, "客户端旗子")
	}
	if len(parts) == 0 {
		return "什么都没写"
	}
	line := "已" + what + "（写入 " + strings.Join(parts, " + ") + "）"
	switch {
	case w.RestartHint != "":
		return line + "：" + w.RestartHint
	case w.WroteServer:
		return line + "：服务端每秒读一次清单，不用重启、不用重新编译"
	default:
		return line + "：插件按存盘即生效，不用重装"
	}
}
