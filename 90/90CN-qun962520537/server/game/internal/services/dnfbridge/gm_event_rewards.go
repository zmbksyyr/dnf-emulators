package dnfbridge

// 活动奖励热配置（GM 后台可改，游戏服每次领取时现读 gm-config.json）。
//
// 覆盖两处"现成活动"的奖励，不新建活动：
//   - attendanceReward：原生活动 331「普通签到」（PVF event/attendancedailyevent.evt
//     的 28 天奖励表）。按"第几天"覆盖奖励；缺省/非法/关闭时回退 PVF 原表。
//   - hudOnlineReward：原生活动 228「累计在线奖励」（PVF etc/pcroomtimepoint.etc
//     的每日 4 档 + 累计天数 4 档）。按档位覆盖奖励；缺省/非法/关闭时回退 PVF 原表。
//
// 设计约束（与用户/lead 约定一致）：
//   1. 配置文件 gm/gm-config.json（容器内只读挂载 gm），每次结算现读，
//      后台保存即热生效，不需要重启游戏服、不需要改 PVF、玩家不需要更新客户端。
//   2. 客户端活动页/左上角显示的奖励图标由客户端 PVF 决定，服务端只决定"实际到账"；
//      两者名称/数量不一致时以本配置的到账为准（后台 UI 已明确提示）。
//   3. 非法配置绝不能让活动不可用：单条非法只跳过并记中文日志；整段不可用按
//      fallbackToPVF（默认 true）回退 PVF；fallbackToPVF=false 时该天/该档不发奖。
//   4. 发奖走现有可靠链路：物品/金币 -> 系统邮件（与领取状态同事务提交）；
//      点券 -> 账号钱包 account_cera（同样在结算事务内写入）。
//   5. 幂等由活动自身状态保证：331 每天 06:00 账号一次、228 每档只能领一次，
//      改配置不会让已领记录重发（配置只在"本次新领取"时被读取）。

import (
	"context"
	"encoding/json"
	"fmt"
	"math"
	"strconv"
	"strings"
	"time"

	dnfcerashop "longheng.io/server/internal/modules/dnf/cerashop"
	dnfonlineevent "longheng.io/server/internal/modules/dnf/onlineevent"
	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

const (
	gmAttendanceRewardKey  = "attendanceReward"
	gmHudOnlineRewardKey   = "hudOnlineReward"
	gmEventRewardMaxItems  = 10
	gmEventRewardMaxItemCt = 1000000
	gmEventRewardMaxGold   = 2000000000
	gmEventRewardMaxCera   = 100000000
	// gmEventRewardCeraMetadataKey 是账号共享点券在 dnf_accounts.metadata_json 里的键。
	gmEventRewardCeraMetadataKey = "account_cera"
)

type gmRewardKind string

const (
	gmRewardItem gmRewardKind = "item"
	gmRewardGold gmRewardKind = "gold"
	gmRewardCera gmRewardKind = "cera"
)

// gmRewardEntry 是一条归一化后的奖励：item 用 ItemID+Count；gold/cera 用 Count 表示金额。
type gmRewardEntry struct {
	Kind   gmRewardKind
	ItemID int64
	Count  int64
}

// gmAttendanceRewardConfig 是 gm-config.json 里 attendanceReward 归一化后的值。
type gmAttendanceRewardConfig struct {
	Enabled       bool
	FallbackToPVF bool
	// Days 的 key 是第几天（1..28），value 是当天要发的全部奖励。
	Days     map[int][]gmRewardEntry
	Warnings []string
}

// gmHudOnlineRewardConfig 是 gm-config.json 里 hudOnlineReward 归一化后的值。
type gmHudOnlineRewardConfig struct {
	Enabled       bool
	FallbackToPVF bool
	Daily         [4][]gmRewardEntry
	Period        [4][]gmRewardEntry
	Warnings      []string
}

// gmFlexibleInt64 兼容 JSON 数字与字符串（后台可能把 itemId 写成字符串）。
type gmFlexibleInt64 int64

func (v *gmFlexibleInt64) UnmarshalJSON(data []byte) error {
	text := strings.TrimSpace(string(data))
	if text == "" || text == "null" {
		*v = 0
		return nil
	}
	if strings.HasPrefix(text, "\"") {
		var s string
		if err := json.Unmarshal(data, &s); err != nil {
			return err
		}
		s = strings.TrimSpace(s)
		if s == "" {
			*v = 0
			return nil
		}
		n, err := strconv.ParseInt(s, 10, 64)
		if err != nil {
			return fmt.Errorf("不是整数: %q", s)
		}
		*v = gmFlexibleInt64(n)
		return nil
	}
	var n int64
	if err := json.Unmarshal(data, &n); err != nil {
		var f float64
		if err2 := json.Unmarshal(data, &f); err2 != nil {
			return err
		}
		n = int64(f)
	}
	*v = gmFlexibleInt64(n)
	return nil
}

// gmRawRewardEntry 对应后台写入的一条奖励配置。
type gmRawRewardEntry struct {
	Day    *int             `json:"day"`
	Kind   string           `json:"kind"`
	ItemID gmFlexibleInt64  `json:"itemId"`
	Count  *gmFlexibleInt64 `json:"count"`
	Amount *gmFlexibleInt64 `json:"amount"`
}

// gmRawRewardStage 兼容两种写法：单个奖励对象，或 {"rewards":[...]}（同一档多条）。
// 后台对"空档"写 null（表示该档回退 PVF），isNull 用来区分"空档"与"非法档"。
type gmRawRewardStage struct {
	rewards []gmRewardEntry
	isNull  bool
}

func (s *gmRawRewardStage) UnmarshalJSON(data []byte) error {
	body := strings.TrimSpace(string(data))
	if body == "" || body == "null" {
		s.isNull = true
		return nil
	}
	if strings.HasPrefix(body, "[") {
		var list []gmRawRewardEntry
		if err := json.Unmarshal(data, &list); err != nil {
			return err
		}
		for _, raw := range list {
			s.rewards = append(s.rewards, gmNormalizeRawRewardEntries(raw)...)
		}
		return nil
	}
	if strings.HasPrefix(body, "{") {
		var wrapper struct {
			Rewards []gmRawRewardEntry `json:"rewards"`
			Kind    string             `json:"kind"`
			ItemID  gmFlexibleInt64    `json:"itemId"`
			Count   *gmFlexibleInt64   `json:"count"`
			Amount  *gmFlexibleInt64   `json:"amount"`
		}
		if err := json.Unmarshal(data, &wrapper); err != nil {
			return err
		}
		if len(wrapper.Rewards) > 0 {
			for _, raw := range wrapper.Rewards {
				s.rewards = append(s.rewards, gmNormalizeRawRewardEntries(raw)...)
			}
			return nil
		}
		raw := gmRawRewardEntry{Kind: wrapper.Kind, ItemID: wrapper.ItemID, Count: wrapper.Count, Amount: wrapper.Amount}
		s.rewards = append(s.rewards, gmNormalizeRawRewardEntries(raw)...)
		return nil
	}
	return fmt.Errorf("奖励项既不是对象也不是数组")
}

// gmNormalizeRawRewardEntries 把一条原始奖励归一化成 0..n 条有效奖励。
func gmNormalizeRawRewardEntries(raw gmRawRewardEntry) []gmRewardEntry {
	kind := gmRewardKind(strings.ToLower(strings.TrimSpace(raw.Kind)))
	if kind == "" {
		kind = gmRewardItem
	}
	switch kind {
	case gmRewardItem, gmRewardGold, gmRewardCera:
	default:
		return nil
	}
	amount := int64(0)
	if raw.Count != nil {
		amount = int64(*raw.Count)
	}
	if amount <= 0 && raw.Amount != nil {
		amount = int64(*raw.Amount)
	}
	switch kind {
	case gmRewardItem:
		itemID := int64(raw.ItemID)
		if itemID <= 0 || itemID > math.MaxUint32 {
			return nil
		}
		if amount <= 0 {
			amount = 1
		}
		if amount > gmEventRewardMaxItemCt {
			amount = gmEventRewardMaxItemCt
		}
		return []gmRewardEntry{{Kind: kind, ItemID: itemID, Count: amount}}
	case gmRewardGold:
		if amount <= 0 || amount > gmEventRewardMaxGold {
			return nil
		}
		return []gmRewardEntry{{Kind: kind, Count: amount}}
	default: // cera
		if amount <= 0 || amount > gmEventRewardMaxCera {
			return nil
		}
		return []gmRewardEntry{{Kind: kind, Count: amount}}
	}
}

// gmLoadAttendanceRewardConfig 每次结算现读 gm-config.json 的 attendanceReward。
func gmLoadAttendanceRewardConfig() gmAttendanceRewardConfig {
	config := gmAttendanceRewardConfig{FallbackToPVF: true, Days: map[int][]gmRewardEntry{}}
	data, _, err := gmReadFirstAvailable(gmGmConfigPath(), "configs/gm-config.json")
	if err != nil {
		return config
	}
	var raw struct {
		AttendanceReward *struct {
			Enabled       *bool              `json:"enabled"`
			FallbackToPVF *bool              `json:"fallbackToPVF"`
			Rewards       []gmRawRewardEntry `json:"rewards"`
		} `json:"attendanceReward"`
	}
	if err := json.Unmarshal(data, &raw); err != nil || raw.AttendanceReward == nil {
		return config
	}
	cfg := raw.AttendanceReward
	if cfg.Enabled != nil {
		config.Enabled = *cfg.Enabled
	}
	if cfg.FallbackToPVF != nil {
		config.FallbackToPVF = *cfg.FallbackToPVF
	}
	for index, entry := range cfg.Rewards {
		day := 0
		if entry.Day != nil {
			day = *entry.Day
		}
		if day < 1 || day > 28 {
			config.Warnings = append(config.Warnings, fmt.Sprintf("attendanceReward 第 %d 条 day=%d 非法（应为 1~28），已跳过", index+1, day))
			continue
		}
		normalized := gmNormalizeRawRewardEntries(entry)
		if len(normalized) == 0 {
			config.Warnings = append(config.Warnings, fmt.Sprintf("attendanceReward day=%d 的奖励非法（kind/itemId/count 不合法），已跳过", day))
			continue
		}
		config.Days[day] = append(config.Days[day], normalized...)
	}
	if config.Enabled && len(config.Days) == 0 {
		config.Warnings = append(config.Warnings, "attendanceReward.enabled=true 但没有任何有效奖励，已回退 PVF")
	}
	return config
}

// gmLoadHudOnlineRewardConfig 每次结算现读 gm-config.json 的 hudOnlineReward。
func gmLoadHudOnlineRewardConfig() gmHudOnlineRewardConfig {
	config := gmHudOnlineRewardConfig{FallbackToPVF: true}
	data, _, err := gmReadFirstAvailable(gmGmConfigPath(), "configs/gm-config.json")
	if err != nil {
		return config
	}
	var raw struct {
		HudOnlineReward *struct {
			Enabled       *bool              `json:"enabled"`
			FallbackToPVF *bool              `json:"fallbackToPVF"`
			Daily         []gmRawRewardStage `json:"daily"`
			Period        []gmRawRewardStage `json:"period"`
		} `json:"hudOnlineReward"`
	}
	if err := json.Unmarshal(data, &raw); err != nil || raw.HudOnlineReward == nil {
		return config
	}
	cfg := raw.HudOnlineReward
	if cfg.Enabled != nil {
		config.Enabled = *cfg.Enabled
	}
	if cfg.FallbackToPVF != nil {
		config.FallbackToPVF = *cfg.FallbackToPVF
	}
	copyStages := func(dst *[4][]gmRewardEntry, stages []gmRawRewardStage, label string) {
		for i := 0; i < 4 && i < len(stages); i++ {
			if len(stages[i].rewards) == 0 {
				if !stages[i].isNull {
					config.Warnings = append(config.Warnings, fmt.Sprintf("hudOnlineReward.%s 第 %d 档奖励非法，已跳过", label, i+1))
				}
				continue
			}
			dst[i] = stages[i].rewards
		}
	}
	copyStages(&config.Daily, cfg.Daily, "daily")
	copyStages(&config.Period, cfg.Period, "period")
	if config.Enabled && gmHudStagesEmpty(&config) {
		config.Warnings = append(config.Warnings, "hudOnlineReward.enabled=true 但没有任何有效奖励，已回退 PVF")
	}
	return config
}

func gmHudStagesEmpty(config *gmHudOnlineRewardConfig) bool {
	for i := 0; i < 4; i++ {
		if len(config.Daily[i]) > 0 || len(config.Period[i]) > 0 {
			return false
		}
	}
	return true
}

// gmOrdinaryAttendanceGrants 返回 331 第 day 天的奖励。
// useConfig=false 表示调用方应回退 PVF 原奖励；useConfig=true 且 grants 为空表示该天不发奖。
func gmOrdinaryAttendanceGrants(config gmAttendanceRewardConfig, day int) (grants []gmRewardEntry, useConfig bool) {
	if !config.Enabled || len(config.Days) == 0 {
		return nil, false
	}
	if entries, ok := config.Days[day]; ok && len(entries) > 0 {
		return entries, true
	}
	if config.FallbackToPVF {
		return nil, false
	}
	return []gmRewardEntry{}, true
}

// gmHudOnlineGrants 返回 228 某档奖励。kind="daily" 或 "period"，index=0..3。
func gmHudOnlineGrants(config gmHudOnlineRewardConfig, kind string, index int) (grants []gmRewardEntry, useConfig bool) {
	if !config.Enabled || gmHudStagesEmpty(&config) {
		return nil, false
	}
	if index < 0 || index > 3 {
		return nil, false
	}
	if kind == "period" {
		if len(config.Period[index]) > 0 {
			return config.Period[index], true
		}
	} else if len(config.Daily[index]) > 0 {
		return config.Daily[index], true
	}
	if config.FallbackToPVF {
		return nil, false
	}
	return []gmRewardEntry{}, true
}

// gmStackableMailAttachment 把一条物品奖励解析成可邮寄附件（只允许可堆叠物品）。
func (s *Service) gmStackableMailAttachment(itemID, count int64, now time.Time) (dnfrepo.MailAttachment, error) {
	items, err := s.currentPVFItemCatalog()
	if err != nil {
		return dnfrepo.MailAttachment{}, err
	}
	definition, err := items.ResolveItem(uint32(itemID))
	if err != nil {
		return dnfrepo.MailAttachment{}, err
	}
	if definition.Kind != dungeonDropItemStackable {
		return dnfrepo.MailAttachment{}, fmt.Errorf("物品 %d 不是可堆叠物品，无法邮寄", itemID)
	}
	definition, err = currentPVFItemDefinitionForGrantAt(definition, now)
	if err != nil {
		return dnfrepo.MailAttachment{}, err
	}
	return dnfrepo.MailAttachment{ItemID: itemID, Count: count, ExpireAt: definition.ExpirationDate}, nil
}

// gmDeliverEventRewards 按归一化奖励发一次活动奖励，返回邮件 id、点券数、是否已发。
//   - 物品/金币 -> 系统邮件（与活动领取状态同事务提交，失败则整个领取回滚）。
//   - 点券 -> 账号钱包 account_cera（调用方在结算事务内落库）。
//   - 全部奖励非法/为空时返回 delivered=false，调用方可回退 PVF。
func (s *Service) gmDeliverEventRewards(
	ctx context.Context,
	accounts dnfrepo.AccountRepository,
	mailboxes dnfrepo.MailboxRepository,
	characterID string,
	grants []gmRewardEntry,
	title, body, source string,
	now time.Time,
) (mailID string, cera int64, delivered bool, err error) {
	var attachments []dnfrepo.MailAttachment
	var gold int64
	itemCount := 0
	for _, grant := range grants {
		switch grant.Kind {
		case gmRewardItem:
			if itemCount >= gmEventRewardMaxItems {
				continue
			}
			attachment, attachErr := s.gmStackableMailAttachment(grant.ItemID, grant.Count, now)
			if attachErr != nil {
				return "", 0, false, attachErr
			}
			attachments = append(attachments, attachment)
			itemCount++
		case gmRewardGold:
			if grant.Count > 0 {
				if gold > math.MaxInt32-grant.Count {
					gold = math.MaxInt32
				} else {
					gold += grant.Count
				}
			}
		case gmRewardCera:
			if grant.Count > 0 {
				if cera > gmEventRewardMaxCera-grant.Count {
					cera = gmEventRewardMaxCera
				} else {
					cera += grant.Count
				}
			}
		}
	}
	if len(attachments) == 0 && gold <= 0 && cera <= 0 {
		return "", 0, false, nil
	}
	if len(attachments) > 0 || gold > 0 {
		if accounts == nil || mailboxes == nil {
			return "", 0, false, fmt.Errorf("邮件仓储不可用")
		}
		mailID, err = dnfrepo.AppendSystemMail(ctx, mailboxes, dnfrepo.SystemMailDelivery{
			RecipientCharacterID: characterID,
			Title:                title,
			Body:                 gmEventRewardMailBody(body, cera),
			Source:               source,
			CreatedAt:            now,
			Attachments:          attachments,
			Gold:                 gold,
		})
		if err != nil {
			return "", 0, false, err
		}
	}
	return mailID, cera, true, nil
}

func gmEventRewardMailBody(body string, cera int64) string {
	text := strings.TrimSpace(body)
	if cera > 0 {
		if text == "" {
			text = fmt.Sprintf("奖励已发放，点券 +%d 已直接到账。", cera)
		} else {
			text = fmt.Sprintf("%s点券 +%d 已直接到账。", text, cera)
		}
	}
	return text
}

// gmApplyAccountCeraMetadata 把点券累加进账号 metadata（account_cera），返回新余额。
// 返回 0 表示客户端钱包上限已到，不需要再写库。
func gmApplyAccountCeraMetadata(account *dnfrepo.AccountRecord, amount int64) (int64, error) {
	if account == nil || amount <= 0 {
		return 0, nil
	}
	balance, err := strconv.ParseInt(strings.TrimSpace(account.Metadata[gmEventRewardCeraMetadataKey]), 10, 64)
	if err != nil {
		balance = 0
	}
	limit := int64(dnfcerashop.MaxWalletBalance)
	if limit <= 0 {
		limit = math.MaxInt32
	}
	next := balance + amount
	if next > limit {
		next = limit
	}
	if next <= balance {
		return 0, nil
	}
	if account.Metadata == nil {
		account.Metadata = map[string]string{}
	}
	account.Metadata[gmEventRewardCeraMetadataKey] = strconv.FormatInt(next, 10)
	return next, nil
}

// gmRewardKindLabel 用于中文日志。
func gmRewardKindLabel(kind gmRewardKind) string {
	switch kind {
	case gmRewardItem:
		return "物品"
	case gmRewardGold:
		return "金币"
	case gmRewardCera:
		return "点券"
	default:
		return string(kind)
	}
}

// gmEventRewardPVFItem 把 PVF 原奖励转成统一的奖励条目（用于配置缺失/非法时兜底）。
func gmEventRewardPVFItem(reward dnfonlineevent.AttendancePVFItemReward) []gmRewardEntry {
	if reward.ItemID <= 0 || reward.Count <= 0 {
		return nil
	}
	return []gmRewardEntry{{Kind: gmRewardItem, ItemID: reward.ItemID, Count: reward.Count}}
}
