package modkit

// 本文件实现 server 层的 **Lua 奖励规则脚本**投放。
//
// # 为什么单独一种动作，而不是塞进服务端 Go 包
//
// 服务端有一条既有链路：`<启动器根>/mods/*.lua` 在启动装配奖励管线时会被
// 一并加载（落盘补充口，见 115 仓 `mods/MOD-DEVELOPMENT.md` §4.5.4）。它有两个特点：
//
//   - **不需要重新编译**：脚本是服务端启动时读盘的，改完只要重启服务端；
//   - **平铺命名**：奖励管线按 `*.lua` 平铺枚举，同名即冲突（服务端侧会拒绝重复登记）。
//
// 所以"给新角色发一件装备"这类规则不该逼作者写一个 Go 包：清单里声明 scripts 就行，
// 引擎把包内那几份 .lua 落位到 `<启动器根>/mods/`，装卸都不碰二进制、不触发重编译。
//
// # 目录口径（2026-10-06 业主定调）
//
// 脚本目录是 **`<启动器根>/mods/`**：与各个 mod 包目录同级平铺，**没有** scripts 子目录，
// 就是「MOD 工具」页显示的那个「mod 库」。服务端侧按
// 环境变量 DFO_REWARD_SCRIPTS_DIR → `<包根>/mods` → `<包根>/mods/scripts` →
// `<模块根>/mods/scripts` 的顺序搜索并按文件名去重，所以这里落的位就是正式位；
// 启动器另外把 DFO_REWARD_SCRIPTS_DIR 直接注入服务端进程（见 RewardScriptsEnv），
// 让它不必靠路径猜测。
//
// # 归属与还原
//
// 落位时按**文件**写注册表条目（Kind = server.script，Target = mods/<名>），
// 与其它层一样"日志先于现场"。"谁占着这个名字"查注册表 —— 引擎绝不覆盖不认识的现场
// （与 file.add 同一口径），唯一例外是现场内容与包内**逐字节一致**：那种情况按"认领"处理。
//
// 退场分两种语义（2026-10-06 业主定调）：
//
//   - **安装失败/升级的内部回滚**：哈希与登记一致才删（现场被改过就保留现场）；
//   - **用户主动卸载 mod**：**不删脚本**（原话「卸载 mod 不应该影响脚本」），脚本留在原地
//     变成"手工脚本"，只摘注册表条目；要删请到启动器的「Lua 规则脚本」面板删。

import (
	"bytes"
	"fmt"
	"io"
	"os"
	"path"
	"path/filepath"
	"sort"
	"strings"
)

const (
	// EnvRewardScriptsDir 是启动服务端进程时注入的**脚本目录**环境变量名。
	//
	// 服务端侧按 DFO_REWARD_SCRIPTS_DIR → <包根>/mods → <包根>/mods/scripts →
	// <模块根>/mods/scripts 的顺序搜索并按文件名去重，所以把地址明说出去，
	// 服务端就不必靠路径猜测（见 RewardScriptsEnv）。
	EnvRewardScriptsDir = "DFO_REWARD_SCRIPTS_DIR"

	// MaxRewardScriptBytes 是单份规则脚本的体积上限。
	// 规则脚本是几百行 Lua，512 KiB 足够；上限只是防"误贴了一个大文件"。
	MaxRewardScriptBytes = 512 << 10

	// KindServerScript 是注册表里"这条目标是一份落盘规则脚本"的条目类型。
	// 前缀 server. 的意义与 server.package 一致：它由服务端层的收尾逻辑处理，
	// 不参与客户端文件的逐字节还原。
	KindServerScript = "server.script"

	// serverScriptLayerPrefix 是清单里脚本 source 必须处在的层目录前缀。
	serverScriptLayerPrefix = LayerServer + "/"
)

// RewardScriptsDir 返回 `<启动器根>/mods` —— Lua 奖励规则脚本的落位目录。
//
// 参数是**启动器根**（整合包根），不是服务端模块根：脚本与各个 mod 包目录同级平铺，
// 就是「MOD 工具」页那个「mod 库」目录（2026-10-06 业主定调，去掉了 scripts 子目录）。
func RewardScriptsDir(root string) string {
	return filepath.Join(root, ServerModsDir)
}

// RewardScriptsEnv 返回要注入服务端进程的环境变量（形如 "K=V"）。
//
// 值是本机真实的脚本目录绝对路径：启动服务端时挂在会话环境上（internal/run 按继承语义
// 一路交给网关与服务端），服务端就有权威地址，不必按相对路径猜。
func RewardScriptsEnv(root string) string {
	return EnvRewardScriptsDir + "=" + RewardScriptsDir(root)
}

// RewardScriptRelTarget 把脚本文件名变成**启动器根相对目标**（`mods/<名>`，正斜杠）。
// 注册表条目、计划步骤与卸载都共用这一个口径。
func RewardScriptRelTarget(name string) string {
	return path.Join(ServerModsDir, name)
}

// ValidRewardScriptName 校验一个规则脚本的**落位文件名**。
//
// 为什么这么严：服务端是按平铺 `*.lua` 枚举脚本的（见 internal/servermod 的
// modScriptFS.ReadDir），带目录的名字在服务端根本读不到 —— 那种"装了但没生效"
// 必须在落位前就报出来，而不是等服务端启动后才发现规则不见了。
func ValidRewardScriptName(name string) error {
	if name == "" {
		return fmt.Errorf("脚本文件名为空")
	}
	if len(name) > 128 {
		return fmt.Errorf("脚本文件名过长（%d > 128）：%q", len(name), name)
	}
	if name != path.Base(name) || strings.ContainsAny(name, `/\`) {
		return fmt.Errorf("脚本必须是平铺文件名（不含目录）：%q", name)
	}
	if strings.HasPrefix(name, ".") {
		return fmt.Errorf("脚本文件名不能以点开头：%q", name)
	}
	if !strings.HasSuffix(strings.ToLower(name), ".lua") {
		return fmt.Errorf("脚本必须是 .lua：%q", name)
	}
	if err := validRelPath(name, true); err != nil {
		return fmt.Errorf("脚本文件名非法：%w", err)
	}
	return nil
}

// rewardScriptSpec 是清单里声明的一份规则脚本：包内源路径 + 落位文件名。
type rewardScriptSpec struct {
	Source string // 包内相对路径（正斜杠），例如 server/rules/giveaway.lua
	Name   string // 落位文件名（平铺），例如 giveaway.lua
}

// serverLayerScripts 把清单声明的脚本归一化并做去重校验。
//
// 校验在 Manifest2.Validate 里已经跑过一遍（那里给的是"清单哪一行不对"），
// 这里再算一次是因为计划/安装/卸载都要用同一份归一化结果 —— 两处共用本函数，
// 就不会出现"校验口径"与"落位口径"不一致。
func (m *Manifest2) serverLayerScripts() ([]rewardScriptSpec, error) {
	if m == nil || m.Layers.Server == nil || len(m.Layers.Server.Scripts) == 0 {
		return nil, nil
	}
	seen := map[string]string{}
	out := make([]rewardScriptSpec, 0, len(m.Layers.Server.Scripts))
	for i, raw := range m.Layers.Server.Scripts {
		src := strings.TrimSpace(strings.ReplaceAll(raw, "\\", "/"))
		if err := validRelSource(src); err != nil {
			return nil, fmt.Errorf("server 层脚本 #%d 路径非法：%w", i+1, err)
		}
		if !strings.HasPrefix(src, serverScriptLayerPrefix) {
			return nil, fmt.Errorf("server 层脚本 #%d 必须写在 %s 层目录下（收到 %q）",
				i+1, LayerServer, raw)
		}
		name := path.Base(src)
		if err := ValidRewardScriptName(name); err != nil {
			return nil, fmt.Errorf("server 层脚本 #%d（%s）：%w", i+1, src, err)
		}
		if prev, dup := seen[strings.ToLower(name)]; dup {
			return nil, fmt.Errorf("server 层脚本 #%d 与 %s 落位同名 %q："+
				"奖励脚本在服务端是平铺命名，同一个 mod 里不能重名", i+1, prev, name)
		}
		seen[strings.ToLower(name)] = src
		out = append(out, rewardScriptSpec{Source: src, Name: name})
	}
	sort.Slice(out, func(i, j int) bool { return out[i].Name < out[j].Name })
	return out, nil
}

// readRewardScriptBody 从包里读一份规则脚本的内容（带体积与空文件门禁）。
func readRewardScriptBody(m *Manifest2, src string) ([]byte, error) {
	pkg, err := OpenPackage(m.pkg, m.fromDir)
	if err != nil {
		return nil, err
	}
	defer pkg.Close()
	r, size, err := pkg.Open(src)
	if err != nil {
		return nil, fmt.Errorf("包内找不到规则脚本 %s：%w", src, err)
	}
	defer r.Close()
	if size > MaxRewardScriptBytes {
		return nil, fmt.Errorf("规则脚本 %s 过大（%d > %d 字节）", src, size, int64(MaxRewardScriptBytes))
	}
	b, err := io.ReadAll(io.LimitReader(r, MaxRewardScriptBytes+1))
	if err != nil {
		return nil, fmt.Errorf("读规则脚本 %s 失败：%w", src, err)
	}
	if int64(len(b)) > MaxRewardScriptBytes {
		return nil, fmt.Errorf("规则脚本 %s 超过上限 %d 字节", src, int64(MaxRewardScriptBytes))
	}
	if len(bytes.TrimSpace(b)) == 0 {
		return nil, fmt.Errorf("规则脚本 %s 是空文件（空脚本不会注册任何规则）", src)
	}
	return b, nil
}

// planRewardScripts 求解 server 层的脚本步骤（计划里逐份可见）。
//
// root 是**启动器根**：脚本目标 `mods/<名>` 相对它解析（见 RewardScriptsDir）。
func (p *LayerPlan) planRewardScripts(root string, reg *Registry) error {
	specs, err := p.Manifest.serverLayerScripts()
	if err != nil {
		return err
	}
	for _, sp := range specs {
		target := RewardScriptRelTarget(sp.Name)
		full := filepath.Join(root, filepath.FromSlash(target))
		cur, _, err := FileSHA256(full)
		if err != nil {
			return err
		}
		want := ""
		if body, err := readRewardScriptBody(p.Manifest, sp.Source); err == nil {
			want = sha256Hex(body)
		} else {
			// 包内读不到：计划阶段就阻断（安装阶段会拿到同一个错误）。
			p.Steps = append(p.Steps, LayerStep{
				Layer: LayerServer, Kind: KindServerScript, Target: target, Source: sp.Source,
				Status: StepBlocked, Reason: err.Error(), Restorable: true,
			})
			continue
		}

		step := LayerStep{
			Layer: LayerServer, Kind: KindServerScript, Target: target, Source: sp.Source,
			Restorable: true,
			Note: "落位到 " + ServerModsDir +
				"/（重启服务端生效，**不需要**重新编译二进制）",
		}
		owner := reg.ownerOf(target)
		prevEntry := p.prevEntry(target)
		switch {
		case owner != "" && !strings.EqualFold(owner, p.Manifest.ID):
			step.Status = StepBlocked
			step.Reason = fmt.Sprintf("目标已被 mod %s 占用", owner)
		case owner == "" && cur != "":
			// 现场有个同名脚本，但没有任何 mod 认领它。两种可能，分开处理：
			//
			//   - **内容与包内逐字节一致**：那是"上一轮卸载留下的手工脚本"（卸载不再删脚本，
			//     见 dropRewardScript 的 keep 语义），或者是操作者自己放的同一份东西。
			//     认领它 —— 否则卸载过的 mod 永远装不回来（计划每次都被阻断）。
			//   - 内容不同：那是别人的规则，覆盖它等于悄悄改掉别人的东西。
			//     拒绝，让操作者自己决定改名还是手工处理。
			if strings.EqualFold(cur, want) {
				step.Status = StepSkip
				step.Reason = "现场已有同名脚本且内容一致：认领它（不覆盖现场）"
				break
			}
			step.Status = StepBlocked
			step.Reason = "现场已有同名脚本（不是 modkit 落的位）：请改名后重装，或先移走它"
		case cur == "":
			step.Status = StepApply
			if owner != "" {
				step.Reason = "注册表里有本 mod 的记录但文件已不在，重新落位"
			}
		case strings.EqualFold(cur, want):
			step.Status = StepSkip
			step.Reason = "目标已是该内容"
		default:
			step.Status = StepApply
			step.Reason = "以本包内容覆盖本 mod 落位的旧脚本"
			if prevEntry != nil && prevEntry.InstalledSHA256 != "" &&
				!strings.EqualFold(cur, prevEntry.InstalledSHA256) {
				step.Reason += fmt.Sprintf("（现场已被改过：%s ≠ 上次登记 %s）",
					short(cur), short(prevEntry.InstalledSHA256))
			}
		}
		p.Steps = append(p.Steps, step)
	}
	return nil
}

// installRewardScripts 把清单声明的脚本落位到 `<启动器根>/mods/`，返回注册表条目。
//
// root 是**启动器根**（脚本目录就是它下面的 mods/）。
//
// prev 是升级前的旧记录（非升级时传 nil）：旧版本落过位、新版本不再声明的脚本要在
// 这里退场 —— 否则它会一直留在盘上继续生效（"卸载了一半"最难查）。
func installRewardScripts(client, root string, m *Manifest2, prev *ModRecord, res *LayerResult) ([]Entry, error) {
	specs, err := m.serverLayerScripts()
	if err != nil {
		return nil, err
	}

	// 旧版本落过位、新版本不再声明的脚本先退场 —— 这一段**在 specs 为空时也要跑**：
	// "这一版把规则删掉了"与"这一版把规则改名了"是同一件事，漏掉它脚本会一直生效。
	//
	// 语义是**内部回滚**（"这次装上去的东西要退场"）：哈希一致才删。用户主动卸载走的是
	// 另一条路（保留为手工脚本），见 dropRewardScript 的 keep 语义。
	keep := map[string]bool{}
	for _, sp := range specs {
		keep[strings.ToLower(sp.Name)] = true
	}
	if prev != nil {
		for i := range prev.Entries {
			e := prev.Entries[i]
			if e.Kind != KindServerScript {
				continue
			}
			name := path.Base(filepath.ToSlash(e.Target))
			if keep[strings.ToLower(name)] {
				continue
			}
			removed, note, err := dropRewardScript(root, e.Target, e.InstalledSHA256, false, rewardScriptDropRollback)
			if err != nil {
				return nil, err
			}
			switch {
			case note != "":
				res.line("server：%s", note)
			case removed:
				res.line("server：新版不再声明 %s，已撤掉旧脚本", e.Target)
			}
		}
	}
	if len(specs) == 0 {
		return nil, nil
	}

	dir := RewardScriptsDir(root)
	if err := ensureDirChain(dir); err != nil {
		return nil, err
	}

	entries := make([]Entry, 0, len(specs))
	for _, sp := range specs {
		body, err := readRewardScriptBody(m, sp.Source)
		if err != nil {
			return nil, err
		}
		target := RewardScriptRelTarget(sp.Name)
		entry := Entry{
			Kind: KindServerScript, Target: target, InstalledSHA256: sha256Hex(body),
			Note: "落盘奖励规则脚本（重启服务端生效，不需要重新编译）；源：" + sp.Source,
		}
		// 日志先于现场：条目先落盘，再写文件。这样即使随后失败（其它层报错、进程被杀），
		// 回滚与卸载都找得到这份脚本 —— 否则盘上会留下一条没人认领的 .lua。
		if err := upsertLayerEntry(client, m.ID, entry); err != nil {
			return nil, err
		}
		full := filepath.Join(root, filepath.FromSlash(target))
		if err := writeFileAtomic(full, func(w io.Writer) error {
			_, werr := w.Write(body)
			return werr
		}); err != nil {
			return nil, fmt.Errorf("落位规则脚本 %s 失败：%w", target, err)
		}
		entries = append(entries, entry)
		res.line("server：落位奖励规则脚本 %s（%d 字节）", target, len(body))
	}
	res.line("server：规则脚本在服务端启动时读盘 —— 改完**重启服务端**即生效（不需要重新编译）")
	return entries, nil
}

// rewardScriptDropMode 指明一次"规则脚本退场"是哪一种语义（见 dropRewardScript）。
type rewardScriptDropMode int

const (
	// rewardScriptDropRollback 是**内部回滚**：这次装上去的东西要退场（安装失败回滚、
	// 升级时旧版不再声明的脚本）。现场哈希与登记一致才删，被改过就保留现场。
	rewardScriptDropRollback rewardScriptDropMode = iota

	// rewardScriptDropKeepManual 是**用户主动卸载 mod**：脚本一律留在原地，就地变成
	// "手工脚本"，只摘注册表条目 —— 业主 2026-10-06 原话「卸载 mod 不应该影响脚本」。
	// 要删请到启动器的「Lua 规则脚本」面板删。
	rewardScriptDropKeepManual
)

// dropRewardScript 让一份已登记的规则脚本退场。
//
// root 是**启动器根**，relTarget 是启动器根相对目标（`mods/<名>`，正斜杠）；
// wantSHA 是落位时登记的哈希；force 表示"无视哈希差异照做"（只对回滚语义有意义）。
//
// 两种语义：
//
//   - rewardScriptDropRollback：与其它层同一道门 —— 现场哈希与登记不符时**保留现场**
//     并回一句说明（除非 force），一致才删；
//   - rewardScriptDropKeepManual：**用户卸载**——不删文件、不看哈希（卸载后现场是什么样
//     就什么样，那已经不再由这个 mod 负责），只要文件还在就回一句"已保留为手工脚本"。
//
// 返回 (是否真的删了, 给操作者看的说明, error)；文件本来就不在时两者都是零值。
func dropRewardScript(root, relTarget, wantSHA string, force bool, mode rewardScriptDropMode) (bool, string, error) {
	if strings.TrimSpace(relTarget) == "" {
		return false, "", nil
	}
	full := filepath.Join(root, filepath.FromSlash(relTarget))
	cur, _, err := FileSHA256(full)
	if err != nil {
		return false, "", err
	}
	if cur == "" {
		return false, "", nil
	}
	if mode == rewardScriptDropKeepManual {
		// 业主 2026-10-06：卸载 mod 不删脚本 —— 它留在原地变成"手工脚本"（不再属于任何 mod）。
		// 这里连 wantSHA/force 都不看：用户要的是"卸载不影响脚本"，改过的、没改过的都留着。
		return false, fmt.Sprintf("规则脚本已保留为手工脚本（不随卸载删除）：%s"+
			"（要删请到「Lua 规则脚本」面板删）", relTarget), nil
	}
	if !force && wantSHA != "" && !strings.EqualFold(cur, wantSHA) {
		return false, fmt.Sprintf("保留现场（脚本被改动过，未删除）：%s（现场 %s ≠ 登记 %s）",
			relTarget, short(cur), short(wantSHA)), nil
	}
	if err := os.Remove(full); err != nil {
		return false, "", fmt.Errorf("删除规则脚本 %s 失败：%w", relTarget, err)
	}
	pruneRewardScriptsDir(root)
	return true, "", nil
}

// pruneRewardScriptsDir 脚本目录空了就顺手删掉（非空会失败，正好保留）。
//
// 注意目录口径变了（2026-10-06）：它现在是**启动器根的 mods/（mod 库本身）**，
// 而不再是一个专属的 scripts 子目录。所以这里只会在"整个 mods/ 全空"时动手 ——
// 正常的整合包里它有 README.md / enabled.json / 各个 mod 目录，永远非空。
// 保留这条清理是为了回滚后不留一个空目录；删失败（有别的脚本或 mod 包）也无所谓。
func pruneRewardScriptsDir(root string) {
	entries, err := os.ReadDir(RewardScriptsDir(root))
	if err != nil || len(entries) > 0 {
		return
	}
	_ = os.Remove(RewardScriptsDir(root))
}

// ---------------------------------------------------------------------------
// 只读视图：给 mod 管理器显示"服务端现在会加载哪些落盘规则脚本"
// ---------------------------------------------------------------------------

// RewardScript 是 `<启动器根>/mods/` 里的一份规则脚本（管理器只读展示用）。
type RewardScript struct {
	// Name 是文件名（平铺，落位键）。
	Name string `json:"name"`
	// SizeBytes / ModTime 供列表展示。
	SizeBytes int64  `json:"sizeBytes"`
	ModTime   string `json:"modTime,omitempty"` // RFC3339
	// SHA256 是现场内容的哈希。
	SHA256 string `json:"sha256,omitempty"`
	// Owner 是"这份脚本由哪个 mod 落位"（查 modkit 注册表）；空 = 手工放的。
	Owner string `json:"owner,omitempty"`
	// OwnerNote 说明归属是怎么判出来的（现场与登记不符这类情况要如实写出来）。
	OwnerNote string `json:"ownerNote,omitempty"`
	// ProvidedBy 列出"自己也带同名脚本"的已装 mod（它们的脚本被这份磁盘脚本盖住）。
	//
	// 为什么值得显示：服务端是**磁盘优先**的（同名时 mods/ 里的那份胜出），
	// 所以放一份同名脚本会静默改掉某个 mod 的规则 —— 页面上得说清楚。
	ProvidedBy []string `json:"providedBy,omitempty"`
}

// ListRewardScripts 列出 `<启动器根>/mods/*.lua`。
//
// client 为空（没配客户端目录）时不查注册表：脚本照列，Owner 全空并给一句说明 ——
// 归属信息在注册表里（<客户端>\.launcher-mods\modkit\registry.json），读不到就不猜。
//
// root 是**启动器根**（脚本目录就是它下面的 mods/）。"自己也带同名脚本"的已装 mod 仍在
// 服务端模块里（`<模块根>/mods/<id>/`，那是 Go 包不是脚本），所以那一项另外解析模块目录。
func ListRewardScripts(root, client string) ([]RewardScript, string, error) {
	dir := RewardScriptsDir(root)
	ents, err := os.ReadDir(dir)
	if os.IsNotExist(err) {
		return nil, "脚本目录还不存在（还没有任何 mod 或手工脚本落位）", nil
	}
	if err != nil {
		return nil, "", err
	}

	owner := map[string]string{}
	installedSHA := map[string]string{}
	note := ""
	if strings.TrimSpace(client) == "" {
		note = "没有配置游戏客户端目录：读不到 modkit 注册表，脚本的归属（哪个 mod 落的）无法判定"
	} else if reg, rerr := LoadRegistry(client); rerr != nil {
		note = "读 modkit 注册表失败（归属按未知显示）：" + rerr.Error()
	} else {
		for _, rec := range reg.Mods {
			for _, e := range rec.Entries {
				if e.Kind != KindServerScript {
					continue
				}
				key := normalizeKey(e.Target)
				owner[key] = rec.ID
				installedSHA[key] = e.InstalledSHA256
			}
		}
	}

	// 已装 Go 包 mod 的"自带脚本"提示要读服务端模块里的 mods/<id>/mod.json：
	// 找不到模块目录时只意味着这条提示给不出来（脚本列表照常）。
	providers := map[string][]string{}
	if moduleDir, merr := serverModuleDirFor(root); merr == nil {
		providers = RewardScriptProviders(moduleDir)
	}

	out := make([]RewardScript, 0, len(ents))
	for _, e := range ents {
		if e.IsDir() || !strings.HasSuffix(strings.ToLower(e.Name()), ".lua") {
			continue
		}
		if strings.HasPrefix(e.Name(), ".") {
			continue
		}
		item := RewardScript{Name: e.Name()}
		if fi, ferr := e.Info(); ferr == nil {
			item.SizeBytes = fi.Size()
			item.ModTime = fi.ModTime().Format("2006-01-02T15:04:05Z07:00")
		}
		full := filepath.Join(dir, e.Name())
		if h, _, herr := FileSHA256(full); herr == nil {
			item.SHA256 = h
		}
		if id, ok := owner[normalizeKey(RewardScriptRelTarget(e.Name()))]; ok {
			item.Owner = id
			if want := installedSHA[normalizeKey(RewardScriptRelTarget(e.Name()))]; want != "" &&
				!strings.EqualFold(want, item.SHA256) {
				item.OwnerNote = fmt.Sprintf("现场已被改动：%s ≠ 上次登记 %s（卸载时不会删它）",
					short(item.SHA256), short(want))
			}
		}
		if ids := providers[e.Name()]; len(ids) > 0 {
			// 排除"就是它自己落的那一份"：那是本 mod 的脚本，不是被它盖住的。
			// （带 hooks 的 mod 会把 mod.json 落进 mods/<id>/，于是它自己也在 providers 里。）
			for _, id := range ids {
				if item.Owner != "" && strings.EqualFold(id, item.Owner) {
					continue
				}
				item.ProvidedBy = append(item.ProvidedBy, id)
			}
		}
		out = append(out, item)
	}
	sort.Slice(out, func(i, j int) bool { return out[i].Name < out[j].Name })
	return out, note, nil
}

// RewardScriptProviders 汇总"已装 mod 自己也带同名脚本"这件事：脚本文件名 → mod id 列表。
//
// 依据是各已装 mod 落位目录里的 mod.json（引擎 install 时原样搬进去的那一份）。
// 服务端加载同名脚本时**磁盘优先**（`<启动器根>/mods/` 里那份胜出），所以这是一条
// "你的脚本会盖住某个 mod"的提示。
//
// 参数是**服务端模块根**（未变）：这里读的是服务端模块里的 Go 包目录 `mods/<id>/`，
// 它跟 2026-10-06 搬到启动器根的脚本目录不是同一处，所以不跟着搬。
func RewardScriptProviders(moduleDir string) map[string][]string {
	out := map[string][]string{}
	entries, err := os.ReadDir(filepath.Join(moduleDir, ServerModsDir))
	if err != nil {
		return out
	}
	for _, e := range entries {
		if !e.IsDir() || !validID(e.Name()) {
			continue
		}
		m, err := loadManifestInDir(filepath.Join(moduleDir, ServerModsDir, e.Name()))
		if err != nil || m == nil {
			continue
		}
		specs, err := m.serverLayerScripts()
		if err != nil {
			continue
		}
		for _, sp := range specs {
			out[sp.Name] = append(out[sp.Name], e.Name())
		}
	}
	for name := range out {
		sort.Strings(out[name])
	}
	return out
}
