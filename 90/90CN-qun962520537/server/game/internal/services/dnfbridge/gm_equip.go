package dnfbridge

// Equipment preset (loadout) GM commands.
//
//   //equip save <n>        record current worn ordinary equipment (slots 12..23)
//   //equip load <n>        wear the preset atomically: resolve every item first,
//                           abort without mutation if any item is missing
//   //equip list            list saved presets
//   //equip off <slot|all>  debug: unequip ordinary equipment into the bag
//   //equip inherit ...     see gm_inherit.go
//
// Presets live in MySQL table dnf_loadout_presets. identity_hex is the full
// attribute fingerprint used to find the exact item (itemId + reinforce +
// enchant + emblem + quality) inside the bag. Moves go through op19 and only
// change list/slot; no row is ever deleted.

import (
	"context"
	"database/sql"
	"encoding/binary"
	"encoding/hex"
	"fmt"
	"strconv"
	"strings"
	"sync"

	dnfrepo "longheng.io/server/internal/modules/dnf/repository"
)

// gmEquipmentIdentity is the comparable attribute fingerprint of one item.
type gmEquipmentIdentity struct {
	ItemID      uint32
	QualitySeed uint32
	ExtData     byte
	Durability  uint16
	SealFlag    byte
	ValueA      uint32
	Byte12      byte
	Byte13      byte
	Marker16    uint16
	EmblemData  [9]byte
}

// gmLoadoutRow is one row of dnf_loadout_presets.
type gmLoadoutRow struct {
	SlotIndex   int
	ListType    byte
	ItemID      int64
	ItemName    string
	IdentityHex string
}

// gmEquipLoadMove is a pre-checked move waiting for execution.
type gmEquipLoadMove struct {
	row     gmLoadoutRow
	bagSlot int16
}

var (
	gmLoadoutDBMu   sync.Mutex
	gmLoadoutDB     *sql.DB
	gmLoadoutDBErr  error
	gmLoadoutDBInit bool
)

// gmLoadoutDatabase lazily opens the preset DB (reuses the account API DSN).
func (s *Service) gmLoadoutDatabase() (*sql.DB, error) {
	gmLoadoutDBMu.Lock()
	defer gmLoadoutDBMu.Unlock()
	if gmLoadoutDBInit {
		return gmLoadoutDB, gmLoadoutDBErr
	}
	gmLoadoutDBInit = true
	dsn := strings.TrimSpace(s.options.accountAPIDSN)
	if dsn == "" {
		gmLoadoutDBErr = fmt.Errorf("loadout store requires DNFBRIDGE_ACCOUNT_API_DSN")
		return nil, gmLoadoutDBErr
	}
	db, err := sql.Open("mysql", dsn)
	if err != nil {
		gmLoadoutDBErr = err
		return nil, err
	}
	create := `CREATE TABLE IF NOT EXISTS dnf_loadout_presets (
		character_id VARCHAR(64) NOT NULL,
		preset_index INT NOT NULL,
		slot_index INT NOT NULL,
		list_type INT NOT NULL DEFAULT 3,
		item_id BIGINT NOT NULL DEFAULT 0,
		item_name VARCHAR(255) NOT NULL DEFAULT '',
		reinforce INT NOT NULL DEFAULT 0,
		ext_data INT NOT NULL DEFAULT 0,
		quality_seed BIGINT NOT NULL DEFAULT 0,
		durability INT NOT NULL DEFAULT 0,
		seal_flag INT NOT NULL DEFAULT 0,
		value_a BIGINT NOT NULL DEFAULT 0,
		byte12 INT NOT NULL DEFAULT 0,
		byte13 INT NOT NULL DEFAULT 0,
		amplify_type INT NOT NULL DEFAULT 0,
		marker16 INT NOT NULL DEFAULT 0,
		amplify INT NOT NULL DEFAULT 0,
		enchant_json TEXT NULL,
		emblems_json TEXT NULL,
		identity_hex VARCHAR(255) NOT NULL DEFAULT '',
		raw_entry LONGBLOB NULL,
		updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
		PRIMARY KEY (character_id, preset_index, slot_index)
	)`
	if _, err := db.Exec(create); err != nil {
		gmLoadoutDBErr = err
		return nil, err
	}
	gmLoadoutDB = db
	return db, nil
}

func gmEquipmentEntryKey(slot int16) string {
	return strconv.Itoa(int(slot))
}

func gmIdentityFromEntry(entry currentItemListEntry) gmEquipmentIdentity {
	var identity gmEquipmentIdentity
	raw := entry.data[:]
	if len(raw) < 0x45 {
		return identity
	}
	identity.ItemID = binary.LittleEndian.Uint32(raw[0x02:0x06])
	identity.QualitySeed = binary.LittleEndian.Uint32(raw[0x06:0x0A])
	identity.ExtData = raw[0x0A]
	identity.Durability = binary.LittleEndian.Uint16(raw[0x0B:0x0D])
	identity.SealFlag = raw[0x0D]
	identity.ValueA = binary.LittleEndian.Uint32(raw[0x0E:0x12])
	identity.Byte12 = raw[0x12]
	identity.Byte13 = raw[0x13]
	identity.Marker16 = binary.LittleEndian.Uint16(raw[0x14:0x16])
	copy(identity.EmblemData[:], raw[0x3C:0x45])
	return identity
}

func gmIdentityHex(identity gmEquipmentIdentity) string {
	buf := make([]byte, 0, 30)
	var word [4]byte
	binary.LittleEndian.PutUint32(word[:], identity.ItemID)
	buf = append(buf, word[:]...)
	binary.LittleEndian.PutUint32(word[:], identity.QualitySeed)
	buf = append(buf, word[:]...)
	buf = append(buf, identity.ExtData, 0, 0)
	binary.LittleEndian.PutUint16(word[:2], identity.Durability)
	buf = append(buf, word[0], word[1], identity.SealFlag)
	binary.LittleEndian.PutUint32(word[:], identity.ValueA)
	buf = append(buf, word[:]...)
	buf = append(buf, identity.Byte12, identity.Byte13)
	binary.LittleEndian.PutUint16(word[:2], identity.Marker16)
	buf = append(buf, word[0], word[1])
	buf = append(buf, identity.EmblemData[:]...)
	return hex.EncodeToString(buf)
}

// gmIdentityFromHex reverses gmIdentityHex so a preset saved by an older build
// (identity_hex is persisted, never rewritten) can still be compared with the
// durability-independent fingerprint below. The saved strict fingerprint is
// intentionally left untouched: only the *matching* policy is relaxed.
func gmIdentityFromHex(value string) (gmEquipmentIdentity, bool) {
	raw, err := hex.DecodeString(strings.TrimSpace(value))
	if err != nil || len(raw) < 31 {
		return gmEquipmentIdentity{}, false
	}
	var identity gmEquipmentIdentity
	identity.ItemID = binary.LittleEndian.Uint32(raw[0:4])
	identity.QualitySeed = binary.LittleEndian.Uint32(raw[4:8])
	identity.ExtData = raw[8]
	// raw[9] and raw[10] are the two padding zeros written by gmIdentityHex.
	identity.Durability = binary.LittleEndian.Uint16(raw[11:13])
	identity.SealFlag = raw[13]
	identity.ValueA = binary.LittleEndian.Uint32(raw[14:18])
	identity.Byte12 = raw[18]
	identity.Byte13 = raw[19]
	identity.Marker16 = binary.LittleEndian.Uint16(raw[20:22])
	copy(identity.EmblemData[:], raw[22:31])
	return identity, true
}

// gmIdentityLooseHex is the durability-independent matching fingerprint.
//
// Durability is the only field that changes from normal play (wearing an item
// lowers it, the repair NPC restores it), so a preset saved before the item was
// worn/repaired no longer matches the strict fingerprint. Everything here is
// stable for the same physical item: item template, quality seed, reinforcement
// byte (ExtData), seal/bind flag, enchant value (ValueA), the two option bytes,
// the marker word and the emblem/socket vector. The saved identity_hex keeps the
// old strict encoding; the loose hex is only used for lookups.
func gmIdentityLooseHex(identity gmEquipmentIdentity) string {
	raw, err := hex.DecodeString(gmIdentityHex(identity))
	if err != nil || len(raw) < 31 {
		return gmIdentityHex(identity)
	}
	raw[11] = 0
	raw[12] = 0
	return hex.EncodeToString(raw)
}

func gmEnchantJSON(identity gmEquipmentIdentity) string {
	return fmt.Sprintf(`{"valueA":%d,"byte12":%d}`, identity.ValueA, identity.Byte12)
}

func gmEmblemsJSON(identity gmEquipmentIdentity) string {
	return fmt.Sprintf(`{"data":"%s"}`, hex.EncodeToString(identity.EmblemData[:]))
}

func (s *Service) gmEquipUsage() string {
	return strings.Join([]string{
		"[GM] 换装命令：",
		"//equip save <号> 记录当前穿戴（普通装备 12..23）到预设",
		"//equip load <号> 按预设换装（缺任何一件整体不动）",
		"//equip list 查看已保存预设",
		"//equip off <槽|all> 卸下普通装备（调试）",
		"//equip inherit <源槽> <目标槽> [all] 装备继承",
	}, "\n")
}

func gmPresetIndexArg(args []string, position int) int {
	if len(args) <= position {
		return 0
	}
	value, err := strconv.Atoi(strings.TrimSpace(args[position]))
	if err != nil || value <= 0 || value > 9 {
		return 0
	}
	return value
}

// gmPresetSlotArg parses an optional equipment slot (12..23) at args[position].
// Returns 0 when absent so callers can fall back to "whole loadout".
func gmPresetSlotArg(args []string, position int) int {
	if len(args) <= position {
		return 0
	}
	value, err := strconv.Atoi(strings.TrimSpace(args[position]))
	if err != nil || value < 12 || value > 23 {
		return 0
	}
	return value
}

// gmEquip is the `//equip` entry point.
func (s *Service) gmEquip(session *gameSession, args []string) string {
	if len(args) == 0 {
		return s.gmEquipUsage()
	}
	switch strings.ToLower(strings.TrimSpace(args[0])) {
	case "save":
		index := gmPresetIndexArg(args, 1)
		if index == 0 {
			return "[GM] 用法：//equip save <1-9> [槽位]（槽位可选：只登记该部位）"
		}
		return s.gmEquipSave(session, index, gmPresetSlotArg(args, 2))
	case "load", "use", "apply":
		index := gmPresetIndexArg(args, 1)
		if index == 0 {
			return "[GM] 用法：//equip load <1-9>"
		}
		return s.gmEquipLoad(session, index)
	case "list":
		return s.gmEquipList(session)
	case "off", "unequip":
		return s.gmEquipUnequip(session, args[1:])
	case "inherit", "transfer":
		return s.gmEquipInherit(session, args[1:])
	case "help", "?":
		return s.gmEquipUsage()
	default:
		return "[GM] 未知换装子命令；" + s.gmEquipUsage()
	}
}

// gmEquipSave records current worn ordinary equipment into a preset.
// slotFilter > 0 records only that one slot (per-slot registration); 0 records all.
func (s *Service) gmEquipSave(session *gameSession, presetIndex int, slotFilter int) string {
	characterID := selectedCharacterID(session)
	if characterID == 0 {
		return "[GM] 换装失败：没有选中的角色"
	}
	repositories, ok := s.repositoryGroup()
	if !ok || repositories.Equipment == nil {
		return "[GM] 换装失败：装备仓储不可用"
	}
	db, err := s.gmLoadoutDatabase()
	if err != nil {
		return fmt.Sprintf("[GM] 换装失败：预设库不可用 %v", err)
	}
	catalog, _ := s.currentPVFItemCatalog()
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	charID := strconv.Itoa(int(characterID))
	record, found, loadErr := repositories.Equipment.Load(ctx, charID)
	if loadErr != nil || !found {
		return "[GM] 换装失败：读取穿戴表失败"
	}
	type saveRow struct {
		row      gmLoadoutRow
		identity gmEquipmentIdentity
		raw      []byte
	}
	saves := make([]saveRow, 0, 12)
	firstSlot, lastSlot := int16(12), int16(23)
	if slotFilter > 0 {
		firstSlot, lastSlot = int16(slotFilter), int16(slotFilter)
	}
	for slot := firstSlot; slot <= lastSlot; slot++ {
		entry, exists := record.Entries[gmEquipmentEntryKey(slot)]
		if !exists || entry.ItemID <= 0 {
			continue
		}
		projected, ok := currentItemListEntryFromEquipment(entry)
		if !ok {
			continue
		}
		identity := gmIdentityFromEntry(projected)
		name := ""
		if catalog != nil {
			if definition, resolveErr := catalog.ResolveItem(uint32(entry.ItemID)); resolveErr == nil {
				name = definition.Name
			}
		}
		raw := make([]byte, len(projected.data))
		copy(raw, projected.data[:])
		saves = append(saves, saveRow{
			row: gmLoadoutRow{
				SlotIndex:   int(slot),
				ListType:    3,
				ItemID:      int64(entry.ItemID),
				ItemName:    name,
				IdentityHex: gmIdentityHex(identity),
			},
			identity: identity,
			raw:      raw,
		})
	}
	if len(saves) == 0 {
		if slotFilter > 0 {
			return fmt.Sprintf("[GM] 换装登记失败：槽位 %d 当前没有穿戴装备", slotFilter)
		}
		return "[GM] 换装失败：当前没有可记录的普通装备"
	}
	tx, err := db.BeginTx(ctx, nil)
	if err != nil {
		return fmt.Sprintf("[GM] 换装失败：预设库事务失败 %v", err)
	}
	defer func() { _ = tx.Rollback() }()
	if slotFilter == 0 {
		if _, err := tx.ExecContext(ctx, "DELETE FROM dnf_loadout_presets WHERE character_id=? AND preset_index=?", charID, presetIndex); err != nil {
			return fmt.Sprintf("[GM] 换装失败：清理旧预设失败 %v", err)
		}
	}
	for _, item := range saves {
		identity := item.identity
		_, err := tx.ExecContext(ctx, `INSERT INTO dnf_loadout_presets
			(character_id,preset_index,slot_index,list_type,item_id,item_name,reinforce,ext_data,quality_seed,durability,seal_flag,value_a,byte12,byte13,amplify_type,marker16,amplify,enchant_json,emblems_json,identity_hex,raw_entry)
			VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)
			ON DUPLICATE KEY UPDATE list_type=VALUES(list_type),item_id=VALUES(item_id),item_name=VALUES(item_name),
			reinforce=VALUES(reinforce),ext_data=VALUES(ext_data),quality_seed=VALUES(quality_seed),durability=VALUES(durability),
			seal_flag=VALUES(seal_flag),value_a=VALUES(value_a),byte12=VALUES(byte12),byte13=VALUES(byte13),
			amplify_type=VALUES(amplify_type),marker16=VALUES(marker16),amplify=VALUES(amplify),
			enchant_json=VALUES(enchant_json),emblems_json=VALUES(emblems_json),identity_hex=VALUES(identity_hex),raw_entry=VALUES(raw_entry)`,
			charID, presetIndex, item.row.SlotIndex, 3, item.row.ItemID, item.row.ItemName,
			int(identity.ExtData&0x1F), int(identity.ExtData), int(identity.QualitySeed), int(identity.Durability), int(identity.SealFlag),
			int(identity.ValueA), int(identity.Byte12), int(identity.Byte13), int(identity.Byte13), int(identity.Marker16), int(identity.Marker16),
			gmEnchantJSON(identity), gmEmblemsJSON(identity), item.row.IdentityHex, item.raw)
		if err != nil {
			return fmt.Sprintf("[GM] 换装失败：写入预设失败 %v", err)
		}
	}
	if err := tx.Commit(); err != nil {
		return fmt.Sprintf("[GM] 换装失败：提交预设失败 %v", err)
	}
	s.gmEvent(session, "game-gm-equip-save", "preset_index", presetIndex, "count", len(saves), "slot_filter", slotFilter)
	if slotFilter > 0 {
		return fmt.Sprintf("[GM] 预设 %d 已登记槽位 %d（%s）", presetIndex, slotFilter, saves[0].row.ItemName)
	}
	return fmt.Sprintf("[GM] 预设 %d 已保存 %d 件装备（含强化/附魔/徽章完整属性）", presetIndex, len(saves))
}

// gmLoadoutReadRows reads preset rows.
func gmLoadoutReadRows(ctx context.Context, db *sql.DB, characterID string, presetIndex int) ([]gmLoadoutRow, error) {
	rows, err := db.QueryContext(ctx, `SELECT slot_index,list_type,item_id,item_name,identity_hex
		FROM dnf_loadout_presets WHERE character_id=? AND preset_index=? ORDER BY slot_index`, characterID, presetIndex)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	out := make([]gmLoadoutRow, 0, 12)
	for rows.Next() {
		var row gmLoadoutRow
		var listType int
		if err := rows.Scan(&row.SlotIndex, &listType, &row.ItemID, &row.ItemName, &row.IdentityHex); err != nil {
			return nil, err
		}
		row.ListType = byte(listType)
		out = append(out, row)
	}
	return out, rows.Err()
}

// gmEquipLoad wears a preset. 逐行执行：每条预设行都在**自己的角色资产事务**里
// 重新读取最新穿戴+背包，重新做一次 严格→宽松→itemId+品质唯一→itemId 唯一 匹配，
// 命中后立即移动并写库；只有最新状态下都匹配不到才记 missing。
//
// 2026-11-22 现场回归：旧实现先用一次初始背包快照规划出全部 moves，再串行移动。
// 第一次 bag→worn 会把旧穿戴换回源背包槽，后续移动再按初始快照的槽位去搬，
// 槽位里已经换成了别的东西（或已被腾空），于是搬错/失败。逐行实时重规划后，
// 每一行看到的是上一行提交后的真实状态。
func (s *Service) gmEquipLoad(session *gameSession, presetIndex int) string {
	characterID := selectedCharacterID(session)
	if characterID == 0 {
		return "[GM] 换装失败：没有选中的角色"
	}
	repositories, ok := s.repositoryGroup()
	if !ok || repositories.Equipment == nil || repositories.Inventory == nil {
		return "[GM] 换装失败：仓储不可用"
	}
	db, err := s.gmLoadoutDatabase()
	if err != nil {
		return fmt.Sprintf("[GM] 换装失败：预设库不可用 %v", err)
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	charID := strconv.Itoa(int(characterID))
	rows, err := gmLoadoutReadRows(ctx, db, charID, presetIndex)
	if err != nil {
		return fmt.Sprintf("[GM] 换装失败：读取预设出错 %v", err)
	}
	if len(rows) == 0 {
		return fmt.Sprintf("[GM] 换装失败：预设 %d 不存在，先 //equip save %d", presetIndex, presetIndex)
	}
	alreadyWorn := 0
	looseMatched := 0
	fallbackMatched := 0
	movedCount := 0
	missing := make([]string, 0)
	failed := make([]string, 0)
	movedItems := make([]string, 0, len(rows))
	for _, row := range rows {
		name := row.ItemName
		if name == "" {
			name = strconv.FormatInt(row.ItemID, 10)
		}
		result := s.gmEquipLoadRowDirect(ctx, charID, row)
		switch {
		case result.err != nil:
			failed = append(failed, fmt.Sprintf("槽位 %d: %s(%v)", row.SlotIndex, name, result.err))
			s.gmEvent(session, "game-gm-equip-load-row",
				"preset_index", presetIndex, "slot", row.SlotIndex, "item", row.ItemID,
				"from_bag_slot", result.fromBagSlot, "match", result.matchName(),
				"moved", "fail", "error", result.err.Error())
		case result.alreadyWorn:
			alreadyWorn++
			s.gmEvent(session, "game-gm-equip-load-row",
				"preset_index", presetIndex, "slot", row.SlotIndex, "item", row.ItemID,
				"from_bag_slot", -1, "match", result.matchName(), "moved", "skip",
				"reason", "already_worn")
		case result.missing:
			missing = append(missing, fmt.Sprintf("槽位 %d: %s", row.SlotIndex, name))
			s.gmEvent(session, "game-gm-equip-load-row",
				"preset_index", presetIndex, "slot", row.SlotIndex, "item", row.ItemID,
				"from_bag_slot", -1, "match", "none", "moved", "skip", "reason", "missing")
		case result.moved:
			movedCount++
			switch result.match {
			case gmEquipMatchLoose:
				looseMatched++
			case gmEquipMatchItemIDQuality, gmEquipMatchItemID:
				fallbackMatched++
			}
			movedItems = append(movedItems, strconv.FormatInt(row.ItemID, 10))
			s.gmEvent(session, "game-gm-equip-load-row",
				"preset_index", presetIndex, "slot", row.SlotIndex, "item", row.ItemID,
				"from_bag_slot", result.fromBagSlot, "match", result.matchName(), "moved", "ok")
		}
	}
	// 服务端权威落库后，主动把穿戴栏 + 背包全量刷新给客户端（不依赖客户端回包）。
	s.gmRefreshEquipmentAndBag(session, "gm_equip_load")
	s.gmEvent(session, "game-gm-equip-load",
		"preset_index", presetIndex,
		"equipped", alreadyWorn+movedCount,
		"already_worn", alreadyWorn,
		"loose_matched", looseMatched,
		"fallback_matched", fallbackMatched,
		"missing", len(missing), "failed", len(failed),
		"moved_items", strings.Join(movedItems, ","))
	var builder strings.Builder
	fmt.Fprintf(&builder, "[GM] 已换装 %d 件", alreadyWorn+movedCount)
	parts := make([]string, 0, 3)
	if alreadyWorn > 0 {
		parts = append(parts, fmt.Sprintf("其中 %d 件本来就在身上", alreadyWorn))
	}
	if looseMatched > 0 {
		parts = append(parts, fmt.Sprintf("%d 件按宽松匹配", looseMatched))
	}
	if fallbackMatched > 0 {
		parts = append(parts, fmt.Sprintf("%d 件按 itemId 兜底匹配", fallbackMatched))
	}
	if len(parts) > 0 {
		fmt.Fprintf(&builder, "（%s）", strings.Join(parts, "；"))
	}
	if len(failed) > 0 {
		fmt.Fprintf(&builder, "，失败 %d 件（%s）", len(failed), strings.Join(failed, "；"))
	}
	if len(missing) > 0 {
		fmt.Fprintf(&builder, "；缺 %d 件：%s，已跳过（保留当前穿戴）", len(missing), strings.Join(missing, "；"))
	}
	return builder.String()
}

// gmEquipMatchMode 记录一个预设槽位是靠哪一档匹配到的（回执/日志用）。
type gmEquipMatchMode int

const (
	gmEquipMatchNone gmEquipMatchMode = iota
	gmEquipMatchStrict
	gmEquipMatchLoose
	gmEquipMatchItemIDQuality
	gmEquipMatchItemID
)

// loose reports whether the match had to ignore a volatile field (durability).
func (mode gmEquipMatchMode) loose() bool { return mode == gmEquipMatchLoose }

// gmEquipBagCandidate 是背包 list0 里的一件真实物品及其完整指纹。
type gmEquipBagCandidate struct {
	Slot      int16
	Identity  gmEquipmentIdentity
	StrictHex string
}

// gmBagEquipCandidates 读出背包 list0 全部可参与换装的真实物品（不做移动）。
func gmBagEquipCandidates(inventory dnfrepo.InventoryRecord) []gmEquipBagCandidate {
	candidates := make([]gmEquipBagCandidate, 0, len(inventory.Slots))
	for key, stack := range inventory.Slots {
		listText, slotText, ok := strings.Cut(key, ":")
		if !ok || listText != "0" || stack.ItemID <= 0 || stack.Count < 1 {
			continue
		}
		slot, err := strconv.ParseInt(slotText, 10, 16)
		if err != nil || slot <= 0 {
			continue
		}
		entry := currentItemListEntryFromStack(dnfrepo.MainInventoryListType, int16(slot), stack)
		identity := gmIdentityFromEntry(entry)
		candidates = append(candidates, gmEquipBagCandidate{
			Slot:      int16(slot),
			Identity:  identity,
			StrictHex: gmIdentityHex(identity),
		})
	}
	return candidates
}

// gmMatchEquipCandidate 按固定顺序为一条预设行挑选背包候选，绝不猜：
//
//  1. 严格指纹相同（gmIdentityHex，与预设保存时逐字节一致）；
//  2. 宽松指纹相同（gmIdentityLooseHex，忽略耐久——穿过/修过不影响）；
//  3. 同 itemId + 同品质种子，且背包里**唯一**；
//  4. 同 itemId，且背包里**唯一**；
//  5. 都不满足 = 缺件。
//
// 第 2/3/4 档一旦出现多个候选就放弃（宁可报缺件也不误配另一件装备的属性）。
func gmMatchEquipCandidate(candidates []gmEquipBagCandidate, row gmLoadoutRow) (gmEquipBagCandidate, gmEquipMatchMode, bool) {
	preset, ok := gmIdentityFromHex(row.IdentityHex)
	if !ok {
		return gmEquipBagCandidate{}, gmEquipMatchNone, false
	}
	// 严格档：完整指纹相同的两件在属性上不可区分，取第一件即可。
	for _, candidate := range candidates {
		if candidate.StrictHex == row.IdentityHex {
			return candidate, gmEquipMatchStrict, true
		}
	}
	presetLoose := gmIdentityLooseHex(preset)
	loose := make([]gmEquipBagCandidate, 0, 2)
	for _, candidate := range candidates {
		if gmIdentityLooseHex(candidate.Identity) == presetLoose {
			loose = append(loose, candidate)
		}
	}
	if len(loose) == 1 {
		return loose[0], gmEquipMatchLoose, true
	}
	// 宽松档出现多个候选：继续往下降级也必然还是同一批同模板物品（宽松指纹
	// 已包含 itemId+品质种子），因此这里可以安全地交给下面唯一性判定拒绝。
	quality := make([]gmEquipBagCandidate, 0, 2)
	for _, candidate := range candidates {
		if candidate.Identity.ItemID == uint32(row.ItemID) &&
			candidate.Identity.QualitySeed == preset.QualitySeed {
			quality = append(quality, candidate)
		}
	}
	if len(quality) == 1 {
		return quality[0], gmEquipMatchItemIDQuality, true
	}
	itemOnly := make([]gmEquipBagCandidate, 0, 2)
	for _, candidate := range candidates {
		if candidate.Identity.ItemID == uint32(row.ItemID) {
			itemOnly = append(itemOnly, candidate)
		}
	}
	if len(itemOnly) == 1 {
		return itemOnly[0], gmEquipMatchItemID, true
	}
	return gmEquipBagCandidate{}, gmEquipMatchNone, false
}

// gmEquipLoadPlan 是 gmEquipLoad 的只读解析结果：哪些槽位不用动、要移动哪件
// 背包物品、哪些槽位缺件。执行阶段只会移动这里列出的**真实**物品。
type gmEquipLoadPlan struct {
	alreadyWorn  int
	looseMatched int
	moves        []gmEquipLoadMove
	missing      []string
}

// gmPlanEquipLoad 解析整套预设，不产生任何物品移动。
func gmPlanEquipLoad(rows []gmLoadoutRow, equipment dnfrepo.EquipmentRecord, inventory dnfrepo.InventoryRecord) gmEquipLoadPlan {
	plan := gmEquipLoadPlan{
		moves:   make([]gmEquipLoadMove, 0, len(rows)),
		missing: make([]string, 0),
	}
	candidates := gmBagEquipCandidates(inventory)
	for _, row := range rows {
		name := row.ItemName
		if name == "" {
			name = strconv.FormatInt(row.ItemID, 10)
		}
		// "本来就在身上" 同样分严格/宽松两档：耐久变化不该让已穿的预设件被误判成缺件。
		if worn, exists := equipment.Entries[gmEquipmentEntryKey(int16(row.SlotIndex))]; exists && worn.ItemID > 0 {
			if projected, ok := currentItemListEntryFromEquipment(worn); ok {
				identity := gmIdentityFromEntry(projected)
				if gmIdentityHex(identity) == row.IdentityHex {
					plan.alreadyWorn++
					continue
				}
				if preset, ok := gmIdentityFromHex(row.IdentityHex); ok && gmIdentityLooseHex(identity) == gmIdentityLooseHex(preset) {
					plan.alreadyWorn++
					continue
				}
			}
		}
		candidate, mode, matched := gmMatchEquipCandidate(candidates, row)
		if !matched {
			plan.missing = append(plan.missing, fmt.Sprintf("槽位 %d: %s", row.SlotIndex, name))
			continue
		}
		plan.moves = append(plan.moves, gmEquipLoadMove{row: row, bagSlot: candidate.Slot})
		if mode.loose() {
			plan.looseMatched++
		}
	}
	return plan
}

// gmEquipLoadRowResult 是一行预设"实时重规划+立即移动"的结果。
type gmEquipLoadRowResult struct {
	row         gmLoadoutRow
	fromBagSlot int16
	match       gmEquipMatchMode
	alreadyWorn bool
	missing     bool
	moved       bool
	err         error
}

// matchName 把内部匹配档位映射成日志里的 strict|loose|fallback。
func (result gmEquipLoadRowResult) matchName() string {
	switch result.match {
	case gmEquipMatchStrict:
		return "strict"
	case gmEquipMatchLoose:
		return "loose"
	case gmEquipMatchItemIDQuality, gmEquipMatchItemID:
		return "fallback"
	default:
		return "none"
	}
}

// gmApplyBagToWornMove performs one bag→worn transfer on an already-loaded,
// cloned (equipment, inventory) snapshot. It is the single validation point for
// this direction: the source bag slot must hold exactly itemID, otherwise it
// returns an error and mutates nothing. On success the previously worn item
// (if any) is swapped back into the source bag slot, so the aggregate stays
// consistent even when the caller reuses this snapshot for the next preset row.
func gmApplyBagToWornMove(
	equipment *dnfrepo.EquipmentRecord,
	inventory *dnfrepo.InventoryRecord,
	fromSlot int16,
	toSlot int16,
	itemID int64,
) (bool, error) {
	if equipment == nil || inventory == nil {
		return false, fmt.Errorf("装备/背包快照缺失")
	}
	fromKey := fmt.Sprintf("%d:%d", dnfrepo.MainInventoryListType, fromSlot)
	stack, exists := inventory.Slots[fromKey]
	if !exists || stack.ItemID <= 0 || stack.Count < 1 {
		return false, fmt.Errorf("背包槽 %d 没有可移动物品", fromSlot)
	}
	if stack.ItemID != itemID {
		// 这里是"搬错装备"的最后一道闸：绝不移动与预设 itemID 不一致的物品。
		return false, fmt.Errorf("背包槽 %d 的物品编号 %d 与目标 %d 不一致，拒绝移动", fromSlot, stack.ItemID, itemID)
	}
	if equipment.Entries == nil {
		equipment.Entries = make(map[string]dnfrepo.EquipmentEntry, 1)
	}
	if inventory.Slots == nil {
		inventory.Slots = make(map[string]dnfrepo.ItemStack, len(inventory.Slots)+1)
	}
	toKey := gmEquipmentEntryKey(toSlot)
	oldWorn, occupied := equipment.Entries[toKey]
	delete(inventory.Slots, fromKey)
	equipment.Entries[toKey] = dnfrepo.EquipmentEntry{
		SlotIndex: toSlot,
		ItemID:    stack.ItemID,
		Bind:      stack.Bind,
		ExpireAt:  stack.ExpireAt,
		RawEntry:  append([]byte(nil), stack.RawEntry...),
		Extra:     gmCloneExtra(stack.Extra),
	}
	if occupied && oldWorn.ItemID > 0 {
		inventory.Slots[fromKey] = dnfrepo.ItemStack{
			ItemID:   oldWorn.ItemID,
			Count:    1,
			Bind:     oldWorn.Bind,
			ExpireAt: oldWorn.ExpireAt,
			RawEntry: append([]byte(nil), oldWorn.RawEntry...),
			Extra:    gmCloneExtra(oldWorn.Extra),
		}
	}
	return true, nil
}

// gmApplyEquipLoadRow 在**当前最新的**装备+背包快照上为一条预设行做一次匹配，
// 命中背包候选后立即把快照改成"已穿上该件"（袋子→穿戴，旧穿戴换回源槽）。
//
// 关键点：它只相信传进来的快照。调用方每行都重新读库 ⇒ 上一行写回的旧装备、
// 被腾空的背包槽都会被下一行看到，不会再按初始快照的槽位去搬错误的物品。
func gmApplyEquipLoadRow(row gmLoadoutRow, equipment *dnfrepo.EquipmentRecord, inventory *dnfrepo.InventoryRecord) gmEquipLoadRowResult {
	result := gmEquipLoadRowResult{row: row, fromBagSlot: -1}
	// 1) 已经穿在身上？严格/宽松两档都算，耐久变化不能触发重复搬运。
	if entry, exists := equipment.Entries[gmEquipmentEntryKey(int16(row.SlotIndex))]; exists && entry.ItemID > 0 {
		if projected, ok := currentItemListEntryFromEquipment(entry); ok {
			identity := gmIdentityFromEntry(projected)
			if gmIdentityHex(identity) == row.IdentityHex {
				result.alreadyWorn = true
				result.match = gmEquipMatchStrict
				return result
			}
			if preset, ok := gmIdentityFromHex(row.IdentityHex); ok && gmIdentityLooseHex(identity) == gmIdentityLooseHex(preset) {
				result.alreadyWorn = true
				result.match = gmEquipMatchLoose
				return result
			}
		}
	}
	// 2) 用最新背包重新匹配，命中后立即在快照上移动。
	candidates := gmBagEquipCandidates(*inventory)
	candidate, mode, matched := gmMatchEquipCandidate(candidates, row)
	if !matched {
		result.missing = true
		return result
	}
	result.match = mode
	result.fromBagSlot = candidate.Slot
	moved, moveErr := gmApplyBagToWornMove(equipment, inventory, candidate.Slot, int16(row.SlotIndex), row.ItemID)
	if moveErr != nil {
		result.err = moveErr
		return result
	}
	result.moved = moved
	return result
}

// gmEquipLoadRowDirect 在**一个角色资产事务内**重新读取最新穿戴+背包、重新匹配并
// 立即落下这一行预设的移动。每行独立事务：上一行换下来的旧装备已经写回背包，
// 下一行读到的是最新状态，不可能再按旧快照搬错槽位里的装备。
func (s *Service) gmEquipLoadRowDirect(ctx context.Context, charID string, row gmLoadoutRow) gmEquipLoadRowResult {
	result := gmEquipLoadRowResult{row: row, fromBagSlot: -1}
	repos, ok := s.repositoryGroup()
	if !ok || repos.CharacterAssets == nil {
		result.err = fmt.Errorf("角色资产事务不可用")
		return result
	}
	err := repos.CharacterAssets.WithinCharacterAssets(ctx, charID, func(_ dnfrepo.CharacterRepository, inventoryRepo dnfrepo.InventoryRepository, equipmentRepo dnfrepo.EquipmentRepository) error {
		equipment, found, loadErr := equipmentRepo.Load(ctx, charID)
		if loadErr != nil || !found {
			return fmt.Errorf("读取穿戴表失败: %v", loadErr)
		}
		inventory, found, loadErr := inventoryRepo.Load(ctx, charID)
		if loadErr != nil || !found {
			return fmt.Errorf("读取背包失败: %v", loadErr)
		}
		equipment = dnfrepo.CloneEquipment(equipment)
		clonedInventory := inventory
		clonedInventory.Slots = make(map[string]dnfrepo.ItemStack, len(inventory.Slots)+1)
		for key, stack := range inventory.Slots {
			clonedInventory.Slots[key] = stack
		}
		result = gmApplyEquipLoadRow(row, &equipment, &clonedInventory)
		if result.err != nil {
			return result.err
		}
		if !result.moved {
			// 已在身上或缺件：本行不写库，交给汇总去记 missing/skip。
			return nil
		}
		if saveErr := dnfrepo.SaveEquipmentFields(ctx, equipmentRepo, equipment, dnfrepo.EquipmentFieldEntries); saveErr != nil {
			return fmt.Errorf("保存穿戴表失败: %w", saveErr)
		}
		if saveErr := dnfrepo.SaveInventoryFields(ctx, inventoryRepo, clonedInventory, dnfrepo.InventoryFieldSlots); saveErr != nil {
			return fmt.Errorf("保存背包失败: %w", saveErr)
		}
		return nil
	})
	if err != nil {
		result.moved = false
		result.alreadyWorn = false
		result.missing = false
		result.err = err
	}
	return result
}

// gmEquipList lists saved presets.
func (s *Service) gmEquipList(session *gameSession) string {
	characterID := selectedCharacterID(session)
	if characterID == 0 {
		return "[GM] 没有选中的角色"
	}
	db, err := s.gmLoadoutDatabase()
	if err != nil {
		return fmt.Sprintf("[GM] 读取预设失败 %v", err)
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	rows, err := db.QueryContext(ctx, `SELECT preset_index, COUNT(*)
		FROM dnf_loadout_presets WHERE character_id=? GROUP BY preset_index ORDER BY preset_index`, strconv.Itoa(int(characterID)))
	if err != nil {
		return fmt.Sprintf("[GM] 读取预设失败 %v", err)
	}
	defer rows.Close()
	parts := make([]string, 0, 9)
	for rows.Next() {
		var index, count int
		if err := rows.Scan(&index, &count); err != nil {
			continue
		}
		parts = append(parts, fmt.Sprintf("预设%d：%d件", index, count))
	}
	if len(parts) == 0 {
		return "[GM] 还没有保存过换装预设（//equip save 1）"
	}
	return "[GM] 已保存预设：" + strings.Join(parts, "，")
}

// gmEquipUnequip moves ordinary equipment to the bag (GM debug/acceptance only).
func (s *Service) gmEquipUnequip(session *gameSession, args []string) string {
	if len(args) == 0 {
		return "[GM] 用法：//equip off <槽位|all>（仅支持普通装备槽 12..23）"
	}
	characterID := selectedCharacterID(session)
	if characterID == 0 {
		return "[GM] 没有选中的角色"
	}
	repositories, ok := s.repositoryGroup()
	if !ok || repositories.Equipment == nil || repositories.Inventory == nil {
		return "[GM] 卸下失败：仓储不可用"
	}
	ctx, cancel := context.WithTimeout(context.Background(), createWriteTimeout)
	defer cancel()
	charID := strconv.Itoa(int(characterID))
	equipment, found, err := repositories.Equipment.Load(ctx, charID)
	if err != nil || !found {
		return "[GM] 卸下失败：读取穿戴表失败"
	}
	inventory, found, err := repositories.Inventory.Load(ctx, charID)
	if err != nil || !found {
		return "[GM] 卸下失败：读取背包失败"
	}
	targets := make([]int16, 0, 12)
	all := strings.EqualFold(strings.TrimSpace(args[0]), "all")
	if all {
		for slot := int16(12); slot <= 23; slot++ {
			targets = append(targets, slot)
		}
	} else {
		value, err := strconv.Atoi(strings.TrimSpace(args[0]))
		if err != nil || value < 12 || value > 23 {
			return "[GM] 卸下失败：槽位需在 12..23"
		}
		targets = append(targets, int16(value))
	}
	used := make(map[int16]bool, len(inventory.Slots))
	for key := range inventory.Slots {
		listText, slotText, ok := strings.Cut(key, ":")
		if !ok || listText != "0" {
			continue
		}
		if slot, err := strconv.ParseInt(slotText, 10, 16); err == nil {
			used[int16(slot)] = true
		}
	}
	nextFree := int16(2)
	findFree := func() int16 {
		for nextFree < 200 {
			if !used[nextFree] {
				slot := nextFree
				used[slot] = true
				nextFree++
				return slot
			}
			nextFree++
		}
		return -1
	}
	moved := 0
	failed := make([]string, 0)
	for _, slot := range targets {
		entry, exists := equipment.Entries[gmEquipmentEntryKey(slot)]
		if !exists || entry.ItemID <= 0 {
			continue
		}
		bagSlot := findFree()
		if bagSlot < 0 {
			failed = append(failed, fmt.Sprintf("槽位 %d: 背包已满", slot))
			continue
		}
		if moveErr := s.gmMoveEquipmentDirect(ctx, charID, 3, slot, 0, bagSlot, entry.ItemID); moveErr != nil {
			failed = append(failed, fmt.Sprintf("槽位 %d: %v", slot, moveErr))
			continue
		}
		moved++
	}
	s.gmRefreshEquipmentAndBag(session, "gm_equip_off")
	if len(failed) > 0 {
		return fmt.Sprintf("[GM] 已卸下 %d 件，失败 %d 件（%s）", moved, len(failed), strings.Join(failed, "；"))
	}
	return fmt.Sprintf("[GM] 已卸下 %d 件", moved)
}

// gmRefreshEquipmentAndBag re-sends the authoritative worn list (list3) and the
// whole bag (list0) to the session after a server-side move, so the client does
// not need to relog to show the correct state.
func (s *Service) gmRefreshEquipmentAndBag(session *gameSession, source string) {
	if session == nil {
		return
	}
	if err := s.sendSelectedEquipmentItemUpdateWithRefresh(session, source, true); err != nil {
		s.logWarn("dnfbridge equip refresh list3 failed", "char_id", session.selectedCharacterID, "error", err)
	}
	if err := s.sendCurrentContainerListTypesWithRefresh(session, source, true, []byte{0}); err != nil {
		s.logWarn("dnfbridge equip refresh list0 failed", "char_id", session.selectedCharacterID, "error", err)
	}
}

// gmMoveEquipmentDirect performs an authoritative worn<->bag move inside one
// CharacterAssets transaction, without relying on the client echoing op19.
// worn->bag requires an empty bag slot; bag->worn swaps the previous worn item
// back into the source bag slot. Only slot locations change; item payloads are
// copied verbatim (no duplication, no deletion of item identity).
func (s *Service) gmMoveEquipmentDirect(ctx context.Context, charID string, fromList byte, fromSlot int16, toList byte, toSlot int16, itemID int64) error {
	repos, ok := s.repositoryGroup()
	if !ok || repos.CharacterAssets == nil {
		return fmt.Errorf("角色资产事务不可用")
	}
	fromKey := fmt.Sprintf("%d:%d", fromList, fromSlot)
	if fromList == 3 {
		fromKey = gmEquipmentEntryKey(fromSlot)
	}
	toKey := fmt.Sprintf("%d:%d", toList, toSlot)
	if toList == 3 {
		toKey = gmEquipmentEntryKey(toSlot)
	}
	return repos.CharacterAssets.WithinCharacterAssets(ctx, charID, func(_ dnfrepo.CharacterRepository, inventoryRepo dnfrepo.InventoryRepository, equipmentRepo dnfrepo.EquipmentRepository) error {
		equipment, found, err := equipmentRepo.Load(ctx, charID)
		if err != nil || !found {
			return fmt.Errorf("读取穿戴表失败: %v", err)
		}
		inventory, found, err := inventoryRepo.Load(ctx, charID)
		if err != nil || !found {
			return fmt.Errorf("读取背包失败: %v", err)
		}
		equipment = dnfrepo.CloneEquipment(equipment)
		clonedInventory := inventory
		clonedInventory.Slots = make(map[string]dnfrepo.ItemStack, len(inventory.Slots)+1)
		for key, stack := range inventory.Slots {
			clonedInventory.Slots[key] = stack
		}
		switch {
		case fromList == 3 && toList == 0:
			worn, exists := equipment.Entries[fromKey]
			if !exists || worn.ItemID <= 0 || worn.ItemID != itemID {
				return fmt.Errorf("穿戴槽位 %d 没有目标装备", fromSlot)
			}
			if occupied, exists := clonedInventory.Slots[toKey]; exists && occupied.ItemID > 0 {
				return fmt.Errorf("背包槽 %d 已被占用", toSlot)
			}
			clonedInventory.Slots[toKey] = dnfrepo.ItemStack{
				ItemID: worn.ItemID, Count: 1, Bind: worn.Bind, ExpireAt: worn.ExpireAt,
				RawEntry: append([]byte(nil), worn.RawEntry...), Extra: gmCloneExtra(worn.Extra),
			}
			delete(equipment.Entries, fromKey)
		case fromList == 0 && toList == 3:
			// bag→worn 只走共享的校验+移动实现：源槽位里的物品必须与 itemID
			// 完全一致，否则返回错误且不产生任何改动（杜绝搬错装备）。
			if _, moveErr := gmApplyBagToWornMove(&equipment, &clonedInventory, fromSlot, toSlot, itemID); moveErr != nil {
				return moveErr
			}
		default:
			return fmt.Errorf("不支持的移动方向 %d->%d", fromList, toList)
		}
		if saveErr := dnfrepo.SaveEquipmentFields(ctx, equipmentRepo, equipment, dnfrepo.EquipmentFieldEntries); saveErr != nil {
			return fmt.Errorf("保存穿戴表失败: %w", saveErr)
		}
		if saveErr := dnfrepo.SaveInventoryFields(ctx, inventoryRepo, clonedInventory, dnfrepo.InventoryFieldSlots); saveErr != nil {
			return fmt.Errorf("保存背包失败: %w", saveErr)
		}
		return nil
	})
}

// gmBuildMoveItemspaceBody builds the 28-byte op19 body.
// src=(list,slot,instance=itemId,count=1) dst=(list,slot,instance) actor=-1.
func gmBuildMoveItemspaceBody(srcList byte, srcSlot int16, srcInstance int32, dstList byte, dstSlot int16) []byte {
	var w packetWriter
	w.writeByte(srcList)
	w.writeUint16(uint16(srcSlot))
	w.writeUint32(uint32(srcInstance))
	w.writeUint32(1)
	w.writeByte(dstList)
	w.writeUint16(uint16(dstSlot))
	w.writeUint32(0)
	w.writeUint16(0xFFFF)
	return w.bytes()
}
