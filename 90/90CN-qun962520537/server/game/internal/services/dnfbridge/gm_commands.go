package dnfbridge

// 服务端 GM 命令通道（游戏内聊天框输入 `//命令`）与配套的服务端功能实现。
//
// 触发面：handleCurrentAreaChat 在把普通区域聊天广播出去之前调用
// gmHandleChatCommand；账号在 DNFBRIDGE_GM_ACCOUNTS 白名单内时拥有完整 GM 权限，
// 其余账号（普通玩家）只能执行 gm-config.json `assist` 热配置放行的内辅安全命令
// （见 gm_assist_permission.go），其它命令统一回“该功能未开放”。
// 同一套命令执行器也被 /api/game/admin 的 "gm_command" 动作复用（GM 工具触发）；
// 后台管理员通道会带 X-DNF-GM-Admin-Command: 1 头，因此对普通玩家角色也能执行
// GM 命令（与旧版行为一致），而玩家内辅通道不带该头，永远只能走 assist 权限。
//
// 命令一览（//help 同样是游戏内可查）：
//
//	//help                      显示命令列表
//	//whoami                    当前账号/角色/副本/房间/掉落数
//	//pick [品级...]            一键拾取当前房间掉落（可选品级过滤：白/蓝/紫/粉/黄、0-4、all、逗号分隔；省略=全部）
//	//tp [n]                    顺图：把当前房间标记为已清并移动到相邻未访问房间
//	//sss [on|off]              下一次副本结算强制最高评级（SSS）
//	//disjoint [品级...]        批量分解主背包里勾选品级的装备（普通/高级/稀有/神器/史诗/勇者、0-5、all）
//	//give <itemID> [count]     直接发放道具到背包
//	//gold <amount>             直接发放金币
//
// 顺图黑名单：DNFBRIDGE_GM_DUNGEON_BLACKLIST 指向的文本文件（默认
// configs/gm_blacklist.txt，相对服务端工作目录 /runtime），每行一个副本 ID，
// `#` 开头为注释。命中黑名单时 //tp 直接拒绝并写服务端日志。

import (
	"context"
	"encoding/binary"
	"errors"
	"fmt"
	"math"
	"os"
	"sort"
	"strconv"
	"strings"

	"longheng.io/server/internal/modules/dnf/dnfenum"
	"longheng.io/server/internal/modules/dnf/dungeoncmd"
	dnfquest "longheng.io/server/internal/modules/dnf/quest"
	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
	"longheng.io/server/internal/modules/dnf/worldmap"

	"golang.org/x/text/encoding/simplifiedchinese"
)

const (
	gmCommandPrefix = "//"
	// gmAccountsEnv 是逗号分隔的账号白名单。
	gmAccountsEnv = "DNFBRIDGE_GM_ACCOUNTS"
	// gmBlacklistEnv 是顺图黑名单文件路径；相对路径以服务端工作目录为基准。
	gmBlacklistEnv = "DNFBRIDGE_GM_DUNGEON_BLACKLIST"
	// gmDefaultBlacklistPath 是运行目录里的默认黑名单文件。
	gmDefaultBlacklistPath = "configs/gm_blacklist.txt"
	// gmMaxRankPoint 是 op46 客户端评分点的最大值；PVF 品级表按升序阈值映射，
	// 取最大值一定落到最高评级（SSS）。
	gmMaxRankPoint = byte(255)
	// gmDisjointMaxItems 与批量分解请求体的件数上限一致（主背包槽位上限）。
	gmDisjointMaxItems = currentDisjointBatchMaxItems
)

var errGMDungeonNotActive = errors.New("dnf gm command requires an active dungeon runtime")

// gmCommandAccounts 解析账号白名单；空值表示 GM 通道整体关闭。
func (s *Service) gmCommandAccounts() []string {
	raw := strings.TrimSpace(envString(gmAccountsEnv, ""))
	if raw == "" {
		return nil
	}
	parts := strings.FieldsFunc(raw, func(r rune) bool {
		return r == ',' || r == ';' || r == ' ' || r == '\n' || r == '\t'
	})
	out := make([]string, 0, len(parts))
	for _, part := range parts {
		if value := strings.TrimSpace(part); value != "" {
			out = append(out, value)
		}
	}
	return out
}

func (s *Service) gmAccountAllowed(accountID string) bool {
	accountID = strings.TrimSpace(accountID)
	if accountID == "" {
		return false
	}
	for _, allowed := range s.gmCommandAccounts() {
		if strings.EqualFold(allowed, accountID) {
			return true
		}
	}
	return false
}

// gmSessionAccountPrivileged 判断当前会话账号是否在 GM 白名单内。只有这些账号
// 的顺图允许旧版"不相连相邻房间"越权（普通玩家内辅/客户端一律严格连通校验）。
func (s *Service) gmSessionAccountPrivileged(session *gameSession) bool {
	if session == nil {
		return false
	}
	return s.gmAccountAllowed(strings.TrimSpace(s.accountIDForSession(session)))
}

// gmHandleChatCommand 在区域聊天路径上拦截 `//` 命令，返回 true 表示这条
// 消息已被 GM 通道消费（调用方不得再广播/回显原文）。
//
// 普通玩家使用独立的内辅请求入口。
func (s *Service) gmHandleChatCommand(session *gameSession, message []byte) bool {
	text := strings.TrimSpace(string(message))
	if !strings.HasPrefix(text, gmCommandPrefix) {
		return false
	}
	s.gmEvent(session, "game-gm-command-received",
		"command", text,
		"message_len", len(message))
	accountID := strings.TrimSpace(s.accountIDForSession(session))
	command := strings.TrimSpace(strings.TrimPrefix(text, gmCommandPrefix))
	output := s.gmExecuteCommand(session, command, "chat")
	s.gmEvent(session, "game-gm-command-executed",
		"char_id", selectedCharacterID(session),
		"account_id", accountID,
		"command", text,
		"source", "chat",
		"output", output)
	s.gmReply(session, output)
	return true
}

// gmEvent 同时写"游戏事件日志"和常规 INFO 日志：游戏事件日志受 packet_log
// 开关控制（线上默认关闭），GM 操作必须无条件出现在 docker logs 里，便于验收
// 与事后审计。
func (s *Service) gmEvent(session *gameSession, kind string, fields ...any) {
	s.logGameEvent(session, kind, fields...)
	args := make([]any, 0, len(fields)+8)
	args = append(args, "kind", kind)
	if session != nil {
		args = append(args, "char_id", selectedCharacterID(session), "conn_id", session.connID)
	}
	args = append(args, fields...)
	s.logInfo("dnfbridge gm event", args...)
}

// gmReply 把命令结果发回给执行者本人：复用区域聊天 NOTI12 的已证实载荷，
// 但只发给会话自己，不进入任何广播桶。
//
// 只用于**玩家在游戏内亲手输入** `//命令` 的路径；admin API / 客户端热键触发
// 的命令一律不回聊天框（用户明确要求游戏内聊天框不要被 GM 回执刷屏）。
// 客户端聊天窗口按 GBK 解码 DSTR，所以 UTF-8 的 Go 字符串必须先转成 GBK，
// 否则中文会显示成"缁块槈"这类乱码。
func (s *Service) gmReply(session *gameSession, text string) {
	if session == nil || strings.TrimSpace(text) == "" {
		return
	}
	charID := selectedCharacterID(session)
	if charID == 0 {
		return
	}
	for _, line := range strings.Split(text, "\n") {
		line = strings.TrimSpace(line)
		if line == "" {
			continue
		}
		raw := gmEncodeClientText(line)
		if len(raw) > currentAreaChatMessageLimit {
			raw = raw[:currentAreaChatMessageLimit]
		}
		body := buildCurrentAreaChatNoticeBody(0, charID, raw)
		if err := s.sendGameUpperRawClassCodec(session, currentAreaChatNotifyOpcode, body, 0, true); err != nil {
			s.logWarn("dnfbridge gm reply send failed", "char_id", charID, "error", err)
			return
		}
	}
}

// gmEncodeClientText 把服务端 UTF-8 文本转成当前客户端聊天窗期望的 GBK。
// 转换失败时退回 UTF-8（至少不丢内容），并只在调用方日志里体现。
func gmEncodeClientText(text string) []byte {
	encoded, err := simplifiedchinese.GBK.NewEncoder().Bytes([]byte(text))
	if err != nil {
		return []byte(text)
	}
	return encoded
}

func (s *Service) gmHelpText() string {
	return strings.Join([]string{
		"[GM] 可用命令：",
		"//whoami 账号/角色/副本/房间/掉落",
		"//pick [品级...] 一键拾取本房间掉落（品级可选：白/蓝/紫/粉/黄/0-4/all，逗号分隔；省略=全部拾取）",
		"//tp up|down|left|right 按方向顺图；不带方向=旧版下一房间",
		"//sss [on|off] 下一次结算强制SSS",
		"//disjoint [品级...] 批量分解装备（普通/高级/稀有/神器/史诗/勇者、0-5、all）",
		"//equip save <号> 记录当前装备到预设; //equip load <号> 按预设换装; //equip list 查看",
		"//exclear 一键清空当前等级及以下的外传任务（保留开槽任务；不消耗道具）",
		"//announce <文本> 全服系统公告（CDK 广播/后台公告）",
		"//give <道具ID> [数量] 发放道具",
		"//drop <道具ID> [数量] 在当前房间生成测试掉落（供 //pick 验证）",
		"//gold <数量> 发放金币",
	}, "\n")
}

// gmAssistHelpText 是普通玩家（内辅权限）能看到的帮助：只列 assist-safe 命令，
// 不暴露 give/gold/drop/announce 等 GM 命令。
func (s *Service) gmAssistHelpText() string {
	return strings.Join([]string{
		"[内辅] 可用命令：",
		"//whoami 账号/角色/副本/房间/掉落",
		"//pick [品级...] 一键拾取本房间掉落（白/蓝/紫/粉/黄/0-4/all，逗号分隔；省略=全部）",
		"//tp up|down|left|right 顺图（只走地图真实连通出口）",
		"//sss [on|off] 下一次结算强制SSS",
		"//disjoint [品级...] 批量分解装备（普通/高级/稀有/神器/史诗/勇者、0-5、all）",
		"//exclear 一键清空当前等级及以下的外传任务（保留开槽任务；不消耗道具）",
		"（更多功能未开放；需要 GM 权限的操作请联系管理员）",
	}, "\n")
}

// gmHelpTextForSession 按权限返回帮助文案：GM 白名单/管理员看完整命令表，
// 普通玩家只看内辅安全命令。
func (s *Service) gmHelpTextForSession(session *gameSession, privileged bool) string {
	if privileged {
		return s.gmHelpText()
	}
	return s.gmAssistHelpText()
}

// In-game chat accepts administrator commands only from explicitly listed accounts.
func (s *Service) gmExecuteCommand(session *gameSession, raw string, source string) string {
	if session == nil || !s.gmSessionAccountPrivileged(session) {
		return gmAssistDeniedReply
	}
	fields := strings.Fields(raw)
	if len(fields) == 0 {
		return s.gmHelpTextForSession(session, true)
	}
	return s.gmDispatchCommand(session, strings.ToLower(fields[0]), fields[1:], true)
}

// gmDispatchCommand 执行已经过权限判定的命令。
func (s *Service) gmDispatchCommand(session *gameSession, name string, args []string, privileged bool) string {
	switch name {
	case "help", "?":
		return s.gmHelpTextForSession(session, privileged)
	case "whoami", "info":
		return s.gmWhoAmI(session)
	case "pick", "pickup":
		return s.gmPickupAll(session, args)
	case "tp", "move", "next":
		return s.gmTeleport(session, args, privileged)
	case "sss", "rank":
		return s.gmForceSSS(session, args)
	case "disjoint", "dj", "decompose":
		return s.gmDisjoint(session, args)
	case "sell":
		return s.gmAssistSell(session, args)
	case "equip", "loadout":
		return s.gmEquip(session, args)
	case "exclear", "externalclear", "external_clear", "clear_external", "extclear", "清外传", "清外传任务":
		return s.gmExternalQuestClear(session)
	case "announce", "broadcast", "gonggao":
		return s.gmAnnounce(session, args)
	case "give", "item":
		return s.gmGiveItem(session, args)
	case "drop":
		return s.gmDropItem(session, args)
	case "gold":
		return s.gmGiveGold(session, args)
	default:
		return fmt.Sprintf("[GM] 未知命令 %q，发送 //help 查看帮助", name)
	}
}

// gmAuditTruncate 按 rune 截断审计日志里的命令输出，避免超长回执刷爆日志。
func gmAuditTruncate(value string, limit int) string {
	runes := []rune(value)
	if limit <= 0 || len(runes) <= limit {
		return value
	}
	return string(runes[:limit]) + "…"
}

func (s *Service) gmWhoAmI(session *gameSession) string {
	accountID := strings.TrimSpace(s.accountIDForSession(session))
	lines := []string{fmt.Sprintf("[GM] 账号=%s 角色ID=%d", accountID, selectedCharacterID(session))}
	session.dungeon.mu.Lock()
	runtime := session.dungeon.runtime
	if runtime == nil || runtime.Session == nil {
		session.dungeon.mu.Unlock()
		lines = append(lines, "副本=无（城镇/未进入副本）")
		return strings.Join(lines, "\n")
	}
	snapshot := runtime.Session.Snapshot()
	dropCount := 0
	roomKey := runtimeDungeonRoomKeyFromScene(snapshot.Scene)
	if runtime.DropOwner != nil {
		for _, drop := range runtime.DropOwner.byObjectKey {
			if drop != nil && drop.Room == roomKey && drop.Status == runtimeDungeonDropAvailable {
				dropCount++
			}
		}
	}
	dungeonID := runtime.Dungeon.ID
	mazeIndex := runtime.MazeIndex
	session.dungeon.mu.Unlock()
	lines = append(lines,
		fmt.Sprintf("副本=%d 迷宫=%d 状态=%s", dungeonID, mazeIndex, snapshot.Run.Status),
		fmt.Sprintf("房间=%s 已访问=%d 已清=%d", snapshot.Run.Current.String(), len(snapshot.Run.Visited), len(snapshot.Run.Cleared)),
		fmt.Sprintf("本房间可拾取掉落=%d", dropCount))
	return strings.Join(lines, "\n")
}

// gmExternalQuestClear 是内辅「清外传任务」按钮的服务端实现（assist-safe 命令
// exclear）。只作用于**调用者本人**当前选中的角色：
//
//   - 复用 GM 后台 force_external_quest_clear(mode=force_all) 的同一个 planner，
//     cutoff=角色当前等级、排除 9 条开槽任务链、保留活动/[disable quest clear]/
//     转职任务保护，不写奖励；
//   - **不消耗任何道具**（内辅功能免费，不读取/不检查背包外传券）；
//   - 清 0 条时不报错，回中文提示“当前等级没有可清的外传任务（高于当前等级 N 条需升级后用）”；
//   - 成功时回中文“已清 N 条…”，并写审计日志 kind=assist-external-clear
//     （account_id/character_id/completed/above_level_remaining 等）。
//
// 安全边界：命令只完成“外传任务券等效”的任务结算，不创造物品/金币、不改数值、
// 不动主线/活动任务。此管理命令不属于玩家内辅接口。
func (s *Service) gmExternalQuestClear(session *gameSession) string {
	characterID := selectedCharacterID(session)
	if characterID == 0 {
		return "[GM] 清外传失败：没有选中的角色（请先进入游戏选择角色）"
	}
	repositories, ok := s.repositoryGroup()
	if !ok || repositories.CharacterSettlement == nil {
		return "[GM] 清外传失败：角色仓储不可用"
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	catalog, err := s.loadQuestCatalog(ctx)
	if err != nil {
		return fmt.Sprintf("[GM] 清外传失败：任务数据不可用 %v", err)
	}
	owner, err := dnfquest.NewOwner(repositories)
	if err != nil {
		return fmt.Sprintf("[GM] 清外传失败：%v", err)
	}
	result, err := owner.ForceExternalQuestClear(ctx, catalog, dnfquest.ForceExternalQuestClearInput{
		CharacterID: strconv.Itoa(int(characterID)),
		CutoffLevel: 0, // 0 = 角色当前等级（明示给 planner 自动取 min(level, 90)）
		Mode:        "force_all",
		Now:         s.gameplayNow(),
	})
	if err != nil {
		return fmt.Sprintf("[GM] 清外传失败：%v", err)
	}
	completed := len(result.CompletedQuestIDs)
	s.gmEvent(session, "assist-external-clear",
		"account_id", strings.TrimSpace(s.accountIDForSession(session)),
		"character_id", result.CharacterID,
		"level", result.Level,
		"cutoff_level", result.CutoffLevel,
		"completed", completed,
		"completed_quest_ids", int64ListText(result.CompletedQuestIDs),
		"above_level_remaining", result.AboveLevelRemaining,
		"excluded_slot_unlock_ids", int64ListText(result.ExcludedSlotUnlockIDs),
		"skipped_protected_ids", int64ListText(result.SkippedProtectedIDs),
		"reward_granted", false)
	// 任务状态已写库，但客户端任务手册仍是登录/上次同步时的快照：必须补发与
	// 「任务手册一键完成/任务完成券」相同的三类刷新包，否则玩家会一直看到
	// 已完成的旧任务（需重登才消失）。**即使本次清 0 条也要刷新**——用户遇到
	// 的正是“任务早已被此前的 force 清成 completed，但客户端还显示在手册里”。
	// refresh 失败不影响命令成功与审计。
	s.refreshAssistExternalQuestClientState(session, "assist_external_clear")
	if completed == 0 {
		return "当前等级没有可清的外传任务"
	}
	return fmt.Sprintf("已清 %d 条外传任务（开槽任务已保留；高于当前等级 %d 条需升级后再清）",
		completed, result.AboveLevelRemaining)
}

// refreshAssistExternalQuestClientState 在 GM/内辅强制清任务成功后，把客户端
// 任务手册/任务追踪刷新到最新状态（与 quest_manual_current.go 的 1454 提交后
// 行为一致）：
//   - op574 进行中任务快照（active quest snapshot）
//   - op356 已完成任务位图（clear quest list）
//   - op21 可接受任务列表（acceptable quest list）
//
// 这三个包都是只读投影（不改库）。任何一步失败只记日志，不影响清任务结果。
func (s *Service) refreshAssistExternalQuestClientState(session *gameSession, source string) {
	if session == nil || session.selectedCharacterID == 0 {
		return
	}
	repositories, ok := s.repositoryGroup()
	if !ok || repositories.Quest == nil {
		return
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	record, found, err := repositories.Quest.Load(ctx, strconv.Itoa(int(session.selectedCharacterID)))
	if err != nil || !found {
		s.logGameEvent(session, "assist-external-clear-refresh-skipped",
			"char_id", session.selectedCharacterID,
			"source", source,
			"reason", "quest_record_unavailable",
			"error", err)
		return
	}
	if err := s.sendCurrentActiveQuestSnapshotFromCommittedQuest(session, record, source); err != nil {
		s.logGameEvent(session, "assist-external-clear-refresh-skipped",
			"char_id", session.selectedCharacterID, "source", source,
			"step", "active_quest_snapshot", "error", err)
	}
	if err := s.sendCurrentClearQuestListFromCommittedQuest(session, record, source); err != nil {
		s.logGameEvent(session, "assist-external-clear-refresh-skipped",
			"char_id", session.selectedCharacterID, "source", source,
			"step", "clear_quest_list", "error", err)
	}
	if err := s.sendCurrentAcceptableQuestListOnlyForSession(session, source); err != nil {
		s.logGameEvent(session, "assist-external-clear-refresh-skipped",
			"char_id", session.selectedCharacterID, "source", source,
			"step", "acceptable_quest_list", "error", err)
	}
	s.logGameEvent(session, "assist-external-clear-refreshed",
		"char_id", session.selectedCharacterID, "source", source)
}

// gmPickupDropFiltered 决定一条房间掉落在品级过滤下是否拾取。
// selected 为空 = 不过滤（全部拾取，向后兼容）。
// 金币/无物品编号（ItemID==0）是货币，过滤模式也照常拾取；有物品编号但 PVF
// 解析不到 rarity 的掉落无法证明符合勾选品级，跳过并计入"品级不符"。
func gmPickupDropFiltered(selected map[int64]bool, itemID uint32, rarityOf func(uint32) (int64, bool)) (keep, skippedByGrade bool) {
	if len(selected) == 0 {
		return true, false
	}
	if itemID == 0 {
		return true, false
	}
	if rarityOf == nil {
		return false, true
	}
	rarity, ok := rarityOf(itemID)
	if !ok {
		return false, true
	}
	if selected[rarity] {
		return true, false
	}
	return false, true
}

// gmPickupReceiptText 生成 //pick 的回执（过滤/全拾取共用）。
func gmPickupReceiptText(totalAvailable, attempted, done, skippedByGrade int, filterActive bool, gradesText string, lastErr error) string {
	if totalAvailable == 0 {
		return "[GM] 当前房间没有可拾取的掉落"
	}
	if filterActive && attempted == 0 {
		return fmt.Sprintf("[GM] 勾选品级内没有可拾取掉落（跳过 %d 件，品级不符；勾选=%s）", skippedByGrade, gradesText)
	}
	text := fmt.Sprintf("[GM] 拾取完成：%d 件（跳过 %d 件，品级不符）", done, skippedByGrade)
	if filterActive {
		text += fmt.Sprintf("\n[GM] 勾选品级：%s；尝试 %d 条 / 本房间掉落 %d 条", gradesText, attempted, totalAvailable)
	}
	if lastErr != nil {
		text += fmt.Sprintf("\n[GM] 最后一条错误：%v", lastErr)
	}
	return text
}

// gmDropItem 在服务端掉落账本里生成一条测试掉落，供 //pick 验收使用：
// 走与真实怪物掉落完全相同的登记路径（runtimeDungeonDropOwner + 发号器 +
// 场景槽位），并下发一条 op38 掉落通知作为视觉提示。它不读取客户端状态，
// 因此可以在客户端不在战斗时验证"拾取→背包"整条服务端链路。
func (s *Service) gmDropItem(session *gameSession, args []string) string {
	if len(args) < 1 {
		return "[GM] 用法：//drop <道具ID> [数量]"
	}
	itemID, err := strconv.ParseUint(strings.TrimSpace(args[0]), 10, 32)
	if err != nil || itemID == 0 {
		return "[GM] 道具ID无效"
	}
	count := int64(1)
	if len(args) > 1 {
		value, parseErr := strconv.ParseInt(strings.TrimSpace(args[1]), 10, 64)
		if parseErr != nil || value <= 0 {
			return "[GM] 数量无效"
		}
		count = value
	}
	catalog, err := s.currentPVFItemCatalog()
	if err != nil {
		return fmt.Sprintf("[GM] 生成失败：PVF 物品目录不可用 %v", err)
	}
	definition, err := catalog.ResolveItem(uint32(itemID))
	if err != nil {
		return fmt.Sprintf("[GM] 生成失败：道具 %d 在 PVF 中不存在 (%v)", itemID, err)
	}
	session.dungeon.mu.Lock()
	runtime := session.dungeon.runtime
	if runtime == nil || runtime.Session == nil || runtime.Room == nil {
		session.dungeon.mu.Unlock()
		return "[GM] 当前不在副本内，无法生成掉落"
	}
	scene, ok := runtime.Session.Scene()
	if !ok {
		session.dungeon.mu.Unlock()
		return "[GM] 当前副本场景不存在"
	}
	owner := runtime.DropOwner
	if owner == nil {
		owner = newRuntimeDungeonDropOwner()
	}
	objectKey := runtime.dungeonNextObjectKey()
	if objectKey == 0 || objectKey > math.MaxUint16 {
		session.dungeon.mu.Unlock()
		return "[GM] 掉落对象号已耗尽"
	}
	if owner.nextSceneSlot == 0 || owner.nextSceneSlot == math.MaxUint16 {
		session.dungeon.mu.Unlock()
		return "[GM] 掉落场景槽位已耗尽"
	}
	sceneSlot := owner.nextSceneSlot
	itemState, stateErr := currentDungeonDeathDropItemState(sceneSlot, definition, uint32(count))
	if stateErr != nil {
		session.dungeon.mu.Unlock()
		return fmt.Sprintf("[GM] 生成失败：%v", stateErr)
	}
	qualitySeed := uint32(0)
	if definition.Kind == dungeonDropItemEquipment {
		qualitySeed = binary.LittleEndian.Uint32(itemState.data[0x06:0x0A])
	}
	actorKey := currentSceneActorObjectKey(session.selectedCharacterID)
	drop := &runtimeDungeonDrop{
		ObjectKey:           objectKey,
		SceneSlot:           sceneSlot,
		Item:                definition,
		Amount:              uint32(count),
		QualitySeed:         qualitySeed,
		OwnerActorObjectKey: actorKey,
		Room:                runtimeDungeonRoomKeyFromScene(scene),
		Status:              runtimeDungeonDropAvailable,
	}
	instance := runtime.lockPartyDungeonInstance()
	if registerErr := owner.registerBatch([]*runtimeDungeonDrop{drop}, sceneSlot+1); registerErr != nil {
		unlockPartyDungeonInstance(instance)
		session.dungeon.mu.Unlock()
		return fmt.Sprintf("[GM] 生成失败：%v", registerErr)
	}
	runtime.DropOwner = owner
	runtime.commitDungeonNextObjectKeyLocked(objectKey + 1)
	unlockPartyDungeonInstance(instance)
	dungeonID := runtime.Dungeon.ID
	roomText := scene.Coordinate.String()
	session.dungeon.mu.Unlock()
	// op38 掉落通知：目标 actor 用本条掉落号（客户端若找不到 actor 会忽略视觉表现，
	// 但服务端账本与 //pick 不受影响）。
	wires := []currentDungeonDeathDropWire{{
		SceneObjectKey:      objectKey,
		Item:                itemState,
		UnknownTailSentinel: math.MaxUint16,
		OwnerActorObjectKey: actorKey,
	}}
	if body, buildErr := buildCurrentDungeonDeathNotificationBodyWithDrops(objectKey, currentDungeonDeathResponseMonster, wires); buildErr == nil {
		_ = s.sendGameUpperRawClass(session, uint16(dnfenum.CmdPacketNotifyDieMonster), body, 0)
	}
	s.gmEvent(session, "game-gm-drop-item",
		"dungeon_id", dungeonID,
		"room", roomText,
		"item_id", itemID,
		"count", count,
		"object_key", objectKey,
		"scene_slot", sceneSlot)
	return fmt.Sprintf("[GM] 已生成测试掉落 %d x%d（房间 %s，dropKey=%d）", itemID, count, roomText, objectKey)
}

// gmDungeonBlacklist 读取顺图黑名单文件（每行一个副本 ID）。
// 文件不存在视为空名单；读取失败按"不放行"处理并写日志，避免误顺图。
func (s *Service) gmDungeonBlacklist() (map[int64]struct{}, error) {
	path := strings.TrimSpace(envString(gmBlacklistEnv, ""))
	if path == "" {
		path = gmDefaultBlacklistPath
	}
	data, err := os.ReadFile(path)
	if err != nil {
		if errors.Is(err, os.ErrNotExist) {
			return map[int64]struct{}{}, nil
		}
		return nil, err
	}
	ids := make(map[int64]struct{})
	for _, line := range strings.Split(string(data), "\n") {
		line = strings.TrimSpace(line)
		if line == "" || strings.HasPrefix(line, "#") || strings.HasPrefix(line, "//") {
			continue
		}
		fields := strings.Fields(line)
		if len(fields) == 0 {
			continue
		}
		value, parseErr := strconv.ParseInt(strings.TrimSpace(fields[0]), 10, 64)
		if parseErr != nil {
			continue
		}
		ids[value] = struct{}{}
	}
	return ids, nil
}

// gmTeleportNextRoom 顺图（不带方向时的兼容入口）：所有账号统一沿真实连通门，
// 且必须在当前房间已清（门已开）时移动，不能把未清房间强制标记为已清来绕过开门
// 前置。再走与客户端 op45 完全相同的过图提交。
//
// 目标房间只能来自**地图真实连通关系**：gmNextRoomTargetLocked 用
// DungeonSession.PreviewDirectRoomTransition 逐个过滤，只有 PVF `[greed]`
// 门位表/`[warp map condition]` 声明的直接出口才算候选。网格上相邻但没有门
// 连通的房间（必须绕路、门禁未开、剧情房）不会被选中；找不到合法出口时拒绝
// 并写 `game-shuntu-blocked` 日志。方向顺图（//tp up|down|left|right）同样
// 在 gm_teleport_doors.go 里走这套连通性预检。
func (s *Service) gmTeleportNextRoom(session *gameSession, _ bool) string {
	blacklist, listErr := s.gmDungeonBlacklist()
	if listErr != nil {
		s.gmEvent(session, "game-gm-teleport-blocked",
			"char_id", selectedCharacterID(session),
			"reason", "dungeon_blacklist_read_failed", "error", listErr)
		s.gmEvent(session, "game-shuntu-blocked",
			"char_id", selectedCharacterID(session),
			"account_id", strings.TrimSpace(s.accountIDForSession(session)),
			"reason", "dungeon_blacklist_read_failed", "error", listErr)
		return fmt.Sprintf("[GM] 顺图失败：黑名单读取错误 %v", listErr)
	}
	session.dungeon.mu.Lock()
	runtime := session.dungeon.runtime
	if runtime == nil || runtime.Session == nil || runtime.Room == nil {
		session.dungeon.mu.Unlock()
		s.gmEvent(session, "game-shuntu-blocked",
			"char_id", selectedCharacterID(session),
			"account_id", strings.TrimSpace(s.accountIDForSession(session)),
			"reason", "not_in_dungeon")
		return "[GM] 当前不在副本内，无法顺图"
	}
	dungeonID := runtime.Dungeon.ID
	mazeIndex := runtime.MazeIndex
	if _, blocked := blacklist[dungeonID]; blocked {
		session.dungeon.mu.Unlock()
		s.gmEvent(session, "game-gm-teleport-blocked",
			"char_id", selectedCharacterID(session),
			"dungeon_id", dungeonID,
			"reason", "dungeon_in_blacklist",
			"blacklist_source", gmBlacklistPathForLog())
		s.gmEvent(session, "game-shuntu-blocked",
			"char_id", selectedCharacterID(session),
			"account_id", strings.TrimSpace(s.accountIDForSession(session)),
			"dungeon_id", dungeonID,
			"maze_index", mazeIndex,
			"reason", "dungeon_in_blacklist")
		return fmt.Sprintf("[GM] 该副本(%d)在黑名单中，禁止顺图", dungeonID)
	}
	scene, ok := runtime.Session.Scene()
	if !ok {
		session.dungeon.mu.Unlock()
		s.gmEvent(session, "game-shuntu-blocked",
			"char_id", selectedCharacterID(session),
			"account_id", strings.TrimSpace(s.accountIDForSession(session)),
			"dungeon_id", dungeonID, "reason", "scene_missing")
		return "[GM] 当前副本场景不存在"
	}
	source := scene.Coordinate.String()
	target, found := s.gmNextRoomTargetLocked(runtime, scene)
	if !found {
		session.dungeon.mu.Unlock()
		s.gmEvent(session, "game-shuntu-blocked",
			"char_id", selectedCharacterID(session),
			"account_id", strings.TrimSpace(s.accountIDForSession(session)),
			"dungeon_id", dungeonID,
			"maze_index", mazeIndex,
			"source", source,
			"reason", "no_connected_adjacent_room")
		return "[GM] 未找到可前往的相邻房间：当前房间没有已解锁的出口（不相连/需绕路的房间不能顺图）"
	}
	if _, previewErr := runtime.Session.PreviewMoveByteTransition(byte(target.X), byte(target.Y)); previewErr != nil {
		session.dungeon.mu.Unlock()
		reason := "normal_transition_rejected"
		if errors.Is(previewErr, worldmap.ErrRunCurrentRoomNotCleared) {
			reason = "current_room_not_cleared"
		}
		s.gmEvent(session, "game-gm-teleport-blocked",
			"char_id", selectedCharacterID(session),
			"dungeon_id", dungeonID,
			"reason", reason,
			"error", previewErr)
		s.gmEvent(session, "game-shuntu-blocked",
			"char_id", selectedCharacterID(session),
			"account_id", strings.TrimSpace(s.accountIDForSession(session)),
			"dungeon_id", dungeonID,
			"maze_index", mazeIndex,
			"source", source,
			"target", target.String(),
			"reason", reason,
			"error", previewErr)
		if reason == "current_room_not_cleared" {
			return gmShuntuDoorClosedReply()
		}
		return fmt.Sprintf("[GM] 顺图失败：%v", previewErr)
	}
	// 所有副本、所有账号统一禁止未清房过图：即使副本带有
	// "move map even enemy"/AllowMoveBeforeClear，也必须先真正清完当前房间。
	if !scene.Cleared {
		session.dungeon.mu.Unlock()
		s.gmEvent(session, "game-gm-teleport-blocked",
			"char_id", selectedCharacterID(session),
			"dungeon_id", dungeonID,
			"source", source,
			"target", target.String(),
			"reason", "current_room_not_cleared",
			"error", "scene_cleared=false")
		s.gmEvent(session, "game-shuntu-blocked",
			"char_id", selectedCharacterID(session),
			"account_id", strings.TrimSpace(s.accountIDForSession(session)),
			"dungeon_id", dungeonID,
			"maze_index", mazeIndex,
			"source", source,
			"target", target.String(),
			"reason", "current_room_not_cleared",
			"error", "scene_cleared=false")
		return gmShuntuDoorClosedReply()
	}
	session.dungeon.mu.Unlock()

	body := make([]byte, dungeoncmd.MoveMapRequestSize)
	body[0] = byte(target.X)
	body[1] = byte(target.Y)
	if err := s.handleDungeonMoveMapPlanned(session, body, nil, false); err != nil {
		s.gmEvent(session, "game-gm-teleport-blocked",
			"char_id", selectedCharacterID(session),
			"dungeon_id", dungeonID,
			"source", source,
			"target", target.String(),
			"reason", "move_commit_failed",
			"error", err)
		s.gmEvent(session, "game-shuntu-blocked",
			"char_id", selectedCharacterID(session),
			"account_id", strings.TrimSpace(s.accountIDForSession(session)),
			"dungeon_id", dungeonID,
			"maze_index", mazeIndex,
			"source", source,
			"target", target.String(),
			"reason", "move_commit_failed",
			"error", err)
		return fmt.Sprintf("[GM] 顺图失败：%v", err)
	}
	session.dungeon.mu.Lock()
	moved := false
	after := ""
	if session.dungeon.runtime != nil && session.dungeon.runtime.Session != nil {
		if movedScene, ok := session.dungeon.runtime.Session.Scene(); ok {
			after = movedScene.Coordinate.String()
			moved = after != source
		}
	}
	session.dungeon.mu.Unlock()
	if !moved {
		return fmt.Sprintf("[GM] 顺图未生效：仍在房间 %s（服务端拒绝了过图，详见日志 game-dungeon-move-blocked）", source)
	}
	s.gmEvent(session, "game-gm-teleport",
		"char_id", selectedCharacterID(session),
		"dungeon_id", dungeonID,
		"source", source,
		"target", after,
		"reason", "gm_next_room")
	s.gmEvent(session, "game-shuntu-allowed",
		"char_id", selectedCharacterID(session),
		"account_id", strings.TrimSpace(s.accountIDForSession(session)),
		"dungeon_id", dungeonID,
		"maze_index", mazeIndex,
		"source", source,
		"target", after,
		"mode", "next_room",
		"gm_bypass", false,
		"reason", "connected_door")
	return fmt.Sprintf("[GM] 顺图成功：%s -> %s", source, after)
}

// gmNextRoomTargetLocked 选下一个房间：优先相邻未访问房间，其次相邻已访问房间；
// 未访问房间按"离起点更远"优先（朝 Boss 方向推进），保证同一局反复 //tp 会一路
// 向前而不是原地打转。调用方必须持有 session.dungeon.mu。
//
// 候选必须通过 DungeonSession.PreviewDirectRoomTransition：只有 PVF 迷宫数据
// 声明的直接出口（[greed] 门位表 / [warp map condition]）才会被选中。网格上
// 相邻但不相连的房间（需要绕路、门禁未开、剧情未推进）一律跳过。
func (s *Service) gmNextRoomTargetLocked(
	runtime *runtimeDungeonState,
	scene worldmap.DungeonRoomScene,
) (worldmap.RoomCoordinate, bool) {
	current := scene.Coordinate
	snapshot := runtime.Session.Snapshot()
	visited := make(map[worldmap.RoomCoordinate]bool, len(snapshot.Run.Visited))
	for _, coordinate := range snapshot.Run.Visited {
		visited[coordinate] = true
	}
	start := current
	if len(snapshot.Run.Visited) > 0 {
		start = snapshot.Run.Visited[0]
	}
	distance := func(coordinate worldmap.RoomCoordinate) int64 {
		dx, dy := coordinate.X-start.X, coordinate.Y-start.Y
		if dx < 0 {
			dx = -dx
		}
		if dy < 0 {
			dy = -dy
		}
		return dx + dy
	}
	type candidate struct {
		coordinate worldmap.RoomCoordinate
		unvisited  bool
		distance   int64
	}
	candidates := make([]candidate, 0, 4)
	for _, delta := range [][2]int64{{1, 0}, {-1, 0}, {0, 1}, {0, -1}} {
		x, y := current.X+delta[0], current.Y+delta[1]
		if x < 0 || y < 0 || x > 255 || y > 255 {
			continue
		}
		coordinate := worldmap.RoomCoordinate{X: x, Y: y}
		// 只接受服务端迷宫数据声明的直接门出口；网格相邻但不相连的房间
		// （绕路/门禁/剧情房）不是合法顺图目标。
		if _, err := runtime.Session.PreviewDirectRoomTransition(byte(x), byte(y)); err != nil {
			continue
		}
		candidates = append(candidates, candidate{
			coordinate: coordinate,
			unvisited:  !visited[coordinate],
			distance:   distance(coordinate),
		})
	}
	if len(candidates) == 0 {
		return worldmap.RoomCoordinate{}, false
	}
	sort.Slice(candidates, func(i, j int) bool {
		if candidates[i].unvisited != candidates[j].unvisited {
			return candidates[i].unvisited
		}
		if candidates[i].distance != candidates[j].distance {
			return candidates[i].distance > candidates[j].distance
		}
		if candidates[i].coordinate.X != candidates[j].coordinate.X {
			return candidates[i].coordinate.X < candidates[j].coordinate.X
		}
		return candidates[i].coordinate.Y < candidates[j].coordinate.Y
	})
	return candidates[0].coordinate, true
}

func (s *Service) gmForceSSS(session *gameSession, args []string) string {
	enable := true
	if len(args) > 0 {
		switch strings.ToLower(args[0]) {
		case "on", "1", "true", "yes":
			enable = true
		case "off", "0", "false", "no":
			enable = false
		default:
			return "[GM] 用法：//sss [on|off]"
		}
	}
	session.gmForceSSS = enable
	s.gmEvent(session, "game-gm-force-sss-toggled",
		"char_id", selectedCharacterID(session),
		"enabled", enable)
	if enable {
		return "[GM] 已开启：下一次副本结算强制最高评级(SSS)"
	}
	return "[GM] 已关闭强制 SSS"
}

// gmDisjointGradeLabels 是 PVF rarity 到游戏内品级名称的映射（0..5）：
// 0=普通 1=高级 2=稀有 3=神器 4=史诗 5=勇者。
func gmDisjointGradeLabels() []string {
	return []string{"普通", "高级", "稀有", "神器", "史诗", "勇者"}
}

func gmDisjointGradeName(grade int64) string {
	labels := gmDisjointGradeLabels()
	if grade >= 0 && int(grade) < len(labels) {
		return labels[grade]
	}
	return strconv.FormatInt(grade, 10)
}

// gmParseDisjointGrades 解析玩家勾选的品级集合（PVF rarity 0..5）。
// 主名称：普通/高级/稀有/神器/史诗/勇者（也接受数字 0-5、all/全部）。
// 兼容旧别名：白→普通、蓝→高级、紫→稀有、粉→神器、黄→史诗；英文
// normal/advanced/rare/unique/epic/hero 同义。返回 (选中集合, 展示顺序, 展示文本)。
func gmParseDisjointGrades(args []string) (map[int64]bool, []int64, string) {
	selected := make(map[int64]bool, 6)
	order := make([]int64, 0, 6)
	add := func(grade int64) {
		if grade < 0 || grade > 5 {
			return
		}
		if !selected[grade] {
			selected[grade] = true
			order = append(order, grade)
		}
	}
	for _, raw := range args {
		tokens := strings.FieldsFunc(raw, func(r rune) bool {
			return r == ',' || r == '，' || r == '/' || r == '|' || r == ';' || r == ' '
		})
		for _, token := range tokens {
			token = strings.TrimSpace(strings.ToLower(token))
			if token == "" {
				continue
			}
			switch token {
			case "all", "全部":
				for grade := int64(0); grade <= 5; grade++ {
					add(grade)
				}
			case "0", "普通", "白色", "白", "normal", "common", "white":
				add(0)
			case "1", "高级", "蓝色", "蓝", "advanced", "uncommon", "blue":
				add(1)
			case "2", "稀有", "紫色", "紫", "rare", "purple":
				add(2)
			case "3", "神器", "粉色", "粉", "unique", "pink":
				add(3)
			case "4", "史诗", "黄色", "黄", "epic", "legendary", "yellow":
				add(4)
			case "5", "勇者", "hero", "brave":
				add(5)
			default:
				if value, err := strconv.ParseInt(token, 10, 64); err == nil {
					add(value)
				}
			}
		}
	}
	names := make([]string, 0, len(order))
	for _, grade := range order {
		names = append(names, gmDisjointGradeName(grade))
	}
	return selected, order, strings.Join(names, "/")
}

// gmDisjoint 批量分解：只分解玩家勾选品级的背包装备，其他品级一律不动。
// 安全默认：未勾选任何品级 / 品级解析失败 / PVF 目录不可用时，拒绝执行。
//
// v1.0.0.9 起 `disjoint preview|commit` 两个子命令改走「预览→确认」路径
// （assist_utility_commit.go）。其余所有
// 调用（含无参 //disjoint）逐字节走旧实现 gmDisjointLegacy。
func (s *Service) gmDisjoint(session *gameSession, args []string) string {
	if sub, rest, ok := assistUtilitySubcommand(args); ok {
		return s.gmAssistDisjointUtility(session, sub, rest)
	}
	return s.gmDisjointLegacy(session, args)
}

// gmDisjointLegacy 是 v1.0.0.8 的 //disjoint 原实现（无子命令时行为完全不变）。
func (s *Service) gmDisjointLegacy(session *gameSession, args []string) string {
	selected, order, gradesText := gmParseDisjointGrades(args)
	if len(selected) == 0 {
		return "[GM] 未选择任何品级，已取消（例：//disjoint 稀有 或 //disjoint 稀有,神器）"
	}
	slots, rarityOf, skipped, err := s.gmDisjointCandidates(session, selected)
	if err != nil {
		return fmt.Sprintf("[GM] 分解已取消：%v", err)
	}
	counts := make(map[int64]int, len(order))
	for _, slot := range slots {
		counts[rarityOf[slot]]++
	}
	if len(slots) == 0 {
		// 玩家侧只看到"没有装备可分解"；跳过数等细节只进日志。
		s.sendGmDisjointChatNotice(session, gmDisjointChatText(order, counts))
		s.gmEvent(session, "game-gm-disjoint",
			"char_id", selectedCharacterID(session),
			"count", 0,
			"grades", gradesText,
			"skipped", skipped,
			"slots", "")
		return "ok"
	}
	body := buildGMBatchDisjointBody(slots)
	if err := s.handleCurrentDisjointBatchRequest(session, body); err != nil {
		return fmt.Sprintf("[GM] 批量分解失败：%v", err)
	}
	notice := gmDisjointChatText(order, counts)
	s.sendGmDisjointChatNotice(session, notice)
	s.gmEvent(session, "game-gm-disjoint",
		"char_id", selectedCharacterID(session),
		"count", len(slots),
		"grades", gradesText,
		"skipped", skipped,
		"slots", slotListText(slots),
		"notice", notice)
	// GM 命令回执极简化（assist 端会屏蔽，细节只在聊天框系统消息/日志里）。
	return "ok"
}

// gmDisjointChatText 生成分解结果要显示在玩家聊天框里的个人系统消息：
// 只列"分解了什么品级、几件"（按勾选品级顺序，只列数量 >0 的档位）；
// 全为空时返回"没有装备可分解"。绝不包含跳过数/品级不符/[GM] 等字样。
func gmDisjointChatText(order []int64, counts map[int64]int) string {
	parts := make([]string, 0, len(order))
	for _, grade := range order {
		if counts[grade] > 0 {
			parts = append(parts, fmt.Sprintf("%s %d 件", gmDisjointGradeName(grade), counts[grade]))
		}
	}
	if len(parts) == 0 {
		return "没有装备可分解"
	}
	return "已分解：" + strings.Join(parts, "、")
}

// sendGmDisjointChatNotice 把分解结果作为个人聊天框系统消息发给本人
// （复用 notify_message 的 chat 通道：只发给本人、普通系统颜色、不广播）。
// 发送失败不影响已提交的分解事务，只记日志。
func (s *Service) sendGmDisjointChatNotice(session *gameSession, text string) {
	if session == nil || strings.TrimSpace(text) == "" {
		return
	}
	if _, err := s.queueMessageForOnlineRecipient(selectedCharacterID(session), text, gmNotifyMessageChannelChat); err != nil {
		s.logWarn("dnfbridge gm disjoint chat notice failed",
			"char_id", selectedCharacterID(session), "error", err)
	}
}

// gmEquipLocked 与 itemlock.IsLockedAt 同口径判断装备是否锁定/解锁中。
// 内联在此处而不 import itemlock，避免 dnfbridge -> itemlock 引入新的依赖方向。
// 取值：1/active/locked=已锁；2/unlocking/pending_unlock=解锁中（同样按锁定处理）。
func gmEquipLocked(extra map[string]string) bool {
	switch strings.ToLower(strings.TrimSpace(extra["equipment_lock_state"])) {
	case "1", "active", "locked", "2", "unlocking", "pending_unlock":
		return true
	default:
		return false
	}
}

// gmDisjointCandidates 读取主背包 list0，挑出"装备 + 品级在勾选集合内（PVF rarity
// 0..5：普通/高级/稀有/神器/史诗/勇者）+ 未上锁"的槽位；同时返回每槽 rarity 与
// "品级不符"跳过数。PVF 目录不可用时直接报错，调用方必须取消整个操作（绝不退化成"全部拆"）。
func (s *Service) gmDisjointCandidates(session *gameSession, selected map[int64]bool) ([]int16, map[int16]int64, int, error) {
	repositories, ok := s.repositoryGroup()
	if !ok || repositories.CharacterItems == nil {
		return nil, nil, 0, errors.New("背包仓储不可用")
	}
	catalog, err := s.currentPVFItemCatalog()
	if err != nil {
		return nil, nil, 0, fmt.Errorf("PVF 物品目录不可用，无法判断品级: %w", err)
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
		return nil, nil, 0, fmt.Errorf("读取背包失败: %w", err)
	}
	if !found {
		return nil, nil, 0, errors.New("背包记录不存在")
	}
	slots := make([]int16, 0)
	rarityOf := make(map[int16]int64, 8)
	skipped := 0
	for key, stack := range record.Slots {
		listText, slotText, cut := strings.Cut(key, ":")
		if !cut || listText != "0" || stack.Count <= 0 {
			continue
		}
		slot64, parseErr := strconv.ParseInt(slotText, 10, 16)
		if parseErr != nil {
			continue
		}
		slot := int16(slot64)
		if slot <= 0 || dnfrepo.IsAccountSharedInventorySlot(dnfrepo.MainInventoryListType, slot) {
			continue
		}
		if strings.TrimSpace(stack.Extra[dnfrepo.SortLockExtraKey]) == "1" {
			continue
		}
		// 装备锁（玩家给装备上的锁）：与 sort_lock 的"锁定位置/整理锁"是两种状态，
		// 锁定装备不能进入批量分解候选，否则分解会撞到锁导致整批失败。
		if gmEquipLocked(stack.Extra) {
			continue
		}
		definition, resolveErr := catalog.ResolveItem(uint32(stack.ItemID))
		if resolveErr != nil {
			return nil, nil, 0, fmt.Errorf("道具 %d 品级读取失败: %w", stack.ItemID, resolveErr)
		}
		if definition.Kind != dungeonDropItemEquipment {
			continue
		}
		if !selected[definition.Rarity] {
			// 勾选集合只含 PVF rarity 0..5（普通/高级/稀有/神器/史诗/勇者）；
			// 目录里超出 0..5 的历史值同样按"品级不符"跳过，不误拆。
			skipped++
			continue
		}
		slots = append(slots, slot)
		rarityOf[slot] = definition.Rarity
	}
	sort.Slice(slots, func(i, j int) bool { return slots[i] < slots[j] })
	if len(slots) > gmDisjointMaxItems {
		slots = slots[:gmDisjointMaxItems]
	}
	return slots, rarityOf, skipped, nil
}

// buildGMBatchDisjointBody 按客户端批量分解的已证实请求体形状合成 op26 请求：
// 0xFFFF 批量标记 | list=0 | tool=-1 | context=0(免费) | 'B26\x01' | 件数 | 槽位表。
func buildGMBatchDisjointBody(slots []int16) []byte {
	headerSlot := currentDisjointBatchHeaderSlot
	body := make([]byte, currentDisjointBatchHeaderSize+2*len(slots))
	binary.LittleEndian.PutUint16(body[0:2], uint16(headerSlot))
	body[2] = dnfrepo.MainInventoryListType
	binary.LittleEndian.PutUint16(body[3:5], uint16(0xFFFF)) // 无便携分解机
	// context 0：不经过德利拉(1000)，因此免收每件 500 金币。
	copy(body[currentDisjointBatchPrefixSize:currentDisjointBatchPrefixSize+currentDisjointBatchTagSize],
		currentDisjointBatchTag[:])
	body[currentDisjointBatchPrefixSize+currentDisjointBatchTagSize] = byte(len(slots))
	for index, slot := range slots {
		offset := currentDisjointBatchHeaderSize + index*2
		binary.LittleEndian.PutUint16(body[offset:offset+2], uint16(slot))
	}
	return body
}

func slotListText(slots []int16) string {
	parts := make([]string, len(slots))
	for index, slot := range slots {
		parts[index] = strconv.FormatInt(int64(slot), 10)
	}
	return strings.Join(parts, ",")
}

func (s *Service) gmGiveItem(session *gameSession, args []string) string {
	if len(args) < 1 {
		return "[GM] 用法：//give <道具ID> [数量]"
	}
	itemID, err := strconv.ParseUint(strings.TrimSpace(args[0]), 10, 32)
	if err != nil || itemID == 0 {
		return "[GM] 道具ID无效"
	}
	count := int64(1)
	if len(args) > 1 {
		value, parseErr := strconv.ParseInt(strings.TrimSpace(args[1]), 10, 64)
		if parseErr != nil || value <= 0 {
			return "[GM] 数量无效"
		}
		count = value
	}
	repositories, ok := s.repositoryGroup()
	if !ok || repositories.CharacterItems == nil {
		return "[GM] 发放失败：背包仓储不可用"
	}
	catalog, err := s.currentPVFItemCatalog()
	if err != nil {
		return fmt.Sprintf("[GM] 发放失败：PVF 物品目录不可用 %v", err)
	}
	definition, err := catalog.ResolveItem(uint32(itemID))
	if err != nil {
		return fmt.Sprintf("[GM] 发放失败：道具 %d 在 PVF 中不存在 (%v)", itemID, err)
	}
	characterID := strconv.Itoa(int(selectedCharacterID(session)))
	slot, entry, err := grantCurrentDungeonPickupItemWithActivity(
		context.Background(),
		repositories,
		characterID,
		definition,
		uint32(count),
		s.gameplayNow(),
		nil,
	)
	if err != nil {
		return fmt.Sprintf("[GM] 发放失败：%v", err)
	}
	updateBody := buildCurrentItemUpdateBody(
		currentDungeonPickupListType(definition),
		[]currentItemListEntry{entry},
	)
	if sendErr := s.sendGameUpperRawClass(
		session,
		uint16(dnfenum.CmdPacketWalkoutPartyMember),
		updateBody,
		0,
	); sendErr != nil {
		return fmt.Sprintf("[GM] 已发放到槽 %d，但背包刷新包发送失败：%v", slot, sendErr)
	}
	s.gmEvent(session, "game-gm-give-item",
		"char_id", selectedCharacterID(session),
		"item_id", itemID,
		"count", count,
		"slot", slot)
	return fmt.Sprintf("[GM] 已发放 %d x%d 到背包槽 %d", itemID, count, slot)
}

func (s *Service) gmGiveGold(session *gameSession, args []string) string {
	if len(args) < 1 {
		return "[GM] 用法：//gold <数量>"
	}
	amount, err := strconv.ParseInt(strings.TrimSpace(args[0]), 10, 64)
	if err != nil || amount <= 0 || amount > 2000000000 {
		return "[GM] 金币数量无效（1..2000000000）"
	}
	repositories, ok := s.repositoryGroup()
	if !ok || repositories.CharacterAssets == nil {
		return "[GM] 发放失败：角色资产仓储不可用"
	}
	characterID := strconv.Itoa(int(selectedCharacterID(session)))
	goldAfter, err := grantCurrentDungeonPickupGold(
		context.Background(),
		repositories.CharacterAssets,
		characterID,
		uint32(amount),
		s.gameplayNow(),
	)
	if err != nil {
		return fmt.Sprintf("[GM] 发放金币失败：%v", err)
	}
	if sendErr := s.sendGameUpperRawClass(
		session,
		uint16(dnfenum.CmdPacketWalkoutPartyMember),
		buildCurrentGoldStateBody(goldAfter),
		0,
	); sendErr != nil {
		return fmt.Sprintf("[GM] 金币已发放(现有 %d)，但金币刷新包发送失败：%v", goldAfter, sendErr)
	}
	s.gmEvent(session, "game-gm-give-gold",
		"char_id", selectedCharacterID(session),
		"amount", amount,
		"gold_after", goldAfter)
	return fmt.Sprintf("[GM] 已发放金币 %d（现有 %d）", amount, goldAfter)
}

func gmBlacklistPathForLog() string {
	path := strings.TrimSpace(envString(gmBlacklistEnv, ""))
	if path == "" {
		path = gmDefaultBlacklistPath
	}
	return path
}
