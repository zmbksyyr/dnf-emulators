// Package pvfprep 维护"内层 PVF"（Script.inner.pvf）这份本地构建产物。
//
// 背景（2026-10-01 PVF 直读模式）：服务端不再读导出的 JSON 目录，改为直读客户端同源的脚本
// 数据。但服务端读的是**已解密的内层归档**（`client-build/Script.inner.pvf`），而不是客户端
// 那份加密的 `Script.pvf` —— 解密由上游 `scripts/prepare_inner_pvf.py` 完成。
//
// 问题：`configs/pvf-default.json` 的 `DFO_PVF_ARCHIVE` 指向内层归档，而该文件：
//   - 是本地构建产物（`.gitignore` 忽略），**不会随包发布**；
//   - 上游**没有任何自动生成入口**（`prepare_inner_pvf.py` 是纯手工 CLI，全仓零调用方）。
//
// ⇒ 玩家机器上默认模式必然以 "open inner PVF" 失败。
//
// 本包补上这个缺口，并且**不是**简单的"没有就生成"：内层归档的正确性由客户端**三件套**共同
// 决定 —— 解包密钥来自 `DFO.exe`（内嵌 RSA 私钥 + AES key）与 `sk.dat`（密文），解包对象是
// `Script.pvf`。任意一件变化都会解出不同的内层归档。所以门禁键是三者指纹的组合，
// 而不是只看 `Script.pvf`（见 EnsureInnerPVF 的四态表）。
//
// 与 serverbuild 的分工：serverbuild 负责"编服务端 exe"，本包负责"备服务端的输入数据"。
package pvfprep

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strings"
	"time"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/proc"
)

// ModuleRel 是服务端 Go 模块根目录（相对整合包根）；上游 prepare 脚本就在这里。
const ModuleRel = "work/dfo-lan"


// ManifestFormat 是上游 manifest 的 format 字段值；不匹配即视为不可信（需重建）。
const ManifestFormat = "dfo_20260901_inner"

// ClientInputs 是决定内层归档内容的客户端三件套（顺序即上游脚本的读取顺序）。
var ClientInputs = []string{"DFO.exe", "sk.dat", "Script.pvf"}

// Fingerprint 是单个文件的指纹（与上游 manifest 的字段名逐字对齐）。
type Fingerprint struct {
	Path   string `json:"path"`
	Size   int64  `json:"size"`
	SHA256 string `json:"sha256"`
}

// Manifest 镜像上游 `prepare_inner_pvf.py` 写出的清单结构。
//
// 只新增 `cache` 字段（本包自用，记录上次认可的客户端三件套三元组，用于快路径）；
// 上游读这个文件时只认它自己写的键，多出的字段不影响它（它是先写后读、不做严格校验）。
type Manifest struct {
	Format    string      `json:"format"`
	Decoder   string      `json:"decoder"`
	ClientExe Fingerprint `json:"client_exe"`
	SkDat     Fingerprint `json:"sk_dat"`
	Outer     Fingerprint `json:"outer"` // 客户端 Script.pvf
	Inner     Fingerprint `json:"inner"` // 产出
	// Cache 是本包追加的快路径判据：上次生成时客户端三件套的 (size, mtime_ns)。
	Cache []InputState `json:"cache,omitempty"`
}

// InputState 是一个客户端输入文件的"廉价"状态（不读内容即可比对）。
type InputState struct {
	Name    string `json:"name"`
	Size    int64  `json:"size"`
	MtimeNS int64  `json:"mtime_ns"`
}

// Result 描述一次 EnsureInnerPVF 的判定结果。
type Result struct {
	Generated bool          // 是否真的跑了生成流程
	Reason    string        // 人读的原因（用于日志/体检展示）
	Elapsed   time.Duration // 生成耗时（未生成时为 0）
}

// Inputs 是三件套的绝对路径。
type Inputs struct {
	ClientDir string
	Exe       string
	SkDat     string
	Script    string
}

// ClientInputs 返回给定客户端目录下的三件套路径。
func ClientInputsFor(clientDir string) Inputs {
	return Inputs{
		ClientDir: clientDir,
		Exe:       filepath.Join(clientDir, "DFO.exe"),
		SkDat:     filepath.Join(clientDir, "sk.dat"),
		Script:    filepath.Join(clientDir, "Script.pvf"),
	}
}

// Missing 返回三件套中缺失的文件名（空切片表示齐全）。
func (in Inputs) Missing() []string {
	var missing []string
	for _, p := range []string{in.Exe, in.SkDat, in.Script} {
		if !isFile(p) {
			missing = append(missing, filepath.Base(p))
		}
	}
	return missing
}

// InnerPVFPath 返回内层归档的默认落地路径（相对整合包根）。
//
// 为什么不放在客户端目录里：上游脚本**硬性拒绝**把输出写进客户端目录
// （`check_destination`），因为客户端目录是只读输入源；同时服务端 profile 需要一个
// 稳定的绝对路径。`server/work/client-build/` 是既有约定（`.gitignore` 已忽略整目录）。
func InnerPVFPath(root string) string {
	return filepath.Join(root, "server", "work", "client-build", "Script.inner.pvf")
}

// ManifestPath 返回清单文件的默认路径（与内层归档同目录）。
func ManifestPath(root string) string {
	return filepath.Join(root, "server", "work", "client-build", "Script.inner.manifest.json")
}


// EnsureInnerPVF 是四态门禁：保证盘上的内层归档与当前客户端三件套一致。
//
// 判定表（严格按此顺序）：
//
//	盘上 inner | manifest | client 三件套指纹相等 | 动作
//	无         | —        | —                    | 生成
//	有         | 无       | —                    | 重建（无法证明它对应哪个客户端，不可信）
//	有         | 有       | 相等                 | 复用（不动）
//	有         | 有       | 不等                 | 重建（客户端已变）
//
// 快慢两路：先比 (size, mtime_ns) 三元组（0.1s 级），全等才进一步比 sha256（760 MB，
// 秒级）。只有三元组变化时才做全量哈希，避免每次开游戏都白读 760 MB。
//
// 三件套不齐时返回错误（无法生成，属硬边界，不做兜底）。
func EnsureInnerPVF(ctx context.Context, root, clientDir string, log *logbus.Bus) (Result, error) {
	in := ClientInputsFor(clientDir)
	if missing := in.Missing(); len(missing) > 0 {
		return Result{}, fmt.Errorf("客户端缺少 %s，无法生成内层 PVF（需 DFO.exe + sk.dat + Script.pvf 三件套）",
			strings.Join(missing, "、"))
	}

	innerPath := InnerPVFPath(root)
	manifestPath := ManifestPath(root)
	innerExists := isFile(innerPath)

	mf, mfErr := LoadManifest(manifestPath)

	// 判定是否需要重建（全部为只读操作）。
	needsBuild, reason := decide(in, innerPath, mf, mfErr, innerExists)
	if !needsBuild {
		return Result{Generated: false, Reason: reason}, nil
	}

	// 重建前先把旧件轮换掉：上游脚本用 os.link 做**原子发布**，前提是目标不存在；
	// 又因为硬链接不能覆盖，我们不改上游语义（加 --force 会破坏原子性），改由这里轮换。
	stale := rotateStale(innerPath, manifestPath)
	if stale != "" && log != nil {
		log.Info("内层 PVF 需要重建（%s）；旧件已备份为 %s", reason, filepath.Base(stale))
	}

	if log != nil {
		log.Info("正在从客户端 Script.pvf 生成内层 PVF（约 760 MB，请稍候）…")
	}
	start := time.Now()
	produced, err := runPrepare(ctx, root, in, innerPath, manifestPath)
	if err != nil {
		return Result{}, err
	}
	elapsed := time.Since(start)
	if log != nil {
		log.Info("内层 PVF 已由 dfolauncher prepare-inner-pvf 生成（不依赖 Python）")
	}

	// 回填快路径缓存并复核产物哈希（与上游写的 inner.sha256 交叉验证）。
	states, err := captureStates(in)
	if err == nil {
		produced.Cache = states
		_ = SaveManifest(manifestPath, produced)
	}
	if produced.Inner.SHA256 != "" {
		if got, herr := HashFile(innerPath); herr == nil && got != produced.Inner.SHA256 {
			return Result{}, fmt.Errorf("生成的内层 PVF 哈希不符：期望 %s，实际 %s",
				shortHash(produced.Inner.SHA256), shortHash(got))
		}
	}

	return Result{Generated: true, Reason: reason, Elapsed: elapsed}, nil
}

// decide 返回是否需要重建，以及原因。
func decide(in Inputs, innerPath string, mf Manifest, mfErr error, innerExists bool) (bool, string) {
	if !innerExists {
		return true, "内层 PVF 不存在"
	}
	if mfErr != nil {
		return true, "缺少或无法解析清单，旧件不可信"
	}
	if mf.Format != ManifestFormat {
		return true, fmt.Sprintf("清单格式不符（%q）", mf.Format)
	}

	// 前置：先确认**盘上 inner 本身**与清单记录相符。这一步与客户端是否变化无关 ——
	// 即便三件套没动，inner 被截断/替换也必须重建（否则会拿着半截归档去起服）。
	//
	// 只比 size 不比 sha256：760 MB 的全量哈希是秒级开销，不能做成每次启动的常态。
	innerInfo, err := os.Stat(innerPath)
	if err != nil {
		return true, "内层 PVF 无法读取"
	}
	if innerInfo.Size() != mf.Inner.Size {
		return true, fmt.Sprintf("内层 PVF 大小不符（盘上 %d，清单 %d）", innerInfo.Size(), mf.Inner.Size)
	}

	// 快路径：三件套三元组全等 ⇒ 直接复用（省掉 760 MB 级的三次哈希）。
	if len(mf.Cache) == len(ClientInputs) && statesMatch(in, mf.Cache) {
		return false, "客户端与内层 PVF 均未变化，复用现有产物"
	}

	// 慢路径：三元组变了，做全量 sha256 比对三件套与清单记录。
	exe, e1 := HashFile(in.Exe)
	sk, e2 := HashFile(in.SkDat)
	scr, e3 := HashFile(in.Script)
	if e1 != nil || e2 != nil || e3 != nil {
		return true, "无法读取客户端文件指纹，按需重建"
	}
	if exe == mf.ClientExe.SHA256 && sk == mf.SkDat.SHA256 && scr == mf.Outer.SHA256 {
		return false, "客户端指纹与清单一致，复用现有产物"
	}
	return true, "客户端 DFO.exe/sk.dat/Script.pvf 已变化"
}

// statesMatch 比对当前三件套的三元组与缓存的记录。
func statesMatch(in Inputs, cached []InputState) bool {
	cur, err := captureStates(in)
	if err != nil {
		return false
	}
	if len(cur) != len(cached) {
		return false
	}
	for i := range cur {
		if cur[i] != cached[i] {
			return false
		}
	}
	return true
}

// captureStates 采集三件套的 (size, mtime_ns)。
func captureStates(in Inputs) ([]InputState, error) {
	out := make([]InputState, 0, len(ClientInputs))
	for _, name := range ClientInputs {
		p := filepath.Join(in.ClientDir, name)
		info, err := os.Stat(p)
		if err != nil {
			return nil, err
		}
		out = append(out, InputState{Name: name, Size: info.Size(), MtimeNS: info.ModTime().UnixNano()})
	}
	return out, nil
}

// runPrepare 调用上游 prepare_inner_pvf.py 生成内层归档，并解析它打印的清单。
// runPrepare 生成内层 PVF（唯一实现：服务端的 Go 生成器）。
//
// 引擎（2026-10-05 业主决策"最小预装环境、没有 python、不留回退"）：只用
// `server/work/dfo-lan/bin/dfolauncher prepare-inner-pvf`。以前这里是"优先 Go、回退上游 Python 脚本"，
// 回退路径已删除 —— 找不到 CLI、不支持该子命令、或执行失败，一律**明确报错**让玩家去更新服务端程序，
// 不再偷偷退回 Python（那会让"这台机器到底需不需要 Python"变得不可知）。
// 产物与 Python 版逐字节一致（真实 760 MB 客户端验收过：同 sha256、fc /b 无差异、清单逐字符相同）。
func runPrepare(ctx context.Context, root string, in Inputs, innerPath, manifestPath string) (Manifest, error) {
	if err := os.MkdirAll(filepath.Dir(innerPath), 0o755); err != nil {
		return Manifest{}, fmt.Errorf("无法创建输出目录：%w", err)
	}
	exe, ok := goPreparerFor(root)
	if !ok {
		return Manifest{}, fmt.Errorf("缺少内层 PVF 生成器：%s 不存在、或该版本不支持 prepare-inner-pvf 子命令；"+
			"请更新服务端程序（启动器「更新」页，或发布仓库的 server-bin 预编译包）",
			PreparerCandidates(root)[0])
	}
	mf, err := runPrepareGo(ctx, exe, root, in, manifestPath)
	if err != nil {
		return Manifest{}, err
	}
	return mf, nil
}

// PreparerCandidates 返回 Go 版内层 PVF 生成器的候选路径（按优先序）。
func PreparerCandidates(root string) []string {
	return []string{
		filepath.Join(root, "server", "work", "dfo-lan", "bin", "dfolauncher.exe"),
		filepath.Join(root, "server", "work", "dfo-lan", "bin", "dfolauncher"),
	}
}

// HelpSupportsSubcommand 判断 `--help` 输出里是否**以独立词元**出现该子命令。
//
// 用整词匹配（而不是字符串包含）：`prepare-inner-pvf-extra`、注释里的 `--prepare-inner-pvf`
// 都不算证据。与 internal/run 里探测会话编排子命令的口径一致。
func HelpSupportsSubcommand(help, sub string) bool {
	return proc.HelpNamesSubcommand(help, sub)
}

// goPreparerHelp 取回候选可执行文件的 --help 输出（合并 stdout+stderr：各版本 usage 落点不一）。
// 抽成包级变量便于单测替换 —— 测试里造不出真的 PE；实现见 internal/proc/subcommand.go。
var goPreparerHelp = func(exe string) string {
	help, _ := proc.HelpOutput(exe)
	return help
}

// goPreparerFor 返回可用的 Go 版生成器（存在 + 自述支持 prepare-inner-pvf）。
func goPreparerFor(root string) (string, bool) {
	for _, exe := range PreparerCandidates(root) {
		if !isFile(exe) {
			continue
		}
		if HelpSupportsSubcommand(goPreparerHelp(exe), "prepare-inner-pvf") {
			return exe, true
		}
	}
	return "", false
}

// runPrepareGo 调服务端自带的 Go 生成器；产物与清单位于标准路径，回读清单作为权威记录。
func runPrepareGo(ctx context.Context, exe, root string, in Inputs, manifestPath string) (Manifest, error) {
	cmd := proc.CommandContext(ctx, exe, "prepare-inner-pvf", "--root", root, "--client", in.ClientDir)
	cmd.Dir = root
	out, err := cmd.CombinedOutput()
	if err != nil {
		return Manifest{}, fmt.Errorf("dfolauncher prepare-inner-pvf 失败：%v\n%s", err, tailText(string(out)))
	}
	mf, mfErr := LoadManifest(manifestPath)
	if mfErr != nil {
		return Manifest{}, fmt.Errorf("Go 版生成后无法读取清单：%w", mfErr)
	}
	return mf, nil
}

// rotateStale 把已存在的产物改名成带时间戳的备份，返回被轮换的路径（无则空串）。
//
// 为什么不用删除：内层 PVF 是 760 MB 的产物、且生成过程可能失败；
// 万一新生成失败，玩家还能用回滚的旧件（虽然可能已过期）。
// 为什么必须轮换：上游脚本遇已存在输出会 `FileExistsError`，且它的原子发布依赖目标不存在。
func rotateStale(paths ...string) string {
	stamp := time.Now().Format("20060102-150405")
	var first string
	for _, p := range paths {
		if !isFile(p) {
			continue
		}
		target := p + ".stale-" + stamp
		// 若同一秒内已经轮换过一次，追加序号避免撞名。
		for i := 1; isFile(target); i++ {
			target = fmt.Sprintf("%s.stale-%s-%d", p, stamp, i)
		}
		if err := os.Rename(p, target); err != nil {
			continue
		}
		if first == "" {
			first = target
		}
	}
	return first
}

// LoadManifest 读取清单；文件不存在或格式错误都返回错误（调用方据此判"不可信"）。
func LoadManifest(path string) (Manifest, error) {
	data, err := os.ReadFile(path)
	if err != nil {
		return Manifest{}, err
	}
	var mf Manifest
	if err := json.Unmarshal(data, &mf); err != nil {
		return Manifest{}, err
	}
	if mf.Format == "" {
		return Manifest{}, fmt.Errorf("清单缺少 format 字段")
	}
	return mf, nil
}

// SaveManifest 原子写回清单（先写临时文件再改名）。
func SaveManifest(path string, mf Manifest) error {
	data, err := json.MarshalIndent(mf, "", "  ")
	if err != nil {
		return err
	}
	data = append(data, '\n')
	tmp := path + ".tmp"
	if err := os.WriteFile(tmp, data, 0o644); err != nil {
		return err
	}
	return os.Rename(tmp, path)
}

// StatFile 返回文件的大小（不读内容）。
func StatFile(path string) (Fingerprint, error) {
	info, err := os.Stat(path)
	if err != nil {
		return Fingerprint{}, err
	}
	return Fingerprint{Path: path, Size: info.Size()}, nil
}

// HashFile 计算文件的 SHA256（分块读取，避免整文件载入内存）。
func HashFile(path string) (string, error) {
	f, err := os.Open(path)
	if err != nil {
		return "", err
	}
	defer f.Close()
	h := sha256.New()
	if _, err := io.Copy(h, f); err != nil {
		return "", err
	}
	return hex.EncodeToString(h.Sum(nil)), nil
}

// Ready 报告内层归档与清单是否都已就位（不做内容校验，供快速判断用）。
func Ready(root string) bool {
	return isFile(InnerPVFPath(root)) && isFile(ManifestPath(root))
}

// ---- 内部小工具 ----

func isFile(path string) bool {
	info, err := os.Stat(path)
	return err == nil && !info.IsDir()
}

func shortHash(h string) string {
	if len(h) <= 12 {
		return h
	}
	return h[:12] + "…"
}

// tailText 只保留输出的最后若干行，避免把整段 traceback 灌进 UI。
func tailText(s string) string {
	lines := strings.Split(strings.TrimSpace(s), "\n")
	if len(lines) > 12 {
		lines = lines[len(lines)-12:]
	}
	return strings.Join(lines, "\n")
}
