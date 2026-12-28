package modkit

// requires_gate_test.go —— 安装前的 **requires 硬门禁**（业主 2026-10-06）。
//
// 口径：依赖没装 / 依赖装了但被 mods/enabled.json 禁用 ⇒ 整次安装拒绝（写盘之前），
// 且必须同时 res.line 写一条（界面日志里要能看到）；依赖齐 ⇒ 放行；**升级**照常放行。
//
// 为什么值得单独钉：安装是"全有或全无"的写盘动作，依赖判在半路才炸的话，
// 玩家看到的是一半落位、一半报错——比直接拒绝难查得多。

import (
	"bytes"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// installDep 先真装一个 client 层 mod（当依赖用），返回它的载荷。
func installDep(t *testing.T, client, id string) []byte {
	t.Helper()
	payload := []byte("dep payload\n")
	zipPath := buildModZip(t, minimalClientManifest(id, id+".txt", payload),
		[]pkgFile{{"client/new.txt", payload}})
	m, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatal(err)
	}
	// 依赖装在它自己的目标上（test.txt 之类由调用方给），这里用独立目标避免与宿主 mod 撞车。
	if _, err := InstallLayers(client, m, &LayerOptions{}); err != nil {
		t.Fatalf("前置：装依赖 %s 失败：%v", id, err)
	}
	return payload
}

// dependentManifest 造一份"依赖 dep.mod"的 client 层清单。
func dependentManifest(id, target string, payload []byte, requires ...string) map[string]any {
	m := minimalClientManifest(id, target, payload)
	if len(requires) > 0 {
		m["requires"] = requires
	}
	return m
}

// ---------------------------------------------------------------------------
// ① 依赖没装 ⇒ 拒绝（错误 + res.line 双写），且**一个字节都没写**
// ---------------------------------------------------------------------------

func TestRequiresGateRefusesMissingDependency(t *testing.T) {
	client := t.TempDir()
	payload := []byte("host payload\n")
	m := dependentManifest("host.mod", "host.txt", payload, "ghost.mod")
	mm := mustLoadPackage(t, buildModZip(t, m, []pkgFile{{"client/new.txt", payload}}), false)

	res, err := InstallLayers(client, mm, &LayerOptions{Root: t.TempDir()})
	if err == nil {
		t.Fatal("缺依赖必须被拒绝")
	}
	if !strings.Contains(err.Error(), "缺少依赖 mod：ghost.mod（请先安装它）") {
		t.Fatalf("错误文案不对：%v", err)
	}
	if !strings.Contains(err.Error(), "计划被阻断") {
		t.Errorf("应带「计划被阻断」前缀（界面据此显示「被阻断」）：%v", err)
	}
	if res == nil {
		t.Fatal("失败时也要把结果带回去（界面日志在 res.Lines 里）")
	}
	if !strings.Contains(joinedLines(res.Lines), "缺少依赖 mod：ghost.mod（请先安装它）") {
		t.Fatalf("res.line 里必须有一条（界面日志要能看到）：\n%s", joinedLines(res.Lines))
	}

	// 写盘之前就拒绝：目标文件不该存在。
	if _, err := os.Stat(filepath.Join(client, "host.txt")); !os.IsNotExist(err) {
		t.Fatal("被门禁拒绝时不许落任何文件")
	}
	if _, err := os.Stat(StateRoot(client)); !os.IsNotExist(err) {
		t.Fatal("被门禁拒绝时不该建 modkit 状态目录")
	}
}

// ---------------------------------------------------------------------------
// ② 依赖装了、但被 enabled.json 禁用 ⇒ 拒绝
// ---------------------------------------------------------------------------

func TestRequiresGateRefusesDisabledDependency(t *testing.T) {
	client := t.TempDir()
	installDep(t, client, "dep.mod")

	root, module := newServerModuleRoot(t)
	// 真用管理器的写入口禁用依赖（禁用名单是**运行期门禁**：装了不等于生效）。
	if err := SetModEnabled(module, "dep.mod", false, "requires-gate-test"); err != nil {
		t.Fatal(err)
	}

	payload := []byte("host payload\n")
	m := dependentManifest("host.mod", "host.txt", payload, "dep.mod")
	mm := mustLoadPackage(t, buildModZip(t, m, []pkgFile{{"client/new.txt", payload}}), false)

	res, err := InstallLayers(client, mm, &LayerOptions{Root: root})
	if err == nil {
		t.Fatal("依赖被禁用时必须被拒绝")
	}
	if !strings.Contains(err.Error(), "依赖 mod dep.mod 当前被禁用：请先在 MOD 列表里启用它") {
		t.Fatalf("错误文案不对：%v", err)
	}
	if res == nil || !strings.Contains(joinedLines(res.Lines), "依赖 mod dep.mod 当前被禁用") {
		t.Fatalf("res.line 里必须有一条：\n%v", res)
	}
	if _, statErr := os.Stat(filepath.Join(client, "host.txt")); !os.IsNotExist(statErr) {
		t.Fatal("被门禁拒绝时不许落任何文件")
	}

	// 反向确认夹具真的生效：启用之后就放行（否则这条用例证明不了"是禁用名单拦下的"）。
	if err := SetModEnabled(module, "dep.mod", true, "requires-gate-test"); err != nil {
		t.Fatal(err)
	}
	if _, err := InstallLayers(client, mm, &LayerOptions{Root: root}); err != nil {
		t.Fatalf("依赖启用之后应当放行：%v", err)
	}
	if _, err := os.Stat(filepath.Join(client, "host.txt")); err != nil {
		t.Fatalf("放行之后应当真的落位：%v", err)
	}
}

// ---------------------------------------------------------------------------
// ③ 依赖齐 ⇒ 通过
// ---------------------------------------------------------------------------

func TestRequiresGatePassesWhenDependencyReady(t *testing.T) {
	client := t.TempDir()
	installDep(t, client, "dep.mod")

	payload := []byte("host payload\n")
	m := dependentManifest("host.mod", "host.txt", payload, "dep.mod")
	res, err := InstallLayers(client, mustLoadPackage(t,
		buildModZip(t, m, []pkgFile{{"client/new.txt", payload}}), false), &LayerOptions{})
	if err != nil {
		t.Fatalf("依赖齐了应当放行：%v", err)
	}
	if err := dependentFileHas(t, client, "host.txt", payload); err != nil {
		t.Fatal(err)
	}
	if strings.Contains(joinedLines(res.Lines), "依赖门禁未通过") {
		t.Fatalf("放行时不该有门禁失败行：\n%s", joinedLines(res.Lines))
	}
}

// ---------------------------------------------------------------------------
// ④ 升级必须放行（同 id 已装、指纹与内容都不同）
// ---------------------------------------------------------------------------

func TestRequiresGateAllowsUpgrade(t *testing.T) {
	client := t.TempDir()
	installDep(t, client, "dep.mod")

	v1 := []byte("version-one\n")
	v2 := []byte("version-two\n")
	target := "up/host.txt"

	one := upgradeManifest("host.mod", "1.0.0", target, v1)
	one["requires"] = []string{"dep.mod"}
	if _, err := InstallLayers(client, mustLoadPackage(t,
		buildModZip(t, one, []pkgFile{{"client/payload.bin", v1}}), false), &LayerOptions{}); err != nil {
		t.Fatalf("v1 安装失败：%v", err)
	}

	two := upgradeManifest("host.mod", "2.0.0", target, v2)
	two["requires"] = []string{"dep.mod"}
	m2 := mustLoadPackage(t, buildModZip(t, two, []pkgFile{{"client/payload.bin", v2}}), false)
	plan := mustPlan(t, m2, client)
	if plan.UpgradeFrom != "1.0.0" {
		t.Fatalf("前提不成立：应当是升级（UpgradeFrom=%q）", plan.UpgradeFrom)
	}
	if _, err := InstallLayers(client, m2, &LayerOptions{}); err != nil {
		t.Fatalf("升级不该被依赖门禁拦住（依赖已装的自己）：%v", err)
	}
	if err := dependentFileHas(t, client, target, v2); err != nil {
		t.Fatal(err)
	}
}

// ---------------------------------------------------------------------------
// ⑤ 依赖链回到自己 ⇒ 忽略（绝不判成"缺依赖"）
// ---------------------------------------------------------------------------

// TestRequiresGateIgnoresSelfReference 直接打 requiresGate：清单校验会先拒掉自依赖，
// 所以从 LoadPackage 那条路造不出这个输入 —— 但升级/手工改过的清单仍可能带一条，
// 门禁必须按 strings.EqualFold 忽略它（包括大小写不同的写法）。
func TestRequiresGateIgnoresSelfReference(t *testing.T) {
	for _, dep := range []string{"self.mod", "SELF.MOD", "Self.Mod"} {
		m := &Manifest2{Schema: Schema2, ID: "self.mod", Version: "1", Name: "自依赖",
			Requires: []string{dep}}
		reg, err := LoadRegistry(t.TempDir())
		if err != nil {
			t.Fatal(err)
		}
		res := &LayerResult{ModID: m.ID}
		if err := requiresGate(m, reg, "", res); err != nil {
			t.Errorf("依赖写的是自己（%q）时不该判成缺依赖：%v", dep, err)
		}
		if len(res.Lines) != 0 {
			t.Errorf("依赖写的是自己（%q）时不该写门禁失败行：%v", dep, res.Lines)
		}
	}
}

// dependentFileHas 断言某个客户端相对路径已落位且内容一致。
func dependentFileHas(t *testing.T, client, rel string, want []byte) error {
	t.Helper()
	got, err := os.ReadFile(filepath.Join(client, filepath.FromSlash(rel)))
	if err != nil {
		t.Fatalf("读 %s 失败：%v", rel, err)
	}
	if !bytes.Equal(got, want) {
		t.Fatalf("%s 内容不对：%q", rel, got)
	}
	return nil
}
