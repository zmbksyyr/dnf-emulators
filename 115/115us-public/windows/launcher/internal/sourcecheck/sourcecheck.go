// Package sourcecheck 在编译失败这类症状出现时，对账"本地源码"与"上游仓库"。
//
// 要解决的问题（2026-09-21 玩家实测）：上游某个提交删掉了一个源文件（例如
// `internal/inventory/vault_upstream.go` 把内容并入 `vault.go` 后删除），而玩家机器上
// 还留着旧文件，于是两个文件重复定义同一批符号，`go build` 报 `redeclared in this block`。
// 这种残留会**永远存在**：启动器的更新是按"基线 → 最新"的差异打补丁，删除也是差异的一部分，
// 一旦那次更新失败回滚、或基线被推进过（点过「以此为起点」），那条删除就再也不会被处理。
//
// 这里只做"找出上游没有、本地还在的 .go 文件"，删不删由调用方（界面上的玩家）决定。
package sourcecheck

import (
	"context"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"time"

	"dfolauncher/internal/nethealth"
	"dfolauncher/internal/update"
)

// Scope 是对账范围（相对整合包根）：只有服务端源码目录才参与对账。
const Scope = "server/work/dfo-lan"

// skipDirs 是本地会有、上游不会有（被 .gitignore 排除）的目录，一律不对账。
var skipDirs = []string{"bin", "runtime"}

// File 是一个候选的残留源文件。
type File struct {
	Rel  string `json:"rel"`  // 相对整合包根，形如 server/work/dfo-lan/internal/.../x.go
	Size int64  `json:"size"` // 字节数，仅供界面展示
}

// FindExtra 返回"上游没有、本地存在"的 .go 文件。
//
// 安全前提：上游清单必须**完整**取到，任何一页失败都直接返回错误（绝不在清单不完整时
// 给出"这些文件是多余的"这种结论，否则会误删玩家正常的文件）。
func FindExtra(ctx context.Context, root, endpoint, branch string) ([]File, error) {
	api, err := update.APIBase(endpoint)
	if err != nil {
		return nil, err
	}
	upstream, err := update.UpstreamTree(ctx, nethealth.Client(60*time.Second), api, branch, Scope)
	if err != nil {
		return nil, err
	}
	local, err := localGoFiles(root)
	if err != nil {
		return nil, err
	}
	var out []File
	for _, f := range local {
		if _, ok := upstream[f.Rel]; ok {
			continue
		}
		out = append(out, f)
	}
	return out, nil
}

// Clean 删除给定的残留文件；只接受落在对账范围内的 .go 文件（二次校验，防越界删除）。
// 返回真正删掉的文件列表。
func Clean(root string, files []File) ([]string, error) {
	var removed []string
	for _, f := range files {
		rel := filepath.ToSlash(strings.TrimSpace(f.Rel))
		if !allowed(rel) {
			continue
		}
		abs := filepath.Join(root, filepath.FromSlash(rel))
		// 纵深防御：前缀检查挡不住 `..`（`server/work/dfo-lan/../../x.go` 也能过 allowed），
		// 这里再确认解析后的绝对路径确实还在 root 之内，越界的一律不碰。
		if !insideRoot(root, abs) {
			continue
		}
		if err := os.Remove(abs); err != nil {
			if os.IsNotExist(err) {
				continue
			}
			return removed, fmt.Errorf("删除 %s 失败：%w", rel, err)
		}
		removed = append(removed, rel)
	}
	return removed, nil
}

// insideRoot 报告 abs 是否落在 root 之内（两者都先 Clean 成绝对路径再比较）。
func insideRoot(root, abs string) bool {
	rootAbs, err := filepath.Abs(root)
	if err != nil {
		return false
	}
	absFull, err := filepath.Abs(abs)
	if err != nil {
		return false
	}
	rel, err := filepath.Rel(rootAbs, absFull)
	if err != nil {
		return false
	}
	return rel != ".." && !strings.HasPrefix(rel, ".."+string(filepath.Separator))
}

// allowed 判断一个相对路径是否允许被清理：必须在对账范围里、是 .go 文件、
// 且不在 bin/ runtime/ 这些本地目录下。
//
// 注意：本函数只管"名字像不像"，**不保证路径不越界** —— `..` 段由 Clean 里的 insideRoot 兜底。
// 两边都要有：这里拦住明显不该删的，那里拦住目录穿越。
func allowed(rel string) bool {
	if !strings.HasPrefix(rel, Scope+"/") || !strings.HasSuffix(rel, ".go") {
		return false
	}
	// 含 `..` 段的一律拒绝（合法源码路径里不会出现）
	for _, seg := range strings.Split(rel, "/") {
		if seg == ".." {
			return false
		}
	}
	rest := strings.TrimPrefix(rel, Scope+"/")
	top := rest
	if i := strings.IndexByte(rest, '/'); i > 0 {
		top = rest[:i]
	}
	for _, d := range skipDirs {
		if top == d {
			return false
		}
	}
	return true
}

// localGoFiles 遍历本地服务端源码目录，收集 .go 文件（跳过 bin/ runtime/）。
func localGoFiles(root string) ([]File, error) {
	base := filepath.Join(root, filepath.FromSlash(Scope))
	var out []File
	err := filepath.WalkDir(base, func(path string, d os.DirEntry, err error) error {
		if err != nil {
			// 目录不存在等：交给调用方按"无残留"处理，不阻塞
			if os.IsNotExist(err) {
				return nil
			}
			return err
		}
		if d.IsDir() {
			for _, skip := range skipDirs {
				if d.Name() == skip && filepath.Dir(path) == base {
					return filepath.SkipDir
				}
			}
			return nil
		}
		if !strings.HasSuffix(d.Name(), ".go") {
			return nil
		}
		rel, err := filepath.Rel(root, path)
		if err != nil {
			return err
		}
		info, err := d.Info()
		if err != nil {
			return nil
		}
		out = append(out, File{Rel: filepath.ToSlash(rel), Size: info.Size()})
		return nil
	})
	if err != nil {
		return nil, err
	}
	return out, nil
}
