package characters

import (
	"context"
	"database/sql"
	"fmt"
)

type RandomOptionData struct {
	Type, Value1, Value2 byte
}

func (s *Store) UnsealRandomOptions(ctx context.Context, role int64, slot uint16, cost uint32, source string, options []RandomOptionData) (Item, uint32, bool, error) {
	var item Item
	if role <= 0 || slot < 9 || slot > 64 || source == "" || len(options) < 1 || len(options) > 3 {
		return item, 0, false, fmt.Errorf("invalid random-option mutation")
	}
	tx, err := s.db.BeginTx(ctx, nil)
	if err != nil {
		return item, 0, false, err
	}
	defer tx.Rollback()
	if err = tx.QueryRowContext(ctx, "SELECT id,space,slot,template,durability FROM items WHERE character_id=? AND space=0 AND slot=?", role, slot).Scan(&item.ID, &item.Space, &item.Slot, &item.Template, &item.Durability); err != nil {
		return item, 0, false, err
	}
	var count, t0, t1, t2, a0, a1, a2, b0, b1, b2 uint8
	err = tx.QueryRowContext(ctx, "SELECT option_count,type0,type1,type2,value10,value11,value12,value20,value21,value22 FROM item_random_options WHERE item_id=?", item.ID).Scan(&count, &t0, &t1, &t2, &a0, &a1, &a2, &b0, &b1, &b2)
	if err == nil {
		item.RandomOptionCount = byte(count)
		item.RandomOptionTypes = [3]byte{byte(t0), byte(t1), byte(t2)}
		item.RandomOptionValue1 = [3]byte{byte(a0), byte(a1), byte(a2)}
		item.RandomOptionValue2 = [3]byte{byte(b0), byte(b1), byte(b2)}
		var balance uint32
		if err = tx.QueryRowContext(ctx, "SELECT gold FROM wallets WHERE character_id=?", role).Scan(&balance); err != nil {
			return item, 0, false, err
		}
		return item, balance, false, tx.Commit()
	}
	if err != sql.ErrNoRows {
		return item, 0, false, err
	}
	var fields [3]RandomOptionData
	copy(fields[:], options)
	for _, option := range options {
		if option.Type == 0 {
			return item, 0, false, fmt.Errorf("empty random option")
		}
	}
	result, err := tx.ExecContext(ctx, "UPDATE wallets SET gold=gold-? WHERE character_id=? AND gold>=?", cost, role, cost)
	if err != nil {
		return item, 0, false, err
	}
	changed, err := result.RowsAffected()
	if err != nil || changed != 1 {
		return item, 0, false, fmt.Errorf("insufficient gold")
	}
	_, err = tx.ExecContext(ctx, `INSERT INTO item_random_options VALUES(?,?,?,?,?,?,?,?,?,?,?,?)`, item.ID, len(options), fields[0].Type, fields[1].Type, fields[2].Type, fields[0].Value1, fields[1].Value1, fields[2].Value1, fields[0].Value2, fields[1].Value2, fields[2].Value2, source)
	if err != nil {
		return item, 0, false, err
	}
	item.RandomOptionCount = byte(len(options))
	for index, option := range options {
		item.RandomOptionTypes[index] = option.Type
		item.RandomOptionValue1[index] = option.Value1
		item.RandomOptionValue2[index] = option.Value2
	}
	var balance uint32
	if err = tx.QueryRowContext(ctx, "SELECT gold FROM wallets WHERE character_id=?", role).Scan(&balance); err != nil {
		return item, 0, false, err
	}
	return item, balance, true, tx.Commit()
}
