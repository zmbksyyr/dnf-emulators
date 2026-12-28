package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"encoding/json"
	"errors"
)

type WorldPosition struct {
	Town   uint32       `json:"town"`
	Area   uint32       `json:"area"`
	X      uint16       `json:"x"`
	Y      uint16       `json:"y"`
	Return *WorldReturn `json:"return,omitempty"`
}
type WorldReturn struct {
	Town uint32 `json:"town"`
	Area uint32 `json:"area"`
	X    uint16 `json:"x"`
	Y    uint16 `json:"y"`
}
type WorldState struct {
	Position      WorldPosition `json:"position"`
	Revision      int64         `json:"revision"`
	ConfigVersion string        `json:"config_version"`
}

var ErrWorldConflict = errors.New("world position changed concurrently")

func (s *Store) MigrateWorld(ctx context.Context) error {
	// SQLite 档没有「逐域建表/加列」这一步：schema 由服务端的 SQLite 迁移一次建全
	// （见 Store.Migrate 的注释），所以这里无事可做。
	return nil
}
func (s *Store) LoadWorld(ctx context.Context, account, characterID int64, initial WorldPosition, version string) (WorldState, error) {
	var out WorldState
	if len(version) != 64 {
		return out, errors.New("invalid world configuration version")
	}
	b, e := json.Marshal(initial)
	if e != nil {
		return out, e
	}
	// position 是 JSON 列（SQLite 侧 BLOB），参数按 []byte 传，**不能**加
	// CAST(... AS TEXT)：那会把参数变成 string，json.RawMessage 两个方向都不成立。
	// 这条语句本身两个引擎逐字可用（服务端 progression.sql 的 EnsureWorld）。
	_, e = s.DB.Exec(ctx, dbx.Portable(`INSERT INTO character_world(character_id,position,config_version)
 SELECT id,$3,$4 FROM characters WHERE id=$2 AND account_id=$1 ON CONFLICT DO NOTHING`).
		Op("初始化角色世界位置"), account, characterID, b, version)
	if e != nil {
		return out, e
	}
	var raw []byte
	// 归属判定是普通 JOIN，两个引擎逐字可用（服务端 progression.sql 的 LoadWorld）。
	e = s.DB.QueryRow(ctx, dbx.Portable(`SELECT w.position,w.revision,w.config_version FROM character_world w JOIN characters c ON c.id=w.character_id WHERE c.account_id=$1 AND c.id=$2`).
		Op("读取角色世界位置"), account, characterID).Scan(&raw, &out.Revision, &out.ConfigVersion)
	if e == nil {
		e = json.Unmarshal(raw, &out.Position)
	}
	return out, e
}
func (s *Store) SaveWorld(ctx context.Context, account, characterID int64, old WorldState, next WorldPosition) (WorldState, error) {
	out := old
	b, e := json.Marshal(next)
	if e != nil {
		return out, e
	}
	// 三处分叉：UPDATE ... FROM 不是 SQLite 语法（sqlc 的 SQLite 解析器也直接拒绝），
	// 改写成同一 join、同一归属判定的相关 EXISTS；updated_at 是 TIMESTAMP 列，SQLite 侧
	// 存整数微秒；外层列带表名前缀，因为 characters 也有 character_id。
	// PG 侧 FROM 里的 `c.id=$2` 蕴含 `w.character_id=$2`，EXISTS 版本把它显式写出来，
	// 命中的行集与 PG 一致（服务端 progression.sql 的 SaveWorld）。
	tag, e := s.DB.Exec(ctx, dbx.PGOnly("保存角色世界位置").Lite(`UPDATE character_world SET position=?4,revision=revision+1,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))
 WHERE EXISTS(SELECT 1 FROM characters c WHERE c.id=character_world.character_id AND c.account_id=?1 AND c.id=?2)
 AND character_world.character_id=?2 AND character_world.revision=?3`), account, characterID, old.Revision, b)
	if e != nil {
		return out, e
	}
	if tag.RowsAffected() != 1 {
		return out, ErrWorldConflict
	}
	out.Position = next
	out.Revision++
	return out, nil
}
