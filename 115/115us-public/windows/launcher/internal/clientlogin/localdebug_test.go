// [115US-NEW:clientlogin] 二开新增（上游基线无此文件）
package clientlogin

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 本地调试的端口口径：主机固定回环，端口沿用渠道地址；渠道没写端口时用兜底端口。
func TestLocalDebugAddrPortInheritance(t *testing.T) {
	cases := []struct {
		channel string
		want    string
	}{
		{"http://192.0.2.124:5051", "http://127.0.0.1:5051"},
		{"http://192.0.2.140:8090", "http://127.0.0.1:8090"},
		{"1.2.3.4:7001", "http://127.0.0.1:7001"},
		{"https://1.2.3.4:9000/", "http://127.0.0.1:9000"},
		{"http://game.example.com", "http://127.0.0.1:" + LocalDebugAPIPort}, // 无端口 → 兜底
		{"", "http://127.0.0.1:" + LocalDebugAPIPort},                        // 空渠道 → 兜底
		{"1.2.3.4:notaport", "http://127.0.0.1:" + LocalDebugAPIPort},        // 端口非数字 → 兜底
	}
	for _, c := range cases {
		if got := localDebugAddr(c.channel); got != c.want {
			t.Errorf("localDebugAddr(%q) = %q；期望 %q", c.channel, got, c.want)
		}
	}
}

// 勾选/取消只改生效地址，Config.ServerAddr（= 渠道地址、落盘值）一个字都不动，
// 所以「取消后又恢复」不依赖玩家或开发者重新填写地址。
func TestEffectiveServerAddrToggle(t *testing.T) {
	const channel = "http://192.0.2.124:5051"
	off := Config{ServerAddr: channel}
	if got := off.EffectiveServerAddr(); got != channel {
		t.Fatalf("未勾选应原样返回渠道地址，实际 %q", got)
	}
	on := Config{ServerAddr: channel, LocalDebug: true}
	if got := on.EffectiveServerAddr(); got != "http://127.0.0.1:5051" {
		t.Fatalf("勾选后应为回环地址，实际 %q", got)
	}
	if on.ServerAddr != channel {
		t.Fatalf("生效地址换算不该改动渠道地址，实际 %q", on.ServerAddr)
	}
	// 空地址 + 未勾选仍然为空（Validate 要给出「请填写服务器地址」），
	// 空地址 + 勾选必须拿到可用地址（开发者本机常常连 clientlogin.json 都没有）。
	// 下面这份带上客户端路径，好让「地址没填」这条判据单独说话。
	if err := (Config{}).Validate(); err == nil || !strings.Contains(err.Error(), "服务器地址") {
		t.Fatalf("空地址应报未填写，实际 %v", err)
	}
	if err := (Config{LocalDebug: true, ClientPath: `D:\x\DFO.exe`}).Validate(); err != nil {
		t.Fatalf("本地调试不该因渠道地址为空被挡，实际 %v", err)
	}
}

// DFO.exe 的 payload 主机同样跟生效地址走：勾选后频道目录服务指向本机。
func TestGamePayloadUsesLocalDebugHost(t *testing.T) {
	cfg := Config{ServerAddr: "http://192.0.2.124:5051", GamePort: DefaultGamePort, LocalDebug: true}
	got, err := GamePayload(cfg, "dev", strings.Repeat("a", 32))
	if err != nil {
		t.Fatalf("GamePayload 失败：%v", err)
	}
	want := "3?127.0.0.1?7001?dev?" + strings.Repeat("a", 32) + "?0?0?30?0?0?0"
	if got != want {
		t.Fatalf("payload = %s；期望 %s", got, want)
	}
	off, err := GamePayload(Config{ServerAddr: cfg.ServerAddr, GamePort: DefaultGamePort}, "dev", strings.Repeat("a", 32))
	if err != nil {
		t.Fatalf("未勾选时 GamePayload 失败：%v", err)
	}
	if !strings.HasPrefix(off, "3?192.0.2.124?7001?") {
		t.Fatalf("未勾选应仍是渠道地址，实际 %s", off)
	}
}

// 集成：DLL 存在 + JSON 里 local_debug=true 时的完整链路，含落盘往返。
func TestLoadConfigLocalDebugKeepsChannelAndRestores(t *testing.T) {
	dir := t.TempDir()
	if err := SaveConfig(dir, Config{ServerAddr: "http://10.0.0.9:5051", LocalDebug: true}); err != nil {
		t.Fatalf("写 JSON 失败：%v", err)
	}
	if _, err := WriteDistributedConfig(dir, DistributedConfig{ServerAddr: "http://192.0.2.124:5051"}); err != nil {
		t.Fatalf("写 DLL 失败：%v", err)
	}

	cfg, err := LoadConfig(dir)
	if err != nil {
		t.Fatalf("LoadConfig 失败：%v", err)
	}
	if !cfg.LocalDebug {
		t.Fatal("local_debug 应持久化并被读回")
	}
	// 渠道仍是 DLL 地址（DLL 优先），生效地址是回环 + 渠道端口。
	if cfg.ServerAddr != "http://192.0.2.124:5051" {
		t.Fatalf("渠道地址应仍取 DLL，实际 %q", cfg.ServerAddr)
	}
	if got := cfg.EffectiveServerAddr(); got != "http://127.0.0.1:5051" {
		t.Fatalf("生效地址应为 %q，实际 %q", "http://127.0.0.1:5051", got)
	}

	// 保存一次（例如切别的开关时顺带落盘）不能把 127.0.0.1 写进配置。
	if err := SaveConfig(dir, cfg); err != nil {
		t.Fatalf("SaveConfig 失败：%v", err)
	}
	raw, _ := os.ReadFile(filepath.Join(dir, "clientlogin.json"))
	if strings.Contains(string(raw), "127.0.0.1") {
		t.Fatalf("落盘配置里不该出现回环地址：%s", raw)
	}
	var persisted map[string]any
	if err := json.Unmarshal(raw, &persisted); err != nil {
		t.Fatalf("JSON 解析失败：%v", err)
	}
	if persisted["server_addr"] != "http://192.0.2.124:5051" {
		t.Fatalf("落盘 server_addr 被改写：%v", persisted["server_addr"])
	}
	if persisted["local_debug"] != true {
		t.Fatalf("落盘缺少 local_debug：%v", persisted)
	}

	// 取消勾选后恢复渠道口径（同一份配置，不重新读 DLL 也应恢复）。
	cfg.LocalDebug = false
	if got := cfg.EffectiveServerAddr(); got != "http://192.0.2.124:5051" {
		t.Fatalf("取消勾选应恢复渠道地址，实际 %q", got)
	}
	reloaded, err := LoadConfig(dir)
	if err != nil {
		t.Fatalf("二次 LoadConfig 失败：%v", err)
	}
	if reloaded.EffectiveServerAddr() != "http://127.0.0.1:5051" {
		t.Fatalf("落盘仍是勾选态，生效地址应为回环，实际 %q", reloaded.EffectiveServerAddr())
	}
}

// Service 层：切换本地调试要作废 API 客户端与登录态，否则外网票据会被带到本机地址上用。
func TestSetAppSettingsLocalDebugResetsSession(t *testing.T) {
	dir := t.TempDir()
	if err := SaveConfig(dir, Config{ServerAddr: "http://192.0.2.124:5051"}); err != nil {
		t.Fatalf("写 JSON 失败：%v", err)
	}
	svc, err := NewService(dir)
	if err != nil {
		t.Fatalf("NewService 失败：%v", err)
	}
	svc.mu.Lock()
	svc.lastLogin = &LoginResult{Username: "dev", WardrobeToken: "tok"}
	svc.lastPassword = "secret"
	svc.mu.Unlock()

	if err := svc.SetAppSettings(false, false, true); err != nil {
		t.Fatalf("SetAppSettings 失败：%v", err)
	}
	if svc.EffectiveAddr() != "http://127.0.0.1:5051" {
		t.Fatalf("勾选后生效地址应为回环，实际 %q", svc.EffectiveAddr())
	}
	cfg, login := svc.Snapshot()
	if login != nil {
		t.Fatal("切换地址后登录态应已清空")
	}
	if !cfg.LocalDebug {
		t.Fatal("LocalDebug 开关应已保存")
	}
	if _, _, ld := svc.AppSettings(); !ld {
		t.Fatal("AppSettings 应回报勾选态")
	}

	// 再取消：恢复渠道地址，且落盘的仍是渠道地址。
	if err := svc.SetAppSettings(false, false, false); err != nil {
		t.Fatalf("取消本地调试失败：%v", err)
	}
	if got := svc.EffectiveAddr(); got != "http://192.0.2.124:5051" {
		t.Fatalf("取消后应恢复渠道地址，实际 %q", got)
	}
	raw, _ := os.ReadFile(filepath.Join(dir, "clientlogin.json"))
	if strings.Contains(string(raw), "127.0.0.1") {
		t.Fatalf("落盘配置里不该出现回环地址：%s", raw)
	}
	if strings.Contains(string(raw), "local_debug") {
		t.Fatalf("取消后 local_debug 应省略（omitempty）：%s", raw)
	}
}

func TestSetServerAddressNormalizesAndSwitchesToCloud(t *testing.T) {
	dir := t.TempDir()
	if err := SaveConfig(dir, Config{LocalDebug: true}); err != nil {
		t.Fatal(err)
	}
	svc, err := NewService(dir)
	if err != nil {
		t.Fatal(err)
	}
	if err := svc.SetServerAddress("203.0.113.8"); err != nil {
		t.Fatal(err)
	}
	cfg, _ := svc.Snapshot()
	if cfg.ServerAddr != "http://203.0.113.8:5051" || cfg.LocalDebug {
		t.Fatalf("unexpected cloud config: %+v", cfg)
	}
	if err := svc.SetServerAddress("http://203.0.113.8:8090"); err != nil {
		t.Fatal(err)
	}
	cfg, _ = svc.Snapshot()
	if cfg.ServerAddr != "http://203.0.113.8:8090" {
		t.Fatalf("explicit API port lost: %s", cfg.ServerAddr)
	}
	for _, bad := range []string{"", "https://user@host", "host/path", "host?x=1"} {
		if err := svc.SetServerAddress(bad); err == nil {
			t.Errorf("accepted unsafe address %q", bad)
		}
	}
}

func TestDefaultClientCanBeSeparateSiblingPackage(t *testing.T) {
	root := t.TempDir()
	login := filepath.Join(root, "登录器")
	client := filepath.Join(root, "客户端")
	if err := os.MkdirAll(login, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(client, 0o755); err != nil {
		t.Fatal(err)
	}
	game := filepath.Join(client, "DFO.exe")
	if err := os.WriteFile(game, []byte("test"), 0o600); err != nil {
		t.Fatal(err)
	}
	if got := findDefaultClient(login); got != game {
		t.Fatalf("sibling client lookup = %q, want %q", got, game)
	}
}
