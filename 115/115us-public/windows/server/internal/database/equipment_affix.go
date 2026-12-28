package database

import (
	"context"
	"errors"
	"fmt"
	"time"
)

// >>> [115US-MOD:affix-value-pity] 词缀数值重铸的单槽保底计数
//
// equipment_affix_meta 按 (character_id, item_uid, slot_index) 存 value_pity。
// 计数必须与 181B 写入同一个角色事务，重启后不能归零。
// item_uid 由上层给出（当前是「空间:槽位:模板」），数据库层不解释它的构成。

// affixPitySlotCount 是装备行可容纳的词缀槽数。
const affixPitySlotCount = 4

type affixMetaQueries interface {
	EquipmentAffixPity(context.Context, int64, string, int32) (int32, error)
	SetEquipmentAffixPity(context.Context, int64, string, int32, int32, string) error
}

func (q *sqliteQueries) EquipmentAffixPity(ctx context.Context, characterID int64, itemUID string, slotIndex int32) (int32, error) {
	var pity int32
	if err := q.queryRow(ctx,
		`SELECT value_pity FROM equipment_affix_meta
		  WHERE character_id = ? AND item_uid = ? AND slot_index = ?`,
		characterID, itemUID, slotIndex).Scan(&pity); err != nil {
		e := storageError(err)
		if errors.Is(e, ErrNotFound) {
			return 0, nil
		}
		return 0, e
	}
	return pity, nil
}

func (q *sqliteQueries) SetEquipmentAffixPity(ctx context.Context, characterID int64, itemUID string, slotIndex, pity int32, updatedAt string) error {
	_, err := q.exec(ctx,
		`INSERT INTO equipment_affix_meta (character_id, item_uid, slot_index, value_pity, updated_at)
		 VALUES (?, ?, ?, ?, ?)
		 ON CONFLICT(character_id, item_uid, slot_index)
		 DO UPDATE SET value_pity = excluded.value_pity, updated_at = excluded.updated_at`,
		characterID, itemUID, slotIndex, pity, updatedAt)
	if err != nil {
		return storageError(err)
	}
	return nil
}

// EquipmentAffixPity 读一个 (角色, 装备实例, 槽位) 的保底计数；没有记录时为 0。
func (s *Store) EquipmentAffixPity(ctx context.Context, characterID int64, itemUID string, slotIndex int) (int, error) {
	if itemUID == "" {
		return 0, fmt.Errorf("词缀保底计数缺少装备实例键")
	}
	if slotIndex < 0 || slotIndex >= affixPitySlotCount {
		return 0, fmt.Errorf("词缀槽位 %d 超出 0..%d", slotIndex, affixPitySlotCount-1)
	}
	pity, err := s.queries.EquipmentAffixPity(ctx, characterID, itemUID, int32(slotIndex))
	return int(pity), err
}

// Tx.EquipmentAffixPity / Tx.SetEquipmentAffixPity 供角色事务回调使用，
// character_id 取事务绑定的角色，避免同一事务里写错角色。

func (t *Tx) EquipmentAffixPity(ctx context.Context, itemUID string, slotIndex int) (int, error) {
	if itemUID == "" {
		return 0, fmt.Errorf("词缀保底计数缺少装备实例键")
	}
	if slotIndex < 0 || slotIndex >= affixPitySlotCount {
		return 0, fmt.Errorf("词缀槽位 %d 超出 0..%d", slotIndex, affixPitySlotCount-1)
	}
	pity, err := t.queries.EquipmentAffixPity(ctx, t.characterID, itemUID, int32(slotIndex))
	return int(pity), err
}

func (t *Tx) SetEquipmentAffixPity(ctx context.Context, itemUID string, slotIndex, pity int) error {
	if itemUID == "" {
		return fmt.Errorf("词缀保底计数缺少装备实例键")
	}
	if slotIndex < 0 || slotIndex >= affixPitySlotCount {
		return fmt.Errorf("词缀槽位 %d 超出 0..%d", slotIndex, affixPitySlotCount-1)
	}
	if pity < 0 {
		return fmt.Errorf("词缀保底计数不能为负：%d", pity)
	}
	stamp := time.Now().UTC().Format(time.RFC3339Nano)
	return t.queries.SetEquipmentAffixPity(ctx, t.characterID, itemUID, int32(slotIndex), int32(pity), stamp)
}

// <<< [115US-MOD:affix-value-pity]
