package main

// 回归用例：SQLite 档下「一键完成主线任务」真正落库的那条 upsert 必须能跑。
//
// 现场症状（2026-10-06 实机，SQLite 档）：界面上点「一键完成主线任务」→ 预览正常列出
// 533 个任务 → 保存时报
//
//	SQL logic error: near "DO": syntax error (1)
//
// 根因是 `INSERT INTO ... SELECT ... FROM json_each(...)` 后面直接跟 `ON CONFLICT`：
// SQLite 的语法分析器把那个 ON 读成连表的 `JOIN ... ON`，于是 DO 处语法错误。给 SELECT
// 补一个 WHERE（本文件的语句就是 `WHERE 1`）之后 ON 只能是 upsert 子句。
//
// 这条只有"真跑一次"才能验出来：语句是纯文本，编译期一个字都不会报。
// 库由服务端 SQLite 迁移的真实导出（sqlite-schema.sql）建，打开方式与 GM 一致。

import (
	"context"
	"database/sql"
	"encoding/json"
	"os"
	"path/filepath"
	"testing"

	"dfolauncher/gm/internal/dbx"

	_ "modernc.org/sqlite"
)

const (
	mainlineFixtureSchema = "../../internal/servercompat/storage/testdata/sqlite-schema.sql"
	mainlineIdentity      = "c638346fa77a523a77e7022aa19511951d4bb9619c7e0c035d0ff4835a8fc400"
)

func TestMainlineSkipStatementRunsOnSQLite(t *testing.T) {
	ctx := context.Background()
	path := filepath.Join(t.TempDir(), "dfolan.sqlite3")

	raw, err := os.ReadFile(mainlineFixtureSchema)
	if err != nil {
		t.Fatalf("读 SQLite schema 夹具失败：%v", err)
	}
	seed, err := sql.Open("sqlite", dbx.SQLiteDSN(path, 5000))
	if err != nil {
		t.Fatalf("建库失败：%v", err)
	}
	if _, err = seed.Exec(string(raw)); err != nil {
		seed.Close()
		t.Fatalf("建 schema 失败：%v", err)
	}
	if _, err = seed.Exec(`INSERT INTO accounts(username,development_only) VALUES('probe',1)`); err != nil {
		seed.Close()
		t.Fatalf("建账号失败：%v", err)
	}
	if _, err = seed.Exec(`INSERT INTO characters(account_id,wire_id,name,profession,create_request,config_version,state) VALUES(1,1,'hero',11,x'00',?,?)`,
		mainlineIdentity, []byte(`{"level":100}`)); err != nil {
		seed.Close()
		t.Fatalf("建角色失败：%v", err)
	}
	// 1001 已在进行中（走 ON CONFLICT 的 DO UPDATE 分支），1002 还没接取（走 INSERT 分支）。
	if _, err = seed.Exec(`INSERT INTO character_quests(character_id,quest_id,status,progress,config_version,progress_model) VALUES(1,1001,'accepted',3,?,'single-clear-map-remaining-v1')`,
		mainlineIdentity); err != nil {
		seed.Close()
		t.Fatalf("建进行中任务失败：%v", err)
	}
	seed.Close()

	db, err := dbx.Open(ctx, dbx.Config{Driver: dbx.DriverSQLite, SQLitePath: path})
	if err != nil {
		t.Fatalf("打开存档失败：%v", err)
	}
	defer db.Close()

	ids := []int32{1001, 1002}
	encoded, err := json.Marshal(ids)
	if err != nil {
		t.Fatalf("编码任务 ID 失败：%v", err)
	}

	tx, err := db.Begin(ctx)
	if err != nil {
		t.Fatalf("开事务失败：%v", err)
	}
	res, err := tx.Exec(ctx, mainlineSkipSQL(), int64(1), string(encoded), mainlineIdentity)
	if err != nil {
		_ = tx.Rollback(ctx)
		t.Fatalf("一键跳过主线任务在 SQLite 档下报错（这就是被修掉的那个回归）：%v", err)
	}
	if got := res.RowsAffected(); got != int64(len(ids)) {
		_ = tx.Rollback(ctx)
		t.Fatalf("影响行数 = %d，期望 %d（整组操作会被调用方回滚）", got, len(ids))
	}
	if err = tx.Commit(ctx); err != nil {
		t.Fatalf("提交失败：%v", err)
	}

	rows, err := db.Query(ctx, dbx.Same(`SELECT quest_id,status,progress,progress_model FROM character_quests WHERE character_id=1 ORDER BY quest_id`))
	if err != nil {
		t.Fatalf("复核查询失败：%v", err)
	}
	type row struct {
		id     int64
		status string
		prog   int64
		model  string
	}
	got, err := dbx.CollectRows(rows, func(r dbx.Row) (row, error) {
		var v row
		err := r.Scan(&v.id, &v.status, &v.prog, &v.model)
		return v, err
	})
	if err != nil {
		t.Fatalf("复核读取失败：%v", err)
	}
	if len(got) != 2 {
		t.Fatalf("应有 2 条任务记录，实际 %+v", got)
	}
	for _, v := range got {
		if v.status != "completed" || v.prog != 0 {
			t.Errorf("任务 %d 未按预期完成：%+v", v.id, v)
		}
	}
	// 1001 是原本就在进行中的行：走 ON CONFLICT 的 DO UPDATE，只改状态与进度，
	// 进度模型保持存档里那个（语句本来就不动这一列）；1002 是新插进来的行，
	// 进度模型记成 gm-mainline-skip-v1。
	if got[0].model != "single-clear-map-remaining-v1" {
		t.Errorf("已接取任务的进度模型被改了：%+v", got[0])
	}
	if got[1].model != "gm-mainline-skip-v1" {
		t.Errorf("新插入任务的进度模型不对：%+v", got[1])
	}
}
