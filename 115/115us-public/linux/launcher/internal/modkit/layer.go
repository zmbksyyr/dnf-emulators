// Package modkit —— 四层 mod 架构的**契约层**（layer.go）。
//
// # 设计口径（业主 2026-10-06 定调：A + B）
//
// A = **声明式**：mod 用 mod.json 声明它要动哪些层、每层做什么；引擎负责校验、
// 冲突检测、备份、原子应用与逐字节还原。不做任何"隐式生效"。
//
// B = **服务端层用 Go 接口 + 编译期注册**：服务端是就地 go build 的（启动器
// internal/serverbuild），所以服务端层 mod 就是**一个 Go 包**，编译进服务端二进制，
// 由该包的 init() 自注册钩子。不需要 DLL、不需要注入、不需要 ABI 约定。
//
// # 四层与"函数接口"的对应
//
//	层          交付物在 zip 里的位置      引擎动作
//	server      server/  （Go 包 + hooks.json）  落位到服务端模块，生成 zz_mods_gen.go，参与编译
//	pvf         pvf/     （.ps1 + kit）          先用现有 pvf-kit 套件校验，再替换 Script.pvf/sk.dat
//	client      client/  （整文件/字节补丁）      落位到客户端根，逐字节可还原
//	resource    resource/（整 NPK / 条目级覆盖）  落位 NPK + 重建 NpkIndex.etc
//
// 分层只约束**交付物归属与校验方式**，不改变既有安全规则：
// 每个挂载点都必须先备份、先写注册表日志、再动现场；还原前逐字节核对。
package modkit

import (
	"fmt"
	"sort"
	"strings"
)

// 四个层名。mod.json 的 layers 对象键就是它们；zip 里对应的顶层目录也叫这些名字。
const (
	LayerServer   = "server"
	LayerPVF      = "pvf"
	LayerClient   = "client"
	LayerResource = "resource"
)

// AllLayers 是引擎认识的层的稳定顺序（报错信息与计划输出都按这个顺序）。
var AllLayers = []string{LayerServer, LayerPVF, LayerClient, LayerResource}

// LayerDir 返回某层在 zip 里的顶层目录名。约定为层名本身，便于人工核对。
func LayerDir(layer string) string { return layer }

// layerOrder 给排序用；未知层排最后。
func layerOrder(layer string) int {
	for i, l := range AllLayers {
		if l == layer {
			return i
		}
	}
	return len(AllLayers)
}

// ---------------------------------------------------------------------------
// 权限位：按层推导。权限是**声明给操作者看的**，清单漏声明等于隐瞒，一律拒绝。
// ---------------------------------------------------------------------------

const (
	// 既有权限位（v1 起沿用，语义不变）
	PermFileWrite  = "client.file.write" // 新增/替换客户端文件
	PermExePatch   = "client.exe.patch"  // 修改 DFO.exe 字节
	PermExecScript = "exec.script"       // 以 pwsh 执行包内脚本

	// 四层新增权限位
	PermServerHook    = "server.hook"    // 往服务端编译期注册钩子（会重新编译服务端）
	PermServerScript  = "server.script"  // 落位 Lua 奖励规则脚本（只改 <启动器根>/mods/，重启服务端生效，不重编译）
	PermPVFMerge      = "pvf.merge"      // 合并/替换 Script.pvf 与 sk.dat
	PermResourceNPK   = "resource.npk"   // 落位或覆盖 NPK 归档
	PermResourceIndex = "resource.index" // 重建 ImagePacks2/NpkIndex.etc
)

// layerPermissions 返回"动这一层"至少需要哪些权限位。
//
// server 层有两种动作，权限位不同：Go 钩子（server.hook，要重编译）与
// 落盘规则脚本（server.script，只写 <启动器根>/mods/、重启即可）—— 见 rewardscripts.go。
func layerPermissions(layer string) []string {
	switch layer {
	case LayerServer:
		return []string{PermServerHook, PermServerScript}
	case LayerPVF:
		return []string{PermPVFMerge, PermExecScript}
	case LayerClient:
		return []string{PermFileWrite}
	case LayerResource:
		return []string{PermResourceNPK}
	}
	return nil
}

// ---------------------------------------------------------------------------
// 服务端层：钩子（B 路线的"函数接口"声明）
// ---------------------------------------------------------------------------

// ServerHook 是一个钩子点的**用途声明**（authoring 侧写进 hooks.json）。
//
// 引擎只做三种机械校验，不看 Go 代码：
//  1. name 必须在引擎的钩子点白名单里（见 HookPoints）——防止 mod 自己发明钩子名，
//     那种代码服务端永远不会调用，属于"装了但没生效"的静默失败；
//  2. 一个 mod 内 name 不得重复；
//  3. 每个声明出来的钩子，Go 包必须在 init() 里真的注册（服务端侧
//     internal/servermod 在启动时核对，缺失即明确报错，不静默忽略）。
//
// 引擎**不解析 Go 源码、不做反射匹配**：类型正确性由 Go 编译器在服务端构建时保证
// （这正是 B 路线相对"字符串签名匹配"的核心优势）。
type ServerHook struct {
	// Name 是钩子点名，取值见 HookPoints。
	Name string `json:"name"`
	// Since 是作者声明的、该钩子可用的服务端构建下限（语义版本或日期串，自由文本）。
	// 仅用于人读与将来做兼容门；引擎当前不据此拦截。
	Since string `json:"since,omitempty"`
	// Note 说明这个钩子在这个 mod 里干什么（人读，进计划输出与审计日志）。
	Note string `json:"note,omitempty"`
}

// HookPoint 描述一个服务端钩子点：名字 + 调用时机 + 这个点上 mod 能做什么。
type HookPoint struct {
	Name string
	When string
	// Allowed 是这个钩子点允许 mod 触碰的宿主机操作名（见 HostOps）。
	// 空切片表示该点**不允许任何宿主机操作**，mod 只能读自己声明的数据。
	Allowed []string
}

// HookPoints 是引擎认识的**全部**服务端钩子点。新增钩子必须同时：
//   - 在这里登记（否则 mod 声明会被引擎拒绝）；
//   - 在服务端 `internal/servermod` 的实现里有对应调用点（否则声明了也不会被调用）。
//
// 两侧必须成对演进：这是"声明式"与"真的生效"之间的唯一接口。
var HookPoints = map[string]HookPoint{
	"server.boot": {
		Name: "server.boot",
		When: "服务端进程完成配置与存储初始化、还没开始监听之前",
		Allowed: []string{
			HostOpLog,
			HostOpConfigRead,
			HostOpConfigWrite,
			HostOpRegisterContent,
		},
	},
	"console.command": {
		Name: "console.command",
		When: "操作者在服务端控制台敲入一条 mod 命令（形如 mod <id> <子命令>）",
		Allowed: []string{
			HostOpLog,
			HostOpConsoleReply,
			HostOpConfigRead,
			HostOpConfigWrite,
		},
	},
	"protocol.response": {
		Name: "protocol.response",
		When: "网关准备把一条 S2C 报文写入客户端前的最后一道钩子",
		Allowed: []string{
			HostOpLog,
		},
	},
	"protocol.request": {
		Name: "protocol.request",
		When: "网关收到一帧客户端报文、在**内置分发之前**（已解密并判过校验和）",
		// 这个点给 mod 的是"实现新玩法"的能力：返回 handled 即整条接手，
		// 再用 reply.send 自己应答。它与 protocol.response 的分工是刻意的——
		// request 负责"接手并产生应答"，response 保持只读观察，协议取证链不断。
		Allowed: []string{
			HostOpLog,
			HostOpConfigRead,
			HostOpReplySend,
		},
	},
	"reward.script": {
		Name: "reward.script",
		When: "服务端启动装配奖励管线时（角色创建/升级/任务完成的事件奖励在此之前即可登记规则）",
		Allowed: []string{
			HostOpLog,
			HostOpConfigRead,
			HostOpRegisterReward,
		},
	},
	"server.tick": {
		Name: "server.tick",
		When: "服务端按固定周期（默认 1 秒，DFO_MOD_TICK_MS 可调）在**自己的 goroutine** 里调用一次；" +
			"与任何客户端报文无关，是「没有报文源的东西」（AI 假人、定时活动）唯一的推动力",
		// 这个点上的四个 actor.* 是「凭空造一个场景实体并让它动起来」的能力。
		// 它们**不对 server.boot 开放**：boot 只跑一次，造出来的实体没人推动，
		// 等于一个不会动的木桩（见服务端 internal/servermod/host.go 的注释）。
		Allowed: []string{
			HostOpLog,
			HostOpConfigRead,
			HostOpActorSpawn,
			HostOpActorMove,
			HostOpActorDespawn,
			HostOpActorList,
		},
	},
	"server.shutdown": {
		Name: "server.shutdown",
		When: "服务端停止服务前（先停周期调度，再跑这个）调用一次，用来撤掉 tick 造出来的运行时状态",
		// 收摊只给日志与"看一眼"的列表：撤实体走 actor.despawn，
		// 但**造**实体的权力不在这里——收摊阶段再造东西没有意义。
		Allowed: []string{
			HostOpLog,
			HostOpActorDespawn,
			HostOpActorList,
		},
	},
}

// HostOps 是宿主机（服务端）允许暴露给 mod 的**全部**操作名。mod 通过名字取用，
// 不直接依赖服务端内部类型——这样 mod 不会被内部重构拖着走。
//
// 刻意做小：每加一个操作都等于承诺"这个名字与语义长期稳定"。
const (
	HostOpLog             = "log"              // 写日志（只允许写进 mod 自己的日志前缀）
	HostOpConfigRead      = "config.read"      // 读服务端配置（只读）
	HostOpConfigWrite     = "config.write"     // 写服务端配置（受引擎声明的键白名单约束）
	HostOpRegisterContent = "content.register" // 注册内容扩展（点数/掉落/文本等已稳定门面）
	HostOpConsoleReply    = "console.reply"    // 往控制台回一行文本
	// HostOpRegisterReward 让 mod 把一份事件奖励规则（Lua 脚本）交给奖励管线。
	// 它是"mod 能发东西"的正路：复用既有的幂等发放/事务/邮件语义，
	// 而不是自己造第二条发放路径。
	HostOpRegisterReward = "reward.register"
	// HostOpReplySend 让 protocol.request 钩子**按当前连接**发一条报文。
	//
	// 只对 protocol.request 开放：短路的 mod 必须能自己应答，否则钩子等于残废。
	// 它不经过 response 观察点之外的任何旁路——发出的报文仍走服务端正规编码
	// （校验和 + 加密），所以客户端看到的与内置 handler 发出的完全同构。
	HostOpReplySend = "reply.send"

	// 下面四个是「**场景实体**（Actor）」操作：让 mod 在城镇里凭空放一个
	// 没有自己连接的角色，并让它走动。
	//
	// 它们只对 server.tick / server.shutdown 开放（见 HookPoints 的 Allowed）。
	// 实体是**内存态**的：不写 SQLite、不占角色槽、不进账号，进程退出即消失 ——
	// 存档兼容是最高优先级，不拿真实存档换装饰效果。
	HostOpActorSpawn   = "actor.spawn"   // 造一个场景实体
	HostOpActorMove    = "actor.move"    // 移动 / 换场景
	HostOpActorDespawn = "actor.despawn" // 撤走
	HostOpActorList    = "actor.list"    // 列出现有实体（诊断）
)

// HostOpNames 返回全部宿主机操作名（稳定顺序，供校验与文档使用）。
func HostOpNames() []string {
	return []string{
		HostOpLog, HostOpConfigRead, HostOpConfigWrite, HostOpRegisterContent,
		HostOpConsoleReply, HostOpRegisterReward, HostOpReplySend,
		HostOpActorSpawn, HostOpActorMove, HostOpActorDespawn, HostOpActorList,
	}
}

// ServerLayer 是 mod.json 里 server 层的声明。
type ServerLayer struct {
	// Package 是 zip 内 server/ 目录下的 Go 包相对路径（默认 "."，即 server/ 本身）。
	Package string `json:"package,omitempty"`
	// Hooks 声明本 mod 注册的服务端钩子（要重新编译服务端）。
	Hooks []ServerHook `json:"hooks,omitempty"`
	// Scripts 是本 mod 投放的 **Lua 奖励规则脚本**：包内相对路径（必须在 server/ 层目录下，
	// 例如 "server/rules/giveaway.lua"）。落位到**启动器根**的 mods/<文件名>（2026-10-06 起
	// 与各个 mod 包同级平铺，不再有 scripts 子目录），重启服务端即生效 ——
	// 不参与编译，也不需要 Go 代码。
	//
	// 两个约束（都在 Manifest2.Validate 里拦）：
	//   - 必须是 .lua：服务端的奖励管线只按平铺 *.lua 枚举脚本；
	//   - 落位文件名（去掉目录后的那一段）在一个 mod 内不得重复，跨 mod 也不得同名 ——
	//     服务端是平铺加载的，同名即冲突（计划阶段会按注册表判"目标已被谁占用"）。
	Scripts []string `json:"scripts,omitempty"`
}

// ---------------------------------------------------------------------------
// 客户端层
// ---------------------------------------------------------------------------

// ClientOp 是客户端层的一个动作。kind 取值见 ClientOpKinds。
type ClientOp struct {
	// Kind：file.add / file.replace / exe.patch（语义与 v1 完全一致）
	Kind string `json:"kind"`
	// Target 是客户端根相对路径（正斜杠）。
	Target string `json:"target,omitempty"`
	// Source 是 zip 内相对路径（client/ 层内的路径，以 zip 根为基准写）。
	Source string `json:"source,omitempty"`
	// Size/SHA256 是包内资源的**可选**声明（2026-10-06 起不再阻断安装，只用于提示）；
	// exe.patch 的 SourceSHA256 同理：可选的前置声明，现场不符只警告，
	// 能否施加补丁由逐字节 before 校验决定。
	Size         int64       `json:"size,omitempty"`
	SHA256       string      `json:"sha256,omitempty"`
	SourceSHA256 string      `json:"sourceSHA256,omitempty"`
	Patches      []BytePatch `json:"patches,omitempty"`
	Note         string      `json:"note,omitempty"`
}

// ClientOpKinds 是客户端层允许的 kind。
var ClientOpKinds = []string{KindFileAdd, KindFileRepl, KindExePatch}

// 客户端启用旗子的两种写法（layers.client.enable.kind）。
const (
	// EnableJSONBool：旗子是一份 JSON 里**顶层**的布尔键，field 给键名。
	// 例：difficulty.rules 认 rules.json 的顶层 enabled（插件首跑自己生成的那份）。
	EnableJSONBool = "json-bool"
	// EnableINIZero：旗子是一份 ini 里的一个键，field 给键名，取值写 1 / 0。
	EnableINIZero = "ini-zero"
)

// ClientEnableKinds 是 enable.kind 的可用值。
var ClientEnableKinds = []string{EnableJSONBool, EnableINIZero}

// ClientEnableSpec 声明"这个 mod 在客户端侧的启用旗子落在哪份文件、叫什么键"。
//
// 业主 2026-10-11 要求 MOD 页给客户端层**真开关**。真开关只有一种定义：写那个 mod 的
// 插件本来就在读的那个键。启动器不另立状态文件（插件不读它 = 按下去什么都不发生），
// 也不猜键名（猜错就是改了个没人看的开关）。位置、名字、要不要重启客户端，一律由
// mod 作者在这里声明；没声明 enable 的客户端层就没有开关。
type ClientEnableSpec struct {
	// Kind：json-bool / ini-zero。
	Kind string `json:"kind"`
	// Path 是客户端根相对路径（正斜杠），例：.115us-mods/rules.json。
	Path string `json:"path"`
	// Field 是键名：json-bool = 顶层键，ini-zero = 等号左边那个名字。
	Field string `json:"field"`
	// Restart 为 true ⇒ 插件只在游戏启动时读一次这份旗子：翻开关要重启客户端才反映。
	// 界面照实标注，不做"看着已经生效"的假动作。
	Restart bool `json:"restart,omitempty"`
	// Note 是给玩家看的一句话（可选）。
	Note string `json:"note,omitempty"`
}

// Validate 判这份声明能不能用 —— 在导入期（Manifest2.Validate）就拦住，
// 别让一个永远写不到的旗子进到界面。
func (e *ClientEnableSpec) Validate() error {
	if e == nil {
		return nil
	}
	if !contains(ClientEnableKinds, e.Kind) {
		return fmt.Errorf("client 层 enable：未知 kind %q（可用：%s）",
			e.Kind, strings.Join(ClientEnableKinds, " / "))
	}
	if err := validRelTarget(e.Path); err != nil {
		return fmt.Errorf("client 层 enable 目标非法：%w", err)
	}
	if strings.TrimSpace(e.Field) == "" {
		return fmt.Errorf("client 层 enable 缺少 field（没说清要写哪个键）")
	}
	return nil
}

// ClientLayer 是 mod.json 里 client 层的声明。
type ClientLayer struct {
	Ops []ClientOp `json:"ops"`
	// Enable 是本 mod 在客户端侧的启用旗子（可选）：声明了它，MOD 页的「启用」列
	// 才会给这一行写客户端旗子；没声明 = 这一半没有开关（不是灰死的控件）。
	Enable *ClientEnableSpec `json:"enable,omitempty"`
}

// ---------------------------------------------------------------------------
// PVF 层
// ---------------------------------------------------------------------------

// PVFOp 的 kind 取值。
const (
	// PVFKindReplace：用包内（或脚本产物）Script.pvf/sk.dat 成对替换。
	PVFKindReplace = "replace"
	// PVFKindMerge：调用 pvf-kit 套件把 delta 语义合并进客户端现役 PVF。
	PVFKindMerge = "merge"
	// PVFKindVerify：只读干跑校验（原 v1 的 readOnly script 语义）。
	PVFKindVerify = "verify"
	// PVFKindTree：**片段树**（业主 2026-10-07）。包内 `pvf/` 目录就是一棵 PVF 子树的镜像，
	// 相对路径 = PVF 路径，每个文件是一个片段；装载时逐片段按目标 PVF 现况判定
	// **已存在 ⇒ 覆盖 / 不存在 ⇒ 织入**，最后加壳回客户端外层 Script.pvf。
	// 它不跑任何脚本，也不产出中间件 —— 所以 script/args/work/touches/produces 都必须为空。
	PVFKindTree = "tree"
)

// PVFOpKinds 是 PVF 层允许的 kind。
var PVFOpKinds = []string{PVFKindMerge, PVFKindReplace, PVFKindVerify, PVFKindTree}

// PVFOp 是 PVF 层的一个动作。
type PVFOp struct {
	Kind string `json:"kind"`
	// Script 是 zip 内 .ps1 相对路径（merge/verify 需要）。
	Script string `json:"script,omitempty"`
	// Args 传给脚本的参数；支持 {client} {pack} {work} 占位符。
	Args []string `json:"args,omitempty"`
	// Work 是脚本工作目录名（merge 的产物从这里取）。
	Work string `json:"work,omitempty"`
	// Touches 声明脚本会改到的客户端文件；Produces 声明脚本会产出的文件。
	Touches  []string `json:"touches,omitempty"`
	Produces []string `json:"produces,omitempty"`
	// Target/Source/Size/SHA256 供 replace 使用（成对：Script.pvf + sk.dat）。
	Target string `json:"target,omitempty"`
	Source string `json:"source,omitempty"`
	Size   int64  `json:"size,omitempty"`
	SHA256 string `json:"sha256,omitempty"`
	// ReadOnly 仅对 verify 有意义（默认 true）。
	ReadOnly bool   `json:"readOnly,omitempty"`
	Note     string `json:"note,omitempty"`
}

// PVFLayer 是 mod.json 里 pvf 层的声明。
type PVFLayer struct {
	Ops []PVFOp `json:"ops"`
}

// ---------------------------------------------------------------------------
// 资源层（NPK）
// ---------------------------------------------------------------------------

// 资源层 kind。
const (
	// ResKindArchiveAdd：整份 NPK 新增（目标不存在才允许）。
	ResKindArchiveAdd = "npk.add"
	// ResKindArchiveReplace：整份 NPK 替换（自动备份原文件）。
	ResKindArchiveReplace = "npk.replace"
	// ResKindEntries：**条目级**覆盖——只动指定 img 条目，NPK 其余内容逐字节保留。
	ResKindEntries = "npk.entries"
	// ResKindIndexRebuild：重建 ImagePacks2/NpkIndex.etc。
	ResKindIndexRebuild = "npk.index"
)

// ResOpKinds 是资源层允许的 kind。
var ResOpKinds = []string{ResKindArchiveAdd, ResKindArchiveReplace, ResKindEntries, ResKindIndexRebuild}

// ResEntry 是条目级覆盖的一个 img 条目。
type ResEntry struct {
	// Archive 是被覆盖的 NPK（客户端根相对路径）。
	Archive string `json:"archive"`
	// Entry 是 IMG 条目名（NPK 内路径，例如 sprite/avatar/...img）。
	Entry string `json:"entry"`
	// Source 是 zip 内替换用的 .img（整份条目替换）。
	Source string `json:"source,omitempty"`
	// SHA256 是 Source 的哈希（双重校验）。
	SHA256 string `json:"sha256,omitempty"`
	// Size 是 Source 的字节数。
	Size int64  `json:"size,omitempty"`
	Note string `json:"note,omitempty"`
}

// ResOp 是资源层的一个动作。
type ResOp struct {
	Kind string `json:"kind"`
	// Archive/Target：npk.add / npk.replace / npk.index 的目标（客户端根相对路径）。
	Target string `json:"target,omitempty"`
	// Source 是 zip 内 NPK 相对路径（npk.add / npk.replace）。
	Source string `json:"source,omitempty"`
	Size   int64  `json:"size,omitempty"`
	SHA256 string `json:"sha256,omitempty"`
	// Entries 是条目级覆盖清单（npk.entries）。
	Entries []ResEntry `json:"entries,omitempty"`
	// Script 是重建索引用的脚本（npk.index，原 resources mod 用的那支）。
	Script string   `json:"script,omitempty"`
	Args   []string `json:"args,omitempty"`
	Work   string   `json:"work,omitempty"`
	Note   string   `json:"note,omitempty"`
}

// ResLayer 是 mod.json 里 resource 层的声明。
type ResLayer struct {
	Ops []ResOp `json:"ops"`
}

// ---------------------------------------------------------------------------
// 汇总
// ---------------------------------------------------------------------------

// Layers 是 mod.json 的 `layers` 对象。**只有出现的层才会被处理**；
// 没有任何层、或某层声明为空的动作列表，都算清单错误（防止"装了但什么都没做"）。
type Layers struct {
	Server   *ServerLayer `json:"server,omitempty"`
	PVF      *PVFLayer    `json:"pvf,omitempty"`
	Client   *ClientLayer `json:"client,omitempty"`
	Resource *ResLayer    `json:"resource,omitempty"`
}

// Present 返回本清单实际声明的层（稳定顺序）。
func (l *Layers) Present() []string {
	var out []string
	if l == nil {
		return out
	}
	if l.Server != nil {
		out = append(out, LayerServer)
	}
	if l.PVF != nil {
		out = append(out, LayerPVF)
	}
	if l.Client != nil {
		out = append(out, LayerClient)
	}
	if l.Resource != nil {
		out = append(out, LayerResource)
	}
	sort.Slice(out, func(i, j int) bool { return layerOrder(out[i]) < layerOrder(out[j]) })
	return out
}

// RequiresWholeRecompile 报告本 mod 是否需要重新编译服务端二进制。
// server 层是唯一会改变服务端二进制的层。
func (l *Layers) RequiresWholeRecompile() bool {
	return l != nil && l.Server != nil && len(l.Server.Hooks) > 0
}

// layerMountCount 返回某一层的动作条数（用于计划输出与"空层"校验）。
func (l *Layers) layerMountCount(layer string) int {
	if l == nil {
		return 0
	}
	switch layer {
	case LayerServer:
		if l.Server != nil {
			// 服务端层两种动作都算：Go 钩子要重编译，Lua 规则脚本只要重启。
			return len(l.Server.Hooks) + len(l.Server.Scripts)
		}
	case LayerPVF:
		if l.PVF != nil {
			return len(l.PVF.Ops)
		}
	case LayerClient:
		if l.Client != nil {
			return len(l.Client.Ops)
		}
	case LayerResource:
		if l.Resource != nil {
			return len(l.Resource.Ops)
		}
	}
	return 0
}

// describeLayers 生成一行人类可读的层摘要，例如 "server(2 hooks + 1 script) + resource(3 ops)"。
func (l *Layers) describeLayers() string {
	var parts []string
	for _, layer := range l.Present() {
		if layer == LayerServer {
			parts = append(parts, "server("+describeServerActions(l.Server)+")")
			continue
		}
		parts = append(parts, fmt.Sprintf("%s(%d ops)", layer, l.layerMountCount(layer)))
	}
	return strings.Join(parts, " + ")
}

// describeServerActions 把服务端层的两种动作分开数（钩子要重编译，规则脚本不用）。
func describeServerActions(l *ServerLayer) string {
	if l == nil {
		return "0 hooks"
	}
	out := fmt.Sprintf("%d hooks", len(l.Hooks))
	if n := len(l.Scripts); n > 0 {
		out += fmt.Sprintf(" + %d script(s)", n)
	}
	return out
}
