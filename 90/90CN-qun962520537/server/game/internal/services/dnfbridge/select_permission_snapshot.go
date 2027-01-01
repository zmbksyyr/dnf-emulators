package dnfbridge

import (
	"os"
	"strings"
)

// selectPermissionSnapshotEnv 控制**选角 ACK 之后**是否立即下发 op5「副本权限快照」。
//
// 现场（2026-11-29）：当前客户端在选角界面把 class0/msg5 解释成 CreateCharacter，
// 服务端在选角 ACK 后发整份权限快照，客户端就弹出「新建角色」面板；同一份快照还会
// 在别人登录/建角色时被广播到仍停留在选角界面的客户端。
//
// 默认关闭（= 不在选角界面发 op5）。需要恢复旧行为（例如世界地图解锁节点要立刻可见）
// 时设置 DNFBRIDGE_SELECT_PERMISSION_SNAPSHOT=on。
const selectPermissionSnapshotEnv = "DNFBRIDGE_SELECT_PERMISSION_SNAPSHOT"

func currentSelectPermissionSnapshotEnabled() bool {
	switch strings.ToLower(strings.TrimSpace(os.Getenv(selectPermissionSnapshotEnv))) {
	case "1", "true", "on", "yes":
		return true
	default:
		return false
	}
}
