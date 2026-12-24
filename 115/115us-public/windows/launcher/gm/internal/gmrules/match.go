package gmrules

import "sort"

// Matches 判断一条规则是否命中某个副本。语义与 110 一致：
//   - below110：副本的最低入场等级已知且低于 110；
//   - levels  ：副本的最低入场等级落在 [minLevel, maxLevel]；
//   - selected：副本 id 在 dungeonIds 里；
//   - 三种模式都再排除 excludedIds；
//   - 等级未知的副本不会命中 below110/levels（源里没有这个字段就不猜）。
//
// 分类不参与判定：它只是显示信息，需要排除时用 excludedIds 或把更精确的规则排在前面。
func (r *Rule) Matches(d CatalogDungeon) bool {
	if !r.Enabled {
		return false
	}
	for _, id := range r.ExcludedIDs {
		if id == d.ID {
			return false
		}
	}
	switch r.Mode {
	case ModeBelow110:
		return d.MinLevelKnown && d.MinLevel < 110
	case ModeLevels:
		return d.MinLevelKnown && d.MinLevel >= r.MinLevel && d.MinLevel <= r.MaxLevel
	case ModeSelected:
		for _, id := range r.DungeonIDs {
			if id == d.ID {
				return true
			}
		}
		return false
	default:
		return false
	}
}

// Match 是「命中清单」里的一行：一个副本最终采用哪条规则、用多少倍率。
type Match struct {
	ID         uint32 `json:"id"`
	Path       string `json:"path"`
	NameZH     string `json:"nameZh,omitempty"`
	MinLevel   int    `json:"minLevel"`
	BasisLevel int    `json:"basisLevel"`
	Category   string `json:"category"`
	RuleID     string `json:"ruleId"`
	RuleName   string `json:"ruleName"`
	Percent    uint32 `json:"percent"`
	MaxRows    uint32 `json:"maxRows"`
}

// Impact 按规则列表顺序计算命中结果：第一条命中的规则生效，停用的规则跳过。
// 返回结果按副本 id 升序，界面直接可分页显示。
func (s *Set) Impact(cat Catalog) []Match {
	out := make([]Match, 0, len(cat.Dungeons))
	for _, d := range cat.Dungeons {
		for i := range s.Rules {
			rule := &s.Rules[i]
			if !rule.Matches(d) {
				continue
			}
			out = append(out, Match{
				ID: d.ID, Path: d.Path, NameZH: d.NameZH, MinLevel: d.MinLevel, BasisLevel: d.BasisLevel,
				Category: d.Category, RuleID: rule.ID, RuleName: rule.Name,
				Percent: rule.Percent, MaxRows: rule.MaxRows,
			})
			break
		}
	}
	sort.Slice(out, func(i, j int) bool { return out[i].ID < out[j].ID })
	return out
}

// CategoryCount 是命中结果的分类分布，用于保存前预览「这条规则作用于哪些副本」。
type CategoryCount struct {
	Category string `json:"category"`
	Label    string `json:"label"`
	Count    int    `json:"count"`
}

// RuleCount 是每条规则各自的命中数量。
type RuleCount struct {
	RuleID string `json:"ruleId"`
	Name   string `json:"name"`
	Count  int    `json:"count"`
}

// Summary 是保存前的预览统计。
type Summary struct {
	Matched    int             `json:"matched"`    // 命中的副本数
	Total      int             `json:"total"`      // 目录里的副本总数
	Unmatched  int             `json:"unmatched"`  // 没有任何规则命中的副本数
	ByCategory []CategoryCount `json:"byCategory"` // 命中副本的分类分布（按固定顺序）
	ByRule     []RuleCount     `json:"byRule"`     // 每条规则的命中数量（含 0，便于发现空规则）
}

// Summarize 汇总命中结果。它不重新匹配，只统计 Impact 的输出，
// 所以界面的「命中数量」与「命中清单」永远一致。
func (s *Set) Summarize(cat Catalog) Summary {
	matches := s.Impact(cat)
	byCategory := map[string]int{}
	for _, m := range matches {
		byCategory[m.Category]++
	}
	sum := Summary{Matched: len(matches), Total: len(cat.Dungeons), Unmatched: len(cat.Dungeons) - len(matches)}
	seen := map[string]bool{}
	for _, category := range CategoryOrder {
		seen[category] = true
		if n := byCategory[category]; n > 0 {
			sum.ByCategory = append(sum.ByCategory, CategoryCount{Category: category, Label: CategoryLabels[category], Count: n})
		}
	}
	var rest []string
	for category := range byCategory {
		if !seen[category] {
			rest = append(rest, category)
		}
	}
	sort.Strings(rest)
	for _, category := range rest {
		label := CategoryLabels[category]
		if label == "" {
			label = category
		}
		sum.ByCategory = append(sum.ByCategory, CategoryCount{Category: category, Label: label, Count: byCategory[category]})
	}
	count := map[string]int{}
	for _, m := range matches {
		count[m.RuleID]++
	}
	for i := range s.Rules {
		rule := &s.Rules[i]
		sum.ByRule = append(sum.ByRule, RuleCount{RuleID: rule.ID, Name: rule.Name, Count: count[rule.ID]})
	}
	return sum
}

// FilterMatches 按关键词与规则过滤命中清单（界面用）。
// 关键词匹配副本 id 或路径，大小写不敏感；ruleID 为空表示不过滤。
func FilterMatches(matches []Match, keyword, ruleID string) []Match {
	out := make([]Match, 0, len(matches))
	for _, m := range matches {
		if ruleID != "" && m.RuleID != ruleID {
			continue
		}
		if keyword != "" && !matchKeyword(m, keyword) {
			continue
		}
		out = append(out, m)
	}
	return out
}

func matchKeyword(m Match, keyword string) bool {
	if itoaContains(m.ID, keyword) {
		return true
	}
	return containsFold(m.Path, keyword) || containsFold(m.NameZH, keyword) || containsFold(m.RuleName, keyword)
}

func itoaContains(id uint32, keyword string) bool {
	return containsFold(utoa(id), keyword)
}
