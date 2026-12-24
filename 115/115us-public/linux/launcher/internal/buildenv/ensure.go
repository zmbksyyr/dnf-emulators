package buildenv

import (
	"context"
	"errors"
	"fmt"
	"net"
	"strings"
	"time"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/toolchain"
)

// EnsureTimeout 是单次"取编译环境包"的上限（下载 + 解压）。
//
// 比 internal/serverbuild.Timeout（15 分钟，服务端程序包的下载上限）宽：这里最坏情况要下
// 三个包（go 67 MB + gopath-mod 63 MB + server-src 11 MB ≈ 141 MB，接口径见 buildenv.go 常量）并把
// 208 MB 的工具链解压到盘上，慢网 + 机械盘要有余量；若整包取不到还要按分片重取一遍依赖缓存，
// 所以超时上限刻意留得宽 —— 超时后给的是明确的中文原因，而不是一直挂着。
const EnsureTimeout = 30 * time.Minute

// fetch 是"按发布仓库的依赖清单取包"的唯一入口。
//
// 包级变量 = 单测注入点：测试里用替身记录"有没有真的走这条路、要不要强制重下、点名了哪几个包"，
// 绝不真下载。默认实现直接用 internal/toolchain 的既有取源路径（唯一源、sha256 校验、
// 解压到清单声明的 target）—— 本包**不自己造下载路径**，免得源链语义出现第二份。
var fetch = func(ctx context.Context, root string, names []string, force bool, log *logbus.Bus, progress func(name string, done, total int64)) (toolchain.Outcome, error) {
	if force {
		return toolchain.EnsurePackagesForce(ctx, root, names, log, progress)
	}
	return toolchain.EnsurePackages(ctx, root, names, log, progress)
}

// Ensure 按需把编译环境备齐：缺什么就从既有源链取对应的**预编译包**（go / gopath-mod / server-src）。
//
// **全程不编译**：本函数只下载、校验、解压。编译在 Build 里，两者之间没有任何隐式跳转 ——
// 这条边界由本包的 TestEnsureDoesNotCompile（源码级）与 TestEnsureNeverCallsCompiler（替身计数）钉住。
//
// 返回 (ready, installed, err)：
//   - ready     ：本次调用之后编译环境是否齐备；
//   - installed ：这次是否真的下载解压过东西（调用方据此决定要不要在界面上说"已获取 X MB"）；
//   - err       ：可直接展示的中文错误（原因 / 缺什么 / 该放哪儿 / 下一步）。
//
// 已经齐备时**零下载**：只做几个 stat（清单仍会被拉一次，用于确认版本与来源，体积很小）。
func Ensure(ctx context.Context, root string, log *logbus.Bus, progress func(name string, done, total int64)) (ready, installed bool, err error) {
	if root == "" {
		return false, false, fmt.Errorf("尚未找到整合包目录（需包含 server 与 tools 文件夹），无法准备编译环境")
	}
	if ctx == nil {
		ctx = context.Background()
	}
	iv := Probe(root)
	if iv.Ready() {
		logf(log, "编译环境已就绪（无需下载）：%s", iv.Detail())
		return true, false, nil
	}

	download, disk, _ := Estimate(root)
	logf(log, "编译环境缺少：%s", iv.MissingText())
	logf(log, "正在按发布仓库的依赖清单取回编译环境（%s；下载约 %d MB，解压后约占 %d MB，含依赖缓存首次编译解出的模块目录）…",
		strings.Join(iv.MissingPackages(), "、"), download, disk)

	ctx, cancel := context.WithTimeout(ctx, EnsureTimeout)
	defer cancel()

	outcome, fetchErr := fetch(ctx, root, iv.MissingPackages(), false, log, progress)
	installed = outcome.Installed
	iv = Probe(root)

	// 复核一次：清单里的 check 字段**只认单个文件**（go 包只认 tools/go/bin/go.exe），
	// 所以"包被判定为已就位而整包跳过下载"是完全可能的 —— 例如玩家手工删过 tools/gopath，
	// 或上次解压只解了一半（go.exe 在、gopath 没了）。此时复核必然继续失败，
	// 唯一有效的动作是把**仍然缺的那几个包**强制重取一次（force 忽略 check 探测）。
	if fetchErr == nil && !iv.Ready() {
		still := iv.MissingPackages()
		if len(still) > 0 {
			if len(outcome.AbsentNames) > 0 {
				// 清单里根本没有这个包：再取一遍也没有（那是"源太旧"），
				// 直接给结论，别让玩家白等第二轮下载。
				logf(log, "发布仓库的依赖清单里没有这些包：%s", strings.Join(outcome.AbsentNames, "、"))
			} else {
				warnf(log, "清单自述这些包已就位，但编译环境仍不齐（%s），改为强制重新获取：%s",
					iv.MissingText(), strings.Join(still, "、"))
				more, err2 := fetch(ctx, root, still, true, log, progress)
				installed = installed || more.Installed
				fetchErr = err2
				outcome = more
				iv = Probe(root)
			}
		}
	}

	if iv.Ready() {
		if installed {
			okf(log, "编译环境已备齐（下载并解压完成）：%s", iv.Detail())
		} else {
			logf(log, "编译环境已齐备（无需下载）：%s", iv.Detail())
		}
		return true, installed, nil
	}

	reason := fetchReason(fetchErr)
	if reason == "" && len(outcome.AbsentNames) > 0 {
		reason = "发布仓库的依赖清单里没有 " + strings.Join(outcome.AbsentNames, "、") +
			" 包（清单太旧，或更新源不对）"
	}
	if reason == "" {
		reason = "包取回来了，但里面仍然缺文件（包本身不完整）"
	}
	errf(log, "无法备齐编译环境：%s", reason)
	return false, installed, fmt.Errorf("这份整合包缺少从源码编译所需的编译环境，已尝试从发布仓库获取但失败（原因：%s）\n"+
		"  还缺什么：%s\n"+
		"  Go 工具链应放在：%s\n"+
		"  依赖缓存应放在：%s\n"+
		"  服务端源码应放在：%s（至少要有 go.mod）\n"+
		"  下一步：① 检查网络后重试（`--build-server=ensure` 或界面上的对应按钮）；"+
		"② 或把发布仓库的 %s / %s / %s 三个预编译包手动解压到上面的路径。\n"+
		"  说明：这一步只下载预编译包，不会在本机编译任何东西。",
		reason, iv.MissingText(), iv.GoExe, iv.ModCache, iv.ModuleDir,
		GoPackage, GopathPackage, SourcePackage)
}

// fetchReason 把"取包"的失败翻译成能据以行动的原因（网络 / 清单 / 校验）。
//
// 与 internal/prebuilt.FetchReason 同一套分类口径（三大类的下一步不一样：网络问题换网络或重试、
// 清单太旧说明发布仓库还没上传这个包、校验失败通常是没下完整）。**不复用**那个函数是因为它的
// 文案是按 server-bin 包写死的；口径一致、措辞按本包的包名来。
func fetchReason(err error) string {
	switch {
	case err == nil:
		return ""
	case errors.Is(err, toolchain.ErrPackageNotInManifest):
		return "发布仓库的依赖清单里没有 " + strings.Join([]string{GoPackage, GopathPackage, SourcePackage}, "/") +
			" 包（清单太旧，或更新源不对）"
	case errors.Is(err, context.DeadlineExceeded), errors.Is(err, context.Canceled):
		return "下载超时或连接被中断（网络不可达 / 太慢）"
	}
	var ne net.Error
	if errors.As(err, &ne) && ne.Timeout() {
		return "网络超时：" + err.Error()
	}
	if strings.Contains(err.Error(), "校验失败") {
		return "sha256 校验失败（下载内容与清单不符，多半是没下完整）：" + err.Error()
	}
	return err.Error()
}

// UpdateSourceHint 返回"编译环境不齐"时给玩家的一句可执行提示（界面按钮旁用）。
func UpdateSourceHint() string {
	return "请检查网络后点「更新」页重试，或按日志里的路径手动放置 " +
		GoPackage + " / " + GopathPackage + " / " + SourcePackage + " 预编译包"
}
