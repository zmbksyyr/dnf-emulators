package dnfbridge

import (
	"os"
	"strconv"
	"strings"
)

// 测试服专用的「团本前置任务旁路」开关。
//
//	DNFBRIDGE_RAID_BYPASS_QUEST_REQUIREMENTS = on（默认 off）
//
// 打开后服务端在团本准入链路上**只**跳过「任务完成度」这一类判断：
//
//   - 卢克开团闸门：全队完成 2903 + 12830
//     （raid_luke_entry_requirements.go / LukeEntryQuestsCompleted）；
//   - 选角频道可见位：安徒恩 12829 / 卢克 2903 / 超时空 8641
//     （character_roster_channel_permissions.go / SpecialChannelPermissionForRecord）；
//   - 卢克频道选角准入 2903（luke_channel_selection.go，与上一条同源）。
//
// 下列校验**全部照常执行**，开关不碰：
//
//   - 入场材料（卢克门票 10159649、光之根源 10159142 持有量、超时空门票等）；
//   - 每日 / 每周入场次数与通关次数；
//   - 等级门槛、人数/编队、频道类型与 ID、战斗配置、等待区等其它校验。
//
// 默认 off（未设置 / 空 / 0 / false / no / off）= 与改动前逐字节一致；
// 正式服保持默认即可，改动只在测试服生效。
const raidQuestBypassEnv = "DNFBRIDGE_RAID_BYPASS_QUEST_REQUIREMENTS"

// 卢克「需持有材料」数量覆盖开关。
//
// 数量权威来源是 PVF `etc/enterablespecialchannel.etc` 的
// `[lukerequireditem]` / `[lukerequireditemcount]`（当前测试服 PVF 为
// 10159142 × 40），由 quest.LoadLukeEntryRequirement 读出，服务端没有硬编码。
//
//	DNFBRIDGE_LUKE_REQUIRED_ITEM_COUNT = <整数，含 0>
//
// 未设置 / 空 = 使用 PVF 原值（等价于 40，行为与改动前一致）；
// 设为 0 = 不再要求持有「光之根源」，这是用户要的测试服行为。
// 非法值（非整数、负数、超过 65535）不静默生效：回退 PVF 原值。
const raidLukeRequiredItemCountEnv = "DNFBRIDGE_LUKE_REQUIRED_ITEM_COUNT"

// raidQuestRequirementsBypassed 读取任务旁路开关。默认 off。
func raidQuestRequirementsBypassed() bool {
	return envBool(raidQuestBypassEnv, false)
}

// raidLukeRequiredItemCount 返回最终生效的材料数量，以及是否被环境变量覆盖。
// fallback 为 PVF 读出的原值。
func raidLukeRequiredItemCount(fallback int64) (int64, bool) {
	raw := strings.TrimSpace(os.Getenv(raidLukeRequiredItemCountEnv))
	if raw == "" {
		return fallback, false
	}
	value, err := strconv.ParseInt(raw, 10, 64)
	if err != nil || value < 0 || value > 65535 {
		return fallback, false
	}
	return value, true
}

// raidQuestBypassLogFields 是旁路审计事件的公共字段，明确「只跳过任务，
// 材料/次数/等级等仍校验」，方便按事件检索审计。
func raidQuestBypassLogFields(source string) []any {
	return []any{
		"source", source,
		"env", raidQuestBypassEnv,
		"skipped", "quest_completion",
		"materials", "enforced",
		"daily_weekly_counts", "enforced",
		"level", "enforced",
	}
}

// runtimeRaidMemberIDsText 把当前攻坚队成员渲染成逗号分隔的角色 ID，
// 只用于日志审计。
func runtimeRaidMemberIDsText(state runtimeRaidState) string {
	if len(state.Members) == 0 {
		return ""
	}
	parts := make([]string, 0, len(state.Members))
	for _, member := range state.Members {
		parts = append(parts, strconv.FormatUint(uint64(member.CharID), 10))
	}
	return strings.Join(parts, ",")
}
