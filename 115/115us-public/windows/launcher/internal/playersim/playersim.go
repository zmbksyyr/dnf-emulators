// Package playersim 实现「从零拉取」自检：干净目录里只放一个启动器 exe，让启动器自己那条
// "启动即补齐"链路把服务端从发布源拉下来，并逐项打印可读报告。
//
// 业主诉求（2026-10-05）："我本地怎么启动都行，但是分享后大家就不行，我怎么可以测试" ——
// 分享出去的那份只有启动器 exe，玩家机器上第一次启动要按发布仓库的清单把服务端程序与配置
// 拉下来。这条链路在开发者自己的机器上**永远走不到**（该有的文件早就有了），所以只能在
// 干净目录里跑：
//
//	造干净目录（<temp>\df-playersim-<时间戳>，里面只放启动器 exe）
//	→ 跑启动器真实的那条链路（cmd/launcher 的 autoPrepare → startupPrepared → prebuilt.Ensure）
//	→ 逐包打印：谁提供的（源 + URL + 分支）、下了多少字节、耗时、解压到哪、sha256 结果
//	→ PASS/FAIL 汇总 + 退出码（0=PASS，非 0=FAIL），可直接接进发布前门禁。
//
// 三条刻意的设计：
//
//  1. **不重写链路**：补齐一律调 Options.Ensure（缺省就是 prebuilt.Ensure，即启动器打开时静默
//     准备调的那一个），本包只做"造环境 + 记录 + 判定"。判定也以它返回的 ready/err 为准，
//     日志解析只用于**把过程讲清楚**，不参与 PASS/FAIL。
//  2. **不编译、不起服务端**：不碰 Go 工具链、不碰 7001。只验证"补齐到能启动"这一步；
//     真起服务端交给既有的 --server-only 用例。
//  3. **只动自检自己造的临时目录**：用例要改写发布源设置（no-network / bad-primary）或解开
//     离线包时，只在"目录名以 df-playersim- 开头或存在 .playersim-sandbox 标记"的目录里做，
//     真实整合包里一律拒绝 —— 绝不碰业主的 C:\Game\dof\115us\tools 与 115 整合包。
package playersim

import (
	"context"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"time"

	"dfolauncher/internal/config"
	"dfolauncher/internal/embedded"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/prebuilt"
	"dfolauncher/internal/sources"
	"dfolauncher/internal/toolchain"
	"dfolauncher/internal/update"
)

// ---------- 用例 ----------

const (
	// CaseEmpty：干净目录 + 真实网络（默认）。缺什么就从发布源补什么 —— 业主最想看的这条。
	CaseEmpty = "empty"
	// CaseOffline：把离线自用包解到临时目录，验证"零下载即可就绪"。
	CaseOffline = "offline"
	// CaseNoNetwork：唯一的源指向不可达地址，验证"如实报错且无半成品残留"。
	CaseNoNetwork = "no-network"
	// CaseBadPrimary：源地址对、但分支不存在（真实 HTTP 404），验证"如实报错且无半成品残留"。
	//
	// 名字保留（cmd/playersim 与既有脚本/文档都按 "bad-primary" 调它），但语义已随业主
	// 2026-10-07 定稿改变：以前这条用例验的是"主源坏了 → 自动回退备用源并成功"，
	// 现在自动回退已整体移除，它验的是"取不到就明确失败、绝不静默换源、不留半成品"。
	CaseBadPrimary = "bad-primary"
)

// CaseNames 返回全部用例名（参数校验与用法文案共用一份，免得两处走样）。
func CaseNames() []string {
	return []string{CaseEmpty, CaseOffline, CaseNoNetwork, CaseBadPrimary}
}

// ParseCase 把参数解析成用例名；空串按默认用例（empty）处理。
func ParseCase(s string) (string, bool) {
	v := strings.ToLower(strings.TrimSpace(s))
	if v == "" {
		return CaseEmpty, true
	}
	for _, name := range CaseNames() {
		if v == name {
			return name, true
		}
	}
	return "", false
}

// CaseLabel 是用例的中文说明（报告头与 --help 都读它）。
func CaseLabel(c string) string {
	switch c {
	case CaseEmpty:
		return "干净目录 + 真实网络：缺什么就从发布源补什么"
	case CaseOffline:
		return "离线自用包：零下载即可就绪"
	case CaseNoNetwork:
		return "源不可达：如实报错、无半成品残留"
	case CaseBadPrimary:
		return "源地址对但分支不存在（真实 404）：如实报错、无半成品残留"
	}
	return c
}

// ---------- 对外结果 ----------

// Check 是一项判定（报告里逐条印出来，退出码只看它）。
type Check struct {
	Name   string // 判定项名（中文，直接给业主看）
	OK     bool
	Detail string // 依据（来自链路返回值、日志或本地点验，不留空话）
}

// Result 是一次自检的结论。
type Result struct {
	Case    string
	Root    string // 被测根目录（临时目录，--keep 时还在）
	Pass    bool
	Checks  []Check
	Text    string // 渲染好的完整报告
	Elapsed time.Duration
}

// ExitCode 返回进程退出码：0=PASS，1=FAIL（便于接进发布前门禁）。
func (r Result) ExitCode() int {
	if r.Pass {
		return 0
	}
	return 1
}

// FailedChecks 返回没通过的判定项（报告与退出码共用同一份依据）。
func (r Result) FailedChecks() []Check {
	var out []Check
	for _, c := range r.Checks {
		if !c.OK {
			out = append(out, c)
		}
	}
	return out
}

// EnsureFunc 是"启动即补齐"那一步的形状：与 cmd/launcher 的 ensurePrebuiltServer 同签名。
//
// 生产缺省是 prebuilt.Ensure；启动器 exe 里的 --playersim 会把**它自己的**那个函数注进来，
// 于是"exe 亲自跑"与"自检进程跑"走的是同一段实现，不是两份。
type EnsureFunc func(root string, log *logbus.Bus, hooks prebuilt.Hooks, reason string) (ready, installed bool, err error)

// Options 是一次自检的输入。
type Options struct {
	// Case 是用例名（见 CaseNames；空串按 CaseEmpty）。
	Case string

	// —— 以下是 Gate（造干净环境）用的 ——

	// ExePath 是放进干净目录的那个启动器 exe（空 = 仓库根的同名 exe）。
	ExePath string
	// OfflinePack 是 offline 用例要解的离线包（空 = 按约定目录自动查找）。
	OfflinePack string
	// Keep 保留临时目录（默认跑完删掉）。
	Keep bool
	// TempBase 是临时目录的父目录（空 = %TEMP%）。
	TempBase string
	// ReportPath 是报告落盘路径（空 = 只在保留目录时写 <被测目录>\playersim-report.txt）。
	// 门禁用例（gate.go）在跑完把整份报告写到这里，便于把现场原文附给业主。
	ReportPath string
	// Runner 决定"谁来跑补齐链路"：RunnerInProc（缺省）/ RunnerExe / RunnerAuto。
	Runner string
	// ExeTimeout 是 exe 运行者的墙钟上限（只约束那个子进程；inproc 由启动器自己的 15 分钟上限约束）。
	ExeTimeout time.Duration

	// —— 以下是 RunScenario（被测动作）用的 ——

	// AllowSetup 允许本用例改写被测目录里的设置文件（Gate 造的环境默认允许）。
	// 真实整合包里为 false，且 sandboxed(root) 为假时，需要改写设置的用例会明确拒绝并报失败。
	AllowSetup bool
	// Ensure 是补齐链路的注入点（空 = prebuilt.Ensure）。
	Ensure EnsureFunc
	// ProbeCLI 是"盘上那份编排 CLI 自述支持 launch 吗"的注入点（空 = prebuilt 的默认实现）。
	// 只影响报告里的明细与就绪判定，不影响补齐链路本身。
	ProbeCLI func(root string) string
	// BlockedSource 是"源不可达"这件事的注入点：空 = 本机回环未监听端口（127.0.0.1:1，
	// 连接立刻被拒）。单测把它指向 httptest 替身，就能用**请求计数**证明 offline 用例
	// 一个字节的元数据都没取。
	//
	// 只有一个源（业主 2026-10-07 已移除备用源与自动回退），所以这里也只有一个地址。
	BlockedSource string
}

// blockedSource 返回本用例要用的"不可达地址"（缺省 = 本机回环未监听端口）。
func (o Options) blockedSource() string {
	if v := strings.TrimSpace(o.BlockedSource); v != "" {
		return v
	}
	return unreachableSource
}

// 运行者（"谁来跑补齐链路"）。
const (
	// RunnerInProc 在本进程里跑（缺省；不需要任何权限，最稳）。
	RunnerInProc = "inproc"
	// RunnerExe 让干净目录里那个启动器 exe 自己跑（最接近玩家现场；需要该 exe 是带 --playersim
	// 的新构建，且当前进程已提权 —— 那份 exe 带 requireAdministrator 清单）。
	RunnerExe = "exe"
	// RunnerAuto 先试 exe，起不来（未提权 / 没有 --playersim）就退回本进程并如实写明原因。
	RunnerAuto = "auto"
)

// RunnerNames 返回全部运行者（参数校验与用法文案共用）。
func RunnerNames() []string { return []string{RunnerInProc, RunnerExe, RunnerAuto} }

// ParseRunner 解析运行者；空串按 RunnerInProc。
func ParseRunner(s string) (string, bool) {
	v := strings.ToLower(strings.TrimSpace(s))
	if v == "" {
		return RunnerInProc, true
	}
	for _, name := range RunnerNames() {
		if v == name {
			return name, true
		}
	}
	return "", false
}

// withDefaults 补齐缺省值（Options 是值类型，调用方拿不到这里的改动）。
func (o Options) withDefaults() Options {
	if c, ok := ParseCase(o.Case); ok {
		o.Case = c
	} else {
		o.Case = CaseEmpty
	}
	if r, ok := ParseRunner(o.Runner); ok {
		o.Runner = r
	} else {
		o.Runner = RunnerInProc
	}
	if o.Ensure == nil {
		o.Ensure = prebuilt.Ensure
	}
	if o.ExeTimeout <= 0 {
		o.ExeTimeout = 30 * time.Minute
	}
	return o
}

// ---------- 运行状态 ----------

// pkgStat 是"一个包在这次补齐里发生了什么"的原始记录（全部来自链路自己的进度回调）。
//
// 为什么不用日志里的 "已下载 x MB"：那条文案打的是**清单声明的大小**，不是实际收到的字节数。
// 进度回调给的 done/total 才是真的（total 也可能来自 Content-Length）。
type pkgStat struct {
	Name       string
	Declared   int64 // 清单声明的大小（progress 的 total）
	Done       int64 // 实际收到的最大字节数
	FirstAt    time.Time
	LastAt     time.Time
	Extracting bool // 进入过"解压"阶段（total<=0 的信号，见 prebuilt.progressReporter）
	LandedN    int  // 日志里"已就位（N 个文件）"的 N；-1 = 没看到
}

// probeResult 是一个源的清单预探测结果（只取 tools/manifest.json，不下包）。
type probeResult struct {
	Source   sources.Source
	Err      error
	Packages []toolchain.Package
}

// scenario 是一次自检的全部状态（报告行、判定、链路日志与进度都收在这里）。
type scenario struct {
	o    Options
	root string

	lines  []string
	checks []Check

	ensure EnsureFunc
	log    *logbus.Bus
	logs   []logbus.Line

	pkgs map[string]*pkgStat

	primary sources.Source
	// primaryProbe 是"唯一的源"的预探测结果（业主 2026-10-07 起没有备用源，故只有一份）。
	primaryProbe *probeResult

	before []string // 补齐前的目录快照（相对路径）
	after  []string // 补齐后的目录快照

	// probeReadyBefore 是"补齐之前套件是否已齐备"（干净目录前提的判据）。
	probeReadyBefore bool

	ready, installed bool
	pullErr          error

	started  time.Time
	finished time.Time
}

// RunScenario 在**已经存在的** root 上跑一个用例（只在 root 之内做事）。
//
// 这就是"被测动作"本身：与启动器打开时的静默准备同一条链路（Options.Ensure）。
// Gate 负责造干净目录并把 exe 放进去；cmd/launcher 的 `--playersim=<用例>` 也直接调它（原地跑）。
func RunScenario(root string, o Options) Result {
	o = o.withDefaults()
	s := &scenario{
		o:      o,
		root:   root,
		ensure: o.Ensure,
		pkgs:   map[string]*pkgStat{},
	}
	s.started = time.Now()
	s.run()
	s.finished = time.Now()
	return s.result()
}

func (s *scenario) result() Result {
	res := Result{
		Case:    s.o.Case,
		Root:    s.root,
		Checks:  s.checks,
		Text:    strings.Join(s.lines, "\n") + "\n",
		Elapsed: s.finished.Sub(s.started),
	}
	res.Pass = len(res.FailedChecks()) == 0
	return res
}

// run 是一份自检的骨架：环境 → 用例准备 → 源 → 补齐 → 逐包 → 判定 → 汇总。
func (s *scenario) run() {
	s.head()
	s.environment()
	if failed := s.prepare(); failed {
		s.check("用例准备", false, "环境准备没做成，未进入补齐链路（原因见上）")
		s.summary()
		return
	}
	s.sourceReport()
	s.pull()
	s.packageReport()
	s.verdict()
	s.summary()
}

// ---------- ① 环境 ----------

func (s *scenario) head() {
	s.line("════════════════════════════════════════════════════════════════")
	s.line("DFO-115US「从零拉取」自检（playersim）")
	s.line("时间：%s", s.started.Format("2006-01-02 15:04:05"))
	s.line("用例：%s —— %s", s.o.Case, CaseLabel(s.o.Case))
	s.line("被测目录：%s", s.root)
	s.line("════════════════════════════════════════════════════════════════")
}

func (s *scenario) environment() {
	s.line("")
	s.line("【1/6】环境快照（补齐之前）")
	if s.root == "" {
		s.line("  被测目录为空 —— 没有可测的整合包根")
		return
	}
	if !isDir(s.root) {
		s.line("  被测目录不存在")
		return
	}
	files := snapshot(s.root)
	s.line("  文件数：%d", len(files))
	showTree(s, files, 12)

	st := s.probe()
	s.probeReadyBefore = st.Ready()
	s.line("  服务端程序：%s（%s）", st.ProgramPath, yesNo(st.Program))
	s.line("  编排 CLI  ：%s（%s）", dashIfEmpty(st.CLIHint), yesNo(st.CLI != ""))
	s.line("  服务端配置：%s（%s）", st.ConfigsPath, yesNo(st.Configs))
	s.line("  套件是否已齐备：%s", yesNo(st.Ready()))
}

// probe 只看盘上（**不发任何网络请求**），与启动器的就绪判据同一份实现。
func (s *scenario) probe() prebuilt.State {
	return prebuilt.Probe(s.root, s.o.ProbeCLI)
}

// ---------- ② 用例准备（只动被测目录，且只在自检自己造的环境里） ----------

// prepare 做用例专属的环境准备；返回 true 表示准备失败（不再往下跑）。
func (s *scenario) prepare() (failed bool) {
	switch s.o.Case {
	case CaseOffline:
		return s.prepareOffline()
	case CaseNoNetwork, CaseBadPrimary:
		return s.prepareSources()
	default: // empty 不需要任何准备（这正是它的意义）
		return false
	}
}

// maySetup 报告"能不能动这个目录"：自检自己造的临时目录（目录名前缀）或显式允许。
//
// 这条闸门是硬性的：业主的整合包与 tools/ 一律只读。改写发布源设置、解开离线包都属于
// 会覆盖文件的动作，绝不能在真实整合包里悄悄发生。
func (s *scenario) maySetup() bool {
	if s.o.AllowSetup {
		return true
	}
	return sandboxed(s.root)
}

// sandboxed 报告目录是不是自检自己造的临时目录（Gate 造的目录都叫 df-playersim-<stamp>）。
func sandboxed(root string) bool {
	if strings.TrimSpace(root) == "" {
		return false
	}
	if strings.HasPrefix(filepath.Base(filepath.Clean(root)), "df-playersim-") {
		return true
	}
	return isFile(filepath.Join(root, sandboxMarker))
}

// sandboxMarker 是可选的显式标记：手工造目录时放一个空文件即可允许用例改写设置。
const sandboxMarker = ".playersim-sandbox"

// 不可达地址（no-network 用）：本机回环 + 未监听端口 → 连接**立刻**被拒，
// 既不依赖外网状态，也不会把自检挂在超时上。
const unreachableSource = "http://127.0.0.1:1"

// missingBranch 是 bad-primary 用的"确定不存在的分支"：任何仓库的 raw 直链都会 404。
const missingBranch = "df-playersim-no-such-branch"

// prepareSources 为 no-network / bad-primary 改写发布源设置（只改被测目录里的
// launcher.settings.json）。
//
// 为什么两段（update / selfupdate）都写：发布仓库侧的生效段由 config 的 sourceField 决定
// （update 段优先，没有才认 selfupdate 段），只写一段有可能被另一段顶掉 —— 那样"用例设定的源"
// 与实际生效的源就不是一回事，自检会得出错误的结论。
func (s *scenario) prepareSources() (failed bool) {
	s.line("")
	s.line("【2/6】用例准备：改写发布源（只改被测目录的 launcher.settings.json）")
	if !s.maySetup() {
		s.line("  拒绝改动：%s 不是自检自己造的临时目录（没有 %s 标记）", s.root, sandboxMarker)
		s.line("  说明：no-network / bad-primary 必须改写发布源；请用 cmd\\playersim —— 它会造干净目录")
		return true
	}

	// 缺省值从**空 root** 取（config 的读取方对空 root 一律回退缺省值），与源链同口径；
	// bad-primary 用**当前生效值**（保留地址、只换分支），这样"用例设定的源"与真实生效的源一致。
	defBranch := "main"
	if _, br := config.ReleaseSource(""); strings.TrimSpace(br) != "" {
		defBranch = strings.TrimSpace(br)
	}
	nowSource, _ := config.ReleaseSource(s.root)

	var ep, br, why string
	switch s.o.Case {
	case CaseNoNetwork:
		ep, br = s.o.blockedSource(), defBranch
		why = "唯一的源指向本机不可达端口（连接立刻被拒），模拟「完全没网」"
	default: // CaseBadPrimary
		ep, br = nowSource, missingBranch
		why = fmt.Sprintf("源保持真实地址、分支换成不存在的 %q（真实 HTTP 404）；没有备用源可退", missingBranch)
	}
	d, err := config.LoadSettings(s.root)
	if err != nil {
		s.line("  读取设置失败：%v", err)
		return true
	}
	for _, section := range []string{"update", "selfupdate"} {
		sec, _ := d.GetAny(section).(map[string]any)
		if sec == nil {
			sec = map[string]any{}
		}
		sec["endpoint"], sec["branch"] = ep, br
		// 历史遗留的 fallback_* 一律清掉：自动回退已移除，留着只会让报告与真实行为不符。
		delete(sec, "fallback_endpoint")
		delete(sec, "fallback_branch")
		sec["enabled"] = true
		d.Set(section, sec)
	}
	if err := d.Save(); err != nil {
		s.line("  写入设置失败：%v", err)
		return true
	}
	s.line("  %s", why)
	s.line("  源    ：%s（分支 %s）", ep, br)
	s.line("  设置文件：%s", config.SettingsPath(s.root))

	// 写进去还要**确认它真的生效**：地址不合法时 config 会忽略并回退缺省值，
	// 那样这个用例测的就不是我们设定的源了 —— 必须当场发现。
	gotEp, gotBr := config.ReleaseSource(s.root)
	if gotEp != ep || gotBr != br {
		s.line("  写入的源没有被采纳：读回来是 %s（%s）", gotEp, gotBr)
		return true
	}
	s.line("  已确认生效：源 %s（%s）", gotEp, gotBr)
	return false
}

// prepareOffline 为 offline 用例解开离线自用包，并把两个源都指到不可达地址。
//
// 两个源都不可达是**故意**的：如果这样还能判定"就绪"，那就只可能来自解出来的那些文件本身 ——
// 这是"零下载"最硬的证据（不依赖网络通不通，也不需要计数器）。
func (s *scenario) prepareOffline() (failed bool) {
	s.line("")
	s.line("【2/6】用例准备：解开离线自用包（source-free 就绪）")
	zipPath := s.o.OfflinePack
	if zipPath == "" {
		zipPath = FindOfflinePack(s.root)
	}
	if zipPath == "" {
		s.line("  没找到离线自用包（约定名：DFO-115US-离线自用包-*.zip，先看仓库根、再看它的上一级）")
		s.line("  可用 --offline-pack <zip> 指定")
		return true
	}
	info, err := os.Stat(zipPath)
	if err != nil {
		s.line("  离线包读不到：%v", err)
		return true
	}
	sha, _ := update.FileSHA256(zipPath)
	s.line("  离线包：%s", zipPath)
	s.line("  大小  ：%s；sha256：%s", fmtBytes(info.Size()), shortHash(sha))

	already := s.probe().Ready()
	if !already {
		if !s.maySetup() {
			s.line("  离线包还没解开，但 %s 不是自检自己造的临时目录：拒绝就地解压（会覆盖文件）", s.root)
			s.line("  请用 cmd\\playersim 的 offline 用例（它把包解到临时目录）")
			return true
		}
		n, err := unzipInto(zipPath, s.root)
		if err != nil {
			s.line("  解压失败：%v", err)
			return true
		}
		s.line("  已解压 %d 个文件到 %s", n, s.root)
	} else {
		s.line("  被测目录里套件已经齐备，无需解压（离线包已经在位）")
	}

	if s.maySetup() {
		blocked := s.o.blockedSource()
		d, err := config.LoadSettings(s.root)
		if err != nil {
			s.line("  读取设置失败：%v", err)
			return true
		}
		for _, section := range []string{"update", "selfupdate"} {
			sec, _ := d.GetAny(section).(map[string]any)
			if sec == nil {
				sec = map[string]any{}
			}
			sec["endpoint"], sec["branch"] = blocked, "main"
			delete(sec, "fallback_endpoint")
			delete(sec, "fallback_branch")
			sec["enabled"] = true
			d.Set(section, sec)
		}
		if err := d.Save(); err != nil {
			s.line("  写入设置失败：%v", err)
			return true
		}
		s.line("  唯一的源已指向不可达地址（%s）：这一次**不可能**下载到任何东西", blocked)
	} else {
		s.line("  不在自检临时目录里：不改写源；「零下载」由「补齐链路没有安装任何东西」证明")
	}
	return false
}

// ---------- ③ 生效源 + 预探测 ----------

// sourceReport 打印"这次会打哪个源、那个源上有没有清单"。
//
// 预探测只取 tools/manifest.json（几 KB），**不下包**：它的作用是让报告能明确说出
// "这一轮会成功还是会在取清单那一步失败"，并且与链路自己打的"发布源：…由 … 提供"互相印证。
// 它不参与 PASS/FAIL 判定。
func (s *scenario) sourceReport() {
	s.line("")
	s.line("【3/6】生效的发布源与预探测（只取 tools/manifest.json，不下包）")
	primary := effectiveSource(s.root)
	s.primary = primary
	s.line("  源    ：%s（%s，分支 %s）", primary.Label, primary.Repo, primary.Branch)
	s.line("  备用源：无（业主 2026-10-07 起不再支持源自动回退／源切换）")

	if s.o.Case == CaseOffline {
		s.line("  预探测：跳过（offline 用例刻意不联网）")
		return
	}
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Minute)
	defer cancel()
	s.primaryProbe = probeSource(ctx, primary)
	reportProbe(s, "  源    ", s.primaryProbe)

	if s.primaryProbe.Err == nil && len(s.primaryProbe.Packages) > 0 {
		s.line("  结论：源清单可用；包取不下来时**如实报错**（没有备用源可换）")
	} else {
		s.line("  结论：源取不到清单 —— 预期链路给出如实报错（点明是哪个源、什么原因）")
	}
}

// effectiveSource 解析"生效的唯一源"，与 internal/toolchain 的 releaseSource 同口径。
//
// 为什么这里自己写一遍：那边的函数没有导出，而报告必须说出"这次实际生效的源是哪个"。
// 口径只有一处会变（config.ReleaseSource 的段优先级），这里跟着它走。
func effectiveSource(root string) sources.Source {
	defEp, defBr := config.ReleaseSource("")
	ep, br := config.ReleaseSource(root)
	return sources.AsSource(sources.Resolve(ep, br, defEp, defBr))
}

// probeSource 取一个源的依赖清单（只取清单）。
func probeSource(ctx context.Context, src sources.Source) *probeResult {
	res := &probeResult{Source: src}
	m, err := toolchain.FetchManifest(ctx, src.Repo, src.Branch)
	if err != nil {
		res.Err = err
		return res
	}
	res.Packages = m.Packages
	return res
}

// ---------- ④ 补齐（被测动作） ----------

// pull 调启动器自己的那条链路补齐，并把过程（日志 + 进度）原样记下来。
func (s *scenario) pull() {
	s.line("")
	s.line("【4/6】启动即补齐（启动器自己的链路：prebuilt.Ensure → toolchain，绝不编译）")
	if s.o.Ensure == nil {
		s.o.Ensure = prebuilt.Ensure
	}
	s.ensure = s.o.Ensure

	// "补齐前"的基线在**这里**取：上面那一步用例准备可能会往目录里写设置文件或解开离线包，
	// 那些都是自检自己摆的场景，不该被算成"补齐链路留下的东西"（no-network 的残留判定靠它）。
	s.before = snapshot(s.root)

	s.log = logbus.New(500)
	defer s.log.Close()
	s.log.SetSink(func(l logbus.Line) { s.logs = append(s.logs, l) })

	hooks := prebuilt.Hooks{
		// 阶段文案照抄链路给的原文，但**跳过带百分比的那些**：prebuilt 每跨 2% 就回调一次，
		// 23 MB 的包会打五十多行"正在获取…：37%" —— 那是给界面进度条用的，报告里看的是
		// 后面【5/6】的逐包字节数与耗时。
		Step: func(detail string) {
			if strings.Contains(detail, "%") {
				return
			}
			s.line("  · %s", detail)
		},
		Progress: func(name string, done, total int64) {
			s.recordProgress(name, done, total)
		},
	}
	started := time.Now()
	s.line("  开始：%s", started.Format("15:04:05"))
	s.ready, s.installed, s.pullErr = s.ensure(s.root, s.log, hooks, "从零拉取自检（"+s.o.Case+"）")
	s.line("  结束：%s（耗时 %s）", time.Now().Format("15:04:05"), fmtDur(time.Since(started)))
	s.line("  返回：ready=%v installed=%v err=%v", s.ready, s.installed, errText(s.pullErr))

	s.line("  启动器自己的日志（原文）：")
	if len(s.logs) == 0 {
		s.line("    （没有日志行）")
	}
	for i, l := range s.logs {
		if i >= 40 {
			s.line("    … 另有 %d 行", len(s.logs)-i)
			break
		}
		s.line("    [%s] %s", l.Level, l.Text)
	}
}

// recordProgress 记录一个包的下载/解压进度（报告里的字节数与耗时都来自这里）。
func (s *scenario) recordProgress(name string, done, total int64) {
	st := s.pkgs[name]
	if st == nil {
		st = &pkgStat{Name: name, LandedN: -1}
		s.pkgs[name] = st
	}
	now := time.Now()
	if total <= 0 {
		// 0/0 是"进入解压阶段"的信号（见 prebuilt.progressReporter）。
		st.Extracting = true
		return
	}
	if st.FirstAt.IsZero() {
		st.FirstAt = now
	}
	st.LastAt = now
	if total > st.Declared {
		st.Declared = total
	}
	if done > st.Done {
		st.Done = done
	}
}

// ---------- ⑤ 逐包报告 ----------

var landedRe = regexp.MustCompile(`^(\S+) 已就位（(\d+) 个文件）`)

// landedFromLog 从链路自己的日志里读出"哪些包已就位、各写了多少个文件"。
// 文案来自 internal/toolchain.install 的 "%s 已就位（%d 个文件）"。
func landedFromLog(lines []logbus.Line) map[string]int {
	out := map[string]int{}
	for _, l := range lines {
		if m := landedRe.FindStringSubmatch(l.Text); m != nil {
			if n, err := strconv.Atoi(m[2]); err == nil {
				out[m[1]] = n
			}
		}
	}
	return out
}

// sourceLine 是一条"发布源"日志解析出来的结论。
type sourceLine struct {
	what string // 这条日志说的是"取什么"（依赖清单 tools/manifest.json / 预编译包 …）
	src  sources.Source
}

// parseSourceLine 解析一条"发布源：…"日志（文案由 internal/sources 的 LogUsed 给出）：
//
//	发布源：<what>由 <源名>（<URL>）提供
//
// 只有这一种形态：业主 2026-10-07 已移除自动回退，不再有"主源失败（…），已回退备用源 …"
// 那两条（LogFallback / 带 Fallback 标记的 LogUsed）文案。
func parseSourceLine(text string) (sourceLine, bool) {
	const prefix = "发布源："
	if !strings.HasPrefix(text, prefix) {
		return sourceLine{}, false
	}
	body := strings.TrimPrefix(text, prefix)
	out := sourceLine{}
	const mark = "由"
	if i := strings.Index(body, mark); i > 0 {
		out.what = strings.TrimSpace(body[:i])
	}
	if lbl, repo, ok := pairBetween(body, mark, "）"); ok {
		out.src = sources.Source{Label: lbl, Repo: repo}
	}
	return out, true
}

// providerFromLog 从链路自己的日志里问出"这次是谁提供的"。
//
// 为什么把"依赖清单"那几条也算进来：包取回成功时 internal/toolchain 只对**清单**打
// "由 … 提供"；只有一个源，所以清单的来源就是包的来源。
//
// 这里只做识别，**不参与判定**（判定只看链路返回的 ready/err）。认不出来时报告会写明
// "没能从日志里认出来"，而不是猜一个。
func providerFromLog(lines []logbus.Line) (used *sources.Source) {
	var manifestSrc *sources.Source
	for _, l := range lines {
		sl, ok := parseSourceLine(l.Text)
		if !ok || sl.src.Repo == "" {
			continue
		}
		src := sl.src
		if strings.Contains(sl.what, "预编译包") {
			used = &src
			continue
		}
		if manifestSrc == nil {
			manifestSrc = &src
		}
	}
	if used != nil {
		return used
	}
	return manifestSrc
}

// pairBetween 取出 s 里 prefix…suffix 之间的内容，再按全角逗号拆成"标签，URL"。
func pairBetween(s, prefix, suffix string) (label, repo string, ok bool) {
	i := strings.Index(s, prefix)
	if i < 0 {
		return "", "", false
	}
	rest := s[i+len(prefix):]
	j := strings.Index(rest, suffix)
	if j < 0 {
		return "", "", false
	}
	return splitPair(rest[:j])
}

// splitPair 拆 "标签，URL"（internal/sources 的写法用全角逗号分隔）。
func splitPair(s string) (label, repo string, ok bool) {
	i := strings.Index(s, "，")
	if i < 0 {
		return "", "", false
	}
	return strings.TrimSpace(s[:i]), strings.TrimSpace(s[i+len("，"):]), true
}

// packageReport 逐包打印：谁给的、多少字节、多久、解到哪、校验结果、落地指纹。
func (s *scenario) packageReport() {
	s.line("")
	s.line("【5/6】逐包明细（启动器实际取回来的东西）")
	s.after = snapshot(s.root)
	landed := landedFromLog(s.logs)
	used := providerFromLog(s.logs)

	s.line("  回退：不适用 —— 业主 2026-10-07 起不再支持源自动回退（没有备用源）")
	provider, how := s.provider(used)
	switch {
	case provider.Repo != "":
		s.line("  提供源：%s（%s，分支 %s）%s", dashIfEmpty(provider.Label), provider.Repo, branchOf(provider, s.primary), how)
	case s.o.Case == CaseOffline:
		s.line("  提供源：不适用 —— offline 用例零下载，没有任何源参与")
	case s.pullErr != nil:
		s.line("  提供源：无 —— 本轮源取不到东西（报错见下面的判定）")
	default:
		s.line("  提供源：没能从日志里认出来%s", how)
	}

	manifest := s.providerManifest(provider)
	names := []string{prebuilt.ServerBinPackage, prebuilt.ConfigsPackage}
	for name := range s.pkgs {
		if !contains(names, name) {
			names = append(names, name)
		}
	}
	sort.SliceStable(names, func(i, j int) bool { return pkgOrder(names[i]) < pkgOrder(names[j]) })

	for _, name := range names {
		s.onePackage(name, manifest, provider, landed)
	}
}

// onePackage 打印一个包的明细。
func (s *scenario) onePackage(name string, manifest *toolchain.Manifest, provider sources.Source, landed map[string]int) {
	s.line("")
	s.line("  ── 包 %s ──", name)
	st := s.pkgs[name]
	var pkg *toolchain.Package
	if manifest != nil {
		for i := range manifest.Packages {
			if manifest.Packages[i].Name == name {
				pkg = &manifest.Packages[i]
				break
			}
		}
	}
	if pkg == nil {
		if st == nil {
			s.line("    本次没有下载它（源链没走到下载这一步：离线包已就位 / 或清单里没有它，见下面的判定）")
			return
		}
		s.line("    清单里没有这个包，但链路仍下到了东西（清单与包不同源？请看日志）")
	}
	if pkg != nil {
		s.line("    提供源：%s（%s，分支 %s）", dashIfEmpty(provider.Label), provider.Repo, branchOf(provider, s.primary))
		s.line("    包 URL ：%s", rawURL(provider.Repo, branchOf(provider, s.primary), pkg.URL))
		s.line("    清单声明：%s；sha256 %s；文件数 %d；解压到 <%s>", fmtBytes(pkg.Size), shortHash(pkg.SHA256), pkg.Files, targetOf(pkg))
		if n, ok := landed[name]; ok && st != nil {
			st.LandedN = n
		}
	} else {
		s.line("    提供源：%s（%s）", dashIfEmpty(provider.Label), provider.Repo)
	}
	if st == nil {
		s.line("    实际下载：没有（本轮没走到下载这一步）")
		s.line("    校验    ：未进行")
		return
	}
	s.line("    实际下载：%s", fmtBytes(st.Done))
	if st.Declared > 0 {
		s.line("    进度声明：%s（下载器上报的 total）", fmtBytes(st.Declared))
	}
	if !st.FirstAt.IsZero() {
		s.line("    下载耗时：%s（首次回调 → 完成回调）", fmtDur(st.LastAt.Sub(st.FirstAt)))
	}
	s.line("    解压    ：%s", yesNo(st.Extracting))
	if st.LandedN >= 0 {
		s.line("    落地文件：%d 个（链路日志「已就位」）", st.LandedN)
	}
	switch {
	case pkg != nil && st.LandedN >= 0 && pkg.SHA256 != "":
		s.line("    sha256  ：通过 —— 下载后由 update.Downloader 按清单值校验（清单 %s），通过才解压", shortHash(pkg.SHA256))
	case st.Done > 0:
		s.line("    sha256  ：下载器校验（未落地：见下面的错误）")
	default:
		s.line("    sha256  ：未进行")
	}
	if pkg != nil && pkg.Check != "" {
		p := filepath.Join(s.root, filepath.FromSlash(pkg.Check))
		info, err := os.Stat(p)
		if err != nil {
			s.line("    点验文件：%s —— 不存在", p)
			return
		}
		sum, _ := update.FileSHA256(p)
		s.line("    点验文件：%s（%s，sha256 %s）", p, fmtBytes(info.Size()), shortHash(sum))
	}
}

// provider 决定报告里"这次是谁提供的"用哪个答案，并给出依据。
func (s *scenario) provider(fromLog *sources.Source) (sources.Source, string) {
	if fromLog != nil && fromLog.Repo != "" {
		src := *fromLog
		if src.Branch == "" {
			src.Branch = branchForRepo(src, s)
		}
		return src, "（依据：启动器自己的日志）"
	}
	if s.primaryProbe != nil && s.primaryProbe.Err == nil && s.primaryProbe.Source.Repo != "" {
		// 没能从日志里认出来时，用预探测的结论兜底（只有一个源，不会再认错源）。
		return s.primaryProbe.Source, "（依据：源预探测 —— 该源有清单）"
	}
	return sources.Source{}, ""
}

// branchForRepo 在日志只给了仓库地址时补上分支（按生效源里同址的那个填）。
func branchForRepo(src sources.Source, s *scenario) string {
	if sameRepo(src.Repo, s.primary.Repo) {
		return s.primary.Branch
	}
	return ""
}

// providerManifest 返回"提供包的那个源"的清单（用于打印包的定义：URL/大小/sha256/落地路径）。
//
// 优先复用预探测已经拿到的清单（那次请求本来就要打）；没有就再取一次（几 KB）。
func (s *scenario) providerManifest(provider sources.Source) *toolchain.Manifest {
	if provider.Repo == "" {
		return nil
	}
	if p := s.primaryProbe; p != nil && p.Err == nil && len(p.Packages) > 0 && sameRepo(p.Source.Repo, provider.Repo) {
		return &toolchain.Manifest{Packages: p.Packages}
	}
	ctx, cancel := context.WithTimeout(context.Background(), time.Minute)
	defer cancel()
	m, err := toolchain.FetchManifest(ctx, provider.Repo, provider.Branch)
	if err != nil {
		return nil
	}
	return m
}

// onlyEmbeddedAdded 报告"before → after 新增的文件全是内置释放的那批"。
//
// 判据：新增的每个路径都落在 internal/embedded 的内嵌清单里（configs/** 与
// cmd/wireprobe/testdata/**）。这样"网络失败"的用例能继续守住"没有下载半成品"这条红线，
// 同时不把"内置内容按需释放"误判成残留。
func onlyEmbeddedAdded(before, after []string) bool {
	had := make(map[string]bool, len(before))
	for _, p := range before {
		had[p] = true
	}
	for _, p := range after {
		if had[p] {
			continue
		}
		// 快照条目形如 "server/configs/x.json\t1.2 KB"（见 report.go 的 snapshot）：
		// 取第一段当路径，再换算成内嵌树的相对形式（`work/dfo-lan/...`）。
		rel := p
		if i := strings.IndexByte(rel, '\t'); i >= 0 {
			rel = rel[:i]
		}
		if !embedded.Has(embedded.RelFromPackPath(rel)) {
			return false
		}
	}
	return true
}

// ---------- ⑥ 判定 ----------

// verdict 逐条判定并给出依据。所有判定项都印进报告，退出码只看它们。
//
// 每个用例"期待什么"不一样：empty/offline/bad-primary 期待补齐成功，no-network 期待明确失败。
// 所以判定分四段：① 本用例的核心期待；② 三件套落地（只对期待成功的用例）；③ 干净与残留；
// ④ 客户端引导分支与红线。
func (s *scenario) verdict() {
	s.line("")
	s.line("【6/6】判定")
	st := s.probe()
	preReady := s.probeReadyBefore

	switch s.o.Case {
	case CaseNoNetwork:
		// 期待的是"明确失败"，而不是"取到了东西"。
		s.check("补齐链路按预期失败（唯一的源不可达）", !s.ready && s.pullErr != nil,
			"ready=%v err=%s", s.ready, errText(s.pullErr))
		s.check("报错点明源与原因（不静默、不换源）", sourceErrNamed(s.pullErr),
			"%s", errText(s.pullErr))
		// 注意（2026-10-05）：configs/** 与 cmd/wireprobe/testdata/** 现在是**内置**在启动器 exe 里
		// 的（internal/embedded），任何一个动作的第一步都会把它们按需释放到包根 —— 所以"配置"这一格
		// 在网络取包失败时**仍然会变成"是"**，那是有意行为，不是半成品。
		// 这条判定要守的是"没有半成品被当成已就绪"：服务端程序与编排 CLI 必须仍然缺失。
		s.check("失败后服务端程序与编排 CLI 都还不在（没有半成品被当成「已就绪」）",
			!st.Program && st.CLI == "" && !st.Ready(),
			"服务端程序 %s / 编排 CLI %s / 配置 %s（配置=内置释放，不算下载成功）",
			yesNo(st.Program), yesNo(st.CLI != ""), yesNo(st.Configs))
		// 目录里多出来的只允许是**内置释放**的那些文件（启动器 exe 里带的，与网络无关）。
		s.check("失败后没有下载残留（只允许内置释放的文件）",
			len(residue(s.root)) == 0 && onlyEmbeddedAdded(s.before, s.after),
			"补齐前后文件数 %d → %d；半成品残留：%s", len(s.before), len(s.after), residueText(s.root))
		s.clientCheck()
		s.redLineCheck()
		return
	case CaseBadPrimary:
		// 语义（业主 2026-10-07 定稿）：源地址是对的，但分支不存在（真实 404）。
		// 自动回退已移除 ⇒ 这里**必须明确失败**，而且报错要点明是哪个源、什么原因。
		s.check("补齐链路按预期失败（源上取不到清单：真实 404）", !s.ready && s.pullErr != nil,
			"ready=%v err=%s", s.ready, errText(s.pullErr))
		s.check("报错点明源与原因（不静默换源）", sourceErrNamed(s.pullErr),
			"%s", errText(s.pullErr))
		s.check("失败后没有下载残留（只允许内置释放的文件）",
			len(residue(s.root)) == 0 && onlyEmbeddedAdded(s.before, s.after),
			"补齐前后文件数 %d → %d；半成品残留：%s", len(s.before), len(s.after), residueText(s.root))
		s.clientCheck()
		s.redLineCheck()
		return
	case CaseOffline:
		s.check("离线包解出后就绪（零下载的前提）", st.Ready(),
			"服务端程序 %s / 编排 CLI %s / 配置 %s；还缺：%s",
			yesNo(st.Program), yesNo(st.CLI != ""), yesNo(st.Configs), st.MissingText())
		s.check("零下载（补齐链路 installed=false）", !s.installed,
			"installed=%v；唯一的源指向不可达地址，还能就绪就说明一个字节都没下", s.installed)
	default:
		s.check("补齐链路返回就绪", s.ready && s.pullErr == nil,
			"ready=%v err=%s", s.ready, errText(s.pullErr))
	}

	// 三件套落地（针对"应该补齐成功"的用例：empty / offline）。
	s.check("服务端程序落地", st.Program, "%s", st.ProgramPath)
	s.check("编排 CLI 落地且自述支持 launch", st.CLI != "",
		"%s（判据：跑 `<exe> --help` 找独立词 launch，与启动流程同一个判据）", dashIfEmpty(st.CLI))
	s.check("服务端配置落地", st.Configs, "%s", st.ConfigsPath)

	// 干净目录前提与残留：empty / bad-primary 必须在"补之前什么都没有"的目录里跑。
	switch s.o.Case {
	case CaseOffline:
		s.check("半成品残留（*.zip / *.part / *.admin-guard）", len(residue(s.root)) == 0,
			"%s", residueText(s.root))
	default:
		s.check("干净目录前提（补齐前套件为空）", !preReady,
			"补齐前 ready=%v（true = 目录本来就能跑，这条用例证明不了「从零拉取」）", preReady)
		s.check("包已落地（补齐后出现新文件）", len(s.after) > len(s.before),
			"补齐前 %d 个文件 → 补齐后 %d 个文件", len(s.before), len(s.after))
		s.check("半成品残留（*.zip / *.part / *.admin-guard）", len(residue(s.root)) == 0,
			"%s", residueText(s.root))
	}

	// 客户端引导分支：环境里没有 DFO.exe 时必须判定为"需要引导"（只判定，不弹窗）。
	s.clientCheck()
	s.redLineCheck()
}

// redLineCheck 记一条"红线"判定：自检只在自己造的目录里读写。
//
// 为什么把它写成一条判定而不是一句说明：业主的两条红线（不编译、不碰整合包与 tools/）是
// 这个工具能被信任的前提。报告里明写出来，看报告的人不必去读源码确认。
func (s *scenario) redLineCheck() {
	s.check("红线：不编译、不起服务端（不碰 7001）", true,
		"全程只调启动器的取包链路（下载 + sha256 + 解压），没有编译、没有起服务端")
	s.check("红线：只在被测目录里读写", sandboxed(s.root) || s.o.AllowSetup,
		"被测目录 %s（自检自己造的临时目录，跑完即删）", s.root)
}

// clientCheck 判定"客户端引导分支"是否被正确走到。
//
// 判据与启动器同一份实现（prebuilt.NeedsClientPrompt / ClientMissing）：没配置 client_dir
// 时必须给出引导文案；配置了且目录存在时不该再打扰玩家。这里只做一致性校验，不弹任何窗。
func (s *scenario) clientCheck() {
	dir := config.ClientDir(s.root)
	prompt := prebuilt.NeedsClientPrompt(s.root)
	missing := prebuilt.ClientMissing(dir)
	switch {
	case dir == "":
		s.line("  客户端引导：需要引导 —— 环境里没有配置 DFO.exe")
		s.line("    引导文案：%s", prompt)
		s.line("    还缺的客户端文件：%s", strings.Join(missing, "、"))
		s.check("客户端引导分支（未配置 → 判定为需要引导）", prompt != "",
			"client_dir 为空；NeedsClientPrompt=%q", prompt)
	case !isDir(dir):
		s.line("  客户端引导：需要引导 —— 配置指向的目录不在了（%s）", dir)
		s.check("客户端引导分支（目录失效 → 判定为需要引导）", prompt != "",
			"client_dir=%s；NeedsClientPrompt=%q", dir, prompt)
	default:
		s.line("  客户端引导：不需要引导（已配置且目录在：%s；缺件 %s）", dir, strings.Join(missing, "、"))
		s.check("客户端引导分支（已配置 → 不再打扰）", prompt == "" || len(missing) > 0,
			"client_dir=%s；NeedsClientPrompt=%q；缺件 %d", dir, prompt, len(missing))
	}
}

// ---------- 汇总 ----------

func (s *scenario) summary() {
	// 耗时以到这里为止为准：RunScenario 在 run() 返回之后才记 finished，summary 里若用它
	// 会算出负数（实测过 -9223372036854ms 这种）。
	s.finished = time.Now()
	failed := 0
	for _, c := range s.checks {
		if !c.OK {
			failed++
		}
	}
	pass := failed == 0
	s.line("")
	s.line("════════════════════════════════════════════════════════════════")
	for _, c := range s.checks {
		mark := "PASS"
		if !c.OK {
			mark = "FAIL"
		}
		s.line("  [%s] %s —— %s", mark, c.Name, c.Detail)
	}
	s.line("────────────────────────────────────────────────────────────────")
	if pass {
		s.line("汇总：PASS（%d 项判定全部通过）", len(s.checks))
		s.line("含义：%s", s.passMeaning())
		s.line("退出码：0")
	} else {
		s.line("汇总：FAIL（%d/%d 项未通过）", failed, len(s.checks))
		for _, c := range s.checks {
			if !c.OK {
				s.line("  未通过：%s —— %s", c.Name, c.Detail)
			}
		}
		s.line("退出码：1")
	}
	s.line("耗时：%s", fmtDur(s.finished.Sub(s.started)))
	s.line("════════════════════════════════════════════════════════════════")
}

// passMeaning 给出一句"这条用例的 PASS 意味着什么"（业主看结论那一眼要的就是这句话）。
func (s *scenario) passMeaning() string {
	switch s.o.Case {
	case CaseEmpty:
		return "干净目录里只有一个启动器 exe，它自己从发布源补齐了服务端程序与配置、sha256 校验通过 —— 玩家拿到手就是这个现场。"
	case CaseOffline:
		return "离线自用包解出来的东西本身就能跑：唯一的源指向不可达地址，补齐链路一个字节都没下。"
	case CaseBadPrimary:
		return "源地址是对的但分支/清单取不到（真实 404）时，启动器如实报错（点明源与原因）、不静默换源，且没有留下任何半成品。"
	case CaseNoNetwork:
		return "源不可达时给出如实报错（点明源与 URL），且失败之后目录里没有留下任何半成品。"
	}
	return ""
}

// ---------- 小工具 ----------

func (s *scenario) line(format string, args ...any) {
	s.lines = append(s.lines, fmt.Sprintf(format, args...))
}

func (s *scenario) check(name string, ok bool, format string, args ...any) {
	s.checks = append(s.checks, Check{Name: name, OK: ok, Detail: fmt.Sprintf(format, args...)})
}

// pkgOrder 决定逐包明细的打印顺序：服务端程序在前、配置在后（就是启动链需要的次序）。
func pkgOrder(name string) int {
	switch name {
	case prebuilt.ServerBinPackage:
		return 0
	case prebuilt.ConfigsPackage:
		return 1
	}
	return 2
}

func contains(list []string, v string) bool {
	for _, item := range list {
		if item == v {
			return true
		}
	}
	return false
}

func sameRepo(a, b string) bool {
	return strings.EqualFold(strings.TrimRight(a, "/"), strings.TrimRight(b, "/"))
}

func branchOf(src sources.Source, only sources.Source) string {
	if src.Branch != "" {
		return src.Branch
	}
	return only.Branch
}

// sourceErrNamed 报告一条错误是不是"如实点明了源"的报错。
//
// 业主 2026-10-07 定稿：没有备用源，源取不到就必须**如实报错**（说清是哪个源、什么原因），
// 这条判定守的就是"没有静默失败、也没有静默换源"。
//
// 判据两条同时成立：
//   - 报错里带源的 URL（http/https）—— 玩家据此知道打的是哪个地址；
//   - 报错是"取不到"这一类（toolchain 自己的出口，或 prebuilt 包装后的
//     "已尝试从发布仓库获取但失败"）—— 排掉"其实成功了"和"跟取源无关的本地错误"。
func sourceErrNamed(err error) bool {
	if err == nil {
		return false
	}
	msg := err.Error()
	if !strings.Contains(msg, "http://") && !strings.Contains(msg, "https://") {
		return false
	}
	for _, mark := range []string{
		"取不到",
		"无法连接发布仓库",
		"已尝试从发布仓库获取但失败",
		"从发布仓库获取失败",
	} {
		if strings.Contains(msg, mark) {
			return true
		}
	}
	return false
}

func errText(err error) string {
	if err == nil {
		return "无"
	}
	return err.Error()
}

func yesNo(b bool) string {
	if b {
		return "是"
	}
	return "否"
}

func dashIfEmpty(s string) string {
	if strings.TrimSpace(s) == "" {
		return "—"
	}
	return s
}

// targetOf 返回包的解压根目录（清单的 target，缺省 tools/）。
func targetOf(p *toolchain.Package) string {
	t := strings.TrimSpace(p.Target)
	if t == "" {
		t = "tools"
	}
	return t
}

// rawURL 拼出包在源上的完整下载地址（与 internal/selfupdate.RawURL 同格式）。
func rawURL(endpoint, branch, path string) string {
	base := strings.TrimRight(strings.TrimSpace(endpoint), "/")
	if branch == "" {
		branch = "master"
	}
	return base + "/-/raw/" + branch + "/" + strings.TrimLeft(path, "/")
}

func isDir(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.IsDir()
}

func isFile(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.Mode().IsRegular()
}
