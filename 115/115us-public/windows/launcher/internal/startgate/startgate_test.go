package startgate

import (
	"strconv"
	"strings"
	"testing"

	"dfolauncher/internal/logbus"
	"dfolauncher/internal/portguard"
)

// 这几个用例钉住 Fix 1 在**启动路径这一层**的行为：
//
//   - 挡路的是"能证明是本项目自己残留"的占用者（现场里的 wireprobe-listenfix.exe · PID 26048）
//     ⇒ 闸门自己清掉、复测、放行启动，**不**发 game.portBlocked（界面不弹「强制清理并继续」）；
//   - 挡路的是外人 / 没证明是自己人 ⇒ 一个字都不许自动清，照旧发 game.portBlocked + 报错；
//   - 清了但没清掉 ⇒ 照旧报「挡住」，绝不宣称一个没验证过的"已清干净"。
//
// 判据本身（哪些算"能证明是自己残留"、结束哪些 PID、绝不按名杀不认识的进程）在
// internal/portguard 的用例里对着**真实的** kill 注入点验证（见
// TestAutoCleanOwnCleansOwnHolderAndRechecksFree / TestAutoCleanOwnRefusesForeignHolder /
// TestAutoCleanOwnRefusesUnprovenOwner / TestAutoCleanOwnLeavesOwnClientToConfirmation）。
// 这里替换掉闸门的两个注入点，只验证"报什么、清不清、界面收到什么事件"这条接线。
type startPortsStub struct {
	// blocked 是清理前的结论；cleaned 是"自动清理真的动了手"之后复测的结论。
	blocked portguard.Report
	cleaned portguard.Report
	// acted 模拟 portguard.AutoCleanOwn 的返回值：外人占着时它 refuse（acted=false）。
	acted bool
	// cleanCalls 记录自动清理被咨询了几次（应当恰好一次：只做一轮 reconcile）。
	cleanCalls int
	// killed 记录替身"结束"掉的 PID —— 外人占着时它必须一直是空的。
	killed []int
}

// stubStartPorts 把闸门的两个注入点接到替身上。
func stubStartPorts(t *testing.T, stub *startPortsStub) {
	t.Helper()
	oldCheck, oldClean := checkHook, autoCleanHook
	checkHook = func(string) portguard.Report { return stub.blocked }
	autoCleanHook = func(string) (portguard.Report, bool) {
		stub.cleanCalls++
		if !stub.acted {
			// 与 portguard.AutoCleanOwn 的真实语义一致：不认识 / 不完全是自己人的占用者，
			// 它什么都不做、原样把"挡住"的结论交回来。
			return stub.blocked, false
		}
		stub.killed = append(stub.killed, stub.cleaned.Killed...)
		return stub.cleaned, true
	}
	t.Cleanup(func() { checkHook, autoCleanHook = oldCheck, oldClean })
}

// gatewayOwnerReport 造一份"网关端口被某个进程占着"的结论（字段与 portguard 真实产物同构）。
func gatewayOwnerReport(pid int, image string, kind portguard.BlockKind) portguard.Report {
	owner := portguard.Owner{
		Port: portguard.GatewayPort, Listening: true, PID: pid, Image: image,
		Kind: kind, PortLabel: "游戏网关端口",
	}
	rep := portguard.Report{
		Ports:       []portguard.Owner{owner},
		Blocked:     []string{"游戏网关端口（7001）"},
		BlockedInfo: []portguard.Owner{owner},
		Summary: "端口被占用：游戏网关端口（7001）（游戏网关端口（" + image +
			" · PID " + strconv.Itoa(pid) + " · " + kind.Label() + "））（残留 0 个进程）",
	}
	if kind == portguard.KindOwnServer || kind == portguard.KindOwnOrchestrator {
		rep.Killable = []int{pid}
	} else {
		rep.Protected = []portguard.Owner{owner}
	}
	return rep
}

// freeReport 造一份"清完复测：端口空闲"的结论。
func freeReport(killed ...int) portguard.Report {
	return portguard.Report{
		Ports:     []portguard.Owner{{Port: portguard.GatewayPort, Kind: portguard.KindFree, PortLabel: "游戏网关端口"}},
		Killed:    killed,
		Rechecked: true,
		Summary:   "已结束 1 个残留进程；端口空闲、没有残留进程",
	}
}

// TestStartGateAutoCleansOurLeftoverAndProceeds（Fix 1 主用例）：
// 自家残留（wireprobe-listenfix.exe · PID 26048）挡着网关端口时，闸门先清后测、放行启动，
// 并且**不**推 game.portBlocked（界面因此不会弹「强制清理并继续」）。
func TestStartGateAutoCleansOurLeftoverAndProceeds(t *testing.T) {
	stub := &startPortsStub{
		blocked: gatewayOwnerReport(26048, "wireprobe-listenfix.exe", portguard.KindOwnServer),
		cleaned: freeReport(26048),
		acted:   true,
	}
	stubStartPorts(t, stub)

	log := logbus.New(50)
	var events []string
	err := Run(`C:\fake-root`, log, func(ev string, _ any) { events = append(events, ev) })

	if err != nil {
		t.Fatalf("自家残留被清掉之后必须放行启动，实际挡住：%v", err)
	}
	if stub.cleanCalls != 1 {
		t.Fatalf("自动清理只做一轮 reconcile，实际咨询了 %d 次", stub.cleanCalls)
	}
	if len(stub.killed) != 1 || stub.killed[0] != 26048 {
		t.Fatalf("应当结束自家残留 PID 26048，实际 %v", stub.killed)
	}
	for _, ev := range events {
		if ev == "game.portBlocked" {
			t.Fatalf("端口已清理干净，不该再推 game.portBlocked（界面会白弹一次确认框）：%v", events)
		}
	}
	// 业主指定的日志格式：必须点名清掉了哪些 PID。
	assertLogContains(t, log, "启动前清理本项目残留进程 PID [26048]")
}

// TestStartGateBlocksForeignHolderWithoutCleaning（Fix 1 的反面）：
// 外人占着网关端口（探测不到进程名的同理，见 portguard 的用例）时，绝不许自动清 ——
// 仍旧报「启动前校验未通过」并把结构化占用者清单推给界面（弹「强制清理并继续」）。
func TestStartGateBlocksForeignHolderWithoutCleaning(t *testing.T) {
	stub := &startPortsStub{
		blocked: gatewayOwnerReport(4242, "some-other-tool.exe", portguard.KindUnknown),
		acted:   false, // portguard.AutoCleanOwn 对不认识 / 别人的进程 refuse
	}
	stubStartPorts(t, stub)

	log := logbus.New(50)
	var events []string
	err := Run(`C:\fake-root`, log, func(ev string, _ any) { events = append(events, ev) })

	if err == nil {
		t.Fatal("外人占着网关端口时必须挡住启动")
	}
	if !strings.Contains(err.Error(), "启动前校验未通过") || !strings.Contains(err.Error(), "some-other-tool.exe") {
		t.Fatalf("报错文案应与今天一致（点名占用者），实际：%v", err)
	}
	if len(stub.killed) != 0 {
		t.Fatalf("绝不许结束别人的进程，实际 %v", stub.killed)
	}
	if len(events) != 1 || events[0] != "game.portBlocked" {
		t.Fatalf("必须把 game.portBlocked 推给界面（弹「强制清理并继续」），实际 %v", events)
	}
	assertLogContains(t, log, "启动前校验未通过")
	for _, text := range logTexts(log) {
		if strings.Contains(text, "启动前清理本项目残留进程 PID") {
			t.Fatalf("外人占着端口时不该有任何「自动清理」的记录：%v", logTexts(log))
		}
	}
}

// TestStartGateStillBlocksWhenAutoCleanDidNotFree：自动清理确实动了手、但复测端口还占着
// （占用者又绑上了、或结束没生效）时，必须照旧报「挡住」——绝不宣称一个没验证过的"已清干净"。
func TestStartGateStillBlocksWhenAutoCleanDidNotFree(t *testing.T) {
	still := gatewayOwnerReport(26048, "wireprobe-listenfix.exe", portguard.KindOwnServer)
	// 复测结论：确实结束过 26048，但端口仍被占着（占用者又绑上了 / 结束没生效）。
	cleaned := still
	cleaned.Killed = []int{26048}
	cleaned.Rechecked = true
	stub := &startPortsStub{blocked: still, cleaned: cleaned, acted: true}
	stubStartPorts(t, stub)

	log := logbus.New(50)
	var events []string
	err := Run(`C:\fake-root`, log, func(ev string, _ any) { events = append(events, ev) })

	if err == nil {
		t.Fatal("清完复测端口仍被占时必须挡住启动")
	}
	if len(stub.killed) != 1 {
		t.Fatalf("替身应当清过一次（证明这是「清了但没清掉」的现场），实际 %v", stub.killed)
	}
	if len(events) != 1 || events[0] != "game.portBlocked" {
		t.Fatalf("清不掉时仍要把占用者清单推给界面，实际 %v", events)
	}
	assertLogContains(t, log, "启动前清理本项目残留进程 PID [26048]")
	assertLogContains(t, log, "启动前校验未通过")
}

// TestStartGateWarnsLeftoversWithoutBlocking：端口空闲、只是还有自家残留时不在自动档上动手，
// 只把结论报出来就放行（有没有残留不影响"能不能绑上端口"）。
func TestStartGateWarnsLeftoversWithoutBlocking(t *testing.T) {
	rep := portguard.Report{
		Ports:     []portguard.Owner{{Port: portguard.GatewayPort, Kind: portguard.KindFree, PortLabel: "游戏网关端口"}},
		Leftovers: []portguard.Leftover{{PID: 111, Image: "wireprobe.exe", Kind: "server"}},
		Killable:  []int{111},
		Summary:   "端口空闲，但还有 1 个残留进程在跑：wireprobe.exe（PID 111）",
	}
	stub := &startPortsStub{blocked: rep, acted: true}
	stubStartPorts(t, stub)

	log := logbus.New(50)
	if err := Run(`C:\fake-root`, log, nil); err != nil {
		t.Fatalf("端口空闲时不该挡住启动，实际：%v", err)
	}
	if stub.cleanCalls != 0 {
		t.Fatalf("端口空闲时不该走自动清理（不趁机清进程），实际咨询了 %d 次", stub.cleanCalls)
	}
	assertLogContains(t, log, "启动前校验：")
}

// logTexts 取出日志总线的全部文本（断言用）。
func logTexts(log *logbus.Bus) []string {
	out := make([]string, 0, 16)
	for _, entry := range log.Snapshot() {
		out = append(out, entry.Text)
	}
	return out
}

func assertLogContains(t *testing.T, log *logbus.Bus, want string) {
	t.Helper()
	texts := logTexts(log)
	for _, text := range texts {
		if strings.Contains(text, want) {
			return
		}
	}
	t.Fatalf("日志里应包含 %q，实际：%v", want, texts)
}
