package catalog

import (
	"encoding/json"
	"fmt"
	"os"
	"time"
)

// 晶体层级：配置与业务代码统一引用层级键，不散落模板号。
// t1..t4 是**晶体层级**（与晶块颜色无关）；旧版 crystal.items 的
// black/white/red/blue 是晶块颜色键，仅作为一版别名保留。
const (
	CrystalTier1 = "t1"
	CrystalTier2 = "t2"
	CrystalTier3 = "t3"
	CrystalTier4 = "t4"

	// Deprecated: 晶块颜色别名，下一版删除；加载时校验与 tiers 一一对应。
	CrystalBlack = "black"
	CrystalWhite = "white"
	CrystalRed   = "red"
	CrystalBlue  = "blue"
)

// crystalTiers 是配置中必须声明的层级键。
var crystalTiers = []string{CrystalTier1, CrystalTier2, CrystalTier3, CrystalTier4}

// crystalItemTiers 是旧颜色键 → 层级键的别名对照，加载时校验模板号一致。
var crystalItemTiers = map[string]string{
	CrystalBlack: CrystalTier1,
	CrystalWhite: CrystalTier2,
	CrystalRed:   CrystalTier3,
	CrystalBlue:  CrystalTier4,
}

// decompRarityCount 是固定返还表覆盖的稀有度档数（0..8）。
const decompRarityCount = 9

const (
	CrystalFormStackable = "stackable"
	CrystalFormCurrency  = "currency"

	ShopPeriodWeekly    = "weekly"
	ShopPeriodMonthly   = "monthly"
	ShopPeriodPermanent = "permanent"
)

// CrystalDrop 是晶体掉落的三段参数，命名空间与装备掉落（drops_65）严格分开：
// 每局 T3 = D_BASE_PER_RUN × D_DIFF[难度] × D_TIER[tier]。
type CrystalDrop struct {
	BasePerRun uint32             `json:"base_per_run"`
	Diff       map[string]float64 `json:"diff"`
	Tier       map[string]float64 `json:"tier"`
}

// ShopLimit 描述一条账号维度的商店限购（唯一权威在 account_shop_limits）。
type ShopLimit struct {
	ShopID   uint32 `json:"shop_id"`
	Template uint32 `json:"template"`
	Period   string `json:"period"`
	Count    uint32 `json:"count"`
}

// ActivityEconomy 是 configs/activity-economy.json 的运行时形态。
type ActivityEconomy struct {
	Version int `json:"version"`

	Crystal struct {
		Form string `json:"form"`
		// Tiers 是晶体层级 t1..t4 的模板号，唯一权威。
		Tiers map[string]uint32 `json:"tiers"`
		// Items 是旧版晶块颜色别名，加载时校验与 Tiers 一致，下一版删除。
		Items                 map[string]uint32 `json:"items"`
		Excluded              []uint32          `json:"excluded"`
		StackCap              uint32            `json:"stack_cap"`
		HighWater             float64           `json:"high_water"`
		PromptThrottleSeconds int               `json:"prompt_throttle_seconds"`
		Drop                  CrystalDrop       `json:"drop"`
	} `json:"crystal"`

	Prices            map[string]uint32 `json:"prices"`
	RequiredPriceKeys []string          `json:"required_price_keys"`
	// ReservedPriceKeys 是无在售行、但配置里仍保留并给值的预留价格键
	// （P_A06 未上架 / P_A09 P4 再启 / P_ORANGE_SPEC 无对应商品）。
	ReservedPriceKeys []string `json:"reserved_price_keys"`

	Decomp struct {
		// ByRarity 是稀有度 0..8 的固定返还数量，长度必须为 9、每项非负。
		// 不与晶块颜色键混用：层级模板号一律取 crystal.tiers。
		ByRarity []int64 `json:"by_rarity"`
	} `json:"decomp"`

	ShopGrantTracked []uint32    `json:"shop_grant_tracked"`
	Limits           []ShopLimit `json:"limits"`
}

var crystalDropDiffs = []string{"普通", "冒险", "勇士", "噩梦", "地狱"}
var crystalDropTiers = []string{"white", "red", "blue"}

// LoadActivityEconomy 读取并严格校验活动经济配置；任何必需键缺失或非法都会返回错误，
// 由调用方按启动失败处理，禁止 0/1 兜底。
func LoadActivityEconomy(path string) (*ActivityEconomy, error) {
	raw, err := os.ReadFile(path)
	if err != nil {
		return nil, fmt.Errorf("read activity economy config: %w", err)
	}
	var ec ActivityEconomy
	if err := json.Unmarshal(raw, &ec); err != nil {
		return nil, fmt.Errorf("decode activity economy config %s: %w", path, err)
	}
	if err := ec.validate(); err != nil {
		return nil, fmt.Errorf("activity economy config %s: %w", path, err)
	}
	return &ec, nil
}

func (e *ActivityEconomy) validate() error {
	if e.Version != 1 {
		return fmt.Errorf("version must be 1, got %d", e.Version)
	}
	switch e.Crystal.Form {
	case CrystalFormStackable, CrystalFormCurrency:
	default:
		return fmt.Errorf("crystal.form must be %q or %q, got %q", CrystalFormStackable, CrystalFormCurrency, e.Crystal.Form)
	}

	seenTier := make(map[uint32]string, len(crystalTiers))
	for _, key := range crystalTiers {
		tpl, ok := e.Crystal.Tiers[key]
		if !ok {
			return fmt.Errorf("crystal.tiers.%s is required", key)
		}
		if tpl == 0 {
			return fmt.Errorf("crystal.tiers.%s must be > 0", key)
		}
		if prev, dup := seenTier[tpl]; dup {
			return fmt.Errorf("crystal.tiers.%s duplicates %s template %d", key, prev, tpl)
		}
		seenTier[tpl] = key
	}
	if len(e.Crystal.Tiers) != len(crystalTiers) {
		return fmt.Errorf("crystal.tiers must declare exactly %d tiers, got %d", len(crystalTiers), len(e.Crystal.Tiers))
	}
	for alias, tier := range crystalItemTiers {
		tpl, ok := e.Crystal.Items[alias]
		if !ok {
			return fmt.Errorf("crystal.items.%s is required (alias of crystal.tiers.%s)", alias, tier)
		}
		if want := e.Crystal.Tiers[tier]; tpl != want {
			return fmt.Errorf("crystal.items.%s = %d but crystal.tiers.%s = %d; aliases must match tiers", alias, tpl, tier, want)
		}
	}
	if len(e.Crystal.Items) != len(crystalItemTiers) {
		return fmt.Errorf("crystal.items must declare exactly %d aliases, got %d", len(crystalItemTiers), len(e.Crystal.Items))
	}
	excluded := make(map[uint32]bool, len(e.Crystal.Excluded))
	for _, tpl := range e.Crystal.Excluded {
		if tpl == 0 {
			return fmt.Errorf("crystal.excluded must not contain 0")
		}
		if _, bad := seenTier[tpl]; bad {
			return fmt.Errorf("crystal.excluded template %d is also a crystal tier", tpl)
		}
		excluded[tpl] = true
	}
	if !excluded[3037] {
		return fmt.Errorf("crystal.excluded must contain 3037 (colorless crystal stays reserved)")
	}
	if e.Crystal.StackCap == 0 {
		return fmt.Errorf("crystal.stack_cap must be > 0")
	}
	if e.Crystal.HighWater <= 0 || e.Crystal.HighWater > 1 {
		return fmt.Errorf("crystal.high_water must be in (0,1], got %v", e.Crystal.HighWater)
	}
	if e.Crystal.PromptThrottleSeconds < 1 {
		return fmt.Errorf("crystal.prompt_throttle_seconds must be >= 1, got %d", e.Crystal.PromptThrottleSeconds)
	}
	if e.Crystal.Drop.BasePerRun == 0 {
		return fmt.Errorf("crystal.drop.base_per_run must be > 0")
	}
	for _, diff := range crystalDropDiffs {
		mul, ok := e.Crystal.Drop.Diff[diff]
		if !ok {
			return fmt.Errorf("crystal.drop.diff.%s is required", diff)
		}
		if mul <= 0 {
			return fmt.Errorf("crystal.drop.diff.%s must be > 0, got %v", diff, mul)
		}
	}
	if len(e.Crystal.Drop.Diff) != len(crystalDropDiffs) {
		return fmt.Errorf("crystal.drop.diff must declare exactly %d difficulties, got %d", len(crystalDropDiffs), len(e.Crystal.Drop.Diff))
	}
	for _, tier := range crystalDropTiers {
		ratio, ok := e.Crystal.Drop.Tier[tier]
		if !ok {
			return fmt.Errorf("crystal.drop.tier.%s is required", tier)
		}
		if ratio <= 0 || ratio > 1 {
			return fmt.Errorf("crystal.drop.tier.%s must be in (0,1], got %v", tier, ratio)
		}
	}
	if len(e.Crystal.Drop.Tier) != len(crystalDropTiers) {
		return fmt.Errorf("crystal.drop.tier must declare exactly %d tiers, got %d", len(crystalDropTiers), len(e.Crystal.Drop.Tier))
	}

	if len(e.Prices) == 0 {
		return fmt.Errorf("prices must not be empty")
	}
	for key, price := range e.Prices {
		if price == 0 || price > 1000000000 {
			return fmt.Errorf("prices.%s must be in [1,1000000000], got %d", key, price)
		}
	}
	if len(e.RequiredPriceKeys) == 0 {
		return fmt.Errorf("required_price_keys must not be empty")
	}
	required := make(map[string]bool, len(e.RequiredPriceKeys))
	for _, key := range e.RequiredPriceKeys {
		if required[key] {
			return fmt.Errorf("required_price_keys duplicates %s", key)
		}
		required[key] = true
		if _, ok := e.Prices[key]; !ok {
			return fmt.Errorf("prices.%s is required by required_price_keys", key)
		}
	}
	// required_price_keys 与 prices 的键集合必须完全一致：多一个或少一个都启动失败。
	if len(e.Prices) != len(required) {
		return fmt.Errorf("prices has %d keys but required_price_keys has %d", len(e.Prices), len(required))
	}
	for key := range e.Prices {
		if !required[key] {
			return fmt.Errorf("prices.%s is not listed in required_price_keys", key)
		}
	}
	for _, key := range e.ReservedPriceKeys {
		if _, ok := e.Prices[key]; !ok {
			return fmt.Errorf("reserved_price_keys refers to undefined price %s", key)
		}
	}

	if len(e.Decomp.ByRarity) != decompRarityCount {
		return fmt.Errorf("decomp.by_rarity must have exactly %d entries (rarity 0..%d), got %d",
			decompRarityCount, decompRarityCount-1, len(e.Decomp.ByRarity))
	}
	for rarity, v := range e.Decomp.ByRarity {
		if v < 0 {
			return fmt.Errorf("decomp.by_rarity[%d] must be non-negative, got %d", rarity, v)
		}
	}

	if len(e.ShopGrantTracked) == 0 {
		return fmt.Errorf("shop_grant_tracked must not be empty")
	}
	seenTracked := make(map[uint32]bool, len(e.ShopGrantTracked))
	for _, tpl := range e.ShopGrantTracked {
		if tpl == 0 {
			return fmt.Errorf("shop_grant_tracked must not contain 0")
		}
		if seenTracked[tpl] {
			return fmt.Errorf("shop_grant_tracked duplicates template %d", tpl)
		}
		seenTracked[tpl] = true
	}

	seenLimit := make(map[[2]uint32]bool, len(e.Limits))
	for i, lim := range e.Limits {
		if lim.ShopID == 0 || lim.Template == 0 {
			return fmt.Errorf("limits[%d]: shop_id and template must be > 0", i)
		}
		switch lim.Period {
		case ShopPeriodWeekly, ShopPeriodMonthly, ShopPeriodPermanent:
		default:
			return fmt.Errorf("limits[%d]: period must be %q, %q or %q, got %q", i,
				ShopPeriodWeekly, ShopPeriodMonthly, ShopPeriodPermanent, lim.Period)
		}
		if lim.Count == 0 {
			return fmt.Errorf("limits[%d]: count must be > 0", i)
		}
		pair := [2]uint32{lim.ShopID, lim.Template}
		if seenLimit[pair] {
			return fmt.Errorf("limits[%d]: duplicate shop_id %d template %d", i, lim.ShopID, lim.Template)
		}
		seenLimit[pair] = true
	}
	return nil
}

// CrystalItem 返回旧版晶块颜色别名对应的模板号。
// Deprecated: 新代码用 CrystalTier；本方法仅为颜色名调用点保留一版。
func (e *ActivityEconomy) CrystalItem(key string) (uint32, bool) {
	tpl, ok := e.Crystal.Items[key]
	return tpl, ok
}

// CrystalTier 返回晶体层级键（t1..t4）对应的模板号。
func (e *ActivityEconomy) CrystalTier(tier string) (uint32, bool) {
	tpl, ok := e.Crystal.Tiers[tier]
	return tpl, ok
}

// CrystalCap 返回单格上限（原生 1000，不可配置上调）。
func (e *ActivityEconomy) CrystalCap() uint32 {
	return e.Crystal.StackCap
}

// HighWater 返回高价值商品预检水位，按 stack_cap 比例换算。
func (e *ActivityEconomy) HighWater() uint32 {
	return uint32(float64(e.Crystal.StackCap)*e.Crystal.HighWater + 0.5)
}

// PromptThrottle 返回同一条晶体提示的最小间隔。
func (e *ActivityEconomy) PromptThrottle() time.Duration {
	return time.Duration(e.Crystal.PromptThrottleSeconds) * time.Second
}

// Price 返回价格参数键对应值；未配置返回 false，调用方不得兜底。
func (e *ActivityEconomy) Price(key string) (uint32, bool) {
	v, ok := e.Prices[key]
	return v, ok
}

// DecompByRarity 返回稀有度 0..8 的固定分解返还晶体数；越界或未配置返回 false。
func (e *ActivityEconomy) DecompByRarity(rarity int) (uint32, bool) {
	if rarity < 0 || rarity >= len(e.Decomp.ByRarity) {
		return 0, false
	}
	return uint32(e.Decomp.ByRarity[rarity]), true
}

// TrackedGrant 判断某模板是否属于商店发放、分解返还按 0 计。
func (e *ActivityEconomy) TrackedGrant(template uint32) bool {
	for _, tpl := range e.ShopGrantTracked {
		if tpl == template {
			return true
		}
	}
	return false
}

// Limit 返回某商店某模板的限购周期与件数上限。
func (e *ActivityEconomy) Limit(shopID, template uint32) (string, uint32, bool) {
	for _, lim := range e.Limits {
		if lim.ShopID == shopID && lim.Template == template {
			return lim.Period, lim.Count, true
		}
	}
	return "", 0, false
}

// DiffMultiplier 返回晶体掉落的难度系数。
func (e *ActivityEconomy) DiffMultiplier(diff string) (float64, bool) {
	v, ok := e.Crystal.Drop.Diff[diff]
	return v, ok
}

// TierRatio 返回晶体掉落的 tier 占比。
func (e *ActivityEconomy) TierRatio(tier string) (float64, bool) {
	v, ok := e.Crystal.Drop.Tier[tier]
	return v, ok
}
