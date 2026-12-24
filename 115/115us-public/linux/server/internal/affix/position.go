package affix

import "strings"

// PositionForEquipmentType 把装备脚本的 `[equipment type]` 文本映射到词缀池部位枚举
// （catalog.AffixPositions）。
//
// 只覆盖 12 个会产出 4 槽词缀的部位；时装、宠物、晶体、护石等其它类型明确返回 false，
// 调用方必须回退到原生逻辑，不能猜 id 段或等级段。
//
// 源文件里的写法带方括号（`[coat]`），部分派生目录只保留裸值（`coat`），两种都接受。
func PositionForEquipmentType(kind string) (string, bool) {
	kind = strings.TrimSpace(kind)
	kind = strings.TrimSuffix(strings.TrimPrefix(kind, "["), "]")
	switch kind {
	case "weapon":
		return "weapon", true
	case "coat":
		return "jacket", true
	case "pants":
		return "pants", true
	case "shoulder":
		return "shoulder", true
	case "waist":
		return "belt", true
	case "shoes":
		return "shoes", true
	case "wrist":
		return "wrist", true
	case "amulet":
		return "amulet", true
	case "ring":
		return "ring", true
	case "support":
		return "support", true
	case "magic stone":
		return "magicstone", true
	case "earring":
		return "earring", true
	}
	return "", false
}
