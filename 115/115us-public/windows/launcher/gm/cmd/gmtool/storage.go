package main

// 存储自举：GM 工具不要求管理员权限，自己把存储准备好。
//
// 本版本的 GM 只有 SQLite 一个档位，所以「启动存储」**没有任何进程要启动** —— 存档就是
// 一个库文件。库文件不存在时不在这里"顺手建一个"：一个空的同名库文件会让玩家以为存档还在，
// 而实际上什么都没有，所以把"先启动一次游戏，服务端首次连接时会建库"这句话明确交给
// dbx.openSQLite 去报。
//
// 历史上这里还有一条 PostgreSQL 分支：按 local.json 里的进程路径把数据库拉起来、再等端口就绪。
// PostgreSQL 支持整体移除后，那条路径（连同它用到的路径结构体、DSN 解析、端口探测与
// 数据库日志文件的提示）一并删掉了。

import (
	"fmt"
	"log"
	"os"
	"strings"

	"dfolauncher/gm/internal/dbx"
)

// startStorage 在存储没起来时按 local.json 把它准备好，并返回一段可读的说明写进启动日志。
//
// SQLite 档下这一步只做一件事：把「存档是哪个文件、需不需要先启动游戏」说清楚。
func startStorage(cfg dbx.Config) (string, error) {
	if _, err := dbx.EngineForConfig(cfg); err != nil {
		return "", err
	}
	return startSQLiteStorage(cfg)
}

// startSQLiteStorage 是「启动存储」的全部内容：没有进程可起，只需要把存档位置讲清楚。
//
// 库文件必须在：它在 = 服务端已经建过库（GM 只读/写已有 schema）；它不在 = 玩家还没启动过
// 游戏，此时 dbx.Open 会给出「先启动一次游戏，服务端首次连接时会建库」这句指引。
func startSQLiteStorage(cfg dbx.Config) (string, error) {
	path := strings.TrimSpace(cfg.SQLitePath)
	if path == "" {
		return "", fmt.Errorf("未配置 sqlite_path：请检查 server\\work\\dfo-lan\\runtime\\storage\\local.json" +
			"（先启动一次游戏，启动器会自己把这份档写成 SQLite 档并写上存档路径）")
	}
	if fi, err := os.Stat(path); err != nil {
		return "", fmt.Errorf("SQLite 存档不存在：%s（先启动一次游戏，服务端首次连接时会建库）", path)
	} else if fi.IsDir() {
		return "", fmt.Errorf("sqlite_path 指向的是目录：%s", path)
	}
	log.Printf("GM_PROGRESS: SQLite 档无需启动存储进程（存档：%s）", path)
	return "SQLite 档：存档就是 " + path + "，没有数据库进程需要启动", nil
}

// storageOpenFailure 把「打不开存储」翻译成玩家能照着做的指引。
//
// 路径一律相对整合包根写：以前写死的 D:\115us\... 在别的安装位置就是错的。
func storageOpenFailure(cfg dbx.Config, err error) string {
	return fmt.Sprintf("打开 SQLite 存档失败：%v\n\n"+
		"处理办法：\n"+
		"  1. 先在启动器里点一次「开始游戏」：SQLite 档的库由服务端首次连接时创建（存档就是那个 .sqlite3 文件）；\n"+
		"  2. 确认 server\\work\\dfo-lan\\runtime\\storage\\local.json 里的 sqlite_path 指向真实存档（必须是绝对路径）。\n", err)
}
