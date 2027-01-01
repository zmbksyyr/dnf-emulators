package dnfbridge

// 本文件是「团本奖励热配置」（gm-config.json 顶层 `raidReward`）的服务端消费点。
//
// 背景与通道：
//
//	本地配置文件 `gm/gm-config.json` 顶层键 `raidReward`。
//	游戏服在**每一次新奖励计划冻结**时现读该文件（与 `abyss_drop_hotconfig.go`
//	同一套 `gmReadFirstAvailable(gmGmConfigPath(), "configs/gm-config.json")` 通道），
//	改文件/后台保存后下一次冻结立即生效，不需要重启、重连或动客户端。
//
// 配置语义（与 SPEC §1/§2 对齐）：
//
//  1. 团本键：`anton`(Mode 1)、`luke`(Mode 2)、`fiendwar`(Mode 3，仅阶段 0)；
//     阶段键 `"0"`/`"1"`；牌型键 `normal`（普通牌，客户端 Kind=1，plan Type=`party_card`）、
//     `gold`（金牌，客户端 Kind=0，plan Type=`party_card_gold`，receipt Kind=5）；
//     格子键 `"0"`..`"3"` 对应四张牌的牌位。
//  2. 权重是**整数权重**（不是百分比）：同一槽内按权重归一化，roll(sum) 抽 1 条。
//  3. 槽数组为空/缺失/`enabled:false`/整条坏 JSON ⇒ 该槽（或整体）完全回退现有 PVF
//     默认奖励 + fixbatch13 固定 2 倍。**不能部分合并**：一个槽要么配置池整体覆盖 PVF，
//     要么空走 PVF。
//  4. 单条目：`itemId` 正整数；`count` 基础数量 1~32767（冻结后仍走现有
//     `scaleRaidRewardPlan` ×2）；`weight` 整数 1~1000000。非法条目丢弃，不拖垮整份配置。
//
// 本文件只负责：现读、解析归一化、槽查找、加权抽取、把一条配置条目展开成冻结计划；
// 接线（普通牌/金牌冻结与发奖）在 raid_reward_card_online.go / raid_reward_flow.go。

import (
	"crypto/sha256"
	"encoding/json"
	"math"
	"strconv"
	"strings"
	"time"

	"longheng.io/server/internal/modules/dnf/raid"
)

const (
	// raidRewardConfigKey 是 gm-config.json 的顶层键（与 GM 后台一致）。
	raidRewardConfigKey = "raidReward"

	// raidRewardSlotCount 是四张牌的牌位数（0..3）。
	raidRewardSlotCount = 4
	// raidRewardMaxEntriesPerSlot 是单个槽允许的条目上限（SPEC §2：1~20 条）。
	raidRewardMaxEntriesPerSlot = 20
	// raidRewardMaxWeight 是单条权重上限（权重和上限 1,000,000）。
	raidRewardMaxWeight = 1_000_000
	// raidRewardMaxEntryCount 是条目基础数量上限；×2 后不得超过线路 u16。
	raidRewardMaxEntryCount = 32767

	// raidRewardChoiceNormal 是普通牌计划 Choice.Type（与现有 PVF 普通牌一致）。
	raidRewardChoiceNormal = "party_card"
	// raidRewardChoiceGold 是金牌计划 Choice.Type（服务端内部类型，对应 receipt Kind=5）。
	raidRewardChoiceGold = "party_card_gold"

	// raidRewardKindNormal / raidRewardKindGold 是配置里的牌型键。
	raidRewardKindNormal = "normal"
	raidRewardKindGold   = "gold"

	// raidRewardReceiptKindGold 是金牌回执 kind（与普通牌 kind=1 互不冲突）。
	raidRewardReceiptKindGold byte = 5
)

// raidRewardHotEntry 是归一化后的一条配置奖励。
type raidRewardHotEntry struct {
	ItemID uint32
	Count  uint32
	Weight uint32
}

// raidRewardHotConfig 是归一化后的热配置（消费点每次现读，不长期持有）。
//
// 索引：raidKey → phase 字符串 → kind → slot(0..3) → 条目池。
type raidRewardHotConfig struct {
	Enabled bool
	Raids   map[string]map[string]map[string]map[uint8][]raidRewardHotEntry

	Source      string
	ConfigFound bool
	UpdatedAt   string
	UpdatedBy   string
	// Invalid 非空 = 某些键/条目非法并已回退（事件/诊断点名，不静默）。
	Invalid []string
}

// raidRewardConfigKeyForMode 把游戏服 Mode 映射到配置团本键；未知 Mode 返回空串。
func raidRewardConfigKeyForMode(mode byte) string {
	switch mode {
	case 1:
		return "anton"
	case 2:
		return "luke"
	case 3:
		return "fiendwar"
	}
	return ""
}

// active 报告本次冻结是否真的按热配置覆盖奖励。
func (h raidRewardHotConfig) active() bool { return h.ConfigFound && h.Enabled }

// slotEntries 返回 (raid, phase, kind, slot) 对应的条目池；未配置/空/禁用返回 nil。
func (h raidRewardHotConfig) slotEntries(raidKey string, phase byte, kind string, slot uint8) []raidRewardHotEntry {
	if !h.active() || raidKey == "" || slot >= raidRewardSlotCount {
		return nil
	}
	phases, ok := h.Raids[raidKey]
	if !ok {
		return nil
	}
	slots, ok := phases[strconv.Itoa(int(phase))]
	if !ok {
		return nil
	}
	kinds, ok := slots[kind]
	if !ok {
		return nil
	}
	return kinds[slot]
}

// raidRewardWeightSum 求一个槽的权重和（≤0 视为空池，回退 PVF）。
func raidRewardWeightSum(entries []raidRewardHotEntry) int64 {
	sum := int64(0)
	for _, e := range entries {
		if e.Weight > 0 {
			sum += int64(e.Weight)
		}
	}
	return sum
}

// pickRaidRewardHotEntry 按权重在槽内抽 1 条。roll 必须落在 [0, sum)；
// 空池/非法 roll 返回 ok=false。
func pickRaidRewardHotEntry(entries []raidRewardHotEntry, roll int64) (raidRewardHotEntry, bool) {
	sum := raidRewardWeightSum(entries)
	if sum <= 0 || roll < 0 {
		return raidRewardHotEntry{}, false
	}
	pick := roll % sum
	cum := int64(0)
	for _, e := range entries {
		if e.Weight <= 0 {
			continue
		}
		cum += int64(e.Weight)
		if pick < cum {
			return e, true
		}
	}
	return entries[len(entries)-1], true
}

// readRaidRewardHotConfig 解析 gm-config.json 字节流（只取 `raidReward` 键）。
//
// 口径与 abyssDrop 一致：缺键/坏 JSON/`enabled:false` ⇒ 整体 off；单个条目或子键非法
// 只丢弃该条目/子键并记进 Invalid，不会因为一处笔误把整份热配置静默关掉。
func readRaidRewardHotConfig(data []byte) raidRewardHotConfig {
	hot := raidRewardHotConfig{Raids: map[string]map[string]map[string]map[uint8][]raidRewardHotEntry{}}
	if len(data) == 0 {
		return hot
	}
	var root map[string]json.RawMessage
	if err := json.Unmarshal(data, &root); err != nil {
		return hot
	}
	raw, found := root[raidRewardConfigKey]
	if !found {
		return hot
	}
	hot.ConfigFound = true
	var fields map[string]json.RawMessage
	if err := json.Unmarshal(raw, &fields); err != nil {
		return hot
	}
	if raw, ok := fields["enabled"]; ok {
		if err := json.Unmarshal(raw, &hot.Enabled); err != nil {
			hot.Invalid = append(hot.Invalid, "enabled")
		}
	}
	readString := func(name string, target *string) {
		if raw, ok := fields[name]; ok {
			if err := json.Unmarshal(raw, target); err != nil {
				hot.Invalid = append(hot.Invalid, name)
			} else {
				*target = strings.TrimSpace(*target)
			}
		}
	}
	readString("updatedAt", &hot.UpdatedAt)
	readString("updatedBy", &hot.UpdatedBy)

	rawRaids, ok := fields["raids"]
	if !ok {
		return hot
	}
	var raids map[string]json.RawMessage
	if err := json.Unmarshal(rawRaids, &raids); err != nil {
		hot.Invalid = append(hot.Invalid, "raids")
		return hot
	}
	for raidKey, rawPhases := range raids {
		if !validRaidRewardRaidKey(raidKey) {
			hot.Invalid = append(hot.Invalid, "raids:"+raidKey)
			continue
		}
		var phases map[string]json.RawMessage
		if err := json.Unmarshal(rawPhases, &phases); err != nil {
			hot.Invalid = append(hot.Invalid, "raids:"+raidKey)
			continue
		}
		raidOut := map[string]map[string]map[uint8][]raidRewardHotEntry{}
		for phaseKey, rawKinds := range phases {
			phase, err := strconv.Atoi(strings.TrimSpace(phaseKey))
			if err != nil || phase < 0 || phase > 1 || (raidKey == "fiendwar" && phase != 0) {
				hot.Invalid = append(hot.Invalid, "raids:"+raidKey+":"+phaseKey)
				continue
			}
			var kinds map[string]json.RawMessage
			if err := json.Unmarshal(rawKinds, &kinds); err != nil {
				hot.Invalid = append(hot.Invalid, "raids:"+raidKey+":"+phaseKey)
				continue
			}
			phaseOut := map[string]map[uint8][]raidRewardHotEntry{}
			for kind, rawSlots := range kinds {
				if kind != raidRewardKindNormal && kind != raidRewardKindGold {
					hot.Invalid = append(hot.Invalid, "raids:"+raidKey+":"+phaseKey+":"+kind)
					continue
				}
				var slots map[string]json.RawMessage
				if err := json.Unmarshal(rawSlots, &slots); err != nil {
					hot.Invalid = append(hot.Invalid, "raids:"+raidKey+":"+phaseKey+":"+kind)
					continue
				}
				kindOut := map[uint8][]raidRewardHotEntry{}
				for slotKey, rawEntries := range slots {
					slot, err := strconv.Atoi(strings.TrimSpace(slotKey))
					if err != nil || slot < 0 || slot >= raidRewardSlotCount {
						hot.Invalid = append(hot.Invalid, "raids:"+raidKey+":"+phaseKey+":"+kind+":"+slotKey)
						continue
					}
					entries, invalid := parseRaidRewardHotEntries(rawEntries)
					if len(invalid) > 0 {
						hot.Invalid = append(hot.Invalid, "raids:"+raidKey+":"+phaseKey+":"+kind+":"+slotKey+":"+strings.Join(invalid, ","))
					}
					if len(entries) > 0 {
						kindOut[uint8(slot)] = entries
					}
				}
				if len(kindOut) > 0 {
					phaseOut[kind] = kindOut
				}
			}
			if len(phaseOut) > 0 {
				raidOut[phaseKey] = phaseOut
			}
		}
		if len(raidOut) > 0 {
			hot.Raids[raidKey] = raidOut
		}
	}
	return hot
}

// validRaidRewardRaidKey 校验团本键（SPEC §1 映射表）。
func validRaidRewardRaidKey(raidKey string) bool {
	switch raidKey {
	case "anton", "luke", "fiendwar":
		return true
	}
	return false
}

// parseRaidRewardHotEntries 解析一个槽的条目数组；非法条目丢弃并在 invalid 里点名。
// 同槽重复 itemId 只保留第一条；权重和必须 >0，否则整槽视为空（回退 PVF）。
func parseRaidRewardHotEntries(raw json.RawMessage) ([]raidRewardHotEntry, []string) {
	var entries []struct {
		ItemID *uint32 `json:"itemId"`
		Count  *uint32 `json:"count"`
		Weight *uint32 `json:"weight"`
	}
	if err := json.Unmarshal(raw, &entries); err != nil {
		return nil, []string{"entries"}
	}
	invalid := make([]string, 0)
	out := make([]raidRewardHotEntry, 0, len(entries))
	seen := map[uint32]bool{}
	for i, e := range entries {
		itemOK := e.ItemID != nil && *e.ItemID > 0
		countOK := e.Count != nil && *e.Count >= 1 && *e.Count <= raidRewardMaxEntryCount
		weightOK := e.Weight != nil && *e.Weight >= 1 && *e.Weight <= raidRewardMaxWeight
		if !itemOK || !countOK || !weightOK {
			invalid = append(invalid, strconv.Itoa(i))
			continue
		}
		if seen[*e.ItemID] {
			invalid = append(invalid, strconv.Itoa(i)+":dup")
			continue
		}
		if len(out) >= raidRewardMaxEntriesPerSlot {
			invalid = append(invalid, strconv.Itoa(i)+":cap")
			continue
		}
		seen[*e.ItemID] = true
		out = append(out, raidRewardHotEntry{ItemID: *e.ItemID, Count: *e.Count, Weight: *e.Weight})
	}
	if raidRewardWeightSum(out) <= 0 {
		return nil, invalid
	}
	return out, invalid
}

// gmLoadRaidRewardHotConfig 现读 gm-config.json 的 `raidReward`（每次冻结现读，热生效）。
// 路径与 gm_announce/abyssDrop 同源：`DNFBRIDGE_GM_CONFIG_PATH` → `gm/gm-config.json`
// → `configs/gm-config.json` 兜底。读不到/坏 JSON 一律返回 off 零值，不影响发奖。
func gmLoadRaidRewardHotConfig() raidRewardHotConfig {
	data, path, err := gmReadFirstAvailable(gmGmConfigPath(), "configs/gm-config.json")
	if err != nil {
		return raidRewardHotConfig{Raids: map[string]map[string]map[string]map[uint8][]raidRewardHotEntry{}}
	}
	hot := readRaidRewardHotConfig(data)
	hot.Source = path
	hot.ConfigFound = true
	return hot
}

// buildRaidRewardHotPlan 把一条配置条目展开成冻结前计划：
// 先用 catalog 展开容器（支持随机容器）→ 各叶子数量 × entry.Count → 同 itemId 合并 →
// Choice 按现有口径填 Type/Rank/Weight/ContainerID/Flags=0，Fingerprint 按
// Choice+Rewards JSON 口径计算。**不做 ×2**：调用方随后继续走现有 `scaleRaidRewardPlan`。
func buildRaidRewardHotPlan(
	catalog *pvfDungeonDropCatalog,
	entry raidRewardHotEntry,
	choiceType string,
	rank byte,
	roll func(int64) (int64, error),
	now time.Time,
) (currentAntonRewardPlan, error) {
	rewards, err := resolveCurrentRaidRewardContents(catalog, entry.ItemID, roll, now)
	if err != nil {
		return currentAntonRewardPlan{}, err
	}
	if len(rewards) == 0 || len(rewards) > 255 {
		return currentAntonRewardPlan{}, raid.ErrRewardReceipt
	}
	merged := map[uint32]currentBoosterReward{}
	order := make([]uint32, 0, len(rewards))
	for _, reward := range rewards {
		total := uint64(reward.Count) * uint64(entry.Count)
		if total == 0 || total > math.MaxUint16 {
			return currentAntonRewardPlan{}, raid.ErrRewardReceipt
		}
		existing, ok := merged[reward.Definition.ItemID]
		if !ok {
			existing = reward
			existing.Count = uint32(total)
			order = append(order, reward.Definition.ItemID)
		} else {
			combined := uint64(existing.Count) + total
			if combined == 0 || combined > math.MaxUint16 {
				return currentAntonRewardPlan{}, raid.ErrRewardReceipt
			}
			existing.Count = uint32(combined)
		}
		merged[reward.Definition.ItemID] = existing
	}
	final := make([]currentBoosterReward, 0, len(order))
	for _, id := range order {
		final = append(final, merged[id])
	}
	choice := raid.AntonRewardChoice{
		Type:        choiceType,
		Rank:        int(rank),
		Weight:      entry.Weight,
		ContainerID: entry.ItemID,
		Flags:       0,
	}
	encoded, err := json.Marshal(struct {
		Choice  raid.AntonRewardChoice
		Rewards []currentBoosterReward
	}{choice, final})
	if err != nil {
		return currentAntonRewardPlan{}, err
	}
	return currentAntonRewardPlan{Choice: choice, Rewards: final, Fingerprint: sha256.Sum256(encoded)}, nil
}

// resolveRaidRewardHotPlan 是冻结点的统一入口：现读热配置 → 查槽 → 加权抽 1 条 →
// 展开成计划。未配置/空槽/禁用/坏配置/条目无法展开 ⇒ ok=false，调用方回退 PVF 原路径。
func resolveRaidRewardHotPlan(
	catalog *pvfDungeonDropCatalog,
	mode byte,
	phase byte,
	kind string,
	slot uint8,
	choiceType string,
	rank byte,
	roll func(int64) (int64, error),
	now time.Time,
) (currentAntonRewardPlan, bool) {
	hot := gmLoadRaidRewardHotConfig()
	entries := hot.slotEntries(raidRewardConfigKeyForMode(mode), phase, kind, slot)
	if len(entries) == 0 {
		return currentAntonRewardPlan{}, false
	}
	sum := raidRewardWeightSum(entries)
	if sum <= 0 {
		return currentAntonRewardPlan{}, false
	}
	draw, err := roll(sum)
	if err != nil || draw < 0 {
		return currentAntonRewardPlan{}, false
	}
	entry, ok := pickRaidRewardHotEntry(entries, draw)
	if !ok {
		return currentAntonRewardPlan{}, false
	}
	plan, err := buildRaidRewardHotPlan(catalog, entry, choiceType, rank, roll, now)
	if err != nil {
		return currentAntonRewardPlan{}, false
	}
	return plan, true
}
