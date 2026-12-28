package affix

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"sync"
)

// ValueMode 控制词缀 value 字段的写入口径（DFO_AFFIX_VALUE_MODE）。
//
//	off   默认；不写 value，数值重铸不可用（181B 不承载词缀数值）
//	zero  诊断用；value 写 0
//	level 从「稀有度→等级区间」表取值；表缺失时启动失败，不静默降级
//	raw   诊断用；把词缀 key 原样写入 value，便于在游戏内核对抽到的 key
type ValueMode uint8

const (
	// ValueOff 不写 value（默认）；仅保留 id 写入。
	ValueOff ValueMode = iota
	// ValueZero 写 0（诊断用）。
	ValueZero
	// ValueLevel 按稀有度查等级区间表。
	ValueLevel
	// ValueRaw 诊断：value = key。
	ValueRaw
)

// ErrValueRerollUnavailable 表示数值重铸已停用：181B 不承载词缀数值。
var ErrValueRerollUnavailable = errors.New("affix: 数值重铸已停用（181B 不承载词缀数值）")

func (m ValueMode) String() string {
	switch m {
	case ValueOff:
		return "off"
	case ValueZero:
		return "zero"
	case ValueLevel:
		return "level"
	case ValueRaw:
		return "raw"
	default:
		return fmt.Sprintf("value_mode(%d)", uint8(m))
	}
}

// ParseValueMode 解析 DFO_AFFIX_VALUE_MODE；空串按默认 off 处理。
func ParseValueMode(raw string) (ValueMode, error) {
	switch raw {
	case "", "off":
		return ValueOff, nil
	case "zero":
		return ValueZero, nil
	case "level":
		return ValueLevel, nil
	case "raw":
		return ValueRaw, nil
	default:
		return ValueOff, fmt.Errorf("affix: DFO_AFFIX_VALUE_MODE must be off|zero|level|raw, got %q", raw)
	}
}

// ValueTier 是某个稀有度区间内的一档（闭区间）。权重以 1/10000 为单位，
// 同一稀有度的全部档位权重之和必须等于 10000。
type ValueTier struct {
	Min    uint32 `json:"min"`
	Max    uint32 `json:"max"`
	Weight uint32 `json:"weight"`
}

// ValueLevelRange 是某稀有度对应的 value 区间（闭区间）。
//
// Tiers 为空时退回旧的单档口径（value = Min），与 version:1 的表行为完全一致；
// 带 Tiers 时该稀有度按档位加权抽值。
type ValueLevelRange struct {
	Min   uint32      `json:"min"`
	Max   uint32      `json:"max"`
	Tiers []ValueTier `json:"tiers,omitempty"`
}

// ValueLevelTable 是 configs/affix_value_levels.json 的运行时形态：
//
//	{"version":1,"rarities":{"0":{"min":1,"max":10},"6":{"min":30,"max":40}}}
//	{"version":2,"rarities":{"6":{"min":30,"max":40,"tiers":[...]}}}
//
// 键是 rarity 的十进制字符串，值域是 u16（0..65535）。
type ValueLevelTable struct {
	Version  int                        `json:"version"`
	Rarities map[string]ValueLevelRange `json:"rarities"`
}

const (
	// valueTierTierCount 是带 tiers 的稀有度必须给出的档位数。
	valueTierTierCount = 4
	// valueTierWeightTotal 是同一稀有度全部档位的权重之和。
	valueTierWeightTotal = 10000
)

// LoadValueLevelTable 读取并校验等级区间表。level 模式读不到表时必须让启动失败，
// 不能退回 zero。
func LoadValueLevelTable(path string) (*ValueLevelTable, error) {
	raw, err := os.ReadFile(path)
	if err != nil {
		return nil, fmt.Errorf("affix: read value level table %s: %w", path, err)
	}
	var table ValueLevelTable
	if err := json.Unmarshal(raw, &table); err != nil {
		return nil, fmt.Errorf("affix: parse value level table %s: %w", path, err)
	}
	if len(table.Rarities) == 0 {
		return nil, fmt.Errorf("affix: value level table %s has no rarities", path)
	}
	for rarity, r := range table.Rarities {
		if r.Min == 0 || r.Min > r.Max || r.Max > 0xFFFF {
			return nil, fmt.Errorf("affix: value level table %s rarity %q has invalid range [%d,%d]", path, rarity, r.Min, r.Max)
		}
		if len(r.Tiers) == 0 {
			continue
		}
		if table.Version < 2 {
			return nil, fmt.Errorf("affix: value level table %s rarity %q has tiers but version is %d (need 2)", path, rarity, table.Version)
		}
		if err := validateValueTiers(fmt.Sprintf("affix: value level table %s rarity %q", path, rarity), r); err != nil {
			return nil, err
		}
	}
	return &table, nil
}

// validateValueTiers 校验一个稀有度的档位表：四档、连续无重叠、覆盖整个
// [Min,Max]、权重和为 10000。错误信息带上稀有度键与档位下标，便于直接定位配置。
func validateValueTiers(prefix string, r ValueLevelRange) error {
	if len(r.Tiers) != valueTierTierCount {
		return fmt.Errorf("%s has %d tiers, want %d", prefix, len(r.Tiers), valueTierTierCount)
	}
	total := uint32(0)
	for i, tier := range r.Tiers {
		if tier.Min == 0 || tier.Min > tier.Max || tier.Max > 0xFFFF {
			return fmt.Errorf("%s tier %d has invalid range [%d,%d]", prefix, i, tier.Min, tier.Max)
		}
		if tier.Weight == 0 {
			return fmt.Errorf("%s tier %d has zero weight", prefix, i)
		}
		if i == 0 && tier.Min != r.Min {
			return fmt.Errorf("%s tier 0 starts at %d, want %d", prefix, tier.Min, r.Min)
		}
		if i > 0 && tier.Min != r.Tiers[i-1].Max+1 {
			return fmt.Errorf("%s tier %d starts at %d, want %d (tier %d ends at %d)", prefix, i, tier.Min, r.Tiers[i-1].Max+1, i-1, r.Tiers[i-1].Max)
		}
		total += tier.Weight
	}
	if last := r.Tiers[len(r.Tiers)-1]; last.Max != r.Max {
		return fmt.Errorf("%s last tier ends at %d, want %d", prefix, last.Max, r.Max)
	}
	if total != valueTierWeightTotal {
		return fmt.Errorf("%s tier weights sum to %d, want %d", prefix, total, valueTierWeightTotal)
	}
	return nil
}

var valueState struct {
	mu    sync.RWMutex
	mode  ValueMode
	table *ValueLevelTable
}

// SetValueMode 安装 value 口径。level 模式必须同时给出已加载的表，否则报错。
func SetValueMode(mode ValueMode, table *ValueLevelTable) error {
	if mode == ValueLevel && table == nil {
		return fmt.Errorf("affix: value mode level requires a rarity→level table")
	}
	valueState.mu.Lock()
	valueState.mode = mode
	valueState.table = table
	valueState.mu.Unlock()
	return nil
}

// CurrentValueMode 返回当前 value 口径（诊断与测试用）。
func CurrentValueMode() ValueMode {
	valueState.mu.RLock()
	defer valueState.mu.RUnlock()
	return valueState.mode
}

// ResetValueMode 恢复默认 off（测试用）。
func ResetValueMode() {
	valueState.mu.Lock()
	valueState.mode = ValueOff
	valueState.table = nil
	valueState.mu.Unlock()
}

// AssignSlotValue 按当前 value 口径写入一个槽位的 Value。
// rarity 由调用方从物品目录带入；level 模式查不到该稀有度时返回错误，
// 由掉落侧整体降级为原生装备，不写半成品。
//
// level 模式下 rng 用于档位与档内取值的确定性抽取；zero/raw 不使用 rng，
// 传 nil 也不会退回全局 math/rand。rng 为 nil 时按种子 0 建一个独立实例。
func AssignSlotValue(slot *Slot, rarity uint8, rng *splitMix64) error {
	if slot == nil {
		return fmt.Errorf("affix: nil slot")
	}
	valueState.mu.RLock()
	mode, table := valueState.mode, valueState.table
	valueState.mu.RUnlock()
	switch mode {
	case ValueOff:
		// 断电态：不写 value，Slot.Value 保持调用方初值（掉落侧为 0）。
		return nil
	case ValueZero:
		slot.Value = 0
		return nil
	case ValueRaw:
		slot.Value = slot.Key
		return nil
	case ValueLevel:
		if table == nil {
			return fmt.Errorf("affix: value mode level is not initialized")
		}
		r, ok := table.Rarities[fmt.Sprintf("%d", rarity)]
		if !ok {
			return fmt.Errorf("affix: value level table has no range for rarity %d", rarity)
		}
		value, _, err := drawTierValue(r, rng, false)
		if err != nil {
			return err
		}
		slot.Value = value
		return nil
	default:
		return fmt.Errorf("affix: unknown value mode %d", uint8(mode))
	}
}

// AssignValues 对一组槽位批量应用当前 value 口径。seed 由调用方给出
// （掉落侧是 dropAffixSeed），同一 seed + 同一槽位序列结果可复现。
func AssignValues(slots []Slot, rarity uint8, seed uint64) error {
	rng := newSplitMix64(seed)
	for i := range slots {
		if err := AssignSlotValue(&slots[i], rarity, rng); err != nil {
			return err
		}
	}
	return nil
}

// drawTierValue 在一个稀有度的档位表里抽值。没有 tiers 时退回旧的单档口径
// （value = Min），与 version:1 的表行为一致；forceTop 用于保底，直接取末档。
func drawTierValue(r ValueLevelRange, rng *splitMix64, forceTop bool) (uint32, bool, error) {
	if len(r.Tiers) == 0 {
		return r.Min, false, nil
	}
	if rng == nil {
		rng = newSplitMix64(0)
	}
	index := len(r.Tiers) - 1
	top := true
	if !forceTop {
		total := uint32(0)
		for _, tier := range r.Tiers {
			total += tier.Weight
		}
		if total == 0 {
			return 0, false, fmt.Errorf("affix: value tiers for [%d,%d] have zero total weight", r.Min, r.Max)
		}
		roll := uint32(rng.next() % uint64(total))
		cum := uint32(0)
		for i, tier := range r.Tiers {
			cum += tier.Weight
			if roll < cum {
				index = i
				break
			}
		}
		top = index == len(r.Tiers)-1
	}
	tier := r.Tiers[index]
	span := tier.Max - tier.Min + 1
	return tier.Min + uint32(rng.next()%uint64(span)), top, nil
}
