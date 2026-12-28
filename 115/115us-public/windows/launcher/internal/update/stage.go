// stage.go —— "先暂存、校验完整、再在空闲窗口落地" 的三段式更新（业主 2026-10-06 决策）。
//
// 为什么必须这么改（业主原话：「更新好容易失败，更新更稳的做法是下载到临时目录，更新完成后
// 在服务端空档期批量替换并检查完整性，删除临时资源以及过期资源」）：
//
//	现场（2026-10-06 01:05~01:07）：一次同步要取 2158 个文件，而玩家网络上
//	raw.githubusercontent.com **根本不解析**（getaddrinfow: no data of the requested type），
//	逐个文件的 raw GET 必然失败；旧实现却是**边下边往活树里写**（先删、再逐个下载覆盖），
//	于是每次失败都留下一个"半更新的树"（服务端还在跑的时候），回滚再把它拉回来；
//	而下载缓存又与临时文件混在同一处、每次重试都要重走一遍同样的路径。
//
// 现在的顺序（每一段都单独可失败、可续传、不破坏活树）：
//
//	① 暂存 Stage：所有文件先落到 <root>/runtime/update-staging/<sha>/（镜像仓库相对路径），
//	   带断点续传与"已备好并校验过"的台账（.stage-state.json）；活树一个字节都不动。
//	② 校验 VerifyStage：应用之前逐个核对（存在、大小、blob SHA），缺一个都不动手，
//	   并把缺哪些文件如实报出来。
//	③ 落地 ApplyStaged：只在**会话空闲**时做（launcher 把它排队到空闲钩子），
//	   从暂存区复制/删除 + 写基线，秒级完成、期间不联网；备份与整体回滚语义与从前一字不差。
//	④ 落地后核对：逐个核对落地结果（内容与暂存/上游一致、删除类确实不存在），
//	   对不上就回滚 —— "成功返回"依然等于"本地与上游一致"。
//	⑤ 清理（只有①~④全部成功才会走到这里）：删掉本次修订的暂存目录、其它修订的暂存目录、
//	   以及被取代的旧 update-cache；失败时**什么都不删**（.part 与台账正是下次续传的依据）。
package update

import (
	"context"
	"crypto/sha1"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"os"
	"path"
	"path/filepath"
	"sort"
	"strings"
	"sync"
	"time"

	"dfolauncher/internal/logbus"
)

// stagingRoot 是暂存区的根目录（包根下的 runtime/，不是 server/work/dfo-lan/runtime/）。
//
// 位置是刻意的：**不能**放进 server/work/dfo-lan/runtime/（旧 update-cache 就在那里）——
// 两个清理器会把它吃掉：cacheclean.Prune 在每次启动/更新后整目录删 <runtime>/update-cache，
// resources.Cleanup 会把受管目录里所有 *.part 形态的文件删掉。放在那里，"断点续传"的半截文件
// 与台账活不过一次启动，续传承诺就是空话。包根 runtime/ 两个清理器都不碰
// （.gitignore 里 /runtime/ 早已排除，说明这里本来就是本地运行产物的位置）。
func stagingRoot(root string) string {
	return filepath.Join(root, "runtime", "update-staging")
}

// StagingRoot 导出暂存区根目录（界面、诊断工具与测试都要能说清东西到底下到了哪里）。
func StagingRoot(root string) string { return stagingRoot(root) }

// stageDir 是某个目标提交的暂存目录：按修订分区，换目标就换目录，互不干扰。
func stageDir(root, sha string) string {
	return filepath.Join(stagingRoot(root), strings.ToLower(strings.TrimSpace(sha)))
}

// StagingDir 导出某个目标提交的暂存目录。
func StagingDir(root, sha string) string { return stageDir(root, sha) }

// stagePath 是暂存区里某个仓库相对路径的落盘位置（镜像仓库的目录结构）。
func stagePath(root, sha, rel string) string {
	return filepath.Join(stageDir(root, sha), filepath.FromSlash(rel))
}

// stageStateName 是进度台账的文件名。
//
// 放在镜像子树之上：仓库里参与更新的路径都在 server/ 下，这个点开头的小文件不可能与任何
// 上游路径同名。为什么必须有它：进程被杀（关启动器、断电）时，只靠"文件在不在"没法知道
// 它是不是**完整且校验过**的；台账记下每个已备好文件的 blob SHA 与大小，下次运行据此
// 零请求复用（见 Stage），落地前也据此再核对一遍（见 VerifyStage）。
const stageStateName = ".stage-state.json"

// stageCheckpoint 是台账落盘的检查点间隔（每备好这么多个文件写一次盘）。
//
// 为什么不每下一个文件都写：2158 个文件的整份 JSON 每次都重写一遍是 O(n²) 的白写。
// 为什么可以丢一小段：丢掉的条目下次靠"文件在 + blob SHA 对得上"就地复用（见 Stage ③），
// 最多是一小段文件多算一次本地 SHA-1，不会重下。
const stageCheckpoint = 16

// stageEntry 是台账里的一个文件条目（已完整下载并与上游清单校验过）。
type stageEntry struct {
	BlobSHA string `json:"blob_sha,omitempty"` // 上游 tree 给的 blob SHA（清单被截断时为空）
	Size    int64  `json:"size"`
	At      string `json:"at"`
}

// stageState 是暂存区的进度台账（进程重启后仍能继续的依据）。
type stageState struct {
	Endpoint     string                `json:"endpoint"`
	Branch       string                `json:"branch"`
	SHA          string                `json:"sha"`
	UpdatedAt    string                `json:"updated_at"`
	TreeDegraded bool                  `json:"tree_degraded,omitempty"`
	Files        map[string]stageEntry `json:"files"`
}

// stageStatePath 返回台账文件路径。
func stageStatePath(root, sha string) string {
	return filepath.Join(stageDir(root, sha), stageStateName)
}

// loadStageState 读台账；文件缺失或损坏时返回空台账（**不报错**）。
//
// 台账只是加速与核对依据，盘上的文件才是本体：坏了就逐个体检/重下，不该让一次更新直接失败。
func loadStageState(root, sha string) stageState {
	var st stageState
	data, err := os.ReadFile(stageStatePath(root, sha))
	if err != nil {
		return stageState{}
	}
	if err := json.Unmarshal(data, &st); err != nil {
		return stageState{}
	}
	if st.Files == nil {
		st.Files = map[string]stageEntry{}
	}
	return st
}

// saveStageState 原子写台账（先写 .tmp 再改名）。
//
// 原子替换是必须的：写台账时正是"刚下完一批文件、随时可能被关掉"的时刻，半个 JSON 会让
// 下次运行读不出台账 —— 于是上一次的进度全部作废、整套重下（正是要消除的失败模式）。
func saveStageState(root, sha string, st stageState) error {
	st.UpdatedAt = time.Now().Format(time.RFC3339)
	data, err := json.MarshalIndent(st, "", "  ")
	if err != nil {
		return err
	}
	data = append(data, '\n')
	p := stageStatePath(root, sha)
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

// StageResult 是一次"暂存"的结果（也是落地阶段的输入）。
type StageResult struct {
	SHA      string       `json:"sha"`
	Endpoint string       `json:"endpoint"`
	Branch   string       `json:"branch"`
	Dir      string       `json:"dir"`
	Changes  []FileChange `json:"-"` // 本次要落地的完整清单（主清单 + 应用前对账补的漏网文件）

	Total   int `json:"total"`   // 需要准备内容的文件数（删除类不计：它们没有下载开销）
	Staged  int `json:"staged"`  // 结束时暂存区里已备好并校验过的文件数
	Reused  int `json:"reused"`  // 上次已备好、本次零请求复用的文件数
	Resumed int `json:"resumed"` // 有半截文件、本次从断点续传的文件数
	Fetched int `json:"fetched"` // 本次从头下载的文件数

	Missing          []string `json:"missing"` // 还没备齐的文件（相对路径，已排序）
	Complete         bool     `json:"complete"`
	TreeDegraded     bool     `json:"tree_degraded"`     // 上游清单被截断：只能按"完整下完"校验
	ReconcileSkipped bool     `json:"reconcile_skipped"` // 清单被截断，本次跳过更新前对账
	Reconciled       int      `json:"reconciled"`        // 应用前对账补进来的漏网文件数

	// Preserved 是本次**为保护本地改动而放过**的文件（见 localguard.go）：它们不下载、不写、
	// 也不删，清单里已经没有它们（Changes 是摘过之后的清单）。
	Preserved []PreservedFile `json:"preserved,omitempty"`

	// Aligned 是本次**两边都改**的冲突文件（见 localguard.go）：未保留，按上游目标对齐，
	// 仍在 Changes 里正常落地；本地版由落地前的整体备份兜底。
	Aligned []string `json:"aligned,omitempty"`

	// guard 是本地改动保护用的台账句柄：落地成功后由 recordAppliedLedger 写盘（进度/判据
	// 都在这一个对象里，Stage 与 ApplyStaged 之间靠它传递；进程重启丢掉也无妨 —— 判据是
	// 确定性的，重新跑一遍 Stage 会得出同一份结论）。
	guard *localGuard

	// changesSet 表示 Changes 是**已经定稿**的清单（本地改动保护摘过之后的结果）。
	//
	// 为什么需要这个标志：applySet 的既有口径是"暂存清单为空就退回 CheckResult.Files"，
	// 而"整份清单都被本地改动保护放过"时暂存清单正好是空的 —— 退回主清单就等于把刚放过的
	// 文件又覆盖/删除一遍（TestLocalEditIsNotDeleted 钉的就是这一条）。
	changesSet bool
}

// StageVerification 是"动手之前"的完整性核对结果。
type StageVerification struct {
	SHA        string   `json:"sha"`
	Total      int      `json:"total"`
	Present    int      `json:"present"`
	Missing    []string `json:"missing"`    // 缺失 / 半截 / 台账里没有的文件（相对路径，已排序）
	Mismatched []string `json:"mismatched"` // 在位但内容与暂存台账对不上的文件（相对路径，已排序）
}

// Summary 把核对结果写成一句能直接给玩家看的话（含前几个文件名，不刷屏）。
func (v StageVerification) Summary() string {
	var parts []string
	if len(v.Missing) > 0 {
		parts = append(parts, fmt.Sprintf("缺少或没下完 %d 个（%s）",
			len(v.Missing), strings.Join(trimList(v.Missing, 8), "、")))
	}
	if len(v.Mismatched) > 0 {
		parts = append(parts, fmt.Sprintf("内容与上游清单不一致 %d 个（%s）",
			len(v.Mismatched), strings.Join(trimList(v.Mismatched, 8), "、")))
	}
	if len(parts) == 0 {
		return fmt.Sprintf("已核对 %d 个文件，全部就绪", v.Total)
	}
	return strings.Join(parts, "；")
}

// Stage 把本次更新需要的文件全部下载到暂存区（按目标提交分区），**活树一个字节都不动**。
//
// 断点续传（业主 2026-10-06 追加：「并且增加错误断点续传功能」）在这里是一等公民：
//   - 已经完整且校验过的文件：本次零请求复用（台账里有 blob SHA 与大小）；
//   - 上次留下的 .part：用 Range 从断点续传（downloadFileGated 的既有逻辑）；
//   - 只有剩下的那部分才真的去下载。
//
// 失败即停（fail-fast）：源根本不解析时，至多几个请求就返回，不会把 2158 个文件逐个撞一遍；
// 而且**什么都不删** —— 已备好的成品、半截 .part 与台账全部留着，下次接着来。
func Stage(ctx context.Context, opt Options, res CheckResult) (StageResult, error) {
	sha := strings.TrimSpace(res.Remote.SHA)
	out := StageResult{SHA: sha, Endpoint: res.Endpoint, Branch: res.Branch, Changes: res.Files}
	log := opt.Log
	if sha == "" {
		return out, fmt.Errorf("目标提交号为空，无法暂存")
	}
	if strings.TrimSpace(opt.Root) == "" {
		return out, fmt.Errorf("没有整合包根目录，无法暂存更新（不会往当前目录写任何东西）")
	}
	if len(res.Files) == 0 {
		// 变化都在 server/ 之外（会被忽略）：没有内容要准备，直接算"暂存完成"。
		out.Complete = true
		return out, nil
	}
	// 越界防护：更新只允许碰 server/ 子树里、且不是本地维护的运行文件（与 compare /
	// DiffTextFiles / ReconcileTree 同一道闸门）。旧实现把清单当命令直接执行，这里在暂存阶段
	// 就先拒绝 —— 不给"落地时才往工作区之外写字"的机会。
	for _, f := range out.Changes {
		p := path.Clean(filepath.ToSlash(f.Path))
		if !isServerPath(p) || localOnlyDir(p) || localMaintained[p] {
			return out, fmt.Errorf("拒绝应用工作区之外的路径（只允许 server/ 下的源码）：%s", f.Path)
		}
	}
	a, err := apiBase(res.Endpoint)
	if err != nil {
		return out, err
	}
	out.Dir = stageDir(opt.Root, sha)
	client := opt.httpClient(10 * time.Minute)

	// ① 过期暂存先清掉：暂存区只保留**本次目标修订**这一份（规则见 removeStageDirs）。
	removeStageDirs(opt.Root, sha, "目标已变", log)

	// ② 校验基准：上游 tree 里 server/ 每个文件的 blob SHA。
	//    Check 阶段通常已经拉过同一份清单（按提交 SHA 缓存），所以这一步一般零请求；
	//    真取不到就先别暂存 —— 没有基准就谈不上"检查完整性"。
	blobs, degraded, err := blobBaseline(ctx, client, a, sha)
	if err != nil {
		return out, fmt.Errorf("取不到上游文件清单（无法校验暂存完整性；当前源码未改动）：%w", err)
	}
	out.TreeDegraded = degraded
	if degraded && log != nil {
		log.Warn("上游文件清单被截断：本次暂存只能按「完整下完」校验内容（无法逐个比对），清单可能不完整")
	}

	// ③ 应用前对账：把 compare 截断/清单盲区漏掉的文件也一并纳进来暂存。
	//    旧实现是在**应用之后**才发现漏网文件并直接下载进活树 —— 正是"边下边改"的那半段窗口。
	if err := addReconcileExtras(ctx, client, a, opt, sha, &out); err != nil {
		return out, err
	}

	// ③.5 本地改动保护：清单已经定稿，先把"本地改过的"文件摘出去（业主 2026-10-06 口径：
	//     我本地修改的需要保留）。放在这里而不是落地阶段，一是落地阶段按设计不联网
	//     （判据要问基线清单），二是摘掉之后这些文件连下载都不必做。
	//     台账句柄随 StageResult 传给 ApplyStaged，落地成功后才写盘。
	out.Changes, out.Preserved, out.Aligned, out.guard = applyLocalGuard(ctx, client, a, opt, res, out.Changes)
	out.changesSet = true
	if len(out.Preserved) > 0 && len(out.Changes) == 0 {
		// 整份清单都是本地改动：没有内容要准备，直接算"暂存完成"，基线照常在落地时推进。
		out.Complete = true
		return out, nil
	}

	// ④ 分类：复用（零请求）/ 续传（.part 在）/ 从头下。
	st := loadStageState(opt.Root, sha)
	if st.Files == nil {
		st.Files = map[string]stageEntry{}
	}
	st.Endpoint, st.Branch, st.SHA, st.TreeDegraded = res.Endpoint, res.Branch, sha, degraded

	now := time.Now().Format(time.RFC3339)
	var pending []FileChange
	for _, f := range out.Changes {
		if f.Action == ActionDelete {
			continue
		}
		out.Total++
		dst := stagePath(opt.Root, sha, f.Path)
		if e, ok := st.Files[f.Path]; ok && e.Size > 0 {
			if fi, err := os.Stat(dst); err == nil && !fi.IsDir() && fi.Size() == e.Size {
				out.Reused++ // 台账里有、盘上大小对得上：零请求复用
				continue
			}
			delete(st.Files, f.Path) // 台账说有、盘上对不上：当作没备好，重新下
		}
		// 台账里没有（例如上次被关掉时正卡在"下好了但还没记账"之间）：文件在的话就地算一次
		// blob SHA，与上游基准对得上同样算复用 —— 否则会把已经下好的东西整套重下。
		if fi, statErr := os.Stat(dst); statErr == nil && !fi.IsDir() {
			if want := blobs[f.Path]; want != "" {
				if ok, _ := fileMatchesBlob(dst, want); ok {
					st.Files[f.Path] = stageEntry{BlobSHA: want, Size: fi.Size(), At: now}
					out.Reused++
					continue
				}
			}
		}
		if hasPartial(dst) {
			out.Resumed++
		} else {
			out.Fetched++
		}
		pending = append(pending, f)
	}

	if log != nil && out.Reused > 0 {
		// 业主口径（2026-10-06 追加）：这一行必须让玩家看得出"再点一次是接着上次，不是从头再来"。
		log.Info("继续上次未完成的同步：已备好 %d 个文件、续传 %d 个、还差 %d 个",
			out.Reused, out.Resumed, out.Fetched)
	}

	if len(pending) > 0 {
		if log != nil {
			log.Info("开始暂存 %d 个文件到临时目录（当前源码一个字节都不动；失败可续传）：%s",
				len(pending), out.Dir)
		}
		if err := stageBatch(ctx, client, a, opt, sha, pending, blobs, &st, &out); err != nil {
			// 失败：**什么都不删**。已备好的成品、半截 .part、台账全部留着 —— 它们正是
			// "错误断点续传"的全部依据（DNS 不解析、TLS/EOF、404、玩家取消都走这里）。
			_ = saveStageState(opt.Root, sha, st)
			out.Missing = missingStaged(opt.Root, sha, out.Changes)
			out.Staged = out.Total - len(out.Missing)
			return out, stageFailure(err)
		}
	}
	if err := saveStageState(opt.Root, sha, st); err != nil {
		return out, fmt.Errorf("保存暂存进度失败（已下好的文件保留，重试会复用）：%w", err)
	}

	// ⑤ 复核：逐个确认成品在位、大小与台账一致（内容在下载时已经比过）。
	out.Missing = missingStaged(opt.Root, sha, out.Changes)
	out.Staged = out.Total - len(out.Missing)
	out.Complete = len(out.Missing) == 0
	if !out.Complete {
		return out, fmt.Errorf("暂存不完整：%d 个文件缺失（重试会从这些文件继续）：%s",
			len(out.Missing), strings.Join(trimList(out.Missing, 8), "、"))
	}
	if log != nil {
		log.OK("暂存完成：%d 个文件已备好并校验（本次新下载 %d、续传 %d、复用 %d）；临时目录 %s",
			out.Staged, out.Fetched, out.Resumed, out.Reused, out.Dir)
	}
	return out, nil
}

// stageFailure 把暂存阶段的失败翻译成玩家看得懂的一句话（保留底层原文与续传指引）。
//
// 取消/超时单独说：那不是"下载失败"，而是"这次没做完"，进度全在、下次接着来。
func stageFailure(err error) error {
	if errors.Is(err, context.Canceled) || errors.Is(err, context.DeadlineExceeded) {
		return fmt.Errorf("已中断（暂存进度已保留，下次会从断点续传）：%w", err)
	}
	return err
}

// blobBaseline 取"目标提交下 server/ 每个文件的 blob SHA"作为校验基准。
//
// 第二个返回值 degraded=true 表示上游清单被截断（ErrTreeTruncated）：这一次**没有**基准可比，
// 只能按"文件完整下完（.part 已改名成成品）"算数 —— 与 CheckResult.TreeDegraded 同一语义。
func blobBaseline(ctx context.Context, client *http.Client, a API, sha string) (map[string]string, bool, error) {
	tree, err := UpstreamTree(ctx, client, a, sha, "server")
	if err != nil {
		if errors.Is(err, ErrTreeTruncated) {
			return nil, true, nil
		}
		return nil, false, err
	}
	return tree, false, nil
}

// addReconcileExtras 是"应用前对账"：把主清单之外、上游有而本地缺/不一致的文件补进本次
// 暂存清单（它们的内容同样先下到暂存区）。
//
// 为什么从"应用之后"挪到"应用之前"（业主 2026-10-06 的三段式要求）：旧实现是在活树已经被改过
// 一半的时候才发现漏网文件、并**直接下载进活树**（下载慢或失败就整体回滚）—— 那正是要消掉的
// 长窗口。挪到暂存阶段之后，落地阶段完全不联网，窗口只剩本地复制。
//
// 清单被截断（ErrTreeTruncated）时跳过并打警告：那是"这次没法复核"，主清单照常应用、
// 基线照常推进（与旧实现同一口径，见 ErrTreeTruncated 的文档）。
func addReconcileExtras(ctx context.Context, client *http.Client, a API, opt Options, sha string, out *StageResult) error {
	extra, skipped, err := reconcileExtras(ctx, client, a, opt, sha, out.Total)
	if err != nil {
		return err
	}
	if skipped {
		out.ReconcileSkipped = true
		return nil
	}
	if len(extra) == 0 {
		return nil
	}
	// 合并：主清单是权威（同一路径以它的动作为准；它的删除动作最强），对账补进来的只加不减
	// （MergeChanges 的既有口径：第一个出现的动作胜出，除非后来的那个是删除）。
	have := map[string]bool{}
	for _, f := range out.Changes {
		have[f.Path] = true
	}
	for _, f := range extra {
		if !have[f.Path] {
			out.Reconciled++
		}
	}
	out.Changes = MergeChanges(out.Changes, extra)
	sort.Slice(out.Changes, func(i, j int) bool { return out.Changes[i].Path < out.Changes[j].Path })
	if opt.Log != nil && out.Reconciled > 0 {
		opt.Log.Info("更新前对账发现 %d 个清单漏掉的文件，一并纳入本次暂存（避免落地阶段再联网）", out.Reconciled)
	}
	return nil
}

// reconcileExtras 用上游 tree 对 server/ 全量核对，返回主清单之外需要补的文件。
//
// 清单被截断（ErrTreeTruncated）时返回 skipped=true 并打警告 —— 调用方据此跳过本次对账，
// 但**不**把它当成失败：主清单已经备好，为了"没能复核"整轮失败对玩家只有坏处
// （下一次重试照样截断）。
func reconcileExtras(ctx context.Context, client *http.Client, a API, opt Options, sha string,
	total int) ([]FileChange, bool, error) {
	extras, err := ReconcileTree(ctx, client, a, sha, opt.Root)
	if err != nil {
		if errors.Is(err, ErrTreeTruncated) {
			if opt.Log != nil {
				opt.Log.Warn("上游文件清单被截断，本次跳过更新前对账（已暂存的 %d 个文件照常应用，基线照常推进）：%v",
					total, err)
			}
			return nil, true, nil
		}
		return nil, false, fmt.Errorf("更新前对账失败（当前源码一个字节都没改，可重试）：%w", err)
	}
	return extras, false, nil
}

// stageBatch 并发把 pending 里的文件下载进暂存区，下完一个就校验一个、记一个台账。
//
// 并发数沿用 downloadWorkers（4）：与"直接下载进活树"那份实现同一份取舍（够快、又不至于把上游
// 按 IP 的限流打爆；429 由共享 rateGate 统一刹车）。任一文件失败即取消其余在途任务并返回第一个
// 错误 —— 源不解析时这只是几个请求，不会把两千多个文件逐个撞一遍。
func stageBatch(ctx context.Context, client *http.Client, a API, opt Options, sha string,
	pending []FileChange, blobs map[string]string, st *stageState, out *StageResult) error {
	ctx, cancel := context.WithCancel(ctx)
	defer cancel()

	const checkpoint = stageCheckpoint
	var (
		mu      sync.Mutex
		gate    rateGate
		first   error
		staged  int
		saved   int
		baseNum = out.Reused
	)
	jobs := make(chan FileChange)
	go func() {
		defer close(jobs)
		for _, f := range pending {
			select {
			case jobs <- f:
			case <-ctx.Done():
				return
			}
		}
	}()

	var wg sync.WaitGroup
	for i := 0; i < downloadWorkers; i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			for f := range jobs {
				if ctx.Err() != nil {
					return
				}
				dst := stagePath(opt.Root, sha, f.Path)
				if err := downloadFileGated(ctx, client, a, f.Path, sha, dst, &gate); err != nil {
					mu.Lock()
					if first == nil {
						first = err
						cancel()
					}
					mu.Unlock()
					return
				}
				fi, statErr := os.Stat(dst)
				want := blobs[f.Path]
				if statErr != nil || fi.IsDir() {
					err := fmt.Errorf("暂存文件落地后读不到：%s（%v）", f.Path, statErr)
					mu.Lock()
					if first == nil {
						first = err
						cancel()
					}
					mu.Unlock()
					return
				}
				// 校验：有基准（上游 tree 的 blob SHA）就逐个比对内容。下载回来的是**成品**，
				// 对不上说明这份东西不能用（中间层插话、半截被当成完整等）：删掉重下，
				// 绝不让它落进活树（"检查完整性"这一步的意义就在这里）。
				if want != "" {
					ok, verr := fileMatchesBlob(dst, want)
					if verr != nil {
						mu.Lock()
						if first == nil {
							first = fmt.Errorf("校验暂存文件 %s 失败：%w", f.Path, verr)
							cancel()
						}
						mu.Unlock()
						return
					}
					if !ok {
						_ = os.Remove(dst)
						mu.Lock()
						if first == nil {
							first = fmt.Errorf("暂存校验失败：%s 的内容与上游清单不一致（已删掉这份坏文件，重试会重新下载）", f.Path)
							cancel()
						}
						mu.Unlock()
						return
					}
				}
				mu.Lock()
				st.Files[f.Path] = stageEntry{BlobSHA: want, Size: fi.Size(), At: time.Now().Format(time.RFC3339)}
				staged++
				saved++
				if saved%checkpoint == 0 {
					_ = saveStageState(opt.Root, sha, *st)
				}
				done := baseNum + staged
				mu.Unlock()
				if opt.Progress != nil {
					opt.Progress("stage", int64(done), int64(out.Total))
				}
			}
		}()
	}
	wg.Wait()
	return first
}

// missingStaged 复核暂存区：需要内容的文件必须都有成品在位（大小与台账一致）。
//
// 只查存在性与大小：内容比对已经在下载时（对上游 blob SHA）与落地前（VerifyStage）各做过一次，
// 这里再整份算一遍哈希只是白烧磁盘 IO。
func missingStaged(root, sha string, changes []FileChange) []string {
	var missing []string
	for _, f := range changes {
		if f.Action == ActionDelete {
			continue
		}
		fi, err := os.Stat(stagePath(root, sha, f.Path))
		if err != nil || fi.IsDir() || fi.Size() == 0 {
			missing = append(missing, f.Path)
		}
	}
	sort.Strings(missing)
	return missing
}

// hasPartial 报告暂存目标旁边是否已经有半截文件（有 ⇒ 本次是"续传"而不是"从头下"）。
func hasPartial(dst string) bool {
	fi, err := os.Stat(dst + ".part")
	return err == nil && !fi.IsDir() && fi.Size() > 0
}

// VerifyStage 核对暂存区：每个待落地文件都要在、都完整、内容与暂存台账里记的 blob SHA 一致。
//
// 这一步**不联网**：基准是暂存阶段写下的台账（下载时已经与上游 tree 的 blob SHA 比对过一次），
// 所以落地窗口完全不依赖源是否可达 —— 玩家那边 raw.githubusercontent.com 不解析也不影响落地。
//
// 任何缺失/不一致都只是**清单**（不删任何东西）：调用方据此拒绝应用并如实报出缺哪些文件。
func VerifyStage(opt Options, res CheckResult, stage StageResult) (StageVerification, error) {
	sha := strings.TrimSpace(res.Remote.SHA)
	v := StageVerification{SHA: sha}
	st := loadStageState(opt.Root, sha)
	for _, f := range applySet(res, stage) {
		if f.Action == ActionDelete {
			continue
		}
		v.Total++
		p := stagePath(opt.Root, sha, f.Path)
		fi, err := os.Stat(p)
		if err != nil || fi.IsDir() {
			v.Missing = append(v.Missing, f.Path)
			continue
		}
		e, ok := st.Files[f.Path]
		if !ok || e.Size <= 0 {
			// 台账里没有它：没有可比对的基准，当作不完整（重新暂存即可，不会误报成功）。
			v.Missing = append(v.Missing, f.Path)
			continue
		}
		if fi.Size() != e.Size {
			v.Missing = append(v.Missing, f.Path)
			continue
		}
		if e.BlobSHA != "" {
			if ok, verr := fileMatchesBlob(p, e.BlobSHA); verr != nil || !ok {
				v.Mismatched = append(v.Mismatched, f.Path)
				continue
			}
		}
		v.Present++
	}
	sort.Strings(v.Missing)
	sort.Strings(v.Mismatched)
	return v, nil
}

// ApplyStaged 落地一次已暂存的更新：调用方必须保证**会话空闲**。
//
// 为什么是硬约束：Windows 不允许覆盖正在运行的 exe，而且"半更新的源码树对着正在跑的服务端"
// 正是业主这次要消除的东西（现场：更新跑在服务端运行期间，失败后回滚，长窗口里服务端读到的
// 是半套文件）。
//
// 与旧 Apply 的区别：进来之前所有文件都已在暂存区备好并校验过，所以这一阶段只有本地复制/
// 删除 + 写基线，**期间不联网**、秒级完成；中途失败仍然整体回滚（备份语义与从前一字不差）。
func ApplyStaged(ctx context.Context, opt Options, res CheckResult, stage StageResult) (ApplyResult, error) {
	// Reconciled 是"应用前对账补进来的漏网文件数"：那个数是在暂存阶段算出来的（见
	// addReconcileExtras），落地时只负责如实带出来。
	out := ApplyResult{NewSHA: res.Remote.SHA, Reconciled: stage.Reconciled, Preserved: stage.Preserved, Aligned: stage.Aligned}
	changes := applySet(res, stage)
	if len(changes) == 0 {
		// 变化都在 server/ 之外（会被忽略），或整份清单都是本地改动被放过：
		// 仅推进基线（行为与从前完全一致）。
		out.Skipped = true
		if err := SetBaseline(opt.Root, res.Endpoint, res.Branch, res.Remote.SHA); err != nil {
			return out, fmt.Errorf("保存基线失败：%w", err)
		}
		recordLedgerOrWarn(opt, res, changes, stage.guard)
		return out, nil
	}
	if strings.TrimSpace(opt.Root) == "" {
		return out, fmt.Errorf("没有整合包根目录，无法应用更新")
	}
	sha := strings.TrimSpace(res.Remote.SHA)
	if stage.Dir == "" {
		stage.Dir = stageDir(opt.Root, sha)
	}

	// ① 应用前核对：缺一个都不动手（业主口径：不许拿一个不完整的暂存去替换活树）。
	ver, err := VerifyStage(opt, res, stage)
	if err != nil {
		return out, err
	}
	if len(ver.Missing) > 0 || len(ver.Mismatched) > 0 {
		msg := fmt.Sprintf("暂存不完整，拒绝应用（当前源码一个字节都没改）：%s", ver.Summary())
		if opt.Log != nil {
			opt.Log.Error("%s", msg)
		}
		return out, errors.New(msg)
	}

	stamp := time.Now().Format("20060102-150405")
	backupDir := filepath.Join(opt.Root, "server", "work", "dfo-lan", "runtime", "update-backup", stamp)
	mf := loadStageState(opt.Root, sha)

	type undo struct {
		rel string
		had bool
	}
	var undos []undo
	rollback := func() {
		for i := len(undos) - 1; i >= 0; i-- {
			u := undos[i]
			full := filepath.Join(opt.Root, filepath.FromSlash(u.rel))
			if u.had {
				_ = os.MkdirAll(filepath.Dir(full), 0o755)
				_ = copyFile(filepath.Join(backupDir, filepath.FromSlash(u.rel)), full)
			} else {
				_ = os.Remove(full)
			}
		}
	}
	backupOne := func(rel string) error {
		full := filepath.Join(opt.Root, filepath.FromSlash(rel))
		had := fileExists(full)
		undos = append(undos, undo{rel: rel, had: had})
		if !had {
			return nil
		}
		dst := filepath.Join(backupDir, filepath.FromSlash(rel))
		if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
			return err
		}
		return copyFile(full, dst)
	}

	total := int64(len(changes))
	var (
		mu   sync.Mutex
		done int64
	)
	report := func(stageName string) {
		if opt.Progress == nil {
			return
		}
		mu.Lock()
		n := done
		mu.Unlock()
		opt.Progress(stageName, n, total)
	}
	report("backup")
	for _, f := range changes {
		if err := backupOne(f.Path); err != nil {
			rollback()
			return out, fmt.Errorf("备份失败（%s）：%w", f.Path, err)
		}
	}

	// ② 删除类：没有网络开销，串行处理即可。
	var copies []FileChange
	for _, f := range changes {
		full := filepath.Join(opt.Root, filepath.FromSlash(f.Path))
		if f.Action != ActionDelete {
			copies = append(copies, f)
			continue
		}
		if !fileExists(full) {
			// 目标本来就不在（例如上一次已经删过）：不算改动，如实计入"未变"。
			out.Unchanged++
			mu.Lock()
			done++
			mu.Unlock()
			report("apply")
			continue
		}
		if err := os.Remove(full); err != nil && !os.IsNotExist(err) {
			rollback()
			return out, fmt.Errorf("删除失败（%s）：%w", f.Path, err)
		}
		out.Deleted++
		mu.Lock()
		done++
		mu.Unlock()
		report("apply")
	}

	// ③ 复制类：从暂存区复制（**不再下载**），有限并发。
	written, err := applyBatch(opt, sha, copies, mf, &out, &mu, &done, report)
	if err != nil {
		rollback()
		return out, err
	}

	// ④ 落地后核对：逐个确认活树里的文件就是暂存区里那份（内容对得上），删除类必须确实不在。
	//    为什么还要一遍：Apply 的承诺是"成功返回 = 本地与上游一致" —— 磁盘写满、被占用、
	//    杀软拦写都会在这里暴露出来，然后走同一条回滚，而不是报一句"更新完成"。
	if bad := verifyApplied(opt, sha, written, changes, mf); len(bad) > 0 {
		rollback()
		return out, fmt.Errorf("落地后核对不通过（已回滚，当前源码与更新前一致）：%d 个文件与暂存/上游不一致：%s",
			len(bad), strings.Join(trimList(bad, 8), "、"))
	}

	if err := SetBaseline(opt.Root, res.Endpoint, res.Branch, res.Remote.SHA); err != nil {
		rollback()
		return out, fmt.Errorf("保存基线失败：%w", err)
	}
	// ⑥ 记应用台账（本地改动保护的"上次写下了什么"）：只有到这里才写 —— 台账是"盘上这份
	//    内容是我们写的"的凭证，在失败/回滚之后写会让下一次同步把没写进去的内容当成自己的
	//    原样。写失败只提示、不回滚：内容已经落地且核对过了，台账坏了退化成"问基线清单"。
	recordLedgerOrWarn(opt, res, changes, stage.guard)
	out.Backup = backupDir
	// ⑤ 只有①②③④全部成功才允许清理：本次修订的暂存目录、其它修订的暂存目录、
	//    以及被暂存区取代的旧 update-cache（见 CleanupAfterApply）。
	out.Cleaned = CleanupAfterApply(opt.Root, sha, opt.Log)
	return out, nil
}

// recordLedgerOrWarn 记应用台账；失败只提示（内容已经落地并核对过，台账是判据不是本体）。
func recordLedgerOrWarn(opt Options, res CheckResult, changes []FileChange, guard *localGuard) {
	if err := recordAppliedLedger(opt, res, changes, guard); err != nil && opt.Log != nil {
		opt.Log.Warn("记录应用台账失败（下次同步会改用基线清单判定本地改动，本次更新不受影响）：%v", err)
	}
}

// applyBatch 把暂存区里的文件复制进活树（并发；任一失败即停止其余任务并返回错误，由调用方回滚）。
//
// 返回真正写过的路径（落地后核对只需要核对它们：已一致的"未变"文件在写之前就核对过了）。
func applyBatch(opt Options, sha string, copies []FileChange, mf stageState,
	out *ApplyResult, mu *sync.Mutex, done *int64, report func(string)) ([]string, error) {
	if len(copies) == 0 {
		return nil, nil
	}
	var (
		written []string
		first   error
	)
	// stop 在"已经有失败"时关闭：worker 都退出后投递协程可能正卡在发送上，
	// 不关它就会留下一个永远阻塞的 goroutine（每个失败一次）。
	stop := make(chan struct{})
	defer close(stop)
	jobs := make(chan FileChange)
	go func() {
		defer close(jobs)
		for _, f := range copies {
			select {
			case jobs <- f:
			case <-stop:
				return
			}
		}
	}()
	var wg sync.WaitGroup
	for i := 0; i < downloadWorkers; i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			for f := range jobs {
				mu.Lock()
				stop := first != nil
				mu.Unlock()
				if stop {
					return
				}
				staged := stagePath(opt.Root, sha, f.Path)
				full := filepath.Join(opt.Root, filepath.FromSlash(f.Path))
				// 已经与目标一致（暂存之后被别的路径改对了 / 玩家自己改对了）：不写、计"未变"。
				if f.Action == ActionUpdate && fileExists(full) {
					if e, ok := mf.Files[f.Path]; ok && e.BlobSHA != "" {
						if same, _ := fileMatchesBlob(full, e.BlobSHA); same {
							mu.Lock()
							out.Unchanged++
							*done++
							mu.Unlock()
							report("apply")
							continue
						}
					}
				}
				if err := copyFile(staged, full); err != nil {
					mu.Lock()
					if first == nil {
						first = fmt.Errorf("写入 %s 失败：%w", f.Path, err)
					}
					mu.Unlock()
					return
				}
				mu.Lock()
				written = append(written, f.Path)
				if f.Action == ActionAdd {
					out.Added++
				} else {
					out.Updated++
				}
				*done++
				mu.Unlock()
				report("apply")
			}
		}()
	}
	wg.Wait()
	return written, first
}

// verifyApplied 核对刚落地的那批文件（以及删除类）是否真的与目标一致。
//
// 返回不一致的路径（已排序）。written 是真正写过的文件；删除类逐个查"确实不在"。
func verifyApplied(opt Options, sha string, written []string, changes []FileChange, mf stageState) []string {
	var bad []string
	deleted := map[string]bool{}
	for _, f := range changes {
		if f.Action == ActionDelete {
			deleted[f.Path] = true
		}
	}
	for p := range deleted {
		if fileExists(filepath.Join(opt.Root, filepath.FromSlash(p))) {
			bad = append(bad, p+"（应删除但仍在）")
		}
	}
	for _, p := range written {
		full := filepath.Join(opt.Root, filepath.FromSlash(p))
		staged := stagePath(opt.Root, sha, p)
		want := ""
		if e, ok := mf.Files[p]; ok {
			want = e.BlobSHA
		}
		if want != "" {
			if ok, err := fileMatchesBlob(full, want); err != nil || !ok {
				bad = append(bad, p)
			}
			continue
		}
		// 没有基准（清单被截断）：退一步比"活树那份与暂存那份逐字节相同"。
		stagedSum, err1 := fileBlobSHA(staged)
		fullSum, err2 := fileBlobSHA(full)
		if err1 != nil || err2 != nil || stagedSum != fullSum {
			bad = append(bad, p)
		}
	}
	sort.Strings(bad)
	return bad
}

// CleanupAfterApply 是"落地成功 + 落地后核对通过"之后的清理（**只有成功才会调用**）。
//
// 规则（业主："删除临时资源以及过期资源"）：
//  1. 删掉本次目标修订的暂存目录：内容已经在活树里了，留着只是白占盘；
//  2. 删掉**其它**修订的暂存目录：被放弃/被取代的修订，暂存区只留"当前目标"这一份
//     （换目标时由 Stage 的开头清理，落地成功之后连当前这份也删）；
//  3. 删掉被取代的旧实现下载缓存 server/work/dfo-lan/runtime/update-cache；
//  4. **不删**：update-backup（回滚要用，由 cacheclean 按份数收敛）、失败时留下的任何东西。
func CleanupAfterApply(root, sha string, log *logbus.Bus) []string {
	return removeStageDirs(root, "", "已落地", log)
}

// removeStageDirs 只保留 keepSHA 这一个修订的暂存目录（keepSHA 为空 = 一个都不留），
// 其余连同被取代的旧 update-cache 一起删掉。返回删掉的路径（相对包根，斜杠分隔）。
func removeStageDirs(root, keepSHA string, reason string, log *logbus.Bus) []string {
	if strings.TrimSpace(root) == "" {
		return nil
	}
	keep := strings.ToLower(strings.TrimSpace(keepSHA))
	var removed []string
	base := stagingRoot(root)
	if entries, err := os.ReadDir(base); err == nil {
		for _, e := range entries {
			if !e.IsDir() {
				continue
			}
			if keep != "" && strings.EqualFold(e.Name(), keep) {
				continue
			}
			p := filepath.Join(base, e.Name())
			if err := os.RemoveAll(p); err == nil {
				removed = append(removed, relSlash(root, p))
				logInfo(log, "已清理暂存：%s（%s）", relSlash(root, p), reason)
			}
		}
	}
	// 旧实现的下载缓存：暂存区已经取代它，留着只是与暂存区重复占盘。
	legacy := legacyCacheDir(root)
	if st, err := os.Stat(legacy); err == nil && st.IsDir() {
		if err := os.RemoveAll(legacy); err == nil {
			removed = append(removed, relSlash(root, legacy))
			logInfo(log, "已清理被暂存区取代的旧下载缓存：%s（%s）", relSlash(root, legacy), reason)
		}
	}
	return removed
}

// legacyCacheDir 是旧实现的"下载到 runtime/update-cache/<sha>/ 再复制进活树"那份缓存的位置。
//
// 它已不再是续传依据（续传靠暂存区），而且它在 cacheclean 的受管目录里（每次启动清理整目录删），
// 所以只作为"过期资源"被清理，见 removeStageDirs。
func legacyCacheDir(root string) string {
	return filepath.Join(root, "server", "work", "dfo-lan", "runtime", "update-cache")
}

// applySet 返回这次要落地的完整清单：优先用暂存阶段算好的（含应用前对账补进来的漏网文件
// 与本地改动保护摘除后的结果），没有就退回 CheckResult 的主清单（老调用方/单测直接调
// ApplyStaged 的情形）。
func applySet(res CheckResult, stage StageResult) []FileChange {
	if stage.changesSet {
		// 清单已经定稿（哪怕它是空的）：空 = 全被本地改动保护放过，绝不能退回主清单。
		return stage.Changes
	}
	if len(stage.Changes) > 0 {
		return stage.Changes
	}
	return res.Files
}

// fileMatchesBlob 报告文件内容是否等于上游给的 blob SHA（原样或 LF 规范化后命中）。
//
// 流式计算（不整份读进内存）：暂存区里可能有 326MB 的大配置
// （configs/equipment-full.data 实测这么大）。只有原样对不上时才退回去读整份、试 LF 规范化 ——
// 那是 Windows 上的文本编辑器/解压器把文件改成 CRLF 的常见情形（与上游 tree 比对同一口径）。
func fileMatchesBlob(path, want string) (bool, error) {
	if want == "" {
		return true, nil
	}
	sum, err := fileBlobSHA(path)
	if err != nil {
		return false, err
	}
	if strings.EqualFold(sum, want) {
		return true, nil
	}
	data, err := os.ReadFile(path)
	if err != nil {
		return false, err
	}
	sums := blobSHAs(data)
	return strings.EqualFold(sums[0], want) || strings.EqualFold(sums[1], want), nil
}

// fileBlobSHA 流式计算 git 的 blob 哈希：sha1("blob <长度>\0" + 内容)。
func fileBlobSHA(path string) (string, error) {
	f, err := os.Open(path)
	if err != nil {
		return "", err
	}
	defer f.Close()
	st, err := f.Stat()
	if err != nil {
		return "", err
	}
	h := sha1.New()
	fmt.Fprintf(h, "blob %d\x00", st.Size())
	if _, err := io.Copy(h, f); err != nil {
		return "", err
	}
	return hex.EncodeToString(h.Sum(nil)), nil
}

// trimList 只列前 n 个（报错里列出两百个文件名没人看得下去），其余用"等 N 个"带过。
func trimList(items []string, n int) []string {
	if len(items) <= n {
		return items
	}
	out := append([]string{}, items[:n]...)
	return append(out, fmt.Sprintf("等 %d 个", len(items)))
}

// relSlash 返回相对包根的斜杠路径（拿不到相对路径时原样返回）。
func relSlash(root, p string) string {
	if rel, err := filepath.Rel(root, p); err == nil {
		return filepath.ToSlash(rel)
	}
	return filepath.ToSlash(p)
}

// logInfo 是"日志可能为空"的薄封装（opt.Log 可以为 nil）。
func logInfo(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.Info(format, args...)
	}
}
