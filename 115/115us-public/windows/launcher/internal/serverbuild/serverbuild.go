// Package serverbuild 用整合包自带的便携 Go 工具链就地编译服务端程序。
//
// 背景（2026-09-20 实测故障）：服务端源码在仓库里，编译产物 bin/*.exe 不在
// （server/work/dfo-lan/.gitignore 排除 /bin/）。玩家通过「更新」页或 git 拿到新源码后，
// 盘上的 exe 仍是旧构建；源码一旦新增命令行参数，channel_probe.py 按"configs 里存在对应
// 文件"追加参数就会让旧 exe 直接退出（flag provided but not defined → exit status 1），
// 启动器侧表现为「启动脚本异常退出：exit status 1」。
//
// 这里把当前源码编成候选版 bin/wireprobe-handoff-source.exe（沿用 server/AGENTS.md 的
// 候选版约定，**不覆盖 39 版归档基准**），让玩家机器可以自愈，而不是只能把配置移走、
// 丢掉对应功能。
package serverbuild

import (
	"bytes"
	"context"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"time"

	"dfolauncher/internal/toolpath"
	"dfolauncher/internal/cacheclean"
	"dfolauncher/internal/config"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/modkit"
	"dfolauncher/internal/proc"
)

const (
	// CandidateRel 是候选版产物的相对路径（相对 server/），与 server/AGENTS.md 的约定一致。
	CandidateRel = "work/dfo-lan/bin/wireprobe-handoff-source.exe"
	// PVFDefaultRel 是**全量 PVF 直读默认程序**的相对路径（相对 server/）。
	//
	// 2026-10-01 上游把 PVF 直读定为默认启动模式：`configs/pvf-default.json` 的 binary 字段
	// 指向它，三个根启动入口（启动服务端.cmd / 启动游戏.cmd / 启动游戏-奥德赛.cmd）都经
	// launch_local.py 默认加载该 profile。上游 `server/Build-Server.ps1` 的规则是：
	// **首次构建**（该文件不存在）时把候选版复制成它；已经存在时**保留**，只有
	// `-UpdatePVFDefault` 显式发布才覆盖 —— 因为盘上那份可能是"已实机验收"的正式程序，
	// 不能被一次普通重编悄悄换掉。
	//
	// 另注：它不会经更新通道下发（`bin/` 在 update 的 localOnlyDir 里），只能本机编译产生。
	PVFDefaultRel = "work/dfo-lan/bin/wireprobe-pvf.exe"
	// ModuleRel 是 Go 模块根目录（相对 server/）。
	ModuleRel = "work/dfo-lan"
	// Timeout 是单次"补齐服务端程序"的上限。
	//
	// 2026-10-05 起启动链只走预编译包（约 23 MB 下载 + 解压），不再是编译，所以这个上限
	// 实际约束的是下载；显式的 `--source-build`（开发者动作）仍按它约束编译。
	Timeout = 15 * time.Minute
	// defaultProxy 是模块代理回退值，刻意不用 proxy.golang.org：实测本机与国内常见网络
	// 下它不可达（dial tcp 超时），换成国内镜像可用。已有 GOPROXY 环境变量时不覆盖。
	defaultProxy = "https://goproxy.cn,direct"
)

// CandidatePath 返回候选版产物的绝对路径。
func CandidatePath(root string) string {
	return filepath.Join(root, "server", filepath.FromSlash(CandidateRel))
}

// PVFDefaultPath 返回全量 PVF 直读默认程序的绝对路径。
func PVFDefaultPath(root string) string {
	return filepath.Join(root, "server", filepath.FromSlash(PVFDefaultRel))
}

// ModuleDir 返回服务端 Go 模块根目录。
func ModuleDir(root string) string {
	return filepath.Join(root, "server", filepath.FromSlash(ModuleRel))
}

// Available 报告是否具备就地编译的条件，并返回 Go 工具链路径。
//
// 两个前提：找到 Go（包内 tools/go 或 PATH）且源码目录在盘上。任一不满足时调用方应退回
// 「移出配置」的兼容方式，而不是给玩家一个点了必然失败的按钮。
func Available(root string) (string, bool) {
	goExe := config.GoExe(root)
	if goExe == "" || !isDir(ModuleDir(root)) {
		return goExe, false
	}
	return goExe, true
}

// ProgramPresent 报告"当前配置指向的那个服务端程序"是否已经在盘上。
//
// 与 Available 的区别（2026-10-05 实测踩过）：Available 问的是**能不能就地编译**（返回的是
// Go 工具链路径）；本函数问的是**有没有可以直接跑的程序**。判断"预编译产物（tools-server-bin.zip）
// 能否免掉一次编译"时必须用它 —— 否则机器上只要有 Go，就永远走编译，预编译包形同虚设。
//
// 0 字节、或该路径上是目录，都算"没有程序"（防被安全软件清零/写坏的半截文件被当成可用）。
func ProgramPresent(root string) bool {
	p := ServerProgramPath(root)
	if p == "" {
		return false
	}
	st, err := os.Stat(p)
	return err == nil && !st.IsDir() && st.Size() > 0
}

// ServerProgramPath 返回"当前配置指向的那个服务端程序"的绝对路径。
//
// 与 ProgramPresent 同源：launcher.local.json 的 server_binary 优先，未声明时按默认档
// （PVF 直读程序）；相对路径以 server/ 为基准解析。导出它是为了"缺程序"的报错能直接写出
// 玩家该把文件放到哪儿 —— 文案与判定同源，不会出现"报错里的路径和实际判的不是一个"。
// 空 root 返回空串。
func ServerProgramPath(root string) string {
	if root == "" {
		return ""
	}
	rel := config.ServerBinaryRel(root)
	if rel == "" {
		rel = config.DefaultServerBinary
	}
	if rel == "" {
		return ""
	}
	p := filepath.FromSlash(rel)
	if !filepath.IsAbs(p) {
		p = filepath.Join(root, "server", p)
	}
	return p
}

// syncServerModsGen 在编译前把服务端侧的 mod 加载器（mods/zz_mods_gen.go）按本机 mods/ 现状重算。
//
// 加载器不是数据清单，是**编译期加载代码**：它 import 各已装 mod 并暴露 RegisterMods()，
// 因此它决定"哪些 mod 被编进这份服务端程序"。重算入口见 modkit.SyncServerModsGen。
//
// 为什么每次编译都算：仓库里那份是**干净形态**（谁都不会因为它编不过），本机装了 mod 之后
// 由引擎改写本机这份；装卸会写，但"本机这份被人手改/被别人的提交覆盖/装了 mod 目录却漏了
// import"这几种漂移只有编译前重算才兜得住（2026-10-06 现场就是加载器里 import 着已经不存在的
// `giveaway.random-equipment`，`go build` 报 `package … is not in std`，服务端编不出来）。
//
// 失败只提示、不中止编译：盘上那份仍然可能是对的，为它挡掉整次编译不值当；
// 但要让日志里留下话，免得又变成"编译成功、mod 却没接上"。
func syncServerModsGen(root string, log *logbus.Bus) {
	moduleDir := ModuleDir(root)
	changed, err := modkit.SyncServerModsGen(moduleDir)
	switch {
	case err != nil:
		if log != nil {
			log.Warn("mod 加载器重算失败（按盘上那份继续编译）：%v", err)
		}
	case changed && log != nil:
		log.Info("已按本机 mod 目录重算 mods/zz_mods_gen.go（服务端侧的 mod 加载器：决定本机哪些 mod 被编进来）")
	}
}

// Build 把当前源码编译成候选版产物，返回产物绝对路径。
//
// 可选参数 goSink（最多一个）是"把这颗 go 的逐行输出额外收一份"的出口，供**编译失败之后的自修复**
// 判断失败类型用（见 internal/buildenv 的 selfHealAfterFailure 与 gapfill.go 的 RemoveGapFillers）。
// 做成可选参数是为了不动既有调用点：`serverbuild.Build(ctx, root, log)` 与从前一字不差。
//
// 环境变量都只在子进程里生效，不改玩家系统设置：
//   - GOPATH/GOCACHE 落到包内 tools/gopath：依赖缓存随整合包走，再次编译不必联网；
//   - GOFLAGS=-mod=mod、GOTOOLCHAIN=local：不因 go.mod 的版本要求去下载新工具链；
//   - CGO_ENABLED=0：纯 Go 构建，不需要 C 编译器；
//   - GOPROXY 默认国内镜像、GOSUMDB 关闭：go.sum 仍逐模块校验哈希，只是跳过 sumdb 在线查询
//     （sumdb 的默认地址在同样受限的网络下不可达，开启会让编译在网络这一步卡死）。
func Build(ctx context.Context, root string, log *logbus.Bus, goSink ...*bytes.Buffer) (string, error) {
	var extra *bytes.Buffer
	if len(goSink) > 0 {
		extra = goSink[0]
	}
	goExe, ok := Available(root)
	if !ok {
		if goExe == "" {
			return "", fmt.Errorf("未找到 Go 工具链（%s 或 PATH 中的 go）",
				toolpath.GoExe(root))
		}
		return "", fmt.Errorf("缺少服务端源码目录：%s", ModuleDir(root))
	}
	out := CandidatePath(root)
	if err := os.MkdirAll(filepath.Dir(out), 0o755); err != nil {
		return "", fmt.Errorf("创建 bin 目录失败：%w", err)
	}
	// 编译前按本机 mods/ 现状重算服务端侧的 mod 加载器（见 modkit.SyncServerModsGen）。
	//
	// 加载器是**编译期加载代码**（import 各已装 mod + 暴露 RegisterMods()），决定"哪些 mod
	// 被编进这份程序"。仓库里提交的是干净形态，本机装了 mod 由引擎改写本机这份；装卸会写，
	// 但"被手改 / 被别人的提交覆盖 / 装了目录却漏了 import"这些漂移只有编译前重算兜得住
	//（2026-10-06 现场：加载器 import 着已经不存在的 mod，`go build` 报 `is not in std`）。
	syncServerModsGen(root, log)
	// 先删旧产物：编译中途失败时不会留下一个"看起来编译成功"的陈旧文件。
	if err := os.Remove(out); err != nil && !os.IsNotExist(err) {
		return "", fmt.Errorf("无法清理旧产物 %s：%w", out, err)
	}

	// go build 是控制台程序：必须走 proc.CommandContext。漏了它的话，玩家每次
	// 「更新后自动重编」「重新编译」都会看到一个黑框**挂满整个编译过程**（几十秒）。
	cmd := proc.CommandContext(ctx, goExe, "build", "-trimpath", "-o", out, "./cmd/wireprobe")
	cmd.Dir = ModuleDir(root)
	cmd.Env = buildEnv(root)
	// go 的输出要**同时**做两件事：进日志（玩家看过程）与留在缓冲里（失败时认错误类型）。
	// 原来只在 log != nil 时才挂管道，那样无日志的调用（命令行）连输出都拿不到，
	// 也就没法把"重复定义"这种能给出确定处置的失败单独认出来。
	var goOut bytes.Buffer
	sink := proc.NewLineWriter(func(line string) {
		goOut.WriteString(line)
		goOut.WriteByte('\n')
		if extra != nil {
			extra.WriteString(line)
			extra.WriteByte('\n')
		}
		if log != nil {
			log.Info("[go] %s", line)
		}
	})
	cmd.Stdout, cmd.Stderr = sink, sink
	runErr := cmd.Run()
	sink.Flush()
	if runErr != nil {
		if ctx.Err() != nil {
			return "", fmt.Errorf("编译超时（%s）后中止", Timeout)
		}
		if hint := diagnoseRedeclare(ModuleDir(root), goOut.String()); hint != "" {
			return "", fmt.Errorf("go build 失败：%w%s", runErr, hint)
		}
		return "", fmt.Errorf("go build 失败：%w", runErr)
	}
	st, err := os.Stat(out)
	if err != nil {
		return "", fmt.Errorf("编译没有产出 %s：%w", out, err)
	}
	if log != nil {
		log.OK("服务端程序已编译：%s（%.1f MB）", out, float64(st.Size())/(1024*1024))
	}
	// 构建缓存用后即清（用户规则 2026-10-04：每次构建之后的缓存自动删除，不留垃圾占空间）。
	// 只清 tools/gopath/gocache（纯构建缓存，可重建）；tools/gopath/pkg/mod 是依赖下载缓存，
	// 留着可以让下次编译不必联网，体积也小得多。
	if freed := cacheclean.CleanBuildCache(root); freed > 0 && log != nil {
		log.Info("已清理本次编译的构建缓存（约 %.1f MB）", float64(freed)/(1024*1024))
	}
	// 首次构建补齐 PVF 直读默认程序（与上游 Build-Server.ps1 同规则；已有则保留）。
	syncPVFDefault(root, out, log)
	return out, nil
}

// PublishPVFDefault 把刚编出的候选版**显式发布**为 PVF 直读默认程序// （`bin/wireprobe-pvf.exe`），对应上游 `Build-Server.ps1 -UpdatePVFDefault`。
//
// 为什么需要它与 syncPVFDefault 并存：
//   - syncPVFDefault 是"缺失才补齐"，保护**已验收的发布程序**不被闲杂构建顶掉；
//   - 但 PVF 直读模式下 profile 的 binary 就是 `wireprobe-pvf.exe`，源码改完后
//     若不发布，跑的仍是旧程序 —— 实机表现是"日志说编译成功、bug 却原样复现"
//     （服务器仓 `analysis/tasks/next145-直读模式重编后发布PVF默认程序-根治.md`）。
//
// 边界：只由"用户确实触发的服务端重编"这条路径调用，不做后台自动替换。
// 旧程序先备份成 `<名字>.previous-<时间戳>`，可回滚；**只保留最近这一次备份**
// （见 prunePreviousBackups）。
//
// 内容与盘上那份逐字节一致时**不重写内容、不留备份**，但会刷新 dst 的时间戳：
// 时间戳是"重编过没有"的对外观测口（`internal/modlib` 的判据③），
// 不刷新就等于"玩家点了「强制编译服务端」，面板却说没编"。详见那段注释。
func PublishPVFDefault(root string, log *logbus.Bus) error {
	src := CandidatePath(root)
	dst := PVFDefaultPath(root)
	st, err := os.Stat(src)
	if err != nil {
		return fmt.Errorf("候选版不存在，无法发布：%w", err)
	}
	// backup 是本次为旧程序建立的备份名；为空表示"没有可保留的上一次"，
	// 收尾时不清理任何历史备份。
	backup := ""
	if prev, statErr := os.Stat(dst); statErr == nil {
		if prev.Size() == st.Size() {
			same, hashErr := sameContent(src, dst)
			if hashErr == nil && same {
				// 内容一致也要把 dst 的时间戳推到"这次构建"（不重写内容、不产生备份）。
				//
				// 为什么（2026-10-07 实机现场）：程序时间戳被 MOD 列表当成"重编过没有"的
				// 证据（internal/modlib 的判据③）。源码没变时重编产出逐字节相同的程序，
				// 这里若原样返回，玩家点了「强制编译服务端」、日志说"已是最新"，
				// 而程序 mtime 一动不动 —— 面板永远显示「未生效（需编译服务端）」，
				// 用户无论点多少次都修不好。内容既然就是这次构建的产物，时间戳照实刷新。
				now := time.Now()
				if err := os.Chtimes(dst, now, now); err != nil && log != nil {
					log.Warn("刷新 PVF 直读默认程序时间戳失败：%v", err)
				}
				if log != nil {
					log.Info("PVF 直读默认程序已是最新（与本次构建一致），内容未重写；已刷新时间戳")
				}
				return nil
			}
		}
		backup = dst + ".previous-" + time.Now().Format("20060102-150405")
		if err := copyFile(dst, backup); err != nil {
			if log != nil {
				log.Warn("备份旧 PVF 默认程序失败：%v（继续发布）", err)
			}
			backup = "" // 本次没建成备份，就不要在收尾时删掉别人
		} else if log != nil {
			log.Info("旧 PVF 默认程序已备份：%s", filepath.Base(backup))
		}
	}
	// 发布失败（或压根没编出新程序）就立刻返回：历史备份一个都不动，玩家仍能回滚。
	if err := copyFile(src, dst); err != nil {
		return fmt.Errorf("发布 %s 失败：%w", filepath.FromSlash(PVFDefaultRel), err)
	}
	if log != nil {
		log.OK("已发布新的 PVF 直读默认程序：%s", filepath.FromSlash(PVFDefaultRel))
	}
	// 新程序确实就位了，才清理更早的备份 —— 只留刚才这一份（= 上一版）。
	// 编译失败时调用方（tryRebuildServer）不会走到这里，所以"失败保留旧备份"是天然成立的。
	prunePreviousBackups(dst, backup, log)
	return nil
}

// prunePreviousBackups 只保留 keep 这一份 `<dst>.previous-*` 备份，更早的删掉。
//
// 为什么（2026-10-02 玩家反馈）：每发布一次就备份一份，玩家的 server/.../bin/ 里
// 会攒下几十个 wireprobe-pvf.exe.previous-*（几十 MB 一份，白占空间也难辨认）。
// 回滚只需要上一版，故发布成功后收敛成一份。
//
// 只在"新程序已经就位"之后调用，且 keep 为空（没生出新备份）时不删任何东西。
func prunePreviousBackups(dst, keep string, log *logbus.Bus) {
	if keep == "" {
		return
	}
	dir := filepath.Dir(dst)
	prefix := filepath.Base(dst) + ".previous-"
	entries, err := os.ReadDir(dir)
	if err != nil {
		if log != nil {
			log.Warn("清理旧备份失败：%v", err)
		}
		return
	}
	removed := 0
	for _, e := range entries {
		if e.IsDir() || !strings.HasPrefix(e.Name(), prefix) {
			continue
		}
		full := filepath.Join(dir, e.Name())
		if full == keep {
			continue
		}
		if err := os.Remove(full); err != nil {
			if log != nil {
				log.Warn("删除旧备份 %s 失败：%v", e.Name(), err)
			}
			continue
		}
		removed++
	}
	if removed > 0 && log != nil {
		log.Info("已清理 %d 个更早的服务端程序备份（只保留上一次）", removed)
	}
}

// sameContent 比较两个文件内容是否一致（先比大小，再比内容）。
func sameContent(a, b string) (bool, error) {
	ba, err := os.ReadFile(a)
	if err != nil {
		return false, err
	}
	bb, err := os.ReadFile(b)
	if err != nil {
		return false, err
	}
	return bytes.Equal(ba, bb), nil
}

// syncPVFDefault 在 `bin/wireprobe-pvf.exe` **不存在**时，把刚编出的候选版复制成它；
// 已存在时**保留不动**。
//
// 为什么：2026-10-01 起 PVF 直读是默认启动模式，launch_local.py 默认 profile
// （configs/pvf-default.json）的 binary 就指向 `wireprobe-pvf.exe`。缺了它，三个根启动
// 入口都起不来。而上游 `Build-Server.ps1` 明确"已有确认 PVF 程序默认保留"——盘上那份
// 可能是已实机验收的正式程序，不能被一次普通的"服务端编译"覆盖（那会让玩家悄悄跑上
// 一个未验收的构建）。因此只在缺失时补齐，覆盖必须由发布方显式操作。
//
// 复制失败不是编译失败：候选版已经产出，仍可用 `--source-build` 或手工切换。只记警告。
func syncPVFDefault(root, candidate string, log *logbus.Bus) {
	dst := PVFDefaultPath(root)
	if _, err := os.Stat(dst); err == nil {
		// 已存在：保留。上游语义是"确认程序不被普通构建替换"。
		if log != nil {
			log.Info("已存在 %s，保留现有 PVF 直读程序（如需发布新构建请显式操作）", filepath.FromSlash(PVFDefaultRel))
		}
		return
	} else if !os.IsNotExist(err) {
		if log != nil {
			log.Warn("检查 PVF 直读程序失败：%v", err)
		}
		return
	}
	if err := copyFile(candidate, dst); err != nil {
		if log != nil {
			log.Warn("补齐 %s 失败：%v（候选版仍可用）", filepath.FromSlash(PVFDefaultRel), err)
		}
		return
	}
	if log != nil {
		log.OK("已补齐 PVF 直读默认程序：%s", filepath.FromSlash(PVFDefaultRel))
	}
}

// copyFile 复制文件（先写临时文件再改名，避免留下半个可执行文件）。
func copyFile(src, dst string) error {
	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		return err
	}
	data, err := os.ReadFile(src)
	if err != nil {
		return err
	}
	tmp := dst + ".partial"
	if err := os.WriteFile(tmp, data, 0o755); err != nil {
		return err
	}
	if err := os.Rename(tmp, dst); err != nil {
		_ = os.Remove(tmp)
		return err
	}
	return nil
}

// buildEnv 组装编译子进程的环境：保留玩家环境，只覆盖必要项。
func buildEnv(root string) []string {
	over := map[string]string{
		"GOFLAGS":     "-mod=mod",
		"GOTOOLCHAIN": "local",
		"CGO_ENABLED": "0",
	}
	// GOPATH/GOCACHE **无条件**指到包内：以前只在 tools/gopath 已存在时才覆盖，而精简整合包
	// （或玩家执行过"移除 tools"之后）没有这个目录 —— 那样 go build 会退回用户级默认缓存
	// %LOCALAPPDATA%\go-build 与 %USERPROFILE%\go\pkg\mod，越编越大又不在整合包里，
	// 玩家既看不见也不知道该删（2026-10-04 实测：开发机上这种默认缓存累积 13.9 GB）。
	// 目录不存在就建出来（只是个缓存目录，放在包内才能被"构建后清理"一并收掉）。
	gopath := toolpath.Gopath(root)
	gocache := filepath.Join(gopath, "gocache")
	if err := os.MkdirAll(gocache, 0o755); err == nil {
		over["GOPATH"] = gopath
		over["GOCACHE"] = gocache
	}
	if os.Getenv("GOPROXY") == "" {
		over["GOPROXY"] = defaultProxy
	}
	if os.Getenv("GOSUMDB") == "" {
		over["GOSUMDB"] = "off"
	}
	env := make([]string, 0, len(os.Environ())+len(over))
	for _, kv := range os.Environ() {
		key := kv
		if i := strings.IndexByte(kv, '='); i >= 0 {
			key = kv[:i]
		}
		if _, replaced := over[strings.ToUpper(key)]; replaced {
			continue
		}
		env = append(env, kv)
	}
	for k, v := range over {
		env = append(env, k+"="+v)
	}
	return env
}

func isDir(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.IsDir()
}
