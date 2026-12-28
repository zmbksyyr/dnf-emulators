package modtool

import (
	"os"
	"path/filepath"
	"strings"
	"testing"

	"dfolauncher/internal/update"
)

// 资源包的路径/大小/哈希必须与仓库里的真实文件一致：换了资源包却忘了改常量，
// 玩家要等 66 MB 下载完才被"校验失败"拦下来（甚至更糟：hash 写错就永远装不上）。
func TestBundleConstantsMatchRepository(t *testing.T) {
	rel := strings.TrimPrefix(bundleRelPath, "internal/modtool/")
	info, err := os.Stat(filepath.FromSlash(rel))
	if err != nil {
		t.Fatalf("仓库里找不到资源包 %s：%v", bundleRelPath, err)
	}
	if info.Size() != bundleSize {
		t.Fatalf("bundleSize 应为 %d，实际 %d", info.Size(), bundleSize)
	}
	sum, err := update.FileSHA256(filepath.FromSlash(rel))
	if err != nil {
		t.Fatal(err)
	}
	if !strings.EqualFold(sum, bundleSHA256) {
		t.Fatalf("bundleSHA256 应为 %s，实际 %s", sum, bundleSHA256)
	}
}

// 没有资源包（还没下载过）时不算就位；空客户端目录也不能崩。
func TestBundleReadyWithoutCache(t *testing.T) {
	if BundleReady("") {
		t.Fatal("未选择客户端时不应报告已就位")
	}
	if BundleReady(t.TempDir()) {
		t.Fatal("空目录里不应报告已就位")
	}
}

// 大小一样但内容不对的缓存（下了一半点、或被别的文件占位）必须判为不可用：
// 否则会把坏包喂给解压流程，报一堆看不懂的错误。
func TestBundleReadyRejectsCorruptCache(t *testing.T) {
	client := t.TempDir()
	path := bundlePath(client)
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}
	f, err := os.Create(path)
	if err != nil {
		t.Fatal(err)
	}
	// 稀疏文件：大小对得上，内容全是 0，哈希必然不符。
	if err := f.Truncate(bundleSize); err != nil {
		_ = f.Close()
		t.Skipf("本机不支持稀疏文件，跳过：%v", err)
	}
	if err := f.Close(); err != nil {
		t.Fatal(err)
	}
	if BundleReady(client) {
		t.Fatal("内容与清单不符的缓存不应算已就位")
	}
}
