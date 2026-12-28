// 配置兼容性自检：探测服务端 exe 实际支持的参数，
// 找出会让启动脚本传参失败的 configs 文件，并支持一键移出（可逆）。
//
// 背景：channel_probe.py 会按"文件存在性"给服务端追加参数
// （如 items.index.json → -item-index）。若整合包里的 exe 版本较旧、
// 不认识这些参数，服务端会直接退出（flag provided but not defined）。
package check

import (
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"

	"dfolauncher/internal/config"
	"dfolauncher/internal/proc"
	"dfolauncher/internal/pvfprep"
)

// compatRule 描述"某文件存在 → 脚本会追加的参数"。
type compatRule struct {
	File  string   // 相对 configs/ 的文件名
	Flags []string // 该文件存在时脚本追加的参数（任一不被支持即为不兼容）
}

// compatRules 是 channel_probe.py 里"按 configs 文件存在性追加参数"的镜像表。
//
// 维护要求：上游 channel_probe.py 新增一处"文件存在就追加 -xxx"时，必须同步加到这里，
// 否则体检会显示"与服务端匹配"（假阴性），玩家点「开始游戏」才炸在 flag 上 ——
// 2026-09-20 的 -booster-catalog 就是这样漏掉的（规则表缺条目 → 体检放行 →
// 旧 exe 遇到未定义参数直接退出）。
var compatRules = []compatRule{
	{"items.index.json", []string{"item-index"}},
	{"booster-catalog.json", []string{"booster-catalog"}},
	{"shop-vault-release.json", []string{"shop-purchase-pilot", "shop-release"}},
	{"shop-purchase-pilot.json", []string{"shop-purchase-pilot"}},
}

// ParseExeFlags 从 `exe -h` 的 usage 输出中解析支持的参数名集合。
// Go flag 的 usage 形如：`  -name string\n    \tdescription` 或 `  -name\n    \tdescription`。
func ParseExeFlags(usage string) map[string]bool {
	flags := map[string]bool{}
	for _, line := range strings.Split(usage, "\n") {
		trimmed := strings.TrimSpace(line)
		if !strings.HasPrefix(trimmed, "-") {
			continue
		}
		fields := strings.Fields(trimmed)
		if len(fields) == 0 {
			continue
		}
		name := strings.TrimPrefix(fields[0], "-")
		if i := strings.IndexAny(name, "= "); i > 0 {
			name = name[:i]
		}
		if name != "" {
			flags[name] = true
		}
	}
	return flags
}

type exeFlagEntry struct {
	modTime time.Time
	flags   map[string]bool
}

var (
	exeFlagCacheMu sync.Mutex
	exeFlagCache   = map[string]exeFlagEntry{}
)

// ProbeExeFlags 探测服务端 exe 支持的参数（按文件修改时间缓存）。
// 探测方式：运行 `exe -h` 并解析 usage（Go flag 会打印到 stderr 并以非零码退出）。
func ProbeExeFlags(exePath string) map[string]bool {
	st, err := os.Stat(exePath)
	if err != nil || !st.Mode().IsRegular() {
		return nil
	}
	exeFlagCacheMu.Lock()
	if e, ok := exeFlagCache[exePath]; ok && e.modTime.Equal(st.ModTime()) {
		exeFlagCacheMu.Unlock()
		return e.flags
	}
	exeFlagCacheMu.Unlock()

	cmd := proc.Command(exePath, "-h")
	out, _ := cmd.CombinedOutput()
	flags := ParseExeFlags(string(out))

	exeFlagCacheMu.Lock()
	exeFlagCache[exePath] = exeFlagEntry{modTime: st.ModTime(), flags: flags}
	exeFlagCacheMu.Unlock()
	return flags
}

// configsDir 返回服务端 configs 目录。
func configsDir(root string) string {
	return filepath.Join(root, "server", "work", "dfo-lan", "configs")
}

// InnerPVFPath 返回内层 PVF（`Script.inner.pvf`）的落地路径。
//
// ⚠️ 它是**本地构建产物**，不是随包依赖：`.gitignore:89` 忽略整个 `server/work/client-build/`，
// `.gitignore:82` 另忽略所有 `*.pvf`。由 pvfprep 包在需要时从客户端三件套
// （DFO.exe + sk.dat + Script.pvf）解出。启动器**不得假设**它一定存在 —— 缺了要么触发
// 生成，要么如实报缺失，不能当"已就绪"。
//
// 本模式的核心是**服务端与客户端共用同一套 PVF**：客户端跑 `client/Script.pvf`，
// 服务端读的是同一份内容解出来的内层归档。
//
// 路径来源统一走 pvfprep，避免两处各写一份。
func InnerPVFPath(root string) string {
	return pvfprep.InnerPVFPath(root)
}

// ClientPVFPath 返回**客户端**的 Script.pvf 路径（本模式真正的数据源）。
//
// 服务端与客户端共用它：客户端靠它加载资源，服务端直读模式也从同一份内容取数据。
// 客户端目录来自 launcher.local.json 的 client_dir（见 config.ClientDir），未配置时
// 回退到默认布局 <root>/client。
func ClientPVFPath(root string) string {
	dir := config.ClientDir(root)
	if dir == "" {
		dir = filepath.Join(root, "client")
	}
	return filepath.Join(dir, "Script.pvf")
}

// UsesPVFDirect 报告当前配置的服务端程序是否走 PVF 直读（据程序名判断）。
//
// 判据故意保持宽松：2026-10-01 起默认程序叫 `wireprobe-pvf.exe`，历史候选版
// `wireprobe-handoff-source.exe` 在默认 profile 下同样走 PVF 直读（launch_local.py 的
// `--source-build` 只是换程序、不换数据源）。两者都从客户端那份 PVF 取数据；
// 只有纯 JSON 模式的 39 版归档程序不需要。
func UsesPVFDirect(binRel string) bool {
	base := strings.ToLower(filepath.Base(filepath.FromSlash(binRel)))
	if strings.Contains(base, "pvf") {
		return true
	}
	return strings.Contains(base, "handoff-source")
}

// innerPVFItem 生成「共享 PVF 数据源」体检项。
//
// 关键语义（2026-10-01 业主澄清）：本模式的**核心是服务端与客户端共用一套 PVF** ——
// 服务端不再读导出的 JSON，而是直读客户端同源的脚本数据。所以体检分两层看：
//
//	第 1 层 —— 客户端三件套（DFO.exe + sk.dat + Script.pvf）是否齐全。
//	          这是**硬边界**：缺任一件都无法解出内层归档，属玩家必须自备的客户端文件。
//	          缺失报 **warn**（不是服务端依赖，附"去配客户端目录"指引）。
//	第 2 层 —— 内层归档（client-build/Script.inner.pvf）是否就位且与客户端一致。
//	          它是**本地构建产物**，由 pvfprep 生成；未就位也报 **warn**（可由更新检查点
//	          或"生成"动作补齐），不当 error —— 否则玩家一上来就是红灯，而他其实什么都没做错。
//
// ⚠️ 本项**不在体检里做生成**：`check.Run` 也被"启动前快速守卫"调用（约 30ms 预算，
// 有 error 就拒绝启动），而解一次内层 PVF 要读 760 MB。生成动作放在更新检查点
// （internal/update 收尾）与显式用户操作里，体检只做**只读诊断**。
//
// deep=true（--deep 显式开启）时才做三件套的全量 SHA256 比对；默认只比 (size,mtime_ns)。
//
// 非 PVF 直读（JSON 模式）时返回中性项，不报错。
func innerPVFItem(root, binRel string, deep bool) Item {
	const id, name = "server.pvf", "共享 PVF 数据源"
	if !UsesPVFDirect(binRel) {
		return Item{id, name, LevelInfo, "不适用（当前为 JSON 模式）", ""}
	}

	clientDir := config.ClientDir(root)
	if clientDir == "" {
		clientDir = filepath.Join(root, "client")
	}
	in := pvfprep.ClientInputsFor(clientDir)
	if missing := in.Missing(); len(missing) > 0 {
		return Item{
			id, name, LevelWarn, "客户端缺少 " + strings.Join(missing, "、"),
			"当前服务端走 PVF 直读（2026-10-01 起为默认启动模式）：服务端与客户端**共用同一套**\n" +
				"PVF，服务端从客户端这份内容解出内层归档后直读，不再读导出的 JSON。\n\n" +
				"解包需要客户端三件套齐全（DFO.exe + sk.dat + Script.pvf），当前缺少：" +
				strings.Join(missing, "、") + "\n" +
				"客户端目录：" + clientDir + "\n\n" +
				"说明：这些都是**客户端**文件，不是服务端自带依赖。若路径不对，请在首页点\n" +
				"「选择 DFO.exe…」指向正确的客户端目录（含 DFO.exe / sk.dat / Script.pvf）。",
		}
	}

	// 第 2 层：内层归档就位性（只读，不生成）。
	innerPath := InnerPVFPath(root)
	st, err := probeInnerPVF(root, clientDir, deep)
	switch st {
	case pvfReady:
		return Item{id, name, LevelOK, "已就绪（内层归档与客户端一致）", relTo(root, innerPath)}
	case pvfStale:
		return Item{
			id, name, LevelWarn, "待重建（客户端已变化）",
			err.Error() + "\n\n" +
				"说明：内层归档由客户端三件套（DFO.exe + sk.dat + Script.pvf）解出，任一件变化\n" +
				"都必须重新生成，否则服务端会读到过期数据。\n" +
				"重建入口：运行一次「检查更新」，或在下方的服务端区域点「生成内层 PVF」。\n" +
				"（本项不做自动生成：体检也在启动前快速守卫里跑，预算只有几十毫秒，\n" +
				"而解一次内层 PVF 要读约 760 MB。）",
		}
	default: // pvfMissing
		return Item{
			id, name, LevelWarn, "内层 PVF 尚未生成",
			"内层归档未就位：" + innerPath + "\n\n" +
				"这是**本地构建产物**（不会随包发布），需从客户端三件套解出。\n" +
				"生成入口：运行一次「检查更新」，或在下方的服务端区域点「生成内层 PVF」。",
		}
	}
}

// innerPVFState 是内层归档的三种诊断状态。
type innerPVFState int

const (
	pvfReady   innerPVFState = iota // 就位且与客户端一致
	pvfStale                        // 就位但与客户端不符（需重建）
	pvfMissing                      // 未就位
)

// probeInnerPVF 只读诊断内层归档；不生成、不写盘。
//
// 快路径比对 (size,mtime_ns) 三元组，deep=true 时才做全量 SHA256。
// 返回的 error 仅在 stale 时携带"哪里不一致"的说明。
func probeInnerPVF(root, clientDir string, deep bool) (innerPVFState, error) {
	innerPath := pvfprep.InnerPVFPath(root)
	if !isFile(innerPath) {
		return pvfMissing, nil
	}
	mf, err := pvfprep.LoadManifest(pvfprep.ManifestPath(root))
	if err != nil {
		return pvfStale, fmt.Errorf("内层 PVF 存在但缺少可信清单（%v），无法证明它对应当前客户端", err)
	}
	if mf.Format != pvfprep.ManifestFormat {
		return pvfStale, fmt.Errorf("内层 PVF 清单格式不符（%q），需重建", mf.Format)
	}
	st, err := pvfprep.StatFile(innerPath)
	if err != nil || (mf.Inner.Size > 0 && st.Size != mf.Inner.Size) {
		return pvfStale, fmt.Errorf("内层 PVF 大小与清单不符（盘上 %d / 清单 %d）", st.Size, mf.Inner.Size)
	}
	if deep {
		if exe, e := pvfprep.HashFile(filepath.Join(clientDir, "DFO.exe")); e == nil && exe != mf.ClientExe.SHA256 {
			return pvfStale, fmt.Errorf("客户端 DFO.exe 已变化（SHA256 不符）")
		}
		if sk, e := pvfprep.HashFile(filepath.Join(clientDir, "sk.dat")); e == nil && sk != mf.SkDat.SHA256 {
			return pvfStale, fmt.Errorf("客户端 sk.dat 已变化（SHA256 不符）")
		}
		if sc, e := pvfprep.HashFile(filepath.Join(clientDir, "Script.pvf")); e == nil && sc != mf.Outer.SHA256 {
			return pvfStale, fmt.Errorf("客户端 Script.pvf 已变化（SHA256 不符）")
		}
		return pvfReady, nil
	}
	// 非 deep：只能靠三元组（清单里的 cache）。
	if len(mf.Cache) != len(pvfprep.ClientInputs) {
		return pvfStale, fmt.Errorf("内层 PVF 清单缺少客户端指纹，无法判定是否最新")
	}
	for _, cached := range mf.Cache {
		p := filepath.Join(clientDir, cached.Name)
		fi, e := os.Stat(p)
		if e != nil {
			return pvfStale, fmt.Errorf("客户端 %s 无法读取：%v", cached.Name, e)
		}
		if fi.Size() != cached.Size || fi.ModTime().UnixNano() != cached.MtimeNS {
			return pvfStale, fmt.Errorf("客户端 %s 已变化（大小或修改时间与清单不符）", cached.Name)
		}
	}
	return pvfReady, nil
}

// DisabledConfigsDir 返回不兼容配置的暂存目录（被 .gitignore 覆盖）。
func DisabledConfigsDir(root string) string {
	return filepath.Join(root, "server", "work", "dfo-lan", "runtime", "disabled-configs")
}

// incompatibleConfigs 返回当前 configs 中与 exe 不兼容的文件及其缺失参数。
func incompatibleConfigs(root, exePath string) []string {
	return findIncompatible(root, ProbeExeFlags(exePath))
}

// findIncompatible 依据"已知被支持的参数集合"检查 configs 目录（便于测试与复用）。
func findIncompatible(root string, supported map[string]bool) []string {
	if len(supported) == 0 {
		return nil
	}
	dir := configsDir(root)
	var out []string
	for _, rule := range compatRules {
		if !isFile(filepath.Join(dir, rule.File)) {
			continue
		}
		var missing []string
		for _, f := range rule.Flags {
			if !supported[f] {
				missing = append(missing, "-"+f)
			}
		}
		if len(missing) > 0 {
			out = append(out, fmt.Sprintf("%s（需要 %s）", rule.File, strings.Join(missing, "、")))
		}
	}
	return out
}

// compatCheckItem 生成"配置兼容性"体检项。
func compatCheckItem(root, exePath string) Item {
	if exePath == "" || !isFile(exePath) {
		return Item{"compat.configs", "配置兼容性", LevelInfo, "跳过（服务端程序未知）", ""}
	}
	flags := ProbeExeFlags(exePath)
	if len(flags) == 0 {
		return Item{"compat.configs", "配置兼容性", LevelInfo, "跳过（无法探测服务端参数）", ""}
	}
	conflicts := incompatibleConfigs(root, exePath)
	if len(conflicts) == 0 {
		return Item{"compat.configs", "配置兼容性", LevelOK, "与服务端匹配", ""}
	}
	return Item{
		"compat.configs", "配置兼容性", LevelError,
		fmt.Sprintf("%d 个配置与当前服务端不匹配", len(conflicts)),
		"以下文件会让启动脚本向服务端传它不认识的参数（服务端会直接退出）：\n  " +
			strings.Join(conflicts, "\n  ") +
			"\n\n处理方式三选一：\n" +
			"  ① 点「更新」页的「强制编译服务端」（或「服务端程序更新」一行的同名按钮）——它**永远**\n" +
			"     按源码把本地服务端编成 exe（业主 2026-10-06 口径）：编译环境优先用整合包内随包的包文件\n" +
			"     （零下载），真缺的才按发布清单取回；编不出来会明确报错，盘上原程序不受影响；\n" +
			"  ② 点本行的「自动处理」——把它们移入 runtime\\disabled-configs（可逆，但对应功能暂缺）；\n" +
			"  ③ 向服务端团队索取支持这些参数的新版程序（拿到后把移走的配置放回即可）。",
	}
}

// IncompatibleConfigs 返回当前 configs/ 里与**已配置的服务端程序**不兼容的文件说明
// （空表示匹配）。启动器据此决定"要不要先取回匹配的预编译程序再启动"。
func IncompatibleConfigs(root string) []string {
	lc, _ := loadLauncherConfig(root)
	binRel := lc.ServerBinary
	if binRel == "" {
		binRel = config.DefaultServerBinary
	}
	return incompatibleConfigs(root, resolveServerPath(root, binRel))
}

// buildCheckItem 生成"服务端程序更新"体检项：当前程序与配置不匹配时，下一步该去哪里把程序弄匹配。
//
// 它和「配置兼容性」是一对：兼容性行说"哪里不匹配"，本行给出"能不能自己修好"。
//
// 2026-10-05 业主口径（"编译服务端"＝编译本地服务端为 exe）；2026-10-06 修订：那个按钮（界面上的
// 「强制编译服务端」）**永远**按源码编译，不再"不能编就取预编译程序"——它不做自我评估，编译环境
// 优先用整合包内随包的包文件（零下载），真缺的才按发布清单取回（含 Go 工具链）。
// 而更新/切换/回退这几条**自动**路径仍然是"本机已备齐编译环境就按源码编，否则按发布清单取回预编译
// 程序"（判据与两条路的处置在 cmd/launcher/syncbuild.go 的 ensureServerProgram）。
func buildCheckItem(root, exePath string) Item {
	goExe := config.GoExe(root)
	conflicts := incompatibleConfigs(root, exePath)
	stale, newest := staleProducts(root, exePath)
	const noGo = "未找到 Go 工具链（tools/go/bin/go.exe 或 PATH 中的 go）。"
	switch {
	case len(conflicts) == 0 && len(stale) > 0:
		// 配置对得上，但程序本身可能已经落后于源码：更新（或切版本）换的是源码，
		// 盘上 bin/ 里还是上一次编译的产物。这种"源码新、程序旧"最坑 ——
		// 程序不认识新源码要求的东西时，报出来的是一句玩家看不懂的错。实测（2026-10-06）：
		// 服务端源码加了 transform / boostup 两个 PVF 域，旧 dfolauncher.exe 直接回
		// "Invalid PVF candidate domains" 然后 exit status 1，看着完全不像"该重新编译了"。
		return Item{"server.build", "服务端编译", LevelWarn, "源码比程序新",
			"服务端源码已经更新过，但盘上的程序还是旧的：" + strings.Join(stale, "、") + "。\n" +
				"点「重新编译服务端」把新源码编进去就行；不处理的话，启动时可能报出一句\n" +
				"看不懂的错（例如程序不认识新源码里的配置项）。\n" +
				"最新改动的源码：" + relTo(root, newest)}
	case len(conflicts) == 0:
		return Item{"server.build", "服务端程序更新", LevelOK, "与当前配置匹配", ""}
	case goExe == "":
		// 强制编译要用 Go：本机没有时它会按发布清单取回编译环境包（Go 工具链 67 MB + 依赖缓存等），
		// 所以这里仍是 info（界面不为它多长一个按钮）：只说清"去哪里点、会发生什么"。
		return Item{
			"server.build", "服务端程序更新", LevelInfo, "需要取回新版程序（本机没有 Go，会先按清单取回编译环境）",
			noGo + "「强制编译服务端」会先按发布清单取回编译环境包（Go 工具链 + 依赖缓存 + 服务端源码），\n" +
				"再按源码编出本地 exe —— 首次会下载、耗时较长；也可以走「配置兼容性」行的「自动处理」\n" +
				"（把不匹配的配置移出，对应功能暂缺），或从发布仓库的 server-bin 预编译包手动取一份程序。",
		}
	default:
		return Item{
			"server.build", "服务端程序更新", LevelWarn, "需要重新编译本地服务端程序",
			"当前服务端程序不认识启动脚本要下发的参数。点「强制编译服务端」会**永远**按源码把本地服务端\n" +
				"编成 exe（编译环境优先用整合包内随包的包文件，零下载；真缺的才按发布清单取回），\n" +
				"并立即把 server_binary 切过去；编不出来会明确报错，盘上原程序不受影响。\n" +
				"若仍然不匹配，请用「配置兼容性」行的「自动处理」（把不匹配的配置移出，对应功能暂缺）。",
		}
	}
}

// staleProducts 报告"比源码旧"的服务端产物（相对路径），并给出最新的那个源码文件。
//
// 判据只看时间戳：更新（或切版本）会重写源码文件的 mtime，而编译产物是本地生成的、
// 时间戳停在编译那一刻 —— 所以"产物早于源码"就等价于"源码改了还没重新编译"。
// 产物不存在时**不报**（那是 server.binary / server.orchestrator 那两行的职责，各自有修法），
// 这一项只说"旧了、该重编"。
func staleProducts(root, exePath string) ([]string, string) {
	newest, newestFile := newestSourceTime(root)
	if newest.IsZero() {
		return nil, ""
	}
	var stale []string
	for _, p := range []string{
		exePath,
		filepath.Join(root, "server", "work", "dfo-lan", "bin", "dfolauncher.exe"),
	} {
		if p == "" {
			continue
		}
		info, err := os.Stat(p)
		if err != nil || info.IsDir() {
			continue
		}
		if info.ModTime().Before(newest) {
			stale = append(stale, relTo(root, p))
		}
	}
	return stale, newestFile
}

// newestSourceTime 返回服务端源码树里最新的 .go 文件（时间 + 绝对路径）。
//
// 只看 server/work/dfo-lan 下的 .go；排除 runtime/（运行产物，里面还躺着 update-backup
// 的整棵旧副本）、vendor/ 与隐藏目录，以及 _test.go（不参与程序构建，改它不必重编）。
func newestSourceTime(root string) (time.Time, string) {
	srcRoot := filepath.Join(root, "server", "work", "dfo-lan")
	var newest time.Time
	var newestPath string
	_ = filepath.WalkDir(srcRoot, func(path string, d os.DirEntry, err error) error {
		if err != nil {
			return nil
		}
		name := d.Name()
		if d.IsDir() {
			if path != srcRoot && (name == "runtime" || name == "vendor" || strings.HasPrefix(name, ".")) {
				return filepath.SkipDir
			}
			return nil
		}
		if !strings.HasSuffix(name, ".go") || strings.HasSuffix(name, "_test.go") {
			return nil
		}
		info, err := d.Info()
		if err != nil {
			return nil
		}
		if info.ModTime().After(newest) {
			newest, newestPath = info.ModTime(), path
		}
		return nil
	})
	return newest, newestPath
}

// MoveIncompatibleConfigs 把不兼容的配置移出 configs/ 到 disabled-configs/。
func MoveIncompatibleConfigs(root, exePath string) ([]string, error) {
	return moveIncompatible(root, ProbeExeFlags(exePath))
}

func moveIncompatible(root string, supported map[string]bool) ([]string, error) {
	if len(findIncompatible(root, supported)) == 0 {
		return nil, nil
	}
	dst := DisabledConfigsDir(root)
	if err := os.MkdirAll(dst, 0o755); err != nil {
		return nil, err
	}
	dir := configsDir(root)
	var moved []string
	for _, rule := range compatRules {
		src := filepath.Join(dir, rule.File)
		if !isFile(src) {
			continue
		}
		bad := false
		for _, f := range rule.Flags {
			if !supported[f] {
				bad = true
				break
			}
		}
		if !bad {
			continue
		}
		if err := os.Rename(src, filepath.Join(dst, rule.File)); err != nil {
			return moved, fmt.Errorf("移动 %s 失败：%w", rule.File, err)
		}
		moved = append(moved, rule.File)
	}
	return moved, nil
}

// FixCompat 依据 launcher.local.json 中配置的服务端程序，移出所有不兼容配置。
// 返回被移出的文件名列表（空表示无需处理）。
func FixCompat(root string) ([]string, error) {
	lc, _ := loadLauncherConfig(root)
	binRel := lc.ServerBinary
	if binRel == "" {
		binRel = config.DefaultServerBinary
	}
	return MoveIncompatibleConfigs(root, resolveServerPath(root, binRel))
}
