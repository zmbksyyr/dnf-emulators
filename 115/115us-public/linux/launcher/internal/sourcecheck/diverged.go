package sourcecheck

// 本文件处理另一类"编译失败"：本地**不缺**文件，但某个文件停在了旧版本。
//
// 现实案例（2026-09-21 玩家实测）：一次更新有 130 个文件，而 GitLab 的 compare 接口只返回
// 前 100 条 diff。internal/character/learning.go 在前 100 条里、被更新成新版，而
// internal/character/detail.go 排在其后、没被更新，两者对不上（`initialSkills` 一个返回
// 2 个值、一个按 1 个值用），go build 直接失败。更麻烦的是基线照样推进了，之后再也不会
// 重下这两个文件 —— 玩家怎么重试都修不好。
//
// 这里用上游 tree 的 blob id 与本地内容比对，把"内容不一致"的文件找出来，并支持从上游
// 重新覆盖（复用 update.Apply：有备份、有回滚、有断点缓存）。

import (
	"context"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"time"

	"dfolauncher/internal/nethealth"
	"dfolauncher/internal/update"
)

// statSize 返回文件字节数（拿不到就报 0，仅用于界面展示）。
func statSize(root, rel string) int64 {
	info, err := os.Stat(filepath.Join(root, filepath.FromSlash(rel)))
	if err != nil {
		return 0
	}
	return info.Size()
}

// FindDiverged 返回"上游有、本地也有、但内容不一致"的文本类文件（含 .go 与 configs/*.json）。
//
// 2026-09-25 起从 .go 扩到全部文本类：训练房事故里漏下的是 configs JSON（代码到了数据
// 没到、启动即崩），症状与 9/21 的 .go 停在旧版同型 —— 诊断面也应对齐。
func FindDiverged(ctx context.Context, root, endpoint, branch string) ([]File, error) {
	api, err := update.APIBase(endpoint)
	if err != nil {
		return nil, err
	}
	if strings.TrimSpace(branch) == "" {
		branch = "main"
	}
	client := nethealth.Client(60 * time.Second)
	paths, err := update.DivergedTextFiles(ctx, client, api, branch, root)
	if err != nil {
		return nil, err
	}
	out := make([]File, 0, len(paths))
	for _, p := range paths {
		rel := filepath.ToSlash(p)
		if !allowed(rel) {
			continue
		}
		out = append(out, File{Rel: rel, Size: statSize(root, rel)})
	}
	return out, nil
}

// Restore 从上游重新下载给定文件并覆盖本地；返回真正写入的路径。
//
// 走 update.Apply 而不是自己下载：那样才有逐文件备份、失败回滚、断点续传与下载缓存，
// 语义和"应用一次更新"完全一致（成功后基线也会被推到该 SHA，正是我们想要的）。
func Restore(ctx context.Context, root, endpoint, branch, sha string, files []File,
	progress func(stage string, done, total int64)) ([]string, error) {
	changes := make([]update.FileChange, 0, len(files))
	for _, f := range files {
		rel := filepath.ToSlash(strings.TrimSpace(f.Rel))
		if !allowed(rel) {
			continue
		}
		changes = append(changes, update.FileChange{Path: rel, Action: update.ActionUpdate})
	}
	if len(changes) == 0 {
		return nil, nil
	}
	if strings.TrimSpace(sha) == "" {
		return nil, fmt.Errorf("缺少上游提交号，无法恢复")
	}
	opt := update.Options{Root: root, Endpoint: endpoint, Branch: branch, Progress: progress}
	res := update.CheckResult{
		Endpoint:  endpoint,
		Branch:    branch,
		Remote:    update.Commit{SHA: sha},
		Files:     changes,
		HasUpdate: true,
	}
	if _, err := update.Apply(ctx, opt, res); err != nil {
		return nil, err
	}
	rels := make([]string, 0, len(changes))
	for _, c := range changes {
		rels = append(rels, c.Path)
	}
	return rels, nil
}
