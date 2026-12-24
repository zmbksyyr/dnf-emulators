package appui

import (
	"crypto/sha256"
	"encoding/hex"
	"os"
	"path/filepath"
	"testing"
)

// 内置背景的大小与哈希常量必须与真实内嵌字节一致。
//
// 为什么单独立一条：extractLiveBG 靠"大小相符再验哈希"决定要不要重写那 80 MB，
// 换素材时只改文件、忘了改这两个常量，轻则每次启动白刷一遍，重则永远不刷新。
func TestLiveBGConstantsMatchEmbedded(t *testing.T) {
	data, err := liveBG.ReadFile("livebg/default.webm")
	if err != nil {
		t.Fatalf("内嵌背景读不出来：%v", err)
	}
	if int64(len(data)) != liveBGSize {
		t.Errorf("liveBGSize 已过期：内嵌实际 %d，常量 %d", len(data), liveBGSize)
	}
	sum := sha256.Sum256(data)
	if got := hex.EncodeToString(sum[:]); got != liveBGSHA256 {
		t.Errorf("liveBGSHA256 已过期：内嵌实际 %s", got)
	}
	if liveBGRel != "assets/"+liveBGName {
		t.Errorf("liveBGRel 与文件名脱节：%q", liveBGRel)
	}
}

// 释放走"缺了或内容不对才写"：正常启动只 stat + 验一次哈希，不重刷 80 MB。
func TestExtractLiveBGWritesOnce(t *testing.T) {
	uiDir := t.TempDir()
	if err := os.MkdirAll(filepath.Join(uiDir, "assets"), 0o755); err != nil {
		t.Fatal(err)
	}

	rel, err := extractLiveBG(uiDir)
	if err != nil {
		t.Fatalf("首次释放应成功：%v", err)
	}
	if rel != liveBGRel {
		t.Errorf("应返回相对路径 %q，实际 %q", liveBGRel, rel)
	}
	target := filepath.Join(uiDir, "assets", liveBGName)
	first, err := os.Stat(target)
	if err != nil {
		t.Fatal(err)
	}
	if first.Size() != liveBGSize {
		t.Fatalf("首次释放后大小应为 %d，实际 %d", liveBGSize, first.Size())
	}

	if _, err := extractLiveBG(uiDir); err != nil {
		t.Fatalf("第二次调用应直接命中：%v", err)
	}
	second, err := os.Stat(target)
	if err != nil {
		t.Fatal(err)
	}
	if !first.ModTime().Equal(second.ModTime()) {
		t.Error("内容没变时不应重写（会把 80 MB 白刷一遍）")
	}
}

// 磁盘上那份被截断（大小就不对）时必须重写，而不是拿着坏文件播不出来。
func TestExtractLiveBGRewritesCorruptFile(t *testing.T) {
	uiDir := t.TempDir()
	if err := os.MkdirAll(filepath.Join(uiDir, "assets"), 0o755); err != nil {
		t.Fatal(err)
	}
	target := filepath.Join(uiDir, "assets", liveBGName)
	if err := os.WriteFile(target, []byte("truncated"), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := extractLiveBG(uiDir); err != nil {
		t.Fatalf("坏文件应被重写：%v", err)
	}
	info, err := os.Stat(target)
	if err != nil {
		t.Fatal(err)
	}
	if info.Size() != liveBGSize {
		t.Errorf("重写后大小应为 %d，实际 %d", liveBGSize, info.Size())
	}
	sum, err := fileSHA256(target)
	if err != nil {
		t.Fatal(err)
	}
	if sum != liveBGSHA256 {
		t.Error("重写后内容哈希应与内嵌一致")
	}
}
