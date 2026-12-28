// Package cacheclean 负责"用后即清"：把构建/运行时产生的**可再生缓存**删掉，不让它们
// 在玩家的整合包里越攒越大。
//
// 用户规则（2026-10-04 原话）："每次构建之后的缓存自动删除，不要留存垃圾占用空间，按照这条
// 检查所有逻辑"。实测现场：一台开发机的整合包里 runtime/ 有 1.2 GB，其中
//   pvf-cache/           974 MB（6 个存档缓存，每个 162 MB，从不淘汰）
//   pvfinspect-primer/   193 MB（解析中间产物）
// 而用户级默认 Go 构建缓存另有 13.9 GB（见 serverbuild.buildEnv 的注释）。
//
// 设计原则（宁可少删，不可误删）：
//  1. 只删**缓存**：pvf-cache / pvfinspect-primer / 旧运行日志目录 / 更新缓存与旧备份 /
//     Go 构建缓存。绝不碰存档（runtime/storage）、源码、bin/ 下的程序本体、客户端目录。
//  2. 每个删除目标都先做"解析后的绝对路径仍在允许的根之内"校验（防目录穿越/软链接意外）。
//  3. 保留策略按"数量/年龄"收敛，不按内容判断（内容判断会引入猜错的风险）。
//  4. 调用方负责"环境没在跑"这一前提（运行中删缓存会让服务端读到半成品）。
package cacheclean

import (
	"os"
	"path/filepath"
	"strconv"
	"sort"
	"strings"
	"time"

	"dfolauncher/internal/logbus"
)

// Options 控制保留策略；零值即默认策略。
type Options struct {
	Root string
	Log  *logbus.Bus

	// KeepPVFCache 保留最新的几个 PVF 归档缓存（每个约 160 MB）。0 → 1。
	KeepPVFCache int
	// KeepRunDirs 保留最近几次运行的日志目录。0 → 10。
	KeepRunDirs int
	// KeepBackups 保留最近几次更新的文件备份（回滚要靠它）。0 → 2。
	KeepBackups int
	// PrimerMaxAge 超过这个年龄才删 pvfinspect-primer（它可能被服务端复用）。0 → 14 天。
	PrimerMaxAge time.Duration
	// IncludeBuildCache 是否一并清 Go 构建缓存（"构建之后"这一场景传 true）。
	IncludeBuildCache bool
}

// Result 是一次清理的结果（供日志与界面展示）。
type Result struct {
	Freed   int64    `json:"freed_bytes"`
	Removed []string `json:"removed"`
	Kept    int      `json:"kept"`
}

// 允许清理的目录（相对整合包根）。任何不在这些前缀下的目标都不会被删除。
const (
	runtimeRel = "server/work/dfo-lan/runtime"
	gopathRel  = "tools/gopath"
	// pvfDiskRel 是**服务端自己在写**的 PVF 直读磁盘派生缓存（约 160 MB/份；实测攒到 3.4 GB）。
	// 它在 server/ 下、不在 work/dfo-lan/runtime 里，所以以前完全不在清理规则内 —— 只增不减。
	// 2026-10-05 用户决策：缓存不该留着占地，由「清理缓存」按"只留最新一份"处理。
	pvfDiskRel = "server/runtime/pvf-cache"
)

func dirSize(p string) int64 {
	var total int64
	_ = filepath.WalkDir(p, func(path string, d os.DirEntry, err error) error {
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

// inside 报告 p 是否落在 base 之内（都用绝对路径比较）。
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

// remove 在"确实位于允许根之内"的前提下删除路径，并累计释放量。
func (r *Result) remove(root, p string, allowedRoots []string) {
	// 不存在就别记：日志里列出"已清理 xxx"而它本来就没有，会让人以为清错了东西
	//（第一版就是这样，被 cacheclean_test 抓出来）。
	if _, err := os.Stat(p); err != nil {
		return
	}
	ok := false
	for _, base := range allowedRoots {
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
		return
	}
	r.Freed += size
	r.Removed = append(r.Removed, relTo(root, p))
}

func relTo(root, p string) string {
	if rel, err := filepath.Rel(root, p); err == nil {
		return filepath.ToSlash(rel)
	}
	return p
}

// newerFirst 按修改时间从新到旧排序（时间相同按名字，保证结果稳定）。
func newerFirst(entries []os.DirEntry) {
	sort.SliceStable(entries, func(i, j int) bool {
		si, ei := entries[i].Info()
		sj, ej := entries[j].Info()
		if ei != nil || ej != nil {
			return entries[i].Name() > entries[j].Name()
		}
		if si.ModTime().Equal(sj.ModTime()) {
			return entries[i].Name() > entries[j].Name()
		}
		return si.ModTime().After(sj.ModTime())
	})
}

// Prune 按保留策略清理缓存。调用前请确认游戏环境没在运行。
func Prune(opt Options) Result {
	var res Result
	if strings.TrimSpace(opt.Root) == "" {
		return res
	}
	keepPVF := opt.KeepPVFCache
	if keepPVF <= 0 {
		keepPVF = 1
	}
	keepRuns := opt.KeepRunDirs
	if keepRuns <= 0 {
		keepRuns = 10
	}
	keepBackups := opt.KeepBackups
	if keepBackups <= 0 {
		keepBackups = 2
	}
	primerAge := opt.PrimerMaxAge
	if primerAge <= 0 {
		primerAge = 14 * 24 * time.Hour
	}

	runtimeDir := filepath.Join(opt.Root, filepath.FromSlash(runtimeRel))
	pvfDiskDir := filepath.Join(opt.Root, filepath.FromSlash(pvfDiskRel))
	allowed := []string{runtimeDir, pvfDiskDir}
	if opt.IncludeBuildCache {
		allowed = append(allowed, filepath.Join(opt.Root, filepath.FromSlash(gopathRel)))
	}

	// 1) PVF 归档缓存：每个约 160 MB，只留最新的 keepPVF 个。
	pruneNewest(runtimeDir, "pvf-cache", keepPVF, &res, opt, allowed)

	// 2) 运行日志目录 roles_*：只留最近 keepRuns 次（排查最近的启动失败足够）。
	pruneRunDirs(runtimeDir, keepRuns, &res, opt, allowed)

	// 3) 更新缓存：正常更新成功后 follow.go 自己会删；这里兜住"中途失败留下的一份"。
	res.remove(opt.Root, filepath.Join(runtimeDir, "update-cache"), allowed)

	// 4) 更新备份：只留最近 keepBackups 份（回滚只需要上一两份）。
	pruneNewest(runtimeDir, "update-backup", keepBackups, &res, opt, allowed)

	// 5) pvfinspect-primer：解析中间产物（实测 190 MB+）。它可能被服务端复用，只在明显过期时删。
	primer := filepath.Join(runtimeDir, "pvfinspect-primer")
	if st, err := os.Stat(primer); err == nil && st.IsDir() {
		if time.Since(st.ModTime()) > primerAge {
			res.remove(opt.Root, primer, allowed)
		} else {
			res.Kept++
		}
	}

	// 6) PVF 直读磁盘缓存（server/runtime/pvf-cache）：服务端自己写的、约 160 MB/份，
	//    实测会攒到数 GB。同样只留最新一份 —— 旧份对应的是旧归档，不会再用。
	pruneNewest(filepath.Dir(pvfDiskDir), filepath.Base(pvfDiskDir), keepPVF, &res, opt, allowed)

	// 7) Go 构建缓存（只在"构建之后"这一步清）。
	if opt.IncludeBuildCache {
		if freed := CleanBuildCache(opt.Root); freed > 0 {
			res.Freed += freed
			res.Removed = append(res.Removed, filepath.ToSlash(filepath.Join(gopathRel, "gocache")))
		}
	}
	return res
}

// pruneNewest 在 dir 下保留按时间最新的 keep 个直接子项，其余删掉。
func pruneNewest(dir, name string, keep int, res *Result, opt Options, allowed []string) {
	base := filepath.Join(dir, name)
	entries, err := os.ReadDir(base)
	if err != nil {
		return
	}
	newerFirst(entries)
	for i, e := range entries {
		if i < keep {
			res.Kept++
			continue
		}
		res.remove(opt.Root, filepath.Join(base, e.Name()), allowed)
	}
}

// pruneRunDirs 收敛 roles_* 运行目录。
func pruneRunDirs(runtimeDir string, keep int, res *Result, opt Options, allowed []string) {
	entries, err := os.ReadDir(runtimeDir)
	if err != nil {
		return
	}
	var runs []os.DirEntry
	for _, e := range entries {
		if e.IsDir() && strings.HasPrefix(e.Name(), "roles_") {
			runs = append(runs, e)
		}
	}
	newerFirst(runs)
	for i, e := range runs {
		if i < keep {
			res.Kept++
			continue
		}
		res.remove(opt.Root, filepath.Join(runtimeDir, e.Name()), allowed)
	}
}

// CleanBuildCache 删掉包内的 Go 构建缓存（tools/gopath/gocache），返回释放的字节数。
//
// 只删构建缓存，不删 modules 下载缓存（tools/gopath/pkg/mod）：前者纯属可再生中间产物，
// 后者是依赖本体，留着下次编译不必联网。
func CleanBuildCache(root string) int64 {
	if strings.TrimSpace(root) == "" {
		return 0
	}
	base := filepath.Join(root, filepath.FromSlash(gopathRel))
	cache := filepath.Join(base, "gocache")
	if !inside(base, cache) {
		return 0
	}
	size := dirSize(cache)
	if size == 0 {
		return 0
	}
	if err := os.RemoveAll(cache); err != nil {
		return 0
	}
	return size
}

// HumanMB 把字节数格式化成给玩家看的短字符串。
func HumanMB(n int64) string {
	mb := float64(n) / (1024 * 1024)
	if mb >= 1024 {
		return strings.TrimSuffix(strings.TrimSuffix(format1(mb/1024), "0"), ".") + " GB"
	}
	return format1(mb) + " MB"
}

func format1(f float64) string {
	s := strings.TrimRight(strings.TrimRight(strconv.FormatFloat(f, 'f', 1, 64), "0"), ".")
	if s == "" {
		return "0"
	}
	return s
}
