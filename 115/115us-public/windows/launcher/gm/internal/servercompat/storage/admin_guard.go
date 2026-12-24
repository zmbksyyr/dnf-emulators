package storage

import (
	"context"
)

// HoldAdminGuard 让离线管理与游戏会话互斥。
//
// 这一层只做转发：真正的互斥手段在 dbx/sqlite.go 里 —— 库文件旁边的租约文件
// <库文件>.admin-guard，与服务端同一份文件协议（那里写清了为什么不能用别的办法）。
// 历史上 PostgreSQL 档用的是咨询锁（锁挂在一条专用连接上），已随 PostgreSQL 支持一起删除。
//
// editing=false（游戏服务自身）拿不到租约就拒绝启动：说明已有管理写入在进行。
//
// editing=true（GM 写入）只做「尽力互斥」：单机环境里玩家常常一边开着游戏一边改存档，
// 改完退到选角界面重新进入角色就能看到结果，所以这里不再拦截写入。
// 拿不到租约只说明游戏服务正在运行，刷新时机由界面负责提示，不影响写入本身。
func (s *Store) HoldAdminGuard(ctx context.Context, editing bool) (func(), error) {
	return s.DB.HoldAdminGuard(ctx, editing)
}
