package dnfbridge

// 多黄奖励（任务B）：一次副本内累计爆出**黄色史诗装备**（
// drop.Item.Kind == equipment && drop.Item.Rarity == 4）的件数，每件 +ceraPerEpic
// 点券（默认 500，gm-config.json 的 multiEpicReward 热读），并当场全服播报
// 「恭喜{name}在{dungeon}爆出{count}件史诗。获得奖励{cera}点券」。
// 材料/消耗品/碎片不计；同角色 2 秒（可配）内的多批合并成一条，只播最新累计。
//
// 计数口径（按一次副本累计，进副本建 runtime / 出副本或换角色销毁 runtime 即清零）：
//   - 计数只由两条**真实掉落登记**通路写入：
//       1. registerHellPartyRewardDrops（深渊/裂缝领主、必掉史诗碎片之外的装备行）；
//       2. planCurrentDungeonMonsterDropsWithLuckyRate（普通怪掉落规划）。
//     GM //drop、丢弃回地面、建筑被动掉落都不经过这两条通路，因此不可刷。
//   - 这两个函数在登记时持有副本实例锁（defer unlockPartyDungeonInstance），所以
//     它们**只把本批件数记进 runtime 的 pending 表**；真正的发点券 + 全服播报由
//     调用方在 op38 帧发出、实例锁释放后调用 multiEpicFlushPendingDrops 完成。
//
// 点券发放：游戏服内直接写账号钱包 account_cera（load account → +amount 夹
// MaxInt32 → SaveAccountMetadataEntry）。写失败进 pendingCera，在副本结算/回城
// 时由 multiEpicFlushPendingCera 补发（不吞奖励）。成功后顺手推 0x0035 刷新在线
// 客户端钱包数字（复用 wallet_notification.go）。

import (
	"context"
	"encoding/json"
	"fmt"
	"strconv"
	"strings"
	"time"
	"unicode/utf8"

	dnfcerashop "longheng.io/server/internal/modules/dnf/cerashop"
	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

const (
	gmMultiEpicRewardDefaultCeraPerEpic = 500
	gmMultiEpicRewardMinCeraPerEpic     = 1
	gmMultiEpicRewardMaxCeraPerEpic     = 1000000
	gmMultiEpicRewardMaxIntervalSeconds = 60
	gmMultiEpicRewardTemplateMaxRunes   = 200
	gmMultiEpicCeraMetadataKey          = "account_cera"
)

// gmMultiEpicRewardDefaultTemplate 是播报文案默认值（操作者 2026-11-26 文案）：
//
//	恭喜{name}在{dungeon}爆出{count}件史诗。获得奖励{cera}点券
//
// 占位符：{name} 角色名、{dungeon} 当前副本显示名（PVF `[name]`，缺失退化为 dungeon id，
// 再缺失退化为 `地下城`）、{count} 本副本累计件数、{cera} 本副本累计点券。
// 文案长度 ≤ gmMultiEpicRewardTemplateMaxRunes（200 符文），超长模板整条拒绝、回退默认。
const gmMultiEpicRewardDefaultTemplate = "恭喜{name}在{dungeon}爆出{count}件史诗。获得奖励{cera}点券"

// gmMultiEpicDungeonFallbackName 是 `{dungeon}` 在"既没有副本名也没有 dungeon id"时的
// 安全回退：绝不输出空串或字面量 `{dungeon}`。
const gmMultiEpicDungeonFallbackName = "地下城"

// gmMultiEpicRewardConfig 是 gm-config.json 里 multiEpicReward 归一化后的值。
type gmMultiEpicRewardConfig struct {
	Enabled          bool
	CeraPerEpic      int64
	BroadcastEnabled bool
	// BroadcastMinIntervalSeconds 是同一角色两次全服播报之间的最小间隔，0 表示不合并。
	BroadcastMinInterval time.Duration
	Template             string
}

func gmMultiEpicRewardDefaultConfig() gmMultiEpicRewardConfig {
	return gmMultiEpicRewardConfig{
		Enabled:              false,
		CeraPerEpic:          gmMultiEpicRewardDefaultCeraPerEpic,
		BroadcastEnabled:     true,
		BroadcastMinInterval: 2 * time.Second,
		Template:             gmMultiEpicRewardDefaultTemplate,
	}
}

// gmLoadMultiEpicRewardConfig 每次发奖现读 gm-config.json（与 gm_announce.go 同一套
// 路径回退），改配置即热生效、不需要重启游戏服。
func gmLoadMultiEpicRewardConfig() gmMultiEpicRewardConfig {
	config := gmMultiEpicRewardDefaultConfig()
	data, _, err := gmReadFirstAvailable(gmGmConfigPath(), "configs/gm-config.json")
	if err != nil {
		return config
	}
	var raw struct {
		MultiEpicReward *struct {
			Enabled                     *bool   `json:"enabled"`
			CeraPerEpic                 *int64  `json:"ceraPerEpic"`
			BroadcastEnabled            *bool   `json:"broadcastEnabled"`
			BroadcastMinIntervalSeconds *int64  `json:"broadcastMinIntervalSeconds"`
			Template                    *string `json:"template"`
		} `json:"multiEpicReward"`
	}
	if err := json.Unmarshal(data, &raw); err != nil || raw.MultiEpicReward == nil {
		return config
	}
	reward := raw.MultiEpicReward
	if reward.Enabled != nil {
		config.Enabled = *reward.Enabled
	}
	if reward.CeraPerEpic != nil {
		value := *reward.CeraPerEpic
		if value < gmMultiEpicRewardMinCeraPerEpic {
			value = gmMultiEpicRewardMinCeraPerEpic
		}
		if value > gmMultiEpicRewardMaxCeraPerEpic {
			value = gmMultiEpicRewardMaxCeraPerEpic
		}
		config.CeraPerEpic = value
	}
	if reward.BroadcastEnabled != nil {
		config.BroadcastEnabled = *reward.BroadcastEnabled
	}
	if reward.BroadcastMinIntervalSeconds != nil {
		value := *reward.BroadcastMinIntervalSeconds
		if value < 0 {
			value = 0
		}
		if value > gmMultiEpicRewardMaxIntervalSeconds {
			value = gmMultiEpicRewardMaxIntervalSeconds
		}
		config.BroadcastMinInterval = time.Duration(value) * time.Second
	}
	if reward.Template != nil {
		template := strings.TrimSpace(*reward.Template)
		if template != "" && utf8.ValidString(template) && utf8.RuneCountInString(template) <= gmMultiEpicRewardTemplateMaxRunes {
			config.Template = template
		}
	}
	return config
}

// runtimeMultiEpicReward 是"某角色在本副本内"的多黄累计状态。
type runtimeMultiEpicReward struct {
	Count              int
	Cera               int64
	PendingCera        int64
	LastBroadcastAt    time.Time
	LastBroadcastCount int
	Name               string
}

// currentDungeonMultiEpicCount 判定一条真实掉落是否计入多黄奖励：
// 只认黄色史诗**装备**（Kind==equipment && Rarity==4），材料/消耗品/史诗碎片不计。
func currentDungeonMultiEpicCount(definition dungeonDropItemDefinition) int {
	if definition.Kind == dungeonDropItemEquipment && definition.Rarity == 4 {
		return 1
	}
	return 0
}

// multiEpicOwnCharacterID 返回本 runtime 绑定角色的数字 ID（解析失败返回 0）。
func (runtime *runtimeDungeonState) multiEpicOwnCharacterID() uint16 {
	if runtime == nil {
		return 0
	}
	value, err := strconv.ParseUint(strings.TrimSpace(runtime.Character.CharacterID), 10, 16)
	if err != nil || value == 0 {
		return 0
	}
	return uint16(value)
}

// ensureMultiEpicPendingDrops 提前建好 pending 表：队伍独立掉落会复制 runtime 视图，
// 只有先建好共享 map，副本内的写入才能回落到原 runtime。
func (runtime *runtimeDungeonState) ensureMultiEpicPendingDrops() {
	if runtime == nil || runtime.multiEpicPendingDrops != nil {
		return
	}
	runtime.multiEpicPendingDrops = make(map[uint16]int, 2)
}

// recordMultiEpicDrops 在持有副本实例锁的掉落登记函数里只做内存累加；
// 发钱/播报由调用方在 op38 发出后走 multiEpicFlushPendingDrops。
func (runtime *runtimeDungeonState) recordMultiEpicDrops(characterID uint16, count int) {
	if runtime == nil || count <= 0 {
		return
	}
	if characterID == 0 {
		characterID = runtime.multiEpicOwnCharacterID()
	}
	if characterID == 0 {
		return
	}
	runtime.ensureMultiEpicPendingDrops()
	runtime.multiEpicPendingDrops[characterID] += count
}

// multiEpicStateFor 取出（必要时创建）某角色的本副本累计状态。
func (runtime *runtimeDungeonState) multiEpicStateFor(characterID uint16) *runtimeMultiEpicReward {
	if runtime.multiEpicRewards == nil {
		runtime.multiEpicRewards = make(map[uint16]*runtimeMultiEpicReward, 2)
	}
	state := runtime.multiEpicRewards[characterID]
	if state == nil {
		state = &runtimeMultiEpicReward{}
		runtime.multiEpicRewards[characterID] = state
	}
	return state
}

// multiEpicFlushPendingDrops 结算本批（可能是多名队员的）史诗装备掉落。
// 调用方必须已经发出 op38 并且不在副本实例锁内。
func (s *Service) multiEpicFlushPendingDrops(session *gameSession, runtime *runtimeDungeonState) {
	if s == nil || runtime == nil || len(runtime.multiEpicPendingDrops) == 0 {
		return
	}
	pending := runtime.multiEpicPendingDrops
	runtime.multiEpicPendingDrops = nil
	config := gmLoadMultiEpicRewardConfig()
	if !config.Enabled {
		return
	}
	for characterID, count := range pending {
		if count <= 0 {
			continue
		}
		s.multiEpicApplyReward(session, runtime, config, characterID, count)
	}
}

// multiEpicApplyReward 给一个角色累计本批史诗件数、发点券并处理限流播报。
func (s *Service) multiEpicApplyReward(session *gameSession, runtime *runtimeDungeonState, config gmMultiEpicRewardConfig, characterID uint16, count int) {
	ownID := runtime.multiEpicOwnCharacterID()
	state := runtime.multiEpicStateFor(characterID)
	state.Count += count
	amount := int64(count) * config.CeraPerEpic
	state.Cera += amount
	if characterID == ownID {
		// 规范字段同步镜像，方便日志/grep 直接看本次副本累计。
		runtime.multiEpicCount = state.Count
		runtime.multiEpicCera = state.Cera
	}
	accountID, name, identityErr := s.multiEpicRecipientIdentity(runtime, characterID)
	if name != "" {
		state.Name = name
	}
	switch {
	case identityErr != nil:
		s.multiEpicDeferCera(runtime, state, characterID, amount, identityErr)
	default:
		if grantErr := s.grantCurrentAccountCeraAmount(context.Background(), accountID, amount); grantErr != nil {
			s.multiEpicDeferCera(runtime, state, characterID, amount, grantErr)
		} else if _, refreshErr := s.queueWalletUpdateForOnlineRecipient(characterID); refreshErr != nil {
			s.logWarn("dnfbridge multi epic wallet refresh failed",
				"char_id", characterID, "error", refreshErr)
		}
	}
	// 全服播报（同一角色在间隔内合并成一条，只播最新累计）。
	if config.BroadcastEnabled {
		now := time.Now()
		due := state.LastBroadcastAt.IsZero() || now.Sub(state.LastBroadcastAt) >= config.BroadcastMinInterval
		if due && state.Count > state.LastBroadcastCount {
			name := state.Name
			if name == "" {
				name = strconv.FormatUint(uint64(characterID), 10)
			}
			dungeon := s.multiEpicDungeonDisplayName(runtime)
			s.multiEpicBroadcast(name, dungeon, state.Count, state.Cera, config)
			s.logGameEvent(session, "game-dungeon-multi-epic-broadcast",
				"char_id", characterID,
				"name", name,
				"dungeon", dungeon,
				"dungeon_id", multiEpicDungeonID(runtime),
				"run_count", state.Count,
				"run_cera", state.Cera,
				"template", strings.TrimSpace(config.Template))
			state.LastBroadcastAt = now
			state.LastBroadcastCount = state.Count
			if characterID == ownID {
				runtime.multiEpicLastBroadcastAt = now
			}
		}
	}
	s.logGameEvent(session, "game-dungeon-multi-epic-reward",
		"char_id", characterID,
		"epic_count", count,
		"run_count", state.Count,
		"run_cera", state.Cera,
		"pending_cera", state.PendingCera,
		"account_id", accountID,
		"source", "hell_party_and_ordinary_monster_equipment_drops")
}

// multiEpicDeferCera 记录发不出去的点券，等待副本结算/回城补发。
func (s *Service) multiEpicDeferCera(runtime *runtimeDungeonState, state *runtimeMultiEpicReward, characterID uint16, amount int64, cause error) {
	state.PendingCera += amount
	if characterID == runtime.multiEpicOwnCharacterID() {
		runtime.multiEpicPendingCera = state.PendingCera
	}
	s.logWarn("dnfbridge multi epic cera grant deferred",
		"char_id", characterID, "amount", amount, "pending", state.PendingCera, "error", cause)
}

// multiEpicRecipientIdentity 解析收奖角色的账号与名字（本会话角色优先用 runtime 冻结值）。
func (s *Service) multiEpicRecipientIdentity(runtime *runtimeDungeonState, characterID uint16) (string, string, error) {
	if runtime != nil && characterID == runtime.multiEpicOwnCharacterID() {
		name := strings.TrimSpace(runtime.Character.Name)
		accountID := strings.TrimSpace(runtime.AccountID)
		if accountID == "" {
			accountID = strings.TrimSpace(runtime.Character.AccountID)
		}
		if accountID != "" {
			return accountID, name, nil
		}
	}
	repositories, ok := s.repositoryGroup()
	if !ok || repositories.Character == nil {
		return "", "", fmt.Errorf("角色仓储不可用")
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	character, found, err := repositories.Character.Load(ctx, strconv.FormatUint(uint64(characterID), 10))
	if err != nil {
		return "", "", err
	}
	if !found {
		return "", "", fmt.Errorf("角色 %d 不存在", characterID)
	}
	return strings.TrimSpace(character.AccountID), strings.TrimSpace(character.Name), nil
}

// grantCurrentAccountCeraAmount 直接给账号钱包加 cera（夹 MaxInt32），返回错误时
// 调用方保留 pendingCera 以便补发。
func (s *Service) grantCurrentAccountCeraAmount(ctx context.Context, accountID string, amount int64) error {
	if amount <= 0 {
		return nil
	}
	repositories, ok := s.repositoryGroup()
	if !ok || repositories.Account == nil {
		return fmt.Errorf("账号仓储不可用")
	}
	accountID = strings.TrimSpace(accountID)
	if accountID == "" {
		return fmt.Errorf("目标账号为空")
	}
	if ctx == nil {
		ctx = context.Background()
	}
	account, found, err := repositories.Account.Load(ctx, accountID)
	if err != nil {
		return fmt.Errorf("读取账号失败: %w", err)
	}
	if !found {
		return fmt.Errorf("账号 %s 不存在", accountID)
	}
	balance := currentAccountCera(account)
	next := balance + amount
	if next > dnfcerashop.MaxWalletBalance {
		next = dnfcerashop.MaxWalletBalance
	}
	if next <= balance {
		// 已到客户端 i32 上限：不再写库，也不留 pending（余额已不可能再涨）。
		return nil
	}
	account = dnfrepo.CloneAccount(account)
	setCurrentAccountCera(&account, next)
	return dnfrepo.SaveAccountMetadataEntry(ctx, repositories.Account, account, gmMultiEpicCeraMetadataKey, strconv.FormatInt(next, 10), s.gameplayNow())
}

// multiEpicFlushPendingCera 在副本结算/回城时补发发失败的点券（不吞奖励）。
func (s *Service) multiEpicFlushPendingCera(session *gameSession, runtime *runtimeDungeonState) {
	if s == nil || runtime == nil {
		return
	}
	ownID := runtime.multiEpicOwnCharacterID()
	if runtime.multiEpicPendingCera > 0 && ownID != 0 {
		amount := runtime.multiEpicPendingCera
		accountID, _, identityErr := s.multiEpicRecipientIdentity(runtime, ownID)
		if identityErr == nil {
			identityErr = s.grantCurrentAccountCeraAmount(context.Background(), accountID, amount)
		}
		if identityErr == nil {
			runtime.multiEpicPendingCera = 0
			if state := runtime.multiEpicRewards[ownID]; state != nil {
				state.PendingCera = 0
			}
			if _, refreshErr := s.queueWalletUpdateForOnlineRecipient(ownID); refreshErr != nil {
				s.logWarn("dnfbridge multi epic pending wallet refresh failed", "char_id", ownID, "error", refreshErr)
			}
			s.logGameEvent(session, "game-dungeon-multi-epic-pending-cera-flushed", "char_id", ownID, "amount", amount)
		} else {
			s.logWarn("dnfbridge multi epic pending cera still deferred",
				"char_id", ownID, "amount", amount, "error", identityErr)
		}
	}
	for characterID, state := range runtime.multiEpicRewards {
		if state == nil || state.PendingCera <= 0 || characterID == ownID {
			continue
		}
		amount := state.PendingCera
		accountID, _, identityErr := s.multiEpicRecipientIdentity(runtime, characterID)
		if identityErr == nil {
			identityErr = s.grantCurrentAccountCeraAmount(context.Background(), accountID, amount)
		}
		if identityErr != nil {
			s.logWarn("dnfbridge multi epic peer pending cera still deferred",
				"char_id", characterID, "amount", amount, "error", identityErr)
			continue
		}
		state.PendingCera = 0
		if _, refreshErr := s.queueWalletUpdateForOnlineRecipient(characterID); refreshErr != nil {
			s.logWarn("dnfbridge multi epic peer wallet refresh failed", "char_id", characterID, "error", refreshErr)
		}
		s.logGameEvent(session, "game-dungeon-multi-epic-pending-cera-flushed", "char_id", characterID, "amount", amount)
	}
}

// multiEpicBroadcastText 把模板里的占位符替换成最终播报文本（纯函数，单测直接打）。
//
// 占位符：
//
//	{name}    角色名（调用方保证非空，空时用角色数字 id）
//	{dungeon} 当前副本显示名；空 ⇒ 回退 `地下城`，**绝不输出空串或字面量 {dungeon}**
//	{count}   本副本累计爆出件数
//	{cera}    本副本累计获得点券
//
// 任何未识别的占位符原样保留（运维写错模板时能在广播里一眼看到）。
func (s *Service) multiEpicBroadcastText(name, dungeon string, count int, cera int64, config gmMultiEpicRewardConfig) string {
	template := strings.TrimSpace(config.Template)
	if template == "" {
		template = gmMultiEpicRewardDefaultTemplate
	}
	dungeon = cleanMultiEpicPlaceholderText(dungeon)
	if dungeon == "" {
		dungeon = gmMultiEpicDungeonFallbackName
	}
	return strings.NewReplacer(
		"{name}", name,
		"{dungeon}", dungeon,
		"{count}", strconv.Itoa(count),
		"{cera}", strconv.FormatInt(cera, 10),
	).Replace(template)
}

// multiEpicDungeonDisplayName 解析 `{dungeon}`：优先 runtime 冻结的副本显示名（PVF `[name]`），
// 没有则查 PVF dungeon 定义，再退化为 dungeon id，最后退化为 `地下城`。
//
// 为什么 runtime 里可能没有名字：部分离线 runtime/测试夹具只填了 Dungeon.ID；线上
// `runtime.Dungeon` 是进图时从 PVF 世界表解析出来的完整定义（含 `[name]`），正常路径走第一档。
func (s *Service) multiEpicDungeonDisplayName(runtime *runtimeDungeonState) string {
	var dungeonID int64
	if runtime != nil {
		dungeonID = runtime.Dungeon.ID
		if name := cleanMultiEpicPlaceholderText(runtime.Dungeon.Metadata.Name); name != "" {
			return name
		}
	}
	if s != nil && dungeonID > 0 {
		if table, _, err := s.dungeonWorldMap(); err == nil && table != nil {
			if dungeon, found := table.FindDungeon(dungeonID); found {
				if name := cleanMultiEpicPlaceholderText(dungeon.Metadata.Name); name != "" {
					return name
				}
			}
		}
	}
	if dungeonID > 0 {
		return strconv.FormatInt(dungeonID, 10)
	}
	return gmMultiEpicDungeonFallbackName
}

// multiEpicDungeonID 返回 runtime 冻结的副本 id（日志/诊断用；无 runtime 返回 0）。
func multiEpicDungeonID(runtime *runtimeDungeonState) int64 {
	if runtime == nil {
		return 0
	}
	return runtime.Dungeon.ID
}

// cleanMultiEpicPlaceholderText 清洗占位符文本：trim + 换行/制表等控制字符压成空格，
// 避免广播文案被撑成多行；空串返回空（调用方决定回退）。
func cleanMultiEpicPlaceholderText(value string) string {
	value = strings.TrimSpace(value)
	if value == "" {
		return ""
	}
	cleaned := strings.Map(func(r rune) rune {
		if r == '\r' || r == '\n' || r == '\t' || r < 0x20 || r == 0x7f {
			return ' '
		}
		return r
	}, value)
	return strings.TrimSpace(cleaned)
}

// multiEpicBroadcast 用现有 megaphone/系统公告通道（op118 NOTI118）全服播报。
func (s *Service) multiEpicBroadcast(name, dungeon string, count int, cera int64, config gmMultiEpicRewardConfig) {
	text := s.multiEpicBroadcastText(name, dungeon, count, cera, config)
	if strings.TrimSpace(text) == "" {
		return
	}
	sent := s.gmBroadcastSystemAnnouncement(text)
	s.logInfo("dnfbridge multi epic broadcast", "text", text, "recipients", sent)
}
