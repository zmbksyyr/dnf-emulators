package dnfbridge

// 内辅 v1.0.0.9 的「出售」「分解」预览→确认（规格 §3 / §4）。
//
// 两条命令的骨架完全一致，因此共用同一组基础设施（assist_utility_state.go）：
//
//	sell preview <品级列表> [--max N]   只读；回 @A1{t:sell,ph:preview,snap,...}
//	sell commit  <snap> --req <id>      复核后执行真实出售事务
//	disjoint preview <品级列表> [--max N]
//	disjoint commit  <snap> --req <id>  执行既有批量分解事务
//
// 安全边界：
//   - 内辅接口先校验登录和所选角色，出售与分解按本人背包预览后确认。
//   - snapshot 一律一次性、120 秒；commit 取出即删，失败也必须重新预览。
//   - 品级解析复用 gmParseDisjointGrades（与 //pick / 旧 //disjoint 同一个函数）。
//   - 出售走与 NPC 出售**同一套**定价与资产事务（dnfnpcshop.Owner + PVF value），
//     只是把逐件提交合并成一次事务，避免"卖到一半失败"。

import (
	"context"
	"encoding/hex"
	"errors"
	"fmt"
	"math"
	"sort"
	"strconv"
	"strings"

	"longheng.io/server/internal/modules/dnf/dnfenum"
	dnfnpcshop "longheng.io/server/internal/modules/dnf/npcshop"
	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

// errAssistSellPlanStale 是"提交前复核发现背包与 snap 不一致"的哨兵错误。
var errAssistSellPlanStale = errors.New("assist sell plan is stale")

// assistUtilitySubcommand 识别 `preview` / `commit` 子命令（只看第一个参数）。
//
// 只看第一个参数是硬要求：`//disjoint 稀有` 必须继续走旧路径，不能被当成子命令。
func assistUtilitySubcommand(args []string) (string, []string, bool) {
	if len(args) == 0 {
		return "", nil, false
	}
	head := strings.ToLower(strings.TrimSpace(args[0]))
	switch head {
	case "preview", "commit":
		return head, args[1:], true
	default:
		return "", nil, false
	}
}

// assistParseUtilityArgs 从 preview 参数里挑出品级 token 与 --max。
func assistParseUtilityArgs(args []string) ([]string, int, error) {
	grades := make([]string, 0, len(args))
	max := 0
	for index := 0; index < len(args); index++ {
		arg := args[index]
		switch {
		case arg == "--max":
			if index+1 >= len(args) {
				return nil, 0, fmt.Errorf("--max 缺少件数")
			}
			index++
			value, err := strconv.Atoi(strings.TrimSpace(args[index]))
			if err != nil || value <= 0 {
				return nil, 0, fmt.Errorf("--max 必须是正整数")
			}
			max = value
		case strings.HasPrefix(arg, "--max="):
			value, err := strconv.Atoi(strings.TrimSpace(strings.TrimPrefix(arg, "--max=")))
			if err != nil || value <= 0 {
				return nil, 0, fmt.Errorf("--max 必须是正整数")
			}
			max = value
		default:
			grades = append(grades, arg)
		}
	}
	return grades, max, nil
}

// assistParseCommitArgs 解析 `<snap> --req <id>`。
func assistParseCommitArgs(args []string) (snap string, req string, err error) {
	for index := 0; index < len(args); index++ {
		arg := args[index]
		switch {
		case arg == "--req":
			if index+1 >= len(args) {
				return "", "", errAssistPickRequestInvalid
			}
			index++
			req = strings.TrimSpace(args[index])
		case strings.HasPrefix(arg, "--req="):
			req = strings.TrimSpace(strings.TrimPrefix(arg, "--req="))
		default:
			if snap != "" {
				return "", "", fmt.Errorf("用法：commit <snap> --req <id>")
			}
			snap = strings.TrimSpace(arg)
		}
	}
	if !assistValidRequestID(req) {
		return "", "", errAssistPickRequestInvalid
	}
	if len(snap) != 40 {
		return "", "", fmt.Errorf("snap 无效（应为 40 位 hex）")
	}
	if _, decodeErr := hex.DecodeString(snap); decodeErr != nil {
		return "", "", fmt.Errorf("snap 无效（应为 40 位 hex）")
	}
	return snap, req, nil
}

// assistUtilityLimit 修正单次件数上限：缺省用 env，且不得超过 env 上限与硬顶。
func assistUtilityLimit(requested int) int {
	limit := assistFlags().UtilityMax
	if requested > 0 && requested < limit {
		limit = requested
	}
	if limit > assistUtilityHardMax {
		limit = assistUtilityHardMax
	}
	if limit < 1 {
		limit = 1
	}
	return limit
}

// ============================ 出售 ==========================================

// assistSellCandidateSet 是一次出售候选扫描的结果。
type assistSellCandidateSet struct {
	Entries []assistSellEntry
	// Skipped 是"装备但品级不在勾选集合内"的件数。
	Skipped int
	// Excluded 是其它被排除的件数（账号共享槽/锁定/非装备/不可出售/无正价格）。
	Excluded int
}

// assistSellCandidates 读取主背包 list 0，挑出可出售装备：
//
//	kind=equipment + 非账号共享槽 + 未锁(SortLockExtraKey!=1 且 itemlock 未锁)
//	+ 品级在勾选集合内 + PVF 能给出正出售价（与 NPC 出售同一函数）
//
// 价格口径与 NPC 出售完全一致：resolveCurrentNPCShopPricing 的 SellGold
// （装备 = PVF `[value]` × 定价表 `[rate]`‰，含 `[sale npc index]` 限制校验）。
// 任何一条无法证明"卖得掉且有正价格"的槽位都只计入 Excluded，绝不出现在预览里
// （预览说什么，commit 就必须做什么）。
func (s *Service) assistSellCandidates(session *gameSession, selected map[int64]bool, max int) (assistSellCandidateSet, error) {
	var out assistSellCandidateSet
	repositories, ok := s.repositoryGroup()
	if !ok || repositories.CharacterItems == nil {
		return out, errors.New("背包仓储不可用")
	}
	catalog, err := s.currentPVFItemCatalog()
	if err != nil {
		return out, fmt.Errorf("PVF 物品目录不可用: %w", err)
	}
	shop, err := s.currentNPCShopCatalog()
	if err != nil {
		return out, fmt.Errorf("PVF 商店目录不可用: %w", err)
	}
	characterID := strconv.Itoa(int(selectedCharacterID(session)))
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	var record dnfrepo.InventoryRecord
	var found bool
	if err := repositories.CharacterItems.WithinCharacterItems(ctx, characterID, func(inventory dnfrepo.InventoryRepository, _ dnfrepo.EquipmentRepository) error {
		loaded, loadedFound, loadErr := inventory.Load(ctx, characterID)
		if loadErr != nil {
			return loadErr
		}
		record, found = loaded, loadedFound
		return nil
	}); err != nil {
		return out, fmt.Errorf("读取背包失败: %w", err)
	}
	if !found {
		return out, errors.New("背包记录不存在")
	}
	slots := make([]int16, 0, len(record.Slots))
	for key := range record.Slots {
		listText, slotText, cut := strings.Cut(key, ":")
		if !cut || listText != "0" {
			continue
		}
		slot64, parseErr := strconv.ParseInt(slotText, 10, 16)
		if parseErr != nil || slot64 <= 0 || slot64 > math.MaxInt16 {
			continue
		}
		slots = append(slots, int16(slot64))
	}
	sort.Slice(slots, func(i, j int) bool { return slots[i] < slots[j] })
	for _, slot := range slots {
		stack := record.Slots[currentCeraShopInventorySlotKey(dnfrepo.MainInventoryListType, slot)]
		if stack.Count <= 0 {
			continue
		}
		if dnfrepo.IsAccountSharedInventorySlot(dnfrepo.MainInventoryListType, slot) {
			// 账号共享槽（晶体/灵魂仓库）不是角色背包，内辅批量出售一律不碰。
			continue
		}
		if strings.TrimSpace(stack.Extra[dnfrepo.SortLockExtraKey]) == "1" || currentNPCShopItemLocked(stack) {
			out.Excluded++
			continue
		}
		if stack.ItemID <= 0 || stack.ItemID > math.MaxUint32 {
			out.Excluded++
			continue
		}
		definition, resolveErr := catalog.ResolveItem(uint32(stack.ItemID))
		if resolveErr != nil {
			// PVF 解析不到的道具无法证明品级/种类，一律不卖。
			out.Excluded++
			continue
		}
		if definition.Kind != dungeonDropItemEquipment {
			out.Excluded++
			continue
		}
		if !selected[definition.Rarity] {
			out.Skipped++
			continue
		}
		pricing, priceErr := resolveCurrentNPCShopPricing(shop, catalog, uint32(stack.ItemID))
		if priceErr != nil || pricing.SellGold <= 0 {
			out.Excluded++
			continue
		}
		// `[sale npc index]` 限定的道具必须有对应 NPC 才卖得掉；内辅没有 NPC 上下文，
		// 因此与 NPC 出售（actor=0）保持同一判据：卖不掉就不进候选。
		if contextErr := validateCurrentNPCShopSaleContext(shop, pricing, 0); contextErr != nil {
			out.Excluded++
			continue
		}
		out.Entries = append(out.Entries, assistSellEntry{
			Slot:   slot,
			ItemID: uint32(stack.ItemID),
			Count:  stack.Count,
			Rarity: definition.Rarity,
			Price:  pricing.SellGold,
			Name:   definition.Name,
		})
		if max > 0 && len(out.Entries) >= max {
			break
		}
	}
	return out, nil
}

// gmAssistSell 是 `sell` 命令入口。
func (s *Service) gmAssistSell(session *gameSession, args []string) string {
	sub, rest, ok := assistUtilitySubcommand(args)
	if !ok {
		return assistErrReply(assistErrBadArgs, "用法：sell preview <品级列表> [--max N] / sell commit <snap> --req <id>")
	}
	if sub == "preview" {
		return s.assistSellPreview(session, rest)
	}
	return s.assistSellCommitCommand(session, rest)
}

// assistSellPreview 生成出售预览（只读：不扣背包、不发金币）。
func (s *Service) assistSellPreview(session *gameSession, args []string) string {
	grades, requested, err := assistParseUtilityArgs(args)
	if err != nil {
		return assistErrReply(assistErrBadArgs, err.Error())
	}
	selected, order, gradesText := gmParseDisjointGrades(grades)
	if len(selected) == 0 {
		return assistErrReply(assistErrBadArgs, "请先选择品级（例：sell preview 稀有,神器）")
	}
	limit := assistUtilityLimit(requested)
	candidates, err := s.assistSellCandidates(session, selected, limit)
	if err != nil {
		return assistErrReply(assistErrBusy, fmt.Sprintf("出售预览失败：%v", err))
	}
	if len(candidates.Entries) == 0 {
		return assistErrReply(assistErrNoGrades, fmt.Sprintf("没有符合品级（%s）且可出售的装备", gradesText))
	}
	gold := int64(0)
	items := make([]assistSellItem, 0, len(candidates.Entries))
	for _, entry := range candidates.Entries {
		if entry.Count <= 0 || entry.Price > math.MaxInt64/entry.Count {
			return assistErrReply(assistErrBadArgs, "道具价格溢出，已取消")
		}
		gold += entry.Price * entry.Count
		items = append(items, assistSellItem{
			Slot:   entry.Slot,
			ID:     entry.ItemID,
			Rarity: entry.Rarity,
			Name:   entry.Name,
			Price:  entry.Price,
		})
	}
	characterID := selectedCharacterID(session)
	count := len(candidates.Entries)
	snap := assistSellSnapID(characterID, candidates.Entries, count, gold)
	assistPlans.save(snap, assistSavedPlan{
		Kind:        assistPlanKindSell,
		CharacterID: characterID,
		Count:       count,
		Gold:        gold,
		Sell:        candidates.Entries,
	})
	s.gmEvent(session, "game-assist-sell-preview",
		"char_id", characterID,
		"count", count,
		"gold", gold,
		"filter", gradesText,
		"skipped_grade", candidates.Skipped,
		"excluded", candidates.Excluded,
		"snap", snap)
	return assistReplyJSON(assistSellPreviewReply{
		T:      "sell",
		Ph:     "preview",
		Snap:   snap,
		Count:  count,
		Gold:   gold,
		Grades: order,
		Items:  items,
		Out:    fmt.Sprintf("将出售 %d 件，预计 +%d 金币", count, gold),
	})
}

// assistSellCommitCommand 执行 `sell commit <snap> --req <id>`。
func (s *Service) assistSellCommitCommand(session *gameSession, args []string) string {
	snap, req, err := assistParseCommitArgs(args)
	if err != nil {
		return assistErrReply(assistErrBadArgs, err.Error())
	}
	characterID := selectedCharacterID(session)
	key := assistRequestKey(characterID, "sell", req)
	return assistReplies.do(key, func() (string, bool) {
		plan, ok := assistPlans.claim(snap, assistPlanKindSell, characterID)
		if !ok {
			return assistErrReply(assistErrStale, "预览已过期或不属于当前角色，请重新预览"), false
		}
		count, gold, commitErr := s.assistSellCommit(session, plan)
		if commitErr != nil {
			switch {
			case errors.Is(commitErr, errAssistSellPlanStale):
				return assistErrReply(assistErrStale, "背包已变化，请重新预览后再出售"), false
			case errors.Is(commitErr, errCurrentNPCShopGoldOverflow):
				return assistErrReply(assistErrFull, "金币已达上限，无法继续出售"), false
			default:
				return assistErrReply(assistErrBusy, fmt.Sprintf("出售失败：%v", commitErr)), false
			}
		}
		return assistReplyJSON(assistSellCommitReply{
			T:     "sell",
			Ph:    "commit",
			OK:    true,
			Req:   req,
			Count: count,
			Gold:  gold,
			Out:   fmt.Sprintf("已出售 %d 件，获得 %d 金币", count, gold),
		}), true
	})
}

// assistSellCommit 执行真实出售事务（与 NPC 出售同一个 owner / 定价 / 金币字段）。
//
// 所有槽位在**一个** dnfnpcshop 事务里复核并删除、金币一次性入账：任何一条
// (槽位/道具/数量/锁/价格) 与预览不符就整笔回滚并回 stale，绝不部分出售。
func (s *Service) assistSellCommit(session *gameSession, plan assistSavedPlan) (int, int64, error) {
	if len(plan.Sell) == 0 {
		return 0, 0, errAssistSellPlanStale
	}
	accountID, characterID, _, owner, err := s.currentNPCShopMutationOwner(session)
	if err != nil {
		return 0, 0, err
	}
	shop, err := s.currentNPCShopCatalog()
	if err != nil {
		return 0, 0, err
	}
	catalog, err := s.currentPVFItemCatalog()
	if err != nil {
		return 0, 0, err
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	var sold int
	var gold int64
	var updates []currentItemListEntry
	err = owner.Mutate(ctx, dnfnpcshop.Command{
		AccountID:   accountID,
		CharacterID: characterID,
		Project: func(assets *dnfnpcshop.Assets) (dnfnpcshop.Changes, error) {
			character := assets.Character
			inventory := assets.Inventory
			if character == nil || character.Stats == nil || inventory == nil {
				return dnfnpcshop.Changes{}, errCurrentNPCShopOwnerUnavailable
			}
			goldBefore := character.Stats["gold"]
			if goldBefore < 0 || goldBefore > math.MaxInt32 {
				return dnfnpcshop.Changes{}, errCurrentNPCShopGoldOverflow
			}
			total := int64(0)
			for _, entry := range plan.Sell {
				key := currentCeraShopInventorySlotKey(dnfrepo.MainInventoryListType, entry.Slot)
				stack, found := inventory.Slots[key]
				if !found || stack.Count <= 0 || stack.ItemID != int64(entry.ItemID) || stack.Count != entry.Count {
					return dnfnpcshop.Changes{}, errAssistSellPlanStale
				}
				if strings.TrimSpace(stack.Extra[dnfrepo.SortLockExtraKey]) == "1" || currentNPCShopItemLocked(stack) {
					return dnfnpcshop.Changes{}, errAssistSellPlanStale
				}
				pricing, priceErr := resolveCurrentNPCShopPricing(shop, catalog, entry.ItemID)
				if priceErr != nil {
					return dnfnpcshop.Changes{}, priceErr
				}
				if pricing.Definition.Kind != dungeonDropItemEquipment || pricing.SellGold <= 0 || pricing.SellGold != entry.Price {
					return dnfnpcshop.Changes{}, errAssistSellPlanStale
				}
				if contextErr := validateCurrentNPCShopSaleContext(shop, pricing, 0); contextErr != nil {
					return dnfnpcshop.Changes{}, errAssistSellPlanStale
				}
				if entry.Price > math.MaxInt64/entry.Count || total > math.MaxInt64-entry.Price*entry.Count {
					return dnfnpcshop.Changes{}, errCurrentNPCShopGoldOverflow
				}
				total += entry.Price * entry.Count
			}
			if total <= 0 || total > math.MaxInt32-goldBefore {
				return dnfnpcshop.Changes{}, errCurrentNPCShopGoldOverflow
			}
			goldAfter := goldBefore + total
			character.Stats["gold"] = goldAfter
			rows := make([]currentItemListEntry, 0, len(plan.Sell)+1)
			rows = append(rows, currentGoldWalletItemListEntry(goldAfter))
			for _, entry := range plan.Sell {
				delete(inventory.Slots, currentCeraShopInventorySlotKey(dnfrepo.MainInventoryListType, entry.Slot))
				var row currentItemListEntry
				row.patchCore(entry.Slot, math.MaxUint32, 0)
				rows = append(rows, row)
			}
			sortCurrentItemListEntries(rows)
			updates = rows
			sold = len(plan.Sell)
			gold = total
			return dnfnpcshop.Changes{Character: true, Inventory: true}, nil
		},
	})
	if err != nil {
		if errors.Is(err, errAssistSellPlanStale) {
			return 0, 0, errAssistSellPlanStale
		}
		return 0, 0, currentNPCShopMutationError(err)
	}
	if len(updates) > 0 {
		if sendErr := s.sendGameUpperRawClass(
			session,
			uint16(dnfenum.CmdPacketWalkoutPartyMember),
			buildCurrentItemUpdateBody(dnfrepo.MainInventoryListType, updates),
			0,
		); sendErr != nil {
			// 事务已提交（金币与背包是权威状态），刷新包失败只记日志，不能让客户端
			// 误以为"没卖成功"再卖一次。
			s.logWarn("dnfbridge assist sell refresh failed",
				"char_id", selectedCharacterID(session), "error", sendErr)
		}
	}
	s.gmEvent(session, "game-assist-sell-committed",
		"char_id", selectedCharacterID(session),
		"count", sold,
		"gold", gold,
		"detail_slots", assistSellSlotListText(plan.Sell))
	return sold, gold, nil
}

// assistSellSlotListText 把出售候选槽位拼成审计日志用的稳定字符串。
func assistSellSlotListText(entries []assistSellEntry) string {
	parts := make([]string, 0, len(entries))
	for _, entry := range entries {
		parts = append(parts, fmt.Sprintf("%d:%d:%d", entry.Slot, entry.ItemID, entry.Count))
	}
	return strings.Join(parts, ",")
}

// ============================ 分解 ==========================================

// assistDisjointBatchExec 是批量分解事务的可注入执行体（nil = 生产实现
// handleCurrentDisjointBatchRequest）。单测用它确认 commit 只执行一次、且请求体与
// 旧 //disjoint 逐字节一致（不重复实现一套分解事务）。
var assistDisjointBatchExec func(s *Service, session *gameSession, body []byte) error

// assistExecuteDisjointBatch 调用注入的执行体或生产实现。
func assistExecuteDisjointBatch(s *Service, session *gameSession, body []byte) error {
	if assistDisjointBatchExec != nil {
		return assistDisjointBatchExec(s, session, body)
	}
	return s.handleCurrentDisjointBatchRequest(session, body)
}

// gmAssistDisjointUtility 处理 `disjoint preview|commit`。
func (s *Service) gmAssistDisjointUtility(session *gameSession, sub string, args []string) string {
	switch sub {
	case "preview":
		return s.assistDisjointPreview(session, args)
	case "commit":
		return s.assistDisjointCommitCommand(session, args)
	}
	return assistErrReply(assistErrBadArgs, "用法：disjoint preview <品级列表> [--max N] / disjoint commit <snap> --req <id>")
}

// assistDisjointPreview 生成分解预览（只读，候选复用 gmDisjointCandidates）。
func (s *Service) assistDisjointPreview(session *gameSession, args []string) string {
	grades, requested, err := assistParseUtilityArgs(args)
	if err != nil {
		return assistErrReply(assistErrBadArgs, err.Error())
	}
	selected, order, gradesText := gmParseDisjointGrades(grades)
	if len(selected) == 0 {
		return assistErrReply(assistErrBadArgs, "请先选择品级（例：disjoint preview 稀有,神器）")
	}
	limit := assistUtilityLimit(requested)
	if limit > gmDisjointMaxItems {
		// 批量分解请求体的件数上限（u8 件数 + 主背包槽位表）比出售更紧，
		// 预览必须在同一口径上截断，否则 commit 会送出一个畸形请求。
		limit = gmDisjointMaxItems
	}
	slots, rarityOf, skipped, err := s.gmDisjointCandidates(session, selected)
	if err != nil {
		return assistErrReply(assistErrBusy, fmt.Sprintf("分解预览失败：%v", err))
	}
	if len(slots) > limit {
		slots = slots[:limit]
	}
	if len(slots) == 0 {
		return assistErrReply(assistErrNoGrades, fmt.Sprintf("没有符合品级（%s）且可分解的装备", gradesText))
	}
	byRarity := make(map[int64]int, len(order))
	for _, slot := range slots {
		byRarity[rarityOf[slot]]++
	}
	characterID := selectedCharacterID(session)
	snap := assistDisjointSnapID(characterID, slots, len(slots))
	assistPlans.save(snap, assistSavedPlan{
		Kind:        assistPlanKindDisjoint,
		CharacterID: characterID,
		Count:       len(slots),
		Slots:       append([]int16(nil), slots...),
		ByRarity:    byRarity,
	})
	s.gmEvent(session, "game-assist-disjoint-preview",
		"char_id", characterID,
		"count", len(slots),
		"filter", gradesText,
		"skipped", skipped,
		"slots", slotListText(slots),
		"snap", snap)
	return assistReplyJSON(assistDisjointPreviewReply{
		T:        "disjoint",
		Ph:       "preview",
		Snap:     snap,
		Count:    len(slots),
		ByRarity: byRarity,
		Out:      fmt.Sprintf("将分解 %d 件", len(slots)),
	})
}

// assistDisjointCommitCommand 执行 `disjoint commit <snap> --req <id>`。
func (s *Service) assistDisjointCommitCommand(session *gameSession, args []string) string {
	snap, req, err := assistParseCommitArgs(args)
	if err != nil {
		return assistErrReply(assistErrBadArgs, err.Error())
	}
	characterID := selectedCharacterID(session)
	key := assistRequestKey(characterID, "disjoint", req)
	return assistReplies.do(key, func() (string, bool) {
		plan, ok := assistPlans.claim(snap, assistPlanKindDisjoint, characterID)
		if !ok || len(plan.Slots) == 0 {
			return assistErrReply(assistErrStale, "预览已过期或不属于当前角色，请重新预览"), false
		}
		// 提交前再核对一次快照（规格 §3：变了就必须重新预览）。
		// 现场发现的问题：预览后这些装备被别的操作卖掉/移走时，批量分解请求会"空跑成功"，
		// 仍回「已分解 N 件」——玩家会以为分解了但背包没变。这里按同一品级重新扫一遍当前背包，
		// 槽位集合与件数都一致才继续，否则回 stale 让客户端重新预览。
		selected := make(map[int64]bool, len(plan.ByRarity))
		for grade := range plan.ByRarity {
			selected[grade] = true
		}
		currentSlots, _, _, candErr := s.gmDisjointCandidates(session, selected)
		if candErr != nil {
			return assistErrReply(assistErrBusy, fmt.Sprintf("背包读取失败：%v", candErr)), false
		}
		if !assistSameSlots(currentSlots, plan.Slots) {
			return assistErrReply(assistErrStale, "背包已变化，请重新预览"), false
		}
		body := buildGMBatchDisjointBody(plan.Slots)
		if commitErr := assistExecuteDisjointBatch(s, session, body); commitErr != nil {
			return assistErrReply(assistErrBusy, fmt.Sprintf("批量分解失败：%v", commitErr)), false
		}
		order := make([]int64, 0, len(plan.ByRarity))
		for grade := range plan.ByRarity {
			order = append(order, grade)
		}
		sort.Slice(order, func(i, j int) bool { return order[i] < order[j] })
		notice := gmDisjointChatText(order, plan.ByRarity)
		s.sendGmDisjointChatNotice(session, notice)
		s.gmEvent(session, "game-gm-disjoint",
			"char_id", characterID,
			"count", plan.Count,
			"grades", gmDisjointGradeNames(order),
			"slots", slotListText(plan.Slots),
			"notice", notice,
			"source", "assist_utility_commit")
		return assistReplyJSON(assistDisjointCommitReply{
			T:        "disjoint",
			Ph:       "commit",
			OK:       true,
			Count:    plan.Count,
			ByRarity: plan.ByRarity,
			Out:      fmt.Sprintf("已分解 %d 件", plan.Count),
		}), true
	})
}

// gmDisjointGradeNames 把品级序列拼成展示文本（日志用，与 //disjoint 同一命名）。
func gmDisjointGradeNames(order []int64) string {
	names := make([]string, 0, len(order))
	for _, grade := range order {
		names = append(names, gmDisjointGradeName(grade))
	}
	return strings.Join(names, "/")
}
