package catalog

import "dnflocal/internal/pvf"

// DefaultStackLimit is the old 1.1.0 runtime fallback for a stackable item
// whose PVF script omits [stack limit] or gives 0.
//
// Old server evidence (work/a01-r1-ida/server.i64):
//   - sub_14143BEA0 parses [stack limit] (string id 1114778). Missing section,
//     zero element count, or value 0 all produce hasLimit=0 (byte32) and
//     limit=0 (dword36), so missing and explicit zero are identical downstream.
//   - sub_140871C90 uses *(uint32 *)(*(uint64 *)(a1 + 88) + 1340) when
//     hasLimit==0. The getter sub_140ABE650 at 0x140ABE650 reads +0x53C,
//     and the JSON metadata builder at 0x141820E6C binds that property to
//     name id 0xB142 = 45378, mapped as ShopDefaultStackLimit in
//     03-元数据/配置读取映射.txt.
//   - The config constructor sub_140ABF700 at 0x140AC0149 stores qword
//     0x000F42403B9AC9FB at +0x538; its high dword at +0x53C is 0x000F4240
//     (1,000,000). Shipped Server/config/server.json has no override for
//     shopDefaultStackLimit, so the effective default is 1,000,000 items per
//     stack. A positive per-item [stack limit] overrides this global default.
const DefaultStackLimit uint32 = 1_000_000

// EffectiveStackLimit resolves a zero/missing source stack limit to the old
// 1.1.0 runtime default. Positive limits are kept unchanged.
func EffectiveStackLimit(source uint32) uint32 {
	if source == 0 {
		return DefaultStackLimit
	}
	return source
}

// resolveSourceStackLimit validates the token list of a [stack limit] section.
// Empty (missing or zero-element section) and explicit 0 both resolve to the
// old runtime default; a positive integer is preserved; malformed/negative
// values are rejected.
func resolveSourceStackLimit(tokens []pvf.Token) (uint32, bool) {
	if len(tokens) == 0 {
		return DefaultStackLimit, true
	}
	if len(tokens) != 1 || tokens[0].Type != 0 || tokens[0].Value < 0 {
		return 0, false
	}
	if tokens[0].Value == 0 {
		return DefaultStackLimit, true
	}
	return uint32(tokens[0].Value), true
}
