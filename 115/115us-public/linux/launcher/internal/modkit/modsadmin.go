package modkit

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"time"
)

// 本文件实现**启用/禁用清单**（mods/enabled.json）与管理器需要的只读视图。
//
// # 为什么启用/禁用是"运行期门禁"而不是"编译期裁剪"
//
// 服务端 mod 是编译进二进制的。如果勾选要重编译，玩家在管理器里点一下就得等一次
// `go build`——不能接受。所以：
//
//   - 装/卸（决定"编译进哪些"）由 modkit install/uninstall 负责，会重编译；
//   - 开/关（决定"这个 mod 现在还在派发钩子吗"）由这份清单负责，**服务端按秒读它**，
//     翻开关既不重编译也不重启（2026-10-11 起；旧口径"只要重启服务端"已作废）。
//
// 服务端侧的实现：`internal/servermod`（清单 + live 集合 + Reconcile）与
// `cmd/wireprobe/servermod_live.go`（按秒轮询，并把实况写进 `runtime/mods-status.json`，
// 启动器界面读的就是那份）。两侧共用同一份文件与同一套语义（**禁用名单**，不是启用名单）。
//
// 唯一还要求重启的方向：被关掉的 mod 没登记 server.shutdown（boot 的逆操作），
// 那份 boot 副作用撤不回来，服务端会**拒绝**再打开它并在实况里标 requiresRestart。
//
// # 为什么是禁用名单
//
// 新装的 mod 默认启用；文件缺失/损坏也一律按"全部启用"处理。
// 用启用名单的话，任何一次写坏都等于"把所有 mod 关掉"，玩家会以为 mod 全丢了。

// EnabledFileSchema 是启用清单的结构版本（与服务端侧一致）。
const EnabledFileSchema = 1

// EnabledFileName 是启用清单的文件名（与各 mod 源码同处 mods/ 目录）。
const EnabledFileName = "enabled.json"

// EnabledState 是 enabled.json 的结构。
type EnabledState struct {
	Schema   int      `json:"schema"`
	Disabled []string `json:"disabled"`
	// UpdatedAt / UpdatedBy 供管理器写回时留痕（谁在什么时候动的）。
	UpdatedAt string `json:"updatedAt,omitempty"`
	UpdatedBy string `json:"updatedBy,omitempty"`
}

// ModEntry 是管理器列表里的一个已装服务端 mod。
type ModEntry struct {
	ID      string   `json:"id"`
	Name    string   `json:"name"`
	Version string   `json:"version"`
	Layers  []string `json:"layers"`
	// Enabled 是勾选状态（true = 清单没把它列进禁用名单）。
	//
	// 它回答的是"玩家要它开"，不回答"它现在真的在跑"：后者取自服务端进程写的
	// runtime/mods-status.json（见启动器 internal/modlib/status.go），两者可以不一致
	// —— 例如一个没有收尾钩子的 mod 被关掉之后，再打开会被拒绝，那时它已启用但仍不跑。
	Enabled bool `json:"enabled"`
	// Hooks 是该 mod 声明的服务端钩子（从 mod.json 读；读不到就为空）。
	Hooks []string `json:"hooks,omitempty"`
	// Permissions 是它声明的权限（展示给玩家看它要动什么）。
	Permissions []string `json:"permissions,omitempty"`
	// Requires 是它的依赖。
	Requires []string `json:"requires,omitempty"`
	// Dir 是它在服务端模块里的源码目录（相对模块根的斜杠路径）。
	Dir string `json:"dir"`
	// NeedsRebuildOnChange 恒为 false：改启用状态**不需要**重编译。
	// 留着这个字段是为了让管理器把"装卸要重编译 / 开关不要"这件事显式化。
	NeedsRebuildOnChange bool `json:"needsRebuildOnChange"`
	// Drift 报告本 mod 的清单与现状不一致的原因（空=正常）。
	Drift string `json:"drift,omitempty"`
}

// EnabledListPath 返回启用清单的完整路径。
func EnabledListPath(moduleDir string) string {
	return filepath.Join(moduleDir, ServerModsDir, EnabledFileName)
}

// LoadEnabledState 读启用清单。文件不存在/损坏时返回"空禁用名单"并给出说明，
// **不是**错误——语义与服务端侧一致（按全部启用处理）。
func LoadEnabledState(moduleDir string) (EnabledState, string, error) {
	path := EnabledListPath(moduleDir)
	st := EnabledState{Schema: EnabledFileSchema}
	b, err := os.ReadFile(path)
	if os.IsNotExist(err) {
		return st, "没有 " + EnabledFileName + "（按全部启用处理）", nil
	}
	if err != nil {
		return st, "", err
	}
	if err := json.Unmarshal(b, &st); err != nil {
		return EnabledState{Schema: EnabledFileSchema},
			fmt.Sprintf("%s 解析失败（按全部启用处理）：%v", EnabledFileName, err), nil
	}
	return st, "", nil
}

// SetModEnabled 写回启用清单（管理器勾选/取消勾选）。
//
// 读-改-写 + 原子落盘（tmp 再 rename），避免与服务端或另一次点击并发写坏。
func SetModEnabled(moduleDir, modID string, enabled bool, updatedBy string) error {
	modID = strings.TrimSpace(modID)
	if !validID(modID) {
		return fmt.Errorf("非法 mod id：%q", modID)
	}
	st, _, err := LoadEnabledState(moduleDir)
	if err != nil {
		return err
	}
	set := map[string]bool{}
	for _, id := range st.Disabled {
		if id = strings.TrimSpace(id); id != "" {
			set[id] = true
		}
	}
	if enabled {
		delete(set, modID)
	} else {
		set[modID] = true
	}
	out := EnabledState{Schema: EnabledFileSchema, UpdatedBy: updatedBy}
	out.UpdatedAt = time.Now().UTC().Format(time.RFC3339)
	for id := range set {
		out.Disabled = append(out.Disabled, id)
	}
	sort.Strings(out.Disabled)

	b, err := json.MarshalIndent(out, "", "  ")
	if err != nil {
		return err
	}
	modsDir := filepath.Join(moduleDir, ServerModsDir)
	if err := os.MkdirAll(modsDir, 0o755); err != nil {
		return err
	}
	path := EnabledListPath(moduleDir)
	// **tmp + rename**，不是就地写：服务端按秒读这份清单，而它记文件指纹（存在/大小/mtime）
	// 来决定要不要重读 —— 一次读坏也会把指纹记成"已经看过这份了"。半截文件撞上那一次，
	// 后果是这次点击被**永久静默忽略**（名单没变、界面无反馈），比报错难查一个数量级。
	// 服务端自己写这份文件走的就是同一条原子路径（internal/servermod.SetModEnabled）。
	tmp := path + ".tmp"
	if err := os.WriteFile(tmp, append(b, '\n'), 0o644); err != nil {
		return err
	}
	if err := os.Rename(tmp, path); err != nil {
		_ = os.Remove(tmp)
		return err
	}
	return nil
}

// ListInstalledMods 汇总"已安装的服务端 mod"及其启用状态，供管理器渲染。
//
// 事实来源（不发明第四处）：
//   - 装了哪些：服务端模块 mods/<id>/ 目录（每个目录一个 mod）；
//   - 元数据：该 mod 的 mod.json（可能在 <模块>/mods/<id>/ 里，也可能只在包里）；
//   - 开不开：mods/enabled.json。
//
// mod.json 可能不在落位目录里（modkit 只落位 server/ 层源码），
// 这时元数据退化为"只有 id + 层=server"，并在 Drift 里说明——
// 管理器应当把 Drift 显示出来，而不是假装信息完整。
func ListInstalledMods(moduleDir string) ([]ModEntry, string, error) {
	modsDir := filepath.Join(moduleDir, ServerModsDir)
	entries, err := os.ReadDir(modsDir)
	if err != nil && !os.IsNotExist(err) {
		return nil, "", err
	}
	st, note, err := LoadEnabledState(moduleDir)
	if err != nil {
		return nil, "", err
	}
	disabled := map[string]bool{}
	for _, id := range st.Disabled {
		disabled[id] = true
	}

	var out []ModEntry
	for _, e := range entries {
		if !e.IsDir() || !validID(e.Name()) {
			continue
		}
		id := e.Name()
		dir := filepath.Join(modsDir, id)
		// 与编译扫描用同一道判据：只有带来源标记或组织文件的目录才算"已装 mod"。
		// 否则 mods/examples/（示例源码）与历史遗留的 mods/scripts/（规则脚本旧落位目录；
		// 2026-10-06 起脚本已改到**启动器根**的 mods/）会被误报成 mod。
		hasOwner := fileExists(filepath.Join(dir, serverModOwnerFile))
		hasManifest := fileExists(filepath.Join(dir, ManifestFile))
		if !hasOwner && !hasManifest {
			continue
		}
		entry := ModEntry{
			ID:                   id,
			Name:                 id,
			Layers:               []string{LayerServer},
			Enabled:              !disabled[id],
			Dir:                  filepath.ToSlash(filepath.Join(ServerModsDir, id)),
			NeedsRebuildOnChange: false,
		}
		// 尽力补元数据：落位目录里的 mod.json（modkit 目前不落位它，
		// 但手工放的或将来落位的都能被识别）。
		if m, err := loadManifestInDir(filepath.Join(modsDir, id)); err == nil && m != nil {
			entry.Name = m.Name
			entry.Version = m.Version
			entry.Layers = m.Layers.Present()
			entry.Permissions = append([]string(nil), m.Permissions...)
			entry.Requires = append([]string(nil), m.Requires...)
			if m.Layers.Server != nil {
				for _, h := range m.Layers.Server.Hooks {
					entry.Hooks = append(entry.Hooks, h.Name)
				}
			}
		} else {
			entry.Drift = "该 mod 目录里没有 mod.json，元数据（层/权限/钩子/依赖）不可知；" +
				"这是 modkit 只落位 server/ 层源码的结果"
		}
		out = append(out, entry)
	}
	sort.Slice(out, func(i, j int) bool { return out[i].ID < out[j].ID })

	// 被禁用但目录不存在的条目：说明清单里有一条僵尸记录，值得提示。
	for id := range disabled {
		found := false
		for _, m := range out {
			if m.ID == id {
				found = true
				break
			}
		}
		if !found {
			note = strings.TrimSpace(note + fmt.Sprintf(
				"；enabled.json 里的 %s 已不在 mods/ 目录（残留记录，可安全移除）", id))
		}
	}
	return out, note, nil
}

// loadManifestInDir 读取目录里的 mod.json（没有就返回 nil, nil）。
func loadManifestInDir(dir string) (*Manifest2, error) {
	path := filepath.Join(dir, ManifestFile)
	b, err := os.ReadFile(path)
	if os.IsNotExist(err) {
		return nil, nil
	}
	if err != nil {
		return nil, err
	}
	schema, err := SchemaOf(b)
	if err != nil || schema != Schema2 {
		return nil, nil
	}
	return LoadManifest2(b, path)
}

// ---------------------------------------------------------------------------
// 根目录自动定位
// ---------------------------------------------------------------------------
//
// 管理器/命令行常常不方便每次都写 --root。这里给一个能自动找的入口，
// 顺序：显式值 → 启动器根 → 服务端模块根 → 从可执行文件位置向上找 → 当前目录。
//
// 返回的是"启动器根或服务端模块根"（ServerModsLayout 两者都能吃）。

// FindRoot 解析出可用的根；explicit 为空时自动定位。
//
// 自动定位探索的候选（按优先级）：
//  1. 工作目录本身、及其向上若干级；
//  2. 可执行文件所在目录、及其向上若干级；
//  3. 若工作目录或某个祖先下存在 server/work/dfo-lan 或 mods/zz_mods_gen.go，取之。
func FindRoot(explicit string) (string, error) {
	if s := strings.TrimSpace(explicit); s != "" {
		return s, nil
	}
	var candidates []string
	if wd, err := os.Getwd(); err == nil {
		candidates = append(candidates, ancestors(wd, 6)...)
	}
	if exe, err := os.Executable(); err == nil {
		candidates = append(candidates, ancestors(filepath.Dir(exe), 6)...)
	}
	seen := map[string]bool{}
	for _, c := range candidates {
		if seen[c] {
			continue
		}
		seen[c] = true
		if looksLikeRoot(c) {
			return c, nil
		}
	}
	// 第二遍：在候选目录下**最多两层**的子目录里找。
	//
	// 为什么需要它：启动器仓与游戏仓常常是并列的兄弟目录，例如
	//   C:\Game\dof\115us\115us-dfolauncher      ← 启动器（可执行文件在这）
	//   C:\Game\dof\115us\115\server\work\dfo-lan  ← 服务端模块
	// 从启动器出发只向上找是找不到服务端的（它在兄弟目录 115/ 里），
	// 而中间还隔着 server\work 两层。
	// 限定两层：够用，又不会退化成全盘搜索。
	for _, c := range candidates {
		matches := scanForRoot(c, 2)
		for _, m := range matches {
			if !seen[m] {
				seen[m] = true
				return m, nil
			}
		}
	}
	// 兜底：工作目录。让下游给出"找不到服务端模块"的明确错误。
	if wd, err := os.Getwd(); err == nil {
		return wd, nil
	}
	return ".", nil
}

// ancestors 返回 dir 及其向上 n 级（含自身）。
func ancestors(dir string, n int) []string {
	out := []string{dir}
	cur := dir
	for i := 0; i < n; i++ {
		parent := filepath.Dir(cur)
		if parent == cur {
			break
		}
		out = append(out, parent)
		cur = parent
	}
	return out
}

// looksLikeRoot 判断 dir 是不是可用的根（启动器根，或服务端模块根）。
//
// **判据必须是"真正的服务端模块"**，不能只看 "server/work/dfo-lan 目录在不在"。
// 踩过的坑：启动器仓里也有一份 server/work/dfo-lan/，但它是**构建产物暂存目录**
// （只有 bin/cmd/configs/runtime，没有 go.mod）。按"目录存在"判会把启动器仓当根，
// 于是自动定位永远停在启动器仓、永远找不到真正的服务端模块。
//
// 本函数只认两种"有模块签名"的形态：
//   - (a) 启动器根：<dir>/server/work/dfo-lan/go.mod 声明 module dfolan；
//   - (b) 服务端模块根：<dir>/go.mod 声明 module dfolan。
func looksLikeRoot(dir string) bool {
	if isServerModuleRoot(filepath.Join(dir, "server", "work", "dfo-lan")) {
		return true
	}
	return isServerModuleRoot(dir)
}

// isServerModuleRoot 判定 dir 是否是服务端 Go 模块根：有 go.mod 且声明 module dfolan。
//
// 只看 module 名，不加别的条件 —— 模块根的身份由 go.mod 决定，
// 加更多条件（比如要求 cmd/wireprobe 存在）只会漏判。
func isServerModuleRoot(dir string) bool {
	b, err := os.ReadFile(filepath.Join(dir, "go.mod"))
	if err != nil {
		return false
	}
	for _, line := range strings.Split(string(b), "\n") {
		line = strings.TrimSpace(line)
		if strings.HasPrefix(line, "module ") {
			return strings.TrimSpace(strings.TrimPrefix(line, "module ")) == "dfolan"
		}
	}
	return false
}

// scanForRoot 在 dir 下最多 depth 层子目录里找一个可用的根，返回找到的路径
// （深度优先、字典序，保证结果稳定可复现）。
func scanForRoot(dir string, depth int) []string {
	var out []string
	entries, err := os.ReadDir(dir)
	if err != nil {
		return nil
	}
	names := make([]string, 0, len(entries))
	for _, e := range entries {
		if e.IsDir() {
			names = append(names, e.Name())
		}
	}
	sort.Strings(names)
	for _, name := range names {
		sub := filepath.Join(dir, name)
		if looksLikeRoot(sub) {
			out = append(out, sub)
			continue // 找到就不再往这棵子树里钻，避免选出更深的同名结构
		}
		if depth > 1 {
			out = append(out, scanForRoot(sub, depth-1)...)
		}
	}
	return out
}
