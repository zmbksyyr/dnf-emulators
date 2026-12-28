package modkit

import (
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strings"
)

// Schema2 是四层 mod 清单的版本号。`schema: 2` 的清单必须用 layers 声明；
// `schema: 1` 的旧清单继续由 Manifest/Mount 走 v1 路径（见 manifest.go），
// 两条路径共用注册表、备份、审计与冲突检测。
const Schema2 = 2

// ManifestFile 是组织文件在包内的固定文件名。**带组织文件的 zip** 指的就是它。
const ManifestFile = "mod.json"

// Manifest2 是 schema 2 的 mod 清单：按**层**组织，而不是 v1 的扁平 mounts。
//
// 与 v1 的关系：v1 一个 mod = 一组对客户端文件的变更；v2 一个 mod = 一个或多个
// **层**上的动作集合（server / pvf / client / resource）。客户端文件变更在 v2 里
// 是 client 层的动作，语义与 v1 完全一致，所以迁移是纯加法。
type Manifest2 struct {
	Schema      int      `json:"schema"`
	ID          string   `json:"id"`
	Version     string   `json:"version"`
	Name        string   `json:"name"`
	Author      string   `json:"author,omitempty"`
	Description string   `json:"description,omitempty"`
	Permissions []string `json:"permissions"`
	Requires    []string `json:"requires,omitempty"`
	Layers      Layers   `json:"layers"`

	// 运行期字段：包文件位置与来源指纹，由 LoadPackage 填。
	pkg      string // 包（zip 或目录）绝对路径
	pkgSHA   string // 包指纹（zip 文件哈希；目录形态为清单哈希）
	fromDir  bool   // true = 目录形态（开发/自测），false = zip 形态（正式分发）
	manifest []byte // 组织文件原始字节（写进注册表防篡改）
	// pkgWarnings 是**包级校验的提示**（当前只有一类：包内资源的 size/sha256 与清单声明不符）。
	//
	// 业主 2026-10-06 口径：这类哈希校验不再阻断安装（见 verifyPackageContent），
	// 但必须如实说出来 —— 记在这里，由计划、安装与界面逐行显示。
	pkgWarnings []string
}

// Warnings 返回包级校验的提示（只读副本；为空表示没有任何提示）。
func (m *Manifest2) Warnings() []string {
	if m == nil {
		return nil
	}
	return append([]string(nil), m.pkgWarnings...)
}

// PackagePath 返回包文件（zip）或目录的绝对路径。
func (m *Manifest2) PackagePath() string { return m.pkg }

// PackageSHA 返回包指纹；写进注册表，还原/升级时用它判断"还是不是当初那一包"。
func (m *Manifest2) PackageSHA() string { return m.pkgSHA }

// ManifestBytes 返回组织文件的原始字节。
func (m *Manifest2) ManifestBytes() []byte { return m.manifest }

// IsDirectory 报告这是否是目录形态的开发包（正式分发只接受 zip，见 LoadPackage）。
func (m *Manifest2) IsDirectory() bool { return m.fromDir }

// LoadManifest2 从字节解析并校验一份 schema 2 清单。
func LoadManifest2(raw []byte, origin string) (*Manifest2, error) {
	var m Manifest2
	dec := json.NewDecoder(strings.NewReader(string(raw)))
	// 拒绝未知字段：清单里写错的键名如果被静默忽略，作者会以为它生效了。
	dec.DisallowUnknownFields()
	if err := dec.Decode(&m); err != nil {
		return nil, fmt.Errorf("清单解析失败（%s）：%w", origin, err)
	}
	m.manifest = raw
	if err := m.Validate(); err != nil {
		return nil, fmt.Errorf("清单校验失败（%s）：%w", origin, err)
	}
	return &m, nil
}

// SchemaOf 只看清单的 schema 字段，用于分派到 v1/v2 解析器。
func SchemaOf(raw []byte) (int, error) {
	var probe struct {
		Schema int `json:"schema"`
	}
	if err := json.Unmarshal(raw, &probe); err != nil {
		return 0, fmt.Errorf("清单不是合法 JSON：%w", err)
	}
	return probe.Schema, nil
}

// Validate 是 schema 2 清单的结构与安全门。
//
// 分层校验的重点是：**每层声明了不等于每层都合法**，任何一条挂载不合格都整包拒绝
// （全有或全无），因为半装一个 mod 比不装更难排查。
func (m *Manifest2) Validate() error {
	if m.Schema != Schema2 {
		return fmt.Errorf("schema 不支持：%d（本引擎的四层清单要求 %d）", m.Schema, Schema2)
	}
	if !validID(m.ID) {
		return fmt.Errorf("清单 id 非法（只允许小写字母/数字/./-，≤64 字符）：%q", m.ID)
	}
	if strings.TrimSpace(m.Name) == "" {
		return fmt.Errorf("清单缺少 name")
	}
	if strings.TrimSpace(m.Version) == "" {
		return fmt.Errorf("清单缺少 version")
	}
	for _, dep := range m.Requires {
		if !validID(dep) {
			return fmt.Errorf("清单 requires 含非法 id：%q", dep)
		}
		if dep == m.ID {
			return fmt.Errorf("清单 requires 不能依赖自己：%q", dep)
		}
	}

	present := m.Layers.Present()
	if len(present) == 0 {
		return fmt.Errorf("清单没有声明任何层（可用层：%s）", strings.Join(AllLayers, " / "))
	}
	// 声明了层却没有动作 = 装了什么都不做，属于作者笔误，直接拒绝。
	for _, layer := range present {
		if m.Layers.layerMountCount(layer) == 0 {
			return fmt.Errorf("清单声明了 %s 层但没有任何动作", layer)
		}
	}

	if err := m.validateServer(); err != nil {
		return err
	}
	if err := m.validateClient(); err != nil {
		return err
	}
	if err := m.validatePVF(); err != nil {
		return err
	}
	if err := m.validateResource(); err != nil {
		return err
	}

	// 权限位必须覆盖**每条动作**的隐含要求——声明不全等于隐瞒。
	//
	// 注意：权限是按动作种类推导的，不是按"层"粗粒度给的。一个 client 层里
	// 可以同时有 file.add（要 client.file.write）和 exe.patch（要 client.exe.patch），
	// 只声明前者不算够。服务端层同理：Go 钩子要 server.hook（会重编译），
	// Lua 规则脚本要 server.script（只写 <启动器根>/mods/，重启即生效）。
	need := map[string]bool{}
	if l := m.Layers.Server; l != nil {
		if len(l.Hooks) > 0 {
			need[PermServerHook] = true
		}
		if len(l.Scripts) > 0 {
			need[PermServerScript] = true
		}
	}
	if m.Layers.PVF != nil {
		need[PermPVFMerge] = true
		// exec.script 只给**真正执行脚本**的动作要：merge/verify 会跑 .ps1。
		// tree（片段树）与 replace（整容器替换）都不执行任何脚本 —— 从前一刀切要
		// exec.script，会让"只装一棵片段树"的 mod 被迫声明一个它根本用不到的权限。
		for _, op := range m.Layers.PVF.Ops {
			if op.Kind == PVFKindMerge || op.Kind == PVFKindVerify {
				need[PermExecScript] = true
			}
		}
	}
	if l := m.Layers.Client; l != nil {
		for _, op := range l.Ops {
			switch op.Kind {
			case KindExePatch:
				need[PermExePatch] = true
			case KindFileAdd, KindFileRepl:
				need[PermFileWrite] = true
			}
		}
	}
	if l := m.Layers.Resource; l != nil {
		for _, op := range l.Ops {
			switch op.Kind {
			case ResKindEntries:
				// 条目级覆盖既动归档也动内部布局，两个权限都要。
				need[PermResourceNPK] = true
				need[PermResourceIndex] = true
			case ResKindIndexRebuild:
				need[PermResourceIndex] = true
			default:
				need[PermResourceNPK] = true
			}
		}
	}
	var missing []string
	for p := range need {
		if !hasPerm(m.Permissions, p) {
			missing = append(missing, p)
		}
	}
	if len(missing) > 0 {
		sort.Strings(missing)
		return fmt.Errorf("清单 permissions 缺少 %s（层动作隐含要求）", strings.Join(missing, " / "))
	}
	return nil
}

// validateServer 校验服务端层：包路径、钩子名白名单、钩子去重、规则脚本路径。
//
// 服务端层现在有两种动作（Go 钩子 / Lua 规则脚本），**至少要有一种**；
// 只声明 scripts 的 mod 不需要写任何 Go 代码，也不需要 server 层里有 .go 文件。
func (m *Manifest2) validateServer() error {
	l := m.Layers.Server
	if l == nil {
		return nil
	}
	if l.Package == "" {
		l.Package = "."
	}
	if err := validRelPath(strings.TrimSuffix(l.Package, "/"), false); err != nil && l.Package != "." {
		return fmt.Errorf("server 层 package 非法：%w", err)
	}
	if len(l.Hooks) == 0 && len(l.Scripts) == 0 {
		return fmt.Errorf("server 层没有声明任何 hooks 或 scripts")
	}
	seen := map[string]bool{}
	for i, h := range l.Hooks {
		point, ok := HookPoints[h.Name]
		if !ok {
			return fmt.Errorf("server 层钩子 #%d：未知钩子点 %q（可用：%s）",
				i+1, h.Name, strings.Join(hookPointNames(), " / "))
		}
		if seen[h.Name] {
			return fmt.Errorf("server 层钩子 #%d：钩子点重复 %q", i+1, h.Name)
		}
		seen[h.Name] = true
		// 白名单（钩子名存在、不重复）在这里判完。
		//
		// ⚠️ HookPoint.Allowed（该钩子允许用哪些宿主机操作）**目前只是审计/展示声明**：
		// 它被 layerplan.go 与 cmd/modkit 打印给操作者看，**不是一道门**。
		// 本行原注释曾写"Allowed 由服务端侧在注册时强制"，但服务端 internal/servermod
		// 里没有这段代码（宿主操作是普通函数，无从得知调用方声明了什么）——
		// 该说法已订正，别再据此以为越权会被拒。
		// 真正的强制要么在服务端把操作入口按 mod 收口，要么在这里对 mod 源码做静态扫描，
		// 两者都尚未实现（见 docs/todo/modAPI扩展与mod化方案.md §1.2 G1）。
		_ = point
	}
	// 规则脚本的路径/后缀/同名在这里一次判完（归一化与去重逻辑在 rewardscripts.go，
	// 计划、安装、卸载共用同一份实现，避免"校验口径"与"落位口径"漂移）。
	if _, err := m.serverLayerScripts(); err != nil {
		return err
	}
	return nil
}

// validateClient 校验客户端层：kind、目标路径、包内源与哈希。
func (m *Manifest2) validateClient() error {
	l := m.Layers.Client
	if l == nil {
		return nil
	}
	for i, op := range l.Ops {
		if !contains(ClientOpKinds, op.Kind) {
			return fmt.Errorf("client 层动作 #%d：未知 kind %q（可用：%s）",
				i+1, op.Kind, strings.Join(ClientOpKinds, " / "))
		}
		if err := validRelTarget(op.Target); err != nil {
			return fmt.Errorf("client 层动作 #%d（%s）目标非法：%w", i+1, op.Kind, err)
		}
		switch op.Kind {
		case KindFileAdd, KindFileRepl:
			if err := requirePackedSource("client", i+1, op.Source, op.Size, op.SHA256); err != nil {
				return err
			}
		case KindExePatch:
			// sourceSHA256 是**可选**的前置声明（业主 2026-10-06：整文件哈希门不再阻断安装）。
			// 写了就必须是合法的 64 位十六进制：那是作者有意声明"我这份补丁是针对哪个 EXE 的"，
			// 半截哈希只会让提示行变成垃圾。不写 = 不声明，安装照样走。
			if op.SourceSHA256 != "" && !validSHA256(op.SourceSHA256) {
				return fmt.Errorf("client 层动作 #%d（exe.patch）：sourceSHA256 不是 64 个十六进制字符"+
					"（不声明请整个字段留空）", i+1)
			}
			if err := validatePatches(i+1, op.Patches); err != nil {
				return err
			}
		}
	}
	return l.Enable.Validate()
}

// validatePVF 校验 PVF 层。
func (m *Manifest2) validatePVF() error {
	l := m.Layers.PVF
	if l == nil {
		return nil
	}
	workNames := map[string]bool{}
	for i, op := range l.Ops {
		if !contains(PVFOpKinds, op.Kind) {
			return fmt.Errorf("pvf 层动作 #%d：未知 kind %q（可用：%s）",
				i+1, op.Kind, strings.Join(PVFOpKinds, " / "))
		}
		switch op.Kind {
		case PVFKindMerge, PVFKindVerify:
			if err := validRelSource(op.Script); err != nil {
				return fmt.Errorf("pvf 层动作 #%d（%s）脚本路径非法：%w", i+1, op.Kind, err)
			}
			if !strings.HasSuffix(strings.ToLower(op.Script), ".ps1") {
				return fmt.Errorf("pvf 层动作 #%d：脚本必须是 .ps1（当前引擎只支持 pwsh）", i+1)
			}
			if op.Kind == PVFKindVerify && len(op.Touches) > 0 {
				return fmt.Errorf("pvf 层动作 #%d：verify 是只读动作，不能声明 touches", i+1)
			}
			if op.Kind == PVFKindMerge {
				if len(op.Produces) == 0 {
					return fmt.Errorf("pvf 层动作 #%d：merge 必须声明 produces（产物才会被登记以便还原）", i+1)
				}
			}
			name := op.Work
			if name == "" {
				name = fmt.Sprintf("pvf-%d", i+1)
			}
			if !validWorkName(name) || workNames[name] {
				return fmt.Errorf("pvf 层动作 #%d：工作目录名重复或非法：%q", i+1, name)
			}
			workNames[name] = true
		case PVFKindReplace:
			if err := requirePackedSource("pvf", i+1, op.Source, op.Size, op.SHA256); err != nil {
				return err
			}
			if err := validRelTarget(op.Target); err != nil {
				return fmt.Errorf("pvf 层动作 #%d（replace）目标非法：%w", i+1, err)
			}
			// Script.pvf 与 sk.dat 必须成对：只换一个会让客户端与内层归档不匹配。
			base := strings.ToLower(filepath.Base(op.Target))
			if base != "script.pvf" && base != "sk.dat" {
				return fmt.Errorf("pvf 层动作 #%d：replace 目标只能是 Script.pvf 或 sk.dat（收到 %q）", i+1, op.Target)
			}
		case PVFKindTree:
			// 片段树：包内 `pvf/` 目录**就是**清单（相对路径 = PVF 路径），
			// 所以清单里既不列 entries，也不声明脚本/中间件/目标。
			// 逐片段的"覆盖/织入"判定在装载期读目标 PVF 现况得出（见 pvftree.go）——
			// 让 mod 自己声明会与现况漂移。
			if strings.TrimSpace(op.Script) != "" || len(op.Args) > 0 ||
				strings.TrimSpace(op.Work) != "" || len(op.Touches) > 0 || len(op.Produces) > 0 {
				return fmt.Errorf("pvf 层动作 #%d（tree）：片段树不跑脚本、不产出中间件，"+
					"script/args/work/touches/produces 都必须为空", i+1)
			}
			if strings.TrimSpace(op.Target) != "" || strings.TrimSpace(op.Source) != "" {
				return fmt.Errorf("pvf 层动作 #%d（tree）：片段由包内 pvf/ 目录承载，不能声明 target/source", i+1)
			}
		}
	}
	return nil
}

// validateResource 校验资源层。
func (m *Manifest2) validateResource() error {
	l := m.Layers.Resource
	if l == nil {
		return nil
	}
	for i, op := range l.Ops {
		if !contains(ResOpKinds, op.Kind) {
			return fmt.Errorf("resource 层动作 #%d：未知 kind %q（可用：%s）",
				i+1, op.Kind, strings.Join(ResOpKinds, " / "))
		}
		switch op.Kind {
		case ResKindArchiveAdd, ResKindArchiveReplace:
			if err := validRelTarget(op.Target); err != nil {
				return fmt.Errorf("resource 层动作 #%d（%s）目标非法：%w", i+1, op.Kind, err)
			}
			if !strings.HasSuffix(strings.ToLower(op.Target), ".npk") {
				return fmt.Errorf("resource 层动作 #%d：目标必须是 .NPK（收到 %q）", i+1, op.Target)
			}
			if err := requirePackedSource("resource", i+1, op.Source, op.Size, op.SHA256); err != nil {
				return err
			}
		case ResKindEntries:
			if len(op.Entries) == 0 {
				return fmt.Errorf("resource 层动作 #%d（npk.entries）没有任何条目", i+1)
			}
			for j, e := range op.Entries {
				if err := validRelTarget(e.Archive); err != nil {
					return fmt.Errorf("resource 层动作 #%d 条目 #%d：archive 非法：%w", i+1, j+1, err)
				}
				if !strings.HasSuffix(strings.ToLower(e.Archive), ".npk") {
					return fmt.Errorf("resource 层动作 #%d 条目 #%d：archive 必须是 .NPK（收到 %q）", i+1, j+1, e.Archive)
				}
				if strings.TrimSpace(e.Entry) == "" {
					return fmt.Errorf("resource 层动作 #%d 条目 #%d：缺少 entry 名", i+1, j+1)
				}
				if strings.Contains(e.Entry, "\\") || strings.HasPrefix(e.Entry, "/") ||
					strings.Contains(e.Entry, "..") {
					return fmt.Errorf("resource 层动作 #%d 条目 #%d：entry 名非法：%q", i+1, j+1, e.Entry)
				}
				if err := requirePackedSource("resource", i+1, e.Source, e.Size, e.SHA256); err != nil {
					return err
				}
			}
		case ResKindIndexRebuild:
			if err := validRelTarget(op.Target); err != nil {
				return fmt.Errorf("resource 层动作 #%d（npk.index）目标非法：%w", i+1, err)
			}
			if err := validRelSource(op.Script); err != nil {
				return fmt.Errorf("resource 层动作 #%d（npk.index）脚本路径非法：%w", i+1, err)
			}
			if !validWorkName(defaultWorkName(op.Work, i+1, "index")) {
				return fmt.Errorf("resource 层动作 #%d：工作目录名非法：%q", i+1, op.Work)
			}
		}
	}
	return nil
}

// ---------------------------------------------------------------------------
// 小组件
// ---------------------------------------------------------------------------

// requirePackedSource 校验"包内资源"的声明：source 必填且路径合法；
// size/sha256 可选（写了就必须格式正确，不写就不比对）。
//
// 业主 2026-10-06「去除 hash 校验」之后这里不再是"铁规"：
//   - 缺 source 仍然拒绝 —— 没有它安装根本不知道落哪份内容；
//   - 缺 size/sha256 只意味着"不声明、不比对"，运行期实测哈希并登记还原凭据
//     （与 `{work}` 脚本产物一直是同一套语义）；
//   - 写了却格式不对（半截哈希、0 字节）仍然拒绝：那是笔误，静默忽略只会让作者以为它生效了。
//
// 声明与实际不符不再在这里拦（那属于包级校验，见 verifyPackageContent 的提示档）。
func requirePackedSource(layer string, index int, source string, size int64, sha string) error {
	if source == "" {
		return fmt.Errorf("%s 层动作 #%d：缺少 source", layer, index)
	}
	if name, ok := workRef(source); ok {
		_ = name
		return fmt.Errorf("%s 层动作 #%d：v2 的 source 指包内路径，不接受 {work} 占位（脚本产物请在 produces 里声明）", layer, index)
	}
	if err := validRelSource(source); err != nil {
		return fmt.Errorf("%s 层动作 #%d：source 非法：%w", layer, index, err)
	}
	if size < 0 {
		return fmt.Errorf("%s 层动作 #%d（source=%s）：size 不能为负", layer, index, source)
	}
	if sha != "" && !validSHA256(sha) {
		return fmt.Errorf("%s 层动作 #%d（source=%s）：sha256 不是 64 个十六进制字符（不比对请整个字段留空）", layer, index, source)
	}
	return nil
}

func validatePatches(index int, patches []BytePatch) error {
	if len(patches) == 0 {
		return fmt.Errorf("client 层动作 #%d（exe.patch）没有任何补丁", index)
	}
	for j, p := range patches {
		if p.Offset < 0 {
			return fmt.Errorf("client 层动作 #%d 补丁 #%d：偏移为负", index, j+1)
		}
		bb, err := hex.DecodeString(p.Before)
		if err != nil || len(bb) == 0 {
			return fmt.Errorf("client 层动作 #%d 补丁 #%d：before 非法", index, j+1)
		}
		ab, err := hex.DecodeString(p.After)
		if err != nil || len(ab) != len(bb) {
			return fmt.Errorf("client 层动作 #%d 补丁 #%d：after 长度与 before 不一致", index, j+1)
		}
	}
	return nil
}

func defaultWorkName(explicit string, index int, prefix string) string {
	if explicit != "" {
		return explicit
	}
	return fmt.Sprintf("%s-%d", prefix, index)
}

func contains(list []string, want string) bool {
	for _, s := range list {
		if s == want {
			return true
		}
	}
	return false
}

func hookPointNames() []string {
	out := make([]string, 0, len(HookPoints))
	for name := range HookPoints {
		out = append(out, name)
	}
	sort.Strings(out)
	return out
}

// ---------------------------------------------------------------------------
// v1 → v2 迁移（供工具与测试使用；不改写磁盘上的旧清单）
// ---------------------------------------------------------------------------

// MigrateV1ToV2 把一份 v1 清单机械转换成 v2：mounts 里 file/exe 动作进 client 层，
// script 动作进 pvf 层（v1 唯一的脚本用途就是 PVF 合并与干跑校验）。
//
// 它只做结构搬家，**不做语义判断**：作者仍必须自己确认分层正确、补齐 version 与
// permissions（缺的权限位由 Validate 报出来）。
func MigrateV1ToV2(v1 *Manifest) (*Manifest2, error) {
	if v1 == nil {
		return nil, fmt.Errorf("v1 清单为空")
	}
	out := &Manifest2{
		Schema:      Schema2,
		ID:          v1.ID,
		Version:     v1.Version,
		Name:        v1.Name,
		Author:      v1.Author,
		Description: v1.Description,
		Permissions: append([]string(nil), v1.Permissions...),
		Requires:    append([]string(nil), v1.Requires...),
	}
	for i, mt := range v1.Mounts {
		switch mt.Kind {
		case KindFileAdd, KindFileRepl, KindExePatch:
			if out.Layers.Client == nil {
				out.Layers.Client = &ClientLayer{}
			}
			out.Layers.Client.Ops = append(out.Layers.Client.Ops, ClientOp{
				Kind: mt.Kind, Target: mt.Target, Source: mt.Source,
				Size: mt.Size, SHA256: mt.SHA256,
				SourceSHA256: mt.SourceSHA256, Patches: mt.Patches, Note: mt.Note,
			})
		case KindScriptRun:
			if out.Layers.PVF == nil {
				out.Layers.PVF = &PVFLayer{}
			}
			kind := PVFKindMerge
			if mt.ReadOnly {
				kind = PVFKindVerify
			}
			out.Layers.PVF.Ops = append(out.Layers.PVF.Ops, PVFOp{
				Kind: kind, Script: mt.Script, Args: mt.Args, Work: mt.Work,
				Touches: mt.Touches, Produces: mt.Produces, Note: mt.Note,
			})
		default:
			return nil, fmt.Errorf("挂载 #%d：v1 kind %q 无法迁移到 v2", i+1, mt.Kind)
		}
	}
	return out, nil
}

// LoadManifestAny 读一个清单文件并按 schema 分派：返回 v2 清单，或把 v1 清单迁移成 v2。
// 返回值第二项报告这次是否走了迁移路径（用于向操作者提示"这条 mod 还是旧格式"）。
func LoadManifestAny(path string) (*Manifest2, bool, error) {
	raw, err := os.ReadFile(path)
	if err != nil {
		return nil, false, err
	}
	schema, err := SchemaOf(raw)
	if err != nil {
		return nil, false, err
	}
	switch schema {
	case Schema2:
		m, err := LoadManifest2(raw, path)
		return m, false, err
	case Schema:
		f, err := os.Open(path)
		if err != nil {
			return nil, false, err
		}
		defer f.Close()
		v1, err := LoadManifest(path)
		if err != nil {
			return nil, false, err
		}
		m, err := MigrateV1ToV2(v1)
		return m, true, err
	default:
		return nil, false, fmt.Errorf("清单 schema %d 不被支持（本引擎支持 %d=四层 / %d=旧扁平）",
			schema, Schema2, Schema)
	}
}
