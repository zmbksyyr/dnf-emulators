// Package check 实现"一键体检"（设计文档 §1.2 第 1 项、§5.3 check）。
//
// 覆盖：项目结构、配置路径、服务端程序与会话编排 CLI、存档就绪状态、
// 客户端目录与三件套（大小 / 可选 SHA256）、游戏网关端口（含占用进程识别）、运行权限。
//
// 历史：这里曾经还有 PostgreSQL 便携运行时、数据库端口、数据库账号密码三项 ——
// 业主 2026-10-05 决策「彻底移除 pgsql 支持」之后随之删除。
package check

import (
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strings"
	"time"

	"dfolauncher/internal/config"
	"dfolauncher/internal/envfix"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/modtool"
	"dfolauncher/internal/ports"
	"dfolauncher/internal/run"

	"golang.org/x/sys/windows"
)

// Level 是体检项级别。
type Level string

const (
	LevelOK    Level = "ok"
	LevelWarn  Level = "warn"
	LevelError Level = "error"
	LevelInfo  Level = "info"
)

// 端口约定（server/AGENTS.md §2）。
const GatewayPort = 7001

// Item 是一项体检结果。
type Item struct {
	ID     string `json:"id"`
	Name   string `json:"name"`
	Level  Level  `json:"level"`
	Value  string `json:"value"`
	Detail string `json:"detail,omitempty"`
}

// Result 是体检汇总。
type Result struct {
	Items     []Item `json:"items"`
	OK        int    `json:"ok"`
	Warn      int    `json:"warn"`
	Error     int    `json:"error"`
	Info      int    `json:"info"`
	ElapsedMS int64  `json:"elapsed_ms"`
	Deep      bool   `json:"deep"`
}

// Options 是体检参数。
type Options struct {
	RepoRoot string
	Deep     bool // 开启客户端大文件 SHA256 深度校验
}

// Run 执行体检；onItem 会在每一项完成时回调（可为 nil）。
func Run(opt Options, log *logbus.Bus, onItem func(Item)) Result {
	start := time.Now()
	res := Result{Deep: opt.Deep}
	emit := func(it Item) {
		res.Items = append(res.Items, it)
		switch it.Level {
		case LevelOK:
			res.OK++
		case LevelWarn:
			res.Warn++
		case LevelError:
			res.Error++
		default:
			res.Info++
		}
		if onItem != nil {
			onItem(it)
		}
		if log != nil {
			switch it.Level {
			case LevelOK:
				log.OK("%s：%s", it.Name, it.Value)
			case LevelWarn:
				log.Warn("%s：%s", it.Name, it.Value)
			case LevelError:
				log.Error("%s：%s", it.Name, it.Value)
			default:
				log.Info("%s：%s", it.Name, it.Value)
			}
		}
	}

	root := opt.RepoRoot
	if root == "" || !isDir(root) {
		emit(Item{"root", "整合包目录", LevelError, "无法确定",
			"启动器以**自身所在目录**作为整合包目录（不再去找别的整合包），但这个目录不可用。\n" +
				"处理：把启动器放到一个可写目录（例如桌面或新建文件夹）后再运行。"})
		res.ElapsedMS = time.Since(start).Milliseconds()
		return res
	}
	// 只发一个 exe 的全新目录：整合包目录**是对的**，只是服务端与配置还没补齐 —— 这是正常起点，
	// 不是错误（以前这里报"未找到项目根目录"，会让"只发一个 exe"的现场一上来就是红灯）。
	if !isDir(filepath.Join(root, "server")) {
		emit(Item{"root", "整合包目录", LevelWarn, "尚未补齐（首次运行会自动补齐）",
			"整合包目录：" + root + "（启动器所在目录，固定不可改）\n" +
				"点「开始游戏」（或首启的静默准备）会按发布仓库的清单把服务端程序与配置自动补齐，**不编译**。"})
		res.ElapsedMS = time.Since(start).Milliseconds()
		return res
	}
	emit(Item{"root", "整合包目录", LevelOK, root, ""})

	// ---------- 配置路径 ----------
	// 历史：这里曾经还有一项 PostgreSQL 便携运行时检查（tools/pg/pgsql/bin 下的
	// pg_ctl / initdb / postgres 三个可执行文件是否齐备）。业主 2026-10-05 决策
	// 「彻底移除 pgsql 支持」之后整合包不再需要便携 PG，那一项随之删除。

	// 配置里的路径是否在本机可用：整合包换机器/换盘后，local.json 常残留上一个位置的绝对
	// 路径（sqlite_path），服务端会在旧位置另开一个新库 —— 玩家看到的就是"角色没了"。
	if issues := envfix.Detect(root); len(issues) == 0 {
		emit(Item{"env.paths", "环境路径", LevelOK, "配置有效", ""})
	} else {
		emit(Item{"env.paths", "环境路径", LevelError, fmt.Sprintf("%d 处失效", len(issues)),
			envfix.Hint(issues)})
	}

	// ---------- 服务端 ----------
	lc, lcPath := loadLauncherConfig(root)
	if lcPath == "" {
		emit(Item{"server.config", "启动器配置", LevelWarn, "未配置",
			"缺少 server/launcher.local.json。启动器每次启动会自动补齐；也可运行整合包目录的「配置环境.cmd」生成。"})
	} else {
		emit(Item{"server.config", "启动器配置", LevelOK, relTo(root, lcPath), ""})
	}

	binRel := lc.ServerBinary
	if binRel == "" {
		binRel = config.DefaultServerBinary
	}
	if isFile(resolveServerPath(root, binRel)) {
		emit(Item{"server.binary", "服务端程序", LevelOK, binRel, ""})
	} else {
		// 盘上没有程序 ≠ 玩家要处理：启动流程会按发布仓库的清单把**预编译**程序取回来
		// （见 cmd/launcher 的 ensurePrebuiltServer → internal/prebuilt），**不在本机编译**。
		// 以前这项报 error，玩家看到红色的「缺失」就停在首页不敢点「开始游戏」—— 可这一步
		// 本来不需要他做任何事（同 innerPVFItem 的原则：不该"一上来就是红灯"）。
		// 真取不回来时，启动流程会给出具体错误，那才是需要玩家看到的信息。
		emit(Item{"server.binary", "服务端程序", LevelInfo, "开始游戏时自动获取（预编译）",
			"尚未就位（" + resolveServerPath(root, binRel) + "）：点「开始游戏」时会按发布仓库的清单" +
				"取回预编译程序（本机不编译、也不需要 Go 工具链），不需要手动处理。"})
	}

	// 共享 PVF 数据源：PVF 直读模式（2026-10-01 起为默认启动模式）下，服务端与客户端
	// **共用同一套 PVF**。要区分两件事：客户端的 Script.pvf 三件套（玩家自备，硬边界）
	// 与内层归档 Script.inner.pvf（本地构建产物，由 pvfprep 生成）。
	// 本项只做只读诊断、**不做生成**（体检也在启动前快速守卫里跑）；deep 时才做全量 SHA256。
	// 见 compat.go 的 innerPVFItem。
	emit(innerPVFItem(root, binRel, opt.Deep))

	// 配置兼容性：configs 中会让脚本追加的参数是否被当前服务端支持
	emit(compatCheckItem(root, resolveServerPath(root, binRel)))

	// 服务端程序：与上一行配对 —— 上一行说"哪里不匹配"，本行说"能不能取到匹配的新程序修好"
	emit(buildCheckItem(root, resolveServerPath(root, binRel)))

	// 启动配置里的**键**是否被当前会话编排程序认识（2026-10-06 01:54 现场：更新换了 configs/**、
	// 盘上的程序还是旧的，编排程序在加载 profile 时直接退出「Unknown profile key or invalid value: …」，
	// 而上面两项只看 exe -h 里的启动参数，看不见这些键）。判据=直接问程序本人，见 profile.go。
	emit(profileCheckItem(root))

	probeExe := filepath.Join(root, "server", "work", "dfo_probe_tools", "probe.exe")
	probeHint := "probe.exe 负责 WFP 回环隔离并启动客户端。"
	if !isFile(probeExe) {
		probeHint += "该文件是编译产物、可能未随整合包提供：点「一键修复」可从更新源补取；" +
			"若提示上游没有该文件，说明发布方尚未上传，请联系整合包提供者。"
	}
	emit(fileItem(root, "server.probe", "网络隔离探针", probeExe, LevelError, probeHint))

	// 会话编排 CLI：会话的启动（launch）与停止（stop）都交给服务端自带的 Go 程序
	// （server/work/dfo-lan/bin/dfolauncher），启动器本身不再依赖任何 Python 运行时。
	//
	// 这里复用 internal/run 的同一套能力探测（`--help` 整词匹配），因此不会出现"体检说能启动、
	// 启动却说不能用"：盘上那份常见的坏法是**旧构建**（只认 stop / check），启动时会直接失败。
	// 级别：缺失 / 过旧都只给 warn —— 程序通常由「更新」页或发布仓库的 server-bin 预编译包补上，
	// 不该一上来就是红灯，把还没下载程序的玩家挡在体检与启动守卫外面。
	orchExe, orchExists, orchSupports := orchestratorProbe(root, "launch")
	orchHint := "会话的启动与停止都由这个程序完成（启动器不再依赖 Python）。\n" +
		"处理：在启动器「更新」页点「强制编译服务端」（它会按源码把本地服务端与这个编排 CLI 一起编出来；\n" +
		"编译环境优先用整合包内随包的包文件、真缺的才按发布清单取回），或从发布仓库的 server-bin 预编译包取一份放到该路径。"
	switch {
	case orchSupports:
		emit(Item{"server.orchestrator", "会话编排 CLI", LevelOK, relTo(root, orchExe), ""})
	case orchExists:
		emit(Item{"server.orchestrator", "会话编排 CLI", LevelWarn, "版本过旧（不支持 launch）",
			"盘上这份 " + relTo(root, orchExe) + " 没能自述支持 launch 子命令" +
				"（旧构建只支持 stop / check；文件损坏或被安全软件拦下也是这样）：\n" + orchHint})
	default:
		emit(Item{"server.orchestrator", "会话编排 CLI", LevelWarn, "缺失",
			"未找到 " + relTo(root, orchExe) + "：\n" + orchHint})
	}

	// ---------- 存储 ----------
	// 端口先探（只探网关）：会话与收尾都按它判定。
	sts := ports.ProbeAll(GatewayPort)

	// 「存档」一行：说清存档是哪个库文件。业主 2026-10-05 决策「彻底移除 pgsql 支持」之后
	// 只剩内置 SQLite 这一档，没有可切换的启动环境 —— 这一项恒为 info（"当前是什么"，
	// 不是"哪里坏了"）。
	emit(Item{"storage.route", "存档", LevelInfo,
		config.DescribeStorageRoute(root),
		"存档是内置 SQLite 的一个库文件：不需要数据库进程，库与表结构由服务端首次连接时自己创建。\n" +
			"请勿手动删除它 —— 角色 / 背包 / 进度都在里面。"})

	// 存储就绪：只看活动档写实了没有（库文件本身可能还没被服务端创建，那不算未初始化）。
	if config.SQLitePathConfigured(root) {
		emit(Item{"storage.config", "存储初始化", LevelOK, "已就绪", ""})
	} else {
		emit(Item{"storage.config", "存储初始化", LevelInfo, "未初始化",
			"点「开始游戏」时启动器会自动落一份 local.json，库文件由服务端首次连接时创建。"})
	}
	// ---------- 客户端 ----------
	reqs := loadClientRequirements(root)
	clientDir := lc.ClientDir
	if clientDir == "" {
		emit(Item{"client.dir", "游戏客户端", LevelWarn, "未配置",
			"请选择游戏程序 DFO.exe：启动器会自动识别它所在的目录并校验配套文件。"})
	} else {
		abs := resolveServerPath(root, clientDir)
		if !isDir(abs) {
			emit(Item{"client.dir", "游戏客户端", LevelError, "目录不存在", abs})
		} else {
			emit(Item{"client.dir", "游戏客户端", LevelOK, abs, ""})
			emit(clientFilesItem(abs, reqs, opt.Deep))
		}
	}

	// ---------- 端口 ----------
	// 复用开头那次探测结果（存储段也需要它，避免重复探测）。
	// 只有游戏网关端口：存档是内置 SQLite 的一个库文件，不占端口。
	emit(portItem("ports.gateway", "游戏网关端口", sts[GatewayPort], "wireprobe"))

	// ---------- 权限 ----------
	if windows.GetCurrentProcessToken().IsElevated() {
		emit(Item{"admin", "运行权限", LevelOK, "管理员", ""})
	} else {
		emit(Item{"admin", "运行权限", LevelInfo, "普通用户",
			"启动游戏时将请求管理员权限（probe.exe 的 WFP 网络隔离需要）。"})
	}

	res.ElapsedMS = time.Since(start).Milliseconds()
	return res
}

// ---------- 单项实现 ----------

// orchestratorProbe 是"会话编排 CLI 能力探测"的注入点。
//
// 生产实现直接复用 internal/run 的判定（文件存在 + `--help` 整词匹配），与启动流程得到的是
// 同一个答案；单测里替换它就能覆盖"正常 / 过旧 / 缺失"三态，而不必造一份真的可执行文件。
var orchestratorProbe = run.OrchestratorProbe

func fileItem(root, id, name, path string, missingLevel Level, hint string) Item {
	if isFile(path) {
		return Item{id, name, LevelOK, relTo(root, path), ""}
	}
	detail := hint
	if detail != "" {
		detail += "\n"
	}
	detail += "未找到：" + path
	return Item{id, name, missingLevel, "缺失", detail}
}

func portItem(id, name string, st ports.Status, expected string) Item {
	if !st.Listening {
		return Item{id, name, LevelInfo, fmt.Sprintf("%d 未运行（端口空闲）", st.Port), ""}
	}
	// 识别不出占用者（PID 0 / 无权限查询）—— 多为系统保留端口或服务启动瞬间的瞬态，
	// 和"被某个程序占着"是两回事，所以给中性提示而不是告警。
	if st.PID <= 0 || st.Process == "" {
		return Item{id, name, LevelInfo, fmt.Sprintf("%d 有服务在监听（未能识别进程）", st.Port),
			fmt.Sprintf("端口 %d 上有监听，但没能识别出是哪个进程（常见于系统保留端口，或服务刚启动的瞬间）。\n"+
				"可点「立即体检」再确认一次；若持续如此且启动游戏失败，重启电脑后再试。", st.Port)}
	}
	if st.Is(expected) {
		return Item{id, name, LevelOK, fmt.Sprintf("%d 运行中（PID %d · %s）", st.Port, st.PID, st.Process), ""}
	}
	return Item{id, name, LevelWarn, fmt.Sprintf("%d 被 %s 占用（PID %d）", st.Port, st.Process, st.PID),
		fmt.Sprintf("端口 %d 被非预期的进程 %s（PID %d）占用，游戏会因此启动失败。\n"+
			"点此行的「释放端口」可直接结束它（会先让你确认）。", st.Port, st.Process, st.PID)}
}

// clientFilesItem 校验客户端三件套的完整性。
//
// 级别说明（用户决策 2026-09-23）：**不通过只给 info，不给 warn**。
// 清单（client-requirements.json）里的字节数是发布方按某个版本的客户端量出来的，
// 而玩家拿到手的整合包版本常常与清单不同（玩家实测：DFO.exe / Script.pvf 大小都不一样，
// 游戏照样正常）。当着"问题"提示会让玩家以为环境坏了、反复来找我们，所以它降级成
// "可接受的提醒"：只出现在「查看全部」明细里（默认只看问题项的列表不显示它），
// 也不计入"环境有警告"的计数。
func clientFilesItem(clientDir string, reqs []clientFileReq, deep bool) Item {
	if len(reqs) == 0 {
		return Item{"client.files", "客户端文件", LevelInfo, "无校验清单",
			"未找到 server/client-requirements.json，跳过客户端文件校验。"}
	}
	var problems []string
	passed := 0
	mode := "大小匹配"
	if deep {
		mode = "SHA256 校验"
	}
	for _, f := range reqs {
		p := filepath.Join(clientDir, f.Name)
		st, err := os.Stat(p)
		if err != nil {
			problems = append(problems, f.Name+" 缺失")
			continue
		}
		if f.Size > 0 && st.Size() != f.Size {
			problems = append(problems, fmt.Sprintf("%s 大小不符（清单 %d 字节 / 实际 %d 字节）",
				f.Name, f.Size, st.Size()))
			continue
		}
		if deep && f.SHA256 != "" {
			sum, err := sha256File(p)
			if err != nil {
				problems = append(problems, f.Name+" 读取失败："+err.Error())
				continue
			}
			knownMod := strings.EqualFold(f.Name, "DFO.exe") && modtool.MatchesManifest(f.SHA256, sum)
			if !strings.EqualFold(sum, f.SHA256) && !knownMod {
				problems = append(problems, f.Name+" 内容校验失败（SHA256 与清单不一致）")
				continue
			}
		}
		passed++
	}
	if len(problems) == 0 {
		return Item{"client.files", "客户端文件", LevelOK,
			fmt.Sprintf("%d/%d 通过（%s）", passed, len(reqs), mode), ""}
	}
	detail := strings.Join(problems, "\n")
	if passed == len(reqs) {
		detail = "全部通过"
	}
	return Item{"client.files", "客户端文件", LevelInfo,
		fmt.Sprintf("%d/%d 通过", passed, len(reqs)),
		detail + "\n\n提示：这份清单由发布方按某个客户端版本量出；你的客户端版本与它不完全一致时，" +
			"这里就会显示不通过，但只要游戏运行正常即可忽略。" +
			"若游戏异常，可与项目提供者核对 client-requirements.json 是否为最新版本。"}
}

// ---------- 配置与工具 ----------

type launcherConfig struct {
	ClientDir    string `json:"client_dir"`
	ServerBinary string `json:"server_binary"`
}

// loadLauncherConfig 读 server/launcher.local.json。
// 读不到（缺失 / 格式错误）时返回零值与空路径，调用方据此提示"未配置"。
// 注意 TrimBOM：这份文件常由外部工具写出（带 BOM），裸 Unmarshal 会整份读空。
func loadLauncherConfig(root string) (launcherConfig, string) {
	p := filepath.Join(root, "server", "launcher.local.json")
	data, err := os.ReadFile(p)
	if err != nil {
		return launcherConfig{}, ""
	}
	var cfg launcherConfig
	if json.Unmarshal(config.TrimBOM(data), &cfg) != nil {
		return launcherConfig{}, ""
	}
	return cfg, p
}

type clientFileReq struct {
	Name   string `json:"name"`
	Size   int64  `json:"size"`
	SHA256 string `json:"sha256"`
}

func loadClientRequirements(root string) []clientFileReq {
	p := filepath.Join(root, "server", "client-requirements.json")
	data, err := os.ReadFile(p)
	if err != nil {
		return nil
	}
	var doc struct {
		Files []clientFileReq `json:"files"`
	}
	if json.Unmarshal(config.TrimBOM(data), &doc) != nil {
		return nil
	}
	return doc.Files
}

// resolveServerPath 解析以 server/ 为基准的相对路径（与会话编排程序的 ROOT 一致）。
// 唯一实现在 config.ResolveServerPath：启动器写入时按同一约定校验存在性，两处不能各写一套。
func resolveServerPath(root, p string) string {
	return config.ResolveServerPath(root, p)
}

func relTo(root, p string) string {
	rel, err := filepath.Rel(root, p)
	if err != nil {
		return p
	}
	return filepath.ToSlash(rel)
}

func isFile(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.Mode().IsRegular()
}

func isDir(p string) bool {
	st, err := os.Stat(p)
	return err == nil && st.IsDir()
}

func sha256File(p string) (string, error) {
	f, err := os.Open(p)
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
