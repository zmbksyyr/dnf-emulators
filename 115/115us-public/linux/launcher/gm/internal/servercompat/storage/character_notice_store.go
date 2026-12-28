package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"fmt"
)

// MigrateCharacterNotices creates the per-character read-notice ledger. Tree 1
// backs NOTI402 (INFORM_NOTICE), tree 2 backs NOTI426 (INFORM_NOTICE_2ND);
// the third-awakening teaching frame rides tree 2 with notice id 62. The
// ledger is per-character by design: the client asks each character to read
// the guide once, so switching characters must re-pop it.
func (s *Store) MigrateCharacterNotices(ctx context.Context) error {
	// SQLite 档没有「逐域建表/加列」这一步：schema 由服务端的 SQLite 迁移一次建全
	// （见 Store.Migrate 的注释），所以这里无事可做。
	return nil
}

// MarkCharacterNotice records or removes one read notice. seen=false deletes
// the row so the popup can come back when the client unchecks
// "Don't show this again" (value 0).
func (s *Store) MarkCharacterNotice(ctx context.Context, account, character int64, tree byte, notice uint16, seen bool) error {
	if tree > 2 {
		return fmt.Errorf("invalid notice tree")
	}
	if seen {
		// 两个引擎逐字可用：只是占位符写法不同（服务端 settings.sql 的 MarkCharacterNotice）。
		_, e := s.DB.Exec(ctx, dbx.Portable(`INSERT INTO character_notice_seen(account_id, character_id, tree, notice_id) VALUES($1,$2,$3,$4) ON CONFLICT DO NOTHING`).
			Op("标记公告已读"), account, character, tree, notice)
		return e
	}
	_, e := s.DB.Exec(ctx, dbx.Portable(`DELETE FROM character_notice_seen WHERE account_id=$1 AND character_id=$2 AND tree=$3 AND notice_id=$4`).
		Op("取消公告已读标记"), account, character, tree, notice)
	return e
}

// CharacterNoticeSeen returns the read notice ids of one tree, ascending.
func (s *Store) CharacterNoticeSeen(ctx context.Context, account, character int64, tree byte) ([]uint16, error) {
	if tree > 2 {
		return nil, fmt.Errorf("invalid notice tree")
	}
	rows, e := s.DB.Query(ctx, dbx.Portable(`SELECT notice_id FROM character_notice_seen WHERE account_id=$1 AND character_id=$2 AND tree=$3 ORDER BY notice_id`).
		Op("读取公告已读列表"), account, character, tree)
	if e != nil {
		return nil, e
	}
	defer rows.Close()
	out := []uint16{}
	for rows.Next() {
		var n int
		if e = rows.Scan(&n); e != nil {
			return nil, e
		}
		out = append(out, uint16(n))
	}
	return out, rows.Err()
}
