package modlib

// 本文件是「MOD 工具」页里 **Lua 规则脚本**那一块的读写层。
//
// 它管的是**服务端真正读的那个目录**：`<启动器根>\mods\*.lua`（2026-10-06 业主定调：
// 与各个 mod 包目录同级平铺，不再有 scripts 子目录）。服务端启动装配奖励管线时会把这里的
// 每一份 `.lua` 一并加载（落盘补充口，见 115 仓 `mods/MOD-DEVELOPMENT.md` §4.5.4），
// 所以它是"不重新编译就能加一条规则"的正式入口 —— 与 mod 包里声明的 server/scripts
// 落位到同一处（引擎负责那一半）。
//
// 分工照旧：**校验与归属判据在引擎**（internal/modkit 的 ValidRewardScriptName /
// ListRewardScripts / 注册表条目），本文件只做"给界面用的人话错误 + 落盘"。
//
// 三条边界：
//   - 文件名必须平铺、`*.lua`（服务端按平铺枚举，带目录的名字它读不到）；
//   - **由 mod 落的脚本不许在这里改/删** —— 那是 mod 的内容，卸载才该动它；
//   - 保存时校验"读进来时的那份哈希"还在不在，避免两个人同时编辑时互相盖掉。

import (
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"unicode/utf8"

	"dfolauncher/internal/modkit"
)

// ScriptsDirName 是脚本目录相对**启动器根**的路径（展示用）。
// 2026-10-06 起脚本与各个 mod 包同级平铺，所以就是 mod 库那一层，没有 scripts 子目录。
const ScriptsDirName = "mods"

// Script 是脚本列表里的一行（字段与 modkit.RewardScript 对齐，外加几条给界面看的说明）。
type Script struct {
	Name      string `json:"name"`
	SizeBytes int64  `json:"sizeBytes"`
	SizeText  string `json:"sizeText"`
	ModTime   string `json:"modTime,omitempty"`
	SHA256    string `json:"sha256,omitempty"`
	// Owner 非空 = 这份脚本由某个 mod 安装落位（改/删都要走卸载）。
	Owner     string `json:"owner,omitempty"`
	OwnerNote string `json:"ownerNote,omitempty"`
	// ProvidedBy 是"自己也带同名脚本"的已装 mod：磁盘优先，你放的同名脚本会盖住它们。
	ProvidedBy []string `json:"providedBy,omitempty"`
	// ReadOnly 是给界面的判据（Owner 非空 ⇒ 只读），免得前端自己再推一遍。
	ReadOnly bool `json:"readOnly"`
}

// ScriptList 是一次列表结果。
type ScriptList struct {
	Dir       string   `json:"dir"`
	ModuleDir string   `json:"moduleDir"`
	Items     []Script `json:"items"`
	Note      string   `json:"note,omitempty"`
	// RestartHint 是每次都要照抄给操作者的一句话（业主口径：不美化）。
	RestartHint string `json:"restartHint"`
}

// ScriptStore 绑定一个启动器根的脚本目录。
type ScriptStore struct {
	// Root 是**启动器根**（整合包根）：脚本目录就是它下面的 mods/。
	Root string
	// ModuleDir 是服务端模块根（<root>/server/work/dfo-lan）：仍要解析它，
	// 因为"哪些已装 mod 自带同名脚本"的判据在服务端模块的 mods/<id>/mod.json 里。
	ModuleDir  string
	ScriptsDir string
	Client     string
}

// NewScriptStore 解析启动器根下的脚本目录（root = 整合包根）。
//
// 脚本目录是 `modkit.RewardScriptsDir(root)` = `<root>/mods`（2026-10-06 业主定调）。
// 找不到服务端模块时**明确报错**：这一页服务的对象就是那个服务端（脚本要它读），
// 猜一个路径去写等于把脚本扔进没人读的地方。
func NewScriptStore(root, client string) (*ScriptStore, error) {
	layout, err := modkit.ServerModsLayout(root)
	if err != nil {
		return nil, err
	}
	return &ScriptStore{
		Root:       root,
		ModuleDir:  layout.ModuleDir,
		ScriptsDir: modkit.RewardScriptsDir(root),
		Client:     client,
	}, nil
}

// List 列出脚本目录（目录不存在时返回空表 + 说明，不是错误）。
func (s *ScriptStore) List() (ScriptList, error) {
	out := ScriptList{
		Dir:       s.ScriptsDir,
		ModuleDir: s.ModuleDir,
		Items:     []Script{},
		RestartHint: "规则脚本在服务端启动时一次性加载：改完要点「开始游戏」或重启服务端才生效" +
			"（不需要重新编译）。",
	}
	items, note, err := modkit.ListRewardScripts(s.Root, s.Client)
	if err != nil {
		return out, err
	}
	out.Note = note
	for _, it := range items {
		out.Items = append(out.Items, Script{
			Name:       it.Name,
			SizeBytes:  it.SizeBytes,
			SizeText:   HumanSize(it.SizeBytes),
			ModTime:    it.ModTime,
			SHA256:     it.SHA256,
			Owner:      it.Owner,
			OwnerNote:  it.OwnerNote,
			ProvidedBy: it.ProvidedBy,
			ReadOnly:   it.Owner != "",
		})
	}
	return out, nil
}

// EnsureDir 保证脚本目录存在（不存在就按 Save 的同一口径建出来），返回它的绝对路径。
//
// 为什么需要它（2026-10-06 现场：界面上点「打开脚本目录」无事发生）：脚本目录只在
// **装过带脚本的 mod、或在这一页存过/导入过一份脚本**之后才存在（Save/Import 里那句 MkdirAll）。
// 玩家第一次进这一页时它通常还不存在，而界面当时是拿列表里的路径去调通用的「打开指定目录」——
// 后端按"目录不存在"拒绝，前端又是安静调用，于是按钮点了没有任何反应、也没有任何提示。
//
// 判据与建目录的位置都收敛在这里（与 Save 同源），所以"打开"和"存一份进去"建的必定是同一个目录。
func (s *ScriptStore) EnsureDir() (string, error) {
	dir := strings.TrimSpace(s.ScriptsDir)
	if dir == "" {
		return "", fmt.Errorf("没有解析到规则脚本目录（服务端模块没找到？）")
	}
	if err := os.MkdirAll(dir, 0o755); err != nil {
		return "", fmt.Errorf("建脚本目录失败（%s）：%w", dir, err)
	}
	return dir, nil
}

// Read 读一份脚本的内容（给编辑框）。
func (s *ScriptStore) Read(name string) (string, error) {
	full, err := s.resolve(name)
	if err != nil {
		return "", err
	}
	b, err := os.ReadFile(full)
	if os.IsNotExist(err) {
		return "", fmt.Errorf("脚本不存在：%s（可能已被别处删掉，刷新一下列表）", name)
	}
	if err != nil {
		return "", err
	}
	if !utf8.Valid(b) {
		return "", fmt.Errorf("%s 不是合法的 UTF-8 文本：这一页只编辑文本脚本，"+
			"二进制内容请用别的工具处理", name)
	}
	return string(b), nil
}

// ScriptSaveResult 是一次保存的结果。
type ScriptSaveResult struct {
	Name string `json:"name"`
	Path string `json:"path"`
	// Created 报告这次是新建还是覆盖。
	Created bool `json:"created"`
}

// Save 写一份脚本。
//
// expectSHA 是"读进来时那份内容的哈希"（新建时传空）：非空时会先核对现场，
// 现场变了就拒绝保存 —— 两个人同时编辑时，后点保存的那个不该悄悄盖掉前一个。
func (s *ScriptStore) Save(name, body, expectSHA string) (ScriptSaveResult, error) {
	res := ScriptSaveResult{}
	full, err := s.resolve(name)
	if err != nil {
		return res, err
	}
	if strings.TrimSpace(body) == "" {
		return res, fmt.Errorf("脚本内容是空的：空脚本不会注册任何规则，先写点东西再保存")
	}
	if len(body) > modkit.MaxRewardScriptBytes {
		return res, fmt.Errorf("脚本太大（%d > %d 字节）", len(body), int64(modkit.MaxRewardScriptBytes))
	}
	if !utf8.ValidString(body) {
		return res, fmt.Errorf("脚本内容不是合法的 UTF-8 文本")
	}

	owner, cur, err := s.ownerAndSHA(name)
	if err != nil {
		return res, err
	}
	if owner != "" {
		return res, fmt.Errorf("%s 由 mod %s 安装：这一页不改 mod 的内容。"+
			"要改请在 mod 列表里卸载它、或换个文件名另存一份", name, owner)
	}
	if cur != "" {
		if expectSHA == "" {
			return res, fmt.Errorf("%s 已存在（新建同名脚本请换个名字）", name)
		}
		if !strings.EqualFold(cur, expectSHA) {
			return res, fmt.Errorf("%s 已被别处改动（现场 %s ≠ 你打开时的 %s）："+
				"刷新列表后重新打开再改，别把别人的改动盖掉", name, short(cur), short(expectSHA))
		}
	} else if expectSHA != "" {
		return res, fmt.Errorf("%s 已经不在了（可能被别处删掉）：刷新列表后重新操作", name)
	}

	// 先建目录再原子写：脚本目录可能还不存在（一次都没装过带脚本的 mod）。
	if err := os.MkdirAll(s.ScriptsDir, 0o755); err != nil {
		return res, fmt.Errorf("建脚本目录失败（%s）：%w", s.ScriptsDir, err)
	}
	tmp, err := os.CreateTemp(s.ScriptsDir, ".modlib-*.lua")
	if err != nil {
		return res, err
	}
	defer os.Remove(tmp.Name())
	if _, err := tmp.WriteString(body); err != nil {
		tmp.Close()
		return res, err
	}
	if err := tmp.Sync(); err != nil {
		tmp.Close()
		return res, err
	}
	if err := tmp.Close(); err != nil {
		return res, err
	}
	if err := os.Rename(tmp.Name(), full); err != nil {
		return res, fmt.Errorf("写入 %s 失败：%w", name, err)
	}
	res.Name = name
	res.Path = full
	res.Created = cur == ""
	return res, nil
}

// Delete 删一份脚本。
//
// 由 mod 安装的脚本拒绝删除：它是那个 mod 的内容，卸载 mod 才是正确的动作
// （手工删掉会让注册表条目指向一个不存在的文件）。
func (s *ScriptStore) Delete(name string) error {
	full, err := s.resolve(name)
	if err != nil {
		return err
	}
	owner, _, err := s.ownerAndSHA(name)
	if err != nil {
		return err
	}
	if owner != "" {
		return fmt.Errorf("%s 由 mod %s 安装：请在上面的 mod 列表里卸载它"+
			"（手工删会让那个 mod 的还原凭据失效）", name, owner)
	}
	if _, err := os.Stat(full); os.IsNotExist(err) {
		return fmt.Errorf("脚本不存在：%s（刷新一下列表）", name)
	}
	if err := os.Remove(full); err != nil {
		return fmt.Errorf("删除 %s 失败：%w", name, err)
	}
	return nil
}

// Import 把磁盘上某个 .lua 拷进脚本目录（「导入 .lua…」按钮走它）。
//
// 文件名用源文件的基名（服务端只认平铺名字）；目标已存在时拒绝，由操作者改名后再来。
func (s *ScriptStore) Import(srcPath string) (ScriptSaveResult, error) {
	res := ScriptSaveResult{}
	src := strings.TrimSpace(srcPath)
	if src == "" {
		return res, fmt.Errorf("没有选择文件")
	}
	b, err := os.ReadFile(src)
	if err != nil {
		return res, fmt.Errorf("读 %s 失败：%w", filepath.Base(src), err)
	}
	if len(b) > modkit.MaxRewardScriptBytes {
		return res, fmt.Errorf("%s 太大（%d > %d 字节）",
			filepath.Base(src), len(b), int64(modkit.MaxRewardScriptBytes))
	}
	if !utf8.Valid(b) {
		return res, fmt.Errorf("%s 不是 UTF-8 文本脚本", filepath.Base(src))
	}
	return s.Save(filepath.Base(src), string(b), "")
}

// resolve 把脚本名解析成绝对路径（文件名合法性由引擎判，越界一律拒绝）。
func (s *ScriptStore) resolve(name string) (string, error) {
	n := strings.TrimSpace(strings.ReplaceAll(name, "\\", "/"))
	if err := modkit.ValidRewardScriptName(n); err != nil {
		return "", err
	}
	return filepath.Join(s.ScriptsDir, n), nil
}

// ownerAndSHA 返回现场的"归属 mod"与内容哈希（都不存在时分别为空串）。
func (s *ScriptStore) ownerAndSHA(name string) (owner, sha string, err error) {
	items, _, err := modkit.ListRewardScripts(s.Root, s.Client)
	if err != nil {
		return "", "", err
	}
	for _, it := range items {
		if strings.EqualFold(it.Name, name) {
			return it.Owner, it.SHA256, nil
		}
	}
	return "", "", nil
}

// short 把哈希截成前 12 位（人话错误里够用了）。
func short(h string) string {
	if len(h) <= 12 {
		return h
	}
	return h[:12]
}
