// Package envfix 检查并修复"整合包被搬动后失效的配置路径"。
//
// 背景：`server/work/dfo-lan/runtime/storage/local.json` 里的 `sqlite_path` 是**绝对路径**
// （服务端明确要求绝对路径），由启动器在首次落档时按当时的位置写入。整合包若从别的机器
// （或别的盘）打包/搬运过来，这个路径就指向不存在的位置：服务端会在旧位置另开一个新库，
// 玩家看到的是"角色没了"。
//
// 业主 2026-10-05 决策「彻底移除 pgsql 支持」之后，这里只剩 `sqlite_path` 这一项
// （以前还有 `postgres_bin` / `postgres_data` 两条 PostgreSQL 路径）。
//
// 原则（重要）：
//   - 只修**确认失效**的字段：sqlite_path 所在的目录根本不存在，才算失效；
//   - 目录存在就绝不改 —— 库文件可能只是还没被服务端创建，也可能是玩家自己的存档；
//   - 全程不删除、不移动、不重建任何目录（存档就是那个库文件）。
package envfix

import (
	"fmt"
	"os"
	"path/filepath"
	"strings"

	"dfolauncher/internal/config"
)

// Issue 描述一处失效的配置路径。
type Issue struct {
	Key      string `json:"key"`      // local.json 里的键
	Current  string `json:"current"`  // 当前值（失效）
	Expected string `json:"expected"` // 建议值（整合包内的正确位置）
	Reason   string `json:"reason"`   // 人话原因
}

// Detect 检查 local.json 里配置的路径在本机是否可用。
// 尚未初始化（没有 local.json）时返回 nil —— 那不是"路径失效"，而是还没配置。
func Detect(root string) []Issue {
	if root == "" {
		return nil
	}
	d, err := config.Open(config.LocalJSONPath(root))
	if err != nil || !d.Exists() {
		return nil
	}

	var issues []Issue

	// 存档库文件：只在"当前值指向别处、而且确实已经失效"时报。两种失效形态：
	//
	//  1. 当前值所在**目录**根本不存在（整合包从别的机器/盘搬来）—— 老判据；
	//  2. 当前值指向**本整合包之外**、那个库文件不在，而**包内已经有一份存档** ——
	//     2026-10-06 补。这是"整合包被复制/解包时把别人机器上的绝对路径一起带过来了"
	//     的形态（本仓库曾经把 runtime/storage/local.json 入库过，实际发生过）：
	//     库文件不在原地，启动器又因为"档里已经写了 sqlite_path"而一个字节都不改，
	//     于是 GM 读到的是一份不存在/空空如也的库 —— 界面上就是"没有任何数据"，
	//     点「一键完成」也什么都做不了；游戏那边会把新存档写到别的树里去。
	//     判据要求"包内已有一份存档"（isFile(want)），所以绝不会凭空指到一份新库；
	//     而且这条只进「提示 + 玩家点『修复路径』才改」的流程，不是静默自愈。
	//
	// 若它已经指向整合包内的标准位置，目录不存在只说明"还没开过库"，不算路径失效。
	if cur := d.Get("sqlite_path"); cur != "" {
		want := config.DefaultStorageDBPath(root)
		switch {
		case samePath(cur, want):
		case !isDir(filepath.Dir(filepath.FromSlash(cur))):
			issues = append(issues, Issue{"sqlite_path", cur, filepath.ToSlash(want),
				"配置里的存档库文件所在目录不存在（整合包多半是从别的机器/盘搬来的）"})
		case !isFile(cur) && !underRoot(root, cur) && isFile(want):
			issues = append(issues, Issue{"sqlite_path", cur, filepath.ToSlash(want),
				"配置指的是整合包外的一条路径，那里并没有存档，而整合包里已经有一份存档" +
					"（多半是整合包从别处复制过来时把那条绝对路径一起带过来了）"})
		}
	}

	return issues
}

// Fix 应用 Detect 的结论，返回每一处修改的说明。
// 没有需要修复的项时返回 (nil, nil)。
func Fix(root string) ([]string, error) {
	issues := Detect(root)
	if len(issues) == 0 {
		return nil, nil
	}
	d, err := config.Open(config.LocalJSONPath(root))
	if err != nil {
		return nil, fmt.Errorf("打开配置失败：%w", err)
	}

	changed := make([]string, 0, len(issues))
	for _, is := range issues {
		want := filepath.ToSlash(is.Expected)
		d.Set(is.Key, want)
		changed = append(changed, fmt.Sprintf("%s：%s → %s", is.Key, is.Current, want))
	}
	if err := d.Save(); err != nil {
		return nil, fmt.Errorf("写回配置失败：%w", err)
	}
	return changed, nil
}

// Hint 把失效项整理成给玩家看的多行提示。
func Hint(issues []Issue) string {
	if len(issues) == 0 {
		return ""
	}
	out := "整合包里的配置仍指向别的位置（通常是打包/搬运前那台机器）：\n"
	for _, is := range issues {
		out += fmt.Sprintf("\n· %s：%s\n    → 应指向 %s\n    %s",
			is.Key, is.Current, filepath.ToSlash(is.Expected), is.Reason)
	}
	out += "\n\n点此行的「修复路径」可自动改好（不会动你的存档库文件）。"
	return out
}

func isDir(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.IsDir()
}

// isFile 报告 p 是不是一个真实存在的文件（目录不算）。
func isFile(p string) bool {
	if p == "" {
		return false
	}
	st, err := os.Stat(filepath.FromSlash(p))
	return err == nil && st.Mode().IsRegular()
}

// underRoot 报告 p 是否落在整合包目录之内（都用绝对路径比较）。
//
// 用途：把"配置指向包外的、已经没有存档的老路径"和"配置就在包内、只是还没开库"分开 ——
// 后者绝不能改（服务端首次连接时就会在那里建库）。
func underRoot(root, p string) bool {
	absRoot, err := filepath.Abs(root)
	if err != nil {
		return false
	}
	absPath, err := filepath.Abs(filepath.FromSlash(p))
	if err != nil {
		return false
	}
	rel, err := filepath.Rel(absRoot, absPath)
	if err != nil {
		return false
	}
	return rel != ".." && !strings.HasPrefix(rel, ".."+string(filepath.Separator))
}

// samePath 比较两个路径是否指向同一位置（忽略分隔符差异与大小写）。
func samePath(a, b string) bool {
	if a == "" || b == "" {
		return false
	}
	return strings.EqualFold(
		filepath.Clean(filepath.FromSlash(a)),
		filepath.Clean(filepath.FromSlash(b)),
	)
}
