package resources

import (
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"time"

	"dfolauncher/internal/logbus"
)

// CleanupOptions 控制"自动清理老旧资源"的保留策略；零值即默认策略。
//
// 业主 2026-10-05 明确要求：在**包根之内**自动清理受管目录里的备份 / 残留形态文件
// （旧版本二进制、派生缓存、半途留下的备份）、旧会话目录、过期缓存、以及过期的资源备份；
// **绝不碰**玩家存档、设置、客户端目录、以及本机别的整合包（包根 = exe 所在目录这条不能破）。
type CleanupOptions struct {
	Root string
	Log  *logbus.Bus

	// KeepBackups 保留最近的几份资源备份目录（runtime/resource-backup/<时间戳>）。0 → 3。
	KeepBackups int
	// KeepRunDirs 保留最近的几个旧会话目录（runtime/roles_*）。0 → 1（只留最近一次）。
	KeepRunDirs int
	// StaleMaxAge 是"旧会话目录"的最长保留时长；超过它一律删（即使数量没超）。0 → 7 天。
	StaleMaxAge time.Duration
}

// CleanupResult 是一次清理的结果（日志里逐条说明清了什么、释放多少）。
type CleanupResult struct {
	Freed   int64    `json:"freed_bytes"`
	Removed []string `json:"removed"`
	Kept    []string `json:"kept"`
}

// HumanMB 把字节数变成人读的 MB。
func HumanMB(n int64) string { return fmt.Sprintf("%.1f MB", float64(n)/(1024*1024)) }

// 允许清理的目录（相对包根）。任何不在这些前缀下的目标都不会被删除 —— "绝不越界"的机械保证。
var cleanupRoots = []string{
	"server/work/dfo-lan/runtime",
	"server/work/dfo-lan/bin",
	"server/work/dfo_probe_tools",
	"server/runtime",
}

// 备份 / 残留的"形态"（业主点名的那几类）。
//
// 2026-10-05 第二轮业主口径：**按形态判断，不看本体叫什么名字**。
// 中间那版把判据收窄成"去掉后缀之后本体必须是 .exe/.dll"，代价是启动器自己的非二进制残留
// —— 服务端 PVF 派生缓存 `xxx.pvfc.old`、更新器半途留下的 `configs.json.bak`、
// 改名失败的 `settings.json~` —— 再也不被清，越积越多；而这些形态恰恰只由启动器在
// 受管目录里产生（玩家不会给自己的补丁起名 `.part` / `.building` / `.previous-<时间戳>`）。
//
// 红线没有变：**不在这个形态集合里的文件一个字都不动**。玩家的
// `我的补丁.json`、`掉落率.json`、`我的说明.txt` 既没有残留后缀，也没有 `.previous-` 时间戳、
// 也不以 `~` 结尾，所以永远不匹配 —— "玩家自己写的东西每次都被弄没 = 补丁失效"是现场
// 真实发生过的故障，这条不许退化。清理范围同样没变：只有 cleanupRoots 那四个目录。
var staleSuffixes = []string{".old", ".bak", ".part", ".building"}

// staleName 报告一个文件名是否属于"备份 / 残留的形态"。
//
// 三类形态（都要有"本体"，孤立的一个 `.bak`、`~`、`.previous-` 不是任何东西的备份，
// 不动；玩家的隐藏文件被顺手删掉同样是"补丁失效"）：
//   - `<本体>.old` / `<本体>.bak` / `<本体>.part` / `<本体>.building`（selfupdate 的
//     `<exe>.old`、update 的 `<file>.part`、serverbuild 的 `<binary>.building`，
//     以及 `*.pvfc.old` 这种非二进制的派生缓存）；
//   - `<本体>.previous-<时间戳>`（updater 的历史命名）；
//   - `<本体>~`（编辑器/改名残留）。
func staleName(name string) bool { return staleNameShape(name, true) }

// staleNameShape 与 staleName 同一判据，只是多一个开关：`<本体>.previous-<时间戳>` 算不算。
//
// 为什么要这个开关（2026-10-06 编译失败自修复）：`.previous-<时间戳>` 是**上一版程序**，
// 是玩家唯一的回滚锚点 —— 日常清理该收敛它（保留策略在 Cleanup 里），但"编译失败之后
// 顺手清一遍"绝不能把它删掉：那时盘上那份程序还在用，把回滚锚点收走只会让玩家更没退路。
func staleNameShape(name string, previousOK bool) bool {
	lower := strings.ToLower(name)
	if lower == "" {
		return false
	}
	for _, suffix := range staleSuffixes {
		// 必须有本体：`len(lower) > len(suffix)` 才说明后缀之前还有东西。
		if len(lower) > len(suffix) && strings.HasSuffix(lower, suffix) {
			return true
		}
	}
	// `.previous-` 之前要有本体、之后要有内容（时间戳），半截名字不动。
	if previousOK {
		if i := strings.Index(lower, ".previous-"); i > 0 && i+len(".previous-") < len(lower) {
			return true
		}
	}
	// 尾部 ~ 本身就是形态，不必再看本体扩展名；单独的 `~` 除外（len>1）。
	return len(lower) > 1 && strings.HasSuffix(lower, "~")
}

// allowedCleanupRoots 返回允许清理的绝对根目录（Cleanup 与 CleanBuildResidue 共用同一份口径）。
func allowedCleanupRoots(root string) []string {
	out := make([]string, 0, len(cleanupRoots))
	for _, rel := range cleanupRoots {
		out = append(out, filepath.Join(root, filepath.FromSlash(rel)))
	}
	return out
}

// Cleanup 清理包根内的老旧资源；返回清掉了什么、释放了多少。
//
// 清理范围（逐条对应业主的要求）：
//  1. 备份 / 残留**形态**的文件：`*.previous-*`、`*.old`、`*.bak`、`*.part`、`*.building`、`*~`
//     （只在这些受管目录里找：dfo-lan/runtime、dfo-lan/bin、dfo_probe_tools、server/runtime）；
//     **只看形态，不看本体是不是二进制** —— 启动器自己的 `xxx.pvfc.old`、`configs.json.bak`
//     也要清掉；而**不具备这些形态**的文件（玩家的 `我的补丁.json`、`掉落率.json`、
//     `我的说明.txt`）一律不动（见 staleName 的注释：上一版收窄成"只清二进制派生"之后，
//     非二进制残留再也没人清，磁盘越积越多）；
//  2. 旧会话目录 `server/work/dfo-lan/runtime/roles_*`：保留最近 KeepRunDirs 个（默认只留最近一次），
//     另外超过 StaleMaxAge（默认 7 天）的一律删；
//  3. 过期资源备份 `runtime/resource-backup/<时间戳>`：只保留最近 KeepBackups 份（默认 3）；
//  4. 服务端自己的 PVF 派生缓存 `server/runtime/pvf-cache/*.pvfc` 交给既有 cacheclean（不在这里重复）。
//
// **明确不动**：runtime/storage/**（存档）、launcher.settings.json、客户端目录、包根之外的任何路径，
// 以及受管目录里**形态上不像备份 / 残留**的文件（玩家补丁）。
func Cleanup(opt CleanupOptions) CleanupResult {
	var res CleanupResult
	root := strings.TrimSpace(opt.Root)
	if root == "" {
		return res
	}
	keepBackups := opt.KeepBackups
	if keepBackups <= 0 {
		keepBackups = 3
	}
	keepRuns := opt.KeepRunDirs
	if keepRuns <= 0 {
		keepRuns = 1
	}
	maxAge := opt.StaleMaxAge
	if maxAge <= 0 {
		maxAge = 7 * 24 * time.Hour
	}
	allowed := allowedCleanupRoots(root)

	// ① 旧版本 / 残留文件。
	res.cleanStaleFiles(root, allowed, true, opt.Log)

	// ② 旧会话目录：保留最近 keepRuns 个，且超过 maxAge 的一律删。
	runtimeDir := filepath.Join(root, "server", "work", "dfo-lan", "runtime")
	if entries, err := os.ReadDir(runtimeDir); err == nil {
		var runs []fs.DirEntry
		for _, e := range entries {
			if e.IsDir() && strings.HasPrefix(e.Name(), "roles_") {
				runs = append(runs, e)
			}
		}
		sort.Slice(runs, func(i, j int) bool { return runs[i].Name() > runs[j].Name() }) // 名字里带时间戳，倒序=最新在前
		cutoff := time.Now().Add(-maxAge)
		for i, e := range runs {
			p := filepath.Join(runtimeDir, e.Name())
			info, statErr := e.Info()
			tooOld := statErr == nil && info.ModTime().Before(cutoff)
			if i < keepRuns && !tooOld {
				res.Kept = append(res.Kept, relTo(root, p))
				continue
			}
			res.remove(root, p, allowed, opt.Log)
		}
	}

	// ③ 过期的资源备份：只保留最近 keepBackups 份。
	backupDir := backupRoot(root)
	if entries, err := os.ReadDir(backupDir); err == nil {
		var stamps []string
		for _, e := range entries {
			if e.IsDir() {
				stamps = append(stamps, e.Name())
			}
		}
		sort.Sort(sort.Reverse(sort.StringSlice(stamps))) // 时间戳名，倒序=最新在前
		for i, name := range stamps {
			p := filepath.Join(backupDir, name)
			if i < keepBackups {
				res.Kept = append(res.Kept, relTo(root, p))
				continue
			}
			res.remove(root, p, allowed, opt.Log)
		}
	}

	return res
}

// cleanStaleFiles 是"清备份 / 残留形态文件"的唯一实现（Cleanup 的第①步与 CleanBuildResidue 共用）。
//
// previousOK 决定 `<本体>.previous-<时间戳>` 算不算残留：日常清理算，编译失败后的自修复不算
// （见 staleNameShape 的注释：那是回滚锚点）。
func (r *CleanupResult) cleanStaleFiles(root string, allowed []string, previousOK bool, log *logbus.Bus) {
	for _, base := range allowed {
		_ = filepath.WalkDir(base, func(path string, d fs.DirEntry, err error) error {
			if err != nil || d.IsDir() {
				return nil
			}
			if pathContains(path, "runtime", "storage") {
				return nil // 存档目录整体跳过（即使里面出现了同名残留也不碰）
			}
			if !staleNameShape(d.Name(), previousOK) {
				return nil
			}
			r.remove(root, path, allowed, log)
			return nil
		})
	}
}

// CleanBuildResidue 在**编译失败之后**清掉"编译残骸"，返回清掉了什么、释放了多少。
//
// 业主 2026-10-06 口径：编译失败要能自修复 —— 先把"跑了一半留下的半成品"删干净，
// 再重编一次，免得下一次编译被它们绊住（`<binary>.building` 是 serverbuild 写到一半的产物，
// `*.part` 是更新器/复制中途留下的半截文件）。
//
// 与 Cleanup 的边界（只做这一件事，别的都不碰）：
//   - **不删** `<本体>.previous-<时间戳>`：那是上一版程序 = 玩家唯一的回滚锚点；
//   - **不删**旧会话目录、资源备份、构建缓存（那些与"这次编译失败"无关，各有各的入口）；
//   - 范围与判据与 Cleanup 第①步同源（cleanupRoots + staleNameShape + 存档目录跳过），
//     所以**玩家的补丁文件一个字都不动**这条红线同样成立。
func CleanBuildResidue(root string, log *logbus.Bus) CleanupResult {
	var res CleanupResult
	root = strings.TrimSpace(root)
	if root == "" {
		return res
	}
	res.cleanStaleFiles(root, allowedCleanupRoots(root), false, log)
	return res
}

// remove 只在"确实位于允许根之内"时删除，并累计释放量与日志。
func (r *CleanupResult) remove(root, p string, allowed []string, log *logbus.Bus) {
	if _, err := os.Stat(p); err != nil {
		return // 不存在就别记
	}
	ok := false
	for _, base := range allowed {
		if inside(base, p) {
			ok = true
			break
		}
	}
	if !ok {
		return
	}
	size := dirSize(p)
	if err := os.RemoveAll(p); err != nil {
		logf(log, "清理 %s 失败：%v", relTo(root, p), err)
		return
	}
	r.Freed += size
	rel := relTo(root, p)
	r.Removed = append(r.Removed, rel)
	logf(log, "已清理老旧资源：%s（释放 %s）", rel, HumanMB(size))
}

// inside 报告 p 是否落在 base 之内（绝对路径比较）。
func inside(base, p string) bool {
	baseAbs, err := filepath.Abs(base)
	if err != nil {
		return false
	}
	pAbs, err := filepath.Abs(p)
	if err != nil {
		return false
	}
	rel, err := filepath.Rel(baseAbs, pAbs)
	if err != nil {
		return false
	}
	return rel != ".." && !strings.HasPrefix(rel, ".."+string(filepath.Separator)) && rel != "."
}

// pathContains 报告路径里是否**按段**出现给定的连续片段（避免子串误判）。
func pathContains(p string, parts ...string) bool {
	segs := strings.Split(filepath.ToSlash(p), "/")
	for i := 0; i+len(parts) <= len(segs); i++ {
		match := true
		for j, part := range parts {
			if !strings.EqualFold(segs[i+j], part) {
				match = false
				break
			}
		}
		if match {
			return true
		}
	}
	return false
}

func relTo(root, p string) string {
	rel, err := filepath.Rel(root, p)
	if err != nil {
		return p
	}
	return filepath.ToSlash(rel)
}

func dirSize(p string) int64 {
	var total int64
	_ = filepath.WalkDir(p, func(path string, d fs.DirEntry, err error) error {
		if err != nil || d.IsDir() {
			return nil
		}
		if st, err := d.Info(); err == nil {
			total += st.Size()
		}
		return nil
	})
	return total
}

// parseStamp 解析备份目录名里的时间戳（20260102-150405）；解析不了时返回零值。
// 供需要按时间而非名字排序的调用方使用（当前按名字倒序即可，名字本身就是时间戳）。
func parseStamp(name string) time.Time {
	t, err := time.ParseInLocation("20060102-150405", name, time.Local)
	if err != nil {
		return time.Time{}
	}
	return t
}

var _ = parseStamp
