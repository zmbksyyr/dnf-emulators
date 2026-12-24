package check

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// utf8BOM 是 Windows 工具（PowerShell Set-Content -Encoding UTF8、记事本另存为）
// 写 JSON 时会留下的前导字节。
var utf8BOM = []byte{0xEF, 0xBB, 0xBF}

// stubOrchestratorProbe 把"会话编排 CLI 能力探测"换成一份查表实现，返回恢复函数。
//
// 效果等同 run.OrchestratorProbe，但不必在临时目录里造一份真的 PE 文件（那种文件没法在单测里
// 凭空生成），于是"正常 / 过旧 / 缺失"三态都能覆盖到。
func stubOrchestratorProbe(fn func(root, sub string) (string, bool, bool)) func() {
	old := orchestratorProbe
	orchestratorProbe = fn
	return func() { orchestratorProbe = old }
}

// itemByID 在体检结果里按 ID 取项。
func itemByID(res Result, id string) (Item, bool) {
	for _, it := range res.Items {
		if it.ID == id {
			return it, true
		}
	}
	return Item{}, false
}

// TestOrchestratorItem 覆盖"会话编排 CLI"这一项的三种状态与两个硬约束。
//
// 三态（探测结果来自 run.OrchestratorProbe，单测里注入）：
//   - 存在且自述支持 launch → ok；
//   - 存在但过旧（不支持 launch）→ warn（玩家最常见的坏法，必须能在默认"只看问题"里看见）；
//   - 缺失 → warn（**不能**是 error：程序还没下载时不该挡住体检与启动守卫）。
//
// 两个硬约束：不再有 runtime.python 项；不再有按 .py 脚本存在性判定的旧 server.scripts 项。
func TestOrchestratorItem(t *testing.T) {
	cases := []struct {
		name       string
		probe      func(root, sub string) (string, bool, bool)
		wantLevel  Level
		wantValue  string
		wantDetail []string
	}{
		{
			name: "存在且自述支持 launch",
			probe: func(root, _ string) (string, bool, bool) {
				return filepath.Join(root, "server", "work", "dfo-lan", "bin", "dfolauncher.exe"), true, true
			},
			wantLevel: LevelOK,
			wantValue: "dfolauncher.exe",
		},
		{
			name: "存在但过旧（不支持 launch）",
			probe: func(root, _ string) (string, bool, bool) {
				return filepath.Join(root, "server", "work", "dfo-lan", "bin", "dfolauncher.exe"), true, false
			},
			wantLevel:  LevelWarn,
			wantValue:  "版本过旧",
			wantDetail: []string{"server-bin", "更新"},
		},
		{
			name: "缺失",
			probe: func(root, _ string) (string, bool, bool) {
				return filepath.Join(root, "server", "work", "dfo-lan", "bin", "dfolauncher.exe"), false, false
			},
			wantLevel:  LevelWarn,
			wantValue:  "缺失",
			wantDetail: []string{"server-bin", "更新"},
		},
	}

	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			root := t.TempDir()
			if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
				t.Fatal(err)
			}
			// 探测的入参也要锁住：必须是 launch 子命令（停止路径另有 stop）。
			var gotSub string
			inner := tc.probe
			restore := stubOrchestratorProbe(func(r, sub string) (string, bool, bool) {
				gotSub = sub
				return inner(r, sub)
			})
			defer restore()

			res := Run(Options{RepoRoot: root}, nil, nil)
			if gotSub != "launch" {
				t.Fatalf("应探测 launch 子命令，实际探测 %q", gotSub)
			}

			it, ok := itemByID(res, "server.orchestrator")
			if !ok {
				t.Fatalf("缺少 server.orchestrator 项，实际：%+v", res.Items)
			}
			if it.Level != tc.wantLevel {
				t.Fatalf("级别 = %s，want %s（%+v）", it.Level, tc.wantLevel, it)
			}
			if !strings.Contains(it.Name, "会话编排 CLI") {
				t.Fatalf("项名应是「会话编排 CLI」，实际 %q", it.Name)
			}
			if !strings.Contains(it.Value, tc.wantValue) {
				t.Fatalf("取值应含 %q，实际 %q", tc.wantValue, it.Value)
			}
			for _, want := range tc.wantDetail {
				if !strings.Contains(it.Detail, want) {
					t.Fatalf("提示应含 %q（可执行的更新指引），实际 %q", want, it.Detail)
				}
			}

			// 硬约束：Python 相关项与旧的脚本存在性项都不再出现。
			for _, gone := range []string{"runtime.python", "server.scripts"} {
				if _, ok := itemByID(res, gone); ok {
					t.Fatalf("%s 项应已删除（启动链不再依赖 Python 脚本）", gone)
				}
			}
		})
	}
}

// 存档项只说内置 SQLite（业主 2026-10-05 决策「彻底移除 pgsql 支持」）。
//
// 两条硬约束：
//   - 全新整合包（没有 local.json）不许出现"缺 PostgreSQL 运行时 / 数据库端口 / 数据库账号密码"
//     这类与玩家无关的红灯，也不许出现任何"切换启动环境"的指引（没有第二条档位了）；
//   - 存档项恒为 info：说清库文件在哪、别删。
func TestStorageItemsAreSQLiteOnly(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	res := Run(Options{RepoRoot: root}, nil, nil)

	route, ok := itemByID(res, "storage.route")
	if !ok {
		t.Fatalf("缺少 storage.route 项，实际：%+v", res.Items)
	}
	if route.Level != LevelInfo {
		t.Errorf("存档项应是 info（说明「现在是什么」，不是「哪里坏了」），实际 %s", route.Level)
	}
	if !strings.Contains(route.Value, "SQLite") {
		t.Errorf("应显示内置 SQLite，实际 %q", route.Value)
	}
	if !strings.Contains(route.Detail, "请勿手动删除") {
		t.Errorf("提示里应含「请勿手动删除」，实际 %q", route.Detail)
	}
	// PostgreSQL 相关项一律不许出现：它们随「彻底移除 pgsql 支持」整体删除。
	for _, gone := range []string{"runtime.postgres", "ports.postgres", "storage.pgpassword"} {
		if _, ok := itemByID(res, gone); ok {
			t.Errorf("不该再出现 %s 项", gone)
		}
	}
	// 网关端口项必须在（它是现在唯一的端口项）。
	if _, ok := itemByID(res, "ports.gateway"); !ok {
		t.Error("应保留游戏网关端口项")
	}

	cfg, ok := itemByID(res, "storage.config")
	if !ok {
		t.Fatalf("缺少 storage.config 项，实际：%+v", res.Items)
	}
	if cfg.Level != LevelInfo {
		t.Errorf("未初始化应是 info（不是错误），实际 %s", cfg.Level)
	}
}

// 曾故障：server/launcher.local.json 带 BOM 时，裸 json.Unmarshal 报
// `invalid character 'ï'`，这里整份读空 → 界面显示"启动器配置：未配置"、
// "游戏客户端：未配置"，服务端程序也回落到默认值。
func TestLoadLauncherConfigToleratesBOM(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	body := []byte(`{"client_dir":"../client","server_binary":"work/dfo-lan/bin/x.exe"}`)
	p := filepath.Join(root, "server", "launcher.local.json")
	if err := os.WriteFile(p, append(append([]byte{}, utf8BOM...), body...), 0o644); err != nil {
		t.Fatal(err)
	}

	cfg, got := loadLauncherConfig(root)
	if got != p {
		t.Fatalf("带 BOM 的配置应被读到，期望路径 %q，实际 %q", p, got)
	}
	if cfg.ClientDir != "../client" {
		t.Fatalf("client_dir 期望 ../client，实际 %q", cfg.ClientDir)
	}
	if cfg.ServerBinary != "work/dfo-lan/bin/x.exe" {
		t.Fatalf("server_binary 期望 work/dfo-lan/bin/x.exe，实际 %q", cfg.ServerBinary)
	}
}

// 客户端校验清单同样来自外部（整合包提供者生成），带 BOM 时不应被当成"无清单"。
func TestLoadClientRequirementsToleratesBOM(t *testing.T) {
	root := t.TempDir()
	if err := os.MkdirAll(filepath.Join(root, "server"), 0o755); err != nil {
		t.Fatal(err)
	}
	body := []byte(`{"files":[{"name":"DFO.exe","size":246480896}]}`)
	p := filepath.Join(root, "server", "client-requirements.json")
	if err := os.WriteFile(p, append(append([]byte{}, utf8BOM...), body...), 0o644); err != nil {
		t.Fatal(err)
	}

	reqs := loadClientRequirements(root)
	if len(reqs) != 1 || reqs[0].Name != "DFO.exe" || reqs[0].Size != 246480896 {
		t.Fatalf("带 BOM 的清单应被读到，实际 %+v", reqs)
	}
}
