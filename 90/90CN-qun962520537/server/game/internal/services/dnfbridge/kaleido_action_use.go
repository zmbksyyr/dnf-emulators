package dnfbridge

// 黄金品级调整箱族的「开窗动作」支持（class1/op515）。
//
// 现场（正式服 2026-11-26 晚，只读 packet_log/docker 日志取证）：
//   玩家右击「黄金品级调整箱 (武器)」后客户端发出 class1/op515
//   `ENUM_CMDPACKET_USE_STACKABLE_ACTION`（19 字节，body[7:11] 是客户端动作表里的
//   品级调整箱动作号），但服务端此前没有任何 handler 认领该动作号：
//   alignedcmd 兜底只接受伤害字体动作 164，于是打出
//   `use_stackable_action 请求体解析失败：use stackable action index N unsupported；
//    禁止回成功包`，**不回任何包**。客户端在等 op515 回包才继续，
//   玩家视角就是“右击使用毫无反应/不弹选择装备窗口”。
//
// 与老款（2014 恩赐礼盒 2683895~2683898 等，PVF 无 [action type]）不同：老款走
// 原生 op81 直接开窗；带 `[action type] [kaleido]` / `[gold kaleido box]` 的新款
// 由客户端先发 op515。op81 的品级调整/扣材料链路本身是完整且已验收的
// （`handleCurrentResetItemAttr`），这里只需要把 op515 的**开窗回包**补齐：
//   - 成功体 = 当前 EXE class1/op515 reader 的规范形状
//     `result=1, slot:u16, list:u8, action:u32`（见
//     internal/modules/dnf/inventory.BuildStackableActionAck）；
//   - **不扣道具、不改品级、不写库**——真正的调整仍由随后的 op81 完成并扣材料。
//
// 判定与回包都 fail-closed：只有“背包主表该槽位里的物品在运行时 PVF 中确属
// 黄金品级调整箱族”才回成功体；槽位/物品/目录任何一项解析不出来都返回
// (false, nil) 交回原路径，绝不凭动作号凭空回包。

import (
	"context"
	"encoding/binary"
	"fmt"
	"os"
	"strings"

	"longheng.io/server/internal/modules/dnf/dnfenum"
	dnfinventory "longheng.io/server/internal/modules/dnf/inventory"
	dnfproto "longheng.io/server/internal/modules/dnf/protocol"
	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

const currentKaleidoActionAckEnvKey = "DNFBRIDGE_KALEIDO_ACTION_ACK"

// currentKaleidoActionAckEnabled 缺省**关闭**（opt-in）：这是 E2E 待验证的候选开关，
// 只有显式 on/1/true/enable 才启用；默认逐字节回到改动前（op515 仍按 unsupported 走\n// alignedcmd 兜底）。之所以默认关：客户端对“动作型道具”的成功回包会自行扣道具，\n// 在测试服没有把 action 号与“是否会扣箱”论证清楚之前，不能默认在生产上改变行为。
func currentKaleidoActionAckEnabled() bool {
	switch strings.ToLower(strings.TrimSpace(os.Getenv(currentKaleidoActionAckEnvKey))) {
	case "on", "1", "true", "enable", "enabled", "yes":
		return true
	default:
		return false
	}
}

// isCurrentKaleidoBoxDefinition 判定一件 stackable 是否属于黄金品级调整箱族。
//
// 判据只取运行时 PVF，不按物品名/路径猜：
//   - `[stackable type] [gold kaleido]`（老款与绝大多数新款）；
//   - 或 `[action type] [kaleido] ...` / `[action type] [gold kaleido box] ...`
//     （490001723 / 490002006 / 490702866 / 490702940 等带功能段的新款；
//     490008569/490008968 甚至没有 [stackable type]，只能靠 action 段识别）。
func isCurrentKaleidoBoxDefinition(definition dungeonDropItemDefinition) bool {
	if definition.Kind != dungeonDropItemStackable {
		return false
	}
	if normalizeDungeonDropStackableType(definition.StackableType) == "[gold kaleido]" {
		return true
	}
	action := normalizeDungeonDropStackableType(definition.ActionType)
	return strings.HasPrefix(action, "[kaleido]") || strings.HasPrefix(action, "[gold kaleido box]")
}

// handleCurrentKaleidoBoxActionUse 认领黄金品级调整箱的 op515「开窗」请求。
//
// 只在“槽位确实放着一件 PVF 判定的黄金品级调整箱”时回成功体并返回 handled=true；
// 其余情况一律 (false, nil)，不改变任何既有 op515 路径（任务券/疲劳药/伤害字体/
// 幸运星 等已在更早的 handler 认领）。
func (s *Service) handleCurrentKaleidoBoxActionUse(session *gameSession, body []byte) (bool, error) {
	if !currentKaleidoActionAckEnabled() {
		return false, nil
	}
	// 当前 EXE 的 op515 语义体固定 19 字节：
	//   u16 slot / u8 list / u32 reserved0 / u32 action / u32 reserved1 / u32 reserved2
	const bodySize = 19
	if session == nil || session.selectedCharacterID == 0 || len(body) != bodySize {
		return false, nil
	}
	slot := int16(binary.LittleEndian.Uint16(body[0:2]))
	listType := body[2]
	action := binary.LittleEndian.Uint32(body[7:11])
	if slot < 0 || listType != dnfrepo.MainInventoryListType {
		return false, nil
	}
	if binary.LittleEndian.Uint32(body[3:7]) != 0 ||
		binary.LittleEndian.Uint32(body[11:15]) != 0 ||
		binary.LittleEndian.Uint32(body[15:19]) != 0 {
		return false, nil
	}

	repositories, ok := s.repositoryGroup()
	if !ok || repositories.Inventory == nil {
		return false, nil
	}
	catalog, err := s.currentPVFItemCatalog()
	if err != nil || catalog == nil {
		return false, nil
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	inventory, found, err := repositories.Inventory.Load(ctx, selectedCharacterIDString(session))
	if err != nil || !found {
		return false, nil
	}
	stack, found := inventory.Slots[fmt.Sprintf("%d:%d", dnfrepo.MainInventoryListType, slot)]
	if !found || stack.ItemID <= 0 || stack.Count <= 0 {
		return false, nil
	}
	definition, err := catalog.ResolveItem(uint32(stack.ItemID))
	if err != nil || !isCurrentKaleidoBoxDefinition(definition) {
		return false, nil
	}

	// 只补“开窗回包”：形状与 fatigue/伤害字体/幸运星等 action 成功体一致，
	// action 原样回显客户端发来的动作号（客户端据此分派到自己的品级调整窗口）。
	if err := s.sendGameUpperRawClass(
		session,
		uint16(dnfenum.CmdPacketUseStackableAction),
		dnfinventory.BuildStackableActionAck(slot, listType, action),
		dnfproto.DefaultChannelClassification,
	); err != nil {
		return true, err
	}
	s.logGameEvent(session, "game-kaleido-box-action-ack",
		"character_id", session.selectedCharacterID,
		"slot", slot,
		"item_id", stack.ItemID,
		"action", action,
		"pvf_path", definition.PVFPath)
	return true, nil
}
