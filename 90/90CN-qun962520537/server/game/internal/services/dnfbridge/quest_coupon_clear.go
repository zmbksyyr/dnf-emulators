package dnfbridge

import (
	"context"
	"encoding/binary"
	"errors"
	"fmt"
	"strconv"
	"strings"
	"time"

	"longheng.io/server/internal/modules/dnf/alignedcmd"
	"longheng.io/server/internal/modules/dnf/dnfenum"
	"longheng.io/server/internal/modules/dnf/itemlock"
	"longheng.io/server/internal/modules/dnf/jobmap"
	dnfproto "longheng.io/server/internal/modules/dnf/protocol"
	dnfquest "longheng.io/server/internal/modules/dnf/quest"
	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

// Native op515: request = i16 slot, u8 list, u32 zero, u32 action, 2*u32 zero.
// Matched client:
// PVF action table maps first awakening=118, gm quest clear=169, lv clear=179.
// RVA 0x20edc40 sends first awakening 118; RVA 0x20f3580 reads success
// [1, slot:u16, list:u8, action:u32], failure [0, error:u8, slot:u16, list:u8, action:u8].
// A success causes the client to consume one, so a no-op must use failure.
const (
	currentQuestClearCouponActionIndex        uint32 = 169
	currentQuestLevelClearActionIndex         uint32 = 179
	currentFirstAwakeningCouponActionIndex    uint32 = 118
	currentSecondAwakeningCouponActionIndex   uint32 = 121
	currentNamedQuestCouponActionIndex        uint32 = 129
	currentAchievementCouponActionIndex       uint32 = 98
	currentSideQuestCouponActionIndex         uint32 = 77
	currentModernSideQuestCouponActionIndex   uint32 = 180
	currentQuestClearCouponBodySize                  = 19
	currentQuestClearCouponAckSize                   = 10 // Legacy fatigue helper below; not the quest reply.
	currentQuestClearCouponDebugCommand              = "//lvclear"
	currentQuestClearCouponActionGmQuestClear        = "[gm quest clear]"
	currentQuestClearCouponActionLevelClear          = "[lv clear]"
	currentQuestClearCouponActionQuestClear          = "[quest clear]"
	// currentEpicLevelRangeCouponItemID 是 PVF 侧「任务完成券(Lv1~50)」复用的现有
	// 券 ID（原 2015 活动「成就任务完成券」的 10006087 被 PVF questfix 改成该券，
	// 含 itemdictionary 登记；原新 ID 10006038 已删除）。
	// 它与 [gm quest clear]/[lv clear] 不同：动作类型是 `[quest clear]`，券面用
	// [minimum level]/[maximum level] 声明"清除 [level] 下限落在 1~50 的 epic
	// 任务"。动作号在服务端没有当前客户端的直接取证（动作表只核实过
	// 118/169/179），所以本券以"背包里确实是这个 itemID + 客户端请求形状合法"
	// 为授权，接受客户端实际发送的动作号。
	currentEpicLevelRangeCouponItemID int64 = 10006087
)

type currentQuestClearCouponRequest struct {
	SourceSlotIndex int16
	ListType        byte
	ActionIndex     uint32
	ReservedValid   bool
}

// currentExternalQuestCouponActionSideClear 是外传券的现代动作族
// `[action type] [side quest clear]`（真档物品 10162220「外传任务完成券」）。
const currentExternalQuestCouponActionSideClear = "[side quest clear]"

// currentExternalQuestCouponDefinition 判定一件 stackable 是不是「外传任务完成券」。
//
// 判据只来自运行时 PVF，不硬编码 itemID：`[action type]` 属于
// `[quest clear]` / `[side quest clear]` 家族，且 `[name]` 或 `[explain]`
// 含「外传」。真档命中的物品里既有字面名称券（10157196/490003755/490004007 等，
// `[name] 外传任务完成券`），也有一批 `[name]` 是字符串表键的老券
// （10089723/10089818/10096086/10096087/10146475/10149035 等，
// `[name] name_xxx` + `[explain] 使用后，角色可自动完成当前Lv的外传任务`）——
// 只按 name 判定会漏掉后者，所以必须同时看 explain。
//
// 主线券 10164630 (`[gm quest clear]`)、Lv1~50 任务完成券 10006087
// (`[quest clear]` 但 name/explain 都是"主线及普通任务")不会命中。
func currentExternalQuestCouponDefinition(def dungeonDropItemDefinition) bool {
	action := strings.ToLower(strings.TrimSpace(def.ActionType))
	switch action {
	case currentQuestClearCouponActionQuestClear, currentExternalQuestCouponActionSideClear:
	default:
		return false
	}
	return currentExternalQuestCouponTextDefinition(def)
}

// currentExternalQuestCouponTextDefinition 只看券面文本（`[name]` 或 `[explain]`
// 含「外传」），不限定 `[action type]` 家族。`[gm quest clear]` 外传券就是靠
// 这条文本判定与 10164630 主线券区分（见 resolveCurrentQuestCoupon 的 gm 分支）。
func currentExternalQuestCouponTextDefinition(def dungeonDropItemDefinition) bool {
	return strings.Contains(def.Name, "外传") || strings.Contains(def.Explain, "外传")
}

func decodeCurrentQuestClearCouponRequest(body []byte) (currentQuestClearCouponRequest, bool) {
	r, ok := decodeCurrentQuestClearCouponShape(body)
	if !ok {
		return currentQuestClearCouponRequest{}, false
	}
	if r.ActionIndex != currentQuestClearCouponActionIndex && r.ActionIndex != currentFirstAwakeningCouponActionIndex && r.ActionIndex != currentQuestLevelClearActionIndex && r.ActionIndex != currentSecondAwakeningCouponActionIndex && r.ActionIndex != currentNamedQuestCouponActionIndex && r.ActionIndex != currentAchievementCouponActionIndex && r.ActionIndex != currentSideQuestCouponActionIndex && r.ActionIndex != currentModernSideQuestCouponActionIndex {
		return currentQuestClearCouponRequest{}, false
	}
	return r, true
}

// decodeCurrentQuestClearCouponShape 只校验 op515 请求的信封（19 字节、保留字段
// 全 0、从请求里取出槽位/列表/动作号），不校验动作号是否属于已核实的券族。
//
// 只有「任务完成券(Lv1~50)」(10006038) 使用它：该券的 `[action type] [quest clear]`
// 在当前客户端里的动作号没有直接取证（已核实的是 118/169/179），而按历史动作表
// 反向推断可能把玩家挡在门外。授权仍由"背包里确实是这张实券 + PVF 券面等级区间 +
// 角色等级/内容限制"决定，动作号只用于回包原样回显与日志。
func decodeCurrentQuestClearCouponShape(body []byte) (currentQuestClearCouponRequest, bool) {
	if len(body) != currentQuestClearCouponBodySize {
		return currentQuestClearCouponRequest{}, false
	}
	r := currentQuestClearCouponRequest{SourceSlotIndex: int16(binary.LittleEndian.Uint16(body[:2])), ListType: body[2], ActionIndex: binary.LittleEndian.Uint32(body[7:11])}
	r.ReservedValid = binary.LittleEndian.Uint32(body[3:7]) == 0 && binary.LittleEndian.Uint32(body[11:15]) == 0 && binary.LittleEndian.Uint32(body[15:19]) == 0
	return r, true
}

func buildCurrentQuestCouponResult(r currentQuestClearCouponRequest, success bool) []byte {
	var w packetWriter
	if success {
		w.writeByte(1)
	} else {
		w.writeByte(0)
		w.writeByte(19)
	}
	w.writeUint16(uint16(r.SourceSlotIndex))
	w.writeByte(r.ListType)
	if success {
		w.writeUint32(r.ActionIndex)
	} else {
		w.writeByte(byte(r.ActionIndex))
	}
	return w.bytes()
}

// Kept for the existing fatigue potion path; quest tickets use the native
// action-bearing result above.
func buildCurrentQuestClearCouponAck(slot int16, remaining int64) []byte {
	if remaining < 0 {
		remaining = 0
	}
	var writer packetWriter
	writer.writeByte(1)
	writer.writeUint16(uint16(slot))
	writer.writeUint16(0)
	writer.writeUint16(uint16(remaining))
	writer.writeUint16(0)
	writer.writeByte(1)
	return writer.bytes()
}

func (s *Service) logQuestClearCouponEvent(session *gameSession, name string, r currentQuestClearCouponRequest, extra ...any) {
	fields := []any{"conn_id", sessionConnID(session), "character_id", sessionSelectedCharacterID(session), "source_slot", r.SourceSlotIndex, "list_type", r.ListType, "action_index", r.ActionIndex}
	s.logGameEvent(session, name, append(fields, extra...)...)
}

func resolveCurrentQuestCoupon(catalog *pvfDungeonDropCatalog, itemID int64, action uint32) (dnfquest.ClearCoupon, error) {
	coupon := dnfquest.ClearCoupon{ItemID: itemID}
	if catalog == nil || catalog.source == nil || itemID <= 0 || itemID > 0xffffffff {
		return coupon, dnfquest.ErrCouponClearUnavailable
	}
	def, err := catalog.ResolveItem(uint32(itemID))
	if err != nil {
		return coupon, err
	}
	if def.Kind != dungeonDropItemStackable {
		return coupon, dnfquest.ErrCouponClearUnavailable
	}
	switch strings.ToLower(strings.TrimSpace(def.ActionType)) {
	case "[side quest clear]":
		// Current EXE parser 0x3adaed2 -> 180; registered at 0x24f8311,
		// handler 0x24ee6e0 jumps directly to the native op515 sender.
		if currentExternalQuestCouponDefinition(def) {
			// 外传券的现代动作族：与 `[quest clear]` 外传券共用同一套外传
			// 清理 planner。动作号只回显/记日志，授权来自背包实物 + PVF 券面。
			coupon.Kind = dnfquest.CouponExternalStory
			break
		}
		if action != currentModernSideQuestCouponActionIndex {
			return coupon, dnfquest.ErrCouponClearUnavailable
		}
		coupon.Kind = dnfquest.CouponSideQuests
	case "[quest clear coupon]":
		if action != 109 {
			return coupon, dnfquest.ErrCouponClearUnavailable
		}
		coupon.Kind = dnfquest.CouponSingleQuest
	case "[any quest clear]":
		if action != currentNamedQuestCouponActionIndex {
			return coupon, dnfquest.ErrCouponClearUnavailable
		}
		coupon.Kind = dnfquest.CouponNamedQuests
	case "[achievement quest clear]":
		if action != currentAchievementCouponActionIndex {
			return coupon, dnfquest.ErrCouponClearUnavailable
		}
		coupon.Kind = dnfquest.CouponAchievement
	case currentQuestClearCouponActionQuestClear:
		// `[quest clear]` 券族里有两类语义：
		//   - 10006087「任务完成券(Lv1~50)」：按 PVF 声明的任务等级区间清 epic；
		//   - 外传任务完成券（名称含「外传」）：清 `[grade] [side]` 外传任务；
		//   - 其余历史券：沿用既有支线完成口径（动作 77）。
		switch {
		case itemID == currentEpicLevelRangeCouponItemID:
			coupon.Kind = dnfquest.CouponEpicLevelRange
		case currentExternalQuestCouponDefinition(def):
			// 外传券的动作号在当前客户端没有直接取证（历史实现只认 77，
			// 不符就整单拒绝，这正是"外传券用了没反应"的服务端根因之一）。
			// 外传券授权改为"背包里确实是这张实券 + PVF 券面"，动作号
			// 仅用于回包回显与日志。
			coupon.Kind = dnfquest.CouponExternalStory
		default:
			if action != currentSideQuestCouponActionIndex {
				return coupon, dnfquest.ErrCouponClearUnavailable
			}
			coupon.Kind = dnfquest.CouponSideQuests
		}
	case currentQuestClearCouponActionGmQuestClear:
		// 「外传任务完成券」在 PVF 里改用 `[action type] [gm quest clear]`：这个
		// 动作族在当前客户端已实证会被派发成 op515 action=169（2026-11-22 正式服
		// 日志：10164630 主线完成券 source_slot=74 发出 action 169 并成功结算），
		// 而 `[quest clear]` 在本客户端右键不发任何请求。授权仍来自"背包里确实是
		// 这张实券 + PVF 券面"，语义按 name/explain 含「外传」判定走外传批量完成；
		// 普通 `[gm quest clear]` 主线券（如 10164630）行为完全不变。
		if currentExternalQuestCouponTextDefinition(def) {
			coupon.Kind = dnfquest.CouponExternalStory
			break
		}
		if action != currentQuestClearCouponActionIndex {
			return coupon, dnfquest.ErrCouponClearUnavailable
		}
		coupon.Kind = dnfquest.CouponMainStory
		coupon.CutoffLevel = 90
	case currentQuestClearCouponActionLevelClear:
		if action != currentQuestLevelClearActionIndex {
			return coupon, dnfquest.ErrCouponClearUnavailable
		}
		coupon.Kind = dnfquest.CouponMainStory
		coupon.CutoffLevel = 90
	case "[second awaken clear]":
		if action != currentSecondAwakeningCouponActionIndex {
			return coupon, dnfquest.ErrCouponClearUnavailable
		}
		coupon.Kind = dnfquest.CouponSecondAwakening
	case "[first awaken clear]":
		if action != currentFirstAwakeningCouponActionIndex {
			return coupon, dnfquest.ErrCouponClearUnavailable
		}
		coupon.Kind = dnfquest.CouponFirstAwakening
	default:
		return coupon, dnfquest.ErrCouponClearUnavailable
	}
	doc, err := parseDungeonCardPVFDocument(catalog.source, def.PVFPath)
	if err != nil {
		return coupon, err
	}
	minLevel, _ := doc.Int("minimum level")
	maxLevel, _ := doc.Int("maximum level")
	coupon.MinimumLevel = int(minLevel)
	coupon.MaximumLevel = int(maxLevel)
	if coupon.Kind == dnfquest.CouponFirstAwakening || coupon.Kind == dnfquest.CouponSecondAwakening {
		// 觉醒券的 [action type] 第二个整数 1 表示券面覆盖外传职业的“自觉/
		// 自我觉醒”（490008306/490008307）。不含外传的旧券没有这个参数。
		coupon.CoversExternalSelfAwakening = currentAwakeningCouponCoversExternal(doc)
	}
	if coupon.Kind == dnfquest.CouponEpicLevelRange {
		// 券的 [minimum level]/[maximum level] 同时承担两个含义：角色可用等级门禁，
		// 以及要清除的 `[level]` 下限区间（10006038 是 1~50，含两端）。
		if coupon.MaximumLevel < 1 || coupon.MaximumLevel > dnfquest.CouponEpicLevelRangeMaxLevel || coupon.MinimumLevel < 0 {
			return coupon, dnfquest.ErrCouponClearLevelInvalid
		}
		coupon.QuestLevelMin = coupon.MinimumLevel
		if coupon.QuestLevelMin < 1 {
			coupon.QuestLevelMin = 1
		}
		coupon.QuestLevelMax = coupon.MaximumLevel
	}
	if coupon.Kind == dnfquest.CouponNamedQuests {
		coupon.QuestIDs = append([]int64(nil), doc.Ints("action type")...)
		if len(coupon.QuestIDs) == 0 || len(coupon.QuestIDs) > 256 {
			return coupon, dnfquest.ErrCouponClearUnavailable
		}
		for _, id := range coupon.QuestIDs {
			if id <= 0 || id > 0xffff {
				return coupon, dnfquest.ErrCouponClearUnavailable
			}
		}
	}
	if strings.EqualFold(def.ActionType, currentQuestClearCouponActionLevelClear) {
		limits := doc.Ints("action type")
		if len(limits) != 1 || limits[0] <= 0 {
			return coupon, dnfquest.ErrCouponClearLevelInvalid
		}
		coupon.CutoffLevel = int(limits[0])
	}
	tags := doc.Texts("usable job")
	if len(tags) > 0 {
		all := false
		for _, tag := range tags {
			if strings.EqualFold(strings.TrimSpace(tag), "[all]") {
				all = true
			}
		}
		if !all {
			for job := 0; job <= jobmap.MaxID; job++ {
				for _, tag := range tags {
					if jobmap.MatchesQuestTag(tag, job) {
						coupon.Jobs = append(coupon.Jobs, job)
						break
					}
				}
			}
			if len(coupon.Jobs) == 0 {
				return coupon, dnfquest.ErrQuestNotAcceptable
			}
		}
	}
	if coupon.Kind == dnfquest.CouponSecondAwakening {
		return resolveSecondAwakeningCouponConditions(coupon, doc)
	}
	for _, place := range doc.Texts("action usable place") {
		if place != "[village]" && place != "[seria room]" {
			return coupon, dnfquest.ErrCouponClearUnavailable
		}
		coupon.Places = append(coupon.Places, place)
	}
	for _, section := range doc.Sections {
		if section.Name != "impossible contents" {
			continue
		}
		for _, token := range doc.Tokens[section.Start:section.End] {
			switch token.Value {
			case "hardcore mode":
				coupon.DisallowHardcore = true
			case "ban redeemitem", "gift":
			default:
				return coupon, dnfquest.ErrCouponClearUnavailable
			}
		}
	}
	return coupon, nil
}

func (s *Service) currentCouponPlaceAllowed(p *gameSession, coupon dnfquest.ClearCoupon) bool {
	if len(coupon.Places) == 0 {
		return true
	}
	p.townMu.Lock()
	position := p.townPositionSnapshot
	p.townMu.Unlock()
	area, known := s.townArea(int64(position.TownID), int64(position.AreaID))
	if !known || !position.PositionValid || area.MapPath == "" {
		return false
	}
	// 现场（2026-11-26 用户反馈"装备槽任务完成券用了没效果"）：10303917/10303918/
	// 10303919 的券面是 `[action usable place] [village]`。客户端把"城镇"（含
	// 赛丽亚房间）都算可用，只在副本里拦（客户端提示"该物品无法在地下城中使用 /
	// 城镇中可使用"），所以站在赛丽亚房间右击时 op515 照发；服务端旧实现把赛丽亚
	// 房间归一成 `[seria room]` 后与 `[village]` 互斥 → 拒绝 coupon_place_invalid：
	// 不回可见提示、不扣券、不写任务，表现正是"用了没效果"。
	// 真档语义按客户端取证修正：`[village]` 覆盖所有城镇（含赛丽亚房间）；
	// `[seria room]` 仍只允许在赛丽亚房间。两者都声明时取并集。
	allowed := make(map[string]bool, len(coupon.Places))
	for _, place := range coupon.Places {
		allowed[place] = true
	}
	if townMapPathLooksLikeSeria(area.MapPath) {
		return allowed["[seria room]"] || allowed["[village]"]
	}
	return allowed["[village]"]
}

func normalizeCurrentQuestCouponSource(held dnfrepo.ItemStack, definition dungeonDropItemDefinition, now time.Time) (dnfrepo.ItemStack, error) {
	// Renewal of a retired PVF date does not authorize overriding an explicit
	// per-instance GM deadline, even when the GM projection feature is disabled.
	if itemlock.IsLockedAt(held, now) || currentGMExpirationOverrideMarked(held.Extra) && currentDungeonDiscardStackExpired(held, now) {
		return held, dnfquest.ErrCouponClearUnavailable
	}
	projected, _ := applyCurrentPVFItemExpirationAt(held, definition, now)
	if currentDungeonDiscardStackExpired(projected, now) {
		return held, dnfquest.ErrCouponClearUnavailable
	}
	return projected, nil
}

func (s *Service) handleCurrentQuestClearCouponUse(session *gameSession, body []byte) (bool, error) {
	r, matched := decodeCurrentQuestClearCouponRequest(body)
	if !matched {
		// 「任务完成券(Lv1~50)」的动作号没有当前客户端动作表的直接取证，所以
		// 先按信封识别请求，再确认来源格确实放着这张实券后才认领；其它未知动作
		// 继续落到后面的匿名路由，不改变既有行为。
		shape, shapeOK := decodeCurrentQuestClearCouponShape(body)
		if !shapeOK || !shape.ReservedValid || shape.ListType != dnfrepo.MainInventoryListType || shape.SourceSlotIndex < 0 {
			return false, nil
		}
		if session == nil || session.selectedCharacterID == 0 {
			return false, nil
		}
		repositories, ok := s.repositoryGroup()
		if !ok || repositories.Inventory == nil {
			return false, nil
		}
		ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
		id := strconv.Itoa(int(session.selectedCharacterID))
		inv, found, err := repositories.Inventory.Load(ctx, id)
		cancel()
		if err != nil || !found || inv.CharacterID != id {
			return false, nil
		}
		stack, found := inv.Slots[currentCeraShopInventorySlotKey(shape.ListType, shape.SourceSlotIndex)]
		if !found || stack.ItemID <= 0 {
			return false, nil
		}
		recognized := stack.ItemID == currentEpicLevelRangeCouponItemID
		if !recognized {
			// 外传券的动作号没有当前客户端动作表的直接取证：按"来源格确实是
			// 一张外传任务完成券实券"认领信封。授权仍由 resolveCurrentQuestCoupon
			// 的 PVF 判定 + 角色等级 + 实物消耗决定。
			itemCatalog, itemErr := s.currentPVFItemCatalog()
			if itemErr != nil {
				return false, nil
			}
			if stackDefinition, definitionErr := itemCatalog.ResolveItem(uint32(stack.ItemID)); definitionErr == nil &&
				currentExternalQuestCouponDefinition(stackDefinition) {
				recognized = true
			}
		}
		if !recognized {
			return false, nil
		}
		r, matched = shape, true
	}
	if r.ActionIndex == currentSecondAwakeningCouponActionIndex {
		return s.handleCurrentSecondAwakeningCoupon(session, r)
	}
	if session == nil || session.selectedCharacterID == 0 {
		return true, nil
	}
	// epicNotice 只在本次请求确实是「任务完成券(Lv1~50)」时非空：成功提示在
	// commit 之后发，失败提示按具体原因发中文系统消息（聊天框系统文字帧）。
	var epicNotice string
	reject := func(reason string, err error) (bool, error) {
		s.logQuestClearCouponEvent(session, "game-quest-clear-coupon-blocked", r, "reason", reason, "error", err)
		if sendErr := s.sendGameUpperRawClass(session, uint16(dnfenum.CmdPacketUseStackableAction), buildCurrentQuestCouponResult(r, false), dnfproto.DefaultChannelClassification); sendErr != nil {
			return true, sendErr
		}
		if epicNotice != "" {
			if noticeErr := s.sendCurrentSystemChatText(session, epicNotice); noticeErr != nil {
				return true, noticeErr
			}
		}
		return true, nil
	}
	if !r.ReservedValid || r.ListType != dnfrepo.MainInventoryListType || r.SourceSlotIndex < 0 || sessionHasActiveDungeonRuntime(session) {
		return reject("request_invalid", nil)
	}
	repositories, ok := s.repositoryGroup()
	if !ok || repositories.CharacterSettlement == nil || repositories.Inventory == nil {
		return reject("repository_unavailable", nil)
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	id := strconv.Itoa(int(session.selectedCharacterID))
	inv, found, err := repositories.Inventory.Load(ctx, id)
	if err != nil || !found || inv.CharacterID != id {
		return reject("inventory_unavailable", err)
	}
	stack, found := inv.Slots[currentCeraShopInventorySlotKey(r.ListType, r.SourceSlotIndex)]
	if !found || stack.Count <= 0 {
		return reject("source_missing", nil)
	}
	catalog, err := s.currentPVFItemCatalog()
	if err != nil {
		return reject("pvf_unavailable", err)
	}
	coupon, err := resolveCurrentQuestCoupon(catalog, stack.ItemID, r.ActionIndex)
	if err != nil {
		return reject("coupon_invalid", err)
	}
	if coupon.Kind == dnfquest.CouponEpicLevelRange {
		epicNotice = fmt.Sprintf("任务完成券使用失败：角色等级需在 Lv%d~Lv%d 之间", coupon.MinimumLevel, coupon.MaximumLevel)
	}
	if !s.currentCouponPlaceAllowed(session, coupon) {
		return reject("coupon_place_invalid", nil)
	}
	quests, err := s.loadQuestCatalog(ctx)
	if err != nil {
		return reject("quest_catalog_unavailable", err)
	}
	input := dnfquest.UseClearCouponInput{AccountID: s.accountIDForSession(session), CharacterID: id, Slot: r.SourceSlotIndex, Coupon: coupon, Now: s.gameplayNow(), AllocateItem: currentQuestFinishItemAllocator(catalog)}
	definition, err := catalog.ResolveItem(uint32(stack.ItemID))
	if err != nil {
		return reject("item_definition_missing", err)
	}
	input.NormalizeSource = func(held dnfrepo.ItemStack) (dnfrepo.ItemStack, error) {
		return normalizeCurrentQuestCouponSource(held, definition, input.Now)
	}
	if coupon.Kind == dnfquest.CouponFirstAwakening {
		input.Profiles, input.Skills, err = s.currentProfessionResources(ctx)
		if err != nil {
			return reject("profession_unavailable", err)
		}
	}
	owner, err := dnfquest.NewOwner(repositories)
	if err != nil {
		return reject("owner_unavailable", err)
	}
	result, err := owner.UseClearCoupon(ctx, quests, input)
	if err != nil {
		if coupon.Kind == dnfquest.CouponEpicLevelRange {
			if errors.Is(err, dnfquest.ErrCouponClearLevelInvalid) {
				epicNotice = fmt.Sprintf("任务完成券使用失败：角色等级需在 Lv%d~Lv%d 之间", coupon.MinimumLevel, coupon.MaximumLevel)
			} else {
				epicNotice = "任务完成券使用失败：任务结算被拒绝"
			}
		}
		if coupon.Kind == dnfquest.CouponExternalStory {
			epicNotice = "外传任务完成券使用失败：任务结算被拒绝"
		}
		return reject("commit_rejected", err)
	}
	if !result.Changed {
		if coupon.Kind == dnfquest.CouponEpicLevelRange {
			epicNotice = "任务完成券：没有可完成的任务"
		}
		if coupon.Kind == dnfquest.CouponExternalStory {
			epicNotice = "外传任务完成券：没有可完成的外传任务"
		}
		s.logQuestClearCouponEvent(session, "game-quest-clear-coupon-no-safe-work", r, "blocked_question_ids", int64ListText(result.BlockedQuestionIDs), "damaged_question_ids", int64ListText(result.DamagedQuestionIDs))
		return reject("nothing_to_complete", nil)
	}
	s.logQuestClearCouponEvent(session, "game-quest-clear-coupon-question-guards", r, "blocked_question_ids", int64ListText(result.BlockedQuestionIDs), "damaged_question_ids", int64ListText(result.DamagedQuestionIDs))
	s.logQuestClearCouponEvent(session, "game-quest-clear-coupon-committed", r, "item_id", stack.ItemID, "cutoff_level", result.CutoffLevel, "quest_level_min", coupon.QuestLevelMin, "quest_level_max", coupon.QuestLevelMax, "completed_quest_ids", int64ListText(result.ChangedQuestIDs), "awakened", result.Awakened, "remaining", result.Remaining, "reward_granted", false)
	if coupon.Kind == dnfquest.CouponExternalStory {
		// 外传券专用审计行（现场排查口径）：itemId/scope/cutoff/completed ids 四件套。
		s.logQuestClearCouponEvent(session, "quest-coupon-external-clear", r,
			"item_id", stack.ItemID,
			"scope", "external_story_sweep",
			"cutoff_level", result.CutoffLevel,
			"completed_quest_ids", int64ListText(result.ChangedQuestIDs),
			"blocked_question_ids", int64ListText(result.BlockedQuestionIDs),
			"remaining", result.Remaining,
			"reward_granted", false)
	}
	if err := s.sendGameUpperRawClass(session, uint16(dnfenum.CmdPacketUseStackableAction), buildCurrentQuestCouponResult(r, true), dnfproto.DefaultChannelClassification); err != nil {
		return true, err
	}
	refreshes := []alignedcmd.ItemSlotRefresh{{ListType: r.ListType, SlotIndex: r.SourceSlotIndex}}
	for _, item := range result.Items {
		refreshes = append(refreshes, alignedcmd.ItemSlotRefresh{ListType: dnfrepo.MainInventoryListType, SlotIndex: int16(item.SlotIndex)})
	}
	if err := s.sendSelectedIncrementalItemSlotRefreshes(session, "quest_coupon_committed", refreshes); err != nil {
		return true, err
	}
	if coupon.Kind == dnfquest.CouponEpicLevelRange {
		if err := s.sendCurrentSystemChatText(session, fmt.Sprintf("已使用任务完成券：完成 %d 个任务", len(result.ChangedQuestIDs))); err != nil {
			return true, err
		}
	}
	if coupon.Kind == dnfquest.CouponExternalStory {
		if err := s.sendCurrentSystemChatText(session, fmt.Sprintf("已使用外传任务完成券：完成 %d 个外传任务", len(result.ChangedQuestIDs))); err != nil {
			return true, err
		}
	}
	if result.Awakened {
		if err := s.sendCurrentAwakeningCouponSnapshots(ctx, session, result); err != nil {
			return true, err
		}
	}
	if result.SlotsExpanded {
		if err := s.sendCurrentFinishQuestSlotExpansionMode1Snapshot(session, dnfquest.FinishCommitResult{AtomicCommitted: true, HasSlotExpansion: true, CharacterID: id, PostCommitCharacter: result.Character}); err != nil {
			return true, err
		}
	}
	return true, s.sendCommittedStorySweepSnapshots(session, result.Character, result.Quests,
		result.ChangedQuestIDs, "quest_coupon")
}

func (s *Service) sendCurrentAwakeningCouponSnapshots(ctx context.Context, session *gameSession, result dnfquest.UseClearCouponResult) error {
	// Ticket ACK does not have op34's profession actor rebuild. Refresh actual
	// town actor state through native mode0, then its points and skill layout.
	body := s.buildCurrentSceneObjectListBodyForSessionInContext(ctx, session, session.selectedCharacterID, result.Character.Name, result.Character, true, currentConnectionTownActorOwnerContext(session))
	if len(body) == 0 {
		return fmt.Errorf("awakening coupon actor projection unavailable")
	}
	if err := s.sendGameUpperRawClass(session, uint16(dnfenum.CmdPacketSetUDPIPPort), body, 0); err != nil {
		return err
	}
	state := buildCurrentFinishLoadingCharacterStateBody(result.Character, result.Skill.Points)
	if len(state) != currentFinishLoadingCharacterStateBodySize {
		return errCurrentFinishQuestAckShape
	}
	if err := s.sendGameUpperRawClass(session, currentDungeonCharacterStateMsgID, state, 0); err != nil {
		return err
	}
	repositories, _ := s.repositoryGroup()
	commands := s.loadSkillCommandProjection(ctx, repositories, result.Skill.CharacterID)
	skillBody, _, err := buildCurrentSceneSkillInfoBody(result.Skill, result.Skill.Layouts[currentSkillInfoTreeIndex], commands)
	if err != nil {
		return err
	}
	return s.sendGameUpperRawClass(session, currentSkillInfoMsgID, skillBody, 0)
}

// handleCurrentQuestClearCouponDebugCommand 只**观察** op176 里的完成券调试命令行。
//
// 客户端右键完成券时会先补发 `//lvclear <N>`。这条 opcode 是通用的 GM 调试命令行
// 通道：任何一个改过的客户端都能直接发它。把它当成"清任务"的授权会变成一个无需
// 消耗道具就能清主线任务的后门，所以这里只解析并记日志，不执行任何写操作——
// 真正的授权来自 op515 action 169/179 + 运行时 PVF 的券族判定 + 背包里的实物。
func (s *Service) handleCurrentQuestClearCouponDebugCommand(session *gameSession, body []byte) (bool, error) {
	command, ok := decodeCurrentQuestClearCouponDebugCommand(body)
	if !ok {
		return false, nil
	}
	fields := []any{
		"conn_id", sessionConnID(session),
		"character_id", sessionSelectedCharacterID(session),
		"msg_id", uint16(dnfenum.CmdPacketGmdebugCommand),
		"command", command,
		"quest_mutation", "none",
		"item_mutation", "none",
		"note", "op176 is a generic client-authored debug console; the coupon authority is op515 action 169/179 plus the runtime-PVF coupon family and the physical item",
	}
	if level, matched := parseCurrentQuestClearCouponDebugCommand(command); matched {
		fields = append(fields,
			"command_family", currentQuestClearCouponDebugCommand,
			"requested_level", level)
	}
	s.logGameEvent(session, "game-quest-clear-coupon-debug-command-observed", fields...)
	return true, nil
}

// decodeCurrentQuestClearCouponDebugCommand 解析 op176 体：u32 长度 + ASCII 文本。
func decodeCurrentQuestClearCouponDebugCommand(body []byte) (string, bool) {
	if len(body) < 4 {
		return "", false
	}
	length := int(binary.LittleEndian.Uint32(body[0:4]))
	if length <= 0 || length != len(body)-4 {
		return "", false
	}
	command := strings.TrimSpace(string(body[4:]))
	if command == "" {
		return "", false
	}
	return command, true
}

// parseCurrentQuestClearCouponDebugCommand 识别 `//lvclear <N>` 并返回 N。
func parseCurrentQuestClearCouponDebugCommand(command string) (int, bool) {
	fields := strings.Fields(strings.ToLower(strings.TrimSpace(command)))
	if len(fields) != 2 || fields[0] != currentQuestClearCouponDebugCommand {
		return 0, false
	}
	level, err := strconv.Atoi(fields[1])
	if err != nil || level <= 0 {
		return 0, false
	}
	return level, true
}

func int64ListText(values []int64) string {
	if len(values) == 0 {
		return ""
	}
	parts := make([]string, 0, len(values))
	for _, value := range values {
		parts = append(parts, strconv.FormatInt(value, 10))
	}
	return strings.Join(parts, ",")
}
