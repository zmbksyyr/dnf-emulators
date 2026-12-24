// Package gmrules 承载「副本难度」全服规则的数据模型、校验、匹配与落盘。
//
// 设计约束（照 DFO 110 GM 工具的实测契约，逐字对齐）：
//   - 规则文件的字段名与 110 导出的 dungeon-rules-*.json 完全一致（camelCase），
//     因此 110 的导出文件可以直接导入本工具，反之亦然；
//   - 规则按列表顺序自上而下匹配，第一条命中的生效，停用的规则跳过；
//   - 规则是「全服」的，与当前选中的角色无关；
//   - 每条规则的范围用「副本自己的最低入场等级」判定，不是玩家等级；
//   - 等级未知的副本不参与 below110/levels 匹配，只能用「只对指定副本」加入；
//   - 字段默认值：*Mode = "pvf"、*Percent = 100、maxRows = 3、revive = 3、potion = 5。
//
// 本包只负责「规则怎么存、怎么校验、命中哪些副本」，不负责把倍率打到怪物身上：
// 115 的怪物属性由客户端计算（服务端 StartMap 只发 entity/level/template/rank/team），
// 所以真正的应用在客户端补丁侧；服务端这边消费的是本包 Match/Impact 的结果。
package gmrules

import (
	"crypto/rand"
	"encoding/hex"
	"fmt"
	"strings"
)

// SchemaVersion 是规则文件的模式版本。110 的导出文件同样是 1。
const SchemaVersion = 1

// ExportFormat 是批量导入/导出文件里的 format 标记（与 110 一致）。
const ExportFormat = "dnf110us-dungeon-rules"

// 生效范围的三种模式。
const (
	ModeBelow110 = "below110" // 入场等级低于 110 的副本（源工具的历史命名，语义=低于上限档）
	ModeLevels   = "levels"   // 入场等级落在 [minLevel, maxLevel]
	ModeSelected = "selected" // 只对 dungeonIds 里列出的副本
)

// 参数模式：pvf = 沿用客户端原值（不接管），custom = 使用本规则给的数值。
const (
	ValuePVF    = "pvf"
	ValueCustom = "custom"
)

// 复活/药水这类「限制」多一个 disabled（关闭该机制）。
const ValueDisabled = "disabled"

// 血条开关：0 = 跟随源，1 = 开启，2 = 关闭（只影响显示，不改变实际血量）。
const (
	BarSource = 0
	BarOn     = 1
	BarOff    = 2
)

// 规则数量上限（110 同样是 32 条，导入后合并计算）。
const MaxRules = 32

// NeutralPercent 是「保持原版」的倍率：percent 以百分之一倍为单位，100 = 1.00 倍。
//
// 它是**所有因子与血量倍率的默认值**；各因子的 floor（战斗/行为 1.00 倍、硬直 0.01 倍）
// 只是**校验下限**。两者不能混用：把下限当默认值会让新建规则看起来像
// 「把硬直恢复值压到原版的 1%」——那是极端设置，不是默认。
const NeutralPercent = 100

// Rule 是一条副本难度规则。字段名与 110 的规则文件逐字一致。
type Rule struct {
	ID      string `json:"id"`
	Name    string `json:"name"`
	Enabled bool   `json:"enabled"`
	Mode    string `json:"mode"`

	MinLevel int `json:"minLevel"`
	MaxLevel int `json:"maxLevel"`

	DungeonIDs  []uint32 `json:"dungeonIds"`
	ExcludedIDs []uint32 `json:"excludedIds"`

	// 血量：percent 是百分比的百分之一（100 = 1.00 倍，5000 = 50 倍）。
	Percent uint32 `json:"percent"`
	// MaxRows 是血条层数上限，只限制显示行数。
	MaxRows    uint32 `json:"maxRows"`
	BossHPBar  byte   `json:"bossHpBar"`
	SmallHPBar byte   `json:"smallHpBar"`
	HPMode     string `json:"hpMode"`
	RowsMode   string `json:"rowsMode"`

	// 使用次数类限制（下次进入生效）。
	ReviveMode  string `json:"reviveMode"`
	ReviveLimit uint32 `json:"reviveLimit"`
	PotionMode  string `json:"potionMode"`
	PotionLimit uint32 `json:"potionLimit"`

	// 战斗倍率（小怪）。
	AttackMode      string `json:"attackMode"`
	AttackPercent   uint32 `json:"attackPercent"`
	AttackSpeedMode string `json:"attackSpeedMode"`
	// AttackSpeedPercent 是攻击速度倍率。
	AttackSpeedPercent uint32 `json:"attackSpeedPercent"`
	MoveSpeedMode      string `json:"moveSpeedMode"`
	MoveSpeedPercent   uint32 `json:"moveSpeedPercent"`
	DefenseMode        string `json:"defenseMode"`
	DefensePercent     uint32 `json:"defensePercent"`

	// 行为参数（小怪）。
	AttackWaitMode           string `json:"attackWaitMode"`
	AttackWaitPercent        uint32 `json:"attackWaitPercent"`
	SightMode                string `json:"sightMode"`
	SightPercent             uint32 `json:"sightPercent"`
	WarlikeMode              string `json:"warlikeMode"`
	WarlikePercent           uint32 `json:"warlikePercent"`
	SkillCooldownMode        string `json:"skillCooldownMode"`
	SkillCooldownPercent     uint32 `json:"skillCooldownPercent"`
	BossAttackWaitMode       string `json:"bossAttackWaitMode"`
	BossAttackWaitPercent    uint32 `json:"bossAttackWaitPercent"`
	BossSightMode            string `json:"bossSightMode"`
	BossSightPercent         uint32 `json:"bossSightPercent"`
	BossWarlikeMode          string `json:"bossWarlikeMode"`
	BossWarlikePercent       uint32 `json:"bossWarlikePercent"`
	BossSkillCooldownMode    string `json:"bossSkillCooldownMode"`
	BossSkillCooldownPercent uint32 `json:"bossSkillCooldownPercent"`

	// 硬直恢复允许 0%，用于观察完全关闭恢复时的行为；抗性下限仍为 1。
	HitRecoveryMode                      string `json:"hitRecoveryMode"`
	HitRecoveryPercent                   uint32 `json:"hitRecoveryPercent"`
	HitResistanceMode                    string `json:"hitResistanceMode"`
	HitResistancePercent                 uint32 `json:"hitResistancePercent"`
	HitResistanceIncreaseTimeMode        string `json:"hitResistanceIncreaseTimeMode"`
	HitResistanceIncreaseTimePercent     uint32 `json:"hitResistanceIncreaseTimePercent"`
	HitResistanceDecreaseTimeMode        string `json:"hitResistanceDecreaseTimeMode"`
	HitResistanceDecreaseTimePercent     uint32 `json:"hitResistanceDecreaseTimePercent"`
	BossHitRecoveryMode                  string `json:"bossHitRecoveryMode"`
	BossHitRecoveryPercent               uint32 `json:"bossHitRecoveryPercent"`
	BossHitResistanceMode                string `json:"bossHitResistanceMode"`
	BossHitResistancePercent             uint32 `json:"bossHitResistancePercent"`
	BossHitResistanceIncreaseTimeMode    string `json:"bossHitResistanceIncreaseTimeMode"`
	BossHitResistanceIncreaseTimePercent uint32 `json:"bossHitResistanceIncreaseTimePercent"`
	BossHitResistanceDecreaseTimeMode    string `json:"bossHitResistanceDecreaseTimeMode"`
	BossHitResistanceDecreaseTimePercent uint32 `json:"bossHitResistanceDecreaseTimePercent"`
}

// Set 是规则文件的信封。catalogVersion 是副本目录的指纹，用来防止把别处的
// 规则导进一份副本清单已经变了的目录（110 的行为：版本不同直接拒绝导入）。
type Set struct {
	SchemaVersion  int    `json:"schemaVersion"`
	Revision       string `json:"revision"`
	CatalogVersion string `json:"catalogVersion"`
	Rules          []Rule `json:"rules"`
}

// ExportFile 是「批量导出」落盘的文件结构，也是「批量导入」接受的格式。
type ExportFile struct {
	Format         string `json:"format"`
	SchemaVersion  int    `json:"schemaVersion"`
	CatalogVersion string `json:"catalogVersion"`
	Rules          []Rule `json:"rules"`
}

// Capabilities 描述「当前 115 服务端 + 客户端补丁」到底支持规则的哪些字段。
// 不支持的部分在界面上必须禁用并写明原因，且导入时拒绝，不能默默丢掉。
// JSON 字段名沿用 110 服务端自己的能力位命名，便于两边对照。
type Capabilities struct {
	HP          bool `json:"hpMultiplierSupported"`
	UnlimitedHP bool `json:"hpMaximumOptionsSupported"`
	Movement    bool `json:"movementMultiplierSupported"`
	Recovery    bool `json:"hitRecoveryMultiplierSupported"`
	// UsageLimits 使用次数（复活/药水）。
	UsageLimits bool `json:"usageLimitsSupported"`
	// BossHPBar 领主大血条下方的细红总血条开关。
	BossHPBar bool `json:"bossHpBarSupported"`
	// ExtendedHP 解除血量倍率 100 倍 / 血条 10 行的原生上限。
	ExtendedHP bool `json:"extendedHpOptionsSupported"`
	// CombatMultipliers 攻击/攻速/移速/防御倍率。
	CombatMultipliers bool `json:"combatMultipliersSupported"`
	// MonsterAI 小怪行为（攻击间隔/视野/好战/冷却）。
	MonsterAI bool `json:"monsterAiOptionsSupported"`
	// MonsterAIExtra 好战与技能冷却的附加项。
	MonsterAIExtra bool `json:"monsterAiExtraOptionsSupported"`
	// BossAI BOSS 行为。
	BossAI bool `json:"bossAiOptionsSupported"`
	// Hitstun 硬直与硬直抗性。
	Hitstun bool `json:"hitstunOptionsSupported"`
}

// Any 表示能力位里有任何一项可用（用于界面判断「补丁是否已就位」）。
func (c Capabilities) Any() bool {
	return c.HP || c.UnlimitedHP || c.Movement || c.Recovery || c.UsageLimits || c.BossHPBar || c.ExtendedHP || c.CombatMultipliers ||
		c.MonsterAI || c.MonsterAIExtra || c.BossAI || c.Hitstun
}

// Labels 返回能力位的中文名，供界面逐条显示「支持/不支持」。
func (c Capabilities) Labels() []CapabilityLabel {
	if c.UnlimitedHP {
		return []CapabilityLabel{{"最大血量倍率", c.HP}, {"攻击、攻速、移速、防御", c.CombatMultipliers}, {"小怪攻击行为", c.MonsterAI && c.MonsterAIExtra}, {"BOSS 攻击行为", c.BossAI}, {"小怪与 BOSS 硬直恢复及抗性", c.Recovery && c.Hitstun}}
	}
	return []CapabilityLabel{
		{"血量倍率", c.HP || c.ExtendedHP},
		{"移动速度倍率", c.Movement || c.CombatMultipliers},
		{"硬直恢复值倍率", c.Recovery || c.Hitstun},
		{"血量倍率与血条层数（扩展血量选项）", c.ExtendedHP},
		{"小怪战斗倍率（攻击/攻速/移速/防御）", c.CombatMultipliers},
		{"小怪行为参数（攻击间隔/视野）", c.MonsterAI},
		{"小怪行为扩展（好战/技能冷却）", c.MonsterAIExtra},
		{"BOSS 行为参数", c.BossAI},
		{"硬直与硬直抗性", c.Hitstun},
		{"血条开关（领主/小怪总血条）", c.BossHPBar},
		{"使用次数限制（复活/药水）", c.UsageLimits},
	}
}

// 能力位的**字段名**常量（与 Capabilities 上的 json 标签逐字一致）。
//
// FactorSpec.Capability 用的就是这套名字，好处是界面可以直接
// `caps[spec.capability]` 取布尔值，不必在前端再抄一张「因子分组 → 能力位」的映射表
// ——抄一张就一定会和这里的能力位漂移。一致性由 TestCapabilityKeysMatchJSONTags 守住。
const (
	CapUsageLimits    = "usageLimitsSupported"
	CapBossHPBar      = "bossHpBarSupported"
	CapExtendedHP     = "extendedHpOptionsSupported"
	CapCombat         = "combatMultipliersSupported"
	CapMovement       = "movementMultiplierSupported"
	CapRecovery       = "hitRecoveryMultiplierSupported"
	CapMonsterAI      = "monsterAiOptionsSupported"
	CapMonsterAIExtra = "monsterAiExtraOptionsSupported"
	CapBossAI         = "bossAiOptionsSupported"
	CapHitstun        = "hitstunOptionsSupported"
)

// CapabilityLabel 是能力位与其中文名的一行。
type CapabilityLabel struct {
	Name      string `json:"name"`
	Supported bool   `json:"supported"`
}

// NewSet 返回一份空规则集，带上当前副本目录指纹与一个新的 revision。
func NewSet(catalogVersion string) Set {
	return Set{SchemaVersion: SchemaVersion, Revision: NewRevision(), CatalogVersion: catalogVersion, Rules: []Rule{}}
}

// NewRevision 生成一个随机 revision（UUID v4 形式，与 110 的可读性一致）。
func NewRevision() string {
	var b [16]byte
	if _, err := rand.Read(b[:]); err != nil {
		return "00000000-0000-4000-8000-000000000000"
	}
	b[6] = (b[6] & 0x0f) | 0x40
	b[8] = (b[8] & 0x3f) | 0x80
	s := hex.EncodeToString(b[:])
	return fmt.Sprintf("%s-%s-%s-%s-%s", s[0:8], s[8:12], s[12:16], s[16:20], s[20:32])
}

// Blank 生成一条带默认值的空规则；默认值只在这里维护一份，界面不再手抄。
func Blank(name string) Rule {
	r := Rule{
		ID:       NewRevision(),
		Name:     strings.TrimSpace(name),
		Enabled:  true,
		Mode:     ModeLevels,
		MinLevel: 1,
		MaxLevel: 114,
		Percent:  300,
		MaxRows:  3,
	}
	r.Normalize()
	return r
}

// Normalize 把缺省/零值补齐成 110 的默认语义：空模式为 pvf，零倍率为 100。
// 导入外来文件时必须先调用它，否则「字段缺失」会被当成「0 倍」这种危险值。
func (r *Rule) Normalize() {
	if r.Name == "" {
		r.Name = "未命名规则"
	}
	if r.Mode == "" {
		r.Mode = ModeBelow110
	}
	// 空切片必须归成 `[]` 而不是 `null`：Go 的 nil 切片会被序列化成 null，
	// 前端（以及 110 的字段约定）都按数组用，`r.excludedIds.length` 会直接抛
	// "Cannot read properties of null"，把整页渲染打断。
	if r.DungeonIDs == nil {
		r.DungeonIDs = []uint32{}
	}
	if r.ExcludedIDs == nil {
		r.ExcludedIDs = []uint32{}
	}
	if r.MinLevel == 0 {
		r.MinLevel = 1
	}
	if r.MaxLevel == 0 {
		r.MaxLevel = 109
	}
	if r.Percent == 0 {
		r.Percent = 100
	}
	if r.MaxRows == 0 {
		r.MaxRows = 3
	}
	if r.HPMode == "" {
		r.HPMode = ValuePVF
	}
	if r.RowsMode == "" {
		r.RowsMode = ValuePVF
	}
	for _, f := range factorFields(r) {
		if *f.mode == "" {
			*f.mode = ValuePVF
		}
		if *f.percent == 0 && (*f.mode != ValueCustom || f.floor > 0) {
			*f.percent = NeutralPercent
		}
	}
	if r.ReviveMode == "" {
		r.ReviveMode = ValuePVF
	}
	if r.PotionMode == "" {
		r.PotionMode = ValuePVF
	}
	if r.ReviveLimit == 0 {
		r.ReviveLimit = 3
	}
	if r.PotionLimit == 0 {
		r.PotionLimit = 5
	}
}

// factor 是一对「模式 + 倍率」字段的运行时视图。
type factor struct {
	name    string
	mode    *string
	percent *uint32
	// floor 是这一项的合法下限：战斗/行为是 100（1.00 倍），硬直是 1。
	floor uint32
	// group 决定界面上把倍率分成哪几块（战斗 / 小怪 AI / BOSS AI / 硬直）。
	group string
	// capKey 是这一项归哪个能力位管（取 Cap* 常量，即 Capabilities 的字段名）。
	// 它比 group 更细：同属「小怪 AI」一组，攻击间隔与视野归 MonsterAI，
	// 好战与技能冷却归 MonsterAIExtra。
	capKey string
	// modeKey / percentKey 是它们在 JSON 里的键名，供界面自动生成控件。
	// 必须与结构体上的 json 标签一致，由 TestFactorSpecsMatchJSONTags 守住。
	modeKey    string
	percentKey string
}

// 能力位分组，决定界面上把倍率分成哪几块。
const (
	GroupCombat  = "combat"
	GroupAI      = "ai"
	GroupBossAI  = "bossai"
	GroupHitstun = "hitstun"
)

// GroupLabels 是分组的中文名。
var GroupLabels = map[string]string{
	GroupCombat:  "战斗倍率（小怪）",
	GroupAI:      "行为参数（小怪）",
	GroupBossAI:  "行为参数（BOSS）",
	GroupHitstun: "硬直与硬直抗性（小怪 / BOSS）",
}

// FactorSpec 是一对「模式 + 倍率」字段的描述。界面据此自动生成 20 组控件，
// 避免前端再抄一份字段表 —— 抄一份就一定会和 JSON 契约漂移。
type FactorSpec struct {
	Name       string `json:"name"`
	ModeKey    string `json:"modeKey"`
	PercentKey string `json:"percentKey"`
	Floor      uint32 `json:"floor"`
	Group      string `json:"group"`
	GroupLabel string `json:"groupLabel"`
	// Capability 是这一项所需的能力位**字段名**（Capabilities 的 json 标签）。
	// 界面直接取值即可：caps[spec.capability]。这样「哪些因子归哪个能力位」
	// 只有后端一处定义。
	Capability string `json:"capability"`
}

// FactorSpecs 返回全部倍率字段描述（顺序即界面顺序）。
func FactorSpecs() []FactorSpec {
	r := Rule{}
	specs := make([]FactorSpec, 0, 20)
	for _, f := range factorFields(&r) {
		specs = append(specs, FactorSpec{
			Name: f.name, ModeKey: f.modeKey, PercentKey: f.percentKey, Floor: f.floor,
			Group: f.group, GroupLabel: GroupLabels[f.group], Capability: f.capKey,
		})
	}
	return specs
}

// factorFields 返回全部倍率字段。顺序即界面上的顺序，也用于校验与导入检查。
func factorFields(r *Rule) []factor {
	return []factor{
		{"攻击倍率", &r.AttackMode, &r.AttackPercent, 1, GroupCombat, CapCombat, "attackMode", "attackPercent"},
		{"攻击速度倍率", &r.AttackSpeedMode, &r.AttackSpeedPercent, 1, GroupCombat, CapCombat, "attackSpeedMode", "attackSpeedPercent"},
		{"移动速度倍率", &r.MoveSpeedMode, &r.MoveSpeedPercent, 1, GroupCombat, CapMovement, "moveSpeedMode", "moveSpeedPercent"},
		{"防御倍率", &r.DefenseMode, &r.DefensePercent, 1, GroupCombat, CapCombat, "defenseMode", "defensePercent"},
		{"小怪攻击等待加速", &r.AttackWaitMode, &r.AttackWaitPercent, 1, GroupAI, CapMonsterAI, "attackWaitMode", "attackWaitPercent"},
		{"小怪索敌范围倍率", &r.SightMode, &r.SightPercent, 1, GroupAI, CapMonsterAI, "sightMode", "sightPercent"},
		{"小怪好战性倍率", &r.WarlikeMode, &r.WarlikePercent, 1, GroupAI, CapMonsterAIExtra, "warlikeMode", "warlikePercent"},
		{"小怪技能冷却加速", &r.SkillCooldownMode, &r.SkillCooldownPercent, 1, GroupAI, CapMonsterAIExtra, "skillCooldownMode", "skillCooldownPercent"},
		{"BOSS 攻击等待加速", &r.BossAttackWaitMode, &r.BossAttackWaitPercent, 1, GroupBossAI, CapBossAI, "bossAttackWaitMode", "bossAttackWaitPercent"},
		{"BOSS 索敌范围倍率", &r.BossSightMode, &r.BossSightPercent, 1, GroupBossAI, CapBossAI, "bossSightMode", "bossSightPercent"},
		{"BOSS 好战性倍率", &r.BossWarlikeMode, &r.BossWarlikePercent, 1, GroupBossAI, CapBossAI, "bossWarlikeMode", "bossWarlikePercent"},
		{"BOSS 技能冷却加速", &r.BossSkillCooldownMode, &r.BossSkillCooldownPercent, 1, GroupBossAI, CapBossAI, "bossSkillCooldownMode", "bossSkillCooldownPercent"},
		{"小怪硬直恢复值倍率", &r.HitRecoveryMode, &r.HitRecoveryPercent, 0, GroupHitstun, CapRecovery, "hitRecoveryMode", "hitRecoveryPercent"},
		{"小怪硬直抗性值倍率", &r.HitResistanceMode, &r.HitResistancePercent, 1, GroupHitstun, CapHitstun, "hitResistanceMode", "hitResistancePercent"},
		{"小怪硬直抗性增长时间倍率", &r.HitResistanceIncreaseTimeMode, &r.HitResistanceIncreaseTimePercent, 1, GroupHitstun, CapHitstun, "hitResistanceIncreaseTimeMode", "hitResistanceIncreaseTimePercent"},
		{"小怪硬直抗性衰减时间倍率", &r.HitResistanceDecreaseTimeMode, &r.HitResistanceDecreaseTimePercent, 1, GroupHitstun, CapHitstun, "hitResistanceDecreaseTimeMode", "hitResistanceDecreaseTimePercent"},
		{"BOSS 硬直恢复值倍率", &r.BossHitRecoveryMode, &r.BossHitRecoveryPercent, 0, GroupHitstun, CapRecovery, "bossHitRecoveryMode", "bossHitRecoveryPercent"},
		{"BOSS 硬直抗性值倍率", &r.BossHitResistanceMode, &r.BossHitResistancePercent, 1, GroupHitstun, CapHitstun, "bossHitResistanceMode", "bossHitResistancePercent"},
		{"BOSS 硬直抗性增长时间倍率", &r.BossHitResistanceIncreaseTimeMode, &r.BossHitResistanceIncreaseTimePercent, 1, GroupHitstun, CapHitstun, "bossHitResistanceIncreaseTimeMode", "bossHitResistanceIncreaseTimePercent"},
		{"BOSS 硬直抗性衰减时间倍率", &r.BossHitResistanceDecreaseTimeMode, &r.BossHitResistanceDecreaseTimePercent, 1, GroupHitstun, CapHitstun, "bossHitResistanceDecreaseTimeMode", "bossHitResistanceDecreaseTimePercent"},
	}
}
