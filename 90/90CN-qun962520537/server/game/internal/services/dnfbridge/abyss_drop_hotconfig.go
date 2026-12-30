package dnfbridge

// 本文件是「深渊掉落热更」的服务端消费点（GM 后台 gm-config.json → 游戏服零重启生效）。
//
// ── 为什么需要它（问题现场）───────────────────────────────────────────────
//
// GM 后台的在线配置里一直有 `abyssDrop: {enabled, multiplier}` 这一项，但**游戏服
// 从来没有读过它**（对运行中的二进制 grep `abyssDrop` 命中 0 次），所以后台把倍率
// 改成 2.0 / 3.0 对掉率**零影响**。真正能调深渊掉率的只有 `DNFBRIDGE_*` 环境变量，
// 而环境变量只能改 server.env + 重启游戏服。
//
// 本文件把 `abyssDrop` 接进**已经在用的热配置通道**（与 `gm_announce.go` /
// `gm_inherit.go` / `dungeon_multi_epic_reward.go` 同一套）：
//
//	gm-config.json 每次深渊结算现读 → 改文件/后台保存 → **下一次结算立即生效**，
//	不需要重启游戏服、不需要重连、不需要动客户端。
//
// ── 配置（gm-config.json 顶层键 `abyssDrop`）──────────────────────────────
//
//	{
//	  "abyssDrop": {
//	    "enabled": true,            // 总开关。false = 完全按原样（等价 multiplier=1）
//	    "multiplier": 2.0,          // 全局掉落倍率 0..20：投骰次数 × N、碎片数量 × N
//	    "epicMultiplier": 1.0,      // 史诗(rarity 4)窗口倍率 0..20：史诗装备相对概率 × N
//	    "epicOnly": false,          // true = 只允许史诗落地（普通/高级/稀有抽到即丢，不降级）
//	    "chanceMultiplier": 1.0,    // 命中率倍率 0..20：只对 chance<1000 的难度有意义
//	    "fragmentAmounts": {"1": 7} // 可选：按副本难度覆盖基础碎片数（0..4，0..50）
//	  }
//	}
//
// 语义（已与操作者口径对齐，报告里逐条写死）：
//
//  1. `multiplier` 作用在**次数**上（最直观、可核对）：
//     - 概率支投骰次数 = round(基础次数 × multiplier)，硬上限 64；
//     - 保底碎片数量 = round(基础数量 × multiplier)，硬上限 50。
//     ⇒ 2.0 就是"每房间装备投骰 8→16 次、难度1碎片 7→14 个"。
//  2. `epicMultiplier` 只放大/缩小 `[basis of rarity dicision]` 里**史诗那一档的窗口**，
//     不动别的稀有度档；>1 时最多把窗口补满到 1e6（史诗概率上限 100%）。
//  3. `chanceMultiplier` 作用在命中率 `chance` 上（原值 = rate，已封顶 1000）：
//     因为 finalB2 里难度 1..4 的 rate 已经是 1000（每投必中），只有难度 0（rate 670）
//     能靠它继续上调；>1 想加产量请用 `multiplier`。
//  4. `enabled=false`（或文件/键缺失）⇒ 以上一律不参与，**逐字节等于改动前**；
//     非法值（负数/NaN/超范围）逐项回退默认值并记一条 `-invalid` 事件，绝不静默变 0。
//  5. 读不到 gm-config.json（路径不存在/JSON 坏）⇒ 同样回退默认，不影响掉落。
//
// ── 读取点（本文件只提供读 + 数学；接线在别处）────────────────────────────
//
//	currentNativePVFHellReward（private_pvf_drop_rules.go，official-24.9 原生支）
//	 → 概率装备支：投骰次数 / 命中率 / 史诗窗口 / 只掉史诗闸门
//	grantAbyssEpicFragmentGuarantee（dungeon_hell_party_epic_fragment.go）
//	 → 保底碎片支：数量倍率 + 按难度覆盖表
//	planCurrentRiftBossDrops / currentRiftLootDefinition.selectItems（魔界裂缝）
//	 → 裂缝碎片数量倍率（进图时冻结的候选池不变）
//
// 事件里会带 `abyss_drop_switch=enabled|off`、`abyss_drop_multiplier=`、
// `abyss_drop_source=` 等字段，线上一次深渊就能核对是否读到了新配置。

import (
	"encoding/json"
	"fmt"
	"math"
	"os"
	"strconv"
	"strings"
)

const (
	// abyssDropConfigKey 是 gm-config.json 的顶层键（与 GM 后台一致）。
	abyssDropConfigKey = "abyssDrop"

	// abyssDropMultiplierMax / abyssDropEpicMultiplierMax / abyssDropChanceMultiplierMax
	// 是三个倍率的硬上限：挡住把倍数写错成 1000 之类把经济打崩。
	abyssDropMultiplierMax       = 20.0
	abyssDropEpicMultiplierMax   = 20.0
	abyssDropChanceMultiplierMax = 20.0

	// abyssDropMaxRewardRolls 是概率支投骰次数的硬上限（基础 8，×20 = 160 再截断）。
	abyssDropMaxRewardRolls = 64
	// abyssDropMaxFragmentAmount 是保底碎片数量的硬上限（与 env 表的 50 同口径）。
	abyssDropMaxFragmentAmount = 50

	// ── 史诗件数池（「每把 1–4 件、史诗总概率 40%」）────────────────────────
	// 判定分母：百万分率（ppm）。epicTotalChancePpm 是**每房间**出史诗的总概率；
	// 出了之后再按 epicCountWeights 的 1..4 档（归一化）抽件数。
	abyssEpicTotalChanceBound = 1000000
	// abyssEpicCountMax 是件数上限（配置只允许 0..4，这里做硬上限）。
	abyssEpicCountMax = 4
	// abyssDropPerDungeonMaxID 是按副本配置的键（dungeon id）合法上限：
	// 只用来挡住明显写错的键（时间戳/负值），PVF 现有副本 id 都远小于它。
	abyssDropPerDungeonMaxID = 1 << 40
)

// gmAbyssDropConfig 是 gm-config.json `abyssDrop` 的原始形状。
type gmAbyssDropConfig struct {
	Enabled          bool           `json:"enabled"`
	Multiplier       float64        `json:"multiplier"`
	EpicMultiplier   float64        `json:"epicMultiplier"`
	ChanceMultiplier float64        `json:"chanceMultiplier"`
	EpicOnly         bool           `json:"epicOnly"`
	FragmentAmounts  map[string]int `json:"fragmentAmounts"`
	// 史诗件数池（每房间）：先按 epicTotalChancePpm 判是否出史诗，出了再按
	// epicCountWeights 的 1..4 档归一化抽件数。Enabled=false ⇒ 完全走旧行为。
	EpicPoolEnabled    bool           `json:"epicPoolEnabled"`
	EpicTotalChancePpm int            `json:"epicTotalChancePpm"`
	EpicCountWeights   map[string]int `json:"epicCountWeights"`
	// EpicRoadMultiplier 是「史诗之路（6065 等）每次结算的倍数」：
	// 1=原样（1~4 件），2=判定两次，3=三次，以此类推。只作用于史诗之路副本。
	EpicRoadMultiplier int `json:"epicRoadMultiplier"`
	// PerDungeon 是「按副本覆盖史诗件数池」映射：键 = dungeon id 字符串，
	// 值形状与上面的 epicPool 三个字段相同。**不配置 = 完全走全局（旧行为）**。
	// 配了某副本 ⇒ 该副本结算时用这里的值（含 epicPoolEnabled=false 表示该副本
	// 不走件数池，回落到该副本原本的 PVF 掉落规则）。
	PerDungeon map[string]gmAbyssDropEpicPool `json:"perDungeon"`
	UpdatedAt  string                         `json:"updatedAt"`
	UpdatedBy  string                         `json:"updatedBy"`
}

// gmAbyssDropEpicPool 是 `abyssDrop.perDungeon.<dungeonId>` 的原始形状
// （与顶层 epicPoolEnabled/epicTotalChancePpm/epicCountWeights 同构）。
type gmAbyssDropEpicPool struct {
	EpicPoolEnabled    bool           `json:"epicPoolEnabled"`
	EpicTotalChancePpm int            `json:"epicTotalChancePpm"`
	EpicCountWeights   map[string]int `json:"epicCountWeights"`
}

// abyssDropEpicPool 是归一化后的「按副本」史诗件数池。
type abyssDropEpicPool struct {
	Enabled        bool
	TotalChancePpm int
	CountWeights   map[int]int
}

// abyssDropHot 是归一化后的热配置（消费点每次现读）。
type abyssDropHot struct {
	Enabled          bool
	Multiplier       float64
	EpicMultiplier   float64
	ChanceMultiplier float64
	EpicOnly         bool
	// FragmentAmounts 的键是副本难度 0..4。
	FragmentAmounts map[int]int
	// ── 史诗件数池（每房间，与上面的倍率互不影响）──────────────────────────
	EpicPoolEnabled    bool
	EpicTotalChancePpm int
	// EpicCountWeights 的键是 0..4；抽取时只用 1..4 档并归一化。
	EpicCountWeights map[int]int
	// EpicRoadMultiplier 是史诗之路每次结算的倍数：1=原样，2=判定两次，3=三次（上限 10）。
	// 只对史诗之路副本生效；perDungeon 命中时沿用同一倍数。
	EpicRoadMultiplier int
	// ── 按副本覆盖（gm-config.json `abyssDrop.perDungeon`）────────────────────
	// PerDungeon 键 = dungeon id；空/nil = 全部副本走全局（旧行为）。
	// forDungeon(id) 命中时把上面三个 EpicPool* 字段整体换成该副本的值，并把
	// PerDungeonHit/DungeonID 置位（事件/诊断用）。
	PerDungeon    map[int64]abyssDropEpicPool
	PerDungeonHit bool
	DungeonID     int64
	// Source 是实际读到的文件路径（读不到为空）；ConfigFound=false 表示"没读到"。
	Source      string
	ConfigFound bool
	UpdatedAt   string
	UpdatedBy   string
	// Invalid 非空 = 某些字段非法并已回退默认值（事件里点名，不静默）。
	Invalid []string
}

// abyssDropEpicPoolDefaultWeights 是「40% 出史诗；出了以后 1件50%/2件30%/3件15%/4件10%」
// 的默认权重（只在 40% 内归一化）。**没有 0 件档**：0 件 = 没出，不属于件数分布。
// 换算成每房间：1件 20% / 2件 12% / 3件 6% / 4件 4% / 0件 60%；
// 期望 = 0.4 × (1*0.5 + 2*0.3 + 3*0.15 + 4*0.1) = 0.74 件/房间。
func abyssDropEpicPoolDefaultWeights() map[int]int {
	return map[int]int{1: 500000, 2: 300000, 3: 150000, 4: 100000}
}

// abyssDropHotDefault 是"完全按原样"的零值语义。
func abyssDropHotDefault() abyssDropHot {
	return abyssDropHot{
		EpicRoadMultiplier: 1,
		Multiplier:         1,
		EpicMultiplier:     1,
		ChanceMultiplier:   1,
		FragmentAmounts:    map[int]int{},
		EpicTotalChancePpm: 400000,
		EpicCountWeights:   abyssDropEpicPoolDefaultWeights(),
		PerDungeon:         map[int64]abyssDropEpicPool{},
	}
}

// active 报告本局是否真的按热配置改掉落。
func (h abyssDropHot) active() bool { return h.ConfigFound && h.Enabled }

// switchText 是事件字段 `abyss_drop_switch=` 的取值。
func (h abyssDropHot) switchText() string {
	if h.active() {
		return "enabled"
	}
	return "off"
}

// sourceText 是事件字段 `abyss_drop_source=` 的取值（读不到时 `-`）。
func (h abyssDropHot) sourceText() string {
	if strings.TrimSpace(h.Source) == "" {
		return "-"
	}
	return h.Source
}

// readAbyssDropHot 解析 gm-config.json 字节流（只取 `abyssDrop` 键）。
//
// 口径：**缺键 = off**（不是 enabled）；只有显式 `"enabled": true` 才动掉落。
// 逐字段解析：**单个字段类型写错只回退该字段**并记进 Invalid，不会因为一处笔误
// 把整份热配置（以及掉落）静默关掉。
func readAbyssDropHot(data []byte) abyssDropHot {
	hot := abyssDropHotDefault()
	if len(data) == 0 {
		return hot
	}
	var root map[string]json.RawMessage
	if err := json.Unmarshal(data, &root); err != nil {
		return hot
	}
	rawDrop, found := root[abyssDropConfigKey]
	if !found {
		return hot
	}
	var fields map[string]json.RawMessage
	if err := json.Unmarshal(rawDrop, &fields); err != nil {
		return hot
	}
	readBool := func(name string, target *bool) {
		if raw, ok := fields[name]; ok {
			if err := json.Unmarshal(raw, target); err != nil {
				hot.Invalid = append(hot.Invalid, name)
			}
		}
	}
	readString := func(name string, target *string) {
		if raw, ok := fields[name]; ok {
			if err := json.Unmarshal(raw, target); err != nil {
				hot.Invalid = append(hot.Invalid, name)
			} else {
				*target = strings.TrimSpace(*target)
			}
		}
	}
	readMultiplier := func(name string, max float64, target *float64) {
		if raw, ok := fields[name]; !ok {
			return
		} else {
			var value float64
			if err := json.Unmarshal(raw, &value); err != nil {
				hot.Invalid = append(hot.Invalid, name)
				return
			}
			if normalized, ok := normalizeAbyssDropMultiplier(value, max); ok {
				*target = normalized
			} else {
				hot.Invalid = append(hot.Invalid, name)
			}
		}
	}
	readBool("enabled", &hot.Enabled)
	readBool("epicOnly", &hot.EpicOnly)
	readMultiplier("multiplier", abyssDropMultiplierMax, &hot.Multiplier)
	readMultiplier("epicMultiplier", abyssDropEpicMultiplierMax, &hot.EpicMultiplier)
	readMultiplier("chanceMultiplier", abyssDropChanceMultiplierMax, &hot.ChanceMultiplier)
	readInt := func(name string, min int, max int, target *int) {
		if raw, ok := fields[name]; ok {
			var value int
			if err := json.Unmarshal(raw, &value); err != nil {
				hot.Invalid = append(hot.Invalid, name)
				return
			}
			if value < min {
				value = min
			}
			if value > max {
				value = max
			}
			*target = value
		}
	}
	readInt("epicRoadMultiplier", 1, 10, &hot.EpicRoadMultiplier)
	readString("updatedAt", &hot.UpdatedAt)
	readString("updatedBy", &hot.UpdatedBy)
	if raw, ok := fields["fragmentAmounts"]; ok {
		var amounts map[string]int
		if err := json.Unmarshal(raw, &amounts); err != nil {
			hot.Invalid = append(hot.Invalid, "fragmentAmounts")
		}
		for key, value := range amounts {
			difficulty, err := strconv.Atoi(strings.TrimSpace(key))
			if err != nil || difficulty < 0 || difficulty > 4 || value < 0 || value > abyssDropMaxFragmentAmount {
				hot.Invalid = append(hot.Invalid, "fragmentAmounts:"+key)
				continue
			}
			hot.FragmentAmounts[difficulty] = value
		}
	}
	// 史诗件数池（每房间）：全局 + 按副本覆盖。
	hot.EpicPoolEnabled, hot.EpicTotalChancePpm, hot.EpicCountWeights = readAbyssDropEpicPoolFields(
		fields, "", abyssDropEpicPool{
			Enabled:        hot.EpicPoolEnabled,
			TotalChancePpm: hot.EpicTotalChancePpm,
			CountWeights:   hot.EpicCountWeights,
		}, &hot.Invalid)
	if sum := epicCountWeightSumOf(hot.EpicCountWeights); sum <= 0 {
		hot.Invalid = append(hot.Invalid, "epicCountWeights:sum1to4")
		hot.EpicCountWeights = abyssDropEpicPoolDefaultWeights()
	}
	if perDungeon, invalid := readAbyssDropPerDungeon(fields, hot); len(perDungeon) > 0 || len(invalid) > 0 {
		if len(perDungeon) > 0 {
			hot.PerDungeon = perDungeon
		}
		hot.Invalid = append(hot.Invalid, invalid...)
	}
	return hot
}

// readAbyssDropEpicPoolFields 归一化一个「史诗件数池」字段组（顶层或 perDungeon 子项）。
// 返回三个取值 + 把非法字段名追加进 invalid（prefix 用来区分全局/按副本）。
func readAbyssDropEpicPoolFields(
	fields map[string]json.RawMessage,
	prefix string,
	base abyssDropEpicPool,
	invalid *[]string,
) (bool, int, map[int]int) {
	enabled := base.Enabled
	total := base.TotalChancePpm
	weights := base.CountWeights
	if raw, ok := fields["epicPoolEnabled"]; ok {
		if err := json.Unmarshal(raw, &enabled); err != nil {
			*invalid = append(*invalid, prefix+"epicPoolEnabled")
			enabled = base.Enabled
		}
	}
	if raw, ok := fields["epicTotalChancePpm"]; ok {
		var value int
		if err := json.Unmarshal(raw, &value); err != nil || value < 0 || value > abyssEpicTotalChanceBound {
			*invalid = append(*invalid, prefix+"epicTotalChancePpm")
		} else {
			total = value
		}
	}
	if raw, ok := fields["epicCountWeights"]; ok {
		var rawWeights map[string]int
		if err := json.Unmarshal(raw, &rawWeights); err != nil {
			*invalid = append(*invalid, prefix+"epicCountWeights")
		} else {
			normalized := make(map[int]int, abyssEpicCountMax+1)
			for key, value := range rawWeights {
				count, err := strconv.Atoi(strings.TrimSpace(key))
				// 件数分布只允许 1..4；**不允许 0 档**（0 件 = 没出，不在分布里）。
				if err != nil || count < 1 || count > abyssEpicCountMax ||
					value < 0 || value > abyssEpicTotalChanceBound {
					*invalid = append(*invalid, prefix+"epicCountWeights:"+key)
					continue
				}
				normalized[count] = value
			}
			if len(normalized) > 0 {
				weights = normalized
			}
		}
	}
	return enabled, total, weights
}

// readAbyssDropPerDungeon 解析 `abyssDrop.perDungeon`：键 = dungeon id，值 = 件数池。
//
// 子项里**没写的字段继承全局归一化后的值**（例如只写 epicCountWeights + 总概率，
// epicPoolEnabled 自动沿用全局），避免运维漏写一个字段就整段失效。子项写了但值
// 非法 ⇒ 该字段回退继承值并记 `perDungeon:<id>.<field>`；键不是正整数 ⇒ 整条丢弃
// 并记 `perDungeon:<key>`。不配置 perDungeon ⇒ 返回空 map（行为与改动前一致）。
func readAbyssDropPerDungeon(
	fields map[string]json.RawMessage,
	global abyssDropHot,
) (map[int64]abyssDropEpicPool, []string) {
	raw, ok := fields["perDungeon"]
	if !ok {
		return nil, nil
	}
	var entries map[string]json.RawMessage
	if err := json.Unmarshal(raw, &entries); err != nil {
		return nil, []string{"perDungeon"}
	}
	if len(entries) == 0 {
		return nil, nil
	}
	invalid := make([]string, 0)
	out := make(map[int64]abyssDropEpicPool, len(entries))
	for key, value := range entries {
		dungeonID, err := strconv.ParseInt(strings.TrimSpace(key), 10, 64)
		if err != nil || dungeonID <= 0 || dungeonID > abyssDropPerDungeonMaxID {
			invalid = append(invalid, "perDungeon:"+key)
			continue
		}
		var poolFields map[string]json.RawMessage
		if err := json.Unmarshal(value, &poolFields); err != nil {
			invalid = append(invalid, "perDungeon:"+key)
			continue
		}
		base := abyssDropEpicPool{
			Enabled:        global.EpicPoolEnabled,
			TotalChancePpm: global.EpicTotalChancePpm,
			CountWeights:   global.EpicCountWeights,
		}
		enabled, total, weights := readAbyssDropEpicPoolFields(poolFields, "perDungeon:"+key+".", base, &invalid)
		if sum := epicCountWeightSumOf(weights); sum <= 0 {
			invalid = append(invalid, "perDungeon:"+key+".epicCountWeights:sum1to4")
			weights = global.EpicCountWeights
		}
		out[dungeonID] = abyssDropEpicPool{Enabled: enabled, TotalChancePpm: total, CountWeights: weights}
	}
	if len(out) == 0 {
		return nil, invalid
	}
	return out, invalid
}

// forDungeon 返回「该副本生效」的热配置视图：perDungeon 命中时把件数池三个字段
// 整体换成该副本的值（含 epicPoolEnabled=false），并置 PerDungeonHit/DungeonID；
// 未命中/没配置 ⇒ 原样返回（逐字节等同全局配置）。
func (h abyssDropHot) forDungeon(dungeonID int64) abyssDropHot {
	if dungeonID <= 0 || len(h.PerDungeon) == 0 {
		return h
	}
	pool, ok := h.PerDungeon[dungeonID]
	if !ok {
		return h
	}
	out := h
	out.PerDungeonHit = true
	out.DungeonID = dungeonID
	out.EpicPoolEnabled = pool.Enabled
	out.EpicTotalChancePpm = pool.TotalChancePpm
	out.EpicCountWeights = pool.CountWeights
	return out
}

// normalizeAbyssDropMultiplier 归一化一个倍率：缺省/0 视为 1；负数/NaN/Inf/超上限回退。
// 任何非有限值都不允许进计算（否则 math.Round(NaN) 会把掉落数搞成 0）。
func normalizeAbyssDropMultiplier(value, max float64) (float64, bool) {
	if math.IsNaN(value) || math.IsInf(value, 0) || value < 0 {
		return 1, false
	}
	if value == 0 {
		// 0 是合法输入（= 该支 0 次），但 JSON 缺字段也是 0；调用方用 enabled 控制开关，
		// 缺字段时按 1 更安全 —— 这里把 0 当 1，真正要 0 请用 enabled=false。
		return 1, true
	}
	if value > max {
		return max, true
	}
	return value, true
}

// gmLoadAbyssDropConfig 读 gm-config.json 的 `abyssDrop`（每次结算现读，热生效）。
//
// 路径与 `gm_announce.go` 完全同源：`DNFBRIDGE_GM_CONFIG_PATH` → `gm/gm-config.json`
// → `configs/gm-config.json` 兜底（容器里是 gm 的只读挂载，宿主改文件即可）。
func gmLoadAbyssDropConfig() abyssDropHot {
	data, path, err := gmReadFirstAvailable(gmGmConfigPath(), "configs/gm-config.json")
	if err != nil {
		return abyssDropHotDefault()
	}
	hot := readAbyssDropHot(data)
	hot.Source = path
	hot.ConfigFound = true
	return hot
}

// applyRewardRolls 把概率装备支的投骰次数按全局倍率放大/缩小。
func (h abyssDropHot) applyRewardRolls(base int64) int64 {
	if !h.active() {
		return base
	}
	count := int64(math.Round(float64(base) * h.Multiplier))
	if count < 0 {
		count = 0
	}
	if count > abyssDropMaxRewardRolls {
		count = abyssDropMaxRewardRolls
	}
	return count
}

// applyChance 把命中率（原值 = `[dungeon difficulty drop prob]` 的 rate，封顶 1000）
// 按 `chanceMultiplier` 缩放；判定分母固定 1001。
func (h abyssDropHot) applyChance(chance int) int {
	if !h.active() {
		return chance
	}
	value := int(math.Round(float64(chance) * h.ChanceMultiplier))
	if value < 0 {
		value = 0
	}
	if value > hellPartyRewardDropChanceDenominator-1 {
		value = hellPartyRewardDropChanceDenominator - 1
	}
	return value
}

// applyEpicWindow 把稀有度一抽的结果按 `epicMultiplier` 调整**史诗窗口**。
//
// thresholds 是 `[basis of rarity dicision]` 的一行（7 个阈值，rarity 0..5 + 兜底）。
// 原判据：roll ∈ (thresholds[3], thresholds[4]] ⇒ rarity 4（史诗）。
// 注意真档里 thresholds[4] 往往已经是 1,000,000（= 随机数上界）：往上扩不动，
// 所以倍率只能把**窗口下界往下拉**（吃掉下面那个稀有度档的一段），这也是玩家
// 感知上的"史诗掉率 ×N"。新下界 = thresholds[4] - round(原窗口 × epicMultiplier)，
// 夹在 [thresholds[1], thresholds[4]]（最多吃到 rarity 2 的起点，史诗概率上限 40% 量级）。
//
// 返回这一抽**最终**的稀有度；`>1` 时原属于更低档的一段变成史诗，`<1` 时原史诗窗口
// 的一段变成 rarity 5（池子为空 ⇒ 该抽不掉东西，与本仓"绝不降级"的既有口径一致）。
func (h abyssDropHot) applyEpicWindow(rarity int64, roll int64, thresholds []int64) int64 {
	if !h.active() || h.EpicMultiplier == 1 {
		return rarity
	}
	if len(thresholds) < 5 {
		return rarity
	}
	lower, upper := thresholds[3], thresholds[4]
	base := upper - lower
	if base <= 0 {
		return rarity
	}
	scaledLower := upper - int64(math.Round(float64(base)*h.EpicMultiplier))
	minLower := thresholds[1]
	if minLower < 0 {
		minLower = 0
	}
	if scaledLower < minLower {
		scaledLower = minLower
	}
	if scaledLower > upper {
		scaledLower = upper
	}
	switch {
	case roll > upper:
		return 5
	case roll > scaledLower:
		return 4
	default:
		// 窗口被缩小（epicMultiplier<1）：原史诗窗口里低于新下界的一段不再落地。
		if rarity == 4 {
			return 5
		}
		return rarity
	}
}

// gateRarity 实现 `epicOnly`：true 且这一抽不是史诗 ⇒ 丢弃（返回 false）。
func (h abyssDropHot) gateRarity(rarity int64) bool {
	if !h.active() || !h.EpicOnly {
		return true
	}
	return rarity == 4
}

// applyFragmentCount 把保底碎片数量按难度覆盖表 + 全局倍率换算。
//
// 顺序固定：先取 `fragmentAmounts[难度]`（有则覆盖基础值），再乘全局倍率并取整。
// 这样「按难度给数量」与「全局翻倍」两个后台输入互不吞掉。
func (h abyssDropHot) applyFragmentCount(base int, dungeonDifficulty int) int {
	if !h.active() {
		return base
	}
	value := base
	if override, found := h.FragmentAmounts[dungeonDifficulty]; found {
		value = override
	}
	count := int(math.Round(float64(value) * h.Multiplier))
	if count < 0 {
		count = 0
	}
	if count > abyssDropMaxFragmentAmount {
		count = abyssDropMaxFragmentAmount
	}
	return count
}

// ── 史诗件数池（「每把 1–4 件、史诗总概率 40%」）────────────────────────────

// epicPoolActive 报告本次结算是否走「史诗件数池」（每房间先判总概率再抽件数）。
func (h abyssDropHot) epicPoolActive() bool {
	return h.active() && h.EpicPoolEnabled
}

// epicCountWeightSum 返回 1..4 档权重之和（0 档只参与页面显示，不参与抽取）。
func (h abyssDropHot) epicCountWeightSum() int {
	return epicCountWeightSumOf(h.EpicCountWeights)
}

// epicCountWeightSumOf 是件数权重表求和（全局与按副本共用）。
func epicCountWeightSumOf(weights map[int]int) int {
	sum := 0
	for count := 1; count <= abyssEpicCountMax; count++ {
		if weight := weights[count]; weight > 0 {
			sum += weight
		}
	}
	return sum
}

// epicCountWeightsText 是事件/诊断里的权重文本（只有 1..4 档，与后台输入逐字对照）。
func (h abyssDropHot) epicCountWeightsText() string {
	parts := make([]string, 0, abyssEpicCountMax)
	for count := 1; count <= abyssEpicCountMax; count++ {
		parts = append(parts, fmt.Sprintf("%d:%d", count, h.EpicCountWeights[count]))
	}
	return strings.Join(parts, ",")
}

// epicPoolExpectedItems 返回按配置算的「每房间期望史诗件数」
// = 总概率 × E[件数|出史诗]（诊断/GM 页面展示用）。
func (h abyssDropHot) epicPoolExpectedItems() float64 {
	sum := h.epicCountWeightSum()
	if sum <= 0 {
		return 0
	}
	mean := 0.0
	for count := 1; count <= abyssEpicCountMax; count++ {
		mean += float64(count) * float64(h.EpicCountWeights[count]) / float64(sum)
	}
	return float64(h.EpicTotalChancePpm) / float64(abyssEpicTotalChanceBound) * mean
}

// rollEpicPool 掷一次「史诗件数池」：先判总概率，命中后再按 1..4 档权重抽件数。
//
// 随机数消费：未命中 1 个；命中 2 个（总概率 + 件数）。全部走**本房间同一条掉落 LCG**，
// 与既有投骰共用随机流（可复现、可对账）。
// 返回值 count=0 表示本次房间不出史诗（hit=false）。
func (h abyssDropHot) rollEpicPool(rng *currentDungeonDropLCG) (hit bool, count int) {
	if !h.epicPoolActive() || rng == nil {
		return false, 0
	}
	if h.EpicTotalChancePpm <= 0 {
		return false, 0
	}
	roll := rng.Next(abyssEpicTotalChanceBound)
	if roll >= h.EpicTotalChancePpm {
		return false, 0
	}
	sum := h.epicCountWeightSum()
	if sum <= 0 {
		return true, 1
	}
	pick := rng.Next(sum)
	cumulative := 0
	for n := 1; n <= abyssEpicCountMax; n++ {
		weight := h.EpicCountWeights[n]
		if weight <= 0 {
			continue
		}
		cumulative += weight
		if pick < cumulative {
			return true, n
		}
	}
	return true, 1
}

// suppressRollEpic 在件数池开启时，把 8 投里抽到的 rarity 4 改成 rarity 5：
// 史诗不再由逐投稀有度窗口产出，而由「每房间件数池」统一产出，避免双计。
func (h abyssDropHot) suppressRollEpic(rarity int64) int64 {
	if !h.epicPoolActive() {
		return rarity
	}
	if rarity == 4 {
		return 5
	}
	return rarity
}

// eventFields 返回打进每次深渊结算事件的读数（让线上可核对）。
func (h abyssDropHot) eventFields() []any {
	fields := []any{
		"abyss_drop_switch", h.switchText(),
		"abyss_drop_source", h.sourceText(),
		"abyss_drop_multiplier", h.Multiplier,
		"abyss_drop_epic_multiplier", h.EpicMultiplier,
		"abyss_drop_chance_multiplier", h.ChanceMultiplier,
		"abyss_drop_epic_only", h.EpicOnly,
		// 按副本覆盖：per_dungeon=hit 表示本次结算用的是 perDungeon 里的件数池。
		"abyss_drop_dungeon_id", h.DungeonID,
		"abyss_drop_per_dungeon", h.PerDungeonHit,
	}
	if h.epicPoolActive() {
		fields = append(fields,
			"abyss_drop_epic_pool", "enabled",
			"abyss_drop_epic_total_chance_ppm", h.EpicTotalChancePpm,
			"abyss_drop_epic_count_weights", h.epicCountWeightsText(),
			"abyss_drop_epic_expected_items", h.epicPoolExpectedItems(),
		)
	}
	return append(fields,
		"abyss_drop_updated_at", h.UpdatedAt,
		"abyss_drop_updated_by", h.UpdatedBy,
	)
}

// logAbyssDropInvalid 在字段非法时记一条可判读事件（绝不静默回退）。
func (h abyssDropHot) logMissingInvalid(log func(event string, fields ...any)) {
	if len(h.Invalid) == 0 {
		return
	}
	log("game-dungeon-abyss-drop-config-invalid",
		"source", h.sourceText(),
		"invalid", strings.Join(h.Invalid, ","),
		"multiplier", h.Multiplier,
		"epic_multiplier", h.EpicMultiplier,
		"chance_multiplier", h.ChanceMultiplier,
		"switch", h.switchText())
}

// abyssDropFileProbe 是给 GM 诊断用的原始文件形状（不参与掉落）。
type abyssDropFileProbe struct {
	Path        string            `json:"path"`
	Found       bool              `json:"found"`
	Config      gmAbyssDropConfig `json:"config"`
	InvalidKeys []string          `json:"invalidKeys,omitempty"`
	Mtime       string            `json:"mtime,omitempty"`
	RawError    string            `json:"rawError,omitempty"`
}

// readAbyssDropFileProbe 只读文件本身（GM 诊断用），不参与掉落。
func readAbyssDropFileProbe() abyssDropFileProbe {
	probe := abyssDropFileProbe{}
	data, path, err := gmReadFirstAvailable(gmGmConfigPath(), "configs/gm-config.json")
	if err != nil {
		probe.RawError = err.Error()
		return probe
	}
	probe.Path = path
	probe.Found = true
	if info, statErr := os.Stat(path); statErr == nil {
		probe.Mtime = info.ModTime().Format("2006-01-02 15:04:05")
	}
	var root struct {
		AbyssDrop *gmAbyssDropConfig `json:"abyssDrop"`
	}
	if err := json.Unmarshal(data, &root); err != nil {
		probe.RawError = err.Error()
		return probe
	}
	if root.AbyssDrop != nil {
		probe.Config = *root.AbyssDrop
	}
	return probe
}
