package storage

import (
	"context"
	"dfolauncher/gm/internal/dbx"
	"encoding/json"
	"errors"
	"fmt"
	"time"
	"unicode/utf8"
)

var (
	ErrMailRecipient = errors.New("收件角色不存在")
	ErrMailSelf      = errors.New("不能给自己发送邮件")
	ErrMailFull      = errors.New("收件箱已满")
)

type MailAsset struct {
	ID      int64           `json:"id"`
	Gold    uint32          `json:"gold,omitempty"`
	Item    json.RawMessage `json:"item,omitempty"`
	Claimed bool            `json:"claimed,omitempty"`
}
type MailMessage struct {
	ID          int64       `json:"id"`
	SenderID    int64       `json:"sender_id"`
	RecipientID int64       `json:"recipient_id"`
	SenderName  string      `json:"sender_name"`
	Text        string      `json:"text"`
	Status      uint16      `json:"status"`
	Assets      []MailAsset `json:"assets"`
	ExpiresAt   time.Time   `json:"expires_at"`
	Deleted     bool        `json:"deleted,omitempty"`
}
type MailSendReceipt struct{ MessageID, RecipientID int64 }

// 只新增邮件表与序列，不修改已有角色和背包存档。附件采用同一编号
// 序列，避免正文编号和附件编号冲突；已领取的附件保留记录供审计。
func (s *Store) MigrateMailbox(ctx context.Context) error {
	// SQLite 档没有「建造邮件表与邮件编号序列」这一步：character_mail 由服务端的
	// SQLite 迁移一次建全（见 Store.Migrate 的注释），而 character_mail.id 是
	// INTEGER PRIMARY KEY AUTOINCREMENT —— 既没有序列可建，也没有「预分配 id」这回事
	// （id 由 INSERT 时分配，见本文件 nextMailID 的注释）。
	return nil
}

// 列清单在两个引擎逐字相同：这里没有 JSON 运算符、没有转型、也没有时间函数 ——
// created_at 由驱动按 _inttotime=1 + _time_integer_format=unix_micro 还原成 time.Time，
// state 无论是 jsonb 还是 BLOB 都由 []byte 收进 json.RawMessage。所以这段拼接片段
// 不需要 SQLite 版本；需要分叉的永远是包着它的那句谓词（now() / =ANY / FOR UPDATE）。
const mailCharacterColumns = `id,account_id,wire_id,name,profession,create_request,config_version,state,created_at`

func scanMailCharacter(row dbx.Row) (Character, error) {
	var c Character
	err := row.Scan(&c.ID, &c.AccountID, &c.WireID, &c.Name, &c.Profession, &c.Request, &c.ConfigVersion, &c.State, &c.CreatedAt)
	return c, err
}
func (s *Store) MailRecipient(ctx context.Context, name string) (Character, error) {
	// 纯接线查询：lower(name)=lower($1) 在两个引擎都成立，只是占位符写法不同，
	// 所以用 Portable（拼接片段本身两边逐字相同，见 mailCharacterColumns 的注释）。
	c, err := scanMailCharacter(s.DB.QueryRow(ctx, dbx.Portable(`SELECT `+mailCharacterColumns+` FROM characters WHERE lower(name)=lower($1) AND deleted_at IS NULL`).
		Op("按名字查收件角色"), name))
	if errors.Is(err, dbx.ErrNoRows) {
		err = ErrMailRecipient
	}
	return c, err
}

func readMailRows(rows dbx.Rows) ([]MailMessage, error) {
	defer rows.Close()
	out := []MailMessage{}
	for rows.Next() {
		var m MailMessage
		var assets []byte
		if err := rows.Scan(&m.ID, &m.SenderID, &m.RecipientID, &m.SenderName, &m.Text, &m.Status, &assets, &m.ExpiresAt, &m.Deleted); err != nil {
			return nil, err
		}
		if err := json.Unmarshal(assets, &m.Assets); err != nil {
			return nil, err
		}
		out = append(out, m)
	}
	return out, rows.Err()
}

const mailColumns = `m.id,coalesce(m.sender_id,0),m.recipient_id,m.sender_name,m.body,m.status,m.assets,m.expires_at,m.deleted_at IS NOT NULL`

// SQLite 分支的列清单只有最后一列不同：SQLite 里 `m.deleted_at IS NOT NULL` 的投影
// 是整数 0/1，服务端 sqlite 版本在投影处套了 CAST(... AS BOOLEAN)（读出来仍是 bool；
// GM 手工 Scan 成 bool 两种写法都成立，照抄服务端以求与它逐字一致）。
const mailColumnsLite = `m.id,coalesce(m.sender_id,0),m.recipient_id,m.sender_name,m.body,m.status,m.assets,m.expires_at,CAST((m.deleted_at IS NOT NULL) AS BOOLEAN)`

// mailboxCapacity 是「邮箱容量 = 邮件条数 + 未领取附件数」，SendMail 与 InsertGMMails
// 走的是同一条语义，所以两个引擎的分支只在这里写一次 —— 写两遍就会漂移（本文件里
// 拼接片段最容易出错的地方正是这种重复）。
//
// SQLite 分支有三处必须分叉：jsonb_array_elements→json_each（JSON 列是 BLOB，JSON1
// 直接吃得下）、(a->>'claimed')::boolean→json_extract(a.value,'$.claimed')（JSON 布尔
// 在 SQLite 里是 0/1，NOT coalesce(...,0) 才是「未领取」）、expires_at>now()→整数微秒
// 比较。谓词与投影不变（服务端 MailboxCapacity）。
var mailboxCapacity = dbx.PGOnly("统计邮箱容量").Lite(`SELECT count(*),CAST(coalesce(sum((SELECT count(*) FROM json_each(m.assets) a WHERE NOT coalesce(json_extract(a.value,'$.claimed'),0))),0) AS INTEGER) FROM character_mail m WHERE recipient_id=?1 AND deleted_at IS NULL AND (expires_at>(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) OR status=3)`)

// mailIDSetArg 把「邮件编号集合」转成 SQLite 认识的参数形状。
//
// SQLite 没有数组类型，服务端 sqlite 分支的写法是把集合当 JSON 数组文本
// （CAST(?N AS TEXT)）喂给 json_each。nil 必须是 NULL：LockMailbox 用
// `CAST(?3 AS TEXT) IS NULL` 表示「不过滤编号」，把 nil 写成
// "null" 或 "[]" 会把「读全部」变成「读 0 行」——那是语义改变，不是方言差异。
func (s *Store) mailIDSetArg(ids []int64) any {
	if ids == nil {
		return nil
	}
	encoded, err := json.Marshal(ids)
	if err != nil {
		// []int64 的 Marshal 不会失败；真失败了也绝不能退化成 nil（那意味着「不过滤」），
		// 给一个空集合让查询读到 0 行，由调用方按「编号无效」处理。
		return "[]"
	}
	return string(encoded)
}

// nextMailID 取下一个邮件编号（正文与附件**共用同一个号段**）。
//
// 为什么必须预分配：客户端领取附件时回传的就是附件的编号（`MailClaimRequest.IDs`），
// 而附件的编号要在正文 INSERT 之前就写进 assets JSON，所以两者必须来自同一个递增号段；
// PostgreSQL 用 `mailbox_id_seq` 显式取号，SQLite 用下面这套读改写。
//
// SQLite 侧没有序列，但 `sqlite_sequence` 就是 AUTOINCREMENT 分配器读的高水位、而且可写：
// 推进它等于把下一个 id 预留下来（服务端 internal/database/sqlite_adapter_manual.go 的
// advanceMailSequence 就是这么做的，这里逐条照抄）。整段读改写跑在调用方的事务里，
// 由 DSN 的 `_txlock=immediate` 串行化，所以「+1 → 读回」不会被别人插队。
//
// 不自己发明号（例如 max(id)+1，或者干脆给 0）：协议明确拒绝 id==0，猜号等于把一个
// 已经属于别人的附件编号发给玩家。
func (s *Store) nextMailID(ctx context.Context, tx dbx.Tx) (int64, error) {
	res, err := tx.Exec(ctx, stmtAdvanceMailSequence)
	if err != nil {
		return 0, err
	}
	if res.RowsAffected() == 0 {
		// 这张表还没写过：还没有 sqlite_sequence 行，先把共享号段开起来（下一号 = 1）。
		if _, err = tx.Exec(ctx, stmtSeedMailSequence); err != nil {
			return 0, err
		}
	}
	var id int64
	if err = tx.QueryRow(ctx, stmtReadMailSequence).Scan(&id); err != nil {
		return 0, err
	}
	// 20261004 升级包把同一个号段记在 mailbox_id_sequence 表里；一份由它建的存档会带这张表。
	// 只推进我们自己那一侧会让两个计数器错开，于是各自都可能发出对方已经用掉的号。
	// 这张表不存在时（本项目自己建的库）这段是空操作 —— 所以先查在不在，再对齐。
	var present int
	if err = tx.QueryRow(ctx, stmtMailSequenceTablePresent).Scan(&present); err != nil {
		return 0, err
	}
	if present > 0 {
		// 只往前对齐，绝不把对方的计数器往回拨（它可能已经比我们大）。
		if _, err = tx.Exec(ctx, stmtAlignMailSequence, id+1, id+1); err != nil {
			return 0, err
		}
	}
	return id, nil
}

// SQLite 侧取号用的四条语句。`sqlite_sequence` 是 SQLite 自己维护的表（任何带
// AUTOINCREMENT 的库都有它），`mailbox_id_sequence` 是升级包的表，可能不存在。
var (
	stmtAdvanceMailSequence = dbx.SQLiteOnly("预分配邮件编号（推进 sqlite_sequence）",
		`UPDATE sqlite_sequence SET seq = seq + 1 WHERE name = 'character_mail'`)
	stmtSeedMailSequence = dbx.SQLiteOnly("预分配邮件编号（起头 sqlite_sequence）",
		`INSERT INTO sqlite_sequence(name, seq) VALUES('character_mail', 1)`)
	stmtReadMailSequence = dbx.SQLiteOnly("预分配邮件编号（读回高水位）",
		`SELECT seq FROM sqlite_sequence WHERE name = 'character_mail'`)
	stmtMailSequenceTablePresent = dbx.SQLiteOnly("检查升级包号段表是否存在",
		`SELECT count(*) FROM sqlite_master WHERE type='table' AND name='mailbox_id_sequence'`)
	stmtAlignMailSequence = dbx.SQLiteOnly("对齐升级包号段表",
		`UPDATE mailbox_id_sequence SET value = ?1 WHERE name = 'mailbox_id_seq' AND value < ?2`)
)

func (s *Store) MailboxUnread(ctx context.Context, account, id int64) (uint16, error) {
	var n uint16
	// now() 必须分叉：SQLite 没有 now() 这个函数，时间列是整数微秒，所以「未过期」写成
	// expires_at>julianday('now') 换算出的微秒整数（服务端 sqlite/queries/mail.sql 口径）。
	err := s.DB.QueryRow(ctx, dbx.PGOnly("统计未读邮件").Lite(`SELECT count(*) FROM character_mail m JOIN characters c ON c.id=m.recipient_id WHERE c.account_id=?1 AND c.id=?2 AND c.deleted_at IS NULL AND m.deleted_at IS NULL AND m.status=1 AND m.expires_at>(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))`), account, id).Scan(&n)
	return n, err
}

// MailboxDeliveryState 在同一快照中读取最新投递编号和未读数。
// 已读、领取不会产生新编号；调用方保留编号高水位，删除或过期也不会重复提醒。
func (s *Store) MailboxDeliveryState(ctx context.Context, account, id int64) (int64, uint16, error) {
	var latest int64
	var unread uint16
	// 与 MailboxUnread 同一处时间分叉（now() → 整数微秒）；聚合列的 CAST 照抄服务端
	// sqlite 版本（那里是给 sqlc 推断类型用的，这里留着也不改变扫描结果）。
	err := s.DB.QueryRow(ctx, dbx.PGOnly("读取邮箱投递状态").Lite(`SELECT CAST(coalesce(max(m.id),0) AS INTEGER),count(*) FILTER (WHERE m.status=1) FROM character_mail m JOIN characters c ON c.id=m.recipient_id WHERE c.account_id=?1 AND c.id=?2 AND c.deleted_at IS NULL AND m.deleted_at IS NULL AND m.expires_at>(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))`), account, id).Scan(&latest, &unread)
	return latest, unread, err
}

func (s *Store) Mailbox(ctx context.Context, account, id int64) ([]MailMessage, error) {
	// 投影里的 m.deleted_at IS NOT NULL 换成 mailColumnsLite 的 BOOLEAN 版本，
	// 时间比较换成整数微秒；JOIN、归属判定与 ORDER BY 一字未改。
	rows, err := s.DB.Query(ctx, dbx.PGOnly("读取邮箱邮件").Lite(`SELECT `+mailColumnsLite+` FROM character_mail m JOIN characters c ON c.id=m.recipient_id WHERE c.account_id=?1 AND c.id=?2 AND c.deleted_at IS NULL AND m.deleted_at IS NULL AND (m.expires_at>(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) OR m.status=3) ORDER BY m.id`), account, id)
	if err != nil {
		return nil, err
	}
	return readMailRows(rows)
}

// SendMail 按角色编号顺序加锁，扣除发件人资产与入箱、幂等回执在同一
// 事务内提交。收件人只新增邮件，不覆盖在线角色缓存中的背包状态。
func (s *Store) SendMail(ctx context.Context, account, id int64, version, key, name, body string,
	prepare func(Character) (json.RawMessage, []MailAsset, error)) (Character, MailSendReceipt, bool, error) {
	var role Character
	var receipt MailSendReceipt
	fail := func(err error) (Character, MailSendReceipt, bool, error) { return Character{}, receipt, false, err }
	if account <= 0 || id <= 0 || key == "" || len(key) > 200 || prepare == nil || len(body) > 512 {
		return fail(fmt.Errorf("邮件事务参数无效"))
	}
	tx, err := s.DB.Begin(ctx)
	if err != nil {
		return fail(err)
	}
	defer tx.Rollback(ctx)
	var recipient int64
	err = tx.QueryRow(ctx, dbx.Portable(`SELECT id FROM characters WHERE lower(name)=lower($1) AND deleted_at IS NULL`).
		Op("按名字查收件角色编号"), name).Scan(&recipient)
	if errors.Is(err, dbx.ErrNoRows) {
		return fail(ErrMailRecipient)
	}
	if err != nil {
		return fail(err)
	}
	if recipient == id {
		return fail(ErrMailSelf)
	}
	// 两处必须分叉：id=ANY($1::bigint[]) 在 SQLite 里没有数组类型（编号集合当 JSON
	// 数组文本喂给 json_each），FOR UPDATE 在 SQLite 里没有对应语法（写事务由 DSN 的
	// _txlock=immediate 串行化）。谓词、投影与 ORDER BY 一字未改。
	rows, err := tx.Query(ctx, dbx.PGOnly("锁定收发双方角色行").Lite(`SELECT `+mailCharacterColumns+` FROM characters WHERE id IN (SELECT value FROM json_each(CAST(?1 AS TEXT))) AND deleted_at IS NULL ORDER BY id`), s.mailIDSetArg([]int64{id, recipient}))
	if err != nil {
		return fail(err)
	}
	var receiver Character
	count := 0
	for rows.Next() {
		c, e := scanMailCharacter(rows)
		if e != nil {
			rows.Close()
			return fail(e)
		}
		count++
		if c.ID == id {
			role = c
		} else {
			receiver = c
		}
	}
	err = rows.Err()
	rows.Close()
	if err != nil {
		return fail(err)
	}
	if count != 2 || role.AccountID != account || role.ConfigVersion != version || receiver.ConfigVersion != version {
		return fail(fmt.Errorf("邮件角色归属或配置版本无效"))
	}
	var prior []byte
	// 幂等回执的查询没有方言差异（outcome 在两个引擎都由 []byte 收下）。
	err = tx.QueryRow(ctx, dbx.Portable(`SELECT outcome FROM character_events WHERE character_id=$1 AND event_key=$2 AND model='mail-send-v1'`).
		Op("查发件流水回执"), id, key).Scan(&prior)
	if err == nil {
		if err = json.Unmarshal(prior, &receipt); err != nil {
			return fail(err)
		}
		return role, receipt, false, tx.Commit(ctx)
	}
	if !errors.Is(err, dbx.ErrNoRows) {
		return fail(err)
	}
	state, assets, err := prepare(role)
	if err != nil {
		return fail(err)
	}
	if !json.Valid(state) || len(assets) > 11 || len(role.Name) > 29 {
		return fail(fmt.Errorf("邮件资产或发件人名字无效"))
	}
	var mailCount, assetCount int
	err = tx.QueryRow(ctx, mailboxCapacity, recipient).Scan(&mailCount, &assetCount)
	if err != nil {
		return fail(err)
	}
	if mailCount >= 255 || assetCount+len(assets) > 255 {
		return fail(ErrMailFull)
	}
	for i := range assets {
		if assets[i].Claimed || (assets[i].Gold == 0 && len(assets[i].Item) == 0) || (len(assets[i].Item) > 0 && !json.Valid(assets[i].Item)) {
			return fail(fmt.Errorf("待发邮件附件无效"))
		}
		// 附件编号与正文共享一个号段，所以必须**先取号再插入**（见 nextMailID）。
		if assets[i].ID, err = s.nextMailID(ctx, tx); err != nil {
			return fail(err)
		}
	}
	if assets == nil {
		assets = []MailAsset{}
	}
	encoded, err := json.Marshal(assets)
	if err != nil {
		return fail(err)
	}
	// 当前客户端 DSTR 23016 明确说明未读邮件和附件保留 15 天。
	receipt.RecipientID = recipient
	// now()+interval '15 days' 必须分叉：SQLite 没有 interval 类型，而
	// datetime('now','+15 days') 会得到 TEXT、进不了整数微秒的 TIMESTAMP 列，所以
	// 15 天写成精确的微秒算术（15 × 86400 × 1e6 = 1296000000000）加在整数微秒的
	// now() 表达式上（服务端 InsertPlayerMail 就是这么写的）。assets 是 JSON 参数，
	// SQLite 侧列是 BLOB：原样绑定 []byte，不套 CAST（套了会把 JSON 值毁掉）。
	err = tx.QueryRow(ctx, dbx.PGOnly("投递玩家邮件").Lite(`INSERT INTO character_mail(sender_id,recipient_id,sender_name,body,assets,expires_at) VALUES(?1,?2,?3,?4,?5,(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER) + 1296000000000)) RETURNING id`), id, recipient, role.Name, body, encoded).Scan(&receipt.MessageID)
	if err != nil {
		return fail(err)
	}
	if _, err = tx.Exec(ctx, dbx.Portable(`UPDATE characters SET state=$2 WHERE id=$1`).Op("保存发件人存档"), id, state); err != nil {
		return fail(err)
	}
	prior, err = json.Marshal(receipt)
	if err != nil {
		return fail(err)
	}
	if _, err = tx.Exec(ctx, dbx.Portable(`INSERT INTO character_events(character_id,event_key,config_version,model,outcome) VALUES($1,$2,$3,'mail-send-v1',$4)`).Op("记录邮件发送流水"), id, key, version, prior); err != nil {
		return fail(err)
	}
	if err = tx.Commit(ctx); err != nil {
		return fail(err)
	}
	role.State = state
	return role, receipt, true, nil
}

// InsertGMMails 在 GM 审计事务内投递系统邮件，不修改在线角色的背包存档。
// 调用方须先锁定并核对收件角色；普通玩家邮件也锁同一角色行。
//
// 附件编号与正文共享一个号段，靠 nextMailID 预分配（两个引擎各自实现，见该函数）。
// groups 里每组至少 1 个附件，所以没有任何一条路径能绕开取号。
func (s *Store) InsertGMMails(ctx context.Context, tx dbx.Tx, recipient int64, sender, body string, groups [][]MailAsset) ([]int64, error) {
	if tx == nil || recipient <= 0 || sender == "" || len(sender) > 29 || len(body) > 512 || !utf8.ValidString(sender) || !utf8.ValidString(body) || len(groups) == 0 {
		return nil, fmt.Errorf("GM 邮件参数无效")
	}
	var mailCount, assetCount int
	// 同 SendMail：容量统计共用 mailboxCapacity（两个引擎的分支写在它那里）。
	if err := tx.QueryRow(ctx, mailboxCapacity, recipient).Scan(&mailCount, &assetCount); err != nil {
		return nil, err
	}
	totalAssets := 0
	for _, group := range groups {
		if len(group) == 0 || len(group) > 10 {
			return nil, fmt.Errorf("单封 GM 邮件附件数量无效")
		}
		totalAssets += len(group)
	}
	if mailCount+len(groups) > 255 || assetCount+totalAssets > 255 {
		return nil, ErrMailFull
	}
	ids := make([]int64, 0, len(groups))
	for _, group := range groups {
		assets := append([]MailAsset(nil), group...)
		for i := range assets {
			if assets[i].ID != 0 || assets[i].Gold != 0 || assets[i].Claimed || len(assets[i].Item) == 0 || !json.Valid(assets[i].Item) {
				return nil, fmt.Errorf("GM 邮件附件无效")
			}
			// 同 SendMail：附件编号与正文共享一个号段，由 nextMailID 预分配。
			id, err := s.nextMailID(ctx, tx)
			if err != nil {
				return nil, err
			}
			assets[i].ID = id
		}
		encoded, err := json.Marshal(assets)
		if err != nil {
			return nil, err
		}
		var id int64
		// 15 天保留期写成整数微秒算术，理由与 SendMail 的 InsertPlayerMail 相同。
		if err = tx.QueryRow(ctx, dbx.PGOnly("投递 GM 邮件").Lite(`INSERT INTO character_mail(recipient_id,sender_name,body,assets,expires_at) VALUES(?1,?2,?3,?4,(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER) + 1296000000000)) RETURNING id`), recipient, sender, body, encoded).Scan(&id); err != nil {
			return nil, err
		}
		ids = append(ids, id)
	}
	return ids, nil
}

// MutateMailbox 将领取入包、附件已领取标记、邮件状态和操作回执原子
// 提交。所有邮件均在当前账号角色下读取，客户端不能越权指定收件人。
func (s *Store) MutateMailbox(ctx context.Context, account, id int64, version, key, model string, messageIDs []int64,
	apply func(Character, []MailMessage) (json.RawMessage, []MailMessage, json.RawMessage, error)) (Character, json.RawMessage, bool, error) {
	fail := func(err error) (Character, json.RawMessage, bool, error) { return Character{}, nil, false, err }
	if account <= 0 || id <= 0 || key == "" || len(key) > 200 || (model != "mail-claim-v1" && model != "mail-status-v1") || apply == nil {
		return fail(fmt.Errorf("邮件更新参数无效"))
	}
	tx, err := s.DB.Begin(ctx)
	if err != nil {
		return fail(err)
	}
	defer tx.Rollback(ctx)
	// FOR UPDATE 去掉即可：写事务由 DSN 的 _txlock=immediate 串行化，
	// 谓词与投影逐字不变。
	role, err := scanMailCharacter(tx.QueryRow(ctx, dbx.PGOnly("锁定邮件所属角色行").Lite(`SELECT `+mailCharacterColumns+` FROM characters WHERE id=?1 AND account_id=?2 AND deleted_at IS NULL`), id, account))
	if err != nil {
		return fail(err)
	}
	if role.ConfigVersion != version {
		return fail(fmt.Errorf("邮件角色配置版本不匹配"))
	}
	var priorModel string
	var receipt json.RawMessage
	err = tx.QueryRow(ctx, dbx.Portable(`SELECT model,outcome FROM character_events WHERE character_id=$1 AND event_key=$2`).
		Op("查邮件操作流水"), id, key).Scan(&priorModel, &receipt)
	if err == nil {
		if priorModel != model {
			return fail(fmt.Errorf("邮件操作流水冲突"))
		}
		return role, receipt, false, tx.Commit(ctx)
	}
	if !errors.Is(err, dbx.ErrNoRows) {
		return fail(err)
	}
	// 删除回调可能紧接着领取回执到达；按请求编号读取软删除记录，才能
	// 幂等应答客户端的后续删除，而不把“已领取后自动删除”误报为失败。
	//
	// 三处分叉：$2::boolean→CAST(?2 AS BOOLEAN)（Go 的 bool 在驱动里绑成 0/1，
	// 服务端 UpdateMail/LockMailbox 就是这么写的）、$3::bigint[]→JSON 数组文本 +
	// json_each（参数形状由 mailIDSetArg 按引擎转，nil 保持 NULL 以维持「不过滤」
	// 的语义）、now()→整数微秒；FOR UPDATE 整句删掉。
	rows, err := tx.Query(ctx, dbx.PGOnly("锁定待更新邮件").Lite(`SELECT `+mailColumnsLite+` FROM character_mail m WHERE recipient_id=?1 AND (CAST(?2 AS BOOLEAN) OR (deleted_at IS NULL AND (expires_at>(CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) OR status=3))) AND (CAST(?3 AS TEXT) IS NULL OR id IN (SELECT value FROM json_each(CAST(?3 AS TEXT)))) ORDER BY id`), id, model == "mail-status-v1", s.mailIDSetArg(messageIDs))
	if err != nil {
		return fail(err)
	}
	messages, err := readMailRows(rows)
	if err != nil {
		return fail(err)
	}
	state, changed, receipt, err := apply(role, messages)
	if err != nil {
		return fail(err)
	}
	if !json.Valid(state) || !json.Valid(receipt) {
		return fail(fmt.Errorf("邮件事务结果无效"))
	}
	for _, m := range changed {
		assets, e := json.Marshal(m.Assets)
		if e != nil {
			return fail(e)
		}
		// 软删除的时间戳同样必须是整数微秒；$5 是 Go 的 bool，SQLite 侧的 CASE 条件
		// 按服务端 UpdateMail 的写法 CAST(?5 AS BOOLEAN)。
		result, e := tx.Exec(ctx, dbx.PGOnly("更新邮件附件与状态").Lite(`UPDATE character_mail SET assets=?3,status=?4,deleted_at=CASE WHEN CAST(?5 AS BOOLEAN) THEN (CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER)) ELSE NULL END WHERE id=?1 AND recipient_id=?2 AND deleted_at IS NULL`), m.ID, id, assets, m.Status, m.Deleted)
		if e != nil {
			return fail(e)
		}
		if result.RowsAffected() != 1 {
			return fail(fmt.Errorf("邮件状态已经改变"))
		}
	}
	if _, err = tx.Exec(ctx, dbx.Portable(`UPDATE characters SET state=$2 WHERE id=$1`).Op("保存领奖角色存档"), id, state); err != nil {
		return fail(err)
	}
	if _, err = tx.Exec(ctx, dbx.Portable(`INSERT INTO character_events(character_id,event_key,config_version,model,outcome) VALUES($1,$2,$3,$4,$5)`).Op("记录邮件操作流水"), id, key, version, model, receipt); err != nil {
		return fail(err)
	}
	if err = tx.Commit(ctx); err != nil {
		return fail(err)
	}
	role.State = state
	return role, receipt, true, nil
}
