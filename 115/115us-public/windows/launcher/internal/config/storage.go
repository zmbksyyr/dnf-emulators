package config

import (
	"os"
	"path/filepath"
	"strings"
)

// storage.go 回答"这份整合包的存档库文件在哪、配置写实了没有"。
//
// 业主 2026-10-05 决策「彻底移除 pgsql 支持」之后，启动器只认内置 SQLite 这一档：
// 历史上那张"显式 driver / postgres_dsn / sqlite_path 三者判引擎"的判定表、以及全部
// PostgreSQL 字段（postgres_dsn / postgres_bin / postgres_data / max_connections）
// 都随 PG 支持一起下线。
//
// 服务端仍然按 local.json 里的 driver / sqlite_path 开库，所以**这两个字段必须写实** ——
// 见 storageroute.go 的 EnsureStorageRoute。

// StorageDBPath 返回活动档实际会用的存档库文件路径。
//
// 档里写了 sqlite_path 就用它（服务端要求绝对路径）；没写或读不到档时回退到
// <包根>\server\work\dfo-lan\runtime\storage\dfolan.sqlite3，只是为了**描述**得出来 ——
// 真正的落盘由 EnsureStorageRoute 保证。
func StorageDBPath(root string) string {
	profile, _ := readLocalProfile(root)
	return sqliteFilePath(root, profile)
}

// DefaultStorageDBPath 返回包内默认的存档库文件位置（不管档里写了什么）。
//
// 用途：envfix 要判断"档里写的路径是不是已经不在本机了"，就得跟这个标准位置比。
func DefaultStorageDBPath(root string) string {
	return filepath.Join(StorageDir(root), sqliteDBFileName)
}

// SQLitePathConfigured 报告活动档是否写实了 sqlite_path。
//
// 缺它服务端必然起不来（它拒绝相对路径），所以调用方据此给出"先让启动器写一份档"的
// 结论，而不是让失败发生在离原因很远的地方。
func SQLitePathConfigured(root string) bool {
	profile, ok := readLocalProfile(root)
	return ok && strings.TrimSpace(stringField(profile, "sqlite_path")) != ""
}

// readLocalProfile 读活动档 local.json 为一个 JSON 对象。
//
// ok 为 false 表示"拿不到可用的档位信息"：文件不存在、读不动、不是 JSON、或顶层不是对象。
// 调用方一律按"还没写实"处理（EnsureStorageRoute 会补一份）。
func readLocalProfile(root string) (map[string]any, bool) {
	data, err := os.ReadFile(LocalJSONPath(root))
	if err != nil {
		return nil, false
	}
	return decodeProfile(data)
}

// stringField 取 JSON 对象里的字符串字段（缺失或非字符串时返回空串）。
func stringField(profile map[string]any, key string) string {
	if v, ok := profile[key].(string); ok {
		return v
	}
	return ""
}
