package config

// storageroute.go 保证 runtime/storage/local.json 写实"内置 SQLite 的存档库文件在哪"。
//
// 历史：这里曾经是 SQLite / PostgreSQL 两条档位的读档、切档与模板机制
// （local.sqlite.json / local.postgres.json 两份模板 + SetStorageRoute + 档位提示 +
// DSN 打码）。业主 2026-10-05 决策「彻底移除 pgsql 支持」之后只剩 SQLite 这一档，
// 那套机制整体删除 —— 没有第二条档位可切，模板与"切档会带走什么"的说明也就没有意义。
//
// 现在只剩一件事：**把活动档写实**（driver=sqlite + 绝对 sqlite_path）。
//
//   - 全新整合包（没有 local.json）→ 落一份；
//   - 档存在、但没写 sqlite_path（例如手写的 `{}`）→ 补写成上面那份。必须补：服务端对
//     "什么都没写"的档会按它自己的默认档去找 PostgreSQL 并以
//     `storage configuration incomplete` 失败，失败点离原因很远；
//   - 档里已经写了 sqlite_path → 一个字节都不动（尊重玩家 / 发布方手写的路径）；
//   - 档里写了别的引擎（driver 非空且不是 sqlite）→ 明确报错，**绝不覆盖**。
//
// 写文件约定（与整合包既有脚本一致）：UTF-8 无 BOM + 结尾换行 + 4 空格缩进。

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"
)

// sqliteDBFileName 是内置 SQLite 档默认的库文件名（服务端首次连接时自己创建）。
const sqliteDBFileName = "dfolan.sqlite3"

// EnsureStorageRoute 保证活动档写实了 SQLite 存档库文件位置，返回"这次是否落过盘"。
//
// 调用方拿到 changed 后应当记一条日志：这是"启动器替你写了一份配置"，要留痕。
func EnsureStorageRoute(root string) (bool, error) {
	if strings.TrimSpace(root) == "" {
		return false, fmt.Errorf("未指定整合包目录，无法确认存档位置")
	}
	path := LocalJSONPath(root)
	data, readErr := os.ReadFile(path)
	if readErr != nil && !os.IsNotExist(readErr) {
		return false, fmt.Errorf("读取 %s 失败：%w", path, readErr)
	}
	if readErr == nil {
		profile, ok := decodeProfile(data)
		if !ok {
			// 不是合法 JSON 对象：服务端也读不了。宁可让启动失败并指名文件，
			// 也不要静默覆盖一份可能手工维护过的配置。
			return false, fmt.Errorf("%s 不是合法的 JSON 对象：请修复或删除它", path)
		}
		if driver := strings.ToLower(strings.TrimSpace(stringField(profile, "driver"))); driver != "" && driver != "sqlite" {
			return false, fmt.Errorf(
				"%s 里的 driver=%q 不是 sqlite：本启动器已只支持内置 SQLite 档，请修正或删除该文件",
				path, driver)
		}
		if strings.TrimSpace(stringField(profile, "sqlite_path")) != "" {
			return false, nil
		}
	}

	if err := os.MkdirAll(StorageDir(root), 0o755); err != nil {
		return false, fmt.Errorf("创建存储目录失败：%w", err)
	}
	body, err := sqliteRouteContent(root)
	if err != nil {
		return false, err
	}
	if err := writeFileAtomic(path, body, 0o644); err != nil {
		return false, fmt.Errorf("写入 %s 失败：%w", path, err)
	}
	return true, nil
}

// DescribeStorageRoute 用一句话说明存档库文件在哪（状态行、体检、日志共用）。
//
// 例：`SQLite（runtime\storage\dfolan.sqlite3）`。
func DescribeStorageRoute(root string) string {
	return "SQLite（" + displayPath(root, StorageDBPath(root)) + "）"
}

// sqliteRouteContent 生成活动档内容：driver + 绝对 sqlite_path 两个键。
//
// 形状与整合包既有的 local.sqlite.json 完全一致（Windows 原生反斜杠、4 空格缩进）。
func sqliteRouteContent(root string) ([]byte, error) {
	profile := map[string]any{
		"driver":      "sqlite",
		"sqlite_path": filepath.Join(StorageDir(root), sqliteDBFileName),
	}
	data, err := json.MarshalIndent(profile, "", "    ")
	if err != nil {
		return nil, err
	}
	return append(data, '\n'), nil
}

// sqliteFilePath 返回档里写的库文件路径；没写时回退到默认位置。
//
// 回退只为**描述**得出来（服务端要求绝对路径，缺它必然起不来）。
func sqliteFilePath(root string, profile map[string]any) string {
	if p := strings.TrimSpace(stringField(profile, "sqlite_path")); p != "" {
		return filepath.FromSlash(p)
	}
	return filepath.Join(StorageDir(root), sqliteDBFileName)
}

// displayPath 把库文件路径显示成"相对整合包目录"的短路径（包外路径原样显示）。
func displayPath(root, path string) string {
	if root != "" {
		if rel, err := filepath.Rel(root, path); err == nil && !strings.HasPrefix(rel, "..") {
			return rel
		}
	}
	return path
}

// decodeProfile 把一份 JSON 字节解成对象（含 BOM 容错；顶层不是对象时 ok=false）。
func decodeProfile(data []byte) (map[string]any, bool) {
	var profile map[string]any
	if err := json.Unmarshal(TrimBOM(data), &profile); err != nil {
		return nil, false
	}
	return profile, true
}
