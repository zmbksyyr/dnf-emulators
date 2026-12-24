// Package storeboot 负责"首次初始化本地存储"的守卫与执行（设计文档 §7.1）。
//
// 业主 2026-10-05 决策「彻底移除 pgsql 支持」之后只剩内置 SQLite 这一档：
//
//   - 没有数据库集群的创建与起停，也不再需要服务端 CLI 的 init-storage 子命令；
//   - "初始化"就是保证 runtime/storage/local.json 写实（driver=sqlite + 绝对 sqlite_path）——
//     库文件（含表结构）由服务端首次连接时按它自己的迁移账本创建；
//   - 历史状态 conflict / stale / orphan-db 随之消失：它们描述的都是 PostgreSQL 时代的
//     数据目录（"有配置没库" / "上次初始化没做完" / "有库没配置"）。
//
// 唯一要守的规矩没变：**不碰玩家的库文件**，也不预建一个空的 .sqlite3
//（预建空文件会让"到底是谁建了它"变得不可知）。
package storeboot

import (
	"fmt"
	"strings"

	"dfolauncher/internal/config"
	"dfolauncher/internal/logbus"
)

// State 描述本地存储的就绪状态。
type State string

const (
	// StateReady：活动档写实了 sqlite_path —— 直接点「开始游戏」即可。
	StateReady State = "ready"
	// StateNoInit：还没写 —— 启动器落一份（点「开始游戏」时会自动做，界面也可显式触发）。
	StateNoInit State = "no-init"
)

// Detect 判定当前状态。
//
// 只跟"活动档写实了没有"有关：库文件由服务端首次连接时创建，缺它不算"未初始化"。
func Detect(root string) State {
	if config.SQLitePathConfigured(root) {
		return StateReady
	}
	return StateNoInit
}

// ExplainState 把状态翻译成给玩家看的人话（含"别删存档"的提醒）。
func ExplainState(root string, st State) string {
	switch st {
	case StateReady:
		return "本地存储已经就绪：直接点「开始游戏」即可。" +
			"（" + config.DescribeStorageRoute(root) + " 就是你的游戏存档，请勿手动删除。）"
	case StateNoInit:
		return "本地存储尚未初始化：点「开始游戏」时启动器会自动落一份配置，" +
			"库文件由服务端首次连接时创建。"
	default:
		return "当前状态不允许初始化。"
	}
}

// Result 是初始化结果。
type Result struct {
	ConfigPath string `json:"config_path"`
	Driver     string `json:"driver,omitempty"`
}

// Options 是初始化参数。
type Options struct {
	Root string
}

// Initialize 执行首次初始化（= 把活动档写实成 SQLite 档）。
//
// 已经就绪时拒绝并给出人话说明：这是"绝不覆盖玩家手上的配置"的守卫，
// 界面也只在未初始化时才给这个入口。
func Initialize(opt Options, log *logbus.Bus) (Result, error) {
	if strings.TrimSpace(opt.Root) == "" {
		return Result{}, fmt.Errorf("未指定整合包目录")
	}
	if st := Detect(opt.Root); st == StateReady {
		return Result{}, fmt.Errorf("%s", ExplainState(opt.Root, st))
	}
	changed, err := config.EnsureStorageRoute(opt.Root)
	if err != nil {
		return Result{}, err
	}
	if log != nil {
		if changed {
			log.OK("本地存储已就绪：%s（库文件由服务端首次连接时创建）", config.DescribeStorageRoute(opt.Root))
		} else {
			log.Info("本地存储无需初始化：%s", config.DescribeStorageRoute(opt.Root))
		}
	}
	return Result{ConfigPath: config.LocalJSONPath(opt.Root), Driver: "sqlite"}, nil
}
