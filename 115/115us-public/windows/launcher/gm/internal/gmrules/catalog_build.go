package gmrules

import (
	"fmt"
	"strings"
)

// Project and classify the dungeon script already parsed by the GM PVF archive.
type cell struct {
	Type      int    `json:"type"`
	Value     int64  `json:"value"`
	Text      string `json:"text"`
	Reference string `json:"reference"`
}

// scriptRow 只取脚本路径与单元序列（分类要用单元里的源标记）。
type scriptRow struct {
	Path  string `json:"path"`
	Cells []cell `json:"cells"`
}

type dungeonRow struct {
	ID     uint32    `json:"id"`
	Script scriptRow `json:"script"`
	// MinimumLevel 来自源标签 [minimum required level]（副本自己的最低入场等级）。
	MinimumLevel uint32 `json:"MinimumLevel"`
	// BasisLevel 来自源标签 [basis level]。
	BasisLevel uint32 `json:"BasisLevel"`
	Tutorial   bool   `json:"Tutorial"`
	NoFatigue  bool   `json:"NoFatigue"`
	Odyssey    bool   `json:"Odyssey"`
	Mazes      []struct {
		Index   int      `json:"index"`
		Quest   int      `json:"quest"`
		Pending []string `json:"pending"`
	} `json:"mazes"`
}

type sourceMarkers struct {
	tags        map[string]bool   // 出现过的 type-3 源标记
	values      map[string]string // 某些标记紧随其后的第一个值（[dungeon type] <值> 这种）
	epicQuests  []uint32          // [quest list] 块里的任务号
	storyMode   bool              // [story mode]
	hellDungeon bool              // [hell dungeon]
	// worldmapSlots 是 [worldmap pattern info] 块里的世界地图槽位名（按出现顺序去重）。
	// 110 用它的世界地图表（数字 id）判定「普通升级候选」，115 的脚本里给的是
	// 槽位图片路径（WorldMap/SelectdungeonSlot/elvengard.img），这里取图片名保留证据。
	worldmapSlots []string
}

// scanMarkers 扫一遍 .dgn 单元，收集分类需要的源标记与值。
// 这就是 110 的 catalogVersion 里 classifierVersion=110us-association-v1 所依赖的输入集合
// （对照结论：115 的 .dgn 里这些标记同样存在，`[dungeon type]` 1116 处、`[raid dungeon]` 190 处、
// `[tower of grief]`/`[tower of despair]` 各 100 处、`[story mode]` 872 处、`[quest list]` 871 处）。
func scanMarkers(cells []cell) sourceMarkers {
	m := sourceMarkers{tags: map[string]bool{}, values: map[string]string{}}
	pendingTag := ""
	inQuestList := false
	inWorldmap := false
	slotSeen := map[string]bool{}
	for _, c := range cells {
		if c.Type == 3 {
			tag := c.Text
			m.tags[tag] = true
			pendingTag = tag
			inQuestList = tag == "[quest list]"
			inWorldmap = tag == "[worldmap pattern info]"
			if tag == "[story mode]" {
				m.storyMode = true
			}
			if tag == "[hell dungeon]" {
				m.hellDungeon = true
			}
			continue
		}
		if inWorldmap {
			// 块内结构实测为「两个数字 + 槽位图片 + 一个数字」，槽位图片是 type 6。
			if c.Type == 6 && c.Text != "" {
				if slot := worldmapSlotName(c.Text); slot != "" && !slotSeen[slot] {
					slotSeen[slot] = true
					m.worldmapSlots = append(m.worldmapSlots, slot)
				}
			}
			continue
		}
		if inQuestList {
			// [quest list] 后面跟一串任务号，直到下一个标记。
			if c.Type == 0 && c.Value > 0 && c.Value <= 65535 {
				if len(m.epicQuests) < 64 {
					m.epicQuests = append(m.epicQuests, uint32(c.Value))
				}
				continue
			}
			inQuestList = false
		}
		if pendingTag == "" {
			continue
		}
		// 标记后的第一个值：type 6 是词（[dungeon type] stolen land ispins），type 0 是数字。
		if _, seen := m.values[pendingTag]; !seen {
			if c.Type == 6 && c.Text != "" {
				m.values[pendingTag] = c.Text
			} else if c.Type == 0 {
				m.values[pendingTag] = fmt.Sprintf("%d", c.Value)
			}
		}
	}
	return m
}

// worldmapSlotName 把槽位图片路径取成名字：
// WorldMap/SelectdungeonSlot/elvengard.img → elvengard。
// 只取名字是因为 110 的世界地图表用的是数字 id，而 115 的脚本里没有 id；
// 保留原始名字至少让界面能显示「这张图挂在哪块世界地图上」。
func worldmapSlotName(text string) string {
	name := strings.TrimSpace(text)
	if i := strings.LastIndexAny(name, "/\\"); i >= 0 {
		name = name[i+1:]
	}
	if i := strings.LastIndex(name, "."); i > 0 {
		name = name[:i]
	}
	return strings.TrimSpace(name)
}

// specialMarkers 是 110 分类器里「一出现就把副本归为特殊」的源标记。
//
// 依据：110 服务端的 DungeonRuleCatalog（DungeonRuleCatalog.json, classifierVersion=110us-association-v1）
// 里 evidence 的首行就是 `路径: [标记]`；交叉统计显示：
//
//	[raid dungeon] 260→raid, [is raid dungeon] 33→raid, [raid normal dungeon] 47→special,
//	[dungeon type] 859→special 730 / raid 70 / advanced 43 / legion 16，
//	其余 39 个标记（[hell dungeon]、[storm lane dungeon]、[tower of scream]…）全部→special。
//
// 其中 115 的 .dgn 里同样存在的标记已实测（数量见 scanMarkers 注释）。
var specialMarkers = []string{
	"[hell dungeon]", "[storm lane dungeon]", "[tower of scream]", "[tower of grief]",
	"[tower of despair]", "[curse of bloodyfruit dungeon]", "[ilrustrea dungeon]",
	"[book of genesis dungeon]", "[agit war dungeon]", "[ancient dungeon]", "[anton dungeon]",
	"[dpl pve dungeon]", "[dimension dungeon]", "[crack of dimension dungeon]",
	"[challenge dungeon]", "[challenge siroco dungeon]", "[world boss dark dimension dungeon]",
	"[select dungeon normal disable]", "[weekly dungeon]", "[special dungeon]", "[guild dungeon]",
	"[warriors dungeon]", "[beast dungeon]", "[friendly agit dungeon]", "[yggdrasil dungeon]",
	"[risk dungeon]", "[normal luke dungeon]", "[inferno dungeon]", "[event dungeon]",
	"[event dungeon chn]", "[tournament dungeon]", "[bastet ordeal dungeon]", "[awakening dungeon]",
	"[competition dungeon]", "[operation hope dungeon]", "[gm only enter dungeon]",
	"[tutorial dungeon]", "[ilrustrea dpl dungeon]", "[raid normal dungeon]",
}

// dungeonTypeCategory 把 [dungeon type] 的值映射到分类。
//
// 110 的 [dungeon type] 一共 859 处，其中 730→special、70→raid、43→advanced、16→legion。
// 110 的生成器（Server/tools/build_dungeon_rule_details.py）不在任何一份离线包里，
// 所以这张表是按「值与 110 分类的对应关系」逐条实测归纳的（对照方法与最终一致率见
// catalog_build_test.go 的 TestClassifierAgainst110Catalog）。只放能确证的值；
// 没命中的一律按 110 的多数规则归 special，并在依据里写明原始值。
var dungeonTypeCategory = map[string]string{
	// 军团：110 的 16 个 legion = myres dimension cloister 11 + duskyisland 3 + stolen land ispins 2
	"myres dimension cloister": CategoryLegion,
	"stolen land ispins":       CategoryLegion,
	"duskyisland":              CategoryLegion,
	// 团本（110 的 124 个 raid 里带 [dungeon type] 的那部分）
	"bakal":   CategoryRaid,
	"asrahan": CategoryRaid,
	"ozma":    CategoryRaid,
	// 实测：110 把 noblesse code boss 归 special，而 noblesse code 归 advanced
	"noblesse code boss": CategorySpecial,
	// 高级地下城：110 的 43 个 advanced
	"noblesse code":            CategoryAdvanced,
	"noblesse code semiraid":   CategoryAdvanced,
	"destroyed castle of dead": CategoryAdvanced,
	"white cloud valley":       CategoryAdvanced,
	"solidaris":                CategoryAdvanced,
	"meister laboratory":       CategoryAdvanced,
}

// levelingLevelCeiling 是「普通升级候选」的等级上限近似。
//
// 110 的 leveling-candidate（50 个，Act1–Act5 的低级图）来自它自己的城镇门控世界地图表
// （Dungeons/Data/dungeon_worldmap_110us.json）；115 从来没有导入 list/worldmap.lst，
// 也没有那张门控表。本版用「剧情形状 + 入场等级 ≤ 该上限」近似产出这一分类
// （实测 115 命中 81 个，全部集中在 Act1 一带、等级 1–30），依据里会写明这是近似，
// 并把源里的世界地图槽位一并列出，便于后续用真实门控表替换。
const levelingLevelCeiling = 30

// toCatalogDungeon 把一行源数据投影成规则目录项。
func (row dungeonRow) toCatalogDungeon() CatalogDungeon {
	d := CatalogDungeon{
		ID:            row.ID,
		Path:          row.Script.Path,
		MinLevel:      int(row.MinimumLevel),
		MinLevelKnown: row.MinimumLevel > 0,
		BasisLevel:    int(row.BasisLevel),
	}
	for _, maze := range row.Mazes {
		if maze.Quest != 0 {
			d.StoryMazeIndexes = append(d.StoryMazeIndexes, maze.Index)
			continue
		}
		d.OrdinaryMazeIndexes = append(d.OrdinaryMazeIndexes, maze.Index)
	}
	markers := scanMarkers(row.Script.Cells)
	d.NameReference = dungeonNameReference(row.Script.Cells)
	d.EpicQuestIDs = markers.epicQuests
	d.WorldmapSlots = markers.worldmapSlots
	d.Category, d.Evidence = classifyDungeon(row, d, markers)
	d.MazeClasses = mazeClasses(row)
	return d
}

// classifyDungeon 给副本打分类标签，顺序对齐 110 的分类器证据链。
//
// 重要：分类只用于界面显示，不参与命中判定（110 的规则语义）。
// 与 110 的对照一致率见 catalog_build_test.go 的 TestClassifierAgainst110Catalog；
// 做不到的部分（110 的城镇门控世界地图表）用 levelingLevelCeiling 近似，其余落到「待识别」。
func classifyDungeon(row dungeonRow, d CatalogDungeon, m sourceMarkers) (string, []string) {
	var evidence []string
	// 1) 教学 / 奥德赛：115 自己的字段（服务端已经在用），优先级最高。
	if row.Tutorial {
		return CategorySpecial, []string{"115 目录字段 Tutorial=true（源标记 [tutorial dungeon]）"}
	}
	if row.Odyssey {
		return CategorySpecial, []string{"115 目录字段 Odyssey=true（源标记 [dungeon mode script] arad odyssey）"}
	}
	// 2) [dungeon type] 的值**显式命中映射表**时优先（110 里它同时产出
	//    special/raid/advanced/legion，而且有的副本同时带 [raid dungeon] 却按值归 advanced）。
	if value, ok := m.values["[dungeon type]"]; ok {
		if mapped, found := dungeonTypeCategory[value]; found {
			return mapped, []string{fmt.Sprintf("源标记 [dungeon type] = %s", value)}
		}
	}
	// 3) 团本标记。
	for _, tag := range []string{"[is raid dungeon]", "[raid dungeon]"} {
		if m.tags[tag] {
			return CategoryRaid, []string{fmt.Sprintf("源标记 %s", tag)}
		}
	}
	// 4) [dungeon type] 存在但值未命中映射：按 110 的多数规则归 special。
	if value, ok := m.values["[dungeon type]"]; ok {
		return CategorySpecial, []string{fmt.Sprintf("源标记 [dungeon type] = %s（未命中已知映射，按 110 的多数规则归为特殊）", value)}
	}
	// 5) 其余特殊标记。
	for _, tag := range specialMarkers {
		if m.tags[tag] {
			return CategorySpecial, []string{fmt.Sprintf("源标记 %s", tag)}
		}
	}
	// 6) 剧情形状：显式剧情模式、[quest list] 主线清单，或存在带任务的 maze。
	if m.storyMode {
		evidence = append(evidence, "源标记 [story mode]")
	}
	if len(m.epicQuests) > 0 {
		evidence = append(evidence, fmt.Sprintf("源标记 [quest list]（%d 个任务号）", len(m.epicQuests)))
	}
	if len(d.StoryMazeIndexes) > 0 {
		evidence = append(evidence, "存在带 [quest connection] 的 maze")
	}
	if len(evidence) > 0 && (m.storyMode || len(m.epicQuests) > 0 || len(d.OrdinaryMazeIndexes) == 0) {
		// 剧情形状 + 低入场等级 → 110 的「普通升级候选」（玩家口中的「白图」）。
		// 110 那一档的判据是它自己的城镇门控世界地图表；115 没有那张表，
		// 所以这里用「剧情形状 + 入场等级 ≤ 上限」近似，并把源里的世界地图槽位写进依据，
		// 让人工能核对到底是不是城镇门控的低级图。
		if d.MinLevelKnown && d.MinLevel <= levelingLevelCeiling {
			if len(m.worldmapSlots) > 0 {
				evidence = append(evidence, fmt.Sprintf("源标记 [worldmap pattern info] 指向世界地图槽位 %s", strings.Join(m.worldmapSlots, "、")))
			}
			evidence = append(evidence, fmt.Sprintf("入场等级 %d ≤ %d，归入「普通升级候选」（110 用城镇门控表判定，115 用等级近似，属已知近似）", d.MinLevel, levelingLevelCeiling))
			return CategoryLeveling, evidence
		}
		return CategoryStory, evidence
	}
	if len(evidence) > 0 {
		// 既有剧情 maze、又有普通 maze：110 在只有城镇门控证据时给的是 unknown，
		// 这里同样保守处理，把依据留给界面显示。
		evidence = append(evidence, "同时存在普通 maze，未归类")
		return CategoryUnknown, evidence
	}
	return CategoryUnknown, []string{"源里没有可判定的分类标记（110 在这一档用的是城镇门控世界地图表，115 没有那张表）"}
}

// mazeClasses 把每个 maze 的类型写成可读字符串，供界面展示依据。
func mazeClasses(row dungeonRow) []string {
	out := make([]string, 0, len(row.Mazes))
	for _, maze := range row.Mazes {
		switch {
		case maze.Quest != 0:
			out = append(out, fmt.Sprintf("maze%d:quest=%d", maze.Index, maze.Quest))
		case len(maze.Pending) > 0:
			out = append(out, fmt.Sprintf("maze%d:未解析(%s)", maze.Index, strings.Join(maze.Pending, ";")))
		default:
			out = append(out, fmt.Sprintf("maze%d:普通", maze.Index))
		}
	}
	return out
}
