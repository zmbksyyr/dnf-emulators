// [115US-NEW:clientlogin] 二开新增（上游基线无此文件）
package clientlogin

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 加密 → 解密必须逐字节还原原始内容。
func TestDistributedConfigRoundTrip(t *testing.T) {
	in := DistributedConfig{
		ServerAddr: "http://192.0.2.140:8090",
		ServerName: "一区",
	}
	data, err := EncryptDistributedConfig(in)
	if err != nil {
		t.Fatalf("加密失败：%v", err)
	}
	out, err := DecryptDistributedConfig(data)
	if err != nil {
		t.Fatalf("解密失败：%v", err)
	}
	if out.ServerAddr != in.ServerAddr || out.ServerName != in.ServerName || out.Version != 1 {
		t.Fatalf("还原不一致：%+v", out)
	}
	if out.GeneratedAt == "" {
		t.Fatal("GeneratedAt 应自动填充")
	}
}

// 篡改任何字节都必须被 GCM 标签识破。
func TestDistributedConfigTamperRejected(t *testing.T) {
	data, err := EncryptDistributedConfig(DistributedConfig{ServerAddr: "http://1.2.3.4:8090"})
	if err != nil {
		t.Fatalf("加密失败：%v", err)
	}
	data[len(data)-1] ^= 0xFF
	if _, err := DecryptDistributedConfig(data); err == nil {
		t.Fatal("被篡改的密文居然解密成功")
	}
}

// 魔数不符必须拒绝（防止把别的 DLL 误当分发配置）。
func TestDistributedConfigBadMagicRejected(t *testing.T) {
	if _, err := DecryptDistributedConfig([]byte("MZ....这不是分发配置")); err == nil {
		t.Fatal("魔数不符的数据居然被接受")
	}
}

// 写盘 → 读盘链路；同目录无文件时 LoadDistributedConfig 返回 (nil, nil)。
func TestDistributedConfigFileRoundTrip(t *testing.T) {
	dir := t.TempDir()
	if dc, err := LoadDistributedConfig(dir); err != nil || dc != nil {
		t.Fatalf("空目录应返回 (nil, nil)，实际 dc=%v err=%v", dc, err)
	}
	path, err := WriteDistributedConfig(dir, DistributedConfig{ServerAddr: "http://1.2.3.4:8090"})
	if err != nil {
		t.Fatalf("写盘失败：%v", err)
	}
	if filepath.Base(path) != ConfigDLLName {
		t.Fatalf("文件名应为 %s，实际 %s", ConfigDLLName, filepath.Base(path))
	}
	dc, err := LoadDistributedConfig(dir)
	if err != nil || dc == nil {
		t.Fatalf("读盘失败：dc=%v err=%v", dc, err)
	}
	if dc.ServerAddr != "http://1.2.3.4:8090" {
		t.Fatalf("地址不一致：%s", dc.ServerAddr)
	}
}

// LoadConfig 集成：DLL 存在时覆盖 JSON 里的服务器地址并标记锁定。
func TestLoadConfigDLLOverridesJSON(t *testing.T) {
	dir := t.TempDir()
	// 先落一份 JSON 配置（旧地址）
	if err := SaveConfig(dir, Config{ServerAddr: "http://127.0.0.1:8090"}); err != nil {
		t.Fatalf("写 JSON 失败：%v", err)
	}
	// 再落 DLL（新地址）
	if _, err := WriteDistributedConfig(dir, DistributedConfig{ServerAddr: "http://8.8.8.8:8090"}); err != nil {
		t.Fatalf("写 DLL 失败：%v", err)
	}
	cfg, err := LoadConfig(dir)
	if err != nil {
		t.Fatalf("LoadConfig 失败：%v", err)
	}
	if cfg.ServerAddr != "http://8.8.8.8:8090" {
		t.Fatalf("DLL 应覆盖 JSON 地址，实际 %s", cfg.ServerAddr)
	}
	if !cfg.ServerAddrLocked {
		t.Fatal("应标记 ServerAddrLocked")
	}
	// 落盘往返后锁定标记不应持久化（每次启动按 DLL 重算）
	if err := SaveConfig(dir, cfg); err != nil {
		t.Fatalf("SaveConfig 失败：%v", err)
	}
	raw, _ := os.ReadFile(filepath.Join(dir, "dfo-startup.json"))
	if strings.Contains(string(raw), "Locked") {
		t.Fatal("锁定标记不应写入 JSON")
	}
}

// NormalizeServerAddr 的各种输入形态。
func TestNormalizeServerAddr(t *testing.T) {
	cases := []struct{ host, port, want string }{
		{"192.0.2.140", "8090", "http://192.0.2.140:8090"},
		{"http://192.0.2.140", "8090", "http://192.0.2.140:8090"},
		{"http://192.0.2.140/", "", "http://192.0.2.140:8090"},
		{"192.0.2.140:9090", "8090", "http://192.0.2.140:9090"},
		{"game.example.com", "", "http://game.example.com:8090"},
	}
	for _, c := range cases {
		got, err := NormalizeServerAddr(c.host, c.port)
		if err != nil || got != c.want {
			t.Errorf("(%q,%q) = %q, %v；期望 %q", c.host, c.port, got, err, c.want)
		}
	}
	for _, bad := range [][2]string{{"", "8090"}, {"host", "abc"}, {"host", "0"}, {"host", "70000"}, {"a b", "1"}} {
		if _, err := NormalizeServerAddr(bad[0], bad[1]); err == nil {
			t.Errorf("%v 应被拒绝", bad)
		}
	}
}
