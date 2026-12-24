// Package buildenv 是「从源码编译服务端」的环境编排层 —— **只有用户显式选择"从源码编译"时才会被调用**。
//
// 业主 2026-10-05 要求（原话）："我想让 exe 拥有编译能力"。它与既有硬性要求必须共存：
// **默认绝不编译**。所以本包只被两条**显式**入口调用：
//
//	命令行：`--build-server[=estimate|ensure|build]`（无 GUI 验证与排查用）
//	启动器：IPC `server.buildFromSource`（界面上的「从源码编译」按钮）
//
// 玩家正常玩的那条路（「开始游戏」、启动静默准备、更新）走的是 internal/prebuilt 的
// 预编译包路径，那一路由 internal/prebuilt 的源码级守门测试钉住
// "不许出现任何编译调用"；本包不参与其中，也不会被它们调用（见本包 TestEnsureDoesNotCompile）。
//
// 四件事分开，各自可单独验收：
//
//	State    ：盘上的编译环境缺什么（**只看本地**，不发任何网络请求）
//	Estimate ：给界面/命令行用的空间预估（要下载多少、解压后占多少、编译峰值多少）
//	Ensure   ：缺什么就按**既有源链**取对应的预编译包（go / gopath-mod / server-src），只下载不编译
//	Build    ：用包内 Go 工具链编出服务端程序与编排 CLI，收尾只清 GOCACHE
//
// 存储布局（业主决定：编译产物跟随代码仓库）：编译环境本身也是**预编译包**，与玩家用的
// server-bin / server-configs 走 toolchain 那一条取源路径（唯一源），本包不自己造下载路径。
package buildenv

import (
	"os"
	"path/filepath"
	"strconv"
	"strings"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/serverbuild"
	"dfolauncher/internal/toolpath"
)

// 清单里的包名（发布仓库 tools/manifest.json 的 packages[].name）。
//
// 沿用 internal/toolchain 的清单语义：名字对不上就等于"这个源太旧、没有这个包"，
// 由 toolchain.EnsurePackages 的如实报错给出（没有备用源可换）。
const (
	// GoPackage 是便携 Go 工具链（tools/tools-go.zip → tools/，解压出 tools/go）。
	GoPackage = "go"
	// GopathPackage 是服务端编译依赖缓存（tools/tools-gopath-mod.zip → tools/，解压出 tools/gopath）。
	//
	// 有它才能"离线编译"：没有它时 go 会去 GOPROXY 拉模块 —— 玩家网络下这事要么很慢，要么直接失败。
	GopathPackage = "gopath-mod"
	// SourcePackage 是服务端源码与嵌入资源（tools/tools-server-src.zip → server/work/dfo-lan）。
	SourcePackage = "server-src"
)

// 空间预估用的常量。**全部有出处，改了要一起改**。
//
// 下载量取自发布仓库 tools/manifest.json 里这三个包的 size 字段（2026-10-05 实测值；
// sourceDownloadBytes 同日随 server-src 换包按清单重对，见下面 sourceDiskMB 那段）；
// 解压/编译后体积取自本机实测占用（逐项数值见下，每一条都能照着量一遍）。
//
// 业主给的概数是"下载 ≈97 MB / 常驻 ≈425 MB / 峰值再 +0.5~1 GB"（旧缓存时代的数）。
// 2026-10-05 依赖缓存扩到模块图全覆盖（28,881,300 → 65,731,473 B）后重对一次，**两个口径都要写清**：
//   - 下载 67 + 63 + 11 = 141 MB —— 本文件 mb() 的 MiB 口径（四舍五入），界面与命令行
//     （Estimate / Explain / `--build-server=estimate`）报的就是这个数；
//   - 同一个量按十进制口径写是 67 + 66 + 11 = 144 MB（65,731,473 B ÷ 10^6 ≈ 65.7 → 66 MB），
//     交接文档与业主概数用的是这个口径。旧注释里那句"67 + 28 + 2 = 97 MB"正是把 go 的 MiB
//     口径与依赖缓存的十进制口径混着写的产物 —— 改数字时必须连同口径一起改，否则改了常量
//     仍然对不上账（"67 + 66 + 11 = 144"与玩家看到的 141 差的就是这 3 MB 的换算差）。
//   - 常驻 208 + 347 + 23 = 578 MB（逐项常量之和，报出来的数字才能被核对；业主那句 ≈425 MB
//     是旧缓存时代——当年依赖缓存按 217 MB、源码按 10 MB 算——的概数，已随下面这次实测作废）。
//     goDiskMB=208 的口径不变；gopathDiskMB 由 217 改成 **347**、sourceDiskMB 由 10 改成 **23**，
//     两项同出**同一次**实测：2026-10-05 本机一次**完整**的离线编译（分片自组装 →
//     `--build-server=ensure` → `--build-server=build`，分片语义见 internal/toolchain/shard.go）。
//     gopathDiskMB 量的是包内 GOPATH（`<包根>/tools/gopath`，即 toolpath.Gopath）整个目录，
//     实测 364,165,690 B / 8,253 个文件 = 347.3 MiB，其中 cache/download 69,264,013 B
//     （387 个文件，解压出来就有，与编译无关），Go 首次编译解出的模块目录 294,901,677 B。
//     口径为什么取"编译之后"而不是"解压之后"：编译解出的模块目录**不会**被清掉
//     （依赖缓存保留，下次离线编译要用），它才是玩家走完这一步之后留在盘上的常驻；
//     只算解压后的 69,264,013 B（66 MiB）会把玩家的磁盘预估少 281 MB —— 与"宁可高估"相反。
//     sourceDiskMB 量的是同一次实测里 ensure 之后 `server/work/dfo-lan` 的常驻，口径与
//     tools/go = 208.2 MiB ↔ goDiskMB = 208 一致（取 MiB 的整数部分）：实测 24,509,612 B
//     （23.4 MiB、1,833 个文件）→ 23。原来的 10 其实是**下载**量（当时那个包 11,061,610 B）
//     —— 把下载量当常驻量写在了这里。2026-10-05 顺带复核一遍：本仓 tools/tools-server-src.zip
//     解出来的同一棵树是 24,724,426 B / 1,878 个文件 = 23.6 MiB，同量级、同样取 23。
//     sourceDownloadBytes 也在这次一起对账：server-src 换包后，仓内 tools/manifest.json 的
//     size 与本地 tools/tools-server-src.zip 都是 11,185,853 B（10.7 MiB、1,878 个文件）——
//     旧的 2,323,773 B 是换包前的值，于是"下载"由 67 + 63 + 2 = 132 MB 改成 67 + 63 + 11 = 141 MB。
//   - 峰值 = 常驻 + 编译期的 GOCACHE 增量（实测编一次服务端在 0.5~1 GB 之间），取中值 768 MB。
const (
	goDownloadBytes     = 70638074
	goDiskMB            = 208
	gopathDownloadBytes = 65731473
	gopathDiskMB        = 347
	// sourceDownloadBytes 取自 tools/manifest.json 里 server-src 的 size 字段，
	// 与本地 tools/tools-server-src.zip 的字节数逐字节一致（11,185,853 B）。
	sourceDownloadBytes = 11185853
	sourceDiskMB        = 23
	// PeakExtraMB 是编译期构建缓存（GOCACHE）的峰值增量（业主概数"峰值再 +0.5~1 GB"的中值）。
	PeakExtraMB = 768
)

// GoExePath 返回**包内**便携 Go 工具链的 go.exe。
//
// 只看包内（tools/go），不看 PATH：编译环境必须随整合包走 —— 缓存落在包内才能被"用后即清"
// 收掉，也不会在玩家系统盘里偷偷攒下几 GB（见 serverbuild.buildEnv 的注释）。
func GoExePath(root string) string { return toolpath.GoExe(root) }

// GopathDir 返回包内 GOPATH 根（tools/gopath）。
func GopathDir(root string) string { return toolpath.Gopath(root) }

// ModCacheDir 返回模块缓存目录（tools/gopath/pkg/mod）。
//
// 与清单里 gopath-mod 包的 check 字段同值：**这个目录在不在**才是"依赖缓存备齐了"的判据
// （只看 tools/gopath 会被"空目录"骗过去 —— 目录可能是上次下载失败留下的半成品）。
func ModCacheDir(root string) string { return toolpath.In(root, "gopath", "pkg", "mod") }

// ModuleDir 返回服务端 Go 模块根目录（server/work/dfo-lan）。
func ModuleDir(root string) string { return serverbuild.ModuleDir(root) }

// ServerExePath 返回从源码编译产出的服务端程序路径（server/work/dfo-lan/bin/wireprobe-pvf.exe）。
//
// 与 PVF 直读默认档（configs/pvf-default.json 的 binary）同指一个文件：编译完就是可以直接跑的那份。
func ServerExePath(root string) string { return serverbuild.PVFDefaultPath(root) }

// CandidateExePath 返回 serverbuild 的候选版产物路径（bin/wireprobe-handoff-source.exe）。
//
// 它是既有开发者编译路径（server/AGENTS.md 的候选版约定）的落点：Build 先编出候选版，
// 再显式发布成 ServerExePath。这里导出它只为"编译前检查目标文件有没有被占用"。
func CandidateExePath(root string) string { return serverbuild.CandidatePath(root) }

// CLIExePath 返回从源码编译产出的会话编排 CLI 路径（server/work/dfo-lan/bin/dfolauncher.exe）。
//
// 与 internal/run.OrchestratorCandidates 的第一候选同值（那一条是"启动/停服到底跑哪个程序"的
// 唯一判据）：这里编出来的必须正好是启动链会去用的那一个，否则"编好了却没人用"。
func CLIExePath(root string) string {
	return filepath.Join(ModuleDir(root), "bin", "dfolauncher.exe")
}

// Inventory 逐件描述编译环境在盘上的情况。
//
// 为什么逐件而不是一个 bool：报错要能说清"缺的是 Go 工具链、还是依赖缓存、还是源码"，
// 三者要下载的字节数与解压后占用都不一样（下载 67 / 63 / 11 MB，解压后占 208 / 347 / 23 MB）。
type Inventory struct {
	GoExe         string // 包内 go.exe 的约定路径（无论在不在，都给出路径供报错引用）
	HaveGo        bool
	GopathDir     string // GOPATH 根
	HaveGopath    bool
	ModCache      string // tools/gopath/pkg/mod
	HaveModCache  bool
	ModuleDir     string // 服务端模块目录
	HaveModuleDir bool
	GoMod         string // server/work/dfo-lan/go.mod
	HaveGoMod     bool
}

// Probe 只看本机盘上的东西（**不发任何网络请求**）判断编译环境缺什么。
func Probe(root string) Inventory {
	if root == "" {
		return Inventory{}
	}
	iv := Inventory{
		GoExe:     GoExePath(root),
		GopathDir: GopathDir(root),
		ModCache:  ModCacheDir(root),
		ModuleDir: ModuleDir(root),
		GoMod:     filepath.Join(ModuleDir(root), "go.mod"),
	}
	iv.HaveGo = isFile(iv.GoExe)
	iv.HaveGopath = isDir(iv.GopathDir)
	iv.HaveModCache = isDir(iv.ModCache)
	iv.HaveModuleDir = isDir(iv.ModuleDir)
	iv.HaveGoMod = isFile(iv.GoMod)
	return iv
}

// Ready 报告"可以开始编译了"：Go 工具链、依赖缓存、源码（含 go.mod）三件都要在。
//
// 为什么源码要看到 go.mod 而不是只看目录：目录可能是"下载解压到一半"或玩家手工建的占位目录，
// 而 go.mod 是模块的根标识 —— 没有它，编译必然失败在第一步（"go.mod file not found"）。
func (iv Inventory) Ready() bool { return iv.HaveGo && iv.HaveModCache && iv.HaveGoMod }

// MissingText 列出还缺哪几件（报错、日志与界面共用同一套说法）。
func (iv Inventory) MissingText() string {
	var missing []string
	if !iv.HaveGo {
		missing = append(missing, "Go 工具链 "+iv.GoExe)
	}
	if !iv.HaveModCache {
		missing = append(missing, "服务端编译依赖缓存 "+iv.ModCache)
	}
	if !iv.HaveGoMod {
		if iv.HaveModuleDir {
			missing = append(missing, "服务端源码的 go.mod "+iv.GoMod)
		} else {
			missing = append(missing, "服务端源码目录 "+iv.ModuleDir)
		}
	}
	if len(missing) == 0 {
		return "无（编译环境齐备）"
	}
	return strings.Join(missing, "；")
}

// MissingPackages 返回"补齐这套编译环境"需要从清单取的包名（保持固定顺序，便于日志与测试比对）。
func (iv Inventory) MissingPackages() []string {
	var names []string
	if !iv.HaveGo {
		names = append(names, GoPackage)
	}
	if !iv.HaveModCache {
		names = append(names, GopathPackage)
	}
	if !iv.HaveGoMod {
		names = append(names, SourcePackage)
	}
	return names
}

// Detail 给出一句可读的全量描述（齐备时也说清"齐备在哪"，界面直接显示）。
func (iv Inventory) Detail() string {
	if iv.Ready() {
		return "编译环境已就绪：Go 工具链 " + iv.GoExe + "；依赖缓存 " + iv.ModCache +
			"；源码 " + iv.ModuleDir
	}
	return "编译环境还缺：" + iv.MissingText()
}

// State 报告编译环境是否可编译，并给出一句可直接展示的说明（ready 为假时说明缺什么）。
//
// 只做本地判断（stat），因此可以随时被界面/命令行调用而没有任何副作用。
func State(root string) (ready bool, detail string) {
	iv := Probe(root)
	return iv.Ready(), iv.Detail()
}

// Estimate 是按"当前缺什么"算出来的空间预估（单位 MB）：
//
//	needDownloadMB：这次要下载多少（只算缺的包）
//	diskMB        ：解压后**还要**多占多少常驻空间（只算缺的包）
//	peakMB        ：编译期的峰值占用 = diskMB + 构建缓存增量（PeakExtraMB）
//
// 三件都齐备时返回 0/0/768：不用下载、不占新空间，但编译仍会临时产生构建缓存。
func Estimate(root string) (needDownloadMB, diskMB, peakMB int64) {
	iv := Probe(root)
	if !iv.HaveGo {
		needDownloadMB += mb(goDownloadBytes)
		diskMB += goDiskMB
	}
	if !iv.HaveModCache {
		needDownloadMB += mb(gopathDownloadBytes)
		diskMB += gopathDiskMB
	}
	if !iv.HaveGoMod {
		needDownloadMB += mb(sourceDownloadBytes)
		diskMB += sourceDiskMB
	}
	peakMB = diskMB + PeakExtraMB
	return needDownloadMB, diskMB, peakMB
}

// Space 是 Estimate 的可读形式：数值 + 缺失清单 + 一句给玩家看的话。
//
// 单独做成结构体是为了让命令行（estimate 阶段）与界面（IPC action=estimate）显示**同一句话**，
// 不会出现"命令行说 141 MB、界面说别的"这种两处各算一遍的漂移。
type Space struct {
	Ready      bool   `json:"ready"`
	Missing    string `json:"missing"`
	DownloadMB int64  `json:"download_mb"`
	DiskMB     int64  `json:"disk_mb"`
	PeakMB     int64  `json:"peak_mb"`
	Text       string `json:"text"`
}

// Explain 组装给玩家看的空间预估（含"缺什么"与下一步）。
func Explain(root string) Space {
	iv := Probe(root)
	download, disk, peak := Estimate(root)
	sp := Space{
		Ready:      iv.Ready(),
		Missing:    iv.MissingText(),
		DownloadMB: download,
		DiskMB:     disk,
		PeakMB:     peak,
	}
	if sp.Ready {
		sp.Text = "编译环境已就绪，无需下载；编译期还需要约 " + itoa(PeakExtraMB) +
			" MB 的构建缓存空间（编译完成后自动清理）"
		return sp
	}
	sp.Text = "从源码编译需要先备齐编译环境：要下载约 " + itoa(download) + " MB（" +
		strings.Join(iv.MissingPackages(), "、") + "），解压后多占约 " + itoa(disk) +
		" MB（含依赖缓存首次编译解出的模块目录）；编译期峰值再需要约 " + itoa(PeakExtraMB) +
		" MB 的构建缓存空间（编译完成后自动清理）"
	return sp
}

// mb 把字节数换算成 MB（四舍五入到整数）—— 与发布清单里的 size 字段口径一致。
func mb(n int64) int64 { return (n + 1024*1024/2) / (1024 * 1024) }

// itoa 把 MB 数值写成十进制文本（提示文案用）。
func itoa(n int64) string { return strconv.FormatInt(n, 10) }

func isFile(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.Mode().IsRegular()
}

func isDir(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.IsDir()
}

func logf(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.Info(format, args...)
	}
}

func warnf(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.Warn(format, args...)
	}
}

func okf(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.OK(format, args...)
	}
}

func errf(log *logbus.Bus, format string, args ...any) {
	if log != nil {
		log.Error(format, args...)
	}
}
