package update

import (
	"context"
	"fmt"
	"path/filepath"
	"strings"
	"time"

	"dfolauncher/internal/nethealth"
)

// ProbeRelPath 是客户端的网络隔离探针：probe.cpp 的编译产物，
// 负责 WFP 回环隔离并启动游戏客户端（缺它就无法进游戏）。
//
// 背景：该文件是本地编译产物，长期不在源码仓库里（根 .gitignore 的 *.exe 排除），
// 因此"从仓库导出的整合包"可能缺它。修复方式有两种：
//   - 玩家点体检里的「一键修复」→ 本文件的 FetchServerFile 从更新源定点补取；
//   - 服务端仓库把 probe.exe 纳入版本控制后，常规「跟随更新」也会带上它。
const ProbeRelPath = "server/work/dfo_probe_tools/probe.exe"

// FetchServerFile 从更新源定点拉取 server/ 子树内的**单个文件**，返回落盘路径。
//
// 用途：整合包里缺某个文件时的定点修复（不必等一次完整的增量更新）。
// 约束：路径必须落在 server/ 子树内（设计文档 §8.6 的更新作用域），越界直接拒绝。
func FetchServerFile(ctx context.Context, opt Options, relPath string) (string, error) {
	clean := toServerRel(relPath)
	if clean == "" {
		return "", fmt.Errorf("修复路径为空")
	}
	if !isServerPath(clean) {
		return "", fmt.Errorf("只允许修复 server/ 子树内的文件：%s", relPath)
	}
	a, err := apiBase(opt.endpoint())
	if err != nil {
		return "", err
	}
	dest := toLocalPath(opt.Root, clean)
	if opt.Log != nil {
		opt.Log.Info("从更新源补取 %s（分支 %s）…", clean, opt.branch())
	}
	client := nethealth.Client(5 * time.Minute)
	if err := downloadFile(ctx, client, a, clean, opt.branch(), dest); err != nil {
		return "", err
	}
	return dest, nil
}

// toServerRel 把传入路径规范化为 "server/..." 形式（支持反斜杠与绝对路径）。
func toServerRel(p string) string {
	p = strings.TrimSpace(p)
	if p == "" {
		return ""
	}
	p = filepath.ToSlash(p)
	if i := strings.Index(p, "server/"); i >= 0 {
		p = p[i:]
	}
	return strings.TrimPrefix(p, "/")
}

// toLocalPath 把 server 相对路径拼到项目根下，并做越界防护。
func toLocalPath(root, clean string) string {
	if root == "" {
		root = "."
	}
	return filepath.Join(root, filepath.FromSlash(clean))
}
