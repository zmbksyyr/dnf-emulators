package modkit

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// TestMain —— 让整个包的用例**不受"这台机器此刻有没有人开着游戏"影响**。
//
// 2026-10-06 实测：业主把 DFO.exe 点开的那段时间里，internal/modkit 有 10 条用例
// 同时变红（全是"请先退出游戏"），而那是环境状态、不是代码对错；反之游戏关着时
// 那条安全门就又没人验。两条都不要：
//   - 默认把进程探测换成"没有 DFO.exe"，用例只测逻辑；
//   - 门禁本身由 TestClientRunningGateBlocksInstallAndUninstall 显式验证
//     （它临时换回一个"有进程"的探测，断言写入被拒、dry-run 放行）。
//
// 生产路径不变：clientProcessProbe 的默认值就是平台的 clientProcesses()。
func TestMain(m *testing.M) {
	clientProcessProbe = func() []int { return nil }
	os.Exit(m.Run())
}

// TestClientRunningGateBlocksInstallAndUninstall 钉住"游戏运行时拒绝写盘"这条硬门。
//
// 这是产品对外承诺的安全边界（modkit-web 页面也照搬同一条），所以它必须有**确定的**
// 用例：不能只靠"跑测试的机器上正好开着游戏"来间接覆盖。
func TestClientRunningGateBlocksInstallAndUninstall(t *testing.T) {
	client := t.TempDir()
	payload := []byte("gate payload\n")
	zipPath := buildModZip(t, minimalClientManifest("gate.mod", "gate/new.txt", payload),
		[]pkgFile{{"client/new.txt", payload}})
	m, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}

	// 装一个真实现场，供卸载侧的门复用。
	if _, err := InstallLayers(client, m, &LayerOptions{}); err != nil {
		t.Fatalf("前置安装失败：%v", err)
	}

	// —— 现在假装 DFO.exe 正在运行 ——
	clientProcessProbe = func() []int { return []int{4242} }
	defer func() { clientProcessProbe = func() []int { return nil } }()

	// dry-run 必须仍然放行（它不写盘，是"游戏运行时也能看计划"的合法路径）。
	m2, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := InstallLayers(client, m2, &LayerOptions{DryRun: true}); err != nil {
		t.Fatalf("dry-run 不该被「运行中」拦住：%v", err)
	}

	// 真装：必须被拒，且原样给出"请先退出游戏"。
	m3, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	_, err = InstallLayers(client, m3, &LayerOptions{})
	if err == nil || !strings.Contains(err.Error(), "请先退出游戏") {
		t.Fatalf("游戏运行时应拒绝安装，实际：%v", err)
	}

	// 真卸：同样被拒。
	_, err = UninstallLayers(client, "gate.mod", &UninstallOptions{})
	if err == nil || !strings.Contains(err.Error(), "请先退出游戏") {
		t.Fatalf("游戏运行时应拒绝卸载，实际：%v", err)
	}

	// 卸载的 dry-run 也要放行。
	if _, err := UninstallLayers(client, "gate.mod", &UninstallOptions{DryRun: true}); err != nil {
		t.Fatalf("卸载 dry-run 不该被拦住：%v", err)
	}

	// 现场没有被上面那次"被拒的安装"动过。
	got, err := os.ReadFile(filepath.Join(client, "gate", "new.txt"))
	if err != nil || string(got) != string(payload) {
		t.Fatalf("被拒的安装不应改动现场：%q err=%v", got, err)
	}
}
