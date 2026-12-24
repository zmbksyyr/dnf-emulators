package gmrules

import (
	"crypto/sha256"
	"encoding/hex"
	"fmt"
	"sort"
	"strings"
)

// 副本分类。分类只是界面上的显示信息，不参与命中判定（110 的行为：
// 「分类只作显示参考，不再阻止命中」）。
const (
	CategoryLeveling = "leveling-candidate" // 普通升级候选
	CategoryRaid     = "raid"               // 团本
	CategoryLegion   = "legion"             // 军团
	CategoryAdvanced = "advanced"           // 高级地下城
	CategorySpecial  = "special"            // 特殊 / 机制保护
	CategoryStory    = "story"              // 剧情副本
	CategoryUnknown  = "unknown"            // 待识别
	CategoryConflict = "conflict"           // 证据冲突
	CategoryLinked   = "special-linked"     // 关联保护
)

// CategoryLabels 是分类的中文名，供界面显示。
var CategoryLabels = map[string]string{
	CategoryLeveling: "普通升级候选",
	CategoryRaid:     "团本",
	CategoryLegion:   "军团",
	CategoryAdvanced: "高级地下城",
	CategorySpecial:  "特殊 / 机制保护",
	CategoryStory:    "剧情副本",
	CategoryUnknown:  "待识别",
	CategoryConflict: "证据冲突",
	CategoryLinked:   "关联保护",
}

// CategoryOrder 固定界面上的分类顺序（110 的顺序）。
var CategoryOrder = []string{
	CategoryLeveling, CategoryRaid, CategoryLegion, CategoryAdvanced,
	CategorySpecial, CategoryStory, CategoryLinked, CategoryUnknown, CategoryConflict,
}

// UnproducibleCategories 是本版**不会产出**的分类：115 的脚本里没有对应判据
// （110 的 conflict 来自它自己的证据互斥算法、special-linked 来自关联保护表，
// 两者都不在任何一份离线包里）。保留常量是为了与 110 的分类键对照；
// 界面不应把它们放进筛选项，否则会出现「选了却永远筛不到副本」的空标签。
var UnproducibleCategories = []string{CategoryConflict, CategoryLinked}

// CategoryProducible 判断某个分类本版是否会产出。
func CategoryProducible(category string) bool {
	for _, key := range UnproducibleCategories {
		if key == category {
			return false
		}
	}
	return true
}

// CatalogDungeon 是一条副本目录项。它只带「规则判定与展示」需要的字段，
// 数据来源是客户端内层 PVF 的 .dgn 脚本（沿用 GM 已有的目录解析器）。
type CatalogDungeon struct {
	ID            uint32 `json:"id"`
	Path          string `json:"path"`
	NameZH        string `json:"nameZh,omitempty"`
	NameReference string `json:"nameReference,omitempty"`
	// MinLevel 是副本自己的最低入场等级（源标签 [minimum required level]）。
	// MinLevelKnown=false 时表示源里没有这个字段，只能用「只对指定副本」命中。
	MinLevel      int  `json:"minLevel"`
	MinLevelKnown bool `json:"minLevelKnown"`
	// BasisLevel 是源标签 [basis level]，用于展示与后续服务端等级换算。
	BasisLevel int `json:"basisLevel"`
	// Category 只做展示，且必须与 Evidence 一起给出依据。
	Category string `json:"category"`
	// OrdinaryMazeIndexes / StoryMazeIndexes 是可见的 maze 序号，供命中清单展示。
	OrdinaryMazeIndexes []int `json:"ordinaryMazeIndexes,omitempty"`
	StoryMazeIndexes    []int `json:"storyMazeIndexes,omitempty"`
	// EpicQuestIDs / WorldmapSlots / Evidence / MazeClasses 是分类依据，保留备查。
	EpicQuestIDs []uint32 `json:"epicQuestIds,omitempty"`
	// WorldmapSlots 是源标记 [worldmap pattern info] 指向的世界地图槽位，取图片名
	// （例如 elvengard / Tower / skycastle）。
	// 注意与 110 的差异：110 的目录里是**数字 id**（来自它自己的世界地图表
	// Dungeons/Data/dungeon_worldmap_110us.json），115 的脚本里给的是槽位图片路径，
	// 所以这里存名字而不是 id——填一个编出来的 id 比留空更糟。
	WorldmapSlots []string `json:"worldmapSlots,omitempty"`
	Evidence      []string `json:"evidence,omitempty"`
	MazeClasses   []string `json:"mazeClasses,omitempty"`
}

// Catalog 是完整的副本目录。Version 是目录指纹，写进规则文件，
// 用来阻止「拿另一份副本清单的规则文件往这份目录上导」。
type Catalog struct {
	Version  string           `json:"version"`
	Dungeons []CatalogDungeon `json:"dungeons"`
}

// Index 返回 id → 目录项，便于按 id 查名称/等级。
func (c Catalog) Index() map[uint32]CatalogDungeon {
	out := make(map[uint32]CatalogDungeon, len(c.Dungeons))
	for _, d := range c.Dungeons {
		out[d.ID] = d
	}
	return out
}

// Fingerprint 计算副本目录指纹：对「会影响规则判定与命中结果」的字段做规范化后
// 取 SHA-256（大写十六进制，与 110 的 catalogVersion 形式一致）。
// 只改展示文案（比如补了分类依据）不会让规则文件失效。
func Fingerprint(dungeons []CatalogDungeon) string {
	lines := make([]string, 0, len(dungeons))
	for _, d := range dungeons {
		known := "0"
		if d.MinLevelKnown {
			known = "1"
		}
		lines = append(lines, fmt.Sprintf("%d|%s|%d|%s|%d|%d", d.ID, d.Path, d.MinLevel, known, d.BasisLevel, len(d.OrdinaryMazeIndexes)))
	}
	sort.Strings(lines)
	sum := sha256.Sum256([]byte(strings.Join(lines, "\n")))
	return strings.ToUpper(hex.EncodeToString(sum[:]))
}

// NewCatalog 依据目录项计算指纹并返回目录。
func NewCatalog(dungeons []CatalogDungeon) Catalog {
	sort.Slice(dungeons, func(i, j int) bool { return dungeons[i].ID < dungeons[j].ID })
	return Catalog{Version: Fingerprint(dungeons), Dungeons: dungeons}
}
