// Package modlib 实现启动器「MOD 工具」页的 **mod 库**读写：一个放着若干 mod 根目录的文件夹。
//
// 它与 internal/modkit（装/卸引擎）的分工，刻意与业主文档一致：
//
//		mods/MOD-MANAGER-INTEGRATION.md  §2「三份状态，各管什么」
//		mods/modkit-web/README.md        §二「页面功能」/ §四「导入校验规则」/ §六「接入建议」
//
//	  - **库**（本包）：列表、导入 zip、导出 zip、删除、批量安装/卸载的**编排**；
//	  - **引擎**（internal/modkit）：落位、备份、逐字节还原、冲突检测、编译验证 —— 只有一份真源。
//
// 校验一律**不自己实现**：导入前把 zip 解到暂存目录，交给引擎的 modkit.LoadPackage 判
// （清单结构 + 每层目录 + 包内 size/sha256 双校验 + 权限位 + 钩子白名单），
// 与 modkit-web 里那份"同构子集"相比，这里用的是权威实现。
//
// 列表口径（业主 2026-10-06 定）：**只列 mod 目录行**（含 mod.json 的目录），
// 不列 zip 包行；「启用/停用」已取消，改成只读的**安装状态**标记 + 批量安装/卸载。
package modlib

import (
	"bytes"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"sync"
	"time"

	"dfolauncher/internal/config"
	"dfolauncher/internal/modkit"
)

const (
	// ManifestName 是 mod 组织文件的固定名字（与引擎一致）。
	ManifestName = modkit.ManifestFile

	// DefaultScanDepth 是默认认几层：2 = 库根的直接子目录 + 再往下一层
	//（业主给的目录树里，示例是 mods/examples/<mod>/、成品包是 mods/client-mods/）。
	DefaultScanDepth = 2

	// stagingPrefix 是导入暂存目录的前缀。点开头 ⇒ 不会被 scanModDirs 当成 mod，
	// 半途失败留下的残骸也不会出现在列表里。
	stagingPrefix = ".modlib-staging-"
)

// Store 是 mod 库的读写入口。
//
// Dir 是库根；Client / Root 只影响「安装状态」与批量安装/卸载：
//   - Client 是 DFO 客户端目录（modkit 注册表与客户端层落位都在它下面）；
//   - Root 是启动器根或服务端模块根（server 层靠它定位 Go 模块）。
//
// 两者都可以为空：那时列表照常给（安装状态标记为"未知"），只有安装/卸载会明确报错。
type Store struct {
	Dir       string
	ScanDepth int
	Client    string
	Root      string

	// —— 缓存字段（避免每次打开页面都重新扫描整个库目录）——
	cacheMu     sync.RWMutex
	cachedItems []Mod
	cachedNote  string
	cachedAt    time.Time
	cachedMtime time.Time // 库目录最后修改时间，用于判断是否失效
}

// DefaultDir 返回默认库目录：<整合包根>\mods。
//
// 与 modkit-web 的默认口径一致（run.cmd 里 MODSDIR=%~dp0.. 就是那个 mods 目录）。
func DefaultDir(root string) string { return filepath.Join(root, "mods") }

// New 绑定库目录并归一化参数。
//
// **刻意不在这里建目录**：界面每次打开都要读一次列表，而"打开页面就写盘"不是读路径该做的事
// （装新包的整合包里可能还没有 mods\ 目录）。目录由真正要写盘的导入路径按需建出来
// （见 newStaging：它开的是库根下的暂存目录，MkdirAll 会连带把库根建出来）。
func New(dir, client, root string) (*Store, error) {
	trimmed := strings.TrimSpace(dir)
	if trimmed == "" {
		return nil, fmt.Errorf("mod 库目录为空")
	}
	abs, err := filepath.Abs(trimmed)
	if err != nil {
		return nil, err
	}
	return &Store{Dir: abs, ScanDepth: DefaultScanDepth, Client: client, Root: root}, nil
}

// Mod 是列表里的一行（一个 mod 目录）。
type Mod struct {
	ID          string   `json:"id"`
	Name        string   `json:"name"`
	Version     string   `json:"version"`
	Author      string   `json:"author"`
	Description string   `json:"description"`
	Layers      []string `json:"layers"`
	// DirName 是库内相对路径（斜杠分隔）——**唯一键**：同一个库里 mod 目录名可能重复，
	// 只有路径无歧义（modkit-web 同样用相对路径当键）。
	DirName string `json:"dirName"`
	// AddedAt 是目录 mtime（= 导入/落位时间），RFC3339；库里没有额外的元数据文件。
	AddedAt string `json:"addedAt"`
	// SizeBytes 是目录内文件字节数（展示用）。
	SizeBytes int64 `json:"sizeBytes"`
	// Installed 是**只读**的安装状态：这个 mod 是否已通过 modkit 装到客户端/服务端。
	Installed bool `json:"installed"`
	// Trace 表示这个 mod **只剩痕迹**：服务端模块里有它的源码目录，客户端注册表里
	// 却没有安装记录。
	//
	// 为什么要单独一位（业主 2026-10-09 反馈"没装过却显示已安装，还卸不掉"）：
	// 安装状态原本有两路事实来源 —— 注册表与 `<服务端模块>/mods/<id>/`。
	// 后一路只回答"源码在盘上"，但**卸载的凭据是注册表**，两者不一致时这个 mod 就会
	// 卡在"面板说装了、引擎说没装记录"的死循环里：它既不生效，也卸不掉。
	// 有这一位之后界面把它渲染成「残留」（而不是「已安装」），玩家一眼看得出
	// 这不是正常安装状态；点卸载会走只清服务端源码的清理路径。
	Trace bool `json:"trace,omitempty"`
	// InstalledNote 说明"已装"是从哪儿判出来的（注册表 / 服务端源码目录）。
	InstalledNote string `json:"installedNote,omitempty"`
	// ServerStale 报告"这个 mod 含要编进服务端二进制的钩子，但当前服务端程序里没有它" ——
	// 也就是**装了但当前不生效**。界面据此显示「已安装（服务端未编译 → 当前不生效）」。
	//
	// 业主 2026-10-06 现场：装了含 server 层 Go 钩子的 mod（例 odyssey.hardcore）后，
	// 引擎只落位源码 + 编译一次做静态验证、**不发布那个二进制**，玩家不点「编译服务端」
	// 就一路跑旧程序（甚至是预编译包，里面连 mod 宿主都没有），面板却显示"已安装"，
	// 于是"吃药照吃、死亡照复活"。这个字段就是那条缺失的提示。
	ServerStale bool `json:"serverStale,omitempty"`
	// ServerNote 是人话说明（为什么判定不生效），界面直接显示，别让前端自己推。
	ServerNote string `json:"serverNote,omitempty"`
	// ServerHooks 为 true ⇒ 这一行含**要编进服务端二进制**的条目（注册表里的 server.* 条目，
	// 或服务端落位目录里声明了 Go 钩子的那份 mod.json）。它本来就是 ServerStale 的前置条件，
	// 这里单列出来是为了让 ReportServerBinary 复用同一个口径 ——
	// "算不算要编译"这条判据只许有一份，否则安装回报与「生效」列会各说一套。
	ServerHooks bool `json:"serverHooks,omitempty"`
	// EffectiveState 是**「生效」列**要显示的那句话（业主 2026-10-07：安装与生效分两列）。
	//
	// 与 ServerStale 的关系：那一位只回答"含 Go 钩子的部分编没编进服务端程序"，
	// 这一列回答玩家真正关心的"现在到底生不生效"，取值由后端判定、前端只显示：
	//   - 未安装 ⇒ 空串（界面显示 —）；
	//   - 含 Go 钩子但服务端程序里没有它 ⇒ "未生效（需编译服务端）"（警示色）；
	//   - 只带 Lua 规则脚本 ⇒ "重启服务端后生效"（脚本不参与编译）；
	//   - 其余（纯客户端层）⇒ "生效"。
	//
	// 服务端进程写出运行实况时会**整列覆盖**这套推断（见 status.go 的 applyRuntime）：
	// 本地推断只能证明"编没编进去"，证明不了"此刻还在不在派发它的钩子"。
	EffectiveState string `json:"effectiveState,omitempty"`
	// EffectiveNote 是这一列的人话补充（悬停/副行），前端不再自己拼。
	EffectiveNote string `json:"effectiveNote,omitempty"`
	// EffectiveWarn 为 true ⇒ 这一列用警示色。
	EffectiveWarn bool `json:"effectiveWarn,omitempty"`
	// Settings 是这个 mod 自带编辑页的提示（mod 框架通用约定：包内 settings/manifest.json）。
	// 非 nil = 这个 mod 拥有自己的管理页，MOD 列表的「操作」列显示「编辑」按钮。
	// 判定只读 manifest 不读文件内容（列表分页可能有几十项，不值得为一行提示把配置读一遍）。
	Settings *ModSettingsHint `json:"settings,omitempty"`
	// 这一行的「启用」开关管的是**这个 mod 自己认的启停凭据**（业主 2026-10-11 两次定档：
	// 先要热加载，再要单独一列，客户端层也要真开关）。可写的凭据有两处，各管各的半：
	//   · 服务端半 —— 服务端模块目录里的启用清单 enabled.json，服务端每秒读一次并把在跑的集合迁过去；
	//   · 客户端半 —— mod 在 layers.client.enable 里自己声明的那份旗子（见 EnableScope）。
	// 两处都碰不到的行（纯资源层、客户端层没声明旗子）这一位是 false：
	// 给一个按下去什么都不发生的开关，比不给更糟 —— 玩家会把它当成已经停了。
	Switchable bool `json:"switchable"`
	// Enabled 是这一行的勾选状态（true = 启用）。取值 = 这一行**所有可写凭据**的合取：
	// 服务端清单勾着、客户端旗子却写着停用，显示成"启用"就是把假象当事实。
	// 只对 Switchable 的行有意义。
	Enabled bool `json:"enabled"`
	// EnableScope 说清这一行的开关到底写哪几处："" = 没有可写的启停凭据（界面只给只读徽章）、
	// "server" = 只写服务端启用清单、"client" = 只写客户端旗子、"both" = 两半都写。
	EnableScope string `json:"enableScope,omitempty"`
	// ClientFlagKnown 为 true ⇒ ClientEnabled 是从旗子现场读出来的。
	// 读不出来（插件首跑才生成那份文件、键名不符、文件坏了）⇒ 客户端这一半不参与开关，
	// 原因写在 ClientFlagNote 里，界面照实带出来。
	ClientFlagKnown bool `json:"clientFlagKnown,omitempty"`
	// ClientEnabled 是客户端旗子的现场值。
	ClientEnabled bool `json:"clientEnabled,omitempty"`
	// ClientFlagNote 是读不出旗子时的原因（不阻断服务端那一半）。
	ClientFlagNote string `json:"clientFlagNote,omitempty"`
	// NeedsRestart 为 true ⇒ 这一行至少有一半要重启（服务端进程或游戏）才与新状态一致。
	NeedsRestart bool `json:"needsRestart,omitempty"`
	// LiveKnown 为 true ⇒ Live 取自**服务端进程写出的实况**，不是本地推断。
	// 为 false 时（没读过实况、或服务端进程现在没在跑）界面必须说明实况不可得，
	// 不能把"上一次启动时的在跑状态"当成现在的。
	LiveKnown bool `json:"liveKnown"`
	// Live 是本进程是否真的在这个 mod 上派发钩子。
	Live bool `json:"live"`
	// HotSwitch 为 true ⇒ 这一行的翻转动作为热生效（不用重启、不用重编译）。
	HotSwitch bool `json:"hotSwitch"`
	// Problems 非空表示这份 mod 现在过不了引擎校验（列表照常显示，但不许安装）。
	Problems []string `json:"problems,omitempty"`
	// Warnings 是**不阻断安装**的提示（当前只有一类：包内资源的 size/sha256 与清单声明不符）。
	// 与 Problems 分开：业主 2026-10-06「去除 hash 校验」之后这类不符不再拒绝安装。
	Warnings []string `json:"warnings,omitempty"`
}

// List 扫描库目录并汇总每个 mod 的展示信息、安装状态与「装了但当前不生效」标记。
//
// 判定放在这里而不是 describe() 里：ServerStale 要用到**跨 mod 的事实**
// （注册表里的 server.package 条目、安装时间）与那份"一次只读一遍"的服务端二进制缓存，
// 两者都在 List 这一层才拿得到；describe() 只管单个目录的展示字段。
//
// 返回值第二项是给界面看的一句说明（库根在哪、安装状态为什么是"未知"这类）。
func (s *Store) List() ([]Mod, string, error) {
	rels, err := s.scanModDirs()
	if err != nil {
		return nil, "", err
	}
	facts := s.installFacts()
	note := facts.note
	// 「装了但当前不生效」的判定要读一遍服务端二进制（30 MB 级），
	// 所以**一次 List() 只读一遍**，所有 mod 共用这份缓存。
	probe := &serverBinaryProbe{root: s.Root}
	// 运行实况：服务端进程自己写的 mods-status.json（同一次 List 只读一遍）。
	live := s.runtimeView()
	if live.note != "" {
		note = strings.TrimSpace(note + "；" + live.note)
	}

	out := make([]Mod, 0, len(rels))
	for _, rel := range rels {
		dir := filepath.Join(s.Dir, filepath.FromSlash(rel))
		item, spec := s.describe(rel, dir)
		key := strings.ToLower(item.ID)
		if src, ok := facts.installed[key]; ok && item.ID != "" {
			item.Installed = true
			item.InstalledNote = src
			// **只有服务端源码、没有注册表记录**的那一路（见 installFacts：`<模块>/mods/<id>/`
			// 说它在盘上，注册表却查无此人）。这是"显示成已装、又卸不掉"的那一类：
			// 卸载的凭据是注册表，没有它就没有备份可还原。标成 Trace，界面显示成「残留」，
			// 卸载时只清服务端源码。
			item.Trace = item.Installed && !facts.managed[key]
			if item.Trace {
				item.InstalledNote = src +
					"；但客户端注册表里没有安装记录 —— 没有还原凭据，客户端这边无法逐字节回退。" +
					"点「卸载」只会清掉这份服务端残留（清完要重新编译服务端），别指望它能回收盘上的文件"
			}
			// 未安装（Installed=false）的 mod **绝不**标 stale：没装就是没装，
			// 那不是"装了但不生效"。
			if facts.compiled[key] {
				item.ServerHooks = true
				s.markServerStale(&item, facts.installedAt[key], probe)
			}
			// 「生效」列（与「安装」列分开，业主 2026-10-07）：
			// 装了不等于生效 —— 含 Go 钩子的要编进服务端程序，纯脚本的要重启服务端。
			switch {
			case item.Trace:
				// 没有安装记录就谈不上"还原成什么样"，也没法保证落位完整 ——
				// 别让它顶着"生效"两个字，那是这整个 bug 的源头。
				item.EffectiveState = "残留（无安装记录）"
				item.EffectiveNote = "服务端源码目录还在、但注册表里没有安装记录：" +
					"既不知道客户端该还原成什么，也不保证服务端这一份是完整的。" +
					"点「卸载」可清掉这份残留；或者重新安装一次让它变成正常的已安装状态"
				item.EffectiveWarn = true
			case item.ServerStale:
				item.EffectiveState = "未生效（需编译服务端）"
				item.EffectiveNote = item.ServerNote
				item.EffectiveWarn = true
			case facts.scripts[key]:
				item.EffectiveState = "重启服务端后生效"
				item.EffectiveNote = "这个 mod 带的是 Lua 规则脚本：服务端启动时读盘，改完重启服务端即生效（不需要重新编译）"
			default:
				item.EffectiveState = "生效"
				item.EffectiveNote = item.InstalledNote
			}
		}
		// 「操作」列的数据源：mod 框架约定包内 settings/ 目录 = 自带管理页。
		// 只读 manifest，不碰文件内容（见 SettingsHint 的注释）。
		item.Settings = s.SettingsHint(item)
		// 启用开关与运行实况（业主 2026-10-11：MOD 页改成与服务端配套的热加载模式）。
		//
		// 勾选状态只认**清单与旗子**（服务端读它之前它就是唯一真源）；在跑与否只认**进程自己
		// 写的实况**。实况过期或没有时保持上面那套本地推断，并把 LiveKnown 留在 false ——
		// 把"上次启动时它在跑"显示成"现在在跑"，正是这套东西要消灭的那类假象。
		if entry, ok := facts.serverEntry[key]; ok && item.ID != "" {
			item.EnableScope = EnableScopeServer
			item.Enabled = entry.Enabled
		}
		if spec != nil && item.Installed && !item.Trace {
			// 客户端那一半自己有一份启停凭据（插件读的那把旗子）。读得出来才谈得上开关：
			// 文件还不存在 = 插件从没运行过，这时候给开关只会让下一次点击写不进任何东西。
			if v, err := modkit.GetClientFlag(s.Client, spec); err == nil {
				item.ClientEnabled = v
				item.ClientFlagKnown = true
				item.EnableScope = joinEnableScope(item.EnableScope, EnableScopeClient)
				if spec.Restart {
					item.NeedsRestart = true
				} else if item.EnableScope == EnableScopeClient {
					// 只有客户端半、且插件按存盘即生效：这一行的翻转本来就是热的。
					item.HotSwitch = true
				}
			} else {
				item.ClientFlagNote = err.Error()
			}
		}
		if item.EnableScope == EnableScopeClient {
			// 纯客户端行：勾选状态就是那把旗子的现场值。
			item.Enabled = item.ClientEnabled
		} else if item.EnableScope == EnableScopeBoth {
			// 两半都管：只关掉一半就报"已启用"，那是把假象显示成事实 —— 取合取。
			item.Enabled = item.Enabled && item.ClientEnabled
		}
		item.Switchable = item.EnableScope != ""
		if rm, ok := live.mods[key]; ok && item.Installed && !item.Trace {
			applyRuntime(&item, rm, live.fresh)
		}
		out = append(out, item)
	}
	sort.Slice(out, func(i, j int) bool {
		if out[i].ID != out[j].ID {
			return out[i].ID < out[j].ID
		}
		return out[i].DirName < out[j].DirName
	})
	return out, note, nil
}

// InvalidateCache 强制使缓存失效，下次 List() 会重新扫描。
// 应在执行导入/删除/安装/卸载等写操作后调用。
//
// 注意：当前实现中 List() 每次都重新扫描，此方法保留作为未来优化扩展点。
func (s *Store) InvalidateCache() {
	s.cacheMu.Lock()
	defer s.cacheMu.Unlock()
	s.cachedItems = nil
	s.cachedNote = ""
	s.cachedMtime = time.Time{}
}

// getDirMtime 获取库目录的最后修改时间。
func (s *Store) getDirMtime() (time.Time, error) {
	fi, err := os.Stat(s.Dir)
	if err != nil {
		return time.Time{}, err
	}
	return fi.ModTime(), nil
}

// describe 汇总单个 mod 目录：**能显示的字段用宽松解析**（坏清单也要让它出现在列表里，
// 否则玩家只看到"少了一个 mod"而不知道原因），**能不能安装用引擎判**。
func (s *Store) describe(rel, dir string) (Mod, *modkit.ClientEnableSpec) {
	item := Mod{DirName: rel, Name: rel}
	var clientEnable *modkit.ClientEnableSpec

	if raw, err := os.ReadFile(filepath.Join(dir, ManifestName)); err == nil {
		var loose struct {
			ID          string                     `json:"id"`
			Version     string                     `json:"version"`
			Name        string                     `json:"name"`
			Author      string                     `json:"author"`
			Description string                     `json:"description"`
			Layers      map[string]json.RawMessage `json:"layers"`
		}
		if err := json.Unmarshal(raw, &loose); err == nil {
			item.ID = loose.ID
			item.Name = firstNonEmpty(loose.Name, loose.ID, rel)
			item.Version = loose.Version
			item.Author = loose.Author
			item.Description = loose.Description
			item.Layers = layerNames(loose.Layers)
		} else {
			item.Problems = append(item.Problems, "mod.json 不是合法 JSON："+err.Error())
		}
	} else {
		item.Problems = append(item.Problems, "读不到 "+ManifestName+"："+err.Error())
	}

	// 权威判定：引擎的 LoadPackage（目录形态）——清单结构 + 每层目录 + 包内文件在不在。
	// 包内 size/sha256 不符只出提示（Manifest2.Warnings），不再算"问题"。
	if m, err := modkit.LoadPackage(dir, true); err != nil {
		item.Problems = append(item.Problems, err.Error())
	} else {
		item.ID = m.ID
		item.Name = firstNonEmpty(m.Name, m.ID, rel)
		item.Version = m.Version
		item.Author = m.Author
		item.Description = m.Description
		item.Layers = m.Layers.Present()
		if m.Layers.Client != nil {
			clientEnable = m.Layers.Client.Enable
		}
		item.Warnings = append(item.Warnings, m.Warnings()...)
	}

	if fi, err := os.Stat(dir); err == nil {
		item.AddedAt = fi.ModTime().Format(time.RFC3339)
	}
	// 文件大小改为快速估算：只统计顶层目录和文件，避免对超大 MOD 递归遍历所有文件。
	// 对于包含数万个文件的 MOD，完整递归可能需要几十秒；快速估算只需几毫秒，
	// 误差通常在可接受范围内（用于展示，不用于精确计量）。
	item.SizeBytes = dirSizeFast(dir)
	return item, clientEnable
}

// Resolve 把一个**唯一键**（库内相对路径，斜杠分隔）解析成库内绝对路径。
//
// 键来自 List 的 DirName，所以正常情况下一定在库内；仍然做一次越界检查：
// 界面上传来的字符串不能被拼成库外的路径（例如 "../../windows"）。
func (s *Store) Resolve(key string) (string, error) {
	k := strings.TrimSpace(strings.ReplaceAll(key, "\\", "/"))
	if k == "" {
		return "", fmt.Errorf("没有指定 mod")
	}
	if strings.HasPrefix(k, "/") || strings.Contains(k, ":") {
		return "", fmt.Errorf("mod 键非法（不许绝对路径）：%q", key)
	}
	full := filepath.Join(s.Dir, filepath.FromSlash(k))
	rel, err := filepath.Rel(s.Dir, full)
	if err != nil {
		return "", err
	}
	if rel == ".." || strings.HasPrefix(rel, ".."+string(filepath.Separator)) || filepath.IsAbs(rel) {
		return "", fmt.Errorf("mod 键越出库目录：%q", key)
	}
	return full, nil
}

// findByKey 在已扫描的列表里按键定位一行（键 = 相对路径）。
func (s *Store) findByKey(key string) (Mod, bool, error) {
	list, _, err := s.List()
	if err != nil {
		return Mod{}, false, err
	}
	want := strings.Trim(strings.ReplaceAll(strings.TrimSpace(key), "\\", "/"), "/")
	for _, m := range list {
		if strings.EqualFold(strings.Trim(m.DirName, "/"), want) {
			return m, true, nil
		}
	}
	return Mod{}, false, nil
}

// scanModDirs 找出库下所有**含 mod.json 的目录**（相对路径，斜杠分隔）。
// 一旦某个目录自己有 mod.json 就不再往里钻，避免把 mod 内部的样例当独立 mod。
func (s *Store) scanModDirs() ([]string, error) {
	depth := s.ScanDepth
	if depth < 1 {
		depth = 1
	}
	var out []string
	var walk func(rel string, left int)
	walk = func(rel string, left int) {
		dir := filepath.Join(s.Dir, filepath.FromSlash(rel))
		ents, err := os.ReadDir(dir)
		if err != nil {
			return // 读不了就跳过，不影响其它 mod
		}
		if rel != "" {
			if _, err := os.Stat(filepath.Join(dir, ManifestName)); err == nil {
				out = append(out, rel)
				return
			}
		}
		if left <= 0 {
			return
		}
		for _, e := range ents {
			if !e.IsDir() || strings.HasPrefix(e.Name(), ".") {
				continue // 点目录（含导入暂存）不算 mod
			}
			child := e.Name()
			if rel != "" {
				child = rel + "/" + e.Name()
			}
			walk(child, left-1)
		}
	}
	walk("", depth)
	sort.Strings(out)
	return out, nil
}

// installedSet 汇总"已通过 modkit 安装"的 mod id → 来源说明。
//
// 事实来源（不发明新状态）：
//   - 客户端/其它层：<客户端>\.launcher-mods\modkit\registry.json（modkit.LoadRegistry）；
//   - 服务端层：<服务端模块>\mods\<id>\（modkit.ListInstalledMods）。
//
// 任何一处读不了都不报错：安装状态退化成"未装"，并把原因写进说明里
// （列表能用远比"因为一个读不到就整页空着"重要）。
func (s *Store) installedSet() (map[string]string, string) {
	f := s.installFacts()
	return f.installed, f.note
}

// installFacts 是列表要用到的两类事实：装没装、以及**要不要编进服务端二进制**。
//
// 与 installedSet 同源（第一次实现就是它），只是多带出 stale 判定要用的两个索引：
//   - compiled：这个 mod 有没有"要编进二进制"的条目（见 recHasServerCompile）；
//   - scripts：这个 mod 有没有"落盘即生效"的 Lua 规则脚本条目（只该提示重启服务端）；
//   - installedAt：注册表记录的安装时间，用来跟服务端程序的 mtime 比。
type installFacts struct {
	installed   map[string]string    // id（小写）→ 来源说明
	managed     map[string]bool      // id（小写）→ 客户端注册表里有安装记录（= 有还原凭据）
	compiled    map[string]bool      // id（小写）→ 含要编进服务端二进制的条目
	scripts     map[string]bool      // id（小写）→ 含 Lua 规则脚本条目（不参与编译）
	installedAt map[string]time.Time // id（小写）→ 注册表记录的安装时间（可能为零值）
	// serverEntry：<服务端模块>\mods\<id>\ 里那一份的完整条目（含 enabled.json 的勾选）。
	// 有它 = 这个 mod 在服务端清单的管辖范围内，界面才允许给它开关。
	serverEntry map[string]modkit.ModEntry
	note        string
}

func (f installFacts) has(key string) bool { return f.managed[key] }

// installFacts 汇总"已装"与"要编进服务端二进制"两类事实（一次 List() 只算一遍）。
func (s *Store) installFacts() installFacts {
	f := installFacts{
		installed:   map[string]string{},
		managed:     map[string]bool{},
		compiled:    map[string]bool{},
		scripts:     map[string]bool{},
		installedAt: map[string]time.Time{},
		serverEntry: map[string]modkit.ModEntry{},
	}
	var notes []string

	if strings.TrimSpace(s.Client) != "" {
		if reg, err := modkit.LoadRegistry(s.Client); err != nil {
			notes = append(notes, "读 modkit 注册表失败（安装状态按未装显示）："+err.Error())
		} else {
			for i := range reg.Mods {
				rec := reg.Mods[i]
				key := strings.ToLower(rec.ID)
				f.installed[key] = "已通过 modkit 安装（客户端注册表）"
				f.managed[key] = true
				if recHasServerCompile(&rec) {
					f.compiled[key] = true
				}
				if recHasServerScript(&rec) {
					f.scripts[key] = true
				}
				if ts, perr := time.Parse(time.RFC3339, strings.TrimSpace(rec.InstalledAt)); perr == nil {
					f.installedAt[key] = ts
				}
			}
		}
	} else {
		notes = append(notes, "没有配置游戏客户端目录：安装状态只反映服务端层")
	}

	if strings.TrimSpace(s.Root) != "" {
		if layout, err := modkit.ServerModsLayout(s.Root); err == nil {
			if mods, _, err := modkit.ListInstalledMods(layout.ModuleDir); err == nil {
				for _, m := range mods {
					key := strings.ToLower(m.ID)
					f.serverEntry[key] = m
					if _, ok := f.installed[key]; !ok {
						f.installed[key] = "服务端层源码已落位（" + m.Dir + "）"
					}
					// 服务端落位目录里的 mod.json 声明了 Go 钩子 ⇒ 它同样要编进二进制。
					// 这条补的是"只从服务端层看出已装"的情形（客户端注册表读不到时）。
					if len(m.Hooks) > 0 {
						f.compiled[key] = true
					}
				}
			}
		}
	}
	f.note = strings.Join(notes, "；")
	return f
}

// recHasServerCompile 报告这条注册表记录里有没有"要编进服务端二进制"的条目。
//
// 判据（业主 2026-10-06）：entries 里 kind 带 `server.` 前缀、且**不是** server.script。
//   - server.package 是落位的 Go 包（会被 mods/zz_mods_gen.go import 进服务端）⇒ 要重编译；
//   - server.script 是 Lua 规则脚本，服务端**启动时读盘**、不参与编译 ⇒ 它只该提示
//     "重启服务端生效"，绝不能报 stale（否则每个纯规则 mod 都会挂一条假警报）。
func recHasServerCompile(rec *modkit.ModRecord) bool {
	if rec == nil {
		return false
	}
	for _, e := range rec.Entries {
		if strings.HasPrefix(e.Kind, "server.") && e.Kind != modkit.KindServerScript {
			return true
		}
	}
	return false
}

// recHasServerScript 报告这条注册表记录里有没有"落盘即生效"的 Lua 规则脚本条目。
//
// 为什么要单独一位（业主 2026-10-07「安装和生效分两列」）：这类 mod 不参与编译，
// 但**要重启服务端**才生效 —— 它既不该显示成"未生效（需编译）"，也不该显示成"生效"。
func recHasServerScript(rec *modkit.ModRecord) bool {
	if rec == nil {
		return false
	}
	for _, e := range rec.Entries {
		if e.Kind == modkit.KindServerScript {
			return true
		}
	}
	return false
}

// markServerStale 判定并填上"装了但当前不生效"。
func (s *Store) markServerStale(item *Mod, installedAt time.Time, probe *serverBinaryProbe) {
	stale, note := probe.stale(item.ID, installedAt)
	if !stale {
		return
	}
	item.ServerStale = true
	item.ServerNote = note
}

// ---------------------------------------------------------------------------
// 「装了但当前不生效」的判据（ServerStale）
// ---------------------------------------------------------------------------

// serverBinaryProbe 是**一次 List() 只读一遍**服务端二进制的缓存。
//
// 为什么要缓存：服务端程序是 30 MB 级的 exe，而"这个 mod 的 id 在不在里面"这条判据
// 要全文搜一遍；每个 mod 各读一次会白读几十遍。惰性加载：没有任何 mod 需要编译时
// 一个字节都不读。
type serverBinaryProbe struct {
	root string
	once bool

	path string    // 解析出来的服务端程序路径（解析失败时可能为空）
	data []byte    // 全文（判据是 bytes.Contains，只读一遍）
	mod  time.Time // 程序 mtime
	err  error     // 读不到/不是文件时的原因

	// modsDir / modsDirOnce：<服务端模块>/mods 的解析结果（惰性，只算一次）。
	// 判据③要拿"本 mod 的源码文件时间"当参照物，它就在这个目录下面。
	modsDir     string
	modsDirOnce bool
}

// load 惰性读入服务端程序（只做一次）。
func (p *serverBinaryProbe) load() {
	if p.once {
		return
	}
	p.once = true
	p.path = resolveServerBinaryPath(p.root)
	if p.path == "" {
		p.err = fmt.Errorf("没有配置启动器根目录，无法定位服务端程序")
		return
	}
	fi, err := os.Stat(p.path)
	if err != nil {
		p.err = err
		return
	}
	if fi.IsDir() {
		p.err = fmt.Errorf("路径是个目录，不是服务端程序")
		return
	}
	p.mod = fi.ModTime()
	data, err := os.ReadFile(p.path)
	if err != nil {
		p.err = err
		return
	}
	p.data = data
}

// modSourceNewest 返回该 mod 在服务端模块里的源码目录（`<模块>/mods/<id>/`）中**最新的文件时间**。
//
// 为什么需要它：判据③原先拿注册表的 InstalledAt 当参照物，而 InstalledAt 记的是"这个包被装了一次"
// —— 任何一次重装都会刷新它，**哪怕服务端 Go 源码逐字节没变**。2026-10-07 现场：只把客户端的
// 难度倍率从 ×10 改成 ×3、重打一次包（服务端 mod.go / config.json 一个字节没动），程序立刻被判
// "未生效"；而重编又产出逐字节相同的程序，发布那步按"内容一致"直接返回（见
// serverbuild.PublishPVFDefault），程序 mtime 一动不动 —— 面板于是**永远**卡在
// 「未生效（需编译服务端）」，玩家点多少次「强制编译服务端」都修不好。
//
// 真正的编译输入是这个 mod 自己的源码文件（含 `go:embed` 进去的 config.json），
// 所以"程序比它们还早"才等价于"那次落位之后没重编过"。
//
// 第二个返回值为 false 表示定位不到源码目录（没有 root / 模块目录不存在 / mod 没落位），
// 调用方应退回旧口径（InstalledAt），而不是当成"没有源码、不用编"。
func (p *serverBinaryProbe) modSourceNewest(modID string) (time.Time, bool) {
	if strings.TrimSpace(modID) == "" || strings.TrimSpace(p.root) == "" {
		return time.Time{}, false
	}
	if !p.modsDirOnce {
		p.modsDirOnce = true
		if layout, err := modkit.ServerModsLayout(p.root); err == nil {
			p.modsDir = layout.ModsDir
		}
	}
	if p.modsDir == "" {
		return time.Time{}, false
	}
	var newest time.Time
	found := false
	_ = filepath.WalkDir(filepath.Join(p.modsDir, modID), func(_ string, d os.DirEntry, err error) error {
		if err != nil {
			return nil // 读不到的条目跳过；到底有没有源码由 found 决定
		}
		if d.IsDir() {
			return nil
		}
		info, ierr := d.Info()
		if ierr != nil {
			return nil
		}
		if info.ModTime().After(newest) {
			newest = info.ModTime()
		}
		found = true
		return nil
	})
	if !found {
		return time.Time{}, false
	}
	return newest, true
}

// stale 判定某个已装的、含编译期钩子的 mod 是否"当前不生效"。
//
// 规则（业主 2026-10-06，三条满足**任一**即 stale）：
//  1. 服务端程序不存在/不可读；
//  2. 程序里搜不到该 mod 的 id 字符串（bytes.Contains，全文只读一遍）——
//     这是**可靠判据**：mod 的 modID 常量会以字符串形式进二进制，本机实测
//     odyssey.hardcore 在那颗含它的二进制里能搜到、在 10-05 的预编译包里搜不到；
//  3. 程序的 mtime 早于**这个 mod 服务端源码的最新文件时间** ⇒ 那次落位之后没重编过。
//
// 判据③的参照物在 2026-10-07 从"注册表的 InstalledAt"换成了"mod 自己的源码文件时间"：
// InstalledAt 记的是"这个包被装了一次"，任何重装（哪怕服务端 Go 源码逐字节没变、只改了
// 客户端层）都会刷新它，于是程序只要没跟着重编就被判"未生效"；而源码没变时重编产出的是
// 逐字节相同的程序、发布那步对相同内容不重写盘（serverbuild.PublishPVFDefault），
// 程序 mtime 永远追不上 —— 面板于是**永远**卡在「未生效（需编译服务端）」，
// 玩家点多少次「强制编译服务端」都修不好（2026-10-07 实机现场）。
// 源码文件才是真正的编译输入；定位不到源码目录时退回 InstalledAt（旧口径，粗糙但保守）。
//
// 判定顺序按"证据从硬到软"排：读不到 → 搜不到 → 时间戳。这样常见现场
// （预编译包里没有这个 mod）给出的正是最准确的那句话。
func (p *serverBinaryProbe) stale(modID string, installedAt time.Time) (bool, string) {
	modID = strings.TrimSpace(modID)
	if modID == "" {
		return false, ""
	}
	if strings.TrimSpace(p.root) == "" {
		// 没有启动器根就无从定位服务端程序：不猜、不报 stale
		//（否则每个 server 层 mod 都挂一条假警报，比不显示更糟）。
		return false, ""
	}
	p.load()

	const tail = "；点「更新」页的「强制编译服务端」后重启即生效"
	switch {
	case p.err != nil:
		return true, fmt.Sprintf("读不到服务端程序（%s：%v）→ 含 Go 钩子的部分当前不生效", p.path, p.err) + tail
	case !bytes.Contains(p.data, []byte(modID)):
		return true, "服务端程序里没有这个 mod（未编译，或已被预编译包覆盖）→ 当前不生效" + tail
	}
	// 走到这里 = 程序里确实有这个 mod（判据②，直接证据）。剩下只回答"是不是这一版"。
	// 优先拿本 mod 的源码文件时间当参照；取不到才退回注册表的安装时间。
	ref, what := time.Time{}, ""
	if src, ok := p.modSourceNewest(modID); ok {
		ref, what = src, "服务端源码（"+src.Format(time.RFC3339)+"）"
	} else if !installedAt.IsZero() {
		ref, what = installedAt, "安装时间（"+installedAt.Format(time.RFC3339)+"）"
	}
	if !ref.IsZero() && p.mod.Before(ref) {
		return true, fmt.Sprintf("服务端程序（%s）比这个 mod 的%s还早，那次落位之后没重编过→ 当前不生效",
			p.mod.Format(time.RFC3339), what) + tail
	}
	return false, ""
}

// resolveServerBinaryPath 解析"当前会用的服务端程序"的完整路径。
//
// **复用仓库既有的解析函数**，不自己发明规则：
//   - internal/config/config.go:455 ServerBinaryRel —— 读 <启动器根>/server/launcher.local.json 的 server_binary；
//   - internal/config/config.go:373 ResolveServerPath —— 以 <启动器根>/server 为基准把相对路径展开；
//   - internal/config/config.go:354 DefaultServerBinary —— 没配置时的上游默认程序
//     （work/dfo-lan/bin/wireprobe-pvf.exe，config.go:523 pickDefaultServerBinary 同款兜底）。
//
// 退化路径（只在上面都取不到文件时用）：<root>/server/work/dfo-lan/bin/wireprobe-pvf.exe ——
// 也就是 DefaultServerBinary 在启动器根下的展开。额外认一次"root 传的其实是**服务端模块根**"
// （modkit CLI 的 --root 允许这种形态）的情形，免得判据整个失效。
func resolveServerBinaryPath(root string) string {
	root = strings.TrimSpace(root)
	if root == "" {
		return ""
	}
	rel := config.ServerBinaryRel(root)
	if rel == "" {
		rel = config.DefaultServerBinary
	}
	p := config.ResolveServerPath(root, rel)
	if isRegularFile(p) {
		return p
	}
	if layout, err := modkit.ServerModsLayout(root); err == nil {
		// 退化：按服务端模块根再展开一次默认程序（work/dfo-lan/ 那一段不再需要）。
		alt := filepath.Join(layout.ModuleDir,
			filepath.FromSlash(strings.TrimPrefix(config.DefaultServerBinary, "work/dfo-lan/")))
		if isRegularFile(alt) {
			return alt
		}
	}
	return p
}

// isRegularFile 报告路径存在且是普通文件（目录不算）。
func isRegularFile(p string) bool {
	fi, err := os.Stat(p)
	return err == nil && !fi.IsDir()
}

// ---------------------------------------------------------------------------
// 小组件
// ---------------------------------------------------------------------------

// layerNames 把 layers 对象的键按引擎的稳定顺序排出来（未知层排在后面）。
func layerNames(layers map[string]json.RawMessage) []string {
	var known, unknown []string
	for _, name := range modkit.AllLayers {
		if _, ok := layers[name]; ok {
			known = append(known, name)
		}
	}
	for name := range layers {
		ok := false
		for _, k := range modkit.AllLayers {
			if k == name {
				ok = true
				break
			}
		}
		if !ok {
			unknown = append(unknown, name)
		}
	}
	sort.Strings(unknown)
	return append(known, unknown...)
}

func dirSize(dir string) int64 {
	var n int64
	_ = filepath.WalkDir(dir, func(_ string, d os.DirEntry, err error) error {
		if err != nil || d.IsDir() {
			return nil
		}
		if fi, err := d.Info(); err == nil {
			n += fi.Size()
		}
		return nil
	})
	return n
}

// dirSizeFast 快速估算目录大小：只统计顶层文件和一层子目录，不递归深入。
//
// 为什么需要它：对于包含数万个文件的超大 MOD（如资源包、材质包），完整递归遍历
// 可能需要几十秒甚至几分钟；而快速估算只需几毫秒，误差通常在可接受范围内
// （用于界面展示，不用于精确计量）。
//
// 策略：
//   - 统计所有顶层文件的大小
//   - 对每个子目录，使用 os.Stat 获取目录本身的元数据（不含内容）
//   - 如果目录有元数据大小则使用，否则估算为 0
//
// 这样既避免了深度递归，又能给出一个合理的近似值。
func dirSizeFast(dir string) int64 {
	var n int64
	ents, err := os.ReadDir(dir)
	if err != nil {
		return 0
	}
	for _, e := range ents {
		if e.IsDir() {
			// 子目录：只取目录项本身的元数据，不递归
			full := filepath.Join(dir, e.Name())
			if fi, err := os.Stat(full); err == nil && !fi.IsDir() {
				n += fi.Size()
			}
			// 如果是目录且没有文件大小信息，就跳过（估算为 0）
		} else {
			// 文件：直接累加
			if fi, err := e.Info(); err == nil {
				n += fi.Size()
			}
		}
	}
	return n
}

func firstNonEmpty(values ...string) string {
	for _, v := range values {
		if s := strings.TrimSpace(v); s != "" {
			return s
		}
	}
	return ""
}

// HumanSize 把字节数写成人话（界面上的"大小"列用）。
func HumanSize(n int64) string {
	const unit = 1024
	if n < unit {
		return fmt.Sprintf("%d B", n)
	}
	units := []string{"KB", "MB", "GB", "TB"}
	v := float64(n)
	for _, u := range units {
		v /= unit
		if v < unit {
			return fmt.Sprintf("%.1f %s", v, u)
		}
	}
	return fmt.Sprintf("%.1f PB", v/unit)
}
