package config

import (
	"os"
	"testing"
)

// 动态背景开关：缺省开启、读写往返、坏类型回落缺省。
func TestWallpaperEnabledDefaultAndRoundTrip(t *testing.T) {
	root := t.TempDir()

	if !WallpaperEnabled(root) {
		t.Fatal("没有设置文件时动态背景应默认开启")
	}
	if err := SetWallpaperEnabled(root, false); err != nil {
		t.Fatal(err)
	}
	if WallpaperEnabled(root) {
		t.Fatal("写入后应读回 false")
	}
	if err := SetWallpaperEnabled(root, true); err != nil {
		t.Fatal(err)
	}
	if !WallpaperEnabled(root) {
		t.Fatal("应读回 true")
	}
}

// 手改过的设置文件不该把功能整体带走：类型不对一律按缺省处理。
func TestWallpaperEnabledToleratesHandEditedDoc(t *testing.T) {
	root := t.TempDir()
	if err := os.WriteFile(SettingsPath(root), []byte(`{"wallpaper":{"enabled":"yes"}}`), 0o644); err != nil {
		t.Fatal(err)
	}
	if !WallpaperEnabled(root) {
		t.Fatal("坏类型应回落「开启」")
	}
}

// 设置文件里其它段必须原样留着（同一份文件也承载窗口/更新源/游戏模式）。
func TestSetWallpaperEnabledKeepsOtherSections(t *testing.T) {
	root := t.TempDir()
	if err := SetGameMode(root, GameModeOdyssey); err != nil {
		t.Fatal(err)
	}
	if err := SetWallpaperEnabled(root, false); err != nil {
		t.Fatal(err)
	}
	if got := GameMode(root); got != GameModeOdyssey {
		t.Fatalf("改背景开关不应动到游戏模式，实际 %q", got)
	}
}
