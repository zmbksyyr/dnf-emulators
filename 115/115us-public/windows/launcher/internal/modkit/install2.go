package modkit

import (
	"context"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"time"
)

// LayerOptions 是四层安装的选项。
type LayerOptions struct {
	// DryRun 只求解与报告，绝不动盘（含不跑脚本、不编译）。
	DryRun bool
	// PwshPath 是 pwsh 7 可执行文件；为空时由引擎探测。
	PwshPath string
	// TimeoutMin 是单个脚本步骤的超时（分钟），0 用默认 120。
	TimeoutMin int
	// Root 是启动器根或服务端模块根，server 层用它定位 Go 模块。
	Root string
	// SkipVerifyBuild 跳过"落位后先编译一次"的静态验证。
	// 只在操作者明确知道自己在干什么时使用；默认必须验证。
	SkipVerifyBuild bool
	// Emit 是进度回调（可为 nil）。
	Emit func(string)
}

func (o *LayerOptions) emit(msg string) {
	if o != nil && o.Emit != nil && msg != "" {
		o.Emit(msg)
	}
}

func (o *LayerOptions) timeout() time.Duration {
	if o == nil || o.TimeoutMin <= 0 {
		return 120 * time.Minute
	}
	return time.Duration(o.TimeoutMin) * time.Minute
}

// LayerResult 是四层安装的结果。
type LayerResult struct {
	ModID    string
	Applied  int
	Skipped  int
	Rebuilt  bool
	Recompil bool // 是否因为 server 层而需要/已重新编译服务端
	Lines    []string
	// emit 是逐行进度的出口（可为 nil）。
	//
	// line() 除了攒进 Lines，还要**实时**发出去：从前只攒不发，于是不含脚本的层
	// （resource / pvf）在整个安装期间界面一行都不出现 —— 而这几层恰恰最慢
	//（pvf 片段树要剥壳 + 重写 + 加壳 726 MB 的 Script.pvf，几十秒）。
	// 玩家看到的就是"点了没反应"，与真正的卡死无法区分。
	emit func(string)
}

func (r *LayerResult) line(format string, args ...any) {
	msg := fmt.Sprintf(format, args...)
	r.Lines = append(r.Lines, msg)
	if r.emit != nil {
		r.emit(msg)
	}
}

// warn 记一行"不阻断、但操作者必须看到"的提示。
//
// 2026-10-06「去除 hash 校验」之后，所有"从前会拒绝安装、现在放行"的判据都必须走这里：
// 放行不等于假装没发生 —— 声明与实际不符要如实写在计划/安装输出里，玩家与排查者
// 都该能在同一份输出里看到"哪一条哈希没对上、引擎为什么还是装了"。
func (r *LayerResult) warn(format string, args ...any) {
	r.line("警告："+format, args...)
}

// InstallLayers 是四层 mod 的安装入口（**全有或全无**）。
//
// 顺序刻意固定为 server → pvf → client → resource：
//  1. 先把服务端层定下来（它最可能失败，且失败了就没必要动客户端）；
//  2. pvf 依赖客户端现役归档；
//  3. resource 最重，放最后。
//
// 任何一步失败 → 回滚本次已经落地的部分（按注册表条目逆序还原）→ 返回错误。
// 已经存在的、属于本 mod 的旧条目不会被回滚流程误删（回滚只处理本次新增的）。
func InstallLayers(client string, m *Manifest2, opts *LayerOptions) (*LayerResult, error) {
	if m == nil {
		return nil, fmt.Errorf("清单为空")
	}
	if opts == nil {
		opts = &LayerOptions{}
	}
	res := &LayerResult{ModID: m.ID, emit: opts.emit}

	reg, err := LoadRegistry(client)
	if err != nil {
		return nil, err
	}
	plan, err := BuildLayerPlanWithOptions(m, client, reg, opts.Root, opts.PwshPath)
	if err != nil {
		return nil, err
	}
	// 依赖硬门禁（业主 2026-10-06）：与下面 plan.Conflicts 同一段、同样在**写盘之前**。
	//
	// 为什么要在计划之外单独判一次：计划里那条 `依赖未安装：%s` 只说"缺"，不说**怎么办**，
	// 也看不见"依赖装了但被 enabled.json 禁用"这种同样不生效的情形。这里给出可执行的两句话，
	// 并让界面日志（res.line）与错误通道里都能看到。
	if depErr := requiresGate(m, reg, opts.Root, res); depErr != nil {
		for _, l := range plan.Format() {
			res.line("%s", l)
		}
		return res, depErr
	}
	// 宿主硬门禁（业主 2026-10-07）：与 require 门禁、plan.Blocked() **同一层**，同样在写盘之前。
	//
	// 为什么要有它：玩家的服务端程序可能根本没有 mod 宿主（发布包就曾经如此），此时装 server 层
	// mod 是"装成功、编成功、什么也没发生"——最难查的静默失败。判据与误报风险见 modhost.go。
	// 只对声明了 server 层的 mod 生效；源码有宿主、只是产物旧 ⇒ 只提示"装完要编译"，不阻断。
	if hostErr := hostGate(m, opts.Root, res); hostErr != nil {
		for _, l := range plan.Format() {
			res.line("%s", l)
		}
		return res, hostErr
	}
	if plan.Blocked() {
		for _, l := range plan.Format() {
			res.line("%s", l)
		}
		return res, fmt.Errorf("计划被阻断：%s", strings.Join(plan.Conflicts, "；"))
	}
	// 需要写客户端文件时，游戏必须退出（dry-run 除外）——这是既有硬门，四层同样适用。
	if !opts.DryRun && needsClientWrite(m) && len(findClientProcesses()) > 0 {
		return res, fmt.Errorf("客户端（DFO.exe）正在运行：请先退出游戏再安装 mod")
	}
	if plan.Rebuild && !opts.DryRun && !opts.SkipVerifyBuild && !goToolchainAvailable() {
		return res, fmt.Errorf("本 mod 声明了 server 层的 Go 钩子，需要就地编译服务端，但找不到 Go 工具链（%s）",
			goToolchainHint())
	}

	for _, l := range plan.Format() {
		res.line("%s", l)
	}
	if opts.DryRun {
		res.line("（dry-run：没有改动任何文件）")
		return res, nil
	}

	// 升级（同 id、清单指纹不同）：**先把旧条目按备份还原，再按新清单重放**。
	//
	// 为什么必须先还原、而不能让各层就地覆盖：
	//   - file.add 的语义是"新增不允许覆盖"，file.replace 要求目标先存在，
	//     exe.patch 的现场凭据（原样还原备份）——三者都只有在旧版本先退场后才成立；
	//   - 旧版本落位过、新版本不再声明的条目也必须跟着退场，否则卸载会漏还原。
	// 还原失败（现场被第三方改动等）→ 整次升级拒绝，绝不带着半边旧状态继续装。
	upgrading := false
	var prevRec *ModRecord
	hadRecord := false
	if rec := reg.find(m.ID); rec != nil {
		hadRecord = true
		if isUpgrade(rec, m) {
			upgrading, prevRec = true, rec
		}
	}

	// 本次已落地的条目，失败时按逆序回滚。
	var done []Entry

	rollback := func(cause error) (*LayerResult, error) {
		res.line("安装失败，开始回滚本次已落地的 %d 个条目……", len(done))
		for i := len(done) - 1; i >= 0; i-- {
			if rbErr := revertEntry(client, m.ID, &done[i]); rbErr != nil {
				res.line("  回滚条目 %s 失败：%v（现场保留，请人工核对）", done[i].Target, rbErr)
			}
		}
		pruneServerModIfEmpty(opts.Root, m.ID)
		if m.Layers.Server != nil {
			// 服务端层已经落过位（或落了一半）：按来源标记撤掉整个源码目录，
			// 撤掉本次落位的规则脚本，并重写 import 清单。
			rollbackServerLayer(client, opts.Root, m.ID, res)
		}
		// 注册表收尾（两种情形都要摘掉记录）：
		//   - **升级**：旧版本已经退场，不能留一条没有落位状态的记录；
		//   - **全新安装失败**：本次的条目是逐层即时写进注册表的（先写注册表再动现场），
		//     文件已按备份还原，但那些条目还留在记录里 —— 会把"没装成的 mod"显示成已装。
		// 只有"同版本重装失败"要**保留**记录：那时盘上还有上一次装好的落位，
		// 摘掉记录反而把真正的已装状态一起丢了。
		if upgrading || !hadRecord {
			if rmErr := RemoveModRecord(client, m.ID); rmErr != nil {
				res.line("  清理注册表记录失败：%v（请人工核对）", rmErr)
			}
		}
		return res, cause
	}

	if upgrading {
		res.line("升级：已装 version %s，清单指纹不同——先按备份还原旧条目，再重放新内容", prevRec.Version)
		if err := revertForUpgrade(client, m, prevRec, res); err != nil {
			return res, err
		}
		// 旧凭据已经消费完：清空记录里的条目，免得收尾快照把过期条目并回来。
		if err := dropModEntries(client, m.ID); err != nil {
			return res, err
		}
		// 新版本不再声明 server 层、旧版本装过：把旧源码目录与旧规则脚本都撤掉，
		// 否则源码会继续被 import 进服务端、脚本会继续在下次启动时生效
		//（"卸载了一半"最难查）。
		if m.Layers.Server == nil && hasServerLayer(prevRec) {
			rem, err := removeServerLayerSource(opts.Root, m.ID)
			for _, l := range rem.Lines {
				res.line("%s", l)
			}
			if err != nil {
				return res, fmt.Errorf("升级：清理旧的服务端层失败：%w", err)
			}
			if err := removeRewardScriptsOfRecord(opts.Root, prevRec, res); err != nil {
				return res, fmt.Errorf("升级：清理旧的规则脚本失败：%w", err)
			}
		}
	}

	// —— 1) server 层 ——
	if m.Layers.Server != nil {
		entries, err := applyServerLayer(client, m, opts, prevRec, res)
		// **先把已落地的条目算进 done，再看 err**：层契约是"返回本层已成功落地的条目 + error"，
		// 也就是 error 非 nil 时 entries 里可能已经有改动落盘了（一个层可以有多条动作）。
		// 从前这里把 entries 丢掉、只回滚 done —— 于是一旦某层"第一条成功、第二条失败"，
		// 第一条的改动**永远不会被还原**（2026-10-07 实测：npk.entries 第二条条目不存在时，
		// 归档被留在半改状态、注册表还留着记录；pvf 层更糟 —— Script.pvf 换掉了、sk.dat 失败）。
		// revertEntry 对 server.* 条目是 no-op（服务端层由 rollbackServerLayer 另行处理），
		// 所以统一 append 不会造成重复处理。
		done = append(done, entries...)
		if err != nil {
			return rollback(err)
		}
	}

	// —— 2) pvf 层 ——
	if m.Layers.PVF != nil {
		entries, err := applyPVFLayer(client, m, reg, opts, res)
		done = append(done, entries...)
		if err != nil {
			return rollback(err)
		}
	}

	// —— 3) client 层 ——
	if m.Layers.Client != nil {
		entries, err := applyClientLayer(client, m, opts, res)
		done = append(done, entries...)
		if err != nil {
			return rollback(err)
		}
	}

	// —— 4) resource 层 ——
	if m.Layers.Resource != nil {
		entries, err := applyResourceLayer(client, m, opts, res)
		done = append(done, entries...)
		if err != nil {
			return rollback(err)
		}
	}

	// —— 注册表落盘（先于"宣布成功"；条目在每一步里已即时写过，这里做最终快照）——
	rec := ModRecord{
		ID:               m.ID,
		Name:             m.Name,
		Version:          m.Version,
		ManifestSHA256:   m.manifestSHA(),
		SourceRoot:       m.PackagePath(),
		PackageSHA256:    m.PackageSHA(),
		Schema:           Schema2,
		Layers:           m.Layers.Present(),
		InstalledAt:      time.Now().Format(time.RFC3339),
		RequiresSnapshot: append([]string(nil), m.Requires...),
		Entries:          done,
	}
	if err := upsertModRecord(client, rec); err != nil {
		return rollback(err)
	}
	res.Applied, res.Skipped, _ = plan.Counts()

	// server 层落地后：静态验证（编译一次），失败即回滚。
	//
	// 只有声明了 **Go 钩子** 才需要这一步：Lua 规则脚本是服务端启动时读盘的，
	// 既不参与编译，也不该让"只带一条规则"的 mod 白等一次 go build。
	if m.Layers.Server != nil && len(m.Layers.Server.Hooks) > 0 && !opts.SkipVerifyBuild {
		ids, err := installedServerModIDsOrError(opts.Root)
		if err != nil {
			return rollback(err)
		}
		if err := verifyServerBuilds(opts.Root, ids, opts, res); err != nil {
			return rollback(err)
		}
		res.Recompil = true
	}
	res.line("安装完成：%d 步执行 / %d 步已就绪", res.Applied, res.Skipped)
	if res.Recompil {
		res.line("server 层已生效于源码；请用启动器（或 server/Build-Server.ps1）重新编译服务端二进制。")
	} else if m.Layers.Server != nil && len(m.Layers.Server.Scripts) > 0 {
		res.line("规则脚本已落位：**重启服务端**即生效（不需要重新编译二进制）。")
	}
	appendAudit(client, m.ID, "install", "", fmt.Sprintf("layers=%s applied=%d",
		strings.Join(m.Layers.Present(), ","), res.Applied))
	return res, nil
}

// ---------------------------------------------------------------------------
// 依赖硬门禁（安装前）
// ---------------------------------------------------------------------------

// requiresGate 逐个检查清单的 requires，**在写盘之前**拒绝装不上的依赖关系。
//
// 业主 2026-10-06 定调：requires 是**硬门禁**（不是提示）。三种结局：
//   - 依赖没装                  → 「缺少依赖 mod：X（请先安装它）」；
//   - 依赖装了、但在 mods/enabled.json 的禁用列表里
//     → 「依赖 mod X 当前被禁用：请先在 MOD 列表里启用它」；
//   - 依赖是自己（`m.ID`，不分大小写）→ **忽略** —— 别把自己判成缺依赖。
//
// 口径与仓库既有的依赖检查一致（registry.find / modkit.go:150 requiresInstalled），
// id 比较一律 strings.EqualFold（NTFS 与 mod id 都不区分大小写）。
//
// 只对**安装**生效：卸载走 uninstall 那一侧；**升级**照常放行 —— 同 id 已装时
// 依赖方本来就在注册表里，而"同 id 依赖自己"这条已被上面那句忽略掉。
//
// 边界（老实说）：这里只忽略**直接写着自己**的那一条，不去解整条依赖图上的环 ——
// 循环依赖里"对方没装"是真实的缺依赖，照拒（要放行就得把整批一起装，那是 modlib
// 批量安装那一层的顺序问题，不在本函数的判据里）。
//
// 失败时同时 res.line 写一条（界面日志里要能看到），并返回一个带「计划被阻断：」前缀的
// error —— 前缀让界面把这一步显示成「被阻断」而不是泛泛的「失败」，也保住
// modlib 的 isBlockedMessage 判据。
func requiresGate(m *Manifest2, reg *Registry, root string, res *LayerResult) error {
	if m == nil || len(m.Requires) == 0 {
		return nil
	}
	if reg == nil {
		reg = &Registry{Schema: Schema}
	}
	disabled := disabledServerMods(root)
	for _, dep := range m.Requires {
		dep = strings.TrimSpace(dep)
		if dep == "" {
			continue
		}
		// 依赖是自己：清单校验本来就拒绝自依赖（manifest2.go:118，那里是区分大小写的
		// `dep == m.ID`），但升级/手工改过的清单仍可能带一条 —— 用 EqualFold 再兜一次，
		// 不能把它判成"缺依赖"。
		if strings.EqualFold(dep, m.ID) {
			continue
		}
		if !reg.requiresInstalled(dep) {
			e := fmt.Errorf("缺少依赖 mod：%s（请先安装它）", dep)
			res.line("依赖门禁未通过：%s", e.Error())
			return fmt.Errorf("计划被阻断：%w", e)
		}
		if disabled[strings.ToLower(dep)] {
			e := fmt.Errorf("依赖 mod %s 当前被禁用：请先在 MOD 列表里启用它", dep)
			res.line("依赖门禁未通过：%s", e.Error())
			return fmt.Errorf("计划被阻断：%w", e)
		}
	}
	return nil
}

// disabledServerMods 读 <服务端模块>/mods/enabled.json 的禁用名单（id 小写 → true）。
//
// 读不到服务端模块、或读不到 enabled.json 时返回空表 —— 与服务端侧语义一致：
// **禁用名单缺失 = 全部启用**（modsadmin.go:74 LoadEnabledState）。所以这里不报错、
// 也不阻断安装，只是少一条禁用判据。
func disabledServerMods(root string) map[string]bool {
	out := map[string]bool{}
	moduleDir, err := serverModuleDirFor(root)
	if err != nil {
		return out
	}
	st, _, err := LoadEnabledState(moduleDir)
	if err != nil {
		return out
	}
	for _, id := range st.Disabled {
		if id = strings.TrimSpace(id); id != "" {
			out[strings.ToLower(id)] = true
		}
	}
	return out
}

// needsClientWrite 报告本 mod 是否会写客户端目录（决定是否要求游戏退出）。
func needsClientWrite(m *Manifest2) bool {
	if m.Layers.Client != nil && len(m.Layers.Client.Ops) > 0 {
		return true
	}
	if m.Layers.PVF != nil {
		return true
	}
	if m.Layers.Resource != nil {
		return true
	}
	return false
}

// clientProcessProbe 是"查 DFO.exe 进程号"的探测函数。
//
// 做成变量**只为测试可注入**：单测不该受"这台机器上此刻有没有人开着游戏"影响
// （2026-10-06 实测：把游戏点开，internal/modkit 的 10 条用例会整片变红，
// 而那与代码对错无关）。生产路径不变，默认就是平台实现 clientProcesses()
// （Windows = 启动器 proc.FindByName 的口径）。
var clientProcessProbe = clientProcesses

// findClientProcesses 返回正在运行的 DFO.exe 进程号；非 Windows 返回空。
func findClientProcesses() []int { return clientProcessProbe() }

// revertForUpgrade 把旧版本落位的条目逐条还原（升级的第一步）。
//
// 与卸载共用同一套还原语义（revertEntry）：现场被第三方改动时**拒绝还原**，
// 并让整次升级失败——宁可不动，也不要把别人改过的文件用备份抹掉。
//
// 服务端层条目跳过：它的退场分两种，都由调用方处理——
// 新版本仍声明 server 层时由 applyServerLayer 清目录重落位；
// 新版本不再声明时由调用方显式删除源码目录。
func revertForUpgrade(client string, m *Manifest2, rec *ModRecord, res *LayerResult) error {
	if rec == nil {
		return nil
	}
	for i := len(rec.Entries) - 1; i >= 0; i-- {
		e := rec.Entries[i]
		if e.Target == "" || strings.HasPrefix(e.Kind, "server.") {
			continue
		}
		if err := revertEntry(client, m.ID, &e); err != nil {
			return fmt.Errorf("升级前还原旧条目失败：%s：%w（现场可能被第三方改动；"+
				"请先处理该文件，或先 `modkit uninstall --id %s` 完整卸载再装）", e.Target, err, m.ID)
		}
		res.line("升级：已还原旧条目 %s（%s）", e.Target, e.Kind)
	}
	return nil
}

// dropModEntries 清空某 mod 记录里的条目（升级重放前调用：旧还原凭据已经消费完）。
func dropModEntries(client, modID string) error {
	reg, err := LoadRegistry(client)
	if err != nil {
		return err
	}
	rec := reg.find(modID)
	if rec == nil {
		return nil
	}
	rec.Entries = nil
	return saveRegistry(client, reg)
}

// ---------------------------------------------------------------------------
// server 层
// ---------------------------------------------------------------------------

// applyServerLayer 落位服务端层：Go 包（若有 hooks）与 Lua 规则脚本（若有 scripts）。
//
// 两种动作互不影响，可以同时声明：
//   - hooks  ⇒ 落位 Go 包 + 重写加载器（**要重新编译**）；
//   - scripts ⇒ 落位**启动器根**的 mods/*.lua（启动时读盘，**不用重新编译**）。
//
// prev 是升级前的旧记录（非升级为 nil）：旧版本落位、新版本不再声明的动作要在这里退场 ——
// 规则脚本退场见 installRewardScripts；**上一版的 Go 包也退场**（见下面那一段），
// 否则它仍会被 mods/zz_mods_gen.go import 进服务端：作者以为"这版改发规则脚本了"，
// 实际旧钩子代码还在跑（典型的"卸载了一半"，最难查）。
func applyServerLayer(client string, m *Manifest2, opts *LayerOptions, prev *ModRecord, res *LayerResult) ([]Entry, error) {
	l := m.Layers.Server
	moduleDir, err := serverModuleDirFor(opts.Root)
	if err != nil {
		return nil, err
	}
	var entries []Entry
	if len(l.Hooks) > 0 {
		pkgEntries, err := applyServerGoPackage(client, m, moduleDir, res)
		if err != nil {
			return entries, err
		}
		entries = append(entries, pkgEntries...)
	} else if prev != nil && hasServerPackage(prev) {
		// 本版只声明规则脚本（没有 Go 钩子），而上一版落过 Go 包：
		// 按来源标记撤掉源码目录并重写加载器（幂等；撤不掉时按既有语义记一行、不硬失败）。
		rem, err := removeServerLayerSource(opts.Root, m.ID)
		for _, line := range rem.Lines {
			res.line("server：%s", line)
		}
		if err != nil {
			return entries, err
		}
	}
	if len(l.Scripts) > 0 || prev != nil {
		// prev != nil 时即使本版不再声明脚本也要进来：旧脚本要在这里退场。
		// 传 opts.Root：脚本目录是**启动器根**的 mods/，不随服务端模块（moduleDir）。
		scriptEntries, err := installRewardScripts(client, opts.Root, m, prev, res)
		if err != nil {
			return entries, err
		}
		entries = append(entries, scriptEntries...)
	}
	if len(entries) > 0 {
		// 只在 README **不存在**时创建它：已存在的那份是**人**写的（服务端仓里就有协作者
		// 新增的整节），引擎整份重写会把人家写的字覆盖掉——见 ensureServerModsReadme 的说明。
		// 落位的几个文件都写完后才轮到 README（先落位、后建立目录说明）。
		if err := ensureServerModsReadme(moduleDir); err != nil {
			return entries, err
		}
	}
	return entries, nil
}

// applyServerGoPackage 落位服务端 Go 包并重写 import 清单（声明了 hooks 的 mod 才走这里）。
func applyServerGoPackage(client string, m *Manifest2, moduleDir string, res *LayerResult) ([]Entry, error) {
	srcDir := m.serverLayerDir()
	dest := serverModDir(moduleDir, m.ID)

	// 目标目录存在且属于"已装的同一个 mod"时先清空（升级/重装）；属于**别的 mod**则拒绝。
	// 判据是目录里的来源标记 + 注册表：不认识的目录一律不覆盖（宁可让操作者手工处理，
	// 也不要把别人的服务端 mod 源码悄悄删掉）。
	if st, statErr := os.Stat(dest); statErr == nil && st.IsDir() {
		owner := serverModOwner(moduleDir, m.ID)
		if owner == "" {
			// 没有来源标记：看注册表里是否已有本 mod 且带 server 层——那就是我们上次落的位。
			reg, regErr := LoadRegistry(client)
			if regErr != nil {
				return nil, regErr
			}
			rec := reg.find(m.ID)
			if rec == nil || !hasServerLayer(rec) {
				entries, readErr := os.ReadDir(dest)
				if readErr == nil && len(entries) > 0 {
					return nil, fmt.Errorf("服务端 mod 目录已存在且不属于本 mod"+
						"（无来源标记，也不在注册表里）：%s\n"+
						"请先确认它是什么，手工移走或删掉；引擎不会覆盖不认识的目录", dest)
				}
			}
		} else if owner != m.ID {
			return nil, fmt.Errorf("服务端 mod 目录已被 %s 占用：%s", owner, dest)
		}
		res.line("server：清理旧的源码目录 %s", relToModule(moduleDir, dest))
		if err := removeTree(dest); err != nil {
			return nil, err
		}
	}
	if err := os.MkdirAll(dest, 0o755); err != nil {
		return nil, err
	}
	rels, err := extractPackageDir(m, srcDir, dest)
	if err != nil {
		_ = removeTree(dest)
		return nil, fmt.Errorf("server 层落位失败：%w", err)
	}
	res.line("server：落位 %d 个文件到 %s", len(rels), relToModule(moduleDir, dest))

	// 来源标记：卸载与重装靠它确认"这个目录确实是本 mod 落的"。
	// 必须在落位后立刻写——不能等到静态验证编译那一步（那步可能被跳过）。
	if err := writeServerModOwner(moduleDir, m.ID); err != nil {
		_ = removeTree(dest)
		return nil, err
	}
	// 组织文件副本：mod 管理器要据此显示层/权限/依赖/钩子；只落位 server/ 源码的话
	// 这些元数据就无从查起。**原样搬运、不改一个字节**——它同时是
	// "这一版装的到底是哪份清单"的凭据。
	if len(m.manifest) > 0 {
		if err := os.WriteFile(filepath.Join(dest, ManifestFile), m.manifest, 0o644); err != nil {
			_ = removeTree(dest)
			return nil, err
		}
	}

	ids, err := installedServerModIDs(moduleDir)
	if err != nil {
		_ = removeTree(dest)
		return nil, err
	}
	changed, err := rewriteServerModsGen(moduleDir, ids)
	if err != nil {
		_ = removeTree(dest)
		return nil, err
	}
	if changed {
		res.line("server：重写 mods/%s（当前 %d 个 mod）", serverModsGenFile, len(ids))
	}
	return []Entry{{
		Kind: "server.package", Target: relToModule(moduleDir, dest),
		InstalledSHA256: m.PackageSHA(), Note: "服务端 Go 包（卸载=删目录 + 重写 import 清单）",
	}}, nil
}

// installedServerModIDsOrError 是 installedServerModIDs 的带根目录版本。
func installedServerModIDsOrError(root string) ([]string, error) {
	moduleDir, err := serverModuleDirFor(root)
	if err != nil {
		return nil, err
	}
	return installedServerModIDs(moduleDir)
}

// serverModOwner 读 mods/<id>/ 里的来源标记，报告它是哪个 mod 落的位。
// 标记文件由引擎写入；没有标记时返回空串（视为"不认识"，仍允许本 mod 覆盖同名目录）。
func serverModOwner(moduleDir, modID string) string {
	b, err := os.ReadFile(filepath.Join(serverModDir(moduleDir, modID), ".modkit-owner"))
	if err != nil {
		return ""
	}
	return strings.TrimSpace(string(b))
}

// writeServerModOwner 写来源标记（落位后调用）。
func writeServerModOwner(moduleDir, modID string) error {
	p := filepath.Join(serverModDir(moduleDir, modID), ".modkit-owner")
	return os.WriteFile(p, []byte(modID+"\n"), 0o644)
}

// verifyServerBuilds 在服务端模块里做一次**静态验证编译**（逐个 mod 目录 + 生成的加载器）。
//
// 目的：把"mod 的 Go 代码编不过"这个失败**在安装阶段**暴露出来，而不是等操作者
// 下次启动服务端才发现。失败时调用方会回滚。
//
// 为什么要**两个**目标（2026-10-07 补，v1.7.7）：
//   - `./mods/<id>`：只证明"这个 mod 的包自己编得过"；
//   - `./mods/`：证明**重写加载器之后**整个 mods 包编得过 —— 生成器写出重复的包声明
//     （v1.7.6 的事故：非空形态里两处 `package mods`）时，`./mods/<id>` 一点问题都没有，
//     而 `./mods/` 直接语法错、服务端整个编不过；缺了这一步，这类事故在安装期是 **0 阻断**。
//
// 额外代价很小：`./mods/<id>` 已经把各 mod 包的编译结果灌进构建缓存，再加一次 `./mods/`
// 基本只做链接前的一致性检查（实测毫秒级到一两秒），远小于"装完才发现服务端起不来"的代价。
func verifyServerBuilds(root string, ids []string, opts *LayerOptions, res *LayerResult) error {
	moduleDir, err := serverModuleDirFor(root)
	if err != nil {
		return err
	}
	for _, id := range ids {
		if err := writeServerModOwner(moduleDir, id); err != nil {
			return err
		}
	}
	goExe, ok := goToolchain()
	if !ok {
		return fmt.Errorf("找不到 Go 工具链：%s", goToolchainHint())
	}
	// 逐个 mod 目录编译，而不是 ./mods/...
	//
	// 为什么不用 ...：examples/ 这类目录里会有 dist/staging 等**构建产物**
	// （打包脚本的中间输出），一起扫进来会产生与该 mod 无关的编译错误，
	// 把"你的 mod 编不过"这个信号淹掉。只编译**已安装的 mod 目录**，信号才干净。
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Minute)
	defer cancel()
	for _, id := range ids {
		target := "./" + ServerModsDir + "/" + id
		res.line("server：静态验证编译 %s", target)
		cmd := goCommand(ctx, goExe, moduleDir, "build", target)
		out, err := cmd.CombinedOutput()
		if err != nil {
			return fmt.Errorf("server 层静态验证编译失败（已回滚）：%s\n%s",
				target, tailLines(string(out), 20))
		}
	}
	// 再编一次**加载器所在的包**（./mods/）。
	//
	// 这一条是 v1.7.6 那类事故的安装期阻断点：zz_mods_gen.go 是"重写过的生成物"，
	// 它自己语法错（例如出现两处 `package mods`）时，逐个 mod 目录都编得过，
	// 只有编 ./mods/ 才报错。文案里必须点出"生成的 mod 加载器"，否则操作者会去怀疑 mod 自身。
	loader := "./" + ServerModsDir + "/"
	res.line("server：静态验证编译 %s（生成的 mod 加载器）", loader)
	cmd := goCommand(ctx, goExe, moduleDir, "build", loader)
	out, err := cmd.CombinedOutput()
	if err != nil {
		return fmt.Errorf("生成的 mod 加载器编译失败（已回滚）：%s\n%s",
			loader, tailLines(string(out), 20))
	}
	return nil
}

// pruneServerModIfEmpty 清理空的服务端 mod 目录（回滚后可能只剩空壳）。
func pruneServerModIfEmpty(root, modID string) {
	moduleDir, err := serverModuleDirFor(root)
	if err != nil {
		return
	}
	dir := serverModDir(moduleDir, modID)
	entries, err := os.ReadDir(dir)
	if err != nil {
		return
	}
	if len(entries) == 0 {
		_ = os.Remove(dir)
	}
	ids, _ := installedServerModIDs(moduleDir)
	_, _ = rewriteServerModsGen(moduleDir, ids)
}

// rollbackServerLayer 撤销本次安装落下的服务端层：删源码目录 + 撤掉规则脚本 + 重写 import 清单。
//
// 为什么不能只"删空目录"（pruneServerModIfEmpty）：静态验证编译失败时目录里**已经有文件**，
// 于是目录删不掉，而 `import "dfolan/mods/<id>"` 会留在 zz_mods_gen.go 里 ——
// 下一次服务端构建直接编不过，操作者看到的却是"安装失败，已回滚"。
// 这跟"装了一半"是同一类最难查的失败，所以这里按**来源标记**确认归属后整目录撤掉。
//
// 规则脚本（server.script 条目）走同一条清理：它没有源码目录，但同样是"这次装上去的"，
// 留着就会在下次启动服务端时继续生效。
//
// 只在确实声明了 server 层、且已经进到落位阶段时才调用；来源标记不是本 mod 时一律不动手。
func rollbackServerLayer(client, root, modID string, res *LayerResult) {
	moduleDir, err := serverModuleDirFor(root)
	if err != nil {
		return
	}
	dir := serverModDir(moduleDir, modID)
	if st, statErr := os.Stat(dir); statErr == nil && st.IsDir() {
		owner := serverModOwner(moduleDir, modID)
		if owner == "" || owner == modID {
			if rmErr := removeTree(dir); rmErr != nil {
				res.line("  回滚服务端源码目录失败：%v（现场保留，请人工核对）", rmErr)
			} else {
				removeEmptyDirsUnder(filepath.Join(moduleDir, ServerModsDir))
				res.line("  已撤掉服务端源码目录 %s", relToModule(moduleDir, dir))
			}
		} else {
			res.line("  服务端 mod 目录的属主是 %s，不是 %s：保留现场，请人工核对", owner, modID)
		}
	}
	rollbackRewardScripts(client, root, modID, res)
	ids, err := installedServerModIDs(moduleDir)
	if err != nil {
		return
	}
	if changed, genErr := rewriteServerModsGen(moduleDir, ids); genErr != nil {
		res.line("  重写 mods/%s 失败：%v（请人工核对）", serverModsGenFile, genErr)
	} else if changed {
		res.line("  已重写 mods/%s（剩余 %d 个 mod）", serverModsGenFile, len(ids))
	}
}

// rollbackRewardScripts 撤掉本次安装落位的服务端层条目，并同步注册表。
//
// root 是**启动器根**：规则脚本落在它的 mods/ 下（2026-10-06 起不再进服务端模块）。
//
// 两类条目都在这里处理：
//   - server.script：文件要先删（核对哈希，现场被改过就保留），再摘条目；
//   - server.package：源码目录刚被上面删掉，条目没有文件可删，直接摘。
//
// 为什么要摘 server.package 的条目：它只在收尾快照里出现，而快照是在静态验证编译**之前**
// 写的 —— 编译失败回滚后，盘上什么都没有、注册表却说"已安装"，管理器会照它显示已装。
// 摘干净（本 mod 一条不剩时连记录一起删）才不会留下这种幽灵状态。
func rollbackRewardScripts(client, root, modID string, res *LayerResult) {
	reg, err := LoadRegistry(client)
	if err != nil {
		return
	}
	rec := reg.find(modID)
	if rec == nil {
		return
	}
	keep := make([]Entry, 0, len(rec.Entries))
	changed := false
	for i := range rec.Entries {
		e := rec.Entries[i]
		switch e.Kind {
		case KindServerScript:
			changed = true
			// 回滚语义：这次装上去的东西要退场 —— 哈希一致才删（与用户卸载不同）。
			removed, note, derr := dropRewardScript(root, e.Target, e.InstalledSHA256, false, rewardScriptDropRollback)
			switch {
			case derr != nil:
				res.line("  回滚规则脚本 %s 失败：%v（请人工核对）", e.Target, derr)
				keep = append(keep, e)
			case note != "":
				res.line("  %s", note)
				keep = append(keep, e)
			case removed:
				res.line("  已撤掉规则脚本 %s", e.Target)
			default:
				res.line("  规则脚本 %s 已不在盘上（无需处理）", e.Target)
			}
		case "server.package":
			changed = true
		default:
			keep = append(keep, e)
		}
	}
	if !changed {
		return
	}
	rec.Entries = keep
	if len(rec.Entries) == 0 {
		// 这次安装什么都没落下：连记录一起摘掉，别让管理器显示"已安装"。
		if rmErr := RemoveModRecord(client, modID); rmErr != nil {
			res.line("  清理注册表记录失败：%v（请人工核对）", rmErr)
		}
		return
	}
	_ = saveRegistry(client, reg)
}

// removeRewardScriptsOfRecord 撤掉某条旧记录里登记的全部规则脚本。
//
// 用在"升级后新版本不再声明 server 层"这条路上：那时 applyServerLayer 根本不会被调用，
// 旧脚本没人处理就会一直生效。属于**内部回滚**语义（哈希一致才删），不是用户卸载。
// root 是**启动器根**：脚本目录就在它下面的 mods/（2026-10-06 起不再进服务端模块），
// 所以这里不再需要解析服务端模块目录，也就不再有"找不到模块目录"这条失败路径。
func removeRewardScriptsOfRecord(root string, rec *ModRecord, res *LayerResult) error {
	if !hasRewardScripts(rec) {
		return nil
	}
	for i := range rec.Entries {
		e := rec.Entries[i]
		if e.Kind != KindServerScript {
			continue
		}
		removed, note, derr := dropRewardScript(root, e.Target, e.InstalledSHA256, false, rewardScriptDropRollback)
		if derr != nil {
			return derr
		}
		switch {
		case note != "":
			res.line("  %s", note)
		case removed:
			res.line("  已撤掉旧规则脚本 %s", e.Target)
		}
	}
	return nil
}

// ---------------------------------------------------------------------------
// Go 工具链探测（与启动器 internal/buildenv 的口径保持一致：优先包内 tools/go）
// ---------------------------------------------------------------------------

func goToolchain() (string, bool) {
	if p, err := exec.LookPath("go.exe"); err == nil {
		return p, true
	}
	for _, cand := range goToolchainCandidates() {
		if st, err := os.Stat(cand); err == nil && !st.IsDir() {
			return cand, true
		}
	}
	return "", false
}

func goToolchainAvailable() bool {
	_, ok := goToolchain()
	return ok
}

func goToolchainHint() string {
	return "包内 tools/go/bin/go.exe 或 PATH 上的 go"
}

func tailLines(s string, n int) string {
	lines := strings.Split(strings.TrimRight(s, "\n"), "\n")
	if len(lines) > n {
		lines = lines[len(lines)-n:]
	}
	return strings.Join(lines, "\n")
}
