package proc

// 子命令能力探测：整合包里那份服务端程序可能是**旧构建**，它只认自己那个时代的子命令
// （例如服务端只有 stop/check/start-storage 时的 CLI）。
// 于是"文件在不在"不足以决定能不能用它 —— 唯一可靠的办法是直接问程序本人（`--help`）。
//
// 为什么抽到这里（去重）：internal/run（会话编排）与 internal/pvfprep（内层 PVF 生成）各有一份
// 等价实现（各自的 helpSupportsSubcommand / resolveOrchestrator / goPreparerFor）。本文件是它们
// 的公共落点 —— 那两处可以在各自的下一次改动时改调这里，不必再造第四份。
// 判定口径必须三处一致：**独立词元**匹配（`launch_helper`、`--launch` 都不算"支持 launch"）。

import (
	"context"
	"os"
	"strings"
	"time"
)

// SubcommandProbeTimeout 是 `<exe> --help` 能力探测的上限。
//
// 探测只是"这次能不能走它"的判断，绝不能变成新的挂死点：盘上那份文件被杀软判为可疑时
// 是被挂起而不是报错，读它的输出会一直等下去，把整个启动流程堵在"准备启动"。
const SubcommandProbeTimeout = 10 * time.Second

// HelpOutput 取回 `<exe> --help` 的 stdout+stderr **合并**输出。
//
// 为什么必须合并：各版本的 usage 落点不一（服务端那份 dfolauncher 就写在 stderr 上），
// 只看 stdout 会永远探不到能力。返回 ok=false 表示"探不到"（起不来、超时、完全没有输出）。
// 退出码不为 0 也接受：usage 的退出码各版本不一（`--help` 有的 0、flag 报错时 2），
// 有输出就按输出判定。
func HelpOutput(exe string) (string, bool) {
	ctx, cancel := context.WithTimeout(context.Background(), SubcommandProbeTimeout)
	defer cancel()
	out, err := CommandContext(ctx, exe, "--help").CombinedOutput()
	if ctx.Err() != nil {
		return "", false
	}
	if len(out) == 0 && err != nil {
		return "", false
	}
	return string(out), true
}

// HelpNamesSubcommand 报告 usage 文本里是否真的出现了子命令 sub。
//
// 按"独立词元"匹配而不是 strings.Contains：`launch_helper` 这类字符串不该被当成"支持 launch"的证据。
// 实现取"按空白切分 + 只剥词首词尾标点"，词元内部**保持原样**，于是：
//   - `--launch` / `--init-storage` 是**旗标**，整词等于 `--launch` ≠ `launch`，判否（不会误当子命令）；
//   - `--server-only` 不会被拆成两段；
//   - `scripts/launch_local.py` 是一个词元（不等于 `launch`），而句子里单独出现的 `launch` 才算。
//
// 2026-10-05：internal/run 与 internal/pvfprep 各有一份等价实现（后者就是本函数的写法），
// 本次统一收敛到这里；两版在"旗标 / 下划线变体 / 句子中间的独立词"这些用例上结论一致，
// 差别只在标点：本写法把 `scripts/launch_local.py` 当整词（更保守），按非字母切分的旧写法
// 会把它拆成 `scripts` / `launch_local` / `py`（结论相同，都判否）。
func HelpNamesSubcommand(help, sub string) bool {
	if sub == "" {
		return false
	}
	for _, field := range strings.Fields(help) {
		if strings.Trim(field, "`'\"()[]{}<>,;:") == sub {
			return true
		}
	}
	return false
}

// ChooseSubcommand 在候选列表里挑出第一个由 support 认可的可执行文件。
// support 由调用方决定（生产实现是"文件存在 + --help 自述支持该子命令"）；
// 纯逻辑，便于表驱动单测（测试里造不出一份真的 PE，也不该为此造）。
func ChooseSubcommand(candidates []string, support func(string) bool) (string, bool) {
	if support == nil {
		return "", false
	}
	for _, exe := range candidates {
		if exe == "" {
			continue
		}
		if support(exe) {
			return exe, true
		}
	}
	return "", false
}

// ResolveSubcommand 找出一份**确实支持 sub 子命令**的可执行文件；没有就返回 false。
func ResolveSubcommand(candidates []string, sub string) (string, bool) {
	return ChooseSubcommand(candidates, func(exe string) bool {
		if !isRegularFile(exe) {
			return false
		}
		help, ok := HelpOutput(exe)
		if !ok {
			return false
		}
		return HelpNamesSubcommand(help, sub)
	})
}

// isRegularFile 报告路径是文件而不是目录（与服务端/启动器其它处的"存在且是文件"同义）。
func isRegularFile(path string) bool {
	info, err := os.Stat(path)
	return err == nil && info.Mode().IsRegular()
}
