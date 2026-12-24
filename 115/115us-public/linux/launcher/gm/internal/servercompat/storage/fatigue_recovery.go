package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"encoding/json"
	"fmt"
	"time"
)

type FatigueRecovery struct {
	Day           string
	Limit, Amount uint16
	Template      uint32
	DailyUses     uint32
	Cooldown      time.Duration
	Now           time.Time
}

// Character then fatigue locks serialize inventory changes with room charges.
// The callback is pure: item decrement and fatigue credit share one commit.
func (s *Store) RecoverFatigue(ctx context.Context, account, id int64, version string, r FatigueRecovery, consume func(Character) (json.RawMessage, error)) (Character, FatigueState, error) {
	var role Character
	var fp FatigueState
	if r.Limit == 0 || r.Amount == 0 || r.Template == 0 || r.DailyUses == 0 || r.Cooldown < 0 || r.Now.IsZero() || consume == nil {
		return role, fp, fmt.Errorf("invalid fatigue recovery")
	}
	tx, e := s.DB.Begin(ctx)
	if e != nil {
		return role, fp, e
	}
	defer tx.Rollback(ctx)
	// FOR UPDATE 删词：SQLite 没有行锁，「角色 -> 疲劳」的加锁顺序由 DSN 的
	// _txlock=immediate（BEGIN IMMEDIATE）串行化，谓词与投影一字不改
	// （服务端 sqlite/queries/quests.sql 的 LockOwnedCharacterIncludingDeleted 同口径）。
	e = tx.QueryRow(ctx, dbx.PGOnly("独占读角色行").Lite(`SELECT id,account_id,wire_id,name,profession,create_request,config_version,state,created_at FROM characters WHERE account_id=?1 AND id=?2 AND deleted_at IS NULL`), account, id).Scan(&role.ID, &role.AccountID, &role.WireID, &role.Name, &role.Profession, &role.Request, &role.ConfigVersion, &role.State, &role.CreatedAt)
	if e != nil {
		return role, fp, e
	}
	if role.ConfigVersion != version {
		return role, fp, fmt.Errorf("recovery source mismatch")
	}
	// day 是 DATE 列，但服务端按 ISO-8601 文本存取（progression.sql 文件头 +
	// 转换器 dateColumnsAsISOText 都点名 character_fatigue.day），所以 `$2::date`
	// 写成 `CAST(?2 AS TEXT)`；GREATEST -> max（ISO 定宽文本的字典序即时间先后）、
	// now() -> 整数微秒、RETURNING 用 CAST(day AS TEXT) 取回字符串
	// （服务端 progression.sql 的 LoadLockedCharacterFatigue 同一句）。
	e = tx.QueryRow(ctx, dbx.PGOnly("读取并推进疲劳状态").Lite(`INSERT INTO character_fatigue(character_id,day,daily_limit) VALUES(?1,CAST(?2 AS TEXT),?3)
 ON CONFLICT(character_id) DO UPDATE SET
 used=CASE WHEN EXCLUDED.day>character_fatigue.day THEN 0 ELSE character_fatigue.used END,
 used_max=CASE WHEN EXCLUDED.day>character_fatigue.day THEN 0 ELSE character_fatigue.used_max END,
 daily_limit=CASE WHEN EXCLUDED.day>=character_fatigue.day THEN EXCLUDED.daily_limit ELSE character_fatigue.daily_limit END,
 day=CAST(max(EXCLUDED.day,character_fatigue.day) AS TEXT),
 updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))
 RETURNING CAST(day AS TEXT) AS day,used,daily_limit,used_max`), id, r.Day, r.Limit).Scan(&fp.Day, &fp.Used, &fp.Limit, &fp.UsedMax)
	if e != nil {
		return role, fp, e
	}
	if fp.Day != r.Day {
		return role, fp, fmt.Errorf("recovery clock moved backwards")
	}
	if fp.Used == 0 {
		return role, fp, fmt.Errorf("fatigue already full")
	}
	var used int64
	var last *time.Time
	// SQLite 侧的 max(used_at) 是聚合表达式，SQLite 不为它报告 decltype，而驱动的
	// _inttotime 换算只认 DATE/DATETIME/TIMESTAMP 列上的整数，所以 SQLite 回来的是
	// 整数微秒（服务端 sqlite/queries/progression.sql 的 FatigueRecoveryUsage 注释
	// 同一条：那边由手写适配器把微秒换成 time.Time）。这里按档位分开接收，PG 侧仍然是
	// time.Time，行为一字不变。COALESCE(...,0) 对应 PG 空集时的 NULL（0 = 没用过；
	// r.Now 在入口已拒绝零值，所以 0 不会与真实时间撞车）。
	// count(*) FILTER(WHERE ...) 在 SQLite 3.30+ 可用（驱动自带 3.53.4），
	// 服务端改成 SUM(CASE ...) 只是绕开 sqlc 的代码生成缺陷，运行期 SQLite 不需要。
	cool := tx.QueryRow(ctx, dbx.PGOnly("统计疲劳药水每日次数与冷却").Lite(`SELECT count(*) FILTER(WHERE day=CAST(?3 AS TEXT)),CAST(COALESCE(max(used_at),0) AS INTEGER) FROM character_fatigue_recovery WHERE character_id=?1 AND template=?2`), id, r.Template, r.Day)
	var lastMicros int64
	if e = cool.Scan(&used, &lastMicros); e == nil && lastMicros != 0 {
		t := time.UnixMicro(lastMicros).UTC()
		last = &t
	}
	if e != nil {
		return role, fp, e
	}
	if used >= int64(r.DailyUses) {
		return role, fp, fmt.Errorf("fatigue potion daily quota exhausted")
	}
	if last != nil && r.Now.Sub(*last) < r.Cooldown {
		return role, fp, fmt.Errorf("fatigue potion cooldown")
	}
	state, e := consume(role)
	if e != nil {
		return role, fp, e
	}
	if !json.Valid(state) {
		return role, fp, fmt.Errorf("invalid recovery inventory")
	}
	restored := min(fp.Used, r.Amount)
	fp.Used -= restored
	if _, e = tx.Exec(ctx, dbx.Portable(`UPDATE characters SET state=$2 WHERE id=$1`).
		Op("写入角色状态"), id, state); e != nil {
		return role, fp, e
	}
	// now() -> 整数微秒（服务端 progression.sql 的 SaveFatigueRecovery 同一条）。
	if _, e = tx.Exec(ctx, dbx.PGOnly("保存疲劳恢复").Lite(`UPDATE character_fatigue SET used=?2,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE character_id=?1`), id, fp.Used); e != nil {
		return role, fp, e
	}
	// day 与上面同一种 ISO 文本表示；used_at 是 TIMESTAMP（整数微秒），
	// time.Time 参数由驱动的 _time_integer_format=unix_micro 直接写成微秒。
	if _, e = tx.Exec(ctx, dbx.PGOnly("记录疲劳药水使用").Lite(`INSERT INTO character_fatigue_recovery(character_id,template,day,ordinal,restored,used_at) VALUES(?1,?2,CAST(?3 AS TEXT),?4,?5,?6)`), id, r.Template, r.Day, used+1, restored, r.Now); e != nil {
		return role, fp, e
	}
	if e = tx.Commit(ctx); e != nil {
		return role, fp, e
	}
	role.State = state
	return role, fp, nil
}
