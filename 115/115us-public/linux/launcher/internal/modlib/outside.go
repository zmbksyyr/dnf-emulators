package modlib

// outside.go —— 把"注册表说已安装、但不在 mod 库里"的 mod 补进列表。
//
// # 为什么必须有它（实测踩到）
//
// MOD 页有**两套事实来源**：
//
//	列表     = 扫库目录 <整合包>\mods（认两层，见 scanModDirs）
//	安装状态 = modkit 注册表（见 installFacts）
//
// 两者不一致时，页面上就会出现"隐形 mod"：**注册表里有、列表里没有** ——
// 玩家看不到它，也没法在页面上处理它。任何**不是从库内安装**的路径都会造成这种状态：
// CLI（`modkit install --mod <库外的 zip>`）、脚本、别的工具、或人工把包放在别处装。
//
// 2026-10-07 实际踩到：`115us.dragonrobe4.npkindex` 是从 `.tmp` 直接装的，
// 客户端上确实生效（`ImagePacks2\NpkIndex.etc` 已就位、注册表有记录），
// 但 MOD 页上凭空少一条，业主反复问"在哪呢"。
//
// # 这些条目的形状
//
// `DirName` 为空（库里没有对应目录）—— 界面据此把它们渲染成**只读**：
// 不能勾选安装/导出/删除（那些操作都需要库内路径），只展示 + 提示怎么卸载。

import (
	"strings"
	"time"

	"dfolauncher/internal/modkit"
)

// OutsideLibrary 返回"注册表里已安装、但不在库内"的 mod（按 ID 升序稳定输出）。
//
// 读不到注册表时返回空列表而不是错误：这只是列表的补充，不该让整页失败。
func (s *Store) OutsideLibrary() ([]Mod, error) {
	items, _, err := s.List()
	if err != nil {
		return nil, err
	}
	inLib := make(map[string]bool, len(items))
	for _, it := range items {
		if it.ID != "" {
			inLib[strings.ToLower(it.ID)] = true
		}
	}
	if strings.TrimSpace(s.Client) == "" {
		return nil, nil
	}
	reg, err := modkit.LoadRegistry(s.Client)
	if err != nil {
		return nil, nil
	}
	var out []Mod
	for i := range reg.Mods {
		rec := reg.Mods[i]
		id := strings.TrimSpace(rec.ID)
		if id == "" || inLib[strings.ToLower(id)] {
			continue
		}
		added := strings.TrimSpace(rec.InstalledAt)
		if ts, perr := time.Parse(time.RFC3339, added); perr == nil {
			added = ts.Format(time.RFC3339)
		}
		src := strings.TrimSpace(rec.SourceRoot)
		note := "不在 mod 库里（从外部路径安装）：只能查看；要卸载用 " +
			"`modkit uninstall --id " + id + "`"
		if src != "" {
			note += "（安装来源：" + src + "）"
		}
		out = append(out, Mod{
			ID:            id,
			Name:          rec.Name,
			Version:       rec.Version,
			Description:   "不在 mod 库里 —— 从外部路径安装的包。本页只做展示；安装/导出/删除需要库内目录。",
			DirName:       "",
			AddedAt:       added,
			Installed:     true,
			InstalledNote: note,
		})
	}
	// 稳定顺序：同 ID 只可能出现一条，但排序让分页结果可复现
	for i := 1; i < len(out); i++ {
		for j := i; j > 0 && strings.ToLower(out[j].ID) < strings.ToLower(out[j-1].ID); j-- {
			out[j], out[j-1] = out[j-1], out[j]
		}
	}
	return out, nil
}
