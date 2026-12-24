package modkit

import (
	"fmt"
	"os"
	"path/filepath"
	"strings"
)

// UninstallOptions 是四层卸载的选项。
type UninstallOptions struct {
	// DryRun 只报告会做什么，不动盘。
	DryRun bool
	// Root 是启动器根或服务端模块根（server 层要用）。
	Root string
	// Force 在"现场被第三方改动"时也强行还原。默认 false：保留现场并拒绝，
	// 因为那种情况下还原会把别人的改动一起抹掉。
	Force bool
	// Emit 是进度回调（可为 nil）。
	Emit func(string)
}

func (o *UninstallOptions) emit(msg string) {
	if o != nil && o.Emit != nil && msg != "" {
		o.Emit(msg)
	}
}

// LayerUninstallResult 是四层卸载的结果。
type LayerUninstallResult struct {
	ModID    string
	Restored int
	Removed  int
	Skipped  int
	Lines    []string
	// emit 见 LayerResult.emit：line() 必须**实时**投递，否则卸载 726 MB 的
	// Script.pvf 时界面会长时间一行不出，看起来像卡死。
	emit func(string)
}

func (r *LayerUninstallResult) line(format string, args ...any) {
	msg := fmt.Sprintf(format, args...)
	r.Lines = append(r.Lines, msg)
	if r.emit != nil {
		r.emit(msg)
	}
}

// UninstallLayers 按注册表逐条还原一个四层 mod，顺序与安装相反
// （resource → client → pvf → server），最后处理服务端层的源码目录与 import 清单。
//
// 还原门槛沿用既有语义：现场必须是"我们装的状态"或"本来就是原状"，否则保留现场并拒绝；
// Force=true 时才强行用备份还原。
func UninstallLayers(client, modID string, opts *UninstallOptions) (*LayerUninstallResult, error) {
	if opts == nil {
		opts = &UninstallOptions{}
	}
	res := &LayerUninstallResult{ModID: modID, emit: opts.emit}
	operation.Lock()
	defer operation.Unlock()

	if !opts.DryRun && len(findClientProcesses()) > 0 {
		return res, fmt.Errorf("客户端（DFO.exe）正在运行：请先退出游戏再卸载 mod")
	}
	reg, err := LoadRegistry(client)
	if err != nil {
		return res, err
	}
	rec := reg.find(modID)
	if rec == nil {
		return res, fmt.Errorf("mod %s 尚未通过 modkit 安装", modID)
	}
	if blocker := findDependent(reg, modID); blocker != "" {
		return res, fmt.Errorf("mod %s 被 %s 依赖，请先卸载 %s", modID, blocker, blocker)
	}

	if opts.DryRun {
		for i := len(rec.Entries) - 1; i >= 0; i-- {
			e := rec.Entries[i]
			if e.Target == "" {
				continue
			}
			res.line("将还原：%s（%s）", e.Target, e.Kind)
		}
		if hasServerPackage(rec) {
			res.line("将删除服务端 mod 源码目录并重写 mods/%s", serverModsGenFile)
		}
		if hasRewardScripts(rec) {
			res.line("将保留服务端规则脚本（%s/，不随卸载删除：它就地变成手工脚本；"+
				"要删请到「Lua 规则脚本」面板删）", ServerModsDir)
		}
		return res, nil
	}

	// 逆序还原；服务端层条目放到最后（它要先保证其它层的现场已经处理完）。
	serverEntries := make([]Entry, 0, 1)
	for i := len(rec.Entries) - 1; i >= 0; i-- {
		e := rec.Entries[i]
		if e.Target == "" {
			continue
		}
		if strings.HasPrefix(e.Kind, "server.") {
			serverEntries = append(serverEntries, e)
			continue
		}
		cur, _, err := FileSHA256(filepath.Join(client, filepath.FromSlash(e.Target)))
		if err != nil {
			return res, err
		}
		if !opts.Force && cur != "" && e.InstalledSHA256 != "" &&
			!strings.EqualFold(cur, e.InstalledSHA256) && !strings.EqualFold(cur, e.OriginalSHA256) {
			res.Skipped++
			res.line("保留现场（被第三方改动，未还原）：%s（现场 %s）", e.Target, short(cur))
			appendAudit(client, modID, "uninstall.skip", e.Target, "现场被第三方改动")
			continue
		}
		// 先把"要做什么"实时发出去：726 MB 级的整档还原在这里会花几十秒。
		res.line("正在还原：%s（%s）…", e.Target, e.Kind)
		if err := revertEntry(client, modID, &e); err != nil {
			return res, fmt.Errorf("还原 %s：%w", e.Target, err)
		}
		if e.OriginalSHA256 == "" {
			res.Removed++
			res.line("已删除（原本不存在）：%s", e.Target)
		} else {
			res.Restored++
			res.line("已还原：%s（%s）", e.Target, e.Kind)
		}
		appendAudit(client, modID, "uninstall."+e.Kind, e.Target, "")
	}

	// 服务端层：规则脚本只摘注册表条目（**不删文件**，2026-10-06 业主定调），
	// 源码目录整目录撤 + 重写 import 清单。后者先确认现场确实是本 mod 落的位。
	for i := range serverEntries {
		e := serverEntries[i]
		if e.Kind == KindServerScript {
			removed, skipped, line, err := removeRewardScriptEntry(opts.Root, &e, opts.Force)
			if line != "" {
				res.line("%s", line)
			}
			if skipped {
				res.Skipped++
			}
			if removed {
				res.Removed++
			}
			if err != nil {
				return res, err
			}
			continue
		}
		rem, err := removeServerLayerSource(opts.Root, modID)
		for _, l := range rem.Lines {
			res.line("%s", l)
		}
		if rem.Skipped {
			res.Skipped++
		}
		if rem.Removed {
			res.Removed++
		}
		if err != nil {
			return res, err
		}
	}

	if err := RemoveModRecord(client, modID); err != nil {
		return res, err
	}
	_ = os.RemoveAll(backupRoot(client, modID))
	_ = os.RemoveAll(workRoot(client, modID))
	appendAudit(client, modID, "uninstall.done", "",
		fmt.Sprintf("restored=%d removed=%d skipped=%d", res.Restored, res.Removed, res.Skipped))
	res.line("卸载完成：还原 %d / 删除 %d / 保留现场 %d", res.Restored, res.Removed, res.Skipped)
	if hasServerPackage(rec) {
		res.line("提示：服务端 mod 已从源码移除，请重新编译服务端二进制才会生效。")
	}
	if hasRewardScripts(rec) {
		res.line("提示：规则脚本已保留为手工脚本（mods/），要删请到「Lua 规则脚本」面板删；" +
			"它们下次启动服务端时照旧生效（不需要重新编译）。")
	}
	return res, nil
}

// removeRewardScriptEntry 让一份由本 mod 落位的规则脚本退场（**用户卸载**路径）。
//
// 2026-10-06 业主定调：卸载 mod **不删脚本** —— 脚本留在原地变成"手工脚本"，这里只负责
// 摘掉注册表条目并回报一句说明（原话：「卸载 mod 不应该影响脚本」）。
// 所以 opts.Force（强制卸载）也不改这一条：用户要的是"卸载不影响脚本"，
// 被改动过的、没改动过的都留着。真要删就由操作者到「Lua 规则脚本」面板删。
//
// root 是**启动器根**：脚本目录就在它下面的 mods/，不再需要解析服务端模块目录
// （因此也不会再出现"找不到模块目录 ⇒ 计一次保留现场"那条假跳过）。
//
// 返回 (是否删掉, 是否保留现场, 要展示给操作者的一行, error)。
func removeRewardScriptEntry(root string, e *Entry, force bool) (removed, skipped bool, line string, err error) {
	removed, note, derr := dropRewardScript(root, e.Target, e.InstalledSHA256, force, rewardScriptDropKeepManual)
	if derr != nil {
		return false, false, "", derr
	}
	switch {
	case note != "":
		// 保留是**正常结局**（业主要的就是这个），不是"跳过还原"，所以不计 skipped。
		return false, false, note, nil
	case removed:
		return true, false, fmt.Sprintf("已删除规则脚本：%s", e.Target), nil
	default:
		return false, false, fmt.Sprintf("规则脚本已不在盘上（无需处理）：%s", e.Target), nil
	}
}

// hasServerPackage 报告记录里有没有"服务端 Go 包"这一条（决定要不要提示重编译）。
func hasServerPackage(rec *ModRecord) bool {
	if rec == nil {
		return false
	}
	for _, e := range rec.Entries {
		if e.Kind == "server.package" {
			return true
		}
	}
	return false
}

// hasRewardScripts 报告记录里有没有落盘规则脚本这一条。
func hasRewardScripts(rec *ModRecord) bool {
	if rec == nil {
		return false
	}
	for _, e := range rec.Entries {
		if e.Kind == KindServerScript {
			return true
		}
	}
	return false
}

// serverLayerRemoval 是一次"服务端层退场"的结果（供调用方打印与计分）。
type serverLayerRemoval struct {
	Lines   []string // 要原样展示给操作者的输出
	Removed bool     // 是否真的删掉了源码目录
	Skipped bool     // 是否因属主不符 / 找不到模块目录而跳过
}

// removeServerLayerSource 删除某 mod 的服务端源码目录并重写 import 清单。
//
// 归属确认沿用安装时写的来源标记：标记指向**别的** mod id 时不动手
// （宁可留下一个目录让操作者手工判断，也不删别人的源码）。
// 找不到服务端模块目录时不报错、只记一行"跳过"——与卸载既有语义一致
// （客户端层已经处理完了，不该因为定位不到模块目录就整体失败）。
func removeServerLayerSource(root, modID string) (serverLayerRemoval, error) {
	var out serverLayerRemoval
	moduleDir, err := serverModuleDirFor(root)
	if err != nil {
		out.Skipped = true
		out.Lines = append(out.Lines, fmt.Sprintf("警告：找不到服务端模块目录，跳过服务端层清理（%v）", err))
		return out, nil
	}
	dir := serverModDir(moduleDir, modID)
	if owner := serverModOwner(moduleDir, modID); owner != "" && owner != modID {
		out.Skipped = true
		out.Lines = append(out.Lines, fmt.Sprintf("警告：服务端 mod 目录的属主是 %s，不是 %s，跳过删除", owner, modID))
		return out, nil
	}
	if st, statErr := os.Stat(dir); statErr == nil && st.IsDir() {
		if err := removeTree(dir); err != nil {
			return out, fmt.Errorf("删除服务端 mod 源码失败：%w", err)
		}
		removeEmptyDirsUnder(filepath.Join(moduleDir, ServerModsDir))
		out.Removed = true
		out.Lines = append(out.Lines, fmt.Sprintf("已删除服务端 mod 源码：%s", relToModule(moduleDir, dir)))
	}
	ids, err := installedServerModIDs(moduleDir)
	if err == nil {
		if changed, genErr := rewriteServerModsGen(moduleDir, ids); genErr != nil {
			return out, genErr
		} else if changed {
			out.Lines = append(out.Lines, fmt.Sprintf("已重写 mods/%s（剩余 %d 个 mod）", serverModsGenFile, len(ids)))
		}
	}
	return out, nil
}

// ServerSourcePurge 是一次"只清服务端源码残留"的结果。
type ServerSourcePurge struct {
	ModID   string
	Lines   []string
	Removed bool
	Skipped bool
}

// PurgeServerSource 撤掉某 mod 的服务端源码目录并重写 mods 的 import 清单。
//
// 它服务的正是那一类**卡死的残留**：服务端模块里有 `<模块>/mods/<id>/`，
// 客户端注册表里却没有这个 id 的安装记录。面板按"服务端源码已落位"把它显示成已装，
// 玩家点卸载，UninstallLayers 又用 `mod X 尚未通过 modkit 安装` 顶回来 ——
// 装不了也卸不掉，只能手工删目录。成因不止一种：注册表被清掉/客户端目录换过、
// 外部工具或 CLI 落的位、安装半途中断留下的源码，都会走到这个状态。
//
// **只动服务端源码**：注册表里没有条目就等于没有还原凭据（每项改动当初存的原样备份
// 都挂在那个 id 下面，没有记录就不知道该还原成什么），客户端现场一个字节都不能自己猜。
// 清完要不要重编译服务端由调用方提示。
func PurgeServerSource(root, modID string) (*ServerSourcePurge, error) {
	modID = strings.TrimSpace(modID)
	if modID == "" {
		return nil, fmt.Errorf("mod id 为空，没法定位服务端源码目录")
	}
	operation.Lock()
	defer operation.Unlock()

	out := &ServerSourcePurge{ModID: modID}
	rem, err := removeServerLayerSource(root, modID)
	out.Lines = append(out.Lines, rem.Lines...)
	out.Removed = rem.Removed
	out.Skipped = rem.Skipped
	if err != nil {
		return out, err
	}
	if !rem.Removed && !rem.Skipped {
		out.Lines = append(out.Lines, "服务端源码目录不在盘上（没有东西要清）")
	}
	return out, nil
}

// hasServerLayer 报告注册表记录里是否有服务端层。
func hasServerLayer(rec *ModRecord) bool {
	if rec == nil {
		return false
	}
	for _, l := range rec.Layers {
		if l == LayerServer {
			return true
		}
	}
	for _, e := range rec.Entries {
		if strings.HasPrefix(e.Kind, "server.") {
			return true
		}
	}
	return false
}

// LoadManifestLegacy 读一份旧的 schema 1 扁平清单（供 migrate 使用）。
func LoadManifestLegacy(path string) (*Manifest, error) { return LoadManifest(path) }
