package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"errors"
	"fmt"
)

type FatigueState struct {
	Day     string `json:"day"`
	Used    uint16 `json:"used"`
	Limit   uint16 `json:"limit"`
	UsedMax uint16 `json:"used_max"`
}

func (s *Store) MigrateFatigue(ctx context.Context) error {
	// SQLite 档没有「逐域建表/加列」这一步：schema 由服务端的 SQLite 迁移一次建全
	// （见 Store.Migrate 的注释），所以这里无事可做。
	return nil
}

var ErrFatigueExhausted = errors.New("fatigue exhausted")

// The fatigue row serializes concurrent charges and rollover. The room ledger
// makes retries idempotent even after an uncertain commit or response failure.
func (s *Store) ConsumeRoomFatigue(ctx context.Context, account, id int64, day string, limit uint16, run string, room uint32, cost uint16) (FatigueState, bool, error) {
	var out FatigueState
	if limit == 0 || len(run) != 32 || room == 0 {
		return out, false, fmt.Errorf("invalid fatigue charge")
	}
	tx, e := s.DB.Begin(ctx)
	if e != nil {
		return out, false, e
	}
	defer tx.Rollback(ctx)
	// 这一条 SQLite 分支要处理四件事（服务端 sqlite/queries/progression.sql 的 LoadFatigue）：
	//   * `$3::date` -> `CAST(?3 AS TEXT)`：character_fatigue.day 是 DATE 列，但服务端把
	//     这三个疲劳 DAY 列按 ISO-8601 文本存取（progression.sql 文件头 + 转换器
	//     dateColumnsAsISOText 都点名了 character_fatigue.day），所以这里写的必须是
	//     'YYYY-MM-DD' 文本，而不是整数微秒；
	//   * `GREATEST(a,b)` -> 标量 `max(a,b)`：ISO 定宽文本的字典序与日期先后一致，
	//     所以「时钟回拨不回退」的比较在文本上同样成立（实测：往前一天不改 day/used，
	//     新的一天清零）；
	//   * `now()` -> 整数微秒表达式（时间列是微秒，见 DDL 默认值）；
	//   * `day::text` -> `CAST(day AS TEXT)`：DATE 列上的裸列引用会被驱动按日期解析成
	//     time.Time（实测），CAST 成文本才能扫进 Go 的 string。
	// INSERT ... SELECT 的 SELECT 带 WHERE，SQLite 才不会把后面的 ON 当成 join 约束
	// （服务端 progression.sql 的 BackfillBirth 注释同一条注意）。
	e = tx.QueryRow(ctx, dbx.PGOnly("读取并推进疲劳状态").Lite(`INSERT INTO character_fatigue(character_id,day,daily_limit)
 SELECT id,CAST(?3 AS TEXT),?4 FROM characters WHERE account_id=?1 AND id=?2
 ON CONFLICT(character_id) DO UPDATE SET
 used=CASE WHEN EXCLUDED.day>character_fatigue.day THEN 0 ELSE character_fatigue.used END,
 used_max=CASE WHEN EXCLUDED.day>character_fatigue.day THEN 0 ELSE character_fatigue.used_max END,
 daily_limit=CASE WHEN EXCLUDED.day>=character_fatigue.day THEN EXCLUDED.daily_limit ELSE character_fatigue.daily_limit END,
 day=CAST(max(EXCLUDED.day,character_fatigue.day) AS TEXT),
 updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))
 RETURNING CAST(day AS TEXT) AS day,used,daily_limit,used_max`), account, id, day, limit).Scan(&out.Day, &out.Used, &out.Limit, &out.UsedMax)
	if e != nil {
		return out, false, e
	}
	var exists bool
	e = tx.QueryRow(ctx, dbx.Portable(`SELECT EXISTS(SELECT 1 FROM character_fatigue_rooms WHERE character_id=$1 AND run_id=$2 AND map_id=$3)`).
		Op("查询房间疲劳是否已记账"), id, run, room).Scan(&exists)
	if e != nil {
		return out, false, e
	}
	if exists {
		return out, false, tx.Commit(ctx)
	}
	if cost > 0 && out.Used >= out.Limit {
		// Once a run paid for entry, reaching zero must not strand its next
		// room during the loading handshake. A free/exempt receipt does not
		// authorize a new paid run. The locked character row serializes this
		// check with concurrent charges; retries still use the room ledger.
		var paidRun bool
		e = tx.QueryRow(ctx, dbx.Portable(`SELECT EXISTS(SELECT 1 FROM character_fatigue_rooms WHERE character_id=$1 AND run_id=$2 AND cost>0)`).
			Op("查询本次通关是否已付费"), id, run).Scan(&paidRun)
		if e != nil {
			return out, false, e
		}
		if !paidRun {
			return out, false, ErrFatigueExhausted
		}
		cost = 0
	}
	// A room is affordable whenever some fatigue remains. Clamp at zero;
	// configurable costs never wrap the unsigned wire counters.
	if remaining := int(out.Limit) - int(out.Used); int(cost) > remaining && cost > 0 {
		cost = uint16(remaining)
	}
	out.Used += cost
	if out.Used > out.UsedMax {
		out.UsedMax = out.Used
	}
	// day 与上面的 upsert 用同一种表示（ISO 文本），所以这里也要 CAST 成 TEXT。
	if _, e = tx.Exec(ctx, dbx.PGOnly("登记房间疲劳消耗").Lite(`INSERT INTO character_fatigue_rooms(character_id,run_id,map_id,day,cost) VALUES(?1,?2,?3,CAST(?4 AS TEXT),?5)`), id, run, room, out.Day, cost); e != nil {
		return out, false, e
	}
	// now() -> 整数微秒（服务端 progression.sql 的 SaveFatigueCharge 同一条）。
	if _, e = tx.Exec(ctx, dbx.PGOnly("保存疲劳消耗").Lite(`UPDATE character_fatigue SET used=?2,used_max=?3,updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) WHERE character_id=?1`), id, out.Used, out.UsedMax); e != nil {
		return out, false, e
	}
	return out, true, tx.Commit(ctx)
}

// Ownership and rollover are one atomic statement. Reconnecting on the same
// day preserves consumption. A backwards clock never grants a fresh quota.
func (s *Store) LoadFatigue(ctx context.Context, account, id int64, day string, limit uint16) (FatigueState, error) {
	var out FatigueState
	if limit == 0 {
		return out, errors.New("zero fatigue limit")
	}
	// 与 ConsumeRoomFatigue 的 upsert 同一条 SQLite 口径：day 是 ISO 文本
	// （CAST(?3 AS TEXT)）、GREATEST -> max、now() -> 整数微秒、
	// RETURNING 用 CAST(day AS TEXT) 取回字符串（服务端 progression.sql 的 LoadFatigue）。
	e := s.DB.QueryRow(ctx, dbx.PGOnly("读取疲劳状态").Lite(`INSERT INTO character_fatigue(character_id,day,daily_limit)
 SELECT id,CAST(?3 AS TEXT),?4 FROM characters WHERE account_id=?1 AND id=?2
 ON CONFLICT(character_id) DO UPDATE SET
 used=CASE WHEN EXCLUDED.day>character_fatigue.day THEN 0 ELSE character_fatigue.used END,
 used_max=CASE WHEN EXCLUDED.day>character_fatigue.day THEN 0 ELSE character_fatigue.used_max END,
 daily_limit=CASE WHEN EXCLUDED.day>=character_fatigue.day THEN EXCLUDED.daily_limit ELSE character_fatigue.daily_limit END,
 day=CAST(max(EXCLUDED.day,character_fatigue.day) AS TEXT),
 updated_at=(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))
 RETURNING CAST(day AS TEXT) AS day,used,daily_limit,used_max`), account, id, day, limit).Scan(&out.Day, &out.Used, &out.Limit, &out.UsedMax)
	return out, e
}
