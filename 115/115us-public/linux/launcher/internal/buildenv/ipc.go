package buildenv

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"strings"

	"dfolauncher/internal/logbus"
)

// Stage 是一次"从源码编译"会话的阶段。命令行与界面用**同一套名字**，避免两处各造一套说法。
//
//	estimate：只算空间与缺失项，不下载、不编译
//	ensure  ：只把编译环境取回来（下载预编译包），不编译
//	build   ：先按需备齐编译环境，再编出两个程序
type Stage string

const (
	StageEstimate Stage = "estimate"
	StageEnsure   Stage = "ensure"
	StageBuild    Stage = "build"
)

// ParseStage 把外部给的阶段名归一化。空串按 build —— 用户点下「从源码编译」就是想编，
// 要求他再选一次阶段只是多一步没意义的操作。
func ParseStage(s string) (Stage, bool) {
	switch strings.ToLower(strings.TrimSpace(s)) {
	case "", string(StageBuild):
		return StageBuild, true
	case string(StageEstimate):
		return StageEstimate, true
	case string(StageEnsure):
		return StageEnsure, true
	}
	return "", false
}

// StageList 是人类可读的阶段清单（报错与帮助文案共用，免得改了枚举忘了改文案）。
func StageList() string { return "estimate / ensure / build" }

// IPC 是「从源码编译」这一个 RPC 方法的全部外部依赖。
//
// 界面侧只注册**一个**方法（`server.buildFromSource`），动作由参数里的 action 选 ——
// 三个动作共享同一份状态判定与日志口径，不给界面留"三个方法各说一套"的机会。
type IPC struct {
	// Root 是整合包根目录。
	Root string
	// Log 是日志总线（可为 nil）。
	Log *logbus.Bus
	// Ctx 供调用方取消（可为 nil，按 context.Background 处理）。
	Ctx context.Context
	// Phase 是"现在进行到哪一步"的通知：phase 取 ensure / compile / done，
	// detail 是一句可直接显示的中文说明（界面转成 build.progress 事件）。可为 nil。
	Phase func(phase, detail string)
	// Progress 是下载字节进度（可为 nil；total<=0 表示进入解压这种没有百分比的阶段）。
	Progress func(name string, done, total int64)
	// Guard 在"会替换正在被使用的程序"的动作前挡一下（游戏在跑时必须先停下来）。
	// 由调用方注入（它才知道会话状态），可为 nil。
	Guard func(what string) error
}

// 阶段名（界面事件 build.progress 的 stage 字段）。业主 2026-10-05 要求界面能看到
// "下载 x/y MB → 解压 → 编译中 → 完成"，这三段就是它。
const (
	PhaseEnsure  = "ensure"
	PhaseCompile = "compile"
	PhaseDone    = "done"
)

// Dispatch 按 action 执行一次「从源码编译」调用，返回给界面的结果。
//
// 默认路径**不会**走到这里：只有界面上的「从源码编译」按钮（或命令行 --build-server）才调本方法。
func (o IPC) Dispatch(raw json.RawMessage) (any, error) {
	var args struct {
		Action string `json:"action"`
	}
	if len(bytes.TrimSpace(raw)) > 0 {
		if err := json.Unmarshal(raw, &args); err != nil {
			return nil, fmt.Errorf("参数格式错误：%w", err)
		}
	}
	stage, ok := ParseStage(args.Action)
	if !ok {
		return nil, fmt.Errorf("未知动作 %q：只认 %s", args.Action, StageList())
	}
	if o.Root == "" {
		return nil, fmt.Errorf("尚未找到整合包目录（需包含 server 与 tools 文件夹），无法从源码编译")
	}
	ctx := o.Ctx
	if ctx == nil {
		ctx = context.Background()
	}

	switch stage {
	case StageEstimate:
		// 只读探测：界面会在打开开发者页时静默问一次，所以这里刻意**不写日志**
		// （不下载、不编译，也没什么可留痕的；结论全在返回值里）。
		space := Explain(o.Root)
		o.phase(PhaseDone, space.Text)
		return space, nil

	case StageEnsure:
		o.phase(PhaseEnsure, "正在检查编译环境（缺失项按发布仓库的依赖清单取回，不编译）…")
		ready, installed, err := Ensure(ctx, o.Root, o.Log, o.progress())
		if err != nil {
			return nil, err
		}
		o.phase(PhaseDone, Probe(o.Root).Detail())
		return o.report(stage, ready, installed, nil), nil

	default: // StageBuild
		if o.Guard != nil {
			if err := o.Guard("从源码编译服务端"); err != nil {
				return nil, err
			}
		}
		o.phase(PhaseEnsure, "正在检查编译环境（缺失项按发布仓库的依赖清单取回，不编译）…")
		ready, installed, err := Ensure(ctx, o.Root, o.Log, o.progress())
		if err != nil {
			return nil, err
		}
		if !ready {
			return nil, fmt.Errorf("编译环境没有备齐，无法从源码编译：%s", Probe(o.Root).MissingText())
		}
		o.phase(PhaseCompile, "正在编译服务端程序与编排 CLI（首次可能需要几分钟，请勿关闭启动器）…")
		res, err := Build(ctx, o.Root, o.Log)
		if err != nil {
			return nil, err
		}
		o.phase(PhaseDone, fmt.Sprintf("编译完成：耗时 %.1f 秒；服务端程序 %s；编排 CLI %s；已清理构建缓存 %d 字节",
			float64(res.ElapsedMS)/1000, res.ServerExe, res.CLIExe, res.CacheFreedBytes))
		return o.report(stage, true, installed, &res), nil
	}
}

// phase 通知"现在进行到哪一步"（回调可为 nil）。
func (o IPC) phase(phase, detail string) {
	if o.Phase != nil {
		o.Phase(phase, detail)
	}
}

// report 组装给界面的统一结果：**每次都带上最新的编译环境判定**，界面不必再问一次。
func (o IPC) report(stage Stage, ready, installed bool, res *Result) map[string]any {
	out := map[string]any{
		"ready":     ready,
		"installed": installed,
		"state":     Probe(o.Root).Detail(),
		"stage":     string(stage),
	}
	if res != nil {
		out["result"] = *res
	}
	return out
}

// progress 把"下载进度"翻译成能给界面看的文案与字节数。
func (o IPC) progress() func(name string, done, total int64) {
	return func(name string, done, total int64) {
		if o.Progress != nil {
			o.Progress(name, done, total)
		}
		o.phase(PhaseEnsure, progressText(name, done, total))
	}
}

// progressText 是进度的一句话（界面遮罩与命令行共用同一套措辞）。
func progressText(name string, done, total int64) string {
	if total <= 0 {
		return "正在解压编译环境预编译包（" + name + "）…"
	}
	percent := int(done * 100 / total)
	if percent > 100 {
		percent = 100
	}
	return fmt.Sprintf("正在获取编译环境（%s）：%d%%", name, percent)
}

// RunCLI 执行一次 `--build-server[=stage]`，返回进程退出码：
//
//	0 = 成功（estimate 也返回 0）；1 = 环境/网络/编译失败；2 = 阶段名不认识
//
// 输出全部写 out（进度与报错同一条流，脚本可以一次抓全）；log 已经由命令行接到同一处输出。
// 这条入口与 IPC 走**同一批函数**（Explain / Ensure / Build），所以"命令行能过、界面不能过"
// 这种不一致不会出现。
func RunCLI(ctx context.Context, root, stageText string, log *logbus.Bus, out io.Writer) int {
	if out == nil {
		out = io.Discard
	}
	stage, ok := ParseStage(stageText)
	if !ok {
		fmt.Fprintf(out, "未知的编译阶段 %q：只认 %s\n", stageText, StageList())
		return 2
	}
	if root == "" {
		fmt.Fprintln(out, "尚未找到整合包目录（需包含 server 与 tools 文件夹），无法从源码编译")
		return 1
	}
	switch stage {
	case StageEstimate:
		space := Explain(root)
		ready, detail := State(root)
		fmt.Fprintf(out, "编译环境：%s\n", detail)
		fmt.Fprintf(out, "%s\n", space.Text)
		fmt.Fprintf(out, "空间预估：下载 %d MB / 解压后多占 %d MB / 编译峰值 %d MB（ready=%v）\n",
			space.DownloadMB, space.DiskMB, space.PeakMB, ready)
		return 0

	case StageEnsure:
		_, installed, err := Ensure(ctx, root, log, cliProgress(out))
		if err != nil {
			fmt.Fprintf(out, "准备编译环境失败：%v\n", err)
			return 1
		}
		// Ensure 自己会往日志里写结论（CLI 已把日志接到同一处输出）：这里只在"真的下载过"
		// 或"没有日志总线"时补一句，避免同一条结论被打印两遍。
		if installed {
			fmt.Fprintf(out, "编译环境已就绪（本次下载并解压完成）：%s\n", Probe(root).Detail())
		} else if log == nil {
			fmt.Fprintf(out, "编译环境已就绪（无需下载）：%s\n", Probe(root).Detail())
		}
		return 0

	default: // StageBuild
		if _, _, err := Ensure(ctx, root, log, cliProgress(out)); err != nil {
			fmt.Fprintf(out, "准备编译环境失败，已中止编译：%v\n", err)
			return 1
		}
		res, err := Build(ctx, root, log)
		if err != nil {
			fmt.Fprintf(out, "从源码编译失败：%v\n", err)
			return 1
		}
		fmt.Fprintf(out, "从源码编译完成：耗时 %.1f 秒\n  服务端程序：%s（%d 字节）\n  编排 CLI：%s（%d 字节）\n  已清理构建缓存：%d 字节\n",
			float64(res.ElapsedMS)/1000, res.ServerExe, res.ServerBytes, res.CLIExe, res.CLIBytes, res.CacheFreedBytes)
		return 0
	}
}

// cliProgress 造出命令行的下载进度打印（每跨过 10% 打一行，避免把终端刷爆）。
func cliProgress(out io.Writer) func(name string, done, total int64) {
	last := map[string]int{}
	unbounded := map[string]bool{}
	return func(name string, done, total int64) {
		if total <= 0 {
			// 解压阶段没有百分比：每个包只说一次。
			if unbounded[name] {
				return
			}
			unbounded[name] = true
			fmt.Fprintf(out, "%s\n", progressText(name, 0, 0))
			return
		}
		percent := int(done * 100 / total)
		if prev, seen := last[name]; seen && percent-prev < 10 && percent != 100 {
			return
		}
		last[name] = percent
		fmt.Fprintf(out, "%s\n", progressText(name, done, total))
	}
}
