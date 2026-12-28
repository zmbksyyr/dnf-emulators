package storage

import (
	"context"
	"database/sql"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"dfolauncher/gm/internal/dbx"
	"dfolauncher/gm/internal/servercompat/game/protocol"

	// 注册 sqlite 驱动（与 dbx 内部用的是同一个纯 Go 实现）。
	_ "modernc.org/sqlite"
)

// 这些用例是「GM 的 SQLite 分支到底能不能跑」的验收门：
// 建一个与服务端同构的 SQLite 库（schema 来自 testdata/sqlite-schema.sql，即真实存档的
// sqlite_master 导出），然后真的执行 GM 会走的那些读写。
//
// 为什么必须真跑：两个引擎的方言差异是语义级的（时间列是整数微秒、JSON 在 BLOB 列、
// 没有行锁/序列、GREATEST 要写 max()……）。只靠「编译通过」看不出写错，只有真的执行
// 才能证明 —— 而写错一条 SQL 的代价是玩家存档。
func sqliteStore(t *testing.T) (*Store, string) {
	t.Helper()
	path := filepath.Join(t.TempDir(), "dfolan.sqlite3")
	schema, err := os.ReadFile(filepath.Join("testdata", "sqlite-schema.sql"))
	if err != nil {
		t.Fatalf("读 SQLite 夹具失败：%v", err)
	}
	raw, err := sql.Open("sqlite", dbx.SQLiteDSN(path, 5000))
	if err != nil {
		t.Fatalf("建夹具库失败：%v", err)
	}
	if _, err = raw.Exec(string(schema)); err != nil {
		raw.Close()
		t.Fatalf("应用 SQLite schema 失败：%v", err)
	}
	// 一个账号 + 一个角色 + 一条点券行：GM 打开后要读的就是这些。
	if _, err = raw.Exec(`INSERT INTO accounts(id,username,development_only) VALUES(1,'probe',1)`); err != nil {
		raw.Close()
		t.Fatalf("插入账号失败：%v", err)
	}
	if _, err = raw.Exec(`INSERT INTO characters(id,account_id,wire_id,name,profession,create_request,config_version,state)
 VALUES(1,1,1,'测试角色',0,?, 'pvf:test', ?)`, []byte{1, 2, 3}, []byte(`{"level":1,"inventory":{"items":[]}}`)); err != nil {
		raw.Close()
		t.Fatalf("插入角色失败：%v", err)
	}
	if err = raw.Close(); err != nil {
		t.Fatalf("关闭夹具库失败：%v", err)
	}
	store, err := Open(context.Background(), Config{Driver: dbx.DriverSQLite, SQLitePath: path})
	if err != nil {
		t.Fatalf("用 GM 的打开路径打开 SQLite 存档失败：%v", err)
	}
	t.Cleanup(store.Close)
	return store, path
}

// TestSQLiteReadsAndGrants 覆盖 GM 打开后在 SQLite 档下最先走到的读与写。
func TestSQLiteReadsAndGrants(t *testing.T) {
	store, _ := sqliteStore(t)
	ctx := context.Background()

	if exists, err := store.NameExists(ctx, "测试角色"); err != nil || !exists {
		t.Fatalf("NameExists 失败：exists=%v err=%v", exists, err)
	}
	roles, err := store.Characters(ctx, 1)
	if err != nil {
		t.Fatalf("Characters 失败：%v", err)
	}
	if len(roles) != 1 || roles[0].Name != "测试角色" {
		t.Fatalf("Characters 结果不对：%+v", roles)
	}
	// 角色行里最容易被 SQLite 侧写坏的两处：state（BLOB JSON）与 created_at（整数微秒）。
	if !json.Valid(roles[0].State) {
		t.Fatalf("state 不是有效 JSON：%q", roles[0].State)
	}
	if roles[0].CreatedAt.IsZero() {
		t.Fatal("created_at 解成了零值时间（整数微秒没有被驱动换算）")
	}
	if cera, err := store.AccountCera(ctx, 1); err != nil || cera != 0 {
		t.Fatalf("AccountCera 失败：cera=%d err=%v", cera, err)
	}

	// 点券发放：幂等闸门 + 余额 CHECK + 记账。
	first, err := store.ApplyManagedGrant(ctx, Grant{
		ID: "e2e-cera-1", AccountID: 1, Cera: 1000, Reason: "验收", Operator: "e2e",
	}, nil)
	if err != nil {
		t.Fatalf("发放点券失败：%v", err)
	}
	if !first.Applied || first.Cera != 1000 {
		t.Fatalf("发放结果不对：applied=%v cera=%d", first.Applied, first.Cera)
	}
	// 同一个流水号重放：必须不发第二次钱，并原样退回凭据。
	replay, err := store.ApplyManagedGrant(ctx, Grant{
		ID: "e2e-cera-1", AccountID: 1, Cera: 1000, Reason: "验收", Operator: "e2e",
	}, nil)
	if err != nil {
		t.Fatalf("重放同一流水号应成功返回原凭据：%v", err)
	}
	if replay.Applied {
		t.Fatal("重放同一流水号不该再次发放")
	}
	if cera, err := store.AccountCera(ctx, 1); err != nil || cera != 1000 {
		t.Fatalf("重放后余额应仍为 1000：cera=%d err=%v", cera, err)
	}

	// 角色维度发放：GM 的背包/等级/物品都走这条回调路径。
	granted, err := store.ApplyManagedGrant(ctx, Grant{
		ID: "e2e-role-1", AccountID: 1, Character: 1, Gold: 500, Reason: "验收", Operator: "e2e",
	}, func(_ dbx.Tx, role Character) (json.RawMessage, json.RawMessage, error) {
		state := map[string]any{}
		if err := json.Unmarshal(role.State, &state); err != nil {
			return nil, nil, err
		}
		state["level"] = 50
		state["gold"] = 500
		next, err := json.Marshal(state)
		if err != nil {
			return nil, nil, err
		}
		return next, json.RawMessage(`{"gold":500}`), nil
	})
	if err != nil {
		t.Fatalf("发放角色奖励失败：%v", err)
	}
	if !granted.Applied {
		t.Fatal("角色发放应当生效")
	}
	roles, err = store.Characters(ctx, 1)
	if err != nil {
		t.Fatalf("重新读角色失败：%v", err)
	}
	var state map[string]any
	if err := json.Unmarshal(roles[0].State, &state); err != nil {
		t.Fatalf("读回的 state 无法解析：%v", err)
	}
	if level, _ := state["level"].(float64); level != 50 {
		t.Fatalf("角色存档没有被写回：state=%v", state)
	}

	// 发放记录（GM 的「操作记录」页）。
	history, err := store.GrantHistory(ctx, 1, 10)
	if err != nil {
		t.Fatalf("GrantHistory 失败：%v", err)
	}
	if len(history) != 2 {
		t.Fatalf("发放记录应有 2 条，实际 %d 条：%v", len(history), history)
	}
}

// TestSQLiteUnportedStatementIsLoud 是安全底线：没有 SQLite 实现的语句必须**明确报错**，
// 绝不能把一段方言不对的 SQL 丢给 SQLite 去跑（那只会得到一个看不懂的语法错误，或者更糟）。
//
// 生产代码里已经没有未移植的语句了（最后一处奖励引导已经接到 account_unified_options，
// 见 TestSQLiteRewardGuideRoundTrip），所以这条底线改成**不依赖生产代码**：
// 直接在测试里造一条裸的 dbx.PGOnly（不追加 .Lite）当样本。
// 这样即便将来有人清掉最后一条 PGOnly，这里仍然钉着"闸门存在"这件事，不会退化成 t.Skip。
func TestSQLiteUnportedStatementIsLoud(t *testing.T) {
	store, _ := sqliteStore(t)
	ctx := context.Background()

	_, err := store.DB.Exec(ctx, dbx.PGOnly("测试未移植语句"), 1)
	if err == nil {
		t.Fatal("没有 SQLite 实现的语句必须报错，而不是把 PostgreSQL 原文丢给 SQLite 执行")
	}
	// 报错必须点名"哪个功能没实现"和"这个档没有实现"，玩家才照着能改；
	// 点名功能名同时反证了它走的是 dbx 的未实现闸门，而不是 SQLite 的 SQL 解析错误
	// （PGOnly 连 SQL 文本都没有，压根到不了 SQLite）。
	if !strings.Contains(err.Error(), "在 SQLite 档下尚未实现") || !strings.Contains(err.Error(), "测试未移植语句") {
		t.Fatalf("未实现的语句应报「<功能名> 在 SQLite 档下尚未实现」，实际：%v", err)
	}

	// 事务里也必须是同一道闸门，不能有"绕过 DB 层直连"的第二条路。
	tx, e := store.DB.Begin(ctx)
	if e != nil {
		t.Fatalf("开事务失败：%v", e)
	}
	defer tx.Rollback(ctx)
	if _, e = tx.Exec(ctx, dbx.PGOnly("事务内未移植语句")); e == nil || !strings.Contains(e.Error(), "在 SQLite 档下尚未实现") {
		t.Fatalf("事务里的未实现语句也必须响亮报错，实际：%v", e)
	}
}

// TestSQLiteRewardGuideRoundTrip 是奖励引导落到 account_unified_options 的端到端验收：
// 存 true → 读回 true；没行 / 只存了 0xffff 哨兵 → false（原 PG 的 COALESCE(...,false)）；
// 账号不存在 → 「奖励引导账号不存在」（INSERT ... SELECT 0 行那条 RowsAffected 判据）。
//
// 为什么必须真跑：这里换了存储表（account_reward_guide → account_unified_options）还换了
// 值域（boolean → 1/0，外加 0xffff 哨兵），"编译通过"完全看不出写错；写错的代价是
// 玩家每次连进来又被弹一次奖励引导。
func TestSQLiteRewardGuideRoundTrip(t *testing.T) {
	store, path := sqliteStore(t)
	ctx := context.Background()

	// 没行 = 未关闭（原 PG：COALESCE((SELECT ...),false)）。
	if dismissed, err := store.RewardGuideDismissed(ctx, 1); err != nil || dismissed {
		t.Fatalf("没存过就该是未关闭：dismissed=%v err=%v", dismissed, err)
	}

	if err := store.SaveRewardGuide(ctx, 1, true); err != nil {
		t.Fatalf("保存奖励引导失败：%v", err)
	}
	if dismissed, err := store.RewardGuideDismissed(ctx, 1); err != nil || !dismissed {
		t.Fatalf("存了 true 就该读回 true：dismissed=%v err=%v", dismissed, err)
	}

	raw, err := sql.Open("sqlite", dbx.SQLiteDSN(path, 5000))
	if err != nil {
		t.Fatalf("打开夹具库失败：%v", err)
	}
	defer raw.Close()
	// 值必须落在协议那一项上（客户端按 protocol.RewardGuideOption 还原），且是 1。
	var idx, value int
	if err = raw.QueryRow(`SELECT opt_index,value FROM account_unified_options WHERE account_id=1`).Scan(&idx, &value); err != nil {
		t.Fatalf("读回账号统一选项失败：%v", err)
	}
	if idx != int(protocol.RewardGuideOption) || value != 1 {
		t.Fatalf("奖励引导应存成 opt_index=%d value=1，实际 opt_index=%d value=%d",
			protocol.RewardGuideOption, idx, value)
	}

	// 哨兵：0xffff 表示"未设置"，必须按未关闭返回（与 AccountUnifiedOptions 同一口径）。
	if _, err = raw.Exec(`UPDATE account_unified_options SET value=65535 WHERE account_id=1 AND opt_index=190`); err != nil {
		t.Fatalf("写哨兵失败：%v", err)
	}
	if dismissed, err := store.RewardGuideDismissed(ctx, 1); err != nil || dismissed {
		t.Fatalf("0xffff 哨兵应按未设置返回 false：dismissed=%v err=%v", dismissed, err)
	}

	// 取消关闭：upsert 覆盖哨兵，值回到 0 且仍读回 false。
	if err = store.SaveRewardGuide(ctx, 1, false); err != nil {
		t.Fatalf("取消奖励引导失败：%v", err)
	}
	if dismissed, err := store.RewardGuideDismissed(ctx, 1); err != nil || dismissed {
		t.Fatalf("存了 false 就该读回 false：dismissed=%v err=%v", dismissed, err)
	}
	var rows int
	if err = raw.QueryRow(`SELECT COUNT(*) FROM account_unified_options WHERE account_id=1`).Scan(&rows); err != nil || rows != 1 {
		t.Fatalf("upsert 不该留下重复行：rows=%d err=%v", rows, err)
	}

	// 账号不存在：INSERT ... SELECT accounts 0 行 → RowsAffected 0 → 原样的中文报错。
	err = store.SaveRewardGuide(ctx, 999, true)
	if err == nil || !strings.Contains(err.Error(), "奖励引导账号不存在") {
		t.Fatalf("不存在的账号应报「奖励引导账号不存在」，实际：%v", err)
	}
	if err = raw.QueryRow(`SELECT COUNT(*) FROM account_unified_options WHERE account_id=999`).Scan(&rows); err != nil || rows != 0 {
		t.Fatalf("不存在的账号不该被写进账号选项：rows=%d err=%v", rows, err)
	}
	// 读一个不存在的账号照旧返回 false 且不报错（原 PG 的 COALESCE 语义）。
	if dismissed, err := store.RewardGuideDismissed(ctx, 999); err != nil || dismissed {
		t.Fatalf("不存在的账号读回应是 false 且无错：dismissed=%v err=%v", dismissed, err)
	}
}

// TestSQLiteMailIDAllocation 覆盖 SQLite 档的邮件取号。
//
// 附件编号要与正文共享一个号段（客户端凭附件编号领取），PostgreSQL 从 mailbox_id_seq 取号；
// SQLite 没有序列，改成推进 sqlite_sequence —— 它是 AUTOINCREMENT 读的高水位，推进它等于
// 预留下一个 id（服务端 sqlite_adapter_manual.go 的 advanceMailSequence 同一套做法）。
// 这里真验证三件事：号是递增的、正文 INSERT 用的是**预分配之后**的号（证明共享号段成立）、
// 升级包的 mailbox_id_sequence 表存在时会被对齐到不小于我们发出的号。
func TestSQLiteMailIDAllocation(t *testing.T) {
	store, path := sqliteStore(t)
	ctx := context.Background()

	tx, err := store.DB.Begin(ctx)
	if err != nil {
		t.Fatalf("开事务失败：%v", err)
	}
	first, err := store.nextMailID(ctx, tx)
	if err != nil {
		t.Fatalf("首次取号失败：%v", err)
	}
	second, err := store.nextMailID(ctx, tx)
	if err != nil {
		t.Fatalf("第二次取号失败：%v", err)
	}
	if first != 1 || second != second_expected(first) {
		t.Fatalf("取号应从这里开始并递增：first=%d second=%d", first, second)
	}
	if err = tx.Commit(ctx); err != nil {
		t.Fatalf("提交失败：%v", err)
	}

	// 正文 INSERT 不能自己另起号段：它必须用掉预分配号之后的下一个号。
	raw, err := sql.Open("sqlite", dbx.SQLiteDSN(path, 5000))
	if err != nil {
		t.Fatalf("打开夹具库失败：%v", err)
	}
	defer raw.Close()
	if _, err = raw.Exec(`INSERT INTO character_mail(recipient_id,sender_name,body,assets,expires_at)
 VALUES(1,'gm','正文',CAST('[]' AS BLOB),(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)))`); err != nil {
		t.Fatalf("插入正文失败：%v", err)
	}
	var bodyID int64
	if err = raw.QueryRow(`SELECT id FROM character_mail ORDER BY id DESC LIMIT 1`).Scan(&bodyID); err != nil {
		t.Fatalf("读正文编号失败：%v", err)
	}
	if bodyID != second+1 {
		t.Fatalf("正文编号应为预分配号的下一号（共享号段）：body=%d，预分配=%d/%d", bodyID, first, second)
	}

	// 升级包那张号段表存在时必须被对齐，否则两边会各自发出对方用过的号。
	if _, err = raw.Exec(`CREATE TABLE mailbox_id_sequence(name TEXT PRIMARY KEY, value INTEGER NOT NULL)`); err != nil {
		t.Fatalf("建升级包号段表失败：%v", err)
	}
	if _, err = raw.Exec(`INSERT INTO mailbox_id_sequence(name,value) VALUES('mailbox_id_seq',1)`); err != nil {
		t.Fatalf("写升级包号段失败：%v", err)
	}
	tx2, err := store.DB.Begin(ctx)
	if err != nil {
		t.Fatalf("开第二个事务失败：%v", err)
	}
	third, err := store.nextMailID(ctx, tx2)
	if err != nil {
		t.Fatalf("第三次取号失败：%v", err)
	}
	if err = tx2.Commit(ctx); err != nil {
		t.Fatalf("提交第二个事务失败：%v", err)
	}
	var aligned int64
	if err = raw.QueryRow(`SELECT value FROM mailbox_id_sequence WHERE name='mailbox_id_seq'`).Scan(&aligned); err != nil {
		t.Fatalf("读升级包号段失败：%v", err)
	}
	if aligned < third+1 {
		t.Fatalf("升级包号段应被对齐到不小于我们发出的号：aligned=%d，刚发出=%d", aligned, third)
	}
}

// second_expected 只是把「递增」写成可读的断言（避免在测试里硬编码 +1 的魔法）。
func second_expected(first int64) int64 { return first + 1 }

// TestSQLiteGMMailInsert 覆盖 GM 的「发放物品走邮件附件」在 SQLite 档的整条写路径。
//
// 这条路径以前在 SQLite 档下是**明确报错**的（取号只有 PostgreSQL 实现）：附件编号要与正文
// 共享一个号段，SQLite 没有序列。现在 nextMailID 用 sqlite_sequence 预分配，这里验证：
// 邮件真的写进去了、附件带上了预分配的编号、15 天保留期是整数微秒算术、容量统计能读回来。
func TestSQLiteGMMailInsert(t *testing.T) {
	store, path := sqliteStore(t)
	ctx := context.Background()
	tx, err := store.DB.Begin(ctx)
	if err != nil {
		t.Fatalf("开事务失败：%v", err)
	}
	ids, err := store.InsertGMMails(ctx, tx, 1, "gm", "SQLite 档邮件发放验收", [][]MailAsset{
		{{Item: json.RawMessage(`{"Template":3037,"Amount":1}`)}},
	})
	if err != nil {
		t.Fatalf("InsertGMMails 在 SQLite 档应可用：%v", err)
	}
	if err = tx.Commit(ctx); err != nil {
		t.Fatalf("提交失败：%v", err)
	}
	if len(ids) != 1 || ids[0] == 0 {
		t.Fatalf("应返回一个非零邮件编号：%v", ids)
	}

	raw, err := sql.Open("sqlite", dbx.SQLiteDSN(path, 5000))
	if err != nil {
		t.Fatalf("打开夹具库失败：%v", err)
	}
	defer raw.Close()
	var assets []byte
	var expires time.Time
	if err = raw.QueryRow(`SELECT assets,expires_at FROM character_mail WHERE id=?`, ids[0]).Scan(&assets, &expires); err != nil {
		t.Fatalf("读回 GM 邮件失败：%v", err)
	}
	var parsed []struct {
		ID   int64           `json:"ID"`
		Item json.RawMessage `json:"Item"`
	}
	if err = json.Unmarshal(assets, &parsed); err != nil {
		t.Fatalf("附件 JSON 无法解析：%v（原文 %s）", err, assets)
	}
	if len(parsed) != 1 || parsed[0].ID == 0 || !json.Valid(parsed[0].Item) {
		t.Fatalf("附件应带上预分配编号与物品 JSON：%+v", parsed)
	}
	if till := time.Until(expires); till < 14*24*time.Hour || till > 16*24*time.Hour {
		t.Fatalf("保留期应是 15 天（整数微秒算术），实际 %v", till)
	}
	// 邮箱读取（GM 打开邮箱页与发信前的容量判据）也要能在这条数据上跑。
	if unread, err := store.MailboxUnread(ctx, 1, 1); err != nil {
		t.Fatalf("MailboxUnread 失败：%v", err)
	} else if unread == 0 {
		t.Fatal("刚投递的未读邮件应被统计到")
	}
	if _, _, err = store.MailboxDeliveryState(ctx, 1, 1); err != nil {
		t.Fatalf("MailboxDeliveryState 失败：%v", err)
	}
}

// TestSQLiteIsTheOnlyEngine 钉住「PostgreSQL 档已整体移除」这条产品决策：
// 一份写着 PostgreSQL DSN 的旧 local.json 不再被当成 PostgreSQL，而是被判成 SQLite
// （随后由 openSQLite 报「未配置 sqlite_path」这种能照着修的错）；
// 显式写 driver=postgres 的文件则直接报错，不会被悄悄当成 SQLite 打开。
func TestSQLiteIsTheOnlyEngine(t *testing.T) {
	driver, err := dbx.EngineForConfig(Config{})
	if err != nil || driver != dbx.DriverSQLite {
		t.Fatalf("空配置应判为 sqlite：driver=%q err=%v", driver, err)
	}
	if _, err := dbx.EngineForConfig(Config{Driver: "postgres"}); err == nil {
		t.Fatal("driver=postgres 必须报错（本版本已移除 PostgreSQL 支持）")
	}
}
