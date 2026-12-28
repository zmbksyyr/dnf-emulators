package modkit

import (
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strings"
)

// 层动作在计划里的状态。只有 Blocked 会阻止安装（全有或全无）。
const (
	// StepApply 表示这一步会真的改盘。
	StepApply = "apply"
	// StepSkip 表示这一步已经是目标状态（幂等重装时出现）。
	StepSkip = "skip"
	// StepBlocked 表示这一步不能执行，安装必须整体拒绝。
	StepBlocked = "blocked"
)

// LayerStep 是四层计划里的一步。它同时是**给操作者看的解释**与**引擎的施工单**。
type LayerStep struct {
	Layer  string `json:"layer"`
	Kind   string `json:"kind"`
	Target string `json:"target,omitempty"`
	Source string `json:"source,omitempty"`
	Status string `json:"status"`
	Reason string `json:"reason,omitempty"`
	Note   string `json:"note,omitempty"`
	// Restorable 报告这一步是否可在卸载时逐字节还原。
	// server 层是"编译进去的代码"，还原= 删除源码 + 重新生成清单，不靠备份。
	Restorable bool `json:"restorable"`
	// Rebuild 报告这一步要求重新编译服务端二进制（仅 server 层）。
	Rebuild bool `json:"rebuild,omitempty"`
}

// LayerPlan 是一份完整的四层施工计划。
type LayerPlan struct {
	Manifest *Manifest2
	Steps    []LayerStep
	// Conflicts 是阻断性原因（跨 mod 目标冲突、现场被第三方改动等）。
	Conflicts []string
	// Warnings 不阻断，但操作者必须看到。
	Warnings []string
	// Rebuild 报告本计划落地后是否需要重新编译服务端。
	Rebuild bool
	// MigratedFromV1 报告这份计划来自 v1 清单的迁移路径。
	MigratedFromV1 bool
	// UpgradeFrom 非空表示"同一个 id 已装、且本次是**真升级**"——清单指纹与**包内容**
	// 都变了；安装开始时先把旧条目按备份逐字节还原，再按新清单重放（见 InstallLayers）。
	//
	// 只改了清单字节（描述/行尾/版本）而包内容一字不差时**不**算升级：那种情况下
	// file.add 的目标本来就是"已是该内容"，多做一次"还原 + 重放"纯属白干。
	UpgradeFrom string
	// prev 是注册表里该 mod 的旧记录（升级时的还原依据）。
	//
	// 为什么计划要拿着它：判断"某个已存在的目标是不是本 mod 自己上次落的位"，
	// 只能看旧记录里的条目（尤其是 exe.patch 的 InstalledSHA256）。不导出、不进 JSON。
	prev *ModRecord
	// pwshReason 非空表示"本机取不到 pwsh 7"，内容是给操作者看的原因。
	//
	// 为什么要带到计划里：脚本型动作（pvf.merge / pvf.verify / npk.index）在**安装期**
	// 才调 resolvePwsh，取不到就直接失败。可计划侧从前完全不知道 pwsh 存不存在，
	// 于是出现"计划报 0 阻断、装的时候才炸"——正是本项目最忌讳的那类静默落差
	//（业主 2026-10-07 现场：面板说可执行，点下去报「找不到 pwsh 7」）。
	// 现在在求解阶段就把缺 pwsh 的脚本步骤标成阻断。不导出、不进 JSON。
	pwshReason string
}

// upgrading 报告本次安装是否会先还原旧版本（真升级：清单指纹与包内容都变了）。
func (p *LayerPlan) upgrading() bool { return p != nil && p.UpgradeFrom != "" }

// prevEntry 返回旧版本记录里登记过该目标的条目；没有则 nil。
func (p *LayerPlan) prevEntry(target string) *Entry {
	if p == nil || p.prev == nil {
		return nil
	}
	key := normalizeKey(target)
	for i := range p.prev.Entries {
		if normalizeKey(p.prev.Entries[i].Target) == key {
			return &p.prev.Entries[i]
		}
	}
	return nil
}

// manifestChanged 报告"该 id 已装的那份清单"与"本次清单"的**清单指纹**不同。
//
// 指纹缺失（空）时返回 false：那是无法比较的旧记录，宁可让计划照旧按冲突阻断，
// 也不要凭猜测去覆盖现场（现场可能是别人改过的文件）。
func manifestChanged(rec *ModRecord, m *Manifest2) bool {
	if rec == nil || m == nil {
		return false
	}
	cur := m.manifestSHA()
	return rec.ManifestSHA256 != "" && cur != "" && !strings.EqualFold(rec.ManifestSHA256, cur)
}

// isUpgrade 报告"该 id 已装、且本次是**真升级**"：清单指纹变了，**并且**包内容也变了。
//
// 两个条件缺一不可（2026-10-06 业主定调：粒度收到"内容"这一层）：
//   - 清单指纹没变 → 同一份清单重装，本来就不是升级；
//   - 清单指纹变了但包内容逐条一致（描述/行尾/版本这类改动）→ 没有内容要写，
//     该按"已就绪"处理，而不是白做一次"还原 + 重放"。
func isUpgrade(rec *ModRecord, m *Manifest2) bool {
	return manifestChanged(rec, m) && packageChanged(rec, m)
}

// contentRef 是一条"内容来自包内"的动作在比对时的身份：kind + 目标 + 内容哈希。
// 清单里的 note、顺序、描述文字都不参与比对——它们变了不代表要重写文件。
type contentRef struct {
	kind   string
	target string
	sha    string
}

// declaredContentRefs 汇总清单里**可以直接与已装记录比对**的内容动作。
//
// 第二个返回值为 false 表示清单里存在"内容没法这样比对"的动作：
// exe.patch（补丁后的整文件哈希不在清单里）、pvf.merge/verify（产物哈希装时才知道）、
// npk.entries / npk.index（登记的是归档整体哈希）、server 层（目录级动作，没有逐文件凭据）。
// 这些一律按"内容可能变了"处理——保守方向是**仍走升级**（先还原再重放），不会漏动作。
func declaredContentRefs(m *Manifest2) ([]contentRef, bool) {
	var refs []contentRef
	provable := true
	if l := m.Layers.Client; l != nil {
		for _, op := range l.Ops {
			switch op.Kind {
			case KindFileAdd, KindFileRepl:
				refs = append(refs, contentRef{op.Kind, op.Target, op.SHA256})
			default:
				provable = false
			}
		}
	}
	if l := m.Layers.PVF; l != nil {
		for _, op := range l.Ops {
			if op.Kind == PVFKindReplace {
				refs = append(refs, contentRef{op.Kind, op.Target, op.SHA256})
				continue
			}
			provable = false
		}
	}
	if l := m.Layers.Resource; l != nil {
		for _, op := range l.Ops {
			switch op.Kind {
			case ResKindArchiveAdd, ResKindArchiveReplace:
				refs = append(refs, contentRef{op.Kind, op.Target, op.SHA256})
			default:
				provable = false
			}
		}
	}
	if m.Layers.Server != nil {
		provable = false
	}
	return refs, provable
}

// installedContentRefs 把已装记录里的条目转成同样的形状。
// 记录里有服务端层条目时返回 false：服务端层的源码内容不在条目里，没法比对。
func installedContentRefs(rec *ModRecord) ([]contentRef, bool) {
	refs := make([]contentRef, 0, len(rec.Entries))
	for i := range rec.Entries {
		e := &rec.Entries[i]
		if strings.HasPrefix(e.Kind, "server.") {
			return nil, false
		}
		refs = append(refs, contentRef{e.Kind, e.Target, e.InstalledSHA256})
	}
	return refs, true
}

// contentUnchanged 报告"新清单声明的内容，与当初装进去的那一份逐条一致"。
//
// 一致 ⇒ 这次安装没有任何内容要写；不一致、条数不同或**无法比对** ⇒ 按"内容变了"处理。
// 条数不同也要算"变了"：多一条 = 有新东西要落，少一条 = 有旧落位要退场，两种都不是"已就绪"。
func contentUnchanged(rec *ModRecord, m *Manifest2) bool {
	declared, ok := declaredContentRefs(m)
	if !ok {
		return false
	}
	installed, ok := installedContentRefs(rec)
	if !ok || len(declared) != len(installed) {
		return false
	}
	// 排序后逐项比：换 kind、换目标、换内容哈希都会被抓到。
	sortRefs := func(in []contentRef) {
		sort.Slice(in, func(i, j int) bool {
			if in[i].kind != in[j].kind {
				return in[i].kind < in[j].kind
			}
			return in[i].target < in[j].target
		})
	}
	sortRefs(declared)
	sortRefs(installed)
	for i := range declared {
		if declared[i].kind != installed[i].kind ||
			!strings.EqualFold(declared[i].target, installed[i].target) ||
			!strings.EqualFold(declared[i].sha, installed[i].sha) {
			return false
		}
	}
	return true
}

// containerPkgSHA 报告一条包指纹是不是**容器指纹**：它与清单指纹不同，说明它算的是包
// 文件（zip）本身的字节。
//
// 目录形态的包指纹按定义就是 mod.json 的哈希（见 OpenPackage），跟清单指纹是同一个数，
// 拿它比等于拿清单指纹比——那正是本次要收细掉的那层粗粒度，所以这种指纹不算容器指纹。
func containerPkgSHA(pkgSHA, manifestSHA string) bool {
	return pkgSHA != "" && !strings.EqualFold(pkgSHA, manifestSHA)
}

// packageChanged 报告"包内容与当初装进去的那一份不同"。
//
// 两个口径，先便宜后准确：
//  1. 两侧包指纹都是容器指纹（都是 zip 形态）且相同 ⇒ 还是当初那一包，内容必然没变；
//  2. 其余情形（目录形态 / 混装 / 旧记录没这个字段 / 容器指纹不同）→ 比**内容指纹**：
//     把清单声明的内容动作与注册表里登记的"当初装进去的那一份"逐条对齐。
//
// 为什么容器指纹"不同"不能直接推出"要升级"：同一个 mod.json 装成 zip 与目录、或只是
// 重新打一次包，容器哈希都会变，而落盘内容一字不差——那正是本次要修掉的白干一次。
func packageChanged(rec *ModRecord, m *Manifest2) bool {
	if containerPkgSHA(rec.PackageSHA256, rec.ManifestSHA256) &&
		containerPkgSHA(m.PackageSHA(), m.manifestSHA()) &&
		strings.EqualFold(rec.PackageSHA256, m.PackageSHA()) {
		return false
	}
	return !contentUnchanged(rec, m)
}

// Blocked 报告计划是否被阻断。
func (p *LayerPlan) Blocked() bool {
	if len(p.Conflicts) > 0 {
		return true
	}
	for _, s := range p.Steps {
		if s.Status == StepBlocked {
			return true
		}
	}
	return false
}

// Counts 返回 apply/skip/blocked 的条数。
func (p *LayerPlan) Counts() (apply, skip, blocked int) {
	for _, s := range p.Steps {
		switch s.Status {
		case StepApply:
			apply++
		case StepSkip:
			skip++
		case StepBlocked:
			blocked++
		}
	}
	return
}

// Format 生成人类可读的计划（CLI 与日志共用同一份措辞）。
func (p *LayerPlan) Format() []string {
	m := p.Manifest
	apply, skip, blocked := p.Counts()
	out := []string{
		fmt.Sprintf("mod %s（%s）v%s", m.ID, m.Name, m.Version),
		fmt.Sprintf("包：%s（%s，%d 字节）", m.PackagePath(), short(m.PackageSHA()), m.pkgSizeOrZero()),
		fmt.Sprintf("层：%s", m.Layers.describeLayers()),
		fmt.Sprintf("步骤：%d 执行 / %d 已就绪 / %d 阻断", apply, skip, blocked),
	}
	if p.UpgradeFrom != "" {
		out = append(out, fmt.Sprintf("  说明：该 mod 已装（version %s）、本次清单指纹不同——按**升级**处理："+
			"先把旧条目按备份逐字节还原，再重放新内容", p.UpgradeFrom))
	}
	for _, layer := range m.Layers.Present() {
		if !p.layerHasApplyOrBlocked(layer) {
			continue
		}
		out = append(out, fmt.Sprintf("  [%s]", layer))
		for _, s := range p.Steps {
			if s.Layer != layer {
				continue
			}
			line := fmt.Sprintf("    - %-11s %-28s %s", s.Status, s.Kind, s.Target)
			if s.Source != "" {
				line += "  ← " + s.Source
			}
			if s.Note != "" {
				line += "  （" + s.Note + "）"
			}
			if s.Reason != "" {
				line += "  ⚠ " + s.Reason
			}
			out = append(out, line)
		}
	}
	for _, w := range p.Warnings {
		out = append(out, "  提示："+w)
	}
	for _, c := range p.Conflicts {
		out = append(out, "  冲突："+c)
	}
	if p.Rebuild {
		out = append(out, "  注意：本计划包含 server 层，落地后必须重新编译服务端（bin/wireprobe-*.exe 才会生效）")
	}
	if p.MigratedFromV1 {
		out = append(out, "  注意：该清单是旧 schema 1 的扁平格式，已按 client/pvf 两层迁移")
	}
	return out
}

func (p *LayerPlan) layerHasApplyOrBlocked(layer string) bool {
	for _, s := range p.Steps {
		if s.Layer == layer && (s.Status == StepApply || s.Status == StepBlocked) {
			return true
		}
	}
	return false
}

func (m *Manifest2) pkgSizeOrZero() int64 {
	if st, err := fileSize(m.pkg); err == nil {
		return st
	}
	return 0
}

// ---------------------------------------------------------------------------
// 计划求解
// ---------------------------------------------------------------------------

// pwshUnavailableReason 报告"本机取不到 pwsh 7"的原因；取得到时返回空串。
//
// **判据必须与安装期完全一致**：四层路径的脚本步骤在 `applyPVFLayer` / `runIndexRebuild`
// 里调的就是 `resolvePwsh(opts.PwshPath)`。计划侧若另发明一套判据（例如换成
// `FindPwsh(client)`），两边就会在"有没有 pwsh"上各判各的 —— 那正是本函数要消灭的落差。
// 所以这里直接复用同一个 `resolvePwsh`。
func pwshUnavailableReason(explicit string) string {
	if _, err := resolvePwsh(explicit); err == nil {
		return ""
	}
	return "未找到 pwsh 7（PowerShell 7+）：这一步要跑包内 .ps1 脚本，" +
		"而 pwsh 只在显式 --pwsh、PATH 或便携副本（<工作目录>\\tools\\pwsh7\\pwsh.exe）里找。" +
		"装 PowerShell 7，或用 install 的 --pwsh 指定路径"
}

// BuildLayerPlan 是四层计划的唯一求解入口（root 为空；server 层会因此被阻断）。
// 新代码请用 BuildLayerPlanWithRoot。
func BuildLayerPlan(m *Manifest2, client string, reg *Registry) (*LayerPlan, error) {
	return BuildLayerPlanWithRoot(m, client, reg, "")
}

// BuildLayerPlanWithRoot 与 BuildLayerPlan 相同，但显式给出"启动器根 / 服务端模块根"。
//
// root 只影响 server 层的求解（它要定位服务端 Go 模块）；其余三层只依赖 client。
// root 为空时 server 层会被明确阻断，而不是悄悄跳过——"声明了却没做"是最难查的失败。
func BuildLayerPlanWithRoot(m *Manifest2, client string, reg *Registry, root string) (*LayerPlan, error) {
	return BuildLayerPlanWithOptions(m, client, reg, root, "")
}

// BuildLayerPlanWithOptions 是四层计划求解的**完整入口**：在 root 之外再显式给出
// pwsh 7 的路径（空 = 由引擎按 PATH → 客户端工作区便携副本的顺序探测）。
//
// 为什么要显式传：安装时操作者可以用 `--pwsh <路径>` 指定一份不在默认探测位置里的
// pwsh。计划若只顾自己探测，就会把"其实装得上"的包误判成阻断。所以安装路径必须
// 把 opts.PwshPath 原样递进来；`plan` 子命令没有这个开关，传空走默认探测。
func BuildLayerPlanWithOptions(m *Manifest2, client string, reg *Registry, root, pwshPath string) (*LayerPlan, error) {
	if m == nil {
		return nil, fmt.Errorf("清单为空")
	}
	if reg == nil {
		reg = &Registry{Schema: Schema}
	}
	p := &LayerPlan{Manifest: m}
	p.pwshReason = pwshUnavailableReason(pwshPath)

	// 包级校验的提示（当前只有"包内 size/sha256 与清单声明不符"这一类）原样带进计划：
	// 业主 2026-10-06「去除 hash 校验」之后这些判据不再阻断安装，但必须让操作者看到 ——
	// 放行不等于假装没发生。
	p.Warnings = append(p.Warnings, m.Warnings()...)

	// 已装的同一 id：**清单指纹变了、且包内容也变了**才是升级。
	//
	// 这里只**标记**，真正"还原旧条目"的动作在 InstallLayers 的开工阶段做；计划据此
	// 把"目标已被本 mod 自己占用"的步骤按可执行处理，而不是当成冲突——
	// 否则同一份输出里会同时出现"将被视为升级"和"file.add 不允许覆盖"这种自相矛盾的判定。
	//
	// 只改了清单字节（描述/行尾/版本）而包内容逐条一致时**不标记升级**：没有内容要写，
	// 各步骤本来就该判"已就绪"；这里额外打一条提示，免得操作者以为引擎漏判了升级。
	if rec := reg.find(m.ID); isUpgrade(rec, m) {
		p.UpgradeFrom = rec.Version
		p.prev = rec
	} else if rec != nil && manifestChanged(rec, m) {
		p.Warnings = append(p.Warnings, fmt.Sprintf(
			"该 mod 已装（version %s）、本次 mod.json 变了，但包内内容与已装记录逐条一致"+
				"（只差清单字节：描述/行尾/版本这类）——不按升级处理：不还原、不重放，"+
				"各步骤按现场实际状态判定", rec.Version))
	}

	// 依赖必须已装（卸载方向由 uninstall 把关）。
	for _, dep := range m.Requires {
		if !reg.requiresInstalled(dep) {
			p.Conflicts = append(p.Conflicts, fmt.Sprintf("依赖未安装：%s", dep))
		}
	}

	if err := p.planServer(root, reg); err != nil {
		return nil, err
	}
	if err := p.planPVF(client, reg, root); err != nil {
		return nil, err
	}
	if err := p.planClient(client, reg); err != nil {
		return nil, err
	}
	if err := p.planResource(client, reg); err != nil {
		return nil, err
	}
	return p, nil
}

// planServer 求解服务端层。
//
// 服务端层有两种动作，计划的粒度也不同：
//   - **Go 钩子**（hooks）：落位一个 Go 包并重写 mods/zz_mods_gen.go ⇒ 要重新编译服务端；
//   - **Lua 规则脚本**（scripts）：落位到**启动器根**的 mods/ ⇒ 启动时读盘，**不重编译**。
//
// 所以 p.Rebuild 只在声明了 hooks 时才置位：只带脚本的 mod 不需要 Go 工具链，
// 也不该让操作者白等一次 go build。
func (p *LayerPlan) planServer(root string, reg *Registry) error {
	l := p.Manifest.Layers.Server
	if l == nil {
		return nil
	}
	moduleDir, err := serverModuleDirFor(root)
	if err != nil {
		p.Steps = append(p.Steps, LayerStep{
			Layer: LayerServer, Kind: "server.module", Status: StepBlocked,
			Reason: err.Error(), Restorable: true,
		})
		return nil
	}

	if len(l.Hooks) > 0 {
		p.Rebuild = true
		dest := serverModDir(moduleDir, p.Manifest.ID)

		// 包内 Go 包目录必须有 .go 文件；没有的话这个"服务端 mod"编译不出来，
		// 属于作者打包错误，直接阻断（否则会在服务端构建时才炸，难定位）。
		srcDir := p.Manifest.serverLayerDir()
		hasGo := false
		for _, ext := range []string{".go"} {
			if pkgHasFileWithExt(p.Manifest, srcDir, ext) {
				hasGo = true
				break
			}
		}
		if !hasGo {
			p.Steps = append(p.Steps, LayerStep{
				Layer: LayerServer, Kind: "server.package", Target: srcDir, Status: StepBlocked,
				Reason: "包内 server 层没有 .go 文件，无法参与服务端编译" +
					"（只投放 Lua 规则脚本的话，请在清单里写 scripts、不要写 hooks）",
				Restorable: true,
			})
		} else {
			for _, h := range l.Hooks {
				point := HookPoints[h.Name]
				reason := ""
				status := StepApply
				if !p.upgrading() && reg.find(p.Manifest.ID) != nil && serverModInstalled(moduleDir, p.Manifest.ID) {
					status = StepSkip
					reason = "已安装"
				} else if p.upgrading() {
					reason = "升级：先清理旧源码目录再落位"
				}
				p.Steps = append(p.Steps, LayerStep{
					Layer: LayerServer, Kind: "server.hook", Target: h.Name, Status: status,
					Reason: reason, Note: h.Note + sinceNote(h.Since),
					Restorable: true, Rebuild: true,
				})
				// 钩子点允许的宿主机操作在计划里显式列出：操作者据此判断这个 mod 能干什么。
				if len(point.Allowed) > 0 {
					p.Steps = append(p.Steps, LayerStep{
						Layer: LayerServer, Kind: "server.hostops", Target: h.Name, Status: StepSkip,
						Note: strings.Join(point.Allowed, ","), Restorable: true,
					})
				}
			}
			p.Steps = append(p.Steps, LayerStep{
				Layer: LayerServer, Kind: "server.stage", Target: relToModule(moduleDir, dest), Status: StepApply,
				Source: srcDir, Restorable: true, Rebuild: true,
				Note: "落位服务端 Go 包并重写 " + serverModsGenFile,
			})
		}
	} else if rec := reg.find(p.Manifest.ID); rec != nil && hasServerPackage(rec) {
		// 本版只声明规则脚本，而上一版落过 Go 包：那套源码要退场，否则 mods/zz_mods_gen.go
		// 仍会 import 它 —— 作者以为"这版只发规则了"，实际旧钩子代码还在服务端里跑。
		p.Steps = append(p.Steps, LayerStep{
			Layer: LayerServer, Kind: "server.package",
			Target: relToModule(moduleDir, serverModDir(moduleDir, p.Manifest.ID)),
			Status: StepApply, Restorable: true,
			Reason: "本版不再声明 Go 钩子：撤掉上一版的服务端源码目录并重写 " + serverModsGenFile,
		})
	}

	// Lua 规则脚本：与 Go 包互不影响，单独求解（不重编译那一段就在这里）。
	// 传 root 而不是 moduleDir：脚本目录在**启动器根**的 mods/（2026-10-06 业主定调）。
	if err := p.planRewardScripts(root, reg); err != nil {
		return err
	}
	return nil
}

func sinceNote(since string) string {
	if strings.TrimSpace(since) == "" {
		return ""
	}
	return "（since " + since + "）"
}

// planPVFTree 把片段树逐片段展开成计划行（覆盖 / 织入）。
//
// 判定要读**内层归档**：哈希流那套 32 位哈希算法未取证（见 docs/todo/PVF条目级mod扩展方案.md §0.1），
// 只能走"文件表 + 串池"这条确定性路径。内层归档由服务端侧的
// `cmd/dfolauncher prepare-inner-pvf` 按三件套生成，路径与那边的 `launcher.InnerPVFPath` 一致；
// 这里**自己拼**是因为启动器仓不能反向 import 服务端模块（模块边界）—— 改那边时要同步这一行。
//
// 任何一步拿不到（没有 pvf/ 目录 / 没有内层归档 / 清点失败）都出**阻断**行，
// 不做"悄悄跳过"：声明了却没做是最难查的失败。
func (p *LayerPlan) planPVFTree(root string, reg *Registry) {
	// 跨 mod 占用：片段树改的是**同一个文件**（客户端外层 Script.pvf）。
	//
	// 两个片段树 mod 同时装会**静默丢数据**：后装者的备份是"已含前者改动"的外层，
	// 于是先卸其中一个，它会还原成**自己的备份** —— 把另一个的改动一起抹掉，
	// 而注册表里那个 mod 还声称装着。这与 NPK 侧 file.replace/npk.entries 是同一类问题，
	// 所以用同一套口径（reg.ownerOf）把它占用掉，别让两个 mod 同时声明同一目标。
	if reg != nil {
		if owner := reg.ownerOf("Script.pvf"); owner != "" && !strings.EqualFold(owner, p.Manifest.ID) {
			p.Steps = append(p.Steps, LayerStep{
				Layer: LayerPVF, Kind: "pvf.tree", Target: "pvf/", Status: StepBlocked,
				Reason: fmt.Sprintf("客户端外层 Script.pvf 已被 mod %s 占用（片段树改的是同一个文件，"+
					"两个一起装会让先卸的那个把另一个的改动一并抹掉）", owner),
			})
			return
		}
	}
	pkg, err := OpenPackage(p.Manifest.PackagePath(), p.Manifest.fromDir)
	if err != nil {
		p.Steps = append(p.Steps, LayerStep{
			Layer: LayerPVF, Kind: "pvf.tree", Target: "pvf/", Status: StepBlocked,
			Reason: "打不开 mod 包，无法清点 pvf/ 片段：" + err.Error(),
		})
		return
	}
	defer pkg.Close()
	// 计划阶段**不落盘**：只列包内成员，再把它们与目标 PVF 对一遍。
	// （从前这里把片段树解到 %TEMP% 再遍历 —— %TEMP% 在玩家机上可能不在同一个卷、
	//  可能被清理或很小，而且计划本来就不该有写盘的副作用。）
	frags, err := PVFMembers(pkg)
	if err != nil {
		p.Steps = append(p.Steps, LayerStep{
			Layer: LayerPVF, Kind: "pvf.tree", Target: "pvf/", Status: StepBlocked,
			Reason: "列包内 pvf/ 片段失败：" + err.Error(),
		})
		return
	}
	if len(frags) == 0 {
		p.Steps = append(p.Steps, LayerStep{
			Layer: LayerPVF, Kind: "pvf.tree", Target: "pvf/", Status: StepBlocked,
			Reason: "包内没有 pvf/ 片段（片段树动作声明了却没有内容）",
		})
		return
	}
	if strings.TrimSpace(root) == "" {
		p.Steps = append(p.Steps, LayerStep{
			Layer: LayerPVF, Kind: "pvf.tree", Target: "pvf/", Status: StepBlocked,
			Reason: "计划缺少启动器根，无法定位内层归档来判定每条片段是覆盖还是织入",
		})
		return
	}
	inner := filepath.Join(root, "server", "work", "client-build", "Script.inner.pvf")
	if _, err := os.Stat(inner); err != nil {
		p.Steps = append(p.Steps, LayerStep{
			Layer: LayerPVF, Kind: "pvf.tree", Target: "pvf/", Status: StepBlocked,
			Reason: "找不到内层归档（" + inner + "）：请先让启动器把服务端就绪（它会按三件套生成内层）",
		})
		return
	}
	frags, err = ClassifyPVFFragments(inner, frags)
	if err != nil {
		p.Steps = append(p.Steps, LayerStep{
			Layer: LayerPVF, Kind: "pvf.tree", Target: "pvf/", Status: StepBlocked,
			Reason: "判定片段是覆盖还是织入失败：" + err.Error(),
		})
		return
	}
	if len(frags) == 0 {
		p.Steps = append(p.Steps, LayerStep{
			Layer: LayerPVF, Kind: "pvf.tree", Target: "pvf/", Status: StepBlocked,
			Reason: "pvf/ 目录里没有片段文件",
		})
		return
	}
	covered, woven := 0, 0
	for _, f := range frags {
		kind := "pvf.织入"
		if f.Exists {
			kind, covered = "pvf.覆盖", covered+1
		} else {
			woven++
		}
		p.Steps = append(p.Steps, LayerStep{
			Layer: LayerPVF, Kind: kind, Target: f.PVFPath, Status: StepApply, Restorable: true,
			Note: fmt.Sprintf("%s（%d 字节）", f.Rel, f.Size),
		})
	}
	p.Warnings = append(p.Warnings, fmt.Sprintf(
		"pvf 片段树：覆盖 %d 条 / 织入 %d 条。装载会**整档备份客户端 Script.pvf**（真档约 726 MB）并重写它，"+
			"卸载时按登记的哈希逐字节还原；外层一变，启动器会自动从新外层重生成内层。",
		covered, woven))
}

// planPVF 求解 PVF 层。
func (p *LayerPlan) planPVF(client string, reg *Registry, root string) error {
	l := p.Manifest.Layers.PVF
	if l == nil {
		return nil
	}
	for i, op := range l.Ops {
		switch op.Kind {
		case PVFKindVerify, PVFKindMerge:
			step := LayerStep{
				Layer: LayerPVF, Kind: "pvf." + op.Kind, Target: op.Script,
				Status: StepApply, Note: op.Note, Restorable: op.Kind == PVFKindMerge,
			}
			if op.Kind == PVFKindVerify {
				step.Note = strings.TrimSpace(op.Note + " 只读干跑校验")
			}
			// 脚本型动作：缺 pwsh 就在**计划阶段**阻断。安装期一样会在这里失败
			//（resolvePwsh），所以计划先说清楚，别让操作者点下去才吃到报错。
			if p.pwshReason != "" {
				step.Status, step.Reason = StepBlocked, p.pwshReason
			}
			p.Steps = append(p.Steps, step)
			if op.Kind == PVFKindMerge {
				for _, prod := range op.Produces {
					prodStep := LayerStep{
						Layer: LayerPVF, Kind: "pvf.produce", Target: prod, Status: StepApply,
						Restorable: true, Note: "脚本产物，装时实测哈希并登记以便还原",
					}
					if p.pwshReason != "" {
						prodStep.Status, prodStep.Reason = StepBlocked,
							"依赖上面的合并脚本产出，合并脚本已被阻断"
					}
					p.Steps = append(p.Steps, prodStep)
				}
			}
		case PVFKindReplace:
			status, reason, orig := classifyReplace(client, op.Target)
			if owner := reg.ownerOf(op.Target); owner != "" && !strings.EqualFold(owner, p.Manifest.ID) {
				status, reason = StepBlocked, fmt.Sprintf("目标已被 mod %s 占用", owner)
			}
			p.Steps = append(p.Steps, LayerStep{
				Layer: LayerPVF, Kind: "pvf.replace", Target: op.Target, Source: op.Source,
				Status: status, Reason: reason, Restorable: true,
				Note: replaceNote(orig, op.Note),
			})
		case PVFKindTree:
			p.planPVFTree(root, reg)
		default:
			p.Steps = append(p.Steps, LayerStep{
				Layer: LayerPVF, Kind: "pvf." + op.Kind, Status: StepBlocked,
				Reason: fmt.Sprintf("pvf 层第 %d 条动作 kind 未知", i+1),
			})
		}
	}
	return nil
}

// planClient 求解客户端层。
func (p *LayerPlan) planClient(client string, reg *Registry) error {
	l := p.Manifest.Layers.Client
	if l == nil {
		return nil
	}
	for _, op := range l.Ops {
		step := LayerStep{Layer: LayerClient, Kind: op.Kind, Target: op.Target, Source: op.Source, Note: op.Note}
		owner := reg.ownerOf(op.Target)
		if owner != "" && !strings.EqualFold(owner, p.Manifest.ID) {
			step.Status = StepBlocked
			step.Reason = fmt.Sprintf("目标已被 mod %s 占用", owner)
			p.Steps = append(p.Steps, step)
			continue
		}
		// mine 表示"这个目标正是本 mod 上次落的位"：升级时它会先被还原，于是这些
		// "新增不允许覆盖"的步骤就不再是覆盖别人的文件，而是新版本接管自己的旧落位。
		mine := p.upgrading() && owner != "" && strings.EqualFold(owner, p.Manifest.ID)
		switch op.Kind {
		case KindFileAdd:
			want, herr := p.Manifest.packedContentSHA(LayerClient, op.Source, op.SHA256)
			if herr != nil {
				// 读不出包内内容 = 这条动作根本没内容可落，不能靠"猜"放行。
				step.Status, step.Reason = StepBlocked, herr.Error()
				p.Steps = append(p.Steps, step)
				continue
			}
			exists, same, err := targetState(client, op.Target, want)
			switch {
			case err != nil:
				step.Status, step.Reason = StepBlocked, err.Error()
			case !exists:
				step.Status = StepApply
			case same:
				step.Status, step.Reason = StepSkip, "目标已是该内容"
			case mine:
				step.Status = StepApply
				step.Note = upgradeNote(step.Note, client, op.Target)
			default:
				step.Status = StepBlocked
				step.Reason = "目标已存在且内容不同（file.add 不允许覆盖；请改用 file.replace）"
			}
			step.Restorable = true
		case KindFileRepl:
			status, reason, _ := classifyReplace(client, op.Target)
			step.Status, step.Reason = status, reason
			step.Restorable = true
		case KindExePatch:
			got, _, _ := FileSHA256(filepath.Join(client, filepath.FromSlash(op.Target)))
			prevSHA := ""
			if pe := p.prevEntry(op.Target); pe != nil {
				prevSHA = pe.InstalledSHA256
			}
			switch {
			case got == "":
				step.Status, step.Reason = StepBlocked, "目标不存在"
			case strings.EqualFold(got, op.SourceSHA256):
				step.Status = StepApply
			case op.SourceSHA256 == "":
				// 清单没声明原始哈希：没有任何整文件判据可用，是否可打由安装时的
				// 逐字节 before 校验决定（applyBytePatches）。计划阶段不能替它下结论，
				// 所以按"执行"处理，并把这件事说明白。
				step.Status = StepApply
				step.Note = strings.TrimSpace(step.Note + "；清单未声明 sourceSHA256：按逐字节 before 校验决定可否施加")
			case mine && prevSHA != "" && strings.EqualFold(got, prevSHA):
				// 现场正是旧版本打过的补丁：开工时先还原备份（原始 EXE），随后重放补丁。
				step.Status = StepApply
				step.Note = upgradeNote(step.Note, client, op.Target)
			default:
				// 业主 2026-10-06：整文件哈希门不再阻断安装。
				// 挡住的从来不是"打错补丁"，而是"这个 EXE 我不认识"（换过客户端/重打包就会被一律拒绝）；
				// 补丁是否落对位置由下面每一处 offset 的 before 字节比对逐条证明。
				step.Status = StepApply
				step.Note = strings.TrimSpace(step.Note +
					fmt.Sprintf("；整文件哈希与声明不同（现场 %s ≠ 声明 %s）：不再阻断，按逐字节 before 校验施加",
						short(got), short(op.SourceSHA256)))
			}
			step.Restorable = true
		default:
			step.Status, step.Reason = StepBlocked, "未知 kind"
		}
		p.Steps = append(p.Steps, step)
	}
	return nil
}

// upgradeNote 给"升级接管旧落位"的步骤补一句说明（现场哈希 + 会先还原备份）。
func upgradeNote(note, client, target string) string {
	cur, _, _ := FileSHA256(filepath.Join(client, filepath.FromSlash(target)))
	base := "升级：先按备份还原本 mod 旧版本落位的文件（现场 " + short(cur) + "）再重放"
	if strings.TrimSpace(note) == "" {
		return base
	}
	return note + "；" + base
}

// planResource 求解资源层。
func (p *LayerPlan) planResource(client string, reg *Registry) error {
	l := p.Manifest.Layers.Resource
	if l == nil {
		return nil
	}
	for _, op := range l.Ops {
		owner := reg.ownerOf(op.Target)
		if owner != "" && !strings.EqualFold(owner, p.Manifest.ID) {
			p.Steps = append(p.Steps, LayerStep{
				Layer: LayerResource, Kind: op.Kind, Target: op.Target,
				Status: StepBlocked, Reason: fmt.Sprintf("目标已被 mod %s 占用", owner),
			})
			continue
		}
		mine := p.upgrading() && owner != "" && strings.EqualFold(owner, p.Manifest.ID)
		switch op.Kind {
		case ResKindArchiveAdd:
			want, herr := p.Manifest.packedContentSHA(LayerResource, op.Source, op.SHA256)
			if herr != nil {
				p.Steps = append(p.Steps, LayerStep{
					Layer: LayerResource, Kind: op.Kind, Target: op.Target, Source: op.Source,
					Status: StepBlocked, Reason: herr.Error(),
				})
				continue
			}
			exists, same, err := targetState(client, op.Target, want)
			step := LayerStep{Layer: LayerResource, Kind: op.Kind, Target: op.Target, Source: op.Source,
				Note: op.Note, Restorable: true}
			switch {
			case err != nil:
				step.Status, step.Reason = StepBlocked, err.Error()
			case !exists:
				step.Status = StepApply
			case same:
				step.Status, step.Reason = StepSkip, "目标已是该内容"
			case mine:
				// 同 id 升级：旧落位会先按备份还原，于是这里不再是"覆盖别人的归档"。
				step.Status = StepApply
				step.Note = upgradeNote(step.Note, client, op.Target)
			default:
				step.Status, step.Reason = StepBlocked, "目标已存在且内容不同（npk.add 不允许覆盖）"
			}
			p.Steps = append(p.Steps, step)
		case ResKindArchiveReplace:
			status, reason, _ := classifyReplace(client, op.Target)
			p.Steps = append(p.Steps, LayerStep{
				Layer: LayerResource, Kind: op.Kind, Target: op.Target, Source: op.Source,
				Status: status, Reason: reason, Note: op.Note, Restorable: true,
			})
		case ResKindEntries:
			for _, e := range op.Entries {
				exists := fileExists(filepath.Join(client, filepath.FromSlash(e.Archive)))
				step := LayerStep{
					Layer: LayerResource, Kind: op.Kind, Target: e.Archive + "!" + e.Entry,
					Source: e.Source, Note: e.Note, Restorable: true,
				}
				if !exists {
					step.Status, step.Reason = StepBlocked, "目标 NPK 不存在（条目级覆盖不做新建）"
				} else {
					step.Status = StepApply
					step.Note = strings.TrimSpace(e.Note + " 条目级覆盖，归档其余内容逐字节保留")
				}
				p.Steps = append(p.Steps, step)
			}
		case ResKindIndexRebuild:
			step := LayerStep{
				Layer: LayerResource, Kind: op.Kind, Target: op.Target, Source: op.Script,
				Status: StepApply, Note: strings.TrimSpace(op.Note + " 重建 NPK 索引（先备份原索引）"),
				Restorable: true,
			}
			// npk.index 是脚本型动作（runIndexRebuild 里调 resolvePwsh），同样在计划阶段拦。
			if p.pwshReason != "" {
				step.Status, step.Reason = StepBlocked, p.pwshReason
			}
			p.Steps = append(p.Steps, step)
		}
	}
	return nil
}

// ---------------------------------------------------------------------------
// 小工具
// ---------------------------------------------------------------------------

func (m *Manifest2) manifestSHA() string {
	if len(m.manifest) == 0 {
		return ""
	}
	return sha256Hex(m.manifest)
}

// packedContentSHA 返回一条"包内资源"动作**实际会落位的那份内容**的哈希。
//
// 为什么需要它（2026-10-06「去除 hash 校验」的必然推论）：清单声明 sha256 变成可选之后，
// 计划阶段判"目标是不是已经就位"（file.add / npk.add 的幂等判定）不能再用声明值 ——
// 声明为空时拿空串去比，任何已存在的目标都会被判成"内容不同"，于是重装同一份包反而被阻断。
// 判据因此收敛成一条：**包内那份内容的实测哈希**（声明了就用声明值，省一次解压）。
func (m *Manifest2) packedContentSHA(layer, source, declared string) (string, error) {
	if declared != "" {
		return declared, nil
	}
	pkg, err := OpenPackage(m.pkg, m.fromDir)
	if err != nil {
		return "", err
	}
	defer pkg.Close()
	member := cleanLayerSource(layer, source)
	sha, _, err := pkg.HashOf(member)
	if err != nil {
		return "", fmt.Errorf("%s 层读取包内 %s 失败：%w", layer, member, err)
	}
	return sha, nil
}

// targetState 返回（是否存在，内容是否等于期望哈希）。
func targetState(client, target, want string) (bool, bool, error) {
	full := filepath.Join(client, filepath.FromSlash(target))
	got, _, err := FileSHA256(full)
	if err != nil {
		return false, false, err
	}
	if got == "" {
		return false, false, nil
	}
	return true, strings.EqualFold(got, want), nil
}

// classifyReplace 判定"替换一个已存在文件"这一步的状态。
func classifyReplace(client, target string) (status, reason, originalSHA string) {
	full := filepath.Join(client, filepath.FromSlash(target))
	got, _, err := FileSHA256(full)
	if err != nil {
		return StepBlocked, err.Error(), ""
	}
	if got == "" {
		return StepBlocked, "目标不存在（file.replace 要求先有原文件；新增请用 file.add）", ""
	}
	return StepApply, "", got
}

func replaceNote(originalSHA, note string) string {
	base := "原文件先备份（" + short(originalSHA) + "），卸载时逐字节还原"
	if strings.TrimSpace(note) == "" {
		return base
	}
	return note + "；" + base
}

func fileExists(p string) bool {
	st, err := osStat(p)
	return err == nil && !st.IsDir()
}

// pkgHasFileWithExt 报告包内某个目录（含子目录）下是否存在指定后缀的文件。
func pkgHasFileWithExt(m *Manifest2, dir, ext string) bool {
	pkg, err := OpenPackage(m.pkg, m.fromDir)
	if err != nil {
		return false
	}
	defer pkg.Close()
	members, err := pkg.Members()
	if err != nil {
		return false
	}
	prefix := strings.TrimSuffix(dir, "/") + "/"
	for _, name := range members {
		if strings.HasPrefix(name, prefix) && strings.HasSuffix(strings.ToLower(name), ext) {
			return true
		}
	}
	return false
}

// sortedUnique 去重排序，供输出稳定。
func sortedUnique(in []string) []string {
	seen := map[string]bool{}
	var out []string
	for _, s := range in {
		if s == "" || seen[s] {
			continue
		}
		seen[s] = true
		out = append(out, s)
	}
	sort.Strings(out)
	return out
}
