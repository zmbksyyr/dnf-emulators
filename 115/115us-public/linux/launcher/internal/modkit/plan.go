package modkit

import (
	"fmt"
	"path/filepath"
	"strings"
)

// 计划步骤状态：v1（扁平 mounts）与 v2（四层）**共用同一套状态字面量**，
// 这样 CLI 与日志对两种清单说的是同一种话。StepApply / StepBlocked 的定义在
// layerplan.go（四层那一侧），这里只补 v1 特有的两个。
const (
	StepAlready  = "already"  // 现场与清单一致（幂等重放）
	StepConflict = "conflict" // 与其它 mod 或第三方改动冲突，拒绝
)

// PlanStep 是一步挂载的执行决策；Plan 把全部步骤与阻塞原因汇总给操作者。
type PlanStep struct {
	Mount  *Mount
	Status string
	Detail string
}

type Plan struct {
	Mod       *Manifest
	Steps     []*PlanStep
	Conflicts int
	Blocked   []string
	Apply     int
	Already   int
}

// BuildPlan 求解"这个 mod 现在能不能装、每一步会做什么"。
// 只读：绝不改盘。冲突与阻塞任何一条存在，整体都不允许执行。
func BuildPlan(client string, m *Manifest, reg *Registry, pwshPath string) (*Plan, error) {
	plan := &Plan{Mod: m}
	for _, dep := range m.Requires {
		if reg.find(dep) == nil {
			plan.Blocked = append(plan.Blocked, fmt.Sprintf("缺少依赖 mod：%s（请先安装）", dep))
		}
	}
	// 同一清单内先声明目标所有权，再对每一步做现场判定。
	claims := map[string]string{}
	for i := range m.Mounts {
		mt := &m.Mounts[i]
		switch mt.Kind {
		case KindFileAdd, KindFileRepl, KindExePatch:
			key := normalizeKey(mt.Target)
			if prev, dup := claims[key]; dup {
				plan.Blocked = append(plan.Blocked,
					fmt.Sprintf("清单内部目标重复：%s（挂载 %s 与 %s）", mt.Target, prev, mt.Kind))
			}
			claims[key] = mt.Kind
		}
	}
	if rec := reg.find(m.ID); rec != nil && rec.ManifestSHA256 != "" &&
		rec.ManifestSHA256 != m.ManifestSHA() && len(rec.Entries) > 0 {
		// 已装 mod 的清单变了：按新清单重装需要先卸载，避免新旧条目交叉。
		plan.Blocked = append(plan.Blocked,
			"该 mod 已按另一份清单安装（清单哈希不同），请先 uninstall 再重新 install")
	}
	for i := range m.Mounts {
		mt := &m.Mounts[i]
		step := &PlanStep{Mount: mt}
		plan.Steps = append(plan.Steps, step)
		switch mt.Kind {
		case KindFileAdd:
			classifyFileAdd(client, m, reg, mt, step)
		case KindFileRepl:
			classifyFileReplace(client, m, reg, mt, step)
		case KindExePatch:
			classifyExePatch(client, m, reg, mt, step)
		case KindScriptRun:
			classifyScript(client, m, reg, mt, step, pwshPath)
		}
		switch step.Status {
		case StepConflict:
			plan.Conflicts++
		case StepAlready:
			plan.Already++
		case StepApply:
			plan.Apply++
		}
	}
	return plan, nil
}

func crossModConflict(reg *Registry, m *Manifest, target string) string {
	if owner := reg.ownerOf(target); owner != "" && !strings.EqualFold(owner, m.ID) {
		return fmt.Sprintf("目标 %s 已被 mod %s 占用", target, owner)
	}
	return ""
}

func classifyFileAdd(client string, m *Manifest, reg *Registry, mt *Mount, step *PlanStep) {
	if c := crossModConflict(reg, m, mt.Target); c != "" {
		step.Status, step.Detail = StepConflict, c
		return
	}
	live, _, err := FileSHA256(filepath.Join(client, filepath.FromSlash(mt.Target)))
	if err != nil {
		step.Status, step.Detail = StepBlocked, fmt.Sprintf("读取现场失败：%v", err)
		return
	}
	// 期望内容：清单声明优先；没声明（2026-10-06 起 size/sha256 是可选声明）就用源文件
	// 自己实测的哈希 —— 否则"内容是否一致"这条判据会退化成"永远判不一致"。
	want := mt.SHA256
	if want == "" && !strings.HasPrefix(mt.Source, "{work:") {
		if h, _, herr := FileSHA256(m.ResolveSource(client, mt.Source)); herr == nil {
			want = h
		}
	}
	switch {
	case live == "":
		step.Status = StepApply
	case want == "":
		// 既没有声明、也没有可比对的源（{work} 产物在计划期还不存在）：不能证明现场就是
		// 我们要落的那一份，"新增不允许覆盖"这条语义继续成立。
		step.Status, step.Detail = StepConflict,
			fmt.Sprintf("目标已存在且清单未声明哈希，无法判定是否同一份内容：%s", mt.Target)
	case strings.EqualFold(live, want):
		step.Status, step.Detail = StepAlready, "现场与清单一致"
	default:
		step.Status, step.Detail = StepConflict,
			fmt.Sprintf("目标已存在且内容不同：%s（现场 %s）", mt.Target, short(live))
	}
}

func classifyFileReplace(client string, m *Manifest, reg *Registry, mt *Mount, step *PlanStep) {
	if c := crossModConflict(reg, m, mt.Target); c != "" {
		step.Status, step.Detail = StepConflict, c
		return
	}
	entry := findEntry(reg, m.ID, mt.Target)
	live, _, err := FileSHA256(filepath.Join(client, filepath.FromSlash(mt.Target)))
	if err != nil {
		step.Status, step.Detail = StepBlocked, fmt.Sprintf("读取现场失败：%v", err)
		return
	}
	switch {
	case entry != nil && strings.EqualFold(live, entry.InstalledSHA256):
		step.Status, step.Detail = StepAlready, "已按本清单应用"
	case entry != nil && live != "" && !strings.EqualFold(live, entry.OriginalSHA256):
		step.Status, step.Detail = StepConflict,
			fmt.Sprintf("现场被第三方改动，保留现场：%s（现场 %s）", mt.Target, short(live))
	case live == "":
		if entry != nil && entry.OriginalSHA256 == "" {
			// 之前替换的原文件本身不存在（如 Fonts 新字体），按新增补齐。
			step.Status = StepApply
			return
		}
		step.Status, step.Detail = StepConflict, fmt.Sprintf("替换目标不存在：%s", mt.Target)
	default:
		step.Status = StepApply
	}
}

func classifyExePatch(client string, m *Manifest, reg *Registry, mt *Mount, step *PlanStep) {
	if c := crossModConflict(reg, m, mt.Target); c != "" {
		step.Status, step.Detail = StepConflict, c
		return
	}
	live, _, err := FileSHA256(filepath.Join(client, filepath.FromSlash(mt.Target)))
	if err != nil {
		step.Status, step.Detail = StepBlocked, fmt.Sprintf("读取现场失败：%v", err)
		return
	}
	entry := findEntry(reg, m.ID, mt.Target)
	switch {
	case live == "":
		step.Status, step.Detail = StepConflict, fmt.Sprintf("目标不存在：%s", mt.Target)
	case entry != nil && strings.EqualFold(live, entry.InstalledSHA256):
		step.Status, step.Detail = StepAlready, "补丁已应用"
	case entry != nil && strings.EqualFold(live, entry.OriginalSHA256):
		step.Status = StepApply
	case mt.SourceSHA256 == "":
		// 清单没声明原始哈希：没有任何整文件判据，按执行处理，可否施加由逐字节 before 校验决定。
		step.Status, step.Detail = StepApply, "清单未声明 sourceSHA256：按逐字节 before 校验决定可否施加"
	case strings.EqualFold(live, mt.SourceSHA256):
		step.Status = StepApply
	default:
		// 业主 2026-10-06：整文件哈希门不再阻断安装（详见 v2 的 planClient 与 applyBytePatches）。
		step.Status = StepApply
		step.Detail = fmt.Sprintf("整文件哈希与声明不同（现场 %s，声明 %s）：不再阻断，按逐字节 before 校验施加",
			short(live), short(mt.SourceSHA256))
	}
}

func classifyScript(client string, m *Manifest, reg *Registry, mt *Mount, step *PlanStep, pwshPath string) {
	if pwshPath == "" {
		step.Status, step.Detail = StepBlocked, "未找到 pwsh（PowerShell 7+）；可用 --pwsh 指定便携版路径"
		return
	}
	// 幂等：同名工作目录的 script 步骤已应用且 touches 现场一致 → already。
	rec := reg.find(m.ID)
	if rec != nil {
		for _, e := range rec.Entries {
			if e.Kind != KindScriptRun || e.Work != scriptWorkName(mt) {
				continue
			}
			match := true
			for _, t := range mt.Touches {
				te := findEntry(reg, m.ID, t)
				live, _, err := FileSHA256(filepath.Join(client, filepath.FromSlash(t)))
				if err != nil || te == nil || live == "" || !strings.EqualFold(live, te.InstalledSHA256) {
					match = false
					break
				}
			}
			if match {
				step.Status, step.Detail = StepAlready, "脚本步骤已应用"
				return
			}
		}
	}
	step.Status = StepApply
}

func findEntry(reg *Registry, modID, target string) *Entry {
	rec := reg.find(modID)
	if rec == nil {
		return nil
	}
	key := normalizeKey(target)
	for i := range rec.Entries {
		if normalizeKey(rec.Entries[i].Target) == key {
			return &rec.Entries[i]
		}
	}
	return nil
}

// Format 把计划渲染成给操作者看的逐行报告。
func (p *Plan) Format() []string {
	lines := []string{fmt.Sprintf("MOD %s（%s）：%d 步执行 / %d 步已应用 / %d 冲突 / %d 阻塞",
		p.Mod.ID, p.Mod.Name, p.Apply, p.Already, p.Conflicts, len(p.Blocked))}
	for _, b := range p.Blocked {
		lines = append(lines, "  [阻塞] "+b)
	}
	for _, s := range p.Steps {
		label := mountLabel(s.Mount)
		switch s.Status {
		case StepApply:
			lines = append(lines, fmt.Sprintf("  [执行] %s %s", s.Mount.Kind, label))
		case StepAlready:
			lines = append(lines, fmt.Sprintf("  [已应用] %s %s（%s）", s.Mount.Kind, label, s.Detail))
		case StepConflict:
			lines = append(lines, fmt.Sprintf("  [冲突] %s %s：%s", s.Mount.Kind, label, s.Detail))
		case StepBlocked:
			lines = append(lines, fmt.Sprintf("  [阻塞] %s %s：%s", s.Mount.Kind, label, s.Detail))
		}
	}
	return lines
}

// short 把哈希截成可读前缀。
func short(h string) string {
	if len(h) > 12 {
		return h[:12] + "…"
	}
	return h
}
