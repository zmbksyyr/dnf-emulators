package update

// 真实冒烟：验证现构建对 GitLab v4 协议（gitgud.io 原更新源）的端到端兼容。
// 冒烟：验证现构建对 GitLab v4 协议（gitgud.io 原更新源）的端到端兼容。
// 运行：DFO_LIVE=1 go test ./internal/update -run TestV4LiveSmoke -v -timeout 3m
// 说明：gitgud.io 为海外直连，速度慢；超时失败多为网络可达性问题，不代表 v4 代码路径失效。

import (
	"context"
	"os"
	"testing"
	"time"
)

func TestV4LiveSmoke(t *testing.T) {
	if os.Getenv("DFO_LIVE") == "" {
		t.Skip("DFO_LIVE 未设置，跳过真实网络冒烟")
	}
	opt := Options{
		Endpoint: "https://gitgud.io/fuckworld/115", // 原更新源（GitLab v4）
		Branch:   "main",
	}
	ctx, cancel := context.WithTimeout(context.Background(), 120*time.Second)
	defer cancel()
	res, err := Check(ctx, opt)
	if err != nil {
		t.Fatalf("v4 Check 失败：%v", err)
	}
	t.Logf("remote=%s baseline=%t hasUpdate=%t commits=%d files=%d ignored=%d",
		res.Remote.ShortSHA, res.NoBaseline, res.HasUpdate, len(res.Commits), len(res.Files), res.Ignored)
	if res.Remote.ShortSHA == "" {
		t.Fatal("v4 检查未取到远端提交")
	}
}
