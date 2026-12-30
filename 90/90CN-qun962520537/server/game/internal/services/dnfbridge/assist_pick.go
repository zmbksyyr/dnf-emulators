package dnfbridge

// //pick 的 v1.0.0.9 升级（规格 §2）：`pick <品级列表> --req <id> [--max N]`。
//
// 语义：
//   - 品级列表仍由 gmParseDisjointGrades 解析（与 disjoint / sell **同一个函数**）；
//   - `--req` 是客户端生成的 8~32 位 [A-Za-z0-9_-]，10 分钟内重复请求返回**同一份**
//     回执且不重复拾取（幂等）；
//   - `--max` 单次件数上限，缺省取 DNFBRIDGE_ASSIST_PICK_MAX（默认 32），硬上限 64；
//   - 回执是 `@A1{"t":"pick",...}`，remain = 本房间仍可拾取且符合品级的掉落数，
//     full = 本次有拾取失败（通常是背包已满）。
//
// **向后兼容**：不带 `--req` 的 //pick 完全走旧代码（gmPickupAllLegacy），回执文案与
// 拾取集合逐字节不变——旧内辅不改也不坏。带 `--max` 但不带 `--req` 的调用同样按旧
// 路径处理（`--max` 在旧口径里不是合法品级 token，会被 gmParseDisjointGrades 忽略，
// 这里不做任何改写，保持"关闭=零行为变化"）。

import (
	"encoding/binary"
	"errors"
	"fmt"
	"sort"
	"strconv"
	"strings"
	"time"

	"longheng.io/server/internal/modules/dnf/dungeoncmd"
)

// errAssistPickRequestInvalid 是 --req 不合法时的中文原因（经 err=badargs 回给客户端）。
var errAssistPickRequestInvalid = errors.New("--req 必须是 8~32 位字母/数字/下划线/短横")

// assistPickOptions 是 //pick 解析出来的新参数。
type assistPickOptions struct {
	Req    string
	Max    int
	Grades []string
}

// assistParsePickArgs 把 //pick 的参数分成内核参数与品级 token。
//
// 返回值 ok=false 表示"没有 --req"→ 调用方必须走旧路径（并在旧路径里忽略一切
// 未识别的 flag，保持与改动前完全一致的行为）。只有 `--req` 出现时才可能返回 error。
func assistParsePickArgs(args []string) (assistPickOptions, bool, error) {
	hasReq := false
	for _, arg := range args {
		if arg == "--req" || strings.HasPrefix(arg, "--req=") {
			hasReq = true
			break
		}
	}
	if !hasReq {
		return assistPickOptions{}, false, nil
	}
	var options assistPickOptions
	for index := 0; index < len(args); index++ {
		arg := args[index]
		switch {
		case arg == "--req":
			if index+1 >= len(args) {
				return assistPickOptions{}, true, errAssistPickRequestInvalid
			}
			index++
			options.Req = strings.TrimSpace(args[index])
		case strings.HasPrefix(arg, "--req="):
			options.Req = strings.TrimSpace(strings.TrimPrefix(arg, "--req="))
		case arg == "--max":
			if index+1 >= len(args) {
				return assistPickOptions{}, true, fmt.Errorf("--max 缺少件数")
			}
			index++
			if err := assistParsePickMax(args[index], &options); err != nil {
				return assistPickOptions{}, true, err
			}
		case strings.HasPrefix(arg, "--max="):
			if err := assistParsePickMax(strings.TrimPrefix(arg, "--max="), &options); err != nil {
				return assistPickOptions{}, true, err
			}
		default:
			options.Grades = append(options.Grades, arg)
		}
	}
	if !assistValidRequestID(options.Req) {
		return assistPickOptions{}, true, errAssistPickRequestInvalid
	}
	return options, true, nil
}

// assistParsePickMax 解析 --max 并 clamp 到 [1, assistPickHardMax]。
func assistParsePickMax(raw string, options *assistPickOptions) error {
	value, err := strconv.Atoi(strings.TrimSpace(raw))
	if err != nil || value <= 0 {
		return fmt.Errorf("--max 必须是正整数")
	}
	if value > assistPickHardMax {
		value = assistPickHardMax
	}
	options.Max = value
	return nil
}

// assistPickOutcome 是一次"房间内按品级拾取"的结果。
type assistPickOutcome struct {
	Picked  int
	Slots   int
	Full    bool
	Remain  int
	Out     string
	ErrCode string
}

// assistPickExecutor 是 pick 结构化路径的可注入执行体（nil = 生产实现 assistPickRoom）。
//
// 它只是单测注入点：`--req` 幂等要求"重复请求不重复拾取"，而构造一个真实副本
// 运行时（房间/掉落账本/场景）成本极高，因此把"真正进背包"的那一步抽成可替换函数，
// 让单测能确凿地数出执行次数。生产路径永远走 assistPickRoom。
var assistPickExecutor func(s *Service, session *gameSession, selected map[int64]bool, gradesText string, max int) assistPickOutcome

// assistExecutePick 调用注入的执行体或生产实现。
func assistExecutePick(s *Service, session *gameSession, selected map[int64]bool, gradesText string, max int) assistPickOutcome {
	if assistPickExecutor != nil {
		return assistPickExecutor(s, session, selected, gradesText, max)
	}
	return s.assistPickRoom(session, selected, gradesText, max)
}

// assistRoomPickPlan 是"本房间有哪些符合品级的掉落"的只读扫描结果。
type assistRoomPickPlan struct {
	Keys           []uint32
	TotalAvailable int
	SkippedByGrade int
	FilterActive   bool
	DungeonID      int64
	// Reason 非空 = 无法拾取的中文原因（不在副本内 / 场景缺失 / PVF 目录不可用）。
	Reason string
}

// assistPlanRoomPick 扫描当前房间的掉落账本（旧 //pick 与新 --req 路径共用）。
//
// 复用 handleCurrentDungeonPickup 的取件键口径：普通掉落用 ObjectKey，op29 预生成
// 建筑掉落用 SceneSlot。品级过滤复用 gmPickupDropFiltered（与旧 //pick 完全一致）。
func (s *Service) assistPlanRoomPick(session *gameSession, selected map[int64]bool) assistRoomPickPlan {
	plan := assistRoomPickPlan{FilterActive: len(selected) > 0}
	var rarityOf func(itemID uint32) (int64, bool)
	if plan.FilterActive {
		catalog, err := s.currentPVFItemCatalog()
		if err != nil {
			plan.Reason = fmt.Sprintf("[GM] 拾取已取消：PVF 物品目录不可用，无法判断品级 %v", err)
			return plan
		}
		rarityOf = func(itemID uint32) (int64, bool) {
			definition, resolveErr := catalog.ResolveItem(itemID)
			if resolveErr != nil {
				return 0, false
			}
			return definition.Rarity, true
		}
	}
	session.dungeon.mu.Lock()
	runtime := session.dungeon.runtime
	if runtime == nil || runtime.Session == nil || runtime.Room == nil {
		session.dungeon.mu.Unlock()
		plan.Reason = "[GM] 当前不在副本内，无法全屏拾取"
		return plan
	}
	scene, ok := runtime.Session.Scene()
	if !ok {
		session.dungeon.mu.Unlock()
		plan.Reason = "[GM] 当前副本场景不存在"
		return plan
	}
	roomKey := runtimeDungeonRoomKeyFromScene(scene)
	plan.DungeonID = runtime.Dungeon.ID
	owners := make([]*runtimeDungeonDropOwner, 0, 2)
	if shared := partySharedDungeonDropOwnerLocked(runtime); shared != nil {
		owners = append(owners, shared)
	}
	if runtime.DropOwner != nil {
		duplicate := false
		for _, existing := range owners {
			if existing == runtime.DropOwner {
				duplicate = true
				break
			}
		}
		if !duplicate {
			owners = append(owners, runtime.DropOwner)
		}
	}
	seen := make(map[uint32]struct{})
	keys := make([]uint32, 0)
	for _, owner := range owners {
		for objectKey, drop := range owner.byObjectKey {
			if drop == nil || drop.Status != runtimeDungeonDropAvailable || drop.Room != roomKey {
				continue
			}
			requestKey := objectKey
			if drop.MapOwnedPassiveObject {
				requestKey = uint32(drop.SceneSlot)
			}
			if _, duplicate := seen[requestKey]; duplicate {
				continue
			}
			seen[requestKey] = struct{}{}
			plan.TotalAvailable++
			keep, skipped := gmPickupDropFiltered(selected, drop.Item.ItemID, rarityOf)
			if !keep {
				if skipped {
					plan.SkippedByGrade++
				}
				continue
			}
			keys = append(keys, requestKey)
		}
	}
	session.dungeon.mu.Unlock()
	plan.Keys = keys
	return plan
}

// assistPickRoomKeys 按取件键逐条拾取（旧 //pick 与新路径共用的执行循环）。
func (s *Service) assistPickRoomKeys(session *gameSession, keys []uint32) (attempted, done int, lastErr error) {
	for _, key := range keys {
		attempted++
		body := make([]byte, dungeoncmd.GetItemRequestSize)
		binary.LittleEndian.PutUint32(body[0:4], key)
		if err := s.handleCurrentDungeonPickup(session, body); err != nil {
			lastErr = err
			continue
		}
		done++
	}
	return attempted, done, lastErr
}

// gmPickupAll 是 //pick 的入口：带 --req 走结构化路径，否则逐字节走旧路径。
func (s *Service) gmPickupAll(session *gameSession, args []string) string {
	if session != nil {
		session.assistPickLastAt.Store(time.Now().UnixNano())
	}
	options, structured, err := assistParsePickArgs(args)
	if err != nil {
		return assistErrReply(assistErrBadArgs, err.Error())
	}
	if !structured {
		return s.gmPickupAllLegacy(session, args)
	}
	return s.assistPickWithReq(session, options)
}

// gmPickupAllLegacy 是 v1.0.0.8 的 //pick 原实现（无 --req 时逐字节保持原样）。
func (s *Service) gmPickupAllLegacy(session *gameSession, args []string) string {
	selected, _, gradesText := gmParseDisjointGrades(args)
	plan := s.assistPlanRoomPick(session, selected)
	if plan.Reason != "" {
		return plan.Reason
	}
	filterActive := len(selected) > 0
	if len(plan.Keys) == 0 {
		return gmPickupReceiptText(plan.TotalAvailable, 0, 0, plan.SkippedByGrade, filterActive, gradesText, nil)
	}
	keys := plan.Keys
	sort.Slice(keys, func(i, j int) bool { return keys[i] < keys[j] })
	attempted, done, lastErr := s.assistPickRoomKeys(session, keys)
	text := gmPickupReceiptText(plan.TotalAvailable, attempted, done, plan.SkippedByGrade, filterActive, gradesText, lastErr)
	s.gmEvent(session, "game-gm-pickup",
		"dungeon_id", plan.DungeonID,
		"available", plan.TotalAvailable,
		"attempted", attempted,
		"processed", done,
		"skipped_grade", plan.SkippedByGrade,
		"filter_active", filterActive,
		"filter", gradesText)
	return text
}

// assistPickWithReq 是 //pick --req 的结构化路径（幂等 + 件数上限 + @A1 回执）。
func (s *Service) assistPickWithReq(session *gameSession, options assistPickOptions) string {
	selected, order, gradesText := gmParseDisjointGrades(options.Grades)
	max := options.Max
	if max <= 0 {
		max = assistFlags().PickMax
	}
	if max > assistPickHardMax {
		max = assistPickHardMax
	}
	characterID := selectedCharacterID(session)
	key := assistRequestKey(characterID, "pick", options.Req)
	reply := assistReplies.do(key, func() (string, bool) {
		outcome := assistExecutePick(s, session, selected, gradesText, max)
		if outcome.ErrCode != "" {
			return assistErrReply(outcome.ErrCode, outcome.Out), false
		}
		return assistReplyJSON(assistPickReply{
			T:      "pick",
			OK:     true,
			Req:    options.Req,
			Picked: outcome.Picked,
			Slots:  outcome.Slots,
			Full:   outcome.Full,
			Remain: outcome.Remain,
			Out:    outcome.Out,
		}), true
	})
	s.gmEvent(session, "game-assist-pick",
		"char_id", characterID,
		"req", options.Req,
		"max", max,
		"filter", gradesText,
		"grades", int64ListText(order),
		"result", gmAuditTruncate(reply, 400))
	return reply
}

// assistTruncatePickKeys 按 --max 截断本次要拾取的取件键（max<=0 或键数不足则不截断）。
// remain 由调用方用"截断前总数 - 已拾取数"计算，因此这里不能再丢信息。
func assistTruncatePickKeys(keys []uint32, max int) []uint32 {
	if max <= 0 || len(keys) <= max {
		return keys
	}
	return keys[:max]
}

// assistPickRoom 是 pick 结构化路径的生产实现：扫描 → 截断到 max → 逐条拾取。
func (s *Service) assistPickRoom(session *gameSession, selected map[int64]bool, gradesText string, max int) assistPickOutcome {
	plan := s.assistPlanRoomPick(session, selected)
	if plan.Reason != "" {
		return assistPickOutcome{ErrCode: assistErrNotInDungeon, Out: plan.Reason}
	}
	filterActive := len(selected) > 0
	allKeys := append([]uint32(nil), plan.Keys...)
	sort.Slice(allKeys, func(i, j int) bool { return allKeys[i] < allKeys[j] })
	attemptKeys := assistTruncatePickKeys(allKeys, max)
	attempted, done, lastErr := s.assistPickRoomKeys(session, attemptKeys)
	outcome := assistPickOutcome{
		Picked: done,
		// 当前拾取事务里一条掉落对应一次背包落位（堆叠会并到已有槽），所以
		// 成功件数就是客户端需要刷新的槽位数。
		Slots: done,
		// 有失败 ⇒ 通常是背包已满（服务端在拾取事务里吞掉了具体原因）。
		Full:   attempted > done,
		Remain: len(allKeys) - done,
		Out:    fmt.Sprintf("拾取 %d 件", done),
	}
	if filterActive && len(allKeys) == 0 && plan.SkippedByGrade > 0 {
		// 勾选了品级但一条都不符合：仍是成功回执（picked=0），原因写在 out 里。
		outcome.Out = fmt.Sprintf("勾选品级内没有可拾取掉落（跳过 %d 件，品级不符）", plan.SkippedByGrade)
	}
	if lastErr != nil {
		s.logWarn("dnfbridge assist pick partial failure",
			"char_id", selectedCharacterID(session), "error", lastErr)
	}
	s.gmEvent(session, "game-assist-pick-committed",
		"char_id", selectedCharacterID(session),
		"dungeon_id", plan.DungeonID,
		"available", plan.TotalAvailable,
		"attempted", attempted,
		"processed", done,
		"skipped_grade", plan.SkippedByGrade,
		"limit", max,
		"filter_active", filterActive,
		"filter", gradesText)
	return outcome
}
