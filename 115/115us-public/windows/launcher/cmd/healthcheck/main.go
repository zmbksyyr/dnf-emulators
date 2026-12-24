// healthcheck：命令行体检器（开发验证 / 排障复用）。
//
// 用法：
//
//	healthcheck                    # 快速体检（默认用体检程序**自身所在目录**作为整合包目录）
//	healthcheck -deep              # 追加客户端 SHA256 深度校验
//	healthcheck -json              # 输出 JSON（便于脚本消费）
//	healthcheck -root D:\115us     # 显式指定整合包目录
package main

import (
	"encoding/json"
	"flag"
	"fmt"
	"os"
	"path/filepath"
	"strings"

	"dfolauncher/internal/check"
)

func main() {
	rootFlag := flag.String("root", "", "整合包目录（缺省 = 体检程序所在目录）")
	deep := flag.Bool("deep", false, "启用客户端 SHA256 深度校验")
	asJSON := flag.Bool("json", false, "以 JSON 输出结果")
	verbose := flag.Bool("v", false, "打印每一项的详情")
	flag.Parse()

	root := *rootFlag
	if root == "" {
		root = exeDir()
	}

	res := check.Run(check.Options{RepoRoot: root, Deep: *deep}, nil, nil)

	if *asJSON {
		enc := json.NewEncoder(os.Stdout)
		enc.SetIndent("", "  ")
		_ = enc.Encode(res)
	} else {
		fmt.Printf("=== DFO-115US 环境体检 ===\n整合包目录: %s\n\n", root)
		for _, it := range res.Items {
			fmt.Printf("[%-4s] %-16s %s\n", strings.ToUpper(string(it.Level)), it.Name, it.Value)
			if it.Detail != "" && (*verbose || it.Level == check.LevelError || it.Level == check.LevelWarn) {
				for _, line := range strings.Split(it.Detail, "\n") {
					fmt.Printf("          %s\n", line)
				}
			}
		}
		fmt.Printf("\n汇总: %d 正常 / %d 警告 / %d 错误 / %d 信息   (耗时 %dms)\n",
			res.OK, res.Warn, res.Error, res.Info, res.ElapsedMS)
	}

	if res.Error > 0 {
		os.Exit(1)
	}
}

// exeDir 返回体检程序**自身所在目录**（与启动器同一条口径）。
//
// ★ 2026-10-05 业主决策：整合包目录的唯一来源就是"程序所在目录"，不再向上、也不再去找
// "上次记住的目录" —— 否则单独发出去的一个 exe 会误用机器上别的旧整合包。
// 需要指定别的目录时用 `-root <path>`（显式指定，不算发现）。
func exeDir() string {
	exe, err := os.Executable()
	if err != nil {
		return ""
	}
	return filepath.Dir(exe)
}
