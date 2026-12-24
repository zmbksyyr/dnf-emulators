// Package toolpath 解析"便携运行环境"（tools/）的真实位置。
//
// 背景（2026-10-04 用户实测布局）：整合包把整个 tools 目录**移到了上一层**：
//
//	C:\Game\dof\115us\115\          ← 整合包根（含 server/、scripts/、启动器 exe）
//	C:\Game\dof\115us\tools\        ← 运行环境（go/、gopath/；**没有 python，也没有数据库运行时**）
//	C:\Game\dof\115us\gm-tool\python\ ← Python 是 GM 工具专属依赖（2026-10-05 移出 tools/）
//
// 而启动器里到处是 filepath.Join(root, "tools", ...)：体检因此报"PostgreSQL 运行时缺少 3 个
// 文件"（error 级会挡住「开始游戏」）、serverbuild 只靠 PATH 找 go。这个包把"运行环境目录在哪"
// 收敛成一处判断，两种布局都支持：
//
//  1. DFO_TOOLS 环境变量（显式指定，便于自定义/自动化；目录存在才认）
//  2. <包根>/tools            —— 标准布局（整合包自带 tools）
//  3. <包根>/../tools         —— tools 被整体移到上一层（上面的实测布局）
//
// 判断依据是"目标子路径确实存在"，而不是"目录存在"：<包根>/tools 可能是启动器补下载留下的
// 半成品（只有 .part 或 gopath），那样不该压过上一层那份完整的运行环境。
package toolpath

import (
	"os"
	"path/filepath"
	"strings"
)

// RelTools 是运行环境相对包根的标准位置（错误信息与测试都按它写）。
const RelTools = "tools"

func exists(p string) bool {
	if p == "" {
		return false
	}
	_, err := os.Stat(p)
	return err == nil
}

// In 返回 tools 下某个子路径的真实位置（按候选优先级取第一个存在的）。
//
// 都不存在时给出**标准位置**（<包根>/tools/...）：调用方的错误信息、初始化落点都按它写，
// 保持与既有行为一致（例如 toolchain 会把缺的包下载到标准位置）。
func In(root string, parts ...string) string {
	standard := ""
	if root != "" {
		standard = joinAll(append([]string{root, RelTools}, parts...)...)
	}
	// 1) DFO_TOOLS：用户显式指定（存在才认，避免指向一个空目录反而更糟）
	if v := strings.TrimSpace(os.Getenv("DFO_TOOLS")); v != "" {
		if p := joinAll(append([]string{v}, parts...)...); exists(p) {
			return p
		}
	}
	// 2) 标准布局
	if standard != "" && exists(standard) {
		return standard
	}
	// 3) tools 被整体移到上一层
	if root != "" {
		if p := joinAll(append([]string{root, "..", RelTools}, parts...)...); exists(p) {
			return p
		}
	}
	if standard != "" {
		return standard
	}
	return joinAll(parts...)
}

func joinAll(parts ...string) string {
	p := ""
	for _, part := range parts {
		p = filepath.Join(p, part)
	}
	return p
}

// ToolsDir 返回运行环境根目录（tools/）。
func ToolsDir(root string) string { return In(root) }

// 说明：这里原有 Python(root) —— 返回 tools/python/python.exe。
// 2026-10-05 业主决策"最小预装环境、不需要外部依赖、没有 python、不要有回退路线了"之后，
// 启动/停止链路、内层 PVF 生成、首次存储初始化（storeboot → dfolauncher init-storage）都已改走 Go，
// 它最后的调用方随之消失，函数一并删除：留着它只会让"盘上还得有 python.exe"看起来仍然成立。
// 同批删掉的还有 PythonCandidates（按候选逐个试解释器）与 Script（在三个位置找 .py 辅助脚本）。

// 说明：这里原有 PgBin(root) —— 返回 tools/pg/pgsql/bin（PostgreSQL 便携运行时）。
// 业主 2026-10-05 决策「彻底移除 pgsql 支持」之后，存档是内置 SQLite 的一个库文件，
// 启动器不再需要任何数据库可执行文件，它最后的调用方（internal/check 的运行时检查、
// internal/envfix 的路径修复、internal/config 的 PG 档生成）都已删除，函数一并删除：
// 留着它只会让"盘上还得有 PostgreSQL 便携运行时"这件事看起来仍然成立。

// GoExe 返回便携 Go 工具链的 go.exe（不检查 PATH；调用方自己回退 PATH）。
func GoExe(root string) string { return In(root, "go", "bin", "go.exe") }

// Gopath 返回包内 GOPATH（构建缓存与依赖缓存的落点）。
func Gopath(root string) string { return In(root, "gopath") }

// 说明：这里原有 Script(root, name) —— 在 <包根>/scripts、包根、服务端脚本目录三处找 .py 辅助脚本
// （stop_environment.py 等），并为缺失时的提示给出"规范位置"。2026-10-05 业主决策
// "没有 python、不要有回退路线了"之后，启动/停止链路不再调用任何 Python 脚本，
// 最后两个调用方（internal/run 的停止回退、internal/check 的脚本完整性校验）都已删除，
// 该函数随之删除：留着它只会让"某个 .py 脚本还得在盘上"这件事看起来仍然成立。
