package dnfbridge

// 玩家内辅固定开放。环境变量仅控制单次处理件数，不改变玩家权限。

import (
	"strconv"
	"strings"
	"sync"
)

const (
	// assistPickMaxEnv 是 //pick --max 的默认值（不给 --max 时用它）。
	assistPickMaxEnv = "DNFBRIDGE_ASSIST_PICK_MAX"
	// assistUtilityMaxEnv 是出售/分解单次件数上限。
	assistUtilityMaxEnv = "DNFBRIDGE_ASSIST_UTILITY_MAX"

	// assistPickDefaultMax 默认单次拾取件数。
	assistPickDefaultMax = 32
	// assistPickHardMax 是 --max 的硬上限（规格 §2 写明 64；注意既有常量
	// gmDisjointMaxItems 现值为 72，本档按规格取 64，见交付说明的"与规格差异"）。
	assistPickHardMax = 64
	// assistUtilityDefaultMax 默认单次出售/分解件数上限。
	assistUtilityDefaultMax = 100
	// assistUtilityHardMax 是出售/分解上限的硬顶（规格 §3「单次上限 100 件」）。
	assistUtilityHardMax = 100
)

// assistUtilityFlags 是两个件数上限 归一化后的运行时视图（进程内只读快照）。
type assistUtilityFlags struct {
	// PickMax 是 --pick 的默认件数上限（已 clamp 到 [1, assistPickHardMax]）。
	PickMax int
	// UtilityMax 是出售/分解的单次件数上限（已 clamp 到 [1, assistUtilityHardMax]）。
	UtilityMax int
}

// assistUtilityFlagsOnce 保证两个件数上限 只读一次（进程启动后的首次使用）。
// 单测用 resetAssistUtilityFlagsForTest 重新加载。
var assistUtilityFlagsOnce = sync.OnceValue(assistLoadUtilityFlags)

// assistFlags 返回进程级件数上限（只读，可并发调用）。
func assistFlags() assistUtilityFlags {
	return assistUtilityFlagsOnce()
}

// resetAssistUtilityFlagsForTest 让下一次 assistFlags 重新读 env。
// 只供单测使用：生产代码里两个件数上限 是"进程启动读一次"的语义。
func resetAssistUtilityFlagsForTest() {
	assistUtilityFlagsOnce = sync.OnceValue(assistLoadUtilityFlags)
}

// assistLoadUtilityFlags 只读取并归一化单次件数上限。
func assistLoadUtilityFlags() assistUtilityFlags {
	return assistUtilityFlags{
		PickMax:    assistEnvInt(assistPickMaxEnv, assistPickDefaultMax, 1, assistPickHardMax),
		UtilityMax: assistEnvInt(assistUtilityMaxEnv, assistUtilityDefaultMax, 1, assistUtilityHardMax),
	}
}

// assistEnvInt 读一个整数型 env：缺省/非法用 fallback，越界 clamp 到 [min, max]
// （这样即使后台把 PICK_MAX 写成 1000，也不会突破硬上限）。
func assistEnvInt(key string, fallback, min, max int) int {
	raw := strings.TrimSpace(envString(key, ""))
	if raw == "" {
		return fallback
	}
	value, err := strconv.Atoi(raw)
	if err != nil {
		return fallback
	}
	if value < min {
		return min
	}
	if value > max {
		return max
	}
	return value
}
