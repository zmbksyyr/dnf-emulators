// op515_unknown_action.go 是 class1/op515（ENUM_CMDPACKET_USE_STACKABLE_ACTION）的
// **兜底 owner**：任何没被专属 handler 认领的动作号都必须在这里给出结果，绝不能静默丢弃。
//
// ## 现场缺陷（2026-11-26 正式服）
//
//	2026-11-26T23:04:35.640+08:00 ... msg="dnfbridge aligned game command pending module implementation"
//	  type=515 ... operation=use_stackable_action response_allowed=false
//	  reason="use_stackable_action 请求体解析失败：use stackable action index 161 unsupported；禁止回成功包"
//
// 客户端右键"使用"后一直等结果，服务端一个包都不发 —— 玩家看到的就是"打不开/无反应"。
// 直接原因在 `internal/modules/dnf/inventory/request.go` 的
// DecodeUseStackableActionRequest：它只为"伤害字体"这一族写死 ActionIndex==164，
// 其它动作号在**通用 aligned 路径**里解析失败 → pending module → response_allowed=false。
//
// ## 本文件的判据（与任务给的方向一致）
//
//  1. 动作号只是**客户端的界面提示**，不是授权依据；授权只来自"背包里这一格到底是什么"
//     （由运行时 PVF 反查 item id → `[stackable type]`/`[action type]`）。
//  2. 未知动作号一定要回包：优先按运行时 PVF 语义派发，派发不了的按
//     `BuildStackableActionFailure` 回失败 ACK（客户端恢复，不再假死）。
//  3. 绝不伪造成功：只有"已经按 PVF 真实完成了一次资产变更"或"确实是让客户端进入
//     它自己的选择 UI（真正的扣/发仍由 op518 原子完成）"两条路径才回 success。
//
// ## 已实现的派发
//
//	[usable cera package] 且没有装扮奖励 → 直接按 op518 的同一事务打开（扣源+发放）
//	[usable cera package] 且有时装修理   → 回 success 让客户端跑它自己的"装扮选择"UI；
//	                                       真正的扣源/发放由随后的 op518 原子完成（服务端
//	                                       这里不扣、不发，因此失败也不会丢道具）。
//	                                       开关 DNFBRIDGE_OP515_PACKAGE_SELECT_ACK=off 时改回失败 ACK。
//	[kaleido]/[gold kaleido]/[gold kaleido box] → 失败 ACK：品级调整的正确链路是 op81
//	                                       (CmdPacketResetItemAttr)，op515 只是误触。
//	其它                                  → 失败 ACK + 事件日志（带 item_id/类型，便于补实现）
//
// 开关：
//
//	currentOp515UnknownFailureAckEnv   默认开；off/0/false/legacy/disabled = 回到旧行为
//	                                   （未知动作静默丢弃，仅为逐字节回退留口）
//	currentOp515PackageSelectAckEnabled 缺省**关闭**（opt-in）：客户端对“动作型道具”的
//	                                      success 回包会自行扣道具。在测试服 E2E 证明
//	                                      “success 后客户端确实进入装扮选择并发 op518”
//	                                      之前，不能默认改变生产行为（与黄金箱 op515
//	                                      开窗的 DNFBRIDGE_KALEIDO_ACTION_ACK 同口径）。
//	                                      on/1/true/enable = 启用；缺省/其它 = 失败 ACK。
//
// 回包形状（已由客户端取证，见 internal/modules/dnf/inventory/action_response.go）：
//
//	success = [1, slot:u16, list:u8, action:u32]
//	failure = [0, error:u8, slot:u16, list:u8, action:u8]
package dnfbridge

import (
	"context"
	"encoding/binary"
	"os"
	"strconv"
	"strings"

	"longheng.io/server/internal/modules/dnf/dnfenum"
	dnfinventory "longheng.io/server/internal/modules/dnf/inventory"
	dnfproto "longheng.io/server/internal/modules/dnf/protocol"
)

const (
	// currentOp515UnknownActionRejectCode 与 op44 使用消耗品被拒时同一个已知错误码
	// （见 use_stackable_rejection.go 的 currentUseStackableRejectionCode）。
	currentOp515UnknownActionRejectCode byte = 13

	currentOp515UnknownFailureAckEnv = "DNFBRIDGE_OP515_UNKNOWN_FAILURE_ACK"
	currentOp515PackageSelectAckEnv  = "DNFBRIDGE_OP515_PACKAGE_SELECT_ACK"

	// currentOp515DamageFontAction 是 inventory 域已实现的伤害字体动作号
	// （inventory/damage_font.go: damageFontActionIndex = 164）。兜底 owner 让路。
	currentOp515DamageFontAction uint32 = 164
)

// currentOp515EnvDisabled 把运维回退字面量与"默认开启"统一成一处判断。
func currentOp515EnvDisabled(name string) bool {
	switch strings.ToLower(strings.TrimSpace(os.Getenv(name))) {
	case "off", "0", "false", "legacy", "disabled", "none":
		return true
	default:
		return false
	}
}

// currentOp515PackageSelectAckEnabled 缺省关闭（opt-in）：只有显式 on/1/true/enable/yes
// 才启用。理由见文件头：success 会让客户端自行扣道具，"成功回包是否等于进入选择 UI"
// 必须先在测试服 E2E 证明。
func currentOp515PackageSelectAckEnabled() bool {
	switch strings.ToLower(strings.TrimSpace(os.Getenv(currentOp515PackageSelectAckEnv))) {
	case "on", "1", "true", "enable", "enabled", "yes":
		return true
	default:
		return false
	}
}

// currentOp515StackableToken 取 `[stackable type]` 原文的首列记号（`[waste] 4` → `[waste]`）。
// 与 inventory.stackableTypeToken 同语义，但这里独立一份，避免把 inventory 的
// 未导出判据扩散到 bridge 之外的语义里。
func currentOp515StackableToken(stackableType string) string {
	normalized := strings.ReplaceAll(stackableType, "`", "")
	start := strings.Index(normalized, "[")
	if start < 0 {
		return ""
	}
	if strings.TrimSpace(strings.Trim(normalized[:start], `"'`)) != "" {
		return ""
	}
	end := strings.Index(normalized[start:], "]")
	if end < 0 {
		return ""
	}
	return strings.ToLower(strings.TrimSpace(normalized[start : start+end+1]))
}

// op515 动作的附加参数可能含目标格，通用空参数解码器会拒绝。只有完整、合法的
// 主背包头部可用于原样回填失败通知。这里不解释附加参数，也不执行任何资产操作。
func (s *Service) answerCurrentUnclaimedStackableActionFailure(session *gameSession, body []byte) error {
	if len(body) < 11 || body[2] != 0 || currentOp515EnvDisabled(currentOp515UnknownFailureAckEnv) {
		return nil
	}
	slot := int16(binary.LittleEndian.Uint16(body))
	if slot < 0 {
		return nil
	}
	return s.sendGameUpperRawClass(session, uint16(dnfenum.CmdPacketUseStackableAction),
		dnfinventory.BuildStackableActionFailure(slot, body[2], body[7], currentOp515UnknownActionRejectCode), dnfproto.DefaultChannelClassification)
}

// handleCurrentUnclaimedUseStackableAction 认领所有尚未被专属 op515 handler 处理的请求。
//
// 返回值语义与其它 handler 一致：handled=true 表示"这个 op515 归我处理，调用方不要再
// 往下走"，err 只用于真正的写失败。
func (s *Service) handleCurrentUnclaimedUseStackableAction(session *gameSession, body []byte) (bool, error) {
	if s == nil || session == nil {
		return false, nil
	}
	envelope, err := dnfinventory.DecodeUseStackableActionEnvelope(body)
	if err != nil {
		s.logGameEvent(session, "game-op515-action-envelope-rejected",
			"conn_id", session.connID,
			"character_id", session.selectedCharacterID,
			"reason", "envelope_malformed",
			"body_len", len(body),
			"error", err)
		return true, s.answerCurrentUnclaimedStackableActionFailure(session, body)
	}
	slot, list, action := envelope.SourceSlotIndex, envelope.ListType, envelope.ActionIndex

	// 伤害字体（action 164）由 inventory 域自己的 op515 owner 处理：
	// internal/modules/dnf/inventory/handler.go 的 CmdPacketUseStackableAction 分支
	// 只接受 DecodeUseStackableActionRequest(=164)，并接 damage_font.go 的解锁/选字体。
	// 兜底 owner 必须在这里让路，否则会把本来就能用的字体解锁打回"未实现"。
	if action == currentOp515DamageFontAction {
		return false, nil
	}

	reject := func(reason string, extra ...any) (bool, error) {
		fields := []any{
			"conn_id", session.connID,
			"character_id", session.selectedCharacterID,
			"slot", slot,
			"list", list,
			"action", action,
			"reason", reason,
		}
		fields = append(fields, extra...)
		s.logGameEvent(session, "game-op515-action-rejected", fields...)
		return true, s.answerCurrentUnclaimedStackableActionFailure(session, body)
	}

	repos, ok := s.repositoryGroup()
	if !ok || repos.Inventory == nil {
		return reject("inventory_unavailable")
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	characterID := strconv.Itoa(int(session.selectedCharacterID))
	inventory, found, err := repos.Inventory.Load(ctx, characterID)
	if err != nil {
		return true, err
	}
	if !found {
		return reject("inventory_missing")
	}
	stack, found := inventory.Slots["0:"+strconv.Itoa(int(slot))]
	if !found || stack.Count <= 0 || stack.ItemID <= 0 || stack.ItemID > int64(^uint32(0)) {
		return reject("source_missing")
	}
	catalog, err := s.currentPVFItemCatalog()
	if err != nil || catalog == nil {
		if err == nil {
			err = errDungeonDropSourceRequired
		}
		return reject("pvf_catalog_unavailable", "error", err)
	}
	source, err := catalog.ResolveItem(uint32(stack.ItemID))
	if err != nil {
		return reject("pvf_item_unresolved", "item_id", stack.ItemID, "error", err)
	}
	if currentOp515StackableToken(source.ActionType) == "[cargo transport stone]" {
		return s.ackCurrentOp515CargoTransportStone(session, slot, list, action, source, reject)
	}
	token := currentOp515StackableToken(source.StackableType)

	switch token {
	case "[usable cera package]":
		return s.openCurrentOp515CeraPackage(ctx, session, catalog, slot, list, action, source, reject)
	case "[kaleido]", "[gold kaleido]", "[gold kaleido box]":
		// 品级调整箱不通过 op515 生效：正确链路是 op81 CmdPacketResetItemAttr
		// （kaleido_action_use.go / itemgrade owner 已有完整实现）。这里回失败包
		// 让客户端恢复，并留日志便于确认是否又是客户端误走 op515。
		return reject("kaleido_owner_is_op81_reset_item_attr", "item_id", stack.ItemID, "stackable_type", source.StackableType)
	}
	// 其它动作族暂无服务端 owner：不再静默丢弃。
	return reject("action_has_no_owner",
		"item_id", stack.ItemID,
		"stackable_type", source.StackableType,
		"action_type", source.ActionType,
		"pvf_path", source.PVFPath)
}

// ackCurrentOp515CargoTransportStone 认领装备/称号跨界石的客户端开窗动作。
// 跨界石的 [action type] 第二列（4017 等）既是客户端动作号，也是
// etc/cargotransportstone.etc 里的 stone type；右键只负责打开“装备跨界”窗口，
// 真正扣石和转移仍在随后客户端发来的 op557（CmdPacketCargoTransportItem）。
// 这里只回成功体，不扣道具、不写库。
func (s *Service) ackCurrentOp515CargoTransportStone(
	session *gameSession,
	slot int16,
	list byte,
	action uint32,
	source dungeonDropItemDefinition,
	reject func(reason string, extra ...any) (bool, error),
) (bool, error) {
	if source.Kind != dungeonDropItemStackable || source.ActionTypeValue <= 0 || uint64(source.ActionTypeValue) != uint64(action) {
		return reject("cargo_transport_stone_action_mismatch",
			"item_id", source.ItemID,
			"action_type", source.ActionType,
			"action_value", source.ActionTypeValue,
			"pvf_path", source.PVFPath)
	}
	if err := s.sendGameUpperRawClass(
		session,
		uint16(dnfenum.CmdPacketUseStackableAction),
		dnfinventory.BuildStackableActionAck(slot, list, action),
		dnfproto.DefaultChannelClassification,
	); err != nil {
		return true, err
	}
	s.logGameEvent(session, "game-op515-cargo-transport-stone-ack",
		"conn_id", session.connID,
		"character_id", session.selectedCharacterID,
		"slot", slot,
		"list", list,
		"action", action,
		"item_id", source.ItemID,
		"pvf_path", source.PVFPath)
	return true, nil
}

// openCurrentOp515CeraPackage 把 op515 的 [usable cera package] 请求接到与 op518 同一个
// 礼包定义上：没有装扮奖励时直接完成一次原子开启；有时装时只回 success 作为
// "让客户端进入选择 UI"的应答，真正的扣发仍由 op518 完成。
func (s *Service) openCurrentOp515CeraPackage(
	ctx context.Context,
	session *gameSession,
	catalog *pvfDungeonDropCatalog,
	slot int16,
	list byte,
	action uint32,
	source dungeonDropItemDefinition,
	reject func(reason string, extra ...any) (bool, error),
) (bool, error) {
	definition, err := resolveCurrentCeraPackageDefinition(catalog, source.ItemID)
	if err != nil {
		return reject("cera_package_pvf_invalid", "item_id", source.ItemID, "error", err)
	}
	if len(definition.AvatarItemIDs) > 0 {
		if !currentOp515PackageSelectAckEnabled() {
			return reject("cera_package_needs_avatar_selection",
				"item_id", source.ItemID,
				"avatar_choices", len(definition.AvatarItemIDs),
				"enable_env", currentOp515PackageSelectAckEnv+"=on")
		}
		// success 只表示"请客户端跑它自己的装扮选择 UI"；这里不扣源、不发放。
		// 真正的原子扣发在客户端随后发来的 op518 里完成（见 cera_package.go）。
		s.logGameEvent(session, "game-op515-cera-package-selection-acknowledged",
			"conn_id", session.connID,
			"character_id", session.selectedCharacterID,
			"slot", slot,
			"list", list,
			"action", action,
			"source_item", source.ItemID,
			"avatar_choices", len(definition.AvatarItemIDs),
			"effect", "client_opens_selection_ui_then_sends_op518",
			"rollback_env", currentOp515PackageSelectAckEnv)
		if err := s.sendGameUpperRawClass(
			session,
			uint16(dnfenum.CmdPacketUseStackableAction),
			dnfinventory.BuildStackableActionAck(slot, list, action),
			dnfproto.DefaultChannelClassification,
		); err != nil {
			return true, err
		}
		return true, nil
	}

	request := currentCeraPackageOpenRequest{SourceSlot: slot}
	result, err := s.commitCurrentCeraPackage(ctx, session, catalog, definition, request)
	if err != nil {
		return reject("cera_package_commit_failed", "item_id", source.ItemID, "error", err)
	}
	if err := s.sendGameUpperRawClass(
		session,
		uint16(dnfenum.CmdPacketUseStackableAction),
		dnfinventory.BuildStackableActionAck(slot, list, action),
		dnfproto.DefaultChannelClassification,
	); err != nil {
		return true, err
	}
	for _, listType := range result.ChangedListTypes {
		listBody, _, _, ok := s.buildCurrentItemListBodyForSession(ctx, session, listType)
		if !ok {
			continue
		}
		if err := s.sendCurrentSceneItemList(session, uint16(dnfenum.CmdPacketLeaveParty), listBody); err != nil {
			return true, err
		}
	}
	if err := s.sendAlignedPremiumContractActivations(session, "op515_open_cera_package", result.ContractActivations); err != nil {
		return true, err
	}
	if result.FateCurrencyChanged {
		if err := s.refreshCurrentFateSnapshot(session); err != nil {
			return true, err
		}
	}
	s.logGameEvent(session, "game-op515-cera-package-open-committed",
		"conn_id", session.connID,
		"character_id", session.selectedCharacterID,
		"slot", slot,
		"list", list,
		"action", action,
		"source_item", source.ItemID,
		"reward_rows", result.RewardRows,
		"reward_units", result.RewardUnits,
		"changed_lists", result.ChangedListTypes,
		"overflow_mail_id", result.OverflowMailID,
		"ack_body", "stackable_action_success_u16_slot_u8_list_u32_action")
	return true, nil
}
