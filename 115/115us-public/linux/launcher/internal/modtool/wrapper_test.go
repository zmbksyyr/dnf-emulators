package modtool

import (
	"context"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

// 汉化启动宿主的查找/补齐（见 wrapper.go）：这一组用例钉住"未启用汉化时什么都不给"与
// "宿主就位时只 stat、不联网"两条边界 —— 启动流程在「开始游戏」里调用它们，任何一条写错
// 都会变成玩家侧可见的失败（没汉化却去下载 66 MB，或者有汉化却没注入）。

// enableLocalization 造出"已启用汉化"的现场，可选地放上宿主那一对文件。
func enableLocalization(t *testing.T, withWrapper bool) (client, host, dll string) {
	t.Helper()
	client = t.TempDir()
	dir := runtimeDir(client)
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "enabled"), []byte("1\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	if withWrapper {
		host = filepath.Join(dir, wrapperHostName)
		dll = filepath.Join(dir, wrapperDLLName)
		for _, path := range []string{host, dll} {
			if err := os.WriteFile(path, []byte("stub"), 0o700); err != nil {
				t.Fatal(err)
			}
		}
	}
	return client, host, dll
}

// 未启用汉化：文件就算在盘上也不该给出任何包装路径（调用方据此不注入环境变量）。
func TestWrapperPathsIgnoresDisabledLocalization(t *testing.T) {
	client := t.TempDir()
	dir := runtimeDir(client)
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	for _, name := range []string{wrapperHostName, wrapperDLLName} {
		if err := os.WriteFile(filepath.Join(dir, name), []byte("stub"), 0o700); err != nil {
			t.Fatal(err)
		}
	}
	pair, err := WrapperPaths(client)
	if err != nil {
		t.Fatalf("未启用汉化时不该报错：%v", err)
	}
	if pair.Host != "" || pair.DLL != "" {
		t.Fatalf("未启用汉化时不该给出包装路径：%+v", pair)
	}
}

// 启用汉化但宿主文件不在盘上：明确的错误（带目录），而不是一对空路径。
func TestWrapperPathsErrorsWhenAssetsMissing(t *testing.T) {
	client, _, _ := enableLocalization(t, false)
	pair, err := WrapperPaths(client)
	if err == nil {
		t.Fatal("宿主文件不在时应当报错（调用方据此直接失败，而不是拉起一个没汉化的客户端）")
	}
	if !strings.Contains(err.Error(), runtimeDir(client)) {
		t.Fatalf("错误里应带上宿主目录（去哪儿重新启用一目了然），实际：%v", err)
	}
	if pair.Host != "" || pair.DLL != "" {
		t.Fatalf("报错时不该给出半套路径：%+v", pair)
	}
}

// 宿主就位：EnsureWrapper 必须只做 stat 就返回（用连不上的 endpoint 当绊线：
// 一旦顺序写错先下载，这条用例就会失败）。
func TestEnsureWrapperReturnsReadyPairWithoutNetwork(t *testing.T) {
	client, host, dll := enableLocalization(t, true)
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	pair, err := EnsureWrapper(ctx, client, "http://127.0.0.1:1", "main", nil)
	if err != nil {
		t.Fatalf("宿主已就位时不该失败（也不该去联网）：%v", err)
	}
	if pair.Host != host || pair.DLL != dll {
		t.Fatalf("宿主路径 = %+v，want %s / %s", pair, host, dll)
	}
}

// 未启用汉化：EnsureWrapper 什么都不做（不下载、不报错、不给路径）。
func TestEnsureWrapperNoopWhenDisabled(t *testing.T) {
	client := t.TempDir()
	ctx, cancel := context.WithTimeout(context.Background(), time.Second)
	defer cancel()
	pair, err := EnsureWrapper(ctx, client, "http://127.0.0.1:1", "main", nil)
	if err != nil {
		t.Fatalf("未启用汉化时不该报错：%v", err)
	}
	if pair.Host != "" || pair.DLL != "" {
		t.Fatalf("未启用汉化时不该给出包装路径：%+v", pair)
	}
	if _, err := os.Stat(runtimeDir(client)); !os.IsNotExist(err) {
		t.Fatal("未启用汉化时不该在客户端目录里建出任何东西")
	}
}
