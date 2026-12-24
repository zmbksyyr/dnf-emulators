package modlib

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"time"

	"dfolauncher/internal/modkit"
)

// 本文件读**服务端进程自己写出的实况文件** `<服务端模块>\runtime\mods-status.json`，
// 把「勾了没勾」和「到底在不在跑」分成两件事显示。
//
// 为什么不让启动器继续自己猜：界面原先只有 serverBinaryProbe（全文搜 30MB 的 exe 找 mod id
// + 比 mtime），那能回答"编没编进这份二进制"，回答不了"运行中的进程此刻还在这个 mod 上
// 派发钩子吗"。服务端 2026-10-11 起每秒轮询 `mods/enabled.json` 并把 live 集合迁过去，
// 同时把事实写进这份文件（迁移后立刻写 + 每 15 秒心跳重写），于是"在跑 / 需重启 / 需重编译"
// 第一次有了**权威来源**，而不是启动器的推断。
//
// 字段名与服务端 internal/servermod 的 JSON 标签逐一对应；这里只读不写，
// 写的那一半在 modkit（SetModEnabled）。

// StatusFileName 是实况文件名（与服务端 servermod.StatusFileName 同值）。
const StatusFileName = "mods-status.json"

// statusHeartbeat 与服务端的心跳间隔一致：它什么都没变也会按这个节奏重写，
// 为的就是让人能凭 writtenAt 分辨"进程还活着"和"这是上次启动留下的尸体"。
const statusHeartbeat = 15 * time.Second

// statusStaleAfter 是判"实况过期"的窗口：三个心跳周期没重写就当作服务端没在跑。
// 留三倍而不是正好 15 秒，是因为写文件与读文件跨进程，偶尔会撞上一次调度延迟。
const statusStaleAfter = 3 * statusHeartbeat

// RuntimeMod 是实况文件里一个 mod 的实况。
type RuntimeMod struct {
	ID         string   `json:"id"`
	Declared   []string `json:"declared,omitempty"`
	Registered []string `json:"registered,omitempty"`
	Scripts    []string `json:"scripts,omitempty"`
	// Enabled 是清单意图（勾没勾），Live 是本进程是否真的在派发它的钩子。
	Enabled bool `json:"enabled"`
	Live    bool `json:"live"`
	// HasCleanup = 它登记了 server.shutdown；没有收尾钩子的 mod 一被关掉就再也热不回来。
	HasCleanup bool `json:"hasCleanup,omitempty"`
	DirtyBoot  bool `json:"dirtyBoot,omitempty"`
	// RequiresRebuild 只在"磁盘上有带钩子的 mod.json、本进程却一个钩子都没有"时为真。
	RequiresRebuild bool   `json:"requiresRebuild,omitempty"`
	RequiresRestart bool   `json:"requiresRestart,omitempty"`
	Note            string `json:"note,omitempty"`
}

// RuntimeSelf 是"正在跑的这份服务端程序"的身份。
type RuntimeSelf struct {
	ServerVersion string `json:"serverVersion"`
	ExePath       string `json:"exePath,omitempty"`
	ExeSizeBytes  int64  `json:"exeSizeBytes,omitempty"`
	ExeModifiedAt string `json:"exeModifiedAt,omitempty"`
	ExeSHA256     string `json:"exeSha256,omitempty"`
	PID           int    `json:"pid"`
	StartedAt     string `json:"startedAt"`
}

// RuntimeStatus 是实况文件的全部结构（多出来的字段忽略，少字段的兼容性由默认值兜）。
type RuntimeStatus struct {
	Schema      int          `json:"schema"`
	WrittenAt   string       `json:"writtenAt"`
	Self        RuntimeSelf  `json:"self"`
	EnabledFile string       `json:"enabledFile,omitempty"`
	EnabledNote string       `json:"enabledNote,omitempty"`
	Disabled    []string     `json:"disabled,omitempty"`
	Mods        []RuntimeMod `json:"mods"`
	Summary     string       `json:"summary"`
}

// LoadRuntimeStatus 读实况文件。
//
// **读不到不是错误**：服务端没启动过就没有这个文件，而 MOD 页照样得能用 ——
// 这时返回 (零值, 说明, nil)，界面退回启动器自己的推断并显示这句说明。
func LoadRuntimeStatus(moduleDir string) (RuntimeStatus, string, error) {
	var st RuntimeStatus
	if strings.TrimSpace(moduleDir) == "" {
		return st, "没有定位到服务端模块目录：读不到运行实况，生效状态按本地推断显示", nil
	}
	path := filepath.Join(moduleDir, "runtime", StatusFileName)
	b, err := os.ReadFile(path)
	if os.IsNotExist(err) {
		return st, fmt.Sprintf("没有 %s（服务端还没启动过，或它是不带热开关的旧版程序）：生效状态按本地推断显示", StatusFileName), nil
	}
	if err != nil {
		return st, "", err
	}
	if err := json.Unmarshal(b, &st); err != nil {
		// 解析坏了同样退回推断，但要说清楚：文件在、内容读不懂，
		// 这通常意味着服务端与启动器不是同一代。
		return RuntimeStatus{}, fmt.Sprintf("%s 解析失败（服务端程序可能与启动器不同代）：%v", StatusFileName, err), nil
	}
	if !st.Fresh() {
		note := fmt.Sprintf("%s 是 %s 写的，超过 %s 没更新：服务端进程现在没在跑，下面的生效状态是上一次启动的",
			StatusFileName, writtenAtText(st.WrittenAt), statusStaleAfter)
		return st, note, nil
	}
	return st, "", nil
}

// Fresh 报告 writtenAt 是否还在心跳窗口内（= 写它的那个进程还活着）。
func (st RuntimeStatus) Fresh() bool {
	ts, err := time.Parse(time.RFC3339, strings.TrimSpace(st.WrittenAt))
	if err != nil {
		return false
	}
	return time.Since(ts) <= statusStaleAfter
}

// writtenAtText 把 writtenAt 变成能读的一句话，解析不了就原样带出去（不编造时间）。
func writtenAtText(raw string) string {
	raw = strings.TrimSpace(raw)
	if raw == "" {
		return "（没有写入时间）"
	}
	if ts, err := time.Parse(time.RFC3339, raw); err == nil {
		return ts.Local().Format("2006-01-02 15:04:05")
	}
	return raw
}

// index 把 mods 数组按 id（小写）收成表，供 List() 逐行合并。
func (st RuntimeStatus) index() map[string]RuntimeMod {
	out := make(map[string]RuntimeMod, len(st.Mods))
	for _, m := range st.Mods {
		if id := strings.ToLower(strings.TrimSpace(m.ID)); id != "" {
			out[id] = m
		}
	}
	return out
}

// runtimeNote 是"这一行为什么显示成这样"的一句话，优先用服务端自己写的 Note。
func (rm RuntimeMod) runtimeNote() string {
	if strings.TrimSpace(rm.Note) != "" {
		return rm.Note
	}
	switch {
	case rm.RequiresRebuild:
		return "磁盘上有它的服务端钩子声明，但运行中的程序里没有：要重新编译服务端"
	case rm.Live:
		return "服务端进程正在派发它的钩子（翻开关不用重启）"
	case !rm.Enabled:
		return "已停用：服务端不再派发它的钩子；重新打开当场恢复"
	case rm.RequiresRestart:
		return "勾选已经写进清单，但这个 mod 需要重启服务端才与清单一致"
	default:
		return "勾选已写进清单，等服务端下一次读取（每秒一次）"
	}
}

// runtimeView 是一次列表要用的实况视图（同一次 List 只读一遍文件）。
type runtimeView struct {
	mods  map[string]RuntimeMod
	fresh bool
	note  string
}

// runtimeView 定位服务端模块并读出实况。
//
// 三条退路都必须**留下 note**：没有实况时界面的「生效」列还是本地推断，
// 玩家有权知道它不是进程报的事实（否则一次没启动的服务端就会被读成"mod 没生效"）。
func (s *Store) runtimeView() runtimeView {
	v := runtimeView{mods: map[string]RuntimeMod{}, note: "没有服务端运行实况，生效状态按本地推断显示"}
	if strings.TrimSpace(s.Root) == "" {
		v.note = "没有配置启动器根目录：读不到服务端运行实况，生效状态按本地推断显示"
		return v
	}
	layout, err := modkit.ServerModsLayout(s.Root)
	if err != nil {
		v.note = "定位服务端模块目录失败（" + err.Error() + "）：生效状态按本地推断显示"
		return v
	}
	st, note, err := LoadRuntimeStatus(layout.ModuleDir)
	if err != nil {
		v.note = "读服务端运行实况失败（" + err.Error() + "）：生效状态按本地推断显示"
		return v
	}
	v.fresh = st.Fresh()
	v.mods = st.index()
	if note != "" {
		v.note = note
	} else if !v.fresh {
		v.note = "服务端进程现在没在跑，生效状态按本地推断显示"
	} else {
		v.note = ""
	}
	return v
}

// applyRuntime 用进程报的实况覆盖这一行的「生效」列。
//
// 只在 fresh 时覆盖：实况文件是**那个进程**写的，进程没了它就成了历史，
// 而历史不能冒充现状（把"上次启动时它在跑"显示成"现在在跑"，是这套东西要消灭的假象）。
func applyRuntime(item *Mod, rm RuntimeMod, fresh bool) {
	if !fresh {
		return
	}
	item.LiveKnown = true
	item.Live = rm.Live
	// 热生效的判据不在启动器这侧发明：本进程登记了它的钩子、且这次迁移没留缺口，
	// 翻转就是当场生效。
	item.HotSwitch = len(rm.Registered) > 0 && !rm.RequiresRestart
	switch {
	case rm.RequiresRebuild:
		item.EffectiveState = "未生效（需编译服务端）"
		item.EffectiveWarn = true
	case rm.Live:
		item.EffectiveState = "生效中"
		item.EffectiveWarn = false
	case !rm.Enabled:
		item.EffectiveState = "已停用"
		item.EffectiveWarn = false
	case rm.RequiresRestart:
		item.EffectiveState = "待重启生效"
		item.EffectiveWarn = true
	default:
		item.EffectiveState = "待服务端读取"
		item.EffectiveWarn = true
	}
	item.EffectiveNote = rm.runtimeNote()
	// 进程自己写了话 ⇒ 这一行还有缺口（脚本没装载、上次停用没撤销、热开关管不到它……）。
	// 状态词可以仍是"生效中"，但只要 note 非空就用警示色，界面才会把那行说明渲染出来：
	// "绿 = 什么都不用再做"是玩家唯一会当真的信号，不能让它盖住进程报出来的半件事。
	if strings.TrimSpace(rm.Note) != "" {
		item.EffectiveWarn = true
	}
}
