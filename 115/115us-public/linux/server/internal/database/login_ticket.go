// [115US-NEW:login-ticket] 二开新增（上游基线无此文件）
package database

import (
	"context"
	"database/sql"
	"errors"
)

// AccountLoginTicket 返回账号的进游戏票据（accounts.login_ticket）。
//
// 票据由 gmtool 在登录器登录成功时签发并轮换（launcher_ext.go SetAccountTicket），
// 网关在 CMD1 绑定时做强校验（cmd/wireprobe login_identity.go）：账号从未经登录器
// 登录（票据列为空串）时返回空串，由调用方决定拒绝还是降级。
//
// 注意 login_ticket 列由 launcher 迁移按需补列（ensureColumn）：纯 wireprobe 部署
// （gmtool 从未运行）该列可能不存在，此时返回错误，网关按「校验不可用」降级放行
// 并记事件，避免锁死单机/探测场景。
func (s *Store) AccountLoginTicket(ctx context.Context, username string) (string, error) {
	if username == "" {
		return "", errors.New("username required")
	}
	db, err := s.sqliteDB()
	if err != nil {
		return "", err
	}
	var ticket string
	err = db.QueryRowContext(ctx,
		`SELECT COALESCE(login_ticket,'') FROM accounts WHERE username=?`, username).Scan(&ticket)
	if errors.Is(err, sql.ErrNoRows) {
		return "", nil
	}
	return ticket, err
}
