//go:build !windows

package main

import "context"

func diagnosticSystem(context.Context) map[string]any {
	return map[string]any{"available": false, "error": "系统进程、端口与磁盘查询目前仅支持Windows；日志与部署信息可用"}
}
