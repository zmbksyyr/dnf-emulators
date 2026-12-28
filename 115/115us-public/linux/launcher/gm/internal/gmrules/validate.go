package gmrules

import (
	"fmt"
	"math"
	"strings"
)

// 数值范围取自 110 的规则校验（validateValues）。
const (
	percentMin = 100
	percentMax = math.MaxInt32

	// nativePercentCap / nativeRowsCap 是**客户端原生**上限：血量倍率 100 倍、血条 10 行。
	// 原生范围内不需要「扩展血量选项」这个能力位，超过才需要——这正是该能力位的含义
	// （见 Capabilities.ExtendedHP：「解除血量倍率 100 倍 / 血条 10 行的原生上限」）。
	// percent 的单位是百分之一倍，所以「100 倍」在这里写成 100*100。
	nativePercentCap = 100 * 100
	nativeRowsCap    = 10

	rowsMin = 1
	rowsMax = math.MaxInt32

	levelMin = 1
	levelMax = 200

	limitMin = 1
	limitMax = 9999
)

// Validate 校验一条规则的字段自身是否合法（不看服务端能力）。
// 调用前应先 Normalize，让缺省字段落到 110 的默认值上。
func (r *Rule) Validate() error {
	if strings.TrimSpace(r.Name) == "" {
		return fmt.Errorf("规则名称不能为空")
	}
	switch r.Mode {
	case ModeBelow110:
	case ModeLevels:
		if r.MinLevel < levelMin || r.MaxLevel > levelMax || r.MinLevel > r.MaxLevel {
			return fmt.Errorf("等级区间必须在 %d–%d 且上限不小于下限（当前 %d–%d）", levelMin, levelMax, r.MinLevel, r.MaxLevel)
		}
	case ModeSelected:
		if len(r.DungeonIDs) == 0 {
			return fmt.Errorf("「只对指定副本」至少要列出 1 个副本")
		}
	default:
		return fmt.Errorf("未知的生效范围 %q", r.Mode)
	}
	if r.Percent < percentMin {
		return fmt.Errorf("血量倍率至少为 1.00 倍（percent >= %d），当前 %d", percentMin, r.Percent)
	}
	if r.MaxRows < rowsMin {
		return fmt.Errorf("血条层数上限至少为 %d", rowsMin)
	}
	for _, bar := range []struct {
		name  string
		value byte
	}{{"领主血条", r.BossHPBar}, {"小怪血条", r.SmallHPBar}} {
		if bar.value > BarOff {
			return fmt.Errorf("%s开关只能是 0（跟随源）/1（开启）/2（关闭），当前 %d", bar.name, bar.value)
		}
	}
	for _, mode := range []struct {
		name  string
		value string
	}{{"血量", r.HPMode}, {"血条层数", r.RowsMode}} {
		if mode.value != ValuePVF && mode.value != ValueCustom {
			return fmt.Errorf("%s模式只能是 pvf 或 custom，当前 %q", mode.name, mode.value)
		}
	}
	for _, limit := range []struct {
		name  string
		mode  string
		value uint32
	}{{"复活", r.ReviveMode, r.ReviveLimit}, {"药水", r.PotionMode, r.PotionLimit}} {
		switch limit.mode {
		case ValuePVF:
		case ValueDisabled:
		case ValueCustom:
			if limit.value < limitMin || limit.value > limitMax {
				return fmt.Errorf("%s次数必须在 %d–%d，当前 %d", limit.name, limitMin, limitMax, limit.value)
			}
		default:
			return fmt.Errorf("%s模式只能是 pvf / disabled / custom，当前 %q", limit.name, limit.mode)
		}
	}
	for _, f := range factorFields(r) {
		switch *f.mode {
		case ValuePVF:
		case ValueCustom:
			if *f.percent < f.floor {
				return fmt.Errorf("%s 在 custom 模式下至少为 %d，当前 %d", f.name, f.floor, *f.percent)
			}
		default:
			return fmt.Errorf("%s模式只能是 pvf 或 custom，当前 %q", f.name, *f.mode)
		}
	}
	if err := checkDuplicates(r.DungeonIDs); err != nil {
		return fmt.Errorf("指定副本列表：%w", err)
	}
	if err := checkDuplicates(r.ExcludedIDs); err != nil {
		return fmt.Errorf("例外副本列表：%w", err)
	}
	return nil
}

// unsupported 列出该规则里「用到了、但当前服务端/客户端补丁不支持」的项。
//
// 用于两种场合：
//   - 严格模式（导入别人的规则文件）→ 直接报错拒绝；
//   - 宽松模式（自己保存）→ 只作为警告返回，规则照样能存下来，
//     因为「先把规则写好、补丁到位后再生效」是正常用法，不能因为补丁没装就不让存。
func (r *Rule) unsupported(caps Capabilities) []string {
	var out []string
	// 血量倍率与血条层数：原生上限之内客户端自己就能做，超过上限才需要扩展血量选项。
	if r.HPMode == ValueCustom && !caps.ExtendedHP && !caps.UnlimitedHP && r.Percent > nativePercentCap {
		out = append(out, fmt.Sprintf("血量倍率超过客户端原生上限 %d 倍（需要扩展血量选项）", nativePercentCap/100))
	}
	if r.RowsMode == ValueCustom && !caps.ExtendedHP && r.MaxRows > nativeRowsCap {
		out = append(out, fmt.Sprintf("血条层数超过客户端原生上限 %d 行（需要扩展血量选项）", nativeRowsCap))
	}
	if !caps.BossHPBar && (r.BossHPBar != BarSource || r.SmallHPBar != BarSource) {
		out = append(out, "血条开关（bossHpBar/smallHpBar）")
	}
	if !caps.UsageLimits && (r.ReviveMode != ValuePVF || r.PotionMode != ValuePVF) {
		out = append(out, "使用次数限制（复活/药水）")
	}
	for _, f := range factorFields(r) {
		if *f.mode != ValueCustom || *f.percent == NeutralPercent {
			continue // 1.00 倍等价于「跟随 PVF」，不算使用不支持的能力
		}
		var missing bool
		switch f.capKey {
		case CapMovement:
			missing = !caps.Movement && !caps.CombatMultipliers
		case CapRecovery:
			missing = !caps.Recovery && !caps.Hitstun
		case CapCombat:
			missing = !caps.CombatMultipliers
		case CapMonsterAI:
			missing = !caps.MonsterAI
		case CapMonsterAIExtra:
			missing = !caps.MonsterAIExtra
		case CapBossAI:
			missing = !caps.BossAI
		case CapHitstun:
			missing = !caps.Hitstun
		}
		if missing {
			out = append(out, f.name)
		}
	}
	return out
}

// ValidateAgainst 在 Validate 之上，用「服务端 + 客户端补丁实际支持的能力」
// 再挡一层：不支持的能力位对应的字段只要被真正用上就必须报错。
// 只用于**导入**外来规则文件，避免把一整份永远不会生效的规则混进现有列表。
func (r *Rule) ValidateAgainst(caps Capabilities) error {
	if err := r.Validate(); err != nil {
		return err
	}
	if used := r.unsupported(caps); len(used) > 0 {
		return fmt.Errorf("当前服务端/补丁不支持：%s", strings.Join(used, "、"))
	}
	return nil
}

// CapabilityWarnings 汇总整份规则集里「暂时不会生效」的项，供界面提示。
// 它不阻止保存：返回空表示当前能力位下全部规则都能生效。
func (s *Set) CapabilityWarnings(caps Capabilities) []string {
	var out []string
	const limit = 20
	for i := range s.Rules {
		rule := &s.Rules[i]
		if !rule.Enabled {
			continue
		}
		used := rule.unsupported(caps)
		if len(used) == 0 {
			continue
		}
		if len(out) >= limit {
			out = append(out, fmt.Sprintf("……还有更多规则使用了当前不支持的能力，共 %d 条规则受影响", len(s.Rules)))
			break
		}
		out = append(out, fmt.Sprintf("规则「%s」用到了当前不支持的能力：%s", rule.Name, strings.Join(used, "、")))
	}
	return out
}

// ValidateRules 只校验结构与字段自身，不看服务端能力（保存路径用这个）。
func (s *Set) ValidateRules() error {
	if s.SchemaVersion != SchemaVersion {
		return fmt.Errorf("规则文件版本 %d 不受支持（当前 %d）", s.SchemaVersion, SchemaVersion)
	}
	if len(s.Rules) > MaxRules {
		return fmt.Errorf("规则条数 %d 超过上限 %d", len(s.Rules), MaxRules)
	}
	seen := map[string]bool{}
	for i := range s.Rules {
		rule := &s.Rules[i]
		if rule.ID != "" {
			if seen[rule.ID] {
				return fmt.Errorf("第 %d 条规则 id 重复：%s", i+1, rule.ID)
			}
			seen[rule.ID] = true
		}
		if err := rule.Validate(); err != nil {
			return fmt.Errorf("第 %d 条规则（%s）：%w", i+1, rule.Name, err)
		}
	}
	return nil
}

// Validate 校验整份规则集，并额外用能力位做严格校验（导入路径用这个）。
func (s *Set) Validate(caps Capabilities) error {
	if err := s.ValidateRules(); err != nil {
		return err
	}
	for i := range s.Rules {
		if err := (&s.Rules[i]).ValidateAgainst(caps); err != nil {
			return fmt.Errorf("第 %d 条规则（%s）：%w", i+1, s.Rules[i].Name, err)
		}
	}
	return nil
}

// checkDuplicates 检查 id 列表里有没有重复项（110 的副本列表不允许重复）。
func checkDuplicates(ids []uint32) error {
	seen := map[uint32]bool{}
	for _, id := range ids {
		if id == 0 {
			return fmt.Errorf("包含无效副本 id 0")
		}
		if seen[id] {
			return fmt.Errorf("副本 %d 重复", id)
		}
		seen[id] = true
	}
	return nil
}
