package check

// 「服务端程序 ⇄ 启动配置」一致性守卫（2026-10-06 现场 01:54 / 02:02，业主日志）。
//
// 现场原话：
//
//	[01:54] [启动] ERROR: profile …\server\work\dfo-lan\configs\pvf-default.json:
//	                 Unknown profile key or invalid value: DFO_ATTUNEMENT_QUANTITY_MULTIPLIER
//	        启动失败：会话编排异常退出（尚未进入会话，CLI：…\bin\dfolauncher.exe）：exit status 1
//	[02:02] 点了「强制编译服务端」：编译**成功**（4.9s，编出新的 bin\wireprobe-pvf.exe +
//	        bin\dfolauncher.exe 并切换了 server_binary）——紧接着「开始游戏」**仍然**报同一个键。
//
// 两条结论都必须编进判据里：
//
//  1. 原体检看不见这一对：compat.go 那两项判的是**启动参数**（跑 `exe -h` 解析 usage），
//     而这份配置里的键是**环境变量**，由会话编排程序（bin/dfolauncher.exe）在加载 profile 时
//     逐键校验 —— 两边不是一个判据，所以体检放行、玩家点「开始游戏」才炸在最后一秒。
//  2. **重编不是万灵药**：只有"盘上的源码认识这些键"时才修得好。02:02 现场那份 configs 比
//     程序**和源码**都新（Go 版 profile 校验器里根本没有那几个键），所以强制编译成功也照样
//     起不来。守卫必须把方向说准，否则就是把玩家送去白等一次几分钟的编译。
//
// 判据来源（权威）：**直接问程序本人** ——
//
//	<编排程序> check --root <临时包根> --repair-profile <配置绝对路径>
//
// 它把这份配置按**自己编译进去**的那份解析器校验一遍（internal/launcher/profile.go 的
// LoadProfile），只读、不启动任何东西，报错就是现场那一句。盘上不存在任何"profile 键清单"
// 可以当依据（cmd/wireprobe/testdata/config_help.json 只有启动参数；--help 也不打印键）；
// 而**静态扫 exe 里的字符串**经 2026-10-06 实测不可靠：拿 `check --repair-profile` 逐键实测，
// 盘上两份编排程序都**接受** DFO_ISPINS_MODE / DFO_OMEN_INFO / DFO_OATH_GRADES，
// 但那三个字面量在 exe 里一个都搜不到 —— 拿它当判据会把本来能启动的组合挡下来。
//
// 方向（该重编还是该换资源）同样用**数据**判，不猜：
//
//	① 盘上服务端源码里的 Go 版 profile 解析器认不认这些键（internal/launcher/profile.go）；
//	② 这份配置与最近一次受管资源校验记下的版本对不对得上（.launcher-resource-cache.json）。
//
// 保守性（硬要求）：只有程序原文里明确出现 "Unknown profile key or invalid value:"（现场那一句）
// 才算"不认识"；程序不在、不支持这个子命令/开关、超时、输出读不懂……一律视为**无法判定 ⇒ 放行**，
// 绝不误拦一个本来能启动的组合。

import (
	"context"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"

	"dfolauncher/internal/proc"
	"dfolauncher/internal/run"
)

// pvfProfileRel 是 PVF 直读默认档配置相对包根的路径（与 prebuilt.RequiredConfigRel 同一处约定）。
const pvfProfileRel = "server/work/dfo-lan/configs/pvf-default.json"

// unknownProfileKeyMarker 是 2026-10-06 01:54 现场那一句的前半段；后半段就是键名。
const unknownProfileKeyMarker = "Unknown profile key or invalid value:"

// 盘上服务端源码里"那份 profile 解析器"的两份实现：Go 版（现役）与迁移前的 Python 版。
// 只用来把话说准（见 profileMismatch.Error）：Go 版里也没有这个键时，"重编"修不好它。
const (
	profileParserRel   = "server/work/dfo-lan/internal/launcher/profile.go"
	profileParserPyRel = "server/work/dfo-lan/scripts/repair_profile.py"
)

// resourceLedgerRel 是受管资源的账本（internal/resources 的 cacheRel）：它记着"上一次校验时
// 每个受管文件应该是多少字节 / 什么哈希"。拿它跟盘上这份配置比一下，就能用**数据**说出
// "这份配置来自发布通道"还是"它被发布通道之外的东西改过"。
const resourceLedgerRel = ".launcher-resource-cache.json"

// profileProbeTimeout 是"问程序本人"这一趟的上限。
//
// 它只读一个约 2 KB 的 JSON，正常几十毫秒；给足 15 秒是为"杀软第一次扫这个 exe"这种冷启动，
// 同时保证启动前守卫不会被一个坏程序挂住（同 internal/proc 的能力探测口径）。
const profileProbeTimeout = 15 * time.Second

// profileProbeRun 是"让程序自己判一遍这份配置"的执行点。
// 单测替换它即可覆盖三种结论，而不必在测试里造一份会说人话的 PE（真路另有测试覆盖）。
var profileProbeRun = func(exe string, args []string) (string, error) {
	ctx, cancel := context.WithTimeout(context.Background(), profileProbeTimeout)
	defer cancel()
	out, err := proc.CommandContext(ctx, exe, args...).CombinedOutput()
	return string(out), err
}

// profileVerdict 是"程序本人"对这份配置的回答。
type profileVerdict struct {
	// Keys 非空 = 程序明确说不认识这些键（拒绝）。
	Keys []string
	// Judged = 程序跑完了 profile 校验（它的报告里列出了 Profile 行）⇒ 一致。
	Judged bool
	// Raw 是程序输出的原文（报错文案里要带出来，玩家/排查都靠它）。
	Raw string
}

// probeProfileVerdict 让 exe 自己判一遍 profile（绝对路径）。
//
// 用**一次性的临时包根**而不是玩家真包根，原因很实在：`check` 会先读
// <root>/server/launcher.local.json 里的 client_dir，缺了它当场返回 "must set client_dir"，
// 根本走不到 profile 校验 —— 玩家还没选客户端（或那份配置被改坏）时守卫就白白失去结论。
// 临时根既绕开这个前置条件，又不往玩家的整合包里写任何一个字节。
func probeProfileVerdict(exe, profile string) profileVerdict {
	root, cleanup, ok := profileProbeRoot()
	if !ok {
		// 连临时目录都建不出来：无法判定 ⇒ 放行（保守）。
		return profileVerdict{}
	}
	defer cleanup()
	out, _ := profileProbeRun(exe, []string{"check", "--root", root, "--repair-profile", profile})
	return parseProfileVerdict(out)
}

// parseProfileVerdict 解析 `check --repair-profile` 的输出。
//
// 只认两种明确的回答；其余一律视为"没回答"（调用方放行）：
//   - "Unknown profile key or invalid value: <KEY>"（现场那一句）⇒ 不认识这个键；
//   - 报告里的 "Profile:" 行 ⇒ 它确实把这份配置校验完了。
func parseProfileVerdict(out string) profileVerdict {
	v := profileVerdict{Raw: out}
	for _, line := range strings.Split(strings.ReplaceAll(out, "\r\n", "\n"), "\n") {
		if i := strings.Index(line, unknownProfileKeyMarker); i >= 0 {
			key := strings.TrimSpace(line[i+len(unknownProfileKeyMarker):])
			if j := strings.IndexAny(key, " \t"); j > 0 {
				key = key[:j]
			}
			if key != "" && !containsString(v.Keys, key) {
				v.Keys = append(v.Keys, key)
			}
			continue
		}
		if strings.HasPrefix(strings.TrimSpace(line), "Profile:") {
			v.Judged = true
		}
	}
	return v
}

// markerLine 取出程序输出里带现场那句话的那一行（报错文案里原样带出来）。
func markerLine(out string) string {
	for _, line := range strings.Split(strings.ReplaceAll(out, "\r\n", "\n"), "\n") {
		if strings.Contains(line, unknownProfileKeyMarker) {
			return strings.TrimSpace(line)
		}
	}
	return ""
}

func containsString(list []string, s string) bool {
	for _, x := range list {
		if x == s {
			return true
		}
	}
	return false
}

// profileProbeRoot 造一个一次性的伪包根（只放一份最小 launcher.local.json）。
func profileProbeRoot() (string, func(), bool) {
	dir, err := os.MkdirTemp("", "dfolauncher-profile-probe-")
	if err != nil {
		return "", func() {}, false
	}
	cleanup := func() { _ = os.RemoveAll(dir) }
	settings := filepath.Join(dir, "server", "launcher.local.json")
	if err := os.MkdirAll(filepath.Dir(settings), 0o755); err != nil {
		cleanup()
		return "", func() {}, false
	}
	// client_dir 只要求"非空"：profile 的键校验与它无关（它只影响后面依赖清单的 stat）。
	if err := os.WriteFile(settings, []byte("{\n  \"client_dir\": \".\"\n}\n"), 0o644); err != nil {
		cleanup()
		return "", func() {}, false
	}
	return dir, cleanup, true
}

// profileCheckerExe 返回"由谁校验 profile" —— 会话编排 CLI（bin/dfolauncher.exe）。
//
// 为什么是它而不是服务端程序（wireprobe-pvf.exe）：profile 的键就是它读的
// （internal/launcher.LoadProfile），现场那句报错也是它打的。服务端程序对 DFO_* 环境变量
// 只做"有没有"的快照（internal/servermod），不认识也不报错。
func profileCheckerExe(root string) string {
	for _, candidate := range run.OrchestratorCandidates(root) {
		if isFile(candidate) {
			return candidate
		}
	}
	return ""
}

// mismatchDirection 是"这一对为什么不匹配"的**方向** —— 决定给玩家的处置（能不能靠重编修好）。
type mismatchDirection int

const (
	// directionProgramStale：盘上源码认识这些键、程序不认 ⇒ 程序旧、源码新 ⇒ **重编能修好**。
	directionProgramStale mismatchDirection = iota
	// directionConfigAhead：连盘上的源码都不认这些键 ⇒ 配置比程序**和源码**都新 ⇒ 重编修不好
	// （2026-10-06 02:02 现场：强制编译成功、紧接着启动仍报同一个键）。
	directionConfigAhead
	// directionUnknown：盘上没有服务端源码可以对照 ⇒ 说不准，两条路按推荐顺序都列出来。
	directionUnknown
)

// profileMismatch 是一条"程序不认识这份配置"的结论（Error 文案可直接展示给玩家）。
type profileMismatch struct {
	Root    string
	Profile string
	Program string
	Keys    []string
	Raw     string

	direction mismatchDirection

	sourceRel     string   // 盘上服务端源码里的 Go 版 profile 解析器
	sourcePresent bool     // 那份源码在不在盘上
	sourceMissing []string // 源码里也没有的键（重编修不好）
	pyRel         string   // 迁移前的 Python 版加载器
	pyPresent     bool
	pyKnows       []string // Python 版认、Go 版不认 —— "没搬过来"的形态

	ledgerRel   string // 受管资源账本
	ledgerKnown bool   // 账本里有这份配置的条目
	ledgerSame  bool   // 盘上这份与账本记的版本一致（来自受管资源/发布通道）
	ledgerWant  string // 账本记的期望哈希（短）
	ledgerGot   string // 盘上现在的哈希（短）
}

// ProfileMismatch 报告"盘上的会话编排程序不认识当前 configs/pvf-default.json"，返回可直接展示的
// 报错；一致、或**无法判定**时返回 nil（保守：绝不误拦一个本来能启动的组合）。
//
// 调用方：命令行的启动前守卫（cli.go：.cmd 入口 / --server-only），以及体检（check.Run）。
// 图形界面（game.start）与"编译/取包刚做完"的收尾用的是 PairCheck —— 它们要的是那份**结构化结论**
// （方向 + 键 + 路径），好把"修复 / 取消"交给玩家（见 PairDecision）。
//
// 2026-10-06 业主决策（原话）：「不需要（打开启动器时静默自愈），只需要在有问题的时候提示玩家，
// 然后给出修复或取消按钮即可」。所以调用方拿到这条结论之后**不再自动修**：
//   - 图形界面：返回/推送 PairDecision，由玩家点「修复」（server.pairRepair）或「取消」；
//   - 命令行：弹不出对话框 ⇒ 拒绝启动 + 把这段处置原样打印出来（并说明图形界面那边有那两个按钮）。
//
// 判据与文案一个字都没变，变的是处置：从"自动修、修不好才拒绝"改成"交给玩家决定"。
func ProfileMismatch(root string) error {
	if m := PairCheck(root); m != nil {
		return m.Err
	}
	return nil
}

// PairMismatch 是「服务端程序 ⇄ 启动配置」不匹配的**只读结论**（给 internal/pairfix 的配对修复用）。
//
// 导出它是为了让"该换哪一半"这件事有**唯一**的判据来源：方向与账本旁证只有这里能问程序本人拿到，
// 修复包（internal/pairfix）据此决定取回 server-bin 还是 server-configs，不自己另立判据。
type PairMismatch struct {
	// Err 是面向玩家的原样报错（方向准确、附处置）；ProfileMismatch 返回的就是它。
	Err error
	// Keys 是程序明确说不认识的键（现场那一句里的键名）。
	Keys []string
	// Profile / Program 是被读的配置与被判的程序（绝对路径，文案里原样带出来）。
	Profile, Program string
	// Root 是包根（Decision 用它把上面两条绝对路径说成包根相对路径）。
	Root string

	// ProgramStale：盘上的服务端源码认识这些键（源码新、程序旧）⇒ 该换的是**程序**那一半。
	ProgramStale bool
	// ConfigAhead：连盘上的服务端源码都不认这些键（配置比程序与源码都新）⇒ 重编修不好它，
	// 该换的是**配置**那一半（02:02 现场：强制编译成功、启动仍报同一个键）。
	ConfigAhead bool
	// SourcePresent：盘上有没有服务端源码可以对照（没有 ⇒ 方向不明，只能按"一对必然匹配"处理）。
	SourcePresent bool

	// LedgerKnown 报告受管资源账本里有没有这份配置的条目；LedgerSame 报告盘上这份与账本记的版本
	// 是否一致。LedgerKnown && !LedgerSame 是"错在**配置**那一半"的直接证据：它证明这份配置被
	// 发布通道之外的东西改过（2026-10-06 业主现场：账本期望 87c95923…/1709 B，盘上 9c778427…/1960 B）。
	LedgerKnown, LedgerSame bool
}

// PairCheck 直接问程序本人"这份配置你读得懂吗"；一致、或者**无法判定**时返回 nil
// （保守口径与 ProfileMismatch 完全相同：绝不误拦一个本来能启动的组合）。
func PairCheck(root string) *PairMismatch {
	m, _ := profileMismatchFor(root)
	if m == nil {
		return nil
	}
	return &PairMismatch{
		Err:     m,
		Keys:    append([]string(nil), m.Keys...),
		Profile: m.Profile,
		Program: m.Program,
		Root:    m.Root,
		// 方向：源码认这些键 ⇒ 程序旧（换程序）；源码也不认 ⇒ 配置新（换配置）；没源码 ⇒ 不明。
		ProgramStale:  m.direction == directionProgramStale,
		ConfigAhead:   m.direction == directionConfigAhead,
		SourcePresent: m.sourcePresent,
		LedgerKnown:   m.ledgerKnown,
		LedgerSame:    m.ledgerSame,
	}
}

// PairDecision 是「服务端程序 ⇄ 启动配置」读不通时交给**玩家决定**的结构化载荷。
//
// 2026-10-06 业主决策（原话）：「不需要（打开启动器时静默自愈），只需要在有问题的时候提示玩家，
// 然后给出修复或取消按钮即可」—— 所以界面要的不是一句报错，而是"哪儿读不通、怎么办、不办会怎样"，
// 外加两颗按钮。这一份就是那两颗按钮要的**唯一**数据来源（判据仍是上面的 PairCheck，
// 这里只是把它说给玩家听，不新立任何判据）。
//
// 只读：取值全是进程内数据 + 两条已经算好的路径（relTo 里那次 filepath.Rel 不碰盘），
// 所以"拿到这份载荷"本身不会产生任何网络请求、也不会写任何文件 —— 玩家点「取消」就等于零动作。
type PairDecision struct {
	// Keys 是程序明确说不认识的键（现场那一句里的键名，逐字交出来）。
	Keys []string
	// ProfileRel / ProgramRel 是配置文件与会话编排程序在**包根下的相对路径**（玩家在整合包里好找）。
	ProfileRel, ProgramRel string
	// Advice 是方向准确的处置说明（就是守卫那份文案：该重编还是该换资源、为什么）。
	Advice string
	// Consequence 是一句后果（业主原话）：不修复就无法启动，程序读不懂这份配置。
	Consequence string
}

// PairDecisionConsequence 是对话框里那句后果（业主 2026-10-06 原话逐字）。
const PairDecisionConsequence = "不修复就无法启动：程序读不懂这份配置。"

// Decision 把这条结论变成"要玩家决定"的载荷。
//
// 一致 / 无法判定时调用方根本拿不到 *PairMismatch（PairCheck 返回 nil），所以正常路径上不会有
// 空结论；手工构造（单测）时也要求牌面完整，缺什么就留空，绝不 panic。
func (m *PairMismatch) Decision() PairDecision {
	if m == nil {
		return PairDecision{}
	}
	advice := ""
	if m.Err != nil {
		advice = m.Err.Error()
	}
	return PairDecision{
		Keys:        append([]string(nil), m.Keys...),
		ProfileRel:  relTo(m.Root, m.Profile),
		ProgramRel:  relTo(m.Root, m.Program),
		Advice:      advice,
		Consequence: PairDecisionConsequence,
	}
}

// ForgetProfileVerdict 丢掉某个包根的结论缓存。
//
// 为什么必须有（2026-10-06 配对修复）：缓存按 (程序 mtime+size, 配置 mtime) 失效，而修复刚换完
// 文件时"同一个 mtime 秒内"的巧合、以及复制保时间戳这类情形都可能让缓存看起来仍然有效 ——
// 修复之后的复核必须是**重新问过程序本人**的结论，不许读修复前的旧账。
func ForgetProfileVerdict(root string) {
	profileGuardMu.Lock()
	delete(profileGuardCache, root)
	profileGuardMu.Unlock()
}

// repairNoteFor 是"最近一次配对修复修了什么、备份在哪"的说明来源（由 internal/pairfix 注入，
// 见 SetRepairNote）。体检行在「一致」时也要能告诉玩家这件事 —— 否则玩家只会看到"匹配"，
// 不知道启动器刚刚按发布源换掉过他的配置、更不知道旧文件在哪儿。
var repairNoteFor = func(root string) string { return "" }

// SetRepairNote 把"配对修复的说明"这条来源交给体检行（internal/pairfix 在 init 里注入）。
//
// 用注入而不是直接依赖：internal/check 是判据包，不该反过来 import 修复包（那是循环依赖）。
func SetRepairNote(fn func(root string) string) {
	if fn != nil {
		repairNoteFor = fn
	}
}

// StubProfileProbeForTest 让**别的包**的单测也能替换"问程序本人"这一步并清掉结论缓存，
// 返回恢复函数。与 internal/resources 的 StubForTest 同一手法：单测造不出一份会说人话的 PE，
// 所以执行点必须可从包外注入（internal/pairfix 的配对修复用例正是靠它覆盖三种结论）。
func StubProfileProbeForTest(fn func(exe string, args []string) (string, error)) func() {
	prev := profileProbeRun
	if fn != nil {
		profileProbeRun = fn
	}
	profileGuardMu.Lock()
	profileGuardCache = map[string]profileGuardEntry{}
	profileGuardMu.Unlock()
	return func() {
		profileProbeRun = prev
		profileGuardMu.Lock()
		profileGuardCache = map[string]profileGuardEntry{}
		profileGuardMu.Unlock()
	}
}

// profileMismatchFor 是带缓存的实现：启动前守卫与体检是同一次点击里的两次调用，
// 而"问程序本人"要起一个进程 —— 同一个 (程序, 配置) 组合只问一次（按 mtime 失效）。
//
// 第二个返回值 judged 报告"程序确实给出了结论"（体检行要据此区分「匹配」与「无法判定」）。
func profileMismatchFor(root string) (mismatch *profileMismatch, judged bool) {
	if root == "" {
		return nil, false
	}
	profile := filepath.Join(root, filepath.FromSlash(pvfProfileRel))
	pst, perr := os.Stat(profile)
	if perr != nil || !pst.Mode().IsRegular() {
		return nil, false // 配置不在盘上：不是本项的事（缺失由启动链/别的体检项负责）
	}
	exe := profileCheckerExe(root)
	if exe == "" {
		return nil, false // 盘上还没有编排程序：无法判定 ⇒ 放行
	}
	est, eerr := os.Stat(exe)
	if eerr != nil {
		return nil, false
	}

	profileGuardMu.Lock()
	if e, ok := profileGuardCache[root]; ok && e.profileMod.Equal(pst.ModTime()) &&
		e.exeMod.Equal(est.ModTime()) && e.exeSize == est.Size() {
		profileGuardMu.Unlock()
		return e.mismatch, e.judged
	}
	profileGuardMu.Unlock()

	v := probeProfileVerdict(exe, profile)
	var m *profileMismatch
	if len(v.Keys) > 0 {
		m = &profileMismatch{Root: root, Profile: profile, Program: exe, Keys: v.Keys, Raw: v.Raw}
		m.readSources()
		m.readLedger()
	}
	profileGuardMu.Lock()
	profileGuardCache[root] = profileGuardEntry{
		exeMod: est.ModTime(), exeSize: est.Size(), profileMod: pst.ModTime(),
		mismatch: m, judged: v.Judged,
	}
	profileGuardMu.Unlock()
	return m, v.Judged
}

// readSources 读盘上那两份 profile 解析器，判断"重编能不能修好"。
func (m *profileMismatch) readSources() {
	m.sourceRel, m.sourcePresent, m.sourceMissing = keysInSource(m.Root, profileParserRel, m.Keys)
	m.pyRel, m.pyPresent, m.pyKnows = keysInSource(m.Root, profileParserPyRel, m.Keys)

	switch {
	case m.sourcePresent && len(m.sourceMissing) == 0:
		m.direction = directionProgramStale // 源码认识这些键 ⇒ 程序旧、源码新
	case m.sourcePresent:
		m.direction = directionConfigAhead // 连源码都不认 ⇒ 配置比程序与源码都新
	default:
		m.direction = directionUnknown // 盘上没有源码可以对照
	}
}

// keysInSource 在包内某个源码文件里逐键查字面量，返回 (相对路径, 文件在不在, 文件里没有的键)。
//
// 对**源码**做字面量查找是可靠的（Go/Python 里要处理一个键名就必然写着它）；这与"扫编译产物"
// 完全不同 —— 后者经实测会把程序明明接受的键判成"没有"（见文件头）。
func keysInSource(root, rel string, keys []string) (string, bool, []string) {
	path := filepath.Join(root, filepath.FromSlash(rel))
	data, err := os.ReadFile(path)
	if err != nil {
		return rel, false, nil
	}
	text := string(data)
	var missing []string
	for _, key := range keys {
		if !strings.Contains(text, key) {
			missing = append(missing, key)
		}
	}
	return rel, true, missing
}

// ledgerFile 是受管资源账本里一个文件的记录（只取这里用得上的字段）。
type ledgerFile struct {
	SHA256 string `json:"sha256"`
	Want   string `json:"want"`
}

// readLedger 用受管资源账本判"这份配置是不是发布通道给的那一份"。
//
// 只做一件事：拿盘上配置的 SHA256 跟账本记的期望值比。它对**方向**是个有力的旁证 ——
// 对得上说明这份配置来自受管资源（发布方那份比程序新，该去把 server-bin 换到同一版）；
// 对不上说明它被发布通道之外的东西改过（手工编辑 / 别的工具），那本身就是不匹配的常见来源。
// 没有账本、没有这个条目、或者读不动 ⇒ ledgerKnown=false，一字不提（不猜）。
func (m *profileMismatch) readLedger() {
	m.ledgerRel = resourceLedgerRel
	data, err := os.ReadFile(filepath.Join(m.Root, filepath.FromSlash(resourceLedgerRel)))
	if err != nil {
		return
	}
	var doc struct {
		Files map[string]ledgerFile `json:"files"`
	}
	if json.Unmarshal(data, &doc) != nil {
		return
	}
	rec, ok := doc.Files[pvfProfileRel]
	if !ok {
		return
	}
	want := rec.Want
	if want == "" {
		want = rec.SHA256
	}
	if len(want) < 8 {
		return
	}
	got, err := sha256File(m.Profile)
	if err != nil {
		return
	}
	m.ledgerKnown = true
	m.ledgerWant = shortSHA(want)
	m.ledgerGot = shortSHA(got)
	m.ledgerSame = strings.EqualFold(want, got)
}

// shortSHA 取哈希前 8 位（日志/文案里够辨认，也不至于把一行撑爆）。
func shortSHA(sum string) string {
	if len(sum) <= 8 {
		return sum
	}
	return sum[:8]
}

// Error 是这条结论的**可行动**文案（界面的「修复 / 取消」确认框、命令行的拒绝、日志原样展示）。
//
// 三条分支的差别就是"该重编还是该换资源"：盘上源码认识这些键 ⇒ 重编能修好；
// 连源码都不认 ⇒ 重编修不好（02:02 现场实证），必须去把程序与配置换成**匹配的一对**。
//
// 措辞刻意是"不修复就没法启动"而不是"本次启动已拒绝"（2026-10-06 业主决策之后）：图形界面那条路
// 并没有直接拒绝 —— 它把决定交给玩家（修复 / 取消），所以同一段文案在两条路上都必须成立。
func (m *profileMismatch) Error() string {
	var b strings.Builder
	keys := strings.Join(m.Keys, "、")
	switch m.direction {
	case directionProgramStale:
		fmt.Fprintf(&b, "当前服务端程序不认识配置里的 %s 键（配置比程序新），而盘上的服务端源码认识它："+
			"这是**程序旧、源码新**，重编能修好。不修复就没法启动 —— "+
			"会话编排程序在加载这份配置时会直接退出（现场就是 exit status 1，玩家只看到一句「启动失败」）。\n", keys)
		b.WriteString("处理：点「强制编译服务端」用当前源码重编（编出的服务端程序与编排 CLI 都会换成认识这份配置的那一份），" +
			"或按发布清单取回匹配的预编译程序。\n")

	case directionConfigAhead:
		fmt.Fprintf(&b, "当前服务端程序不认识配置里的 %s 键，盘上的服务端源码也不认它（%s 里没有）："+
			"说明这份配置比程序**和源码**都新，**用当前源码重编也修不好**"+
			"（2026-10-06 02:02 现场：强制编译成功、紧接着「开始游戏」仍然报同一个键）。"+
			"不修复就没法启动 —— 会话编排程序在加载这份配置时会直接退出。\n",
			strings.Join(m.sourceMissing, "、"), m.sourceRel)
		b.WriteString("处理（按推荐顺序）：\n" +
			"  ① 让程序与配置成为**匹配的一对**：在「自检」/「更新」页按发布源取回同一版的受管资源" +
			"（server-bin 服务端程序 + server-configs 配置）—— 资源检查若一直报「有新版可用，本轮不下载、不替换」，" +
			"就说明这一对在本地已经错位，需要把两份一起换到同一版；\n" +
			"  ② 先让**源码更新**成功（源码跟上配置之后，再点「强制编译服务端」才有意义）；\n" +
			"  ③ 若这些键只是本地手工加上的，直接从配置里删掉它们。\n")

	default:
		fmt.Fprintf(&b, "当前服务端程序不认识配置里的 %s 键，盘上没有服务端源码可以对照，**方向无法判定**（说不清该重编还是该换资源）。"+
			"不修复就没法启动 —— 会话编排程序在加载这份配置时会直接退出。\n", keys)
		b.WriteString("处理（按推荐顺序）：\n" +
			"  ① 先在「自检」/「更新」页按发布源把受管资源（server-bin 服务端程序 + server-configs 配置）换成同一版" +
			"—— 这是「一对必然匹配」的那条路；\n" +
			"  ② 若源码更新完成之后程序仍不认识这些键，再点「强制编译服务端」按源码重编。\n")
	}

	fmt.Fprintf(&b, "配置：%s\n程序：%s", relTo(m.Root, m.Profile), relTo(m.Root, m.Program))
	if m.ledgerKnown {
		if m.ledgerSame {
			fmt.Fprintf(&b, "\n附注：盘上这份配置与受管资源账本一致（期望 %s / 现在 %s）—— 它来自发布通道的 server-configs 包，"+
				"是发布方那份配置比盘上的程序新。", m.ledgerWant, m.ledgerGot)
		} else {
			fmt.Fprintf(&b, "\n附注：盘上这份配置与最近一次受管资源校验记下的版本**不一致**（账本期望 %s / 现在 %s）—— "+
				"它被发布通道之外的东西改过（手工编辑或别的工具），这本身就是不匹配的常见来源。", m.ledgerWant, m.ledgerGot)
		}
	}
	if line := markerLine(m.Raw); line != "" {
		fmt.Fprintf(&b, "\n程序原文：%s", line)
	}
	return b.String()
}

// detail 是体检行里的长说明（比 Error 多一段"现场判读"，让排查一看就知道该怪谁）。
func (m *profileMismatch) detail() string {
	text := m.Error()
	if m.pyPresent && len(m.pyKnows) > 0 {
		text += fmt.Sprintf("\n\n现场判读：%s 认这些键、%s 不认 —— 是 Go 版加载器迁移时没搬过来的键"+
			"（Python 版加载器还在用老键空间）。要么在服务端源码里把它们补进 Go 版校验、再把程序编出来，"+
			"要么把它们从配置里去掉。", m.pyRel, m.sourceRel)
	}
	text += "\n\n说明：会话编排程序的 profile 校验比启动参数严格得多 —— 「配置兼容性」那一行只看 " +
		"exe -h 里的启动参数，看不见这份配置里的键。本项判据是**直接问程序本人**" +
		"（`dfolauncher check --repair-profile <配置>`，只读、不启动任何东西），" +
		"结论取不到时一律放行（绝不误拦本来能启动的组合）。"
	return text
}

// profileGuardEntry 是"问程序本人"的缓存项（exe 的大小与 mtime 一起当键：
// 编译换程序会同时改这两件，缓存自然失效）。
type profileGuardEntry struct {
	exeMod     time.Time
	exeSize    int64
	profileMod time.Time
	mismatch   *profileMismatch
	judged     bool
}

var (
	profileGuardMu    sync.Mutex
	profileGuardCache = map[string]profileGuardEntry{}
)

// profileCheckItem 生成「启动配置兼容性」体检项（与 compatCheckItem / buildCheckItem 同一族）。
//
// 三态：拒绝（error，附可行动处置）/ 一致（ok）/ 无法判定（info，绝不误报成"匹配"）。
func profileCheckItem(root string) Item {
	const id, name = "server.profile", "启动配置兼容性"
	if !isFile(filepath.Join(root, filepath.FromSlash(pvfProfileRel))) {
		return Item{id, name, LevelInfo, "跳过（启动配置不在盘上）", ""}
	}
	if profileCheckerExe(root) == "" {
		return Item{id, name, LevelInfo, "跳过（还没有会话编排程序）",
			"盘上还没有 server/work/dfo-lan/bin/dfolauncher.exe：等它就位后再看这一项。"}
	}
	m, judged := profileMismatchFor(root)
	if m != nil {
		return Item{id, name, LevelError,
			fmt.Sprintf("服务端程序不认识配置里的 %d 个键", len(m.Keys)), m.detail()}
	}
	if !judged {
		// 探测不到结论时必须放行，但文案要如实说"无法判定"—— 否则会被读成"检查通过"。
		return Item{id, name, LevelInfo, "无法判定（程序没有给出校验结论）",
			"盘上这份会话编排程序没有对 " + pvfProfileRel + " 给出明确结论" +
				"（可能是旧构建、被安全软件拦住、或超时）。本项**不放行也不拦**：确认它能正常启动即可忽略。"}
	}
	if note := repairNoteFor(root); note != "" {
		// 这一对刚被启动器按发布源修回来（2026-10-06 业主两条硬要求）：结论仍是「匹配」，
		// 但必须把"修过什么、旧文件备份在哪"一起说出来 —— 玩家有权知道自己那份配置去哪了。
		return Item{id, name, LevelOK, "与服务端程序匹配（刚由启动器按发布源修复过这一对）", note}
	}
	return Item{id, name, LevelOK, "与服务端程序匹配", ""}
}
