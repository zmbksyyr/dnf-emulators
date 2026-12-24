package run

import (
	"encoding/json"
	"net"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
	"time"

	"dfolauncher/internal/config"
	"dfolauncher/internal/logbus"
	"dfolauncher/internal/svc"
)

// requireGatewayPortFree 跳过"本机已经有环境在跑"的机器（7001 被占用时 startFlow 会
// 直接报"端口已在监听"，那样测不到存档分支）。
func requireGatewayPortFree(t *testing.T) {
	t.Helper()
	if svc.Listening(gameGatewayPort) {
		t.Skipf("本机 %d 已在监听（有环境在跑），跳过", gameGatewayPort)
	}
}

// TestStartFlowWritesTheSQLiteProfile 是启动路径的核心用例（业主 2026-10-05 决策
// 「彻底移除 pgsql 支持」之后只剩内置 SQLite）：
//
//   - 全新 root（没有 local.json）→ 启动流程自己落一份 SQLite 活动档；
//   - 没有存储进程要起（以前的 startPostgres 注入点已随 PG 支持删除），也不会因为
//     "本机没有便携数据库"而报错：流程继续走到会话编排（报错只可能是缺编排 CLI）。
func TestStartFlowWritesTheSQLiteProfile(t *testing.T) {
	requireGatewayPortFree(t)

	root := t.TempDir()
	log := logbus.New(50)
	s := New(root, log, nil)

	err := s.startFlow(ModeServerOnly, nil)
	// 落到存档之后的失败只可能是"缺会话编排 CLI"：证明流程没有被存档挡住。
	if err == nil || !strings.Contains(err.Error(), "缺少服务端 Go 编排 CLI") {
		t.Fatalf("应从存档继续走到会话编排，实际 err=%v", err)
	}

	// 启动流程必须把存档档写实（服务端读的就是这份文件）。
	local := config.LocalJSONPath(root)
	if _, statErr := os.Stat(local); statErr != nil {
		t.Fatalf("启动流程应落下活动档 %s：%v", local, statErr)
	}
	if !config.SQLitePathConfigured(root) {
		t.Fatal("落盘后应能从活动档读出 sqlite_path")
	}

	// 日志要能一眼看出这次存档是什么（可观测性契约）。
	var sawStorage bool
	for _, line := range log.Snapshot() {
		if strings.Contains(line.Text, "存档") && strings.Contains(line.Text, "SQLite") {
			sawStorage = true
		}
	}
	if !sawStorage {
		t.Fatalf("日志里应说明本次的存档，实际：%+v", log.Snapshot())
	}
}

// 读不懂的活动档（非法 JSON）必须挡住启动并指名文件：带着它去起服务端只会得到更难诊断的报错。
func TestStartFlowRefusesBrokenStorageProfile(t *testing.T) {
	requireGatewayPortFree(t)

	root := t.TempDir()
	if err := os.MkdirAll(config.StorageDir(root), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(config.LocalJSONPath(root), []byte("{ oops"), 0o644); err != nil {
		t.Fatal(err)
	}

	err := New(root, logbus.New(20), nil).startFlow(ModeServerOnly, nil)
	if err == nil {
		t.Fatal("非法活动档应挡住启动")
	}
	if !strings.Contains(err.Error(), "local.json") {
		t.Errorf("报错应指名文件，实际 %v", err)
	}
}

// 停止路径：游戏网关端口仍被占着时必须如实报「挡住」，绝不能打「环境已完全停止」。
//
// 历史：这条用例过去叫 TestStopFlowStorageRouteGate，用两个档位比对"要不要再停一次 PG"。
// 存储端口与 StopPostgres 随「彻底移除 pgsql 支持」一起下线，现在只钉端口复核这一条。
func TestStopFlowReportsBlockedGatewayPort(t *testing.T) {
	ln, err := net.Listen("tcp", "127.0.0.1:"+strconv.Itoa(gameGatewayPort))
	if err != nil {
		t.Skipf("本机 %d 已被占用或无法监听，跳过：%v", gameGatewayPort, err)
	}
	defer ln.Close()

	// 与 run_test.go 的 TestStopFlowReportsStillBusyPorts 同理：端口一直占着的现场在生产里
	// 要等满 10 秒预算（Fix 2），测试里把它压到毫秒级。断言一个字都没改。
	shrinkStopPortWait(t, 40*time.Millisecond, 5*time.Millisecond)

	root := t.TempDir()
	if err := New(root, logbus.New(50), nil).stopFlow(); err == nil {
		t.Fatal("7001 仍在监听时 stopFlow 应返回错误")
	}
}

// 一个容易被忽略的细节：EnsureStorageRoute 只写档，**不建库文件**——SQLite 库由服务端
// 首次连接时自己创建（所以不需要预建空文件，也没有数据库初始化那一步）。
func TestEnsureStorageRouteDoesNotCreateTheDatabaseFile(t *testing.T) {
	root := t.TempDir()
	if _, err := config.EnsureStorageRoute(root); err != nil {
		t.Fatal(err)
	}
	raw, err := os.ReadFile(config.LocalJSONPath(root))
	if err != nil {
		t.Fatal(err)
	}
	var profile struct {
		Driver     string `json:"driver"`
		SQLitePath string `json:"sqlite_path"`
	}
	if err := json.Unmarshal(raw, &profile); err != nil {
		t.Fatalf("活动档不是合法 JSON：%v", err)
	}
	if profile.Driver != "sqlite" || profile.SQLitePath == "" {
		t.Fatalf("默认档应是带 sqlite_path 的 SQLite 档：%+v", profile)
	}
	if !filepath.IsAbs(profile.SQLitePath) {
		t.Fatalf("sqlite_path 必须是绝对路径（服务端明确拒绝相对路径）：%q", profile.SQLitePath)
	}
	if _, err := os.Stat(profile.SQLitePath); !os.IsNotExist(err) {
		t.Fatalf("落档不该创建库文件本身，实际 err=%v", err)
	}
}
