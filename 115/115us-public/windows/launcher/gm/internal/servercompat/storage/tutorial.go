package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"fmt"
)

func (s *Store) MigrateTutorial(ctx context.Context) error {
	// SQLite 档没有「逐域建表/加列」这一步：character_tutorial_flags 由服务端的 SQLite
	// 迁移一次建全（见 Store.Migrate 的注释），奖励引导则**没有独立的表**
	// （account_reward_guide 只存在于旧 PG 档，正是最初 defer 掉这两条语句的原因），
	// 它落在 account_unified_options 的 190 项（见 SaveRewardGuide），所以这里无事可做。
	return nil
}

// SaveRewardGuide 保存账号范围的奖励引导状态，不改变角色教程进度。
//
// 落点是 account_unified_options(account_id,opt_index=190,value)：SQLite 存档里没有
// account_reward_guide 这张表（服务端的 SQLite 迁移把掉落奖励引导存成账号统一选项），
// 而协议侧这一项就是 190 —— 客户端关闭引导时上传 190=1
// （protocol.RewardGuideOption / DecodeRewardGuideChange），GM 也已经把账号选项写进
// 同一张表、同一套 updated_at 口径（unified_option.go 的 SaveAccountUnifiedOptions）。
// value 的口径沿用原 PostgreSQL 的布尔语义：1=已关闭、0=未关闭。
//
// 语句形状刻意保留原 PG 的 INSERT ... SELECT id FROM accounts WHERE id=?1：账号不存在时
// 子查询 0 行、插入 0 行，RowsAffected()==0 这条判据才继续成立，调用方据此报
// 「奖励引导账号不存在」；改成 VALUES(?1,...) 会让不存在的账号撞外键、报出一条看不懂的错。
func (s *Store) SaveRewardGuide(ctx context.Context, account int64, dismissed bool) error {
	tag, err := s.DB.Exec(ctx, dbx.PGOnly("保存奖励引导状态").Lite(`INSERT INTO account_unified_options(account_id,opt_index,value)
 SELECT id,190,?2 FROM accounts WHERE id=?1
 ON CONFLICT(account_id,opt_index) DO UPDATE SET value=EXCLUDED.value,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))`), account, dismissed)
	if err == nil && tag.RowsAffected() != 1 {
		return fmt.Errorf("奖励引导账号不存在")
	}
	return err
}

// RewardGuideDismissed 读回奖励引导状态：读 account_unified_options 的 190 项。
//
// 「未设置」的口径与 AccountUnifiedOptions 一致：原生账号选项用 0xffff 表示未设置
// （147575010/147578720），所以只有 value<>65535 才算有效覆盖值；没有行、或只存了
// 哨兵，都按原 PostgreSQL 的 COALESCE(...,false) 返回 false。
// 只有 value==1 算「已关闭」——DecodeRewardGuideChange 里 value>1 本身就是非法值。
func (s *Store) RewardGuideDismissed(ctx context.Context, account int64) (bool, error) {
	var value int
	err := s.DB.QueryRow(ctx, dbx.PGOnly("读取奖励引导状态").Lite(`SELECT COALESCE((SELECT value FROM account_unified_options WHERE account_id=?1 AND value<>65535),0)`), account).Scan(&value)
	return value == 1, err
}
func (s *Store) SaveTutorialFlag(ctx context.Context, account, id int64, index byte, completed bool) error {
	if index >= 101 {
		return fmt.Errorf("tutorial index out of range")
	}
	// updated_at 是 TIMESTAMP 列：SQLite 侧存整数微秒，而 now() 在 SQLite 上不存在
	// （会报 no such function）。表达式照抄服务端 settings.sql 的 SaveTutorialFlag。
	tag, e := s.DB.Exec(ctx, dbx.PGOnly("保存教程进度标记").Lite(`INSERT INTO character_tutorial_flags(character_id,flag,completed)
 SELECT id,?3,?4 FROM characters WHERE account_id=?1 AND id=?2
 ON CONFLICT(character_id,flag) DO UPDATE SET completed=EXCLUDED.completed,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))`), account, id, index, completed)
	if e == nil && tag.RowsAffected() != 1 {
		return fmt.Errorf("tutorial character is not owned")
	}
	return e
}
func (s *Store) TutorialFlags(ctx context.Context, account, id int64) ([]byte, error) {
	var owned bool
	// 归属判定：两个引擎逐字可用（服务端 core.sql 的 CharacterOwned）。
	if e := s.DB.QueryRow(ctx, dbx.Portable(`SELECT EXISTS(SELECT 1 FROM characters WHERE account_id=$1 AND id=$2)`).
		Op("检查教程角色是否属于该账号"), account, id).Scan(&owned); e != nil {
		return nil, e
	}
	if !owned {
		return nil, fmt.Errorf("tutorial character is not owned")
	}
	// completed 在 SQLite 里是 BOOLEAN（整数 0/1），裸谓词用法两边都成立
	// （服务端 settings.sql 的 TutorialFlags）。
	rows, e := s.DB.Query(ctx, dbx.Portable(`SELECT flag FROM character_tutorial_flags WHERE character_id=$1 AND completed ORDER BY flag`).
		Op("读取教程进度标记"), id)
	if e != nil {
		return nil, e
	}
	defer rows.Close()
	out := make([]byte, 0)
	for rows.Next() {
		var flag byte
		if e = rows.Scan(&flag); e != nil {
			return nil, e
		}
		out = append(out, flag)
	}
	return out, rows.Err()
}
