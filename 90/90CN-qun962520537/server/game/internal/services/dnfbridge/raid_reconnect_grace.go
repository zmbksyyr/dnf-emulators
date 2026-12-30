package dnfbridge

import (
	"os"
	"strconv"
	"strings"
)

// 攻坚队掉线保留席位的宽限时间（队长/队员同一口径）。
//
// 现场要求：掉线/断网后 5 分钟内重连可以回到原攻坚队（队长身份、等待状态、
// 入场材料与副本战斗状态都按原 aggregate 恢复），超过 5 分钟清理席位。
//
// 历史实现只读团本 PVF 的 `DISCONN MEMBER WAIT TIME` / `DISCONNECT WAIT TIME`。
// 本开关把默认口径固定为 300 秒并允许部署时覆盖/回滚：
//
//   - 未设置 / 非法值：默认 300 秒（5 分钟）；
//   - 正整数（1..86400）：覆盖所有团本的掉线宽限；
//   - `pvf` / `off` / `disable` / `legacy`：不使用覆盖，逐字节回到"只读 PVF"的
//     旧行为（用于不改二进制的紧急回滚）。
//
// 为什么默认值要盖过 PVF：正式服三个团本的 PVF 值可能被历史补丁改过；现场要求
// 是"队长/队员一致 5 分钟"，所以部署口径以 env 为唯一事实来源，PVF 仅在显式
// 回滚档生效。
const raidReconnectGraceSecondsEnv = "DNFBRIDGE_RAID_RECONNECT_GRACE_SECONDS"

// raidReconnectGraceDefaultSeconds 是未配置时的权威宽限（5 分钟）。
const raidReconnectGraceDefaultSeconds uint32 = 300

// raidReconnectGraceMaxSeconds 防止把席位永久钉死；一天上限足够任何运维需求。
const raidReconnectGraceMaxSeconds = 24 * 60 * 60

// currentRaidReconnectGraceOverride 返回 (秒数, 是否使用覆盖)。
// 第二个返回值 false 表示调用方必须回落 PVF 的 DISCONNECT 等待配置。
func currentRaidReconnectGraceOverride() (uint32, bool) {
	raw := strings.TrimSpace(os.Getenv(raidReconnectGraceSecondsEnv))
	if raw == "" {
		return raidReconnectGraceDefaultSeconds, true
	}
	switch strings.ToLower(raw) {
	case "pvf", "off", "disable", "disabled", "legacy", "none":
		return 0, false
	}
	value, err := strconv.Atoi(raw)
	if err != nil || value <= 0 || value > raidReconnectGraceMaxSeconds {
		// 非法配置不能把攻坚队席位变成永久保留或瞬时清理：回到默认 5 分钟。
		return raidReconnectGraceDefaultSeconds, true
	}
	return uint32(value), true
}
