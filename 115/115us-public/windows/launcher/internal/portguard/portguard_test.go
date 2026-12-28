package portguard

import (
	"encoding/json"
	"strings"
	"sync"
	"testing"

	"dfolauncher/internal/ports"
)

// withHooks 替换三个注入点，并在用例结束时还原（每个用例都自己造"端口占用"的现场）。
func withHooks(t *testing.T, probe func(...int) map[int]ports.Status, names map[string][]int,
	killed *[]int, byName *[]string, elevated bool) {
	t.Helper()
	oldProbe, oldFind, oldKill, oldByName, oldElev := probeHook, findByNameHook, killTreeHook, killByNameHook, elevatedHook
	probeHook = probe
	findByNameHook = func(name string) []int {
		if names == nil {
			return nil
		}
		return names[name]
	}
	killTreeHook = func(pid int) error {
		if killed != nil {
			*killed = append(*killed, pid)
		}
		return nil
	}
	killByNameHook = func(list ...string) []string {
		if byName != nil {
			*byName = append(*byName, list...)
		}
		return nil
	}
	elevatedHook = func() bool { return elevated }
	t.Cleanup(func() {
		probeHook, findByNameHook, killTreeHook, killByNameHook, elevatedHook = oldProbe, oldFind, oldKill, oldByName, oldElev
	})
}

// 静态替身：给定端口 → 占用者画像。
func staticProbe(owners map[int]ports.Status) func(...int) map[int]ports.Status {
	return func(list ...int) map[int]ports.Status {
		out := map[int]ports.Status{}
		for _, p := range list {
			if st, ok := owners[p]; ok {
				out[p] = st
			} else {
				out[p] = ports.Status{Host: "127.0.0.1", Port: p}
			}
		}
		return out
	}
}

// ① 端口全空闲、没有残留 → 不挡启动，也不需要强制清理。
func TestCheckIdleIsNotBlocked(t *testing.T) {
	withHooks(t, staticProbe(nil), nil, nil, nil, true)
	rep := Check("")
	if rep.BlockedNow() {
		t.Fatalf("端口空闲时不该判「挡住」：%+v", rep)
	}
	if len(rep.Killable) != 0 {
		t.Fatalf("没有残留时不该有可清理项：%v", rep.Killable)
	}
	if !strings.Contains(rep.Summary, "端口空闲") {
		t.Errorf("结论文案应说明端口空闲，实际 %q", rep.Summary)
	}
}

// ② 网关端口被**未知名**进程占着 → 挡住启动，但**不在**强制清理名单里（只报不杀）。
func TestCheckUnknownOwnerIsProtected(t *testing.T) {
	withHooks(t, staticProbe(map[int]ports.Status{
		GatewayPort: {Host: "127.0.0.1", Port: GatewayPort, Listening: true, PID: 4242, Process: "some-other-tool.exe"},
	}), nil, nil, nil, true)

	rep := Check("")
	if !rep.BlockedNow() {
		t.Fatal("网关端口被占应判「挡住启动」")
	}
	if len(rep.Protected) != 1 || rep.Protected[0].PID != 4242 {
		t.Fatalf("未知占用者应进 Protected：%+v", rep.Protected)
	}
	if len(rep.Killable) != 0 {
		t.Fatalf("未知进程绝不能被列入强制清理：%v", rep.Killable)
	}
	if !strings.Contains(rep.Summary, "some-other-tool.exe") {
		t.Errorf("结论里应点名占用者，实际 %q", rep.Summary)
	}
	if hint := CleanupHint("", rep); !strings.Contains(hint, "不会被自动结束") {
		t.Errorf("清理指引应说清「不会动别人的进程」，实际 %q", hint)
	}
}

// ③ 网关端口被**我们自己的** wireprobe 占着 → 挡住启动，且在强制清理名单里。
func TestCheckOwnServerIsKillable(t *testing.T) {
	withHooks(t, staticProbe(map[int]ports.Status{
		GatewayPort: {Host: "127.0.0.1", Port: GatewayPort, Listening: true, PID: 777, Process: "wireprobe-pvf.exe"},
	}), nil, nil, nil, true)

	rep := Check("")
	if !rep.BlockedNow() {
		t.Fatal("网关端口被占应判「挡住启动」")
	}
	if len(rep.BlockedInfo) != 1 || rep.BlockedInfo[0].Kind != KindOwnServer {
		t.Fatalf("自己人的网关占用应判成 own-server：%+v", rep.BlockedInfo)
	}
	if len(rep.Killable) != 1 || rep.Killable[0] != 777 {
		t.Fatalf("自己的进程应进强制清理名单：%v", rep.Killable)
	}
	if len(rep.Protected) != 0 {
		t.Fatalf("自己人不该进 Protected：%+v", rep.Protected)
	}
}

// ④ 残留进程（没占端口）也要被发现并列入清理 —— 它照样会挡住下一次启动。
func TestCheckLeftoverProcessesAreReported(t *testing.T) {
	killed := []int{}
	withHooks(t, staticProbe(nil), map[string][]int{
		"wireprobe-pvf.exe": {100},
		"probe.exe":         {200, 100}, // 100 重复：必须去重
	}, &killed, nil, true)

	rep := Check("")
	if rep.BlockedNow() {
		t.Fatal("端口空闲时不该判挡住")
	}
	if len(rep.Leftovers) != 2 {
		t.Fatalf("应发现 2 个残留进程（去重后）：%+v", rep.Leftovers)
	}
	if len(rep.Killable) != 2 || rep.Killable[0] != 100 || rep.Killable[1] != 200 {
		t.Fatalf("清理名单应去重且升序：%v", rep.Killable)
	}
	if !strings.Contains(rep.Summary, "残留进程") {
		t.Errorf("结论应提示残留进程，实际 %q", rep.Summary)
	}
}

// ⑤ Kill：只结束自己人（含残留），未知占用者不动；结束完给出复测结论。
func TestKillTouchesOnlyOurs(t *testing.T) {
	killed := []int{}
	byName := []string{}
	owners := map[int]ports.Status{
		GatewayPort: {Host: "127.0.0.1", Port: GatewayPort, Listening: true, PID: 777, Process: "wireprobe-pvf.exe"},
	}
	withHooks(t, staticProbe(owners), map[string][]int{"probe.exe": {999}}, &killed, &byName, true)

	rep := Kill("")
	// 网关端口被自己的进程占着 → 可清理；残留进程（999）同样可清理。
	if len(killed) != 2 || killed[0] != 777 || killed[1] != 999 {
		t.Fatalf("应结束网关占用者 777 与残留 999：%v", killed)
	}
	if !rep.Rechecked {
		t.Error("Kill 的结论必须标记为「已复测」")
	}
	if len(rep.Killed) != 2 {
		t.Errorf("结论应记录清掉了哪些 pid：%+v", rep.Killed)
	}
	if len(byName) == 0 {
		t.Error("按镜像名兜底也应被执行")
	}
	if !strings.Contains(rep.Summary, "已结束") {
		t.Errorf("结论应说明结束了几个进程，实际 %q", rep.Summary)
	}
}

// ⑦ 真实链路的冒烟（不替换任何注入点）：端口探测、进程快照、配置读取都不许 panic，
// 且结论必须能被 JSON 序列化（它要经 app.Emit 送到界面）。
//
// 不断言"某个端口一定空闲/被占"—— 那取决于跑测试的机器；只断言结构与可序列化。
func TestCheckRealChainIsJSONSafe(t *testing.T) {
	root := t.TempDir() // 没有任何配置：同样不许 panic
	rep := Check(root)

	if len(rep.Ports) != 1 {
		t.Fatalf("只该看游戏网关端口（存储端口随 PG 支持一起下线），实际 %+v", rep.Ports)
	}
	if rep.Ports[0].Port != GatewayPort {
		t.Fatalf("唯一要探的端口应是网关端口：%+v", rep.Ports)
	}
	if rep.Summary == "" {
		t.Error("结论不该为空")
	}
	if _, err := json.Marshal(rep); err != nil {
		t.Fatalf("结论必须可 JSON 序列化（要经 app.Emit 送到界面）：%v", err)
	}
}

// ⑥ 非管理员时：指引里要点出"结束别的进程可能被拒绝"。
//
// 历史：这条用例过去叫 TestCheckSQLitePostgresPortIsNotBlocking，测的是"存储端口被占不挡启动"。
// 业主 2026-10-05 决策「彻底移除 pgsql 支持」之后存储端口不再进入探测范围，那个区分没有了。
func TestCleanupHintMentionsElevation(t *testing.T) {
	withHooks(t, staticProbe(map[int]ports.Status{
		GatewayPort: {Host: "127.0.0.1", Port: GatewayPort, Listening: true, PID: 555, Process: "some-other-tool.exe"},
	}), nil, nil, nil, false)

	rep := Check("")
	if !rep.BlockedNow() {
		t.Fatalf("网关端口被占应判「挡住启动」：%v", rep.Blocked)
	}
	if rep.Elevated {
		t.Error("替身说好了不是管理员，Elevated 应为 false")
	}
	if len(rep.Protected) != 1 || rep.Protected[0].Port != GatewayPort {
		t.Fatalf("网关端口的未知占用者应进 Protected（只报不杀）：%+v", rep.Protected)
	}
	if hint := CleanupHint("", rep); !strings.Contains(hint, "Access denied") {
		t.Errorf("非管理员的指引应点出可能被拒绝，实际 %q", hint)
	}
}

// cleanupScene 是"清完会真的变干净"的端口现场：探测替身与结束替身共用一份可变状态，
// 用它才能验证 AutoCleanOwn 的**复测**（占用者被结束后，下一次探测必须看到端口空闲）。
type cleanupScene struct {
	mu        sync.Mutex
	owner     *ports.Status     // 网关端口当前的占用者（nil = 空闲）
	leftovers map[string][]int  // 镜像名 → PID（按名找进程的替身）
	killed    []int             // 被 killTreeHook 结束的 PID（按调用顺序）
	byName    []string          // 被 killByNameHook 点到的镜像名
}

func (sc *cleanupScene) probe(list ...int) map[int]ports.Status {
	sc.mu.Lock()
	defer sc.mu.Unlock()
	out := map[int]ports.Status{}
	for _, p := range list {
		if sc.owner != nil && sc.owner.Port == p {
			out[p] = *sc.owner
			continue
		}
		out[p] = ports.Status{Host: "127.0.0.1", Port: p}
	}
	return out
}

func (sc *cleanupScene) find(name string) []int {
	sc.mu.Lock()
	defer sc.mu.Unlock()
	return append([]int(nil), sc.leftovers[name]...)
}

func (sc *cleanupScene) kill(pid int) error {
	sc.mu.Lock()
	defer sc.mu.Unlock()
	sc.killed = append(sc.killed, pid)
	if sc.owner != nil && sc.owner.PID == pid {
		sc.owner = nil // 端口占用者被结束了：下一次探测就该看到空闲
	}
	for name, pids := range sc.leftovers {
		kept := pids[:0]
		for _, p := range pids {
			if p != pid {
				kept = append(kept, p)
			}
		}
		sc.leftovers[name] = kept
	}
	return nil
}

func (sc *cleanupScene) killByName(names ...string) []string {
	sc.mu.Lock()
	defer sc.mu.Unlock()
	sc.byName = append(sc.byName, names...)
	return nil
}

// withScene 把三个注入点接到这个可变现场上（elevated 固定为 true：本用例不测权限）。
func withScene(t *testing.T, sc *cleanupScene) {
	t.Helper()
	oldProbe, oldFind, oldKill, oldByName, oldElev := probeHook, findByNameHook, killTreeHook, killByNameHook, elevatedHook
	probeHook, findByNameHook, killTreeHook, killByNameHook = sc.probe, sc.find, sc.kill, sc.killByName
	elevatedHook = func() bool { return true }
	t.Cleanup(func() {
		probeHook, findByNameHook, killTreeHook, killByNameHook, elevatedHook = oldProbe, oldFind, oldKill, oldByName, oldElev
	})
}

// ⑧ AutoCleanOwn（Fix 1）：挡路的是**我们自己的服务端残留**（现场里的
// wireprobe-listenfix.exe · PID 26048）时，启动路径上不经确认直接清掉它，并**复测**到端口空闲。
//
// 这正是 2026-10-05 现场那条故障：点「开始游戏」被上一轮停止留下的自家残留挡住。
func TestAutoCleanOwnCleansOwnHolderAndRechecksFree(t *testing.T) {
	sc := &cleanupScene{
		owner: &ports.Status{Host: "127.0.0.1", Port: GatewayPort, Listening: true,
			PID: 26048, Process: "wireprobe-listenfix.exe"},
		leftovers: map[string][]int{"probe.exe": {999}}, // 顺带还有一个没占端口的自家残留
	}
	withScene(t, sc)

	after, acted := AutoCleanOwn("")
	if !acted {
		t.Fatalf("挡路的是我们自己的服务端残留，应当动手：%s", after.Summary)
	}
	// 255 = 端口占用者 26048 + 没占端口但同样挡启动的残留 999，一次 reconcile 全清。
	if len(sc.killed) != 2 || sc.killed[0] != 999 || sc.killed[1] != 26048 {
		t.Fatalf("应当只结束自家残留 26048 / 999，实际 %v", sc.killed)
	}
	if after.BlockedNow() {
		t.Fatalf("清完必须复测到端口空闲，实际 %s", after.Summary)
	}
	if !after.Rechecked {
		t.Error("结论必须标记为「已复测」")
	}
	if len(after.Killed) != 2 {
		t.Errorf("结论应记下清掉了哪些 PID：%+v", after.Killed)
	}
	// 按镜像名兜底点到的名字必须全是我们自己的（绝不按别的名字杀）：
	// 这一句把"绝不按名杀不认识的进程"钉在测试里。
	for _, n := range sc.byName {
		if !isServerName(strings.ToLower(n)) && !isOrchestratorName(strings.ToLower(n)) {
			t.Errorf("按名兜底点到了不属于本项目的名字：%q", n)
		}
	}
}

// ⑨ AutoCleanOwn：外人占着网关端口时一个字都不许动 —— 结论仍是「挡住」，
// 结束进程的钩子一次都不能被调用（外人的进程只能靠界面上的「强制清理并继续」由玩家确认）。
func TestAutoCleanOwnRefusesForeignHolder(t *testing.T) {
	sc := &cleanupScene{owner: &ports.Status{Host: "127.0.0.1", Port: GatewayPort,
		Listening: true, PID: 4242, Process: "some-other-tool.exe"}}
	withScene(t, sc)

	after, acted := AutoCleanOwn("")
	if acted {
		t.Fatal("外人占着端口时绝不许自动清理")
	}
	if len(sc.killed) != 0 {
		t.Fatalf("绝不许结束别人的进程，实际 %v", sc.killed)
	}
	if len(sc.byName) != 0 {
		t.Fatalf("连按镜像名兜底都不该执行（那也会动到进程）：%v", sc.byName)
	}
	if !after.BlockedNow() {
		t.Fatalf("结论必须仍是「挡住启动」：%s", after.Summary)
	}
}

// ⑩ 探测不到进程名的占用者同样算"没证明是自己人"：不许自动清，仍按挡住处理。
func TestAutoCleanOwnRefusesUnprovenOwner(t *testing.T) {
	sc := &cleanupScene{owner: &ports.Status{Host: "127.0.0.1", Port: GatewayPort,
		Listening: true, PID: 777}} // Process 为空：权限不足 / 刚退出
	withScene(t, sc)

	after, acted := AutoCleanOwn("")
	if acted || len(sc.killed) != 0 {
		t.Fatalf("探测不到进程名的占用者不许自动清（acted=%v killed=%v）", acted, sc.killed)
	}
	if !after.BlockedNow() {
		t.Fatalf("结论必须仍是「挡住启动」：%s", after.Summary)
	}
}

// ⑪ 自己人开着的**游戏客户端**（KindOwnClient）不走自动档：它可能是玩家正玩着的游戏，
// 自动结束等于玩家没点任何按钮游戏就没了。它仍留在「强制清理」名单里（确认后照旧能清）。
func TestAutoCleanOwnLeavesOwnClientToConfirmation(t *testing.T) {
	sc := &cleanupScene{owner: &ports.Status{Host: "127.0.0.1", Port: GatewayPort,
		Listening: true, PID: 8080, Process: "DFO.exe"}}
	withScene(t, sc)

	rep := Check("")
	if len(rep.BlockedInfo) != 1 || rep.BlockedInfo[0].Kind != KindOwnClient {
		t.Fatalf("客户端占用应判成 own-client：%+v", rep.BlockedInfo)
	}
	if !rep.BlockedInfo[0].ForceKillable() {
		t.Fatal("客户端仍是「自己人」，确认后的强制清理口径不该变")
	}
	after, acted := AutoCleanOwn("")
	if acted || len(sc.killed) != 0 {
		t.Fatalf("客户端不该被自动结束（acted=%v killed=%v）", acted, sc.killed)
	}
	if !after.BlockedNow() {
		t.Fatalf("仍应报「挡住」，交给界面确认：%s", after.Summary)
	}
}

// ⑫ 端口本来就空闲、只是还有自家残留时不在这条自动路径上动手：
// 有没有残留不影响"能不能启动"，这一档不该趁机清进程。
func TestAutoCleanOwnDoesNothingWhenPortFree(t *testing.T) {
	sc := &cleanupScene{leftovers: map[string][]int{"wireprobe.exe": {111}}}
	withScene(t, sc)

	rep, acted := AutoCleanOwn("")
	if acted || len(sc.killed) != 0 {
		t.Fatalf("端口空闲时不该自动清残留（acted=%v killed=%v）", acted, sc.killed)
	}
	if rep.BlockedNow() {
		t.Fatal("端口空闲不该判「挡住」")
	}
	if len(rep.Leftovers) != 1 {
		t.Fatalf("残留仍要如实报出来：%+v", rep.Leftovers)
	}
}

