package modkit

import (
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"
)

// Mount kind 常量。P1 只做离线整文件面；条目级 NPK 改写留给下一期。
const (
	KindFileAdd   = "file.add"
	KindFileRepl  = "file.replace"
	KindExePatch  = "exe.patch"
	KindScriptRun = "script"
)

// Manifest 是一个 mod 的安装清单（mod.json）。字段沿用 modtool 已验证的
// 惯例：schema 整数、size+sha256 双重校验、校验先于落盘。
type Manifest struct {
	Schema      int       `json:"schema"`
	ID          string    `json:"id"`
	Version     string    `json:"version"`
	Name        string    `json:"name"`
	Author      string    `json:"author,omitempty"`
	Description string    `json:"description,omitempty"`
	Permissions []string  `json:"permissions,omitempty"`
	Requires    []string  `json:"requires,omitempty"` // 依赖的其它 mod id，必须先安装
	Source      SourceRef `json:"source"`
	Mounts      []Mount   `json:"mounts"`

	dir string // 清单所在目录（{work} 引用与脚本相对路径的解析基准）
}

type SourceRef struct {
	// Root 是资源包解压根（绝对路径）。file/script 挂载的 Source 相对它。
	Root string `json:"root"`
}

type Mount struct {
	Kind   string `json:"kind"`
	Target string `json:"target,omitempty"` // 客户端根相对路径（正斜杠）
	Source string `json:"source,omitempty"` // 包根相对路径，或 {work:<名>}/... 脚本产物
	Size   int64  `json:"size,omitempty"`
	SHA256 string `json:"sha256,omitempty"`

	// exe.patch：sourceSHA256 是**可选**的前置声明（业主 2026-10-06：整文件哈希门不再阻断；
	// 现场不符只记一条提示，真正把关的是逐字节 before 校验）。
	SourceSHA256 string      `json:"sourceSHA256,omitempty"`
	Patches      []BytePatch `json:"patches,omitempty"`

	// script：声明式外部步骤。引擎先快照 touches，再执行，最后校验 produces。
	Engine   string   `json:"engine,omitempty"`
	Script   string   `json:"script,omitempty"` // 包根相对路径
	Args     []string `json:"args,omitempty"`   // 支持 {client} {pack} {work} 占位
	Work     string   `json:"work,omitempty"`   // 工作目录名（默认 step-<序号>）
	Touches  []string `json:"touches,omitempty"`
	Produces []string `json:"produces,omitempty"`
	// ReadOnly 声明脚本只读（如 PVF 干跑校验）：不快照、不还原，
	// 允许没有 touches/produces，但同样要求退出码为 0。
	ReadOnly bool `json:"readOnly,omitempty"`

	Note string `json:"note,omitempty"`

	// defaultWorkName 由 Validate 归一化后写入（显式 Work 或 step-<序号>），
	// 计划与应用两个阶段共用同一个名字判定幂等。
	defaultWorkName string `json:"-"`
}

type BytePatch struct {
	Offset int64  `json:"offset"`
	Before string `json:"before"` // hex
	After  string `json:"after"`  // hex
}

// LoadManifest 从目录（内含 mod.json）或直接从 json 文件加载清单。
func LoadManifest(path string) (*Manifest, error) {
	info, err := os.Stat(path)
	if err != nil {
		return nil, err
	}
	file := path
	if info.IsDir() {
		file = filepath.Join(path, "mod.json")
	}
	b, err := os.ReadFile(file)
	if err != nil {
		return nil, err
	}
	var m Manifest
	if err := json.Unmarshal(b, &m); err != nil {
		return nil, fmt.Errorf("清单解析失败（%s）：%w", file, err)
	}
	m.dir = filepath.Dir(file)
	if err := m.Validate(); err != nil {
		return nil, err
	}
	return &m, nil
}

// requiredPermissions 推导这份清单实际需要的权限位。
func (m *Manifest) requiredPermissions() []string {
	var need []string
	seen := map[string]bool{}
	add := func(p string) {
		if !seen[p] {
			seen[p] = true
			need = append(need, p)
		}
	}
	for _, mt := range m.Mounts {
		switch mt.Kind {
		case KindFileAdd, KindFileRepl:
			add(PermFileWrite)
		case KindExePatch:
			add(PermExePatch)
		case KindScriptRun:
			add(PermExecScript)
		}
	}
	return need
}

func hasPerm(list []string, want string) bool {
	for _, p := range list {
		if strings.EqualFold(p, want) {
			return true
		}
	}
	return false
}

// Validate 是清单的结构与安全门：路径逃逸、哈希格式、权限位、跨挂载引用
// 全部在这里把关；不过门的清单连 dry-run 都不进。
func (m *Manifest) Validate() error {
	if m.Schema != Schema {
		return fmt.Errorf("清单 schema 不支持：%d（当前引擎 %d）", m.Schema, Schema)
	}
	if !validID(m.ID) {
		return fmt.Errorf("清单 id 非法（只允许小写字母/数字/./-，≤64 字符）：%q", m.ID)
	}
	if strings.TrimSpace(m.Name) == "" {
		return fmt.Errorf("清单缺少 name")
	}
	if !filepath.IsAbs(m.Source.Root) || !statOK(m.Source.Root) {
		return fmt.Errorf("清单 source.root 必须是已存在的绝对路径：%q", m.Source.Root)
	}
	if len(m.Mounts) == 0 {
		return fmt.Errorf("清单没有任何挂载项")
	}
	workNames := map[string]bool{}
	for i := range m.Mounts {
		mt := &m.Mounts[i]
		switch mt.Kind {
		case KindFileAdd, KindFileRepl:
			if err := validRelTarget(mt.Target); err != nil {
				return fmt.Errorf("挂载 #%d（%s）目标非法：%w", i+1, mt.Kind, err)
			}
			if mt.Source == "" {
				return fmt.Errorf("挂载 #%d（%s → %s）缺少 source", i+1, mt.Kind, mt.Target)
			}
			if !strings.HasPrefix(mt.Source, "{work:") {
				if err := validRelSource(mt.Source); err != nil {
					return fmt.Errorf("挂载 #%d（%s）source 非法：%w", i+1, mt.Kind, err)
				}
				// size+sha256 **可选**（业主 2026-10-06「去除 hash 校验」）：不写就不比对，
				// 运行期实测哈希并登记还原凭据（与 {work} 产物同一套语义）。写了就得格式正确——
				// 半截哈希是笔误，静默忽略只会让作者以为它生效了。
				if mt.Size < 0 {
					return fmt.Errorf("挂载 #%d（%s → %s）：size 不能为负", i+1, mt.Kind, mt.Target)
				}
				if mt.SHA256 != "" && !validSHA256(mt.SHA256) {
					return fmt.Errorf("挂载 #%d（%s → %s）：sha256 不是 64 个十六进制字符（不比对请整个字段留空）",
						i+1, mt.Kind, mt.Target)
				}
			} else {
				// 脚本产物在运行期才知道内容，不允许伪哈希；装时实测并记入注册表。
				if mt.Size != 0 || mt.SHA256 != "" {
					return fmt.Errorf("挂载 #%d：{work} 产物不能预填 size/sha256", i+1)
				}
			}
		case KindExePatch:
			if err := validRelTarget(mt.Target); err != nil {
				return fmt.Errorf("挂载 #%d（exe.patch）目标非法：%w", i+1, err)
			}
			// sourceSHA256 可选（业主 2026-10-06：整文件哈希门不再阻断安装）。
			// 写了必须是合法 64 位十六进制；不写 = 不声明，是否可打由逐字节 before 校验决定。
			if mt.SourceSHA256 != "" && !validSHA256(mt.SourceSHA256) {
				return fmt.Errorf("挂载 #%d（exe.patch）：sourceSHA256 不是 64 个十六进制字符（不声明请整个字段留空）", i+1)
			}
			if len(mt.Patches) == 0 {
				return fmt.Errorf("挂载 #%d（exe.patch）没有任何补丁", i+1)
			}
			for j, p := range mt.Patches {
				if p.Offset < 0 {
					return fmt.Errorf("挂载 #%d 补丁 #%d 偏移为负", i+1, j+1)
				}
				bb, err := hex.DecodeString(p.Before)
				if err != nil || len(bb) == 0 {
					return fmt.Errorf("挂载 #%d 补丁 #%d before 非法", i+1, j+1)
				}
				ab, err := hex.DecodeString(p.After)
				if err != nil || len(ab) != len(bb) {
					return fmt.Errorf("挂载 #%d 补丁 #%d after 长度与 before 不一致", i+1, j+1)
				}
			}
		case KindScriptRun:
			if !strings.EqualFold(mt.Engine, "pwsh") {
				return fmt.Errorf("挂载 #%d：P1 只支持 pwsh 脚本引擎", i+1)
			}
			if err := validRelSource(mt.Script); err != nil {
				return fmt.Errorf("挂载 #%d（script）脚本路径非法：%w", i+1, err)
			}
			name := mt.Work
			if name == "" {
				name = fmt.Sprintf("step-%d", i+1)
			}
			if !validWorkName(name) || workNames[name] {
				return fmt.Errorf("挂载 #%d：工作目录名重复或非法：%q", i+1, name)
			}
			workNames[name] = true
			mt.defaultWorkName = name
			if mt.ReadOnly && len(mt.Touches) > 0 {
				return fmt.Errorf("挂载 #%d（script）声明了 readOnly 又声明 touches，互相矛盾", i+1)
			}
			if !mt.ReadOnly && len(mt.Touches) == 0 && len(mt.Produces) == 0 {
				return fmt.Errorf("挂载 #%d（script）既不 touch 也不 produce，拒绝运行（只读脚本请声明 readOnly）", i+1)
			}
			for _, t := range append(append([]string{}, mt.Touches...), mt.Produces...) {
				if err := validRelTarget(t); err != nil {
					return fmt.Errorf("挂载 #%d（script）touches/produces 非法：%w", i+1, err)
				}
			}
		default:
			return fmt.Errorf("挂载 #%d：未知 kind %q", i+1, mt.Kind)
		}
	}
	// 权限位必须覆盖引擎要做的每类动作，缺一个就拒绝——权限是声明给操作者看的，
	// 声明不全等于隐瞒。
	for _, need := range m.requiredPermissions() {
		if !hasPerm(m.Permissions, need) {
			return fmt.Errorf("清单 permissions 缺少 %q（挂载隐含要求）", need)
		}
	}
	// {work:<名>} 引用必须指向本清单声明的脚本工作目录；脚本 touches 不得
	// 与本清单 file 挂载共享目标（否则注册表条目互相覆盖，还原语义被破坏）。
	fileTargets := map[string]bool{}
	for i := range m.Mounts {
		mt := &m.Mounts[i]
		if mt.Kind == KindFileAdd || mt.Kind == KindFileRepl {
			if name, ok := workRef(mt.Source); ok && !workNames[name] {
				return fmt.Errorf("挂载 #%d 引用了不存在的脚本工作目录 {%s}", i+1, name)
			}
			if mt.Kind == KindFileAdd || mt.Kind == KindFileRepl {
				fileTargets[normalizeKey(mt.Target)] = true
			}
		}
	}
	for i := range m.Mounts {
		mt := &m.Mounts[i]
		if mt.Kind != KindScriptRun {
			continue
		}
		for _, t := range mt.Touches {
			if fileTargets[normalizeKey(t)] {
				return fmt.Errorf("挂载 #%d（script）的 touches 与本清单文件挂载目标重叠：%s", i+1, t)
			}
		}
	}
	for _, dep := range m.Requires {
		if !validID(dep) {
			return fmt.Errorf("清单 requires 含非法 id：%q", dep)
		}
	}
	return nil
}

func validID(s string) bool {
	if s == "" || len(s) > 64 {
		return false
	}
	for _, r := range s {
		switch {
		case r >= 'a' && r <= 'z', r >= '0' && r <= '9', r == '.', r == '-':
		default:
			return false
		}
	}
	return true
}

func validWorkName(s string) bool { return validID(s) }

func validSHA256(s string) bool {
	if len(s) != 64 {
		return false
	}
	_, err := hex.DecodeString(s)
	return err == nil
}

func statOK(p string) bool {
	_, err := os.Stat(p)
	return err == nil
}

// validRelTarget 校验"客户端根相对路径"：拒绝绝对路径、盘符、..、空段、
// 反斜杠混用与结尾斜杠——挂载面不允许把文件写到客户端目录之外。
func validRelTarget(p string) error {
	return validRelPath(p, false)
}

// validRelSource 额外允许脚本资产位于包内子目录（如 PVF/xxx.ps1）。
func validRelSource(p string) error { return validRelPath(p, true) }

func validRelPath(p string, allowMultiExt bool) error {
	if p == "" {
		return fmt.Errorf("路径为空")
	}
	if strings.Contains(p, "\\") {
		return fmt.Errorf("必须使用正斜杠：%q", p)
	}
	if filepath.IsAbs(p) || strings.HasPrefix(p, "/") {
		return fmt.Errorf("不允许绝对路径：%q", p)
	}
	if len(p) >= 2 && p[1] == ':' {
		return fmt.Errorf("不允许盘符：%q", p)
	}
	for _, seg := range strings.Split(p, "/") {
		switch {
		case seg == "":
			return fmt.Errorf("存在空路径段：%q", p)
		case seg == "." || seg == "..":
			return fmt.Errorf("不允许 . / .. 路径段：%q", p)
		case strings.EqualFold(seg, "CON"), strings.EqualFold(seg, "NUL"),
			strings.EqualFold(seg, "AUX"):
			return fmt.Errorf("保留设备名：%q", seg)
		}
	}
	return nil
}

// workRef 若 source 形如 "{work:<名>}/..." 返回工作目录名。
func workRef(source string) (string, bool) {
	if !strings.HasPrefix(source, "{work:") {
		return "", false
	}
	end := strings.Index(source, "}")
	if end < 0 {
		return "", false
	}
	return source[len("{work:"):end], true
}

// resolveSource 把挂载的 source 解析成绝对路径。
// 包内资源 → <packRoot>/<source>；脚本产物 → <workRoot>/<work 名>/<剩余路径>。
func (m *Manifest) ResolveSource(client, source string) string {
	if name, ok := workRef(source); ok {
		rest := source[strings.Index(source, "}")+1:]
		rest = strings.TrimPrefix(rest, "/")
		return filepath.Join(workRoot(client, m.ID), name, filepath.FromSlash(rest))
	}
	return filepath.Join(m.Source.Root, filepath.FromSlash(source))
}

// manifestSHA 返回清单文件自身的哈希，写入注册表防篡改。
func (m *Manifest) ManifestSHA() string {
	h, _, err := FileSHA256(filepath.Join(m.dir, "mod.json"))
	if err != nil {
		return ""
	}
	return h
}
