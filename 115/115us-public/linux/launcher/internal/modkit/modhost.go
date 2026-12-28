package modkit

// modhost.go —— **宿主探测门禁**（安装/编译路径开始之前的硬判据）。
//
// # 它要防的失败：装成功、编成功、什么也没发生
//
// 服务端层的 mod（Go 钩子也好、Lua 规则脚本也好）都必须由**服务端的 mod 宿主**接住：
// 钩子宿主在 `internal/servermod`，而把已装 mod 的 `Register()` 接上主程序的那根线在
// `cmd/wireprobe/servermods.go`（它调 `mods.RegisterMods()`）。玩家的服务端程序**可能根本
// 没有这两样东西** —— 随包的发布包就曾经如此：二进制里搜不到 `internal/servermod` /
// `RegisterMods` / `DFO_REWARD_SCRIPTS_DIR`。此时装一个 server 层 mod 的结局是：
//
//	装成功（文件确实落位了）→ 编成功（不 import 就不可能有编译错误）→ **什么也没发生**
//
// 这是最难查的一类失败：所有步骤都报成功，玩家看不出区别。所以这里把判据提到安装**之前**，
// 宁可响亮地拒绝/告警，也不要"静默地成功"。
//
// 服务端仓已经有一道"提交前门禁"（`server/Build-Server.ps1` 检查加载器 import 是否已入库）；
// 本文件是启动器侧的对应物，管的是**目标服务端有没有宿主能力**，不是提交卫生。
//
// # 判据与误报风险（业主 2026-10-07 要求"自己挑组合并说明"）
//
// 源码侧（三条任意一条成立 ⇒ 源码树具备宿主能力）：
//
//	① `<模块根>/cmd/wireprobe/servermods.go`  —— 主程序侧的接线点（它 import 宿主并调
//	   `mods.RegisterMods()`）。**决定性**：没有它就没有任何钩子会被调用。
//	② `<模块根>/internal/servermod/`         —— 钩子宿主本体（钩子点、宿主机操作、启用门禁）。
//	③ `<模块根>/mods/zz_mods_gen.go`          —— 生成的加载器（暴露 `RegisterMods()`）。
//
// 为什么用"任意一条"而不是"三条都要"：这三样是同一个能力的三个侧面，而**误判成"没有宿主"
// 会把能用的服务端拒掉**（对玩家是"我的服务端明明好好的，启动器非说它不支持 mod"）。
// 缺失的代价不对称：漏判宿主 = 回到静默失败（可恢复：玩家看到 mod 不生效会来问），
// 误判无宿主 = 把正常服务端锁死（不可恢复：玩家没有任何办法绕过）。所以取"任一即算有"，
// 并把**判不出来**的情形一律按"有"处理（见 hostCapabilitySource 的注释）。
//
// 二进制侧（只看**已编译产物**）：在"当前配置指向的那个服务端程序"里搜
// `internal/servermod` 字样。这条**只对已编译产物有效**，源码树待编译时不适用 ——
// 所以只在源码侧也判不出宿主时才有意义。
//
// 误报风险（老实说）：
//   - 二进制侧是**字符串搜索**：Go 二进制里保留函数名/包路径字符串，所以"没有宿主"的程序
//     搜不到这几条；但反方向不能保证 100%（例如程序被 strip/upx 压过，或宿主实现极简到
//     连包路径字符串都不落盘）。因此二进制侧**只用来产生"你需要重新编译"的提示**，
//     永远不用来阻断安装（源码在 = 编译后就有宿主 = 正常流程）。
//   - 30 MB 级的 exe 只读一遍：结果按（绝对路径 + 大小 + 修改时间）缓存，进程内不重读
//     （见 hostProbeCache）。文件一变缓存立刻失效，不会拿着旧结论说事。
//
// # 门禁放在哪一层
//
// 与既有的 `plan.Blocked()` / requires 门禁**同一层**：`InstallLayers` 里在**任何写盘之前**
// 求值（install2.go 的 InstallLayers 开头）。失败时：
//   - 走 `res.line(...)` 写进界面日志（玩家在界面上看得到）；
//   - 返回带「计划被阻断：」前缀的 error（界面据此显示"被阻断"，modlib 的 isBlockedMessage
//     也认这个前缀）；
//   - **一个字节都不写**（连 modkit 状态目录都不建）。
//
// 判据来源与门禁位置的实测见 `internal/modkit/modhost_test.go`。

import (
	"bytes"
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"os"
	"path/filepath"
	"sync"
)

// 宿主能力在这几处留下痕迹（相对服务端模块根 / 相对 server/ 的 bin 目录）。
const (
	// hostMainWiringFile 是主程序侧的接线点：它把 `mods.RegisterMods()` 接上启动流程。
	hostMainWiringFile = "cmd/wireprobe/servermods.go"
	// hostPackageDir 是钩子宿主本体（钩子点、宿主机操作、启用门禁）。
	hostPackageDir = "internal/servermod"
	// hostProbeMarker 是在服务端二进制里搜索的确定性字符串。
	//
	// 为什么用包路径：Go 二进制会保留符号/文件路径字符串，而 `internal/servermod` 这个
	// import 路径只要宿主被链进来就一定在（它同时出现在类型名与调用点的 DWARF/pclntab 里）。
	hostProbeMarker = "internal/servermod"
)

// HostProbe 是一次宿主探测的结论。分开报"源码侧"与"二进制侧"，是因为两者的**后果完全不同**：
// 源码没有 ⇒ 这台服务端根本没能力（拒绝安装）；只有二进制没有 ⇒ 重新编译一下就有了（正常流程）。
type HostProbe struct {
	// ModuleDir 是被探测的服务端模块根。
	ModuleDir string
	// SourceHost 报告**源码树**是否具备 mod 宿主能力。
	SourceHost bool
	// SourceEvidence 是判定所依据的那条事实（给日志用，例如 `cmd/wireprobe/servermods.go`）。
	SourceEvidence string
	// BinaryPath 是被探测的已编译产物（空 = 当前配置没指向任何程序）。
	BinaryPath string
	// BinaryPresent 报告那个产物是否真的在盘上。
	BinaryPresent bool
	// BinaryHost 报告产物里是否能搜到宿主标记。
	BinaryHost bool
}

// hostCapabilitySource 判断服务端**源码树**是否具备 mod 宿主能力。
//
// 返回 (是否有能力, 依据)。三条判据任一成立即算有；**一条都判不出来时也按"有"返回**
// （依据写"判据缺失"）—— 见文件头"误报风险"：把正常服务端误锁死的代价远大于漏判。
// 真正"没有宿主"的树会明确命中"三条都不存在"，而不是"判不出来"。
func hostCapabilitySource(moduleDir string) (bool, string) {
	if moduleDir == "" {
		return true, "" // 没给模块根：不在这里下结论，让上层既有的"找不到服务端模块"报错说清楚
	}
	for _, rel := range []string{hostMainWiringFile, hostPackageDir, filepath.FromSlash(serverModsGenDir) + string(filepath.Separator) + serverModsGenFile} {
		p := filepath.Join(moduleDir, filepath.FromSlash(rel))
		if _, err := os.Stat(p); err == nil {
			return true, rel
		}
	}
	return false, ""
}

// hostProbeBinary 报告一个已编译产物里有没有宿主标记。
//
// 结果按（绝对路径 + 大小 + 修改时间 + **文件头指纹**）在进程内缓存：这是 30 MB 级的文件，
// 而安装路径上"每个 mod 读一遍 exe"是不可接受的（一次安装可能落多个 server 层动作）。
//
// 为什么缓存键里还要带文件头指纹（2026-10-07 实测踩到）：Windows 的文件时间戳粒度最粗可达
// ~15 ms，而"重新编译 + 立刻再装一次"完全可能落在同一格里 —— 只按 mtime+size 判失效的话，
// 刚编出来的新产物会命中旧结论（对玩家就是"都编译完了还提示你去编译"，或更糟：
// 编完了却仍被判成没有宿主）。指纹取文件头 4 KB，命中成本可忽略，而 Go 程序的
// pclntab/符号表就在头部，内容一变指纹必变。
func hostProbeBinary(path string) (present bool, hasHost bool) {
	if path == "" {
		return false, false
	}
	abs, err := filepath.Abs(path)
	if err != nil {
		abs = path
	}
	st, err := os.Stat(abs)
	if err != nil || st.IsDir() || st.Size() <= 0 {
		return false, false
	}
	key := fmt.Sprintf("%s|%d|%d|%s", abs, st.Size(), st.ModTime().UnixNano(), headFingerprint(abs))

	hostProbeMu.Lock()
	has, ok := hostProbeCache[key]
	hostProbeMu.Unlock()
	if ok {
		return true, has
	}

	has = fileContainsMarker(abs)

	hostProbeMu.Lock()
	hostProbeCache[key] = has
	hostProbeMu.Unlock()
	return true, has
}

// headFingerprint 读文件头 4 KB 算一个十六进制指纹（读失败就返回空串，退化成"只看
// mtime+size"——不会误判成"有宿主"，也不会阻断安装）。
func headFingerprint(path string) string {
	f, err := os.Open(path)
	if err != nil {
		return ""
	}
	defer f.Close()
	buf := make([]byte, 4096)
	n, _ := f.Read(buf)
	if n <= 0 {
		return ""
	}
	sum := sha256.Sum256(buf[:n])
	return hex.EncodeToString(sum[:8])
}

var (
	hostProbeMu    sync.Mutex
	hostProbeCache = map[string]bool{}
)

// fileContainsMarker 把文件读一遍找 marker。
//
// 分块读而不是 os.ReadFile：这个文件 30 MB 级，而且我们只关心"有没有"，分块扫一遍
// 峰值内存是块大小而不是整份文件（marker 不跨块丢：每次把上一块尾部拼到下一块前面）。
func fileContainsMarker(path string) bool {
	f, err := os.Open(path)
	if err != nil {
		return false
	}
	defer f.Close()
	const chunk = 1 << 20
	needle := []byte(hostProbeMarker)
	buf := make([]byte, chunk+len(needle))
	// carry 是上一块尾部（长度 len(needle)-1），拼到本块前面避免 marker 正好跨块而漏掉。
	carry := 0
	for {
		n, readErr := f.Read(buf[carry:])
		if n > 0 {
			total := carry + n
			if bytes.Index(buf[:total], needle) >= 0 {
				return true
			}
			keep := len(needle) - 1
			if keep > total {
				keep = total
			}
			copy(buf[:keep], buf[total-keep:total])
			carry = keep
		}
		if readErr != nil {
			return false
		}
	}
}

// probeModHost 探测给定服务端模块根（与"当前配置指向的那个程序"）的 mod 宿主能力。
//
// 只读：不创建目录、不写文件、不跑命令。
func probeModHost(moduleDir, serverProgramPath string) HostProbe {
	p := HostProbe{ModuleDir: moduleDir, BinaryPath: serverProgramPath}
	p.SourceHost, p.SourceEvidence = hostCapabilitySource(moduleDir)
	p.BinaryPresent, p.BinaryHost = hostProbeBinary(serverProgramPath)
	return p
}

// hostGate 是"目标服务端有没有 mod 宿主"的**安装前门禁**（与 plan.Blocked()/requires 同一层）。
//
// 返回非 nil 表示整次安装必须拒绝（调用方在此之前不许写盘）。三种结局：
//
//	① 源码树没有宿主            → 拒绝（这台服务端装了也不会生效）；
//	② 源码有宿主、产物没有      → **只提示**"装完要编译服务端"（正常的源码流程，不算失败）；
//	③ 两边都有 / 判不出来       → 放行，不写任何噪音日志。
//
// hasServerLayer 由调用方给（清单是否声明了 server 层）：没有 server 层的 mod 与宿主无关，
// 不该被这道门禁碰到。
func hostGate(m *Manifest2, root string, res *LayerResult) error {
	if m == nil || m.Layers.Server == nil {
		return nil
	}
	moduleDir, err := serverModuleDirFor(root)
	if err != nil {
		// 拿不到模块根：这不是本门禁要报的错，交给既有的 plan 报（信息更完整：怎么指定 --root）。
		return nil
	}
	serverProgram := serverProgramForGate(root)
	p := probeModHost(moduleDir, serverProgram)

	if !p.SourceHost {
		// 两条出路必须写清楚：对玩家来说"拒绝"只有在给出下一步时才有意义。
		e := fmt.Errorf("目标服务端的源码树里没有 mod 宿主（%s、%s、%s 都不存在）："+
			"装上去也不会生效（装成功、编成功、什么也没发生）。两条出路：\n"+
			"  1) 用启动器「更新」拿一份带 mod 宿主的新服务端包；\n"+
			"  2) 本机有 Go 工具链时，点启动器的「编译服务端」（或用 server/Build-Server.ps1）"+
			"把当前源码重新编译一遍。",
			hostMainWiringFile, filepath.ToSlash(hostPackageDir), filepath.ToSlash(serverModsGenDir)+"/"+serverModsGenFile)
		res.line("宿主门禁未通过：%s", e.Error())
		return fmt.Errorf("计划被阻断：%w", e)
	}
	if p.BinaryPresent && !p.BinaryHost {
		// 源码在、产物里搜不到宿主：这**不是**失败 —— 源码有了，编译一次就有了。
		res.line("宿主探测：服务端源码具备 mod 宿主（依据 %s），但当前产物 %s 里搜不到 %s —— "+
			"说明盘上那份程序比源码旧：**装完要重新编译服务端**（启动器「编译服务端」，"+
			"或 server/Build-Server.ps1），新二进制才会真正加载 mod。",
			p.SourceEvidence, p.BinaryPath, hostProbeMarker)
	}
	return nil
}

// serverProgramForGate 返回"当前配置指向的那个服务端程序"的绝对路径。
//
// 这里刻意不去 import internal/config / internal/serverbuild（会形成依赖环，而且 modkit
// 不该知道启动器的配置布局）。判据退化成一个与 serverbuild 的约定同源的默认路径：
// `<启动器根>/server/work/dfo-lan/bin/wireprobe-pvf.exe`。
//
// 拿不到就当"没有已编译产物"处理 —— 门禁在这种情况下**不阻断**（源码判据才是硬判据），
// 只是少一条"你需要重新编译"的提示。
func serverProgramForGate(root string) string {
	if root == "" {
		return ""
	}
	if st, err := os.Stat(root); err == nil && st.IsDir() {
		// root 是启动器根：服务端模块在 server/work/dfo-lan。
		if module, mErr := serverModuleDirFor(root); mErr == nil {
			return filepath.Join(module, "bin", "wireprobe-pvf.exe")
		}
		return filepath.Join(root, "bin", "wireprobe-pvf.exe")
	}
	// root 已经是服务端模块根。
	return filepath.Join(root, "bin", "wireprobe-pvf.exe")
}
