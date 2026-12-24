package modlib

import (
	"encoding/json"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strings"

	"dfolauncher/internal/modkit"
)

// 本文件实现库上的三个**写操作**：删除、批量安装、批量卸载。
//
// 分工仍照业主文档：库这一侧只做"选哪些、按什么顺序、怎么把原文喂给操作者看"，
// 落位/备份/还原/冲突检测全部交给 internal/modkit —— 引擎是唯一真源。

// DeleteResult 是一次批量删除的结果。
type DeleteResult struct {
	Done  []string `json:"done"`
	Notes []string `json:"notes,omitempty"`
}

// Delete 批量删除库里的 mod 目录。
//
// 依赖检查（MOD-MANAGER-INTEGRATION.md §5）：被别的 mod 的 requires 指到的 mod 不许删，
// 否则依赖它的那个 mod 会变成"装了但缺依赖"。整批拒绝，不做"删一半"。
func (s *Store) Delete(keys []string) (DeleteResult, error) {
	res := DeleteResult{}
	targets, err := s.pick(keys)
	if err != nil {
		return res, err
	}
	if len(targets) == 0 {
		return res, fmt.Errorf("没有选择要删除的 mod")
	}

	victim := map[string]string{} // id（小写）→ 目录键
	for _, m := range targets {
		if m.ID != "" {
			victim[strings.ToLower(m.ID)] = m.DirName
		}
	}
	if len(victim) > 0 {
		list, _, err := s.List()
		if err != nil {
			return res, err
		}
		for _, m := range list {
			if m.ID == "" {
				continue
			}
			if _, dying := victim[strings.ToLower(m.ID)]; dying {
				continue
			}
			for _, dep := range s.requiresOf(m.DirName) {
				if where, ok := victim[strings.ToLower(dep)]; ok {
					return res, fmt.Errorf("不能删除：%s（%s）正被 %s 依赖", dep, where, m.ID)
				}
			}
		}
	}

	for _, m := range targets {
		full := filepath.Join(s.Dir, filepath.FromSlash(m.DirName))
		if err := os.RemoveAll(full); err != nil {
			return res, fmt.Errorf("删除 %s 失败：%w", m.DirName, err)
		}
		res.Done = append(res.Done, m.DirName)
	}

	// 写操作完成，使缓存失效
	if len(res.Done) > 0 {
		s.InvalidateCache()
	}

	return res, nil
}

// OpOptions 是批量安装/卸载的选项。
type OpOptions struct {
	// DryRun 只求解与报告，绝不动盘（装的时候也不编译）。
	DryRun bool
	// Root 是启动器根或服务端模块根（server 层要用）；留空则用 Store.Root。
	Root string
	// Emit 是逐行进度回调（界面上原样显示引擎的话）。
	Emit func(string)
}

// OpStep 是一个 mod 上的操作结果（引擎原文 + 一句话结论）。
type OpStep struct {
	Key          string   `json:"key"`
	ID           string   `json:"id"`
	Name         string   `json:"name"`
	OK           bool     `json:"ok"`
	Blocked      bool     `json:"blocked"` // 计划被阻断（退出码 2 那一类）
	Lines        []string `json:"lines"`   // 引擎原文（计划 + 每一步）
	Error        string   `json:"error,omitempty"`
	NeedsRebuild bool     `json:"needsRebuild"` // 含 server 层 ⇒ 要重新编译服务端
}

// OpResult 是一次批量安装/卸载的结果。
//
// 单条 mod 的失败**不进 Go 的 error 通道**：那样界面只能拿到一句错误字符串，
// 看不到引擎原文（而原文正是操作者判断"为什么没装上"的唯一依据）。
// error 只留给"参数/前置条件不对"（没选、没配客户端目录）。
type OpResult struct {
	Action string   `json:"action"` // install | uninstall
	DryRun bool     `json:"dryRun"`
	Steps  []OpStep `json:"steps"`
	Done   []string `json:"done"`
	Failed []string `json:"failed"`
	Notes  []string `json:"notes,omitempty"`
	// Summary 是一句话结论（成功几个、失败几个），界面直接显示。
	Summary string `json:"summary"`
	// ServerBinary 是**这次安装之后**「已装 + 含服务端 Go 钩子 + 当前服务端程序里没有它」的结论
	//（缺口与逐项判定都在里面，判据与列表「生效」列同一套，见 ReportServerBinary）。
	// 界面据此给一个能按的「立即编译」，而不是让玩家自己猜为什么点开始游戏没反应。
	// 预演（DryRun）不填：那一次没写盘，也就无从谈生效。
	ServerBinary *ServerBinaryReport `json:"serverBinary,omitempty"`
}

// Install 把选中的 mod 批量装到客户端/服务端（走引擎的四层安装）。
//
// 每个 mod 单独一条结果：**一个失败不连坐其它的**（但引擎自己的"全有或全无"仍然生效——
// 单个 mod 的任一层失败，它会把自己的落位回滚干净）。
//
// 顺序由 **依赖拓扑** 决定（见 deps.go）：这也是本次修复的重点。原先这里直接按勾选
// 顺序（`s.pick` 原样保留界面传来的次序）依次喂给引擎，而引擎的依赖硬门禁要求
// "requires 里的 mod 已经在注册表里"，于是 `A(requires B) + B` 这一对必然先在 A 上炸：
// 「计划被阻断：缺少依赖 mod：B」。mod 一多、勾选又是从上到下整片勾的，几乎避不开。
//
// 这里做三件事：
//  1. 拓扑排序 —— 依赖排在依赖它的前面；
//  2. 自动带上"库里有、当前没装"的依赖，并在 Notes 里说清楚多装了谁；
//  3. 库里也没有的依赖不去白白撞门禁，直接给一句"去把 X 导入进来"。
func (s *Store) Install(keys []string, opts OpOptions) (*OpResult, error) {
	targets, err := s.pick(keys)
	if err != nil {
		return nil, err
	}
	res := &OpResult{Action: "install", DryRun: opts.DryRun}
	if len(targets) == 0 {
		return res, fmt.Errorf("没有选择要安装的 mod")
	}
	if !opts.DryRun && strings.TrimSpace(s.Client) == "" {
		return res, fmt.Errorf("没有配置游戏客户端目录：请先在「设置」里选择 DFO.exe")
	}
	root := firstNonEmpty(opts.Root, s.Root)

	plan, perr := s.depPlan(targets)
	if perr != nil {
		return nil, perr
	}
	for _, line := range plan.Notes {
		res.Notes = append(res.Notes, line)
	}

	for _, m := range plan.Order {
		// mod 一多，日志就是几十段引擎原文摞在一起 —— 每段前面插一句标题，
		// 操作者才知道"这一段是谁的"，而不是看一屏无处落脚的 file.add。
		emitOpHeader(opts.Emit, "安装", m)
		step := OpStep{Key: m.DirName, ID: m.ID, Name: m.Name}
		// 依赖成环：没有一种顺序能满足所有箭头，照装只会让其中一方被门禁顶回来。
		if plan.isCyclic(m.DirName) {
			step.Error = "计划被阻断：依赖成环（几个 mod 互相声明了 requires），" +
				"没法自动排安装顺序；请把它们分批安装，或先解掉环形依赖"
			step.Blocked = true
			res.Steps = append(res.Steps, step)
			res.Failed = append(res.Failed, m.DirName)
			continue
		}
		// 缺的依赖不去撞门禁：引擎同样会拒，但只回一句"缺少依赖"，
		// 这里补上"它不在库里、要先导入"这句真正能动手的话。
		if missing := plan.missingOf(m.DirName); len(missing) > 0 {
			joined := strings.Join(missing, "、")
			step.Lines = append(step.Lines,
				fmt.Sprintf("这些依赖当前没装、mod 库里也找不到：%s", joined))
			step.Error = fmt.Sprintf("计划被阻断：缺少依赖 mod %s（既没安装，也不在 mod 库里；"+
				"请先把它们的包导入库里，或先单独装好再装这一个）", joined)
			step.Blocked = true
			res.Steps = append(res.Steps, step)
			res.Failed = append(res.Failed, m.DirName)
			continue
		}
		dir := filepath.Join(s.Dir, filepath.FromSlash(m.DirName))
		manifest, err := modkit.LoadPackage(dir, true)
		if err != nil {
			step.Error = err.Error()
			res.Steps = append(res.Steps, step)
			res.Failed = append(res.Failed, m.DirName)
			continue
		}
		step.ID = manifest.ID
		step.Name = firstNonEmpty(manifest.Name, manifest.ID)
		step.NeedsRebuild = manifest.Layers.RequiresWholeRecompile()

		// 包内自带 pwsh7（见 bundledPwsh）：脚本型动作在计划阶段就要它，所以 DryRun 也要传。
		// 2026-10-11 实测：从 <启动器根>\mods\<id>\tools\pwsh7 直接运行 pwsh 会触发 Windows
		// 对 115\ 树的可执行文件限制，hostfxr.dll 加载失败（0x80070005）。复制到系统临时目录可绕开。
		pwsh := bundledPwsh(dir)
		if pwsh != "" {
			if safe, err := copyBundledPwshToTemp(dir, manifest.ID); err == nil {
				pwsh = safe
			} else {
				step.Lines = append(step.Lines, "包内 pwsh7 复制到临时目录失败（"+err.Error()+"），将尝试原路径")
			}
		}
		out, ierr := modkit.InstallLayers(s.Client, manifest, &modkit.LayerOptions{
			DryRun:   opts.DryRun,
			Root:     root,
			Emit:     opts.Emit,
			PwshPath: pwsh,
		})
		if out != nil {
			step.Lines = out.Lines
			step.NeedsRebuild = step.NeedsRebuild || out.Recompil
			step.ID = firstNonEmpty(out.ModID, step.ID)
		}
		// 放在引擎原文之后追加：out.Lines 是**整体赋值**，先写会被它覆盖掉。
		if pwsh != "" {
			step.Lines = append(step.Lines, "使用本包自带的 pwsh7："+pwsh)
		}
		if ierr != nil {
			step.Error = ierr.Error()
		} else {
			step.OK = true
			res.Done = append(res.Done, m.DirName)
		}
		if !step.OK {
			res.Failed = append(res.Failed, m.DirName)
			if isBlockedMessage(step.Error) {
				step.Blocked = true
			}
		}
		res.Steps = append(res.Steps, step)
	}
	if !opts.DryRun && len(res.Done) == 0 && len(res.Failed) > 0 {
		res.Summary = fmt.Sprintf("%d 个 mod 都没装上（详见步骤）", len(res.Failed))
	} else {
		res.Summary = fmt.Sprintf("安装完成：成功 %d 个，失败 %d 个%s",
			len(res.Done), len(res.Failed), dryRunTag(opts.DryRun))
	}
	// 安装成功 ≠ 在跑。把"当前服务端程序里缺哪几项"钉进回报（业主 2026-10-12 定档：
	// 这条检查接进安装路径，作为事实报出来，并由起前闸门兜住开始游戏那一步）。
	// 预演不写盘、也就无从谈生效，所以只在真装过东西之后判。
	if !opts.DryRun {
		s.attachCompileGaps(res)
		// 写操作完成，使缓存失效
		if len(res.Done) > 0 {
			s.InvalidateCache()
		}
	}
	return res, nil
}

// bundledPwsh 返回 mod **包内自带**的 pwsh 7 可执行文件路径；没有则返回空串。
//
// 为什么需要它：引擎的脚本型动作（pvf.merge / pvf.verify / resource 的 npk.index）
// 只认 pwsh 7，定位顺序是「显式路径 → PATH → <客户端父目录>\tools\pwsh7\pwsh.exe」。
// 启动器界面装 mod 时从前不传显式路径，于是**没装 PowerShell 7 的机器会在计划阶段就被阻断**
// （internal/modkit/layerplan.go:644-646,850-853）—— 操作者点下去才吃到一句"找不到 pwsh 7"。
//
// 让 mod 把便携版打进包里即可自足：界面「导入 zip」是**解压**到库目录
// （archive.go:93,346），所以 `tools/pwsh7/pwsh.exe` 解压后就是真实可执行文件；
// 把它作为显式路径交给引擎即可 —— resolvePwsh 对显式路径只判"这个文件存在"
// （internal/modkit/exec.go:67-73），因此**引擎不需要任何改动**。
//
// 约定路径而非清单声明：先按约定落地（跑通再补 `tools.pwsh` 声明字段），
// 命中了就在步骤里记一行，操作者看得见这次用的是哪一份解释器。
func bundledPwsh(modDir string) string {
	p := filepath.Join(modDir, "tools", "pwsh7", "pwsh.exe")
	if st, err := os.Stat(p); err == nil && !st.IsDir() {
		return p
	}
	return ""
}

var safeIDRe = regexp.MustCompile(`[^a-zA-Z0-9_-]+`)

// copyBundledPwshToTemp 把 mod 包内的 pwsh7 复制到系统临时目录，返回临时目录里的 pwsh.exe。
//
// 原因：2026-10-11 实测，从 <启动器根>\mods\<id>\tools\pwsh7 直接运行 pwsh 会触发 Windows
// 对 115\ 树的可执行文件加载限制，hostfxr.dll 加载失败（0x80070005）。复制到 %TEMP% 后该限制消失。
func copyBundledPwshToTemp(modDir, modID string) (string, error) {
	src := filepath.Join(modDir, "tools", "pwsh7")
	if _, err := os.Stat(filepath.Join(src, "pwsh.exe")); err != nil {
		return "", err
	}
	safeID := strings.Trim(safeIDRe.ReplaceAllString(modID, "_"), "_")
	if safeID == "" {
		safeID = "mod"
	}
	dst := filepath.Join(os.TempDir(), "dfomod-pwsh-"+safeID)
	_ = os.RemoveAll(dst)
	if err := copyTree(src, dst); err != nil {
		return "", err
	}
	return filepath.Join(dst, "pwsh.exe"), nil
}

// copyTree 递归复制目录，保持相对结构。
func copyTree(src, dst string) error {
	return filepath.WalkDir(src, func(path string, d os.DirEntry, err error) error {
		if err != nil {
			return err
		}
		rel, err := filepath.Rel(src, path)
		if err != nil {
			return err
		}
		target := filepath.Join(dst, rel)
		if d.IsDir() {
			return os.MkdirAll(target, 0o755)
		}
		return copyFile(path, target)
	})
}

func copyFile(src, dst string) error {
	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		return err
	}
	sf, err := os.Open(src)
	if err != nil {
		return err
	}
	defer sf.Close()
	df, err := os.Create(dst)
	if err != nil {
		return err
	}
	defer df.Close()
	if _, err := io.Copy(df, sf); err != nil {
		return err
	}
	return df.Sync()
}

// Uninstall 把选中的 mod 批量卸掉（逐字节还原，走引擎的四层卸载）。
//
// 顺序同样由依赖决定，方向与安装相反：**依赖别人的先退场**（见 deps.go）。
// 引擎的 findDependent 不许卸掉"还有别人依赖着"的 mod —— 勾着列表原顺序去卸，
// `{A(requires B), B}` 这一对必然先在 B 上撞一句「被 A 依赖，请先卸载 A」。
//
// 第二类现场是"显示成已安装、却怎么都卸不掉"（玩家反馈的原话）：
// 安装状态的"服务端源码已落位"那一路来自 `<服务端模块>/mods/<id>/` 这个目录，
// 而卸载的凭据是**客户端注册表**。注册表丢了 / 客户端目录换过 / 包是外部工具落的，
// 就只剩下源码目录这一份实物 —— 面板说它装了，引擎说它没装记录，于是死循环。
// 这一类走 modkit.PurgeServerSource 只清服务端源码，并在结论里如实说明
// "客户端没有还原凭据，按注册表缺记录处理"。
func (s *Store) Uninstall(keys []string, opts OpOptions) (*OpResult, error) {
	targets, err := s.pick(keys)
	if err != nil {
		return nil, err
	}
	res := &OpResult{Action: "uninstall", DryRun: opts.DryRun}
	if len(targets) == 0 {
		return res, fmt.Errorf("没有选择要卸载的 mod")
	}
	if strings.TrimSpace(s.Client) == "" {
		return res, fmt.Errorf("没有配置游戏客户端目录：modkit 的还原凭据就在客户端目录下，没有它无法卸载")
	}
	root := firstNonEmpty(opts.Root, s.Root)
	plan := s.uninstPlan(targets)

	for _, m := range plan.Order {
		emitOpHeader(opts.Emit, "卸载", m)
		step := OpStep{Key: m.DirName, ID: m.ID, Name: m.Name}
		dir := filepath.Join(s.Dir, filepath.FromSlash(m.DirName))
		if manifest, err := modkit.LoadPackage(dir, true); err == nil {
			step.ID = manifest.ID
			step.Name = firstNonEmpty(manifest.Name, manifest.ID)
			step.NeedsRebuild = manifest.Layers.RequiresWholeRecompile()
		} else if m.ID == "" {
			step.Error = err.Error()
			res.Steps = append(res.Steps, step)
			res.Failed = append(res.Failed, m.DirName)
			continue
		}
		if step.ID == "" {
			step.Error = "清单里没有 id，无法定位已安装记录"
			res.Steps = append(res.Steps, step)
			res.Failed = append(res.Failed, m.DirName)
			continue
		}
		// 还有没勾进来的已装 mod 依赖它 ⇒ 引擎一定会拒。先把话说明白，
		// 免得玩家卸十个失败五个、还得逐个去看日志猜谁挡着。
		if blockers := plan.blockersOf(m.DirName); len(blockers) > 0 {
			step.Error = fmt.Sprintf("计划被阻断：%s 还被 %s 依赖，请先卸载 %s（把它们一起勾上即可）",
				step.ID, strings.Join(blockers, "、"), strings.Join(blockers, "、"))
			step.Blocked = true
			res.Steps = append(res.Steps, step)
			res.Failed = append(res.Failed, m.DirName)
			continue
		}
		var out *modkit.LayerUninstallResult
		var ierr error
		if s.hasRecord(step.ID) {
			out, ierr = modkit.UninstallLayers(s.Client, step.ID, &modkit.UninstallOptions{
				DryRun: opts.DryRun,
				Root:   root,
				Emit:   opts.Emit,
			})
			if out != nil {
				step.Lines = out.Lines
			}
		} else if opts.DryRun {
			// 注册表里没有：预演时把"会走清理路径"讲清楚，别让人以为这一步什么都没做。
			step.Lines = append(step.Lines,
				"客户端注册表里没有这个 mod 的安装记录 ⇒ 没有备份凭据，不能逐字节还原",
				"将只清理服务端源码残留（<服务端模块>/mods/"+step.ID+"），并重写 mods 的加载清单")
			ierr = nil
		} else {
			purge, perr := modkit.PurgeServerSource(root, step.ID)
			if purge != nil {
				step.Lines = append(step.Lines, purge.Lines...)
			}
			if perr != nil {
				ierr = perr
			} else if purge == nil || (!purge.Removed && purge.Skipped) {
				step.Lines = append(step.Lines,
					"关键：客户端注册表里没有安装记录（没通过 modkit 装过，或注册表已被清掉），"+
						"服务端这处源码又不归它 ⇒ 没有任何东西可卸")
				step.Error = "当前没有检测到这个 mod 的任何安装痕迹（未安装）"
			} else if !purge.Removed {
				step.Error = "服务端源码目录不在盘上，且注册表里没有安装记录 ⇒ 无需卸载"
			}
		}
		if ierr != nil {
			step.Error = ierr.Error()
		}
		if step.Error == "" {
			step.OK = true
			res.Done = append(res.Done, m.DirName)
		}
		if !step.OK {
			res.Failed = append(res.Failed, m.DirName)
			if isBlockedMessage(step.Error) {
				step.Blocked = true
			}
		}
		res.Steps = append(res.Steps, step)
	}
	if len(res.Done) == 0 && len(res.Failed) > 0 {
		res.Summary = fmt.Sprintf("%d 个 mod 都没卸掉（详见步骤）", len(res.Failed))
	} else {
		res.Summary = fmt.Sprintf("卸载完成：成功 %d 个，失败 %d 个%s",
			len(res.Done), len(res.Failed), dryRunTag(opts.DryRun))
	}

	// 写操作完成，使缓存失效
	if !opts.DryRun && len(res.Done) > 0 {
		s.InvalidateCache()
	}

	return res, nil
}

// hasRecord 报告客户端注册表里有没有这个 mod id 的安装记录。
//
// 它是"能不能按备份逐字节还原"的唯一凭据闸门：有 ⇒ 走引擎的正常卸载；
// 没有 ⇒ 只能处理服务端源码残留（PurgeServerSource），客户端一个字节都不动。
// 读不到注册表时**保守返回 true**：那时引擎自己会把"读不到"报出来，
// 比被这一层悄悄降级成清理路径安全得多。
func (s *Store) hasRecord(modID string) bool {
	modID = strings.TrimSpace(modID)
	if modID == "" || strings.TrimSpace(s.Client) == "" {
		return false
	}
	reg, err := modkit.LoadRegistry(s.Client)
	if err != nil {
		return true
	}
	if reg == nil {
		return false
	}
	for i := range reg.Mods {
		if strings.EqualFold(strings.TrimSpace(reg.Mods[i].ID), modID) {
			return true
		}
	}
	return false
}

// emitOpHeader 在每个 mod 的输出前插一行标题。
//
// mod 一多的时候，日志就是几十段引擎原文首尾相接 —— 没有标题就得靠"第几行到第几行"
// 去猜这一段是谁的（"看着像报错、其实那个也没装"多半就是这么看漏的）。
func emitOpHeader(emit func(string), action string, m Mod) {
	if emit == nil {
		return
	}
	label := firstNonEmpty(m.Name, m.ID, m.DirName)
	emit(fmt.Sprintf("==== %s %s（%s）====", action, label, m.DirName))
}

// dryRunTag 给结论补一句"这是预演，没动盘"。
func dryRunTag(dryRun bool) string {
	if dryRun {
		return "（预演：没有改动任何文件）"
	}
	return ""
}

// InstalledIDs 返回"已装"的 mod id（小写）→ 来源说明，供界面做只读的安装标记。
func (s *Store) InstalledIDs() (map[string]string, string) { return s.installedSet() }

// requiresOf 读某个库内 mod 的 requires（列表里不带，按需再读一次清单，宽松解析）。
func (s *Store) requiresOf(dirName string) []string {
	raw, err := os.ReadFile(filepath.Join(s.Dir, filepath.FromSlash(dirName), ManifestName))
	if err != nil {
		return nil
	}
	var loose struct {
		Requires []string `json:"requires"`
	}
	if json.Unmarshal(raw, &loose) != nil {
		return nil
	}
	out := make([]string, 0, len(loose.Requires))
	for _, dep := range loose.Requires {
		if s := strings.TrimSpace(dep); s != "" {
			out = append(out, s)
		}
	}
	sort.Strings(out)
	return out
}

// isBlockedMessage 识别引擎那句"计划被阻断"（跨 mod 目标冲突 / 覆盖 / 依赖未装这一类）。
func isBlockedMessage(msg string) bool {
	return strings.Contains(msg, "计划被阻断")
}
