// [115US-NEW:social-friend] 二开新增（上游基线无此文件）
package database

// 好友链路持久化：双向好友边表与待处理加好友申请表。
// 移植自官服好友语义（AddFriend 双边幂等、RemoveFriendResolved 正反边删、
// ConsumeFriendRequest 原子取删、ResolveFriendRequest 同事务接受）。
// 只新增表，不改写既有 accounts/characters：老数据不被打回、重启安全。

import (
	"bytes"
	"context"
	"database/sql"
	"fmt"
	"time"
	"unicode"
	"unicode/utf8"
)

// FriendKey 是一条好友关系某一侧的持久化标识：account id 是持久主键（与账号
// 绑定，重命名/换角色不影响关系），char/account 名字是客户端可见好友列表（1364）
// 构造时用的名字——线上列表本来就是按名字下发的；adventure 是该账号的**冒险团名**，
// 也是 1364/1365 名字块真正要下发的那一个（与登录名是两个独立字段）。
type FriendKey struct {
	AccountID int64
	Char      string
	Account   string
	Adventure string
}

func (k FriendKey) valid() bool {
	return k.AccountID > 0 && (k.Char != "" || k.Account != "")
}

// FriendRow 是读取回来的一条好友关系。GroupID 为 0 表示未分组。
//
// Adventure 是该好友的**冒险团名**（下发 1364/1365 名字块用）。空 = 对方尚未设置
// 冒险团名，此时按官服语义下发**空名块**，不用账号名顶替。
type FriendRow struct {
	Char      string
	Account   string
	Adventure string
	// Memo 是**我看这个好友**的备注（CMD1435 写），与"对方的资料"无关。
	Memo      string
	GroupID   int64
	CreatedAt time.Time
}

// FriendRequestRow 是一条已转达、尚待目标处理的加好友申请。它按
// (目标角色, 发起者角色, 发起者账号) 唯一，因此进程重启后仍能重新装载给客户端刷新使用。
type FriendRequestRow struct {
	RequesterAccountID int64
	RequesterChar      string
	RequesterAccount   string
	TargetChar         string
	TargetAccount      string
	RequestedName      string
	Message            string
	Token              []byte
	CreatedAt          time.Time
}

// friendQueries 是好友链路的手写 SQL 片段（SQLite-only 手工实现，风格与
// AccountSlotBonus 等引擎专属方法一致），挂在 querySet 上供事务内外共用。
type friendQueries interface {
	FriendUpsertEdge(ctx context.Context, accountID int64, char, account, adventure string) error
	FriendListEdges(ctx context.Context, accountID int64) ([]FriendRow, error)
	FriendFindEdge(ctx context.Context, accountID int64, char, account, adventure string) (FriendRow, bool, error)
	FriendDeleteEdge(ctx context.Context, accountID int64, char, account string) error
	FriendDeleteReverseEdges(ctx context.Context, otherAccountID int64, ownerAccount, ownerChar string) error
	FriendUpsertRequest(ctx context.Context, r FriendRequestRow) error
	FriendRequestsByTarget(ctx context.Context, targetChar string) ([]FriendRequestRow, error)
	FriendRequestsByRequester(ctx context.Context, requesterAccountID int64) ([]FriendRequestRow, error)
	FriendRequestFind(ctx context.Context, targetChar, requesterChar, requesterAccount string) (FriendRequestRow, bool, error)
	FriendRequestDelete(ctx context.Context, targetChar, requesterChar, requesterAccount string) error
	FriendUpdateInfo(ctx context.Context, accountID int64, char, account, memo string, group int64) error
	AccountIDByUsername(ctx context.Context, username string) (int64, error)
	AccountUsernameByID(ctx context.Context, accountID int64) (string, error)
	CharacterOwnerByName(ctx context.Context, char string) (int64, error)
	AccountIDByAdventureName(ctx context.Context, adventure string) (int64, error)
	AdventureNameOfAccount(ctx context.Context, accountID int64) (string, error)
}

func friendTime(ms int64) time.Time {
	if ms <= 0 {
		return time.Time{}
	}
	return time.UnixMilli(ms).UTC()
}

// friendQueryRows 与 sqlite_adapter_manual.go 的 queryRow/exec 同族：路由到事务内外的
// 活动句柄，使好友链路的多行查询在两种上下文都可用。
func (q *sqliteQueries) friendQueryRows(ctx context.Context, query string, args ...any) (*sql.Rows, error) {
	if q.tx != nil {
		return q.tx.QueryContext(ctx, query, args...)
	}
	return q.db.QueryContext(ctx, query, args...)
}

func (q *sqliteQueries) FriendUpsertEdge(ctx context.Context, accountID int64, char, account, adventure string) error {
	_, e := q.exec(ctx, `INSERT INTO account_friends(account_id,friend_char,friend_account,friend_adventure,created_at)
 VALUES(?,?,?,?,CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))
 ON CONFLICT(account_id,friend_char,friend_account)
 DO UPDATE SET friend_adventure=excluded.friend_adventure`,
		accountID, char, account, adventure)
	return storageError(e)
}

func (q *sqliteQueries) FriendListEdges(ctx context.Context, accountID int64) ([]FriendRow, error) {
	rows, e := q.friendQueryRows(ctx, `SELECT friend_char,friend_account,friend_adventure,friend_memo,group_id,created_at
 FROM account_friends WHERE account_id=? ORDER BY created_at,friend_char,friend_account`, accountID)
	if e != nil {
		return nil, storageError(e)
	}
	defer rows.Close()
	out := []FriendRow{}
	for rows.Next() {
		var f FriendRow
		var created int64
		if e = rows.Scan(&f.Char, &f.Account, &f.Adventure, &f.Memo, &f.GroupID, &created); e != nil {
			return nil, storageError(e)
		}
		f.CreatedAt = friendTime(created)
		out = append(out, f)
	}
	return out, storageError(rows.Err())
}

// FriendFindEdge 在当前账号已有的好友边中按 角色名/账号名/冒险团名 任一命中解析别名；
// 多重命中必须拒绝，不能更新或删除多人。
func (q *sqliteQueries) FriendFindEdge(ctx context.Context, accountID int64, char, account, adventure string) (FriendRow, bool, error) {
	rows, e := q.friendQueryRows(ctx, `SELECT friend_char,friend_account,friend_adventure,friend_memo,group_id,created_at
 FROM account_friends WHERE account_id=?
 AND ((?<>'' AND friend_char=?) OR (?<>'' AND friend_account=?) OR (?<>'' AND friend_adventure=?))`,
		accountID, char, char, account, account, adventure, adventure)
	if e != nil {
		return FriendRow{}, false, storageError(e)
	}
	defer rows.Close()
	var friend FriendRow
	count := 0
	for rows.Next() {
		var created int64
		if e = rows.Scan(&friend.Char, &friend.Account, &friend.Adventure, &friend.Memo, &friend.GroupID, &created); e != nil {
			return FriendRow{}, false, storageError(e)
		}
		friend.CreatedAt = friendTime(created)
		count++
	}
	if e = rows.Err(); e != nil {
		return FriendRow{}, false, storageError(e)
	}
	if count > 1 {
		return FriendRow{}, false, fmt.Errorf("好友名字存在歧义")
	}
	return friend, count == 1, nil
}

func (q *sqliteQueries) FriendDeleteEdge(ctx context.Context, accountID int64, char, account string) error {
	_, e := q.exec(ctx, `DELETE FROM account_friends WHERE account_id=? AND friend_char=? AND friend_account=?`,
		accountID, char, account)
	return storageError(e)
}

// FriendDeleteReverseEdges 删除「对方账号把 owner 列为好友」的反向边。反边仅属于选中
// 的对方账号，不按“谁把我列为好友”全库删除，避免误删第三人。
func (q *sqliteQueries) FriendDeleteReverseEdges(ctx context.Context, otherAccountID int64, ownerAccount, ownerChar string) error {
	_, e := q.exec(ctx, `DELETE FROM account_friends
 WHERE account_id=? AND (friend_account=? OR (?<>'' AND friend_char=?))`,
		otherAccountID, ownerAccount, ownerChar, ownerChar)
	return storageError(e)
}

func (q *sqliteQueries) FriendUpsertRequest(ctx context.Context, r FriendRequestRow) error {
	_, e := q.exec(ctx, `INSERT INTO account_friend_requests(requester_account_id,requester_char,requester_account,target_char,target_account,requested_name,request_message,token,created_at)
 VALUES(?,?,?,?,?,?,?,?,CAST((julianday('now') - 2440587.5) * 86400000000 AS INTEGER))
 ON CONFLICT(target_char,requester_char,requester_account) DO UPDATE SET
  requester_account_id=excluded.requester_account_id, target_account=excluded.target_account,
  requested_name=excluded.requested_name, request_message=excluded.request_message,
  token=excluded.token, created_at=excluded.created_at`,
		r.RequesterAccountID, r.RequesterChar, r.RequesterAccount, r.TargetChar, r.TargetAccount, r.RequestedName, r.Message, r.Token)
	return storageError(e)
}

const friendRequestColumns = `requester_account_id,requester_char,requester_account,target_char,target_account,requested_name,request_message,token,created_at`

func scanFriendRequest(scan func(dest ...any) error) (FriendRequestRow, error) {
	var r FriendRequestRow
	var created int64
	if e := scan(&r.RequesterAccountID, &r.RequesterChar, &r.RequesterAccount, &r.TargetChar, &r.TargetAccount, &r.RequestedName, &r.Message, &r.Token, &created); e != nil {
		return r, storageError(e)
	}
	r.CreatedAt = friendTime(created)
	return r, nil
}

func (q *sqliteQueries) FriendRequestsByTarget(ctx context.Context, targetChar string) ([]FriendRequestRow, error) {
	rows, e := q.friendQueryRows(ctx, `SELECT `+friendRequestColumns+`
 FROM account_friend_requests WHERE target_char=? ORDER BY created_at`, targetChar)
	if e != nil {
		return nil, storageError(e)
	}
	defer rows.Close()
	out := []FriendRequestRow{}
	for rows.Next() {
		r, e := scanFriendRequest(rows.Scan)
		if e != nil {
			return nil, e
		}
		out = append(out, r)
	}
	return out, storageError(rows.Err())
}

func (q *sqliteQueries) FriendRequestsByRequester(ctx context.Context, requesterAccountID int64) ([]FriendRequestRow, error) {
	rows, e := q.friendQueryRows(ctx, `SELECT `+friendRequestColumns+`
 FROM account_friend_requests WHERE requester_account_id=? ORDER BY created_at`, requesterAccountID)
	if e != nil {
		return nil, storageError(e)
	}
	defer rows.Close()
	out := []FriendRequestRow{}
	for rows.Next() {
		r, e := scanFriendRequest(rows.Scan)
		if e != nil {
			return nil, e
		}
		out = append(out, r)
	}
	return out, storageError(rows.Err())
}

func (q *sqliteQueries) FriendRequestFind(ctx context.Context, targetChar, requesterChar, requesterAccount string) (FriendRequestRow, bool, error) {
	r, e := scanFriendRequest(func(dest ...any) error {
		return q.queryRow(ctx, `SELECT `+friendRequestColumns+`
 FROM account_friend_requests WHERE target_char=? AND requester_char=? AND requester_account=?`,
			targetChar, requesterChar, requesterAccount).Scan(dest...)
	})
	if isNoRows(e) {
		return FriendRequestRow{}, false, nil
	}
	if e != nil {
		return FriendRequestRow{}, false, e
	}
	return r, true, nil
}

func (q *sqliteQueries) FriendRequestDelete(ctx context.Context, targetChar, requesterChar, requesterAccount string) error {
	_, e := q.exec(ctx, `DELETE FROM account_friend_requests WHERE target_char=? AND requester_char=? AND requester_account=?`,
		targetChar, requesterChar, requesterAccount)
	return storageError(e)
}

func (q *sqliteQueries) FriendUpdateInfo(ctx context.Context, accountID int64, char, account, memo string, group int64) error {
	_, e := q.exec(ctx, `UPDATE account_friends SET friend_memo=?,group_id=?
 WHERE account_id=? AND friend_char=? AND friend_account=?`,
		memo, group, accountID, char, account)
	return storageError(e)
}

func (q *sqliteQueries) AccountIDByUsername(ctx context.Context, username string) (int64, error) {
	var id int64
	if e := q.queryRow(ctx, `SELECT id FROM accounts WHERE username=?`, username).Scan(&id); e != nil {
		return 0, storageError(e)
	}
	return id, nil
}

func (q *sqliteQueries) AccountUsernameByID(ctx context.Context, accountID int64) (string, error) {
	var name string
	if e := q.queryRow(ctx, `SELECT username FROM accounts WHERE id=?`, accountID).Scan(&name); e != nil {
		return "", storageError(e)
	}
	return name, nil
}

// CharacterOwnerByName 返回在用角色名对应的账号 id（排除已删除角色）；不存在走 ErrNotFound。
func (q *sqliteQueries) CharacterOwnerByName(ctx context.Context, char string) (int64, error) {
	var accountID int64
	if e := q.queryRow(ctx, `SELECT account_id FROM characters WHERE name=? AND deleted_at IS NULL`, char).Scan(&accountID); e != nil {
		return 0, storageError(e)
	}
	return accountID, nil
}

// AccountIDByAdventureName 返回占用该冒险团名的账号 id；不存在走 ErrNotFound。
func (q *sqliteQueries) AccountIDByAdventureName(ctx context.Context, adventure string) (int64, error) {
	var accountID int64
	if e := q.queryRow(ctx, `SELECT account_id FROM account_adventures WHERE name=?`, adventure).Scan(&accountID); e != nil {
		return 0, storageError(e)
	}
	return accountID, nil
}

// AdventureNameOfAccount 读取账号的冒险团名（account_adventures.name，与
// prepareAdventure/1363 的取值同源）。未建立档案（无行）返回空串与 nil 错误。
func (q *sqliteQueries) AdventureNameOfAccount(ctx context.Context, accountID int64) (string, error) {
	var name string
	e := q.queryRow(ctx, `SELECT name FROM account_adventures WHERE account_id=?`, accountID).Scan(&name)
	if isNoRows(e) {
		return "", nil
	}
	if e != nil {
		return "", storageError(e)
	}
	return name, nil
}

// validateFriendText 对入库社交文本做最小防御性校验：UTF-8 合法、无控制字符、不超长。
func validateFriendText(text string, allowEmpty bool) error {
	if (!allowEmpty && text == "") || !utf8.ValidString(text) || len(text) > 4096 {
		return fmt.Errorf("社交存储文本为空、非法或超长")
	}
	for _, r := range text {
		if unicode.IsControl(r) {
			return fmt.Errorf("社交存储文本包含控制字符")
		}
	}
	return nil
}

// AdventureNameOfAccount 读取账号的冒险团名（与 prepareAdventure/1363 的取值同源）。
// 未建立档案（无行）返回空串与 nil 错误；好友链路在对方未设冒险团名时下发空名块。
func (s *Store) AdventureNameOfAccount(ctx context.Context, account int64) (string, error) {
	if account <= 0 {
		return "", nil
	}
	return s.queries.AdventureNameOfAccount(ctx, account)
}

// AccountUsernameByID 反查账号登录名（好友申请离线持久化时补 TargetAccount 用）。
func (s *Store) AccountUsernameByID(ctx context.Context, account int64) (string, error) {
	if account <= 0 {
		return "", ErrNotFound
	}
	return s.queries.AccountUsernameByID(ctx, account)
}

// CharacterOwnerByName 返回在用角色名对应的账号 id；不存在走 ErrNotFound。
func (s *Store) CharacterOwnerByName(ctx context.Context, char string) (int64, error) {
	if char == "" {
		return 0, ErrNotFound
	}
	return s.queries.CharacterOwnerByName(ctx, char)
}

// AccountIDByAdventureName 返回占用该冒险团名的账号 id；不存在走 ErrNotFound。
func (s *Store) AccountIDByAdventureName(ctx context.Context, adventure string) (int64, error) {
	if adventure == "" {
		return 0, ErrNotFound
	}
	return s.queries.AccountIDByAdventureName(ctx, adventure)
}

// ListFriends 读取某个账号的好友列表（按建立时间排序）。
func (s *Store) ListFriends(ctx context.Context, account int64) ([]FriendRow, error) {
	if account <= 0 {
		return nil, fmt.Errorf("好友列表缺少账号")
	}
	return s.queries.FriendListEdges(ctx, account)
}

// AddFriend 原子地建立双向好友关系。两条边在同一事务里按 ON CONFLICT DO NOTHING
// 语义写入：重复接受不会产生重复行，也不会只写一半。已存在时刷新冒险团名
// （朋友改名后重新接受/重登能让列表名字跟上）。
func (s *Store) AddFriend(ctx context.Context, a, b FriendKey) error {
	if !a.valid() || !b.valid() {
		return fmt.Errorf("好友关系参数无效")
	}
	if a.AccountID == b.AccountID {
		return fmt.Errorf("不能把自己加为好友")
	}
	tx, e := s.engine.begin(ctx)
	if e != nil {
		return e
	}
	defer tx.rollback(ctx)
	q := tx.queries()
	for _, edge := range [2][2]FriendKey{{a, b}, {b, a}} {
		owner, friend := edge[0], edge[1]
		if e = q.FriendUpsertEdge(ctx, owner.AccountID, friend.Char, friend.Account, friend.Adventure); e != nil {
			return e
		}
	}
	return tx.commit(ctx)
}

// RemoveFriendResolved 原子地删除双向好友关系，返回真正删掉的好友，供会话只撤销对应
// 缓存边；不能把幂等空删除当成成功变更。重复删除幂等：未命中返回 found=false。
//
// 定位方式（实机日志实证后的语义）：
//
//   - **正边**（owner 的账号 → 对方）：在 owner 的账号下按对方的 角色名/账号名/冒险团名
//     任一命中。上行 CMD1433 带的常常是**冒险团名**，只按 friend_char 匹配会一行都删不到。
//   - **反边**（对方账号 → owner）：按「谁把我列为好友」删，且只属于选中的对方账号。
//     不要求 key 带 AccountID —— 调用方（会话内存快照）本来就没有对方的账号 id。
func (s *Store) RemoveFriendResolved(ctx context.Context, owner, key FriendKey) (FriendRow, bool, error) {
	if !owner.valid() || (key.Char == "" && key.Account == "" && key.Adventure == "") {
		return FriendRow{}, false, fmt.Errorf("好友删除身份无效")
	}
	tx, e := s.engine.begin(ctx)
	if e != nil {
		return FriendRow{}, false, e
	}
	defer tx.rollback(ctx)
	q := tx.queries()
	friend, found, e := q.FriendFindEdge(ctx, owner.AccountID, key.Char, key.Account, key.Adventure)
	if e != nil || !found {
		return FriendRow{}, false, e
	}
	otherAccount, e := q.AccountIDByUsername(ctx, friend.Account)
	if e != nil {
		return FriendRow{}, false, e
	}
	if e = q.FriendDeleteEdge(ctx, owner.AccountID, friend.Char, friend.Account); e != nil {
		return FriendRow{}, false, e
	}
	if e = q.FriendDeleteReverseEdges(ctx, otherAccount, owner.Account, owner.Char); e != nil {
		return FriendRow{}, false, e
	}
	if e = tx.commit(ctx); e != nil {
		return FriendRow{}, false, e
	}
	return friend, true, nil
}

// RecordFriendRequest 幂等地登记一条待处理申请：同一个 (目标角色, 发起者) 只保留最新
// 一条，与会话内 friendRequestStore 的「按目标覆盖」语义一致（重启后重新装载也不会
// 出现重复行）。
func (s *Store) RecordFriendRequest(ctx context.Context, r FriendRequestRow) error {
	if r.TargetChar == "" || r.RequesterChar == "" || r.RequesterAccount == "" || r.RequesterAccountID <= 0 {
		return fmt.Errorf("待处理申请缺少目标或发起者身份")
	}
	if len(r.Token) != 4 {
		return fmt.Errorf("待处理申请 token 长度非法")
	}
	return s.queries.FriendUpsertRequest(ctx, r)
}

// PendingFriendRequests 读取发给某个目标角色的待处理申请。
func (s *Store) PendingFriendRequests(ctx context.Context, targetChar string) ([]FriendRequestRow, error) {
	if targetChar == "" {
		return nil, nil
	}
	return s.queries.FriendRequestsByTarget(ctx, targetChar)
}

// OutgoingFriendRequests 读取**本账号发起**、尚未被处理的待处理申请。
//
// 用途：NOTI1365 有两个方向 —— `01 00`（AccountFriendRequestIncoming）=「别人申请加我」，
// 发给被添加者；`01 01`（AccountFriendRequestEntry）=「我发出的申请」，发给发起者。
// 官服在刷新时会反复重发 `01 01`（token 不变），故发起侧申请也必须持久化、可反复装载。
func (s *Store) OutgoingFriendRequests(ctx context.Context, requesterAccountID int64) ([]FriendRequestRow, error) {
	if requesterAccountID <= 0 {
		return nil, nil
	}
	return s.queries.FriendRequestsByRequester(ctx, requesterAccountID)
}

// ConsumeFriendRequest 原子地取出并删除发给某个目标角色的最旧一条待处理申请，供
// 接受/拒绝使用。取删在同一事务里提交，重复接受/拒绝时第二次拿不到行（found=false），
// 天然幂等。
func (s *Store) ConsumeFriendRequest(ctx context.Context, targetChar string) (FriendRequestRow, bool, error) {
	var out FriendRequestRow
	if targetChar == "" {
		return out, false, nil
	}
	tx, e := s.engine.begin(ctx)
	if e != nil {
		return out, false, e
	}
	defer tx.rollback(ctx)
	q := tx.queries()
	pending, e := q.FriendRequestsByTarget(ctx, targetChar)
	if e != nil || len(pending) == 0 {
		return out, false, e
	}
	oldest := pending[0]
	if e = q.FriendRequestDelete(ctx, oldest.TargetChar, oldest.RequesterChar, oldest.RequesterAccount); e != nil {
		return out, false, e
	}
	if e = tx.commit(ctx); e != nil {
		return out, false, e
	}
	return oldest, true, nil
}

// ResolveFriendRequest 在同一事务里校验申请 token、（接受时）写双向好友边并删除申请，
// 失败不丢申请、不发成功。返回 found=false 表示申请已被处理（幂等空操作）。
//
// memo 非空时（接受流程可选的备注）额外写入 owner 侧那条好友边的备注。
func (s *Store) ResolveFriendRequest(ctx context.Context, request FriendRequestRow, owner FriendKey, accept bool, memo string) (bool, error) {
	if !owner.valid() || request.TargetChar == "" || request.RequesterChar == "" || request.RequesterAccount == "" {
		return false, fmt.Errorf("好友申请处理身份无效")
	}
	tx, e := s.engine.begin(ctx)
	if e != nil {
		return false, e
	}
	defer tx.rollback(ctx)
	q := tx.queries()
	stored, found, e := q.FriendRequestFind(ctx, request.TargetChar, request.RequesterChar, request.RequesterAccount)
	if e != nil || !found {
		return false, e
	}
	if len(request.Token) != 4 || !bytes.Equal(request.Token, stored.Token) {
		return false, fmt.Errorf("好友申请已经更新，请刷新后重试")
	}
	if (accept && owner.Account != stored.TargetAccount) || (!accept && owner.Account != stored.TargetAccount && owner.AccountID != stored.RequesterAccountID) {
		return false, fmt.Errorf("无权处理此好友申请")
	}
	if accept {
		if stored.RequesterAccountID <= 0 || stored.RequesterAccountID == owner.AccountID {
			return false, fmt.Errorf("好友申请发起者身份无效")
		}
		adventure, e := q.AdventureNameOfAccount(ctx, stored.RequesterAccountID)
		if e != nil {
			return false, e
		}
		other := FriendKey{AccountID: stored.RequesterAccountID, Char: stored.RequesterChar, Account: stored.RequesterAccount, Adventure: adventure}
		for _, edge := range [2][2]FriendKey{{owner, other}, {other, owner}} {
			if e = q.FriendUpsertEdge(ctx, edge[0].AccountID, edge[1].Char, edge[1].Account, edge[1].Adventure); e != nil {
				return false, e
			}
		}
		if memo != "" {
			if e = validateFriendText(memo, true); e != nil {
				return false, e
			}
			if e = q.FriendUpdateInfo(ctx, owner.AccountID, other.Char, other.Account, memo, 0); e != nil {
				return false, e
			}
		}
	}
	if e = q.FriendRequestDelete(ctx, stored.TargetChar, stored.RequesterChar, stored.RequesterAccount); e != nil {
		return false, e
	}
	if e = tx.commit(ctx); e != nil {
		return false, e
	}
	return true, nil
}

// SetFriendInfo 更新 owner 名下某好友的**备注与分组**（由 CMD1435 驱动）。
// 备注/分组是"我看对方"的属性，所以在双向表里**只改 owner 这一侧**，不动反向那条边。
// group <= 0 视为"未分组"（写 0）。好友不存在时报错（会话层据此回执失败但仍应答）。
func (s *Store) SetFriendInfo(ctx context.Context, owner FriendKey, friendChar, memo string, group int64) error {
	if !owner.valid() || friendChar == "" || group < 0 {
		return fmt.Errorf("好友备注或分组参数无效")
	}
	if e := validateFriendText(memo, true); e != nil {
		return e
	}
	tx, e := s.engine.begin(ctx)
	if e != nil {
		return e
	}
	defer tx.rollback(ctx)
	q := tx.queries()
	friend, found, e := q.FriendFindEdge(ctx, owner.AccountID, friendChar, friendChar, friendChar)
	if e != nil {
		return e
	}
	if !found {
		return fmt.Errorf("好友不存在，不更新备注")
	}
	if e = q.FriendUpdateInfo(ctx, owner.AccountID, friend.Char, friend.Account, memo, group); e != nil {
		return e
	}
	return tx.commit(ctx)
}
