package dnfbridge

import (
	"os"
	"strconv"
	"strings"
	"time"

	dnfinventory "longheng.io/server/internal/modules/dnf/inventory"
)

// 本文件实现"脱下装备（drag-off）"那条链路的**重试档（方案 C）**：把
// `worn_slot_reassert` / `login_wear_reassert_noop` 这两条"复述 vs 真搬运"闸门从
// "一律吞掉"改成"**同一个装备槽在同一个登录纪元里只吞第 1 条，第 2 条起放行**"。
//
// 为什么需要它（现场，均为真字节）：
//
//   - 客户端从不发 `src=list3` 的搬运（13 小时 / 366 条 op19 RECV 里 `(srcList,dstList)`
//     没有一条 `(3,x)`）。它表达"把身上那件拖下来"用的是
//     `src=(0,背包槽,IV=0) count=1 dst=(3,装备槽,IV=物品)`（下称**形状 b**）。
//   - 厂商参考实现（`ServerS4A21-master/.../InventoryMoveService.cs:97-141`）把形状 b
//     判成**反转端点搬运 = 真·脱下**（把装备槽那件搬进客户端指名的背包格）；只有
//     `SourceInstanceValue > 0` 的那一支才判 `ClientEcho` 拒绝。
//   - 我们在 09-28 为了让"每次重登把武器卸进背包"停掉，把形状 b 整族吞成 noop
//     （`worn_slot_reassert_gate.go:133-137` 写明这是**操作者已知情接受**的残余风险，
//     并假设"玩家可以改用源端为装备槽的拖法"——**不存在这种拖法**）。
//     结果：09-29 全天 `equipMove=unequip` **0 条**（09-28 为 12 条），玩家拖不动，
//     装备留在服务端的"穿着"认知里 ⇒ 不能强化/增幅/附魔/分解，重选角色又穿回身上。
//
// 判据为什么是"同槽出现序号"（量出来的，不是猜的）：
//
//	场景                                    同槽形状 b 条数
//	登录批（09-28 16:36 那批）                每槽 1 条，按槽号顺序
//	玩家拖不动在重试（09-29 10:03 / 09:45）   槽 14 在 9 秒内 7 条（a/b/c 混发），槽 17/25 各 3-4 条
//
// 所以第 1 条按复述吞（登录批继续受保护），第 2 条起按厂商口径执行（重试 = 玩家的真实动作）。
//
// **epoch 边界（必须写清，否则会把 09-28 老症状带回来）**：
//
//	epoch = 连接（一次登录/选角）+ 场景就绪序号（session.wornSlotClaimSceneSeq）。
//	- 新连接（登录、重新选角、掉线重连）⇒ connID 变 ⇒ 账本清零；
//	- 每次场景就绪 ack（legacy type=1345 ⇒ 客户端一次场景进入）⇒ 序号自增 ⇒ 账本清零。
//	⇒ 连续换角色时，第 2 个角色的第 1 条永远算第 1 条。**不按进程启动计时**。
//
//	2026-11-22 修复：这里原先用 `session.equipLoginWearReassertRound`，而那个计数器
//	只在 DNFBRIDGE_EQUIP_LOGIN_REASSERT_NOOP 打开时才会自增。该开关默认关闭 ⇒ 默认档下
//	epoch 永远停在 #0、窗口锚点永远为零，`in_window` 退化成恒 true、`window-outside`
//	分支永远不可达 ⇒ **每个槽的"首条"被无条件吞掉、且不随时间/场景推进失效**。
//	线上实测症状：换装（A 类）后该槽下一次拖拽是 occ≥2 ⇒ 正常；直接拖到空背包格（B 类，
//	该槽首条）⇒ 吞 ⇒ 客户端物品"消失"。修复方式：锚点/序号改由 armWornSlotClaimWindow
//	在每次场景就绪 ack 上**无条件**推进（见 equip_login_wear_window.go），与那个开关解耦；
//	决策表冻结为"窗口内首条/同槽重复/批延续才吞，其余一律 apply-vendor"。
//
//	2026-11-22 方案 A（**滑动窗口**，当前定稿）：固定 15s 窗口会把"进游戏 9.8s 后拖装备"
//	也吞掉，因此窗口改为：初始截止 = anchor + IDLE_MS（默认 1000ms）；**每吞掉一条**
//	登录复述包，截止时间续到 min(now + IDLE_MS, anchor + WINDOW_MS)。即"复述不停、
//	窗口不关；最后一条复述后停 IDLE_MS 即关窗"，WINDOW_MS 是硬上限（线上 6000）。
//	IDLE_MS 由 DNFBRIDGE_EQUIP_LOGIN_REASSERT_IDLE_MS 配置（默认 1000，范围 200..5000，
//	非法回落默认）；WINDOW_MS 由 DNFBRIDGE_EQUIP_LOGIN_REASSERT_WINDOW_MS 配置
//	（默认 15000、上限 60000，语义不变）。滑动档只作用于新锚点
//	wornSlotClaimWindowOpenedAt；旧锚点/首个 op19 兜底仍沿用固定窗口（既有单测/回退档）。
//
// 可观测性（操作者判读档位是否生效的第一手依据，每次命中形状 b 都打一行）：
//
//	EVENT kind=equip-move/worn-slot-reassert conn_id=… slot=<n> occurrence=<k>
//	      decision=<swallow|apply-vendor> reason=<window|window_repeat|occurrence|window-outside|burst>
//	      epoch=<conn#scene_seq> ack_delta_ms=<n> in_window=<bool> window_anchor=<…>
//	      idle_ms=<n> window_deadline_ms=<n> window_extended=<bool>
//	      same_slot_repeat=<bool> burst_continuation=<bool> retry_tier=<retry|swallow_all|off>
//
// 开关（与 `DNFBRIDGE_EMPTY_SLOT_ROW_ENCODING` **正交**，两者互不影响）：
//
//	DNFBRIDGE_EQUIP_MOVE_WORN_SLOT_REASSERT
//	  - 未设/空/任意未知值/on/retry        ⇒ **重试档（默认，修复档）**：吞第 1 条，第 2 条起放行
//	  - all / swallow / swallow_all        ⇒ **全吞档**：与今天（09-28 起）的默认行为逐字节相同
//	  - off/0/false/no/legacy/disable/disabled/none ⇒ **关闭档**：闸门完全惰性 = 今天写 off 的行为
//	    （形状 b 一律被反转端点兜底执行成 unequip）
const wornSlotClaimRetryTierEnv = "DNFBRIDGE_EQUIP_MOVE_WORN_SLOT_REASSERT"

const (
	wornSlotClaimTierRetry      = "retry"
	wornSlotClaimTierSwallowAll = "swallow_all"
	wornSlotClaimTierOff        = "off"
)

// wornSlotClaimRetryTier 归一化上面的开关（每次调用都读 env，不缓存）。
func wornSlotClaimRetryTier() string {
	switch strings.ToLower(strings.TrimSpace(os.Getenv(wornSlotClaimRetryTierEnv))) {
	case "all", "swallow", "swallow_all", "swallow-all":
		return wornSlotClaimTierSwallowAll
	case "off", "0", "false", "no", "legacy", "disable", "disabled", "none":
		return wornSlotClaimTierOff
	default:
		return wornSlotClaimTierRetry
	}
}

// wornSlotClaimShape 判定**形状 b**（客户端在声明装备槽的穿戴态）并返回它点名的装备槽。
//
// 判据只读客户端自己写的字段，与域侧 `equipmentWornSlotReassertClaim`
// （worn_slot_reassert_gate.go）逐条一致：
//
//	srcList ∈ {0 主背包, 1 装扮栏}、dstList = 3 装备、count = 1、
//	srcIV == 0（客户端没有声明要搬的东西）、dstIV != 0（在装备端点点名一件物品）。
//
// 真搬运（穿上/换装）把身份写在**源**端点（srcIV != 0）⇒ 一律不匹配，不受本文件影响。
func wornSlotClaimShape(body []byte) (int16, bool) {
	request, err := dnfinventory.DecodeMoveItemspaceRequest(body)
	if err != nil {
		return 0, false
	}
	if request.SourceListType != loginWearFamilySourceListMain && request.SourceListType != loginWearFamilySourceListAvatar {
		return 0, false
	}
	if request.DestinationListType != currentSocketListEquipment {
		return 0, false
	}
	if request.MoveCount != 1 {
		return 0, false
	}
	if request.SourceInstanceValue != 0 {
		return 0, false
	}
	if request.DestinationInstanceValue == 0 {
		return 0, false
	}
	return request.DestinationSlotIndex, true
}

// wornSlotClaimEpochID 是账本的纪元标识（连接 + **场景就绪序号**）。
//
// 为什么不用 equipLoginWearReassertRound：那个计数器只有在
// DNFBRIDGE_EQUIP_LOGIN_REASSERT_NOOP 打开时才会自增（openEquipLoginWearWindow 里），
// 而重试档（默认开启）不依赖那个开关。用它当纪元会让账本在默认档下永远停在 #0，
// 每次场景就绪都不清零 ⇒ "每槽首条"被无限期沿用，本文件头承诺的
// "窗口外单发 ⇒ 按厂商口径执行"因此永远不可达（线上实测 49 次吞、0 次 window-outside）。
// wornSlotClaimSceneSeq 由 armWornSlotClaimWindow 无条件推进（见 equip_login_wear_window.go）。
func wornSlotClaimEpochID(session *gameSession) string {
	if session == nil {
		return ""
	}
	return session.connID + "#" + strconv.Itoa(session.wornSlotClaimSceneSeq)
}

// noteWornSlotClaimOccurrence 记一次形状 b 的出现，返回"该槽在本纪元的序号"（1 起算）。
//
// 非形状 b ⇒ 返回 0（= 与今天逐字节一致：桥侧不计数、域侧闸门按老口径判定）。
// 不是重试档（合法开关写 all/off）⇒ 也返回 0（`all` = 全吞档要保持今天的默认行为，
// `off` = 闸门本身惰性、这个计数值没有读者）。
//
// 每命中一次形状 b 都写一行 `equip-move/worn-slot-reassert`（见文件头），
// 这是本轮唯一的可证伪抓手：操作者说"还是拖不动"时，先看 occurrence 有没有到 2、
// decision 是不是 apply-vendor，再看别处。
func (s *Service) noteWornSlotClaimOccurrence(session *gameSession, body []byte) int {
	slot, isClaim := wornSlotClaimShape(body)
	if !isClaim {
		return 0
	}
	tier := wornSlotClaimRetryTier()
	if tier != wornSlotClaimTierRetry {
		s.logPacketEvent("equip-move/worn-slot-reassert",
			"conn_id", session.connID,
			"slot", slot,
			"occurrence", 1,
			"decision", "swallow",
			"epoch", wornSlotClaimEpochID(session),
			"retry_tier", tier,
			"reason", "retry_tier_disabled_by_switch")
		return 0
	}
	s.prepareCurrentWornClaimReceiptOwner(session)
	epoch := wornSlotClaimEpochID(session)
	if session.equipWornSlotClaimEpoch != epoch || session.equipWornSlotClaimCounts == nil {
		session.equipWornSlotClaimEpoch = epoch
		session.equipWornSlotClaimCounts = make(map[int16]int, 8)
		session.equipWornSlotClaimBurstSeen = false
	}
	now := s.gameplayNow()
	idle := s.loginWearReassertIdleDuration()
	hardCap := s.loginWearReassertWindowDuration()
	// 乙：**滑动窗口**（2026-11-22 方案 A）。锚点顺序：
	//  1) wornSlotClaimWindowOpenedAt —— armWornSlotClaimWindow 在每次场景就绪 ack 上
	//     无条件写入（默认档也写；见 equip_login_wear_window.go）。此档窗口是**滑动**的：
	//     初始截止 = anchor + IDLE_MS；每吞掉一条登录复述包续到
	//     min(now+IDLE_MS, anchor+WINDOW_MS)（WINDOW_MS = 线上硬上限，见 server.env）。
	//     ⇒ "复述不停、窗口不关；复述停 IDLE_MS 即关窗"。
	//  2) equipLoginWearWindowOpenedAt —— 旧锚点，仅在 DNFBRIDGE_EQUIP_LOGIN_REASSERT_NOOP
	//     打开时写入（既有单测/回退档的时钟）；沿用**固定**窗口（anchor+WINDOW_MS）。
	//  3) 两者都没有 ⇒ 不允许 inWindow=true 无限期成立：用"本连接首个形状 b op19 +
	//     WINDOW_MS"的固定硬边界兜底（首个时点零值就从本条起算）。
	sliding := !session.wornSlotClaimWindowOpenedAt.IsZero()
	inWindow := false
	ackDelta := time.Duration(0)
	anchor := session.wornSlotClaimWindowOpenedAt
	anchorSource := "scene_ready_ack_sliding"
	var deadline time.Time
	switch {
	case sliding:
		if session.wornSlotClaimWindowDeadline.IsZero() {
			session.wornSlotClaimWindowDeadline = anchor.Add(idle)
		}
		deadline = session.wornSlotClaimWindowDeadline
	case !session.equipLoginWearWindowOpenedAt.IsZero():
		anchor = session.equipLoginWearWindowOpenedAt
		anchorSource = "legacy_login_wear_window"
		deadline = anchor.Add(hardCap)
	default:
		anchorSource = "first_op19_hard_boundary"
		if session.wornSlotClaimFirstOp19At.IsZero() {
			session.wornSlotClaimFirstOp19At = now
		}
		anchor = session.wornSlotClaimFirstOp19At
		deadline = anchor.Add(hardCap)
	}
	ackDelta = now.Sub(anchor)
	inWindow = ackDelta >= 0 && !now.After(deadline)
	// 批延续：与上一条形状 b 落在同一个背包格、间隔 <0.5 s、装备槽不同 ⇒ 客户端那一批的
	// 后续包（实测批内间隔 0.199–0.321 s）。同槽重复由下面的 sameSlotRepeat 单独判。
	request, requestErr := dnfinventory.DecodeMoveItemspaceRequest(body)
	requestOK := requestErr == nil
	prevBurstSeen := session.equipWornSlotClaimBurstSeen
	prevBurstSlot := session.equipWornSlotClaimBurstSlot
	prevBurstAt := session.equipWornSlotClaimBurstAt
	burstContinuation := false
	if requestOK && prevBurstSeen &&
		request.SourceListType == session.equipWornSlotClaimBurstBagList &&
		request.SourceSlotIndex == session.equipWornSlotClaimBurstBagSlot &&
		slot != prevBurstSlot &&
		!prevBurstAt.IsZero() &&
		now.Sub(prevBurstAt) < 500*time.Millisecond {
		burstContinuation = true
	}
	// 同槽重复（滑动窗口内）：同一装备槽在 IDLE_MS 内被重复陈述 ⇒ 仍是同一批复述
	// （重发/客户端重试），必须继续吞并续期；超过 IDLE_MS 后窗口已关，走真搬运。
	sameSlotRepeat := sliding && inWindow && prevBurstSeen && !prevBurstAt.IsZero() &&
		slot == prevBurstSlot && now.Sub(prevBurstAt) < idle
	if requestOK {
		session.equipWornSlotClaimBurstSeen = true
		session.equipWornSlotClaimBurstBagList = request.SourceListType
		session.equipWornSlotClaimBurstBagSlot = request.SourceSlotIndex
		session.equipWornSlotClaimBurstSlot = slot
		session.equipWornSlotClaimBurstAt = now
	}
	session.equipWornSlotClaimCounts[slot]++
	occurrence := session.equipWornSlotClaimCounts[slot]
	// 决策表（2026-11-22 方案 A 定稿）：
	//   窗口内首条 / 窗口内同槽重复 / 窗口内批延续 ⇒ swallow（登录复述批）
	//   其余（occ≥2、窗口外单发、一切无法证明是复述的）⇒ apply-vendor
	//   ⇒ 域侧 occurrence≥2 放行、反转端点兜底执行成真·unequip。
	decision, reason := "apply-vendor", "window-outside"
	switch {
	case inWindow && occurrence == 1:
		decision, reason = "swallow", "window"
	case sameSlotRepeat:
		decision, reason = "swallow", "window_repeat"
	case inWindow && burstContinuation:
		decision, reason = "swallow", "burst"
	case occurrence > 1:
		decision, reason = "apply-vendor", "occurrence"
	}
	// 滑动续期：**每吞掉一条**都续到 min(now+IDLE_MS, anchor+WINDOW_MS)。
	// 到达硬上限后不再续期（window_extended=false）；随后窗口自然过期 ⇒ apply-vendor。
	windowExtended := false
	if decision == "swallow" && sliding {
		extended := now.Add(idle)
		cap := session.wornSlotClaimWindowOpenedAt.Add(hardCap)
		if extended.After(cap) {
			extended = cap
		}
		if extended.After(session.wornSlotClaimWindowDeadline) {
			session.wornSlotClaimWindowDeadline = extended
			windowExtended = true
		}
		deadline = session.wornSlotClaimWindowDeadline
	}
	windowDeadlineMs := deadline.Sub(now).Milliseconds()
	if decision == "apply-vendor" {
		// 记下"我们马上要把这件从这一格脱下来"，供甲（镜像回穿抑制）使用。
		s.noteWornSlotClaimWillUnequip(session, body)
	}
	s.logPacketEvent("equip-move/worn-slot-reassert",
		"conn_id", session.connID,
		"slot", slot,
		"occurrence", occurrence,
		"decision", decision,
		"reason", reason,
		"epoch", epoch,
		"ack_delta_ms", ackDelta.Milliseconds(),
		"in_window", inWindow,
		"window_anchor", anchorSource,
		"window_ms", s.loginWearReassertWindowDuration().Milliseconds(),
		"idle_ms", loginWearReassertIdleMillis(),
		"window_deadline_ms", windowDeadlineMs,
		"window_extended", windowExtended,
		"burst_continuation", burstContinuation,
		"same_slot_repeat", sameSlotRepeat,
		"retry_tier", tier)
	if slot == 13 {
		// Packet logging is disabled in production. Record only the title-slot
		// decision so one right-click can be correlated with ingress and outcome.
		s.logInfo("dnfbridge title claim decision",
			"conn_id", session.connID, "char_id", session.selectedCharacterID,
			"slot", slot, "occurrence", occurrence,
			"decision", decision, "reason", reason,
			"ack_delta_ms", ackDelta.Milliseconds(), "in_window", inWindow,
			"window_deadline_ms", windowDeadlineMs, "window_extended", windowExtended,
			"burst_continuation", burstContinuation, "retry_tier", tier)
	}
	if decision == "apply-vendor" {
		// 域侧契约：≥2 = 放行（两条登录闸门惰性），1 = 吞。
		return 2
	}
	return 1
}
