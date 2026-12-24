// localguard.go —— 本地改动保护：更新只覆盖"启动器自己同步下来的"文件。
//
// 业主 2026-10-06 口径：「我本地修改的更新的需要保留」。要修的是这一次现场：
// 19:50 点「更新到最新」之后，98 个**上游根本没改动过**的服务端文件被整份改回上游版本，
// 树里的巴卡尔团本 / 调律倍率 / 边境返利计划等交付包改动一起被抹掉，紧接着强制编译失败
// （internal/dungeon/raid_boss.go: unknown field Rank …），只能从
// runtime/update-backup/20261006-195019 里逐个捡回来。
//
// 根因不在"覆盖"这个动作，而在**判据**：清单阶段（DiffTextFiles / ReconcileTree）判的是
//
//	「本地内容 != 上游内容」
//
// 而这条判据分不清两件性质完全相反的事：
//
//	① 本地被业主/玩家**改过** —— 要保留（本次要修的）；
//	② 本地停在**上游的旧版本** —— 要更新，这正是"对账自愈"想修的那种。
//
// 旧实现一律按 ② 处理，于是 ① 每次同步都被无声抹掉（只在 update-backup 里留一份，
// 而那份还会被下次更新按"只留最近几次"清掉）。
//
// 现在的判据是「**这份内容是不是启动器自己同步下来的**」，两个参照先近后远：
//
//  1. 应用台账 runtime/update-applied.json —— 启动器上一次同步**写下的内容**（逐文件
//     blob SHA）。本地与它一致 = 没人动过 = 可以更新；不一致 = 有人动过 = 放过。
//     这是**离线**判据：正常路径下一次都不用联网。
//  2. 基线提交的上游清单 —— 台账里还没有这个路径时（本特性上线后的第一次同步，或这台
//     机器从没同步过这个文件）问一次上游：本地与基线内容一致 = 同步下来的原样 = 可以
//     更新；不一致 = 本地改过 / 本地自建 = 放过。问过的结论（本地那份的 SHA）记进台账
//     的 keep 段，同一份内容下次不必再问。
//
// 两个参照都拿不到（基线提交取不到、清单被截断）：**保守放过**并如实提示 ——
// 宁可不更新，也不在"不知道本地是不是有人改过"的时候拿上游盖掉别人的东西。
//
// 放过的只是"覆盖/删除"这个动作：本地根本没有这个文件时照旧补齐（没有可丢的东西），
// 上游新增的文件也照旧新增 —— 那两条是"缺失自愈"的主体价值，不受影响。
//
// 强制对齐上游的口子（应急）：Options.Force，或环境变量 DFO_UPDATE_FORCE=1。
// 界面上还没有这个开关，属于后续项（业主点头后再走"改界面 = 重编 exe"那条链）。
package update

import (
	"context"
	"encoding/json"
	"errors"
	"net/http"
	"os"
	"path"
	"path/filepath"
	"sort"
	"strings"
	"time"

	"dfolauncher/internal/config"
)

const (
	// appliedLedgerName 是应用台账的文件名。
	//
	// 为什么放在 server/work/dfo-lan/runtime/ 下：那一整段被 localOnlyDir 判据排除，
	// 所以台账自身永远不会被更新通道覆盖或删除；cacheclean 的清理目标（pvf-cache、
	// roles_*、update-cache、update-backup、pvfinspect-primer）与 resources 的清理
	// 规则（*.bak / *.old / *.part / *.building 之类）也都不碰它。
	appliedLedgerName = "update-applied.json"
	// preservedReportName 是"本次放过了哪些文件"的报告（业主排查用）。
	preservedReportName = "update-preserved.json"
	// ForceEnv 是"强制对齐上游"的应急开关：=1 / true / yes / on 生效。
	ForceEnv = "DFO_UPDATE_FORCE"
)

// appliedLedger 是应用台账：逐文件记下"启动器写过什么"与"判定为本地改动的本地内容"。
//
// 两个段的语义必须分清（弄混就会把本地改动冻结或者反过来被覆盖）：
//
//	files —— 启动器上一次同步**写下**的内容的 blob SHA。本地与它一致 ⇒ 可以覆盖/删除。
//	keep  —— 已经判定为"本地改过"的那份**本地内容**的 blob SHA。本地与它一致 ⇒ 放过，
//	         而且不必再去问基线（这是"每台机器只问一次上游"的关键）。
type appliedLedger struct {
	Endpoint  string            `json:"endpoint,omitempty"`
	Branch    string            `json:"branch,omitempty"`
	SHA       string            `json:"sha,omitempty"`
	UpdatedAt string            `json:"updated_at,omitempty"`
	Files     map[string]string `json:"files,omitempty"`
	Keep      map[string]string `json:"keep,omitempty"`
}

// serverRuntimeDir 返回服务端运行时目录（本地专有，不参与上游对账）。
func serverRuntimeDir(root string) string {
	return filepath.Join(root, "server", "work", "dfo-lan", "runtime")
}

// AppliedLedgerPath 返回应用台账路径（诊断与单测用）。
func AppliedLedgerPath(root string) string {
	return filepath.Join(serverRuntimeDir(root), appliedLedgerName)
}

// PreservedReportPath 返回"本地改动保留报告"的路径（诊断与单测用）。
func PreservedReportPath(root string) string {
	return filepath.Join(serverRuntimeDir(root), preservedReportName)
}

// loadAppliedLedger 读应用台账；文件缺失或损坏时返回空台账（**不报错**）。
//
// 与 stageState 同一口径：台账只是判据，盘上的内容才是本体。坏了就退化成"问基线"，
// 不该让一次同步直接失败。
func loadAppliedLedger(root string) appliedLedger {
	lg := appliedLedger{Files: map[string]string{}, Keep: map[string]string{}}
	data, err := os.ReadFile(AppliedLedgerPath(root))
	if err != nil {
		return lg
	}
	var got appliedLedger
	if err := json.Unmarshal(config.TrimBOM(data), &got); err != nil {
		return lg
	}
	if got.Files != nil {
		lg.Files = got.Files
	}
	if got.Keep != nil {
		lg.Keep = got.Keep
	}
	lg.Endpoint, lg.Branch, lg.SHA, lg.UpdatedAt = got.Endpoint, got.Branch, got.SHA, got.UpdatedAt
	return lg
}

// saveAppliedLedger 原子写台账（先写 .tmp 再改名）。
func saveAppliedLedger(root string, lg appliedLedger) error {
	if strings.TrimSpace(root) == "" {
		return errors.New("没有整合包根目录，无法记录应用台账")
	}
	lg.UpdatedAt = time.Now().Format(time.RFC3339)
	data, err := json.MarshalIndent(lg, "", "  ")
	if err != nil {
		return err
	}
	data = append(data, '\n')
	p := AppliedLedgerPath(root)
	if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
		return err
	}
	tmp := p + ".tmp"
	if err := os.WriteFile(tmp, data, 0o644); err != nil {
		return err
	}
	if err := os.Rename(tmp, p); err != nil {
		_ = os.Remove(tmp)
		return os.WriteFile(p, data, 0o644) // 目标被占（编辑器/杀软）时退回直接覆盖
	}
	return nil
}

// PreservedFile 是本次为保护本地改动而放过的文件（上游本次提交**没有**动它）。
type PreservedFile struct {
	Path   string     `json:"path"`
	Action FileAction `json:"action"`
	Reason string     `json:"reason"`
}

// 放过原因（写进日志与报告：业主一眼看得出为什么这个文件没更新）。
const (
	reasonLocalEdit      = "本地内容与启动器上次写下的不一致（本地改过）"
	reasonBaselineDiff   = "本地内容与基线提交不一致（本地改过或停在更旧的版本）"
	reasonLocalOnly      = "基线提交里没有这个文件（本地自建）"
	reasonNoBaselineTree = "取不到基线提交的文件清单，无法判定（已保守保留）"
)

// preservedReport 是"本次放过了哪些文件 / 哪些因冲突对齐了上游"的落盘报告。
type preservedReport struct {
	Endpoint  string          `json:"endpoint"`
	Branch    string          `json:"branch"`
	TargetSHA string          `json:"target_sha"`
	Baseline  string          `json:"baseline"`
	At        string          `json:"at"`
	Count     int             `json:"count"`
	ForceEnv  string          `json:"force_env"`
	Files     []PreservedFile `json:"files"`
	// Aligned 是本次"两边都改"的冲突文件：本地保留会导致新旧混装/编译失败（例：上游新增
	// 常量并让其它文件引用，本地保留的旧版没定义它），所以不再保留，改为对齐上游目标版本；
	// 本地版在落地前已整体备份进 update-backup/<时间戳>/，可找回。
	Aligned []string `json:"aligned,omitempty"`
}

// forceLocalOverwrite 报告本次是否"强制对齐上游"（放过本地改动）。
func forceLocalOverwrite(opt Options) bool {
	if opt.Force {
		return true
	}
	switch strings.ToLower(strings.TrimSpace(os.Getenv(ForceEnv))) {
	case "1", "true", "yes", "on":
		return true
	}
	return false
}

// localGuard 判定一次同步里哪些文件必须放过（带上懒加载的基线清单）。
type localGuard struct {
	root     string
	ledger   appliedLedger
	tree     map[string]string // 基线提交的 path → blob SHA
	treeDone bool
	treeErr  error
}

// newLocalGuard 读台账并准备好判据。
func newLocalGuard(root string) *localGuard {
	lg := loadAppliedLedger(root)
	return &localGuard{root: root, ledger: lg}
}

// baselineTree 取基线提交的 server/ 清单（只取一次；失败也记住，不反复撞）。
func (g *localGuard) baselineTree(ctx context.Context, client *http.Client, a API, baseline string) (map[string]string, error) {
	if g.treeDone {
		return g.tree, g.treeErr
	}
	g.treeDone = true
	baseline = strings.TrimSpace(baseline)
	if baseline == "" {
		g.treeErr = errors.New("没有基线提交号")
		return nil, g.treeErr
	}
	tree, err := UpstreamTree(ctx, client, a, baseline, "server")
	if err != nil {
		g.treeErr = err
		return nil, err
	}
	g.tree = tree
	return tree, nil
}

// ours 判定"本地这份内容是不是启动器同步下来的原样"。
//
// 返回 ours=true 表示可以覆盖/删除；false 时第二个返回值说明为什么放过。
func (g *localGuard) ours(ctx context.Context, client *http.Client, a API, baseline, rel, full string) (bool, string) {
	// 1) 台账：启动器上次写下的内容。
	if want := strings.TrimSpace(g.ledger.Files[rel]); want != "" {
		if same, err := fileMatchesBlob(full, want); err == nil && same {
			return true, ""
		}
		// 台账说是我们写的、本地却对不上：本地改过（这一条不需要联网，最可靠）。
		return false, reasonLocalEdit
	}
	// 2) 台账的 keep 段：同一份本地内容之前已经判过"放过"，不必再问基线。
	if seen := strings.TrimSpace(g.ledger.Keep[rel]); seen != "" {
		if same, err := fileMatchesBlob(full, seen); err == nil && same {
			return false, reasonLocalEdit
		}
	}
	// 3) 问基线提交：本地与基线内容一致 = 同步下来的原样（没人动过）。
	tree, err := g.baselineTree(ctx, client, a, baseline)
	if err != nil {
		return false, reasonNoBaselineTree
	}
	want, ok := tree[rel]
	if !ok {
		// 基线里没有这个文件、本地却有：本地自建的（不是我们同步下来的东西）。
		return false, reasonLocalOnly
	}
	if same, err := fileMatchesBlob(full, want); err == nil && same {
		return true, ""
	}
	return false, reasonBaselineDiff
}

// isUpstreamConflict 判断"本地改动文件是否同时被上游本次提交修改"（两边都改）。
//
// ⚠️ 判据的**唯一**来源是 upstreamTouched（compare 基线与目标后，上游自己动过的文件），
// **不是**入参里的 action。这一点是修一次真实现场换来的，理由必须写在这里：
// 传给 filterChanges 的清单是"上游目标内容 vs 本地内容"的**全量**对账结果，只要两边内容不同
// 就会产生一条 ActionUpdate —— 而这个差异既可能是"上游改了本地没跟上"，也可能是"本地改过"，
// 两者在清单里**长得一模一样**。拿 action 当判据，等于把本地改动一律当成冲突。
//
// 于是出了这么个现场：本机的服务端源码一直由业主自己维护（本地有 42 个文件的改动），
// 某次同步时基线正好等于目标（上游没有新提交），清单里的 42 条**全是本地改动**，
// 却被当成"两边都改"整份覆盖回上游版本 —— 本地新增的定义丢了、引用方还在，
// go build 直接 `undefined: protocol.EquipmentCraftFailure`，更新后必然编译失败。
//
// 基线 == 目标时 upstreamTouched 为空，本函数一律返回 false ⇒ 全部保留本地改动，
// 上面那个现场也就不再发生。
//
// 另外两条：只有"判不出本地是否改过"（基线树取不到）不算冲突 —— 那只是保守保留，
// 不是两边都改；本地自建 + 上游删除也谈不上"两边都改"（上游删的是它清单里没有的文件）。
func isUpstreamConflict(action FileAction, reason, rel string, upstreamTouched map[string]bool) bool {
	if reason == reasonNoBaselineTree {
		return false
	}
	if reason == reasonLocalOnly && action != ActionUpdate {
		return false
	}
	if len(upstreamTouched) == 0 {
		// 上游这次一个 server/ 文件都没动 ⇒ 清单里的差异全部来自本地改动 ⇒ 没有冲突。
		return false
	}
	if !upstreamTouched[path.Clean(filepath.ToSlash(rel))] {
		return false
	}
	return action == ActionUpdate || action == ActionDelete
}

// filterChanges 从本次清单里摘出"必须放过"的文件（放过的文件不下载、不写、也不删），
// 并分离出"两边都改"的冲突文件 —— 它们**不放过**：本地保留旧版、上游引用方已更新时就是
// 新旧混装/编译失败的高发源（例：上游新增常量并让其它文件引用，本地保留的旧版没定义它）。
// git pull 遇到这种情况会报冲突拒绝；这里改为**对齐上游目标版本**，本地版在落地前会随
// 整体备份进 update-backup/<时间戳>/，可找回。只有上游本次提交没动的本地改动才保留。
//
// 本地没有这个文件的条目一律放行：新增没有可丢的东西，删除本来就无事可做。
func (g *localGuard) filterChanges(ctx context.Context, client *http.Client, a API, baseline string,
	changes []FileChange, upstreamTouched map[string]bool) ([]FileChange, []PreservedFile, []string) {
	kept := make([]FileChange, 0, len(changes))
	var preserved []PreservedFile
	var aligned []string
	for _, f := range changes {
		full := filepath.Join(g.root, filepath.FromSlash(f.Path))
		if !fileExists(full) {
			kept = append(kept, f)
			continue
		}
		ok, reason := g.ours(ctx, client, a, baseline, f.Path, full)
		if ok {
			kept = append(kept, f)
			continue
		}
		if isUpstreamConflict(f.Action, reason, f.Path, upstreamTouched) {
			// 两边都改：不再保留本地版，按上游目标对齐（本地版由落地前的整体备份兜底）。
			aligned = append(aligned, f.Path)
			kept = append(kept, f)
			continue
		}
		// 上游本次提交没动这个文件：本地改动保留（业主 2026-10-06 口径）。
		// 记下"这份本地内容已判定为本地改动"：同一份内容下次不必再问基线。
		if sum, err := fileBlobSHA(full); err == nil && sum != "" {
			g.ledger.Keep[f.Path] = sum
		}
		preserved = append(preserved, PreservedFile{Path: f.Path, Action: f.Action, Reason: reason})
	}
	sort.Slice(preserved, func(i, j int) bool { return preserved[i].Path < preserved[j].Path })
	sort.Strings(aligned)
	return kept, preserved, aligned
}

// applyLocalGuard 是暂存阶段的一道闸门：把本地改动过的文件从清单里摘出来，并把结论
// 落进报告与台账（台账在**落地成功后**才写，见 recordAppliedLedger）。
//
// 返回摘出来的文件（供日志/结果展示）。opt.Force 或 DFO_UPDATE_FORCE=1 时整道闸门不生效
// （业主口径：本地改动要保留，但得留一个"我知道我在做什么"的口子）。
func applyLocalGuard(ctx context.Context, client *http.Client, a API, opt Options, res CheckResult,
	changes []FileChange) ([]FileChange, []PreservedFile, []string, *localGuard) {
	if forceLocalOverwrite(opt) {
		if opt.Log != nil && len(changes) > 0 {
			opt.Log.Warn("已按「强制对齐上游」执行（%s 生效）：本地改动会被覆盖，逐文件备份仍保留", ForceEnv)
		}
		return changes, nil, nil, nil
	}
	guard := newLocalGuard(opt.Root)
	kept, preserved, aligned := guard.filterChanges(ctx, client, a, res.Baseline, changes, res.UpstreamTouched)
	if len(preserved) == 0 && len(aligned) == 0 {
		removePreservedReport(opt.Root)
		return kept, nil, nil, guard
	}
	writePreservedReport(opt, res, preserved, aligned)
	if opt.Log != nil {
		if len(aligned) > 0 {
			opt.Log.Warn("其中 %d 个本地改动文件上游本次提交也修改了（两边都改）：为避免新旧混装/编译失败，已按上游目标对齐（本地版保留在 update-backup 备份，可找回）：%s",
				len(aligned), strings.Join(trimList(aligned, 8), "、"))
		}
		if len(preserved) > 0 {
			paths := make([]string, 0, len(preserved))
			for _, p := range preserved {
				paths = append(paths, p.Path)
			}
			opt.Log.Warn("已保留 %d 个本地改动过的文件（本次不覆盖、也不删除）：%s",
				len(preserved), strings.Join(trimList(paths, 8), "、"))
			for _, p := range preserved {
				if p.Reason == reasonNoBaselineTree {
					opt.Log.Warn("其中有的文件判不出是不是本地改动（取不到基线清单），已保守保留；整份清单见 %s",
						relSlash(opt.Root, PreservedReportPath(opt.Root)))
					break
				}
			}
		}
		opt.Log.Info("完整清单见 %s；要强制对齐上游（覆盖这些本地改动）用环境变量 %s=1 再同步一次",
			relSlash(opt.Root, PreservedReportPath(opt.Root)), ForceEnv)
	}
	return kept, preserved, aligned, guard
}

// writePreservedReport 把放过清单与冲突对齐清单落盘（给业主排查；写完也仍是本地专有文件，不参与对账）。
func writePreservedReport(opt Options, res CheckResult, preserved []PreservedFile, aligned []string) {
	rep := preservedReport{
		Endpoint:  res.Endpoint,
		Branch:    res.Branch,
		TargetSHA: res.Remote.SHA,
		Baseline:  res.Baseline,
		At:        time.Now().Format(time.RFC3339),
		Count:     len(preserved),
		ForceEnv:  ForceEnv,
		Files:     preserved,
		Aligned:   aligned,
	}
	data, err := json.MarshalIndent(rep, "", "  ")
	if err != nil {
		return
	}
	data = append(data, '\n')
	p := PreservedReportPath(opt.Root)
	if err := os.MkdirAll(filepath.Dir(p), 0o755); err != nil {
		return
	}
	_ = os.WriteFile(p, data, 0o644)
}

// removePreservedReport 在"本次没有放过任何文件"时清掉上一次的报告：
// 留着会让排查的人以为这一次也保留了东西。
func removePreservedReport(root string) {
	_ = os.Remove(PreservedReportPath(root))
}

// recordAppliedLedger 在**落地成功之后**记台账：这一次真正写下的内容成为"我们的原样"，
// 被删掉的文件从台账里除名，顺带清掉本地已经不存在的陈旧条目。
//
// 为什么必须等落地成功：台账是"盘上这份内容是我们写的"的凭证。在暂存甚至失败回滚之后
// 就写它，会让下一次同步把"我们其实没写进去的内容"当成自己的原样 —— 于是本地那份真正
// 的改动反而被判成"没人动过"而被覆盖（方向正好反了）。
func recordAppliedLedger(opt Options, res CheckResult, changes []FileChange, guard *localGuard) error {
	// guard 为空 = 本次走了强制对齐（或没有清单）：仍然要维护台账，否则强制之后台账会
	// 停在旧内容上，下一次正常同步会把强制写下的内容误判成"本地改过"。
	lg := appliedLedger{Files: map[string]string{}, Keep: map[string]string{}}
	if guard != nil {
		lg = guard.ledger
	} else {
		lg = loadAppliedLedger(opt.Root)
	}
	if lg.Files == nil {
		lg.Files = map[string]string{}
	}
	if lg.Keep == nil {
		lg.Keep = map[string]string{}
	}
	for _, f := range changes {
		full := filepath.Join(opt.Root, filepath.FromSlash(f.Path))
		if !fileExists(full) {
			delete(lg.Files, f.Path)
			delete(lg.Keep, f.Path)
			continue
		}
		sum, err := fileBlobSHA(full)
		if err != nil || sum == "" {
			continue
		}
		lg.Files[f.Path] = sum
		delete(lg.Keep, f.Path) // 这份内容现在由启动器负责，不再算"本地改动"
	}
	// 清掉本地已经不存在的陈旧条目（删掉的、被别的路径清理掉的）。
	for p := range lg.Files {
		if !fileExists(filepath.Join(opt.Root, filepath.FromSlash(p))) {
			delete(lg.Files, p)
		}
	}
	for p := range lg.Keep {
		if !fileExists(filepath.Join(opt.Root, filepath.FromSlash(p))) {
			delete(lg.Keep, p)
		}
	}
	lg.Endpoint, lg.Branch, lg.SHA = res.Endpoint, res.Branch, res.Remote.SHA
	return saveAppliedLedger(opt.Root, lg)
}
