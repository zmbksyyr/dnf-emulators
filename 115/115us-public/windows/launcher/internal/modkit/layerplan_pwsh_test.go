package modkit

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 本文件钉住"脚本型动作缺 pwsh 时**在计划阶段就阻断**"。
//
// 为什么要有这一条：四层路径的脚本步骤（pvf.merge / pvf.verify / npk.index）在**安装期**
// 才调 resolvePwsh，取不到直接失败。而计划侧从前完全不知道 pwsh 存不存在，
// 于是出现"计划报 0 阻断、点下去才报「找不到 pwsh 7」"的落差
//（业主 2026-10-07 现场）。修法是把同一个 resolvePwsh 的结论带进计划。
//
// 判据刻意用**一个不存在的显式 --pwsh 路径**来制造"确定取不到 pwsh"，
// 这样用例与本机到底装没装 PowerShell 7 无关（否则在装了 pwsh 的机器上恒绿）。
const probeMissingPwsh = "/definitely/not/a/pwsh/binary"

func planWithProbePwsh(t *testing.T, manifest map[string]any, files []pkgFile) *LayerPlan {
	t.Helper()
	client := t.TempDir()
	zipPath := buildModZip(t, manifest, files)
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatalf("LoadPackage 失败：%v", err)
	}
	reg, _ := LoadRegistry(client)
	p, err := BuildLayerPlanWithOptions(mm, client, reg, "", probeMissingPwsh)
	if err != nil {
		t.Fatalf("BuildLayerPlanWithOptions 失败：%v", err)
	}
	return p
}

// stepOf 找出计划里第一条指定 Kind 的步骤。
func stepOf(t *testing.T, p *LayerPlan, kind string) LayerStep {
	t.Helper()
	for _, s := range p.Steps {
		if s.Kind == kind {
			return s
		}
	}
	t.Fatalf("计划里没有 %s 步骤：%+v", kind, p.Steps)
	return LayerStep{}
}

// TestPlanBlocksPvfMergeWithoutPwsh 是本次修复的主用例。
func TestPlanBlocksPvfMergeWithoutPwsh(t *testing.T) {
	p := planWithProbePwsh(t, map[string]any{
		"schema": 2, "id": "probe.pvf-merge", "version": "1.0.0", "name": "probe",
		"permissions": []string{"pvf.merge", "exec.script"},
		"layers": map[string]any{
			"pvf": map[string]any{
				"ops": []map[string]any{{
					"kind": "merge", "script": "pvf/merge.ps1", "work": "m",
					"produces": []string{"Script.pvf", "sk.dat"},
				}},
			},
		},
	}, []pkgFile{{"pvf/merge.ps1", []byte("# probe\n")}})

	merge := stepOf(t, p, "pvf.merge")
	if merge.Status != StepBlocked {
		t.Fatalf("缺 pwsh 时 pvf.merge 必须阻断，实际 %v（原因 %q）", merge.Status, merge.Reason)
	}
	if !strings.Contains(merge.Reason, "pwsh") {
		t.Errorf("阻断原因必须点名 pwsh：%q", merge.Reason)
	}
	// 产物步骤也要阻断：它依赖脚本产出，脚本没跑就不会有产物。
	prod := stepOf(t, p, "pvf.produce")
	if prod.Status != StepBlocked {
		t.Errorf("合并被阻断时产物步骤也该阻断，实际 %v", prod.Status)
	}
	if !p.Blocked() {
		t.Fatal("计划必须整体呈阻断态（安装会据此中止）")
	}
}

// TestPlanBlocksNpkIndexWithoutPwsh：npk.index 也是脚本型动作。
func TestPlanBlocksNpkIndexWithoutPwsh(t *testing.T) {
	p := planWithProbePwsh(t, map[string]any{
		"schema": 2, "id": "probe.npk-index", "version": "1.0.0", "name": "probe",
		"permissions": []string{"resource.index", "exec.script"},
		"layers": map[string]any{
			"resource": map[string]any{
				"ops": []map[string]any{{
					"kind": "npk.index", "target": "ImagePacks2/NpkIndex.etc",
					"script": "resource/rebuild.ps1", "work": "idx",
				}},
			},
		},
	}, []pkgFile{{"resource/rebuild.ps1", []byte("# probe\n")}})

	idx := stepOf(t, p, "npk.index")
	if idx.Status != StepBlocked {
		t.Fatalf("缺 pwsh 时 npk.index 必须阻断，实际 %v（原因 %q）", idx.Status, idx.Reason)
	}
	if !p.Blocked() {
		t.Fatal("计划必须整体呈阻断态")
	}
}

// TestPlanDoesNotBlockPvfReplaceWithoutPwsh 是**反向护栏**：
// pvf.replace 不跑脚本（apply2.go 的 PVFKindReplace 分支不调 resolvePwsh），
// 所以缺 pwsh 时它必须照旧可执行 —— 修 pwsh 门禁不能顺手把所有 pvf 动作一起拦掉。
func TestPlanDoesNotBlockPvfReplaceWithoutPwsh(t *testing.T) {
	client := t.TempDir()
	// 现役归档：内容与包内不同，否则会被判"已是目标内容"
	if err := os.WriteFile(filepath.Join(client, "Script.pvf"), []byte("old-pvf"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(client, "sk.dat"), []byte("old-sk"), 0o644); err != nil {
		t.Fatal(err)
	}
	pvfPayload := []byte("new-pvf")
	skPayload := []byte("new-sk")
	manifest := map[string]any{
		"schema": 2, "id": "probe.pvf-replace", "version": "1.0.0", "name": "probe",
		"permissions": []string{"pvf.merge", "exec.script"},
		"layers": map[string]any{
			"pvf": map[string]any{
				"ops": []map[string]any{
					{"kind": "replace", "target": "Script.pvf", "source": "pvf/Script.pvf",
						"size": len(pvfPayload), "sha256": sha256Hex(pvfPayload)},
					{"kind": "replace", "target": "sk.dat", "source": "pvf/sk.dat",
						"size": len(skPayload), "sha256": sha256Hex(skPayload)},
				},
			},
		},
	}
	zipPath := buildModZip(t, manifest, []pkgFile{
		{"pvf/Script.pvf", pvfPayload},
		{"pvf/sk.dat", skPayload},
	})
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatalf("LoadPackage 失败：%v", err)
	}
	reg, _ := LoadRegistry(client)
	p, err := BuildLayerPlanWithOptions(mm, client, reg, "", probeMissingPwsh)
	if err != nil {
		t.Fatalf("BuildLayerPlanWithOptions 失败：%v", err)
	}
	for _, s := range p.Steps {
		if s.Kind == "pvf.replace" && s.Status != StepApply {
			t.Errorf("pvf.replace 不跑脚本，缺 pwsh 也不该阻断：%+v", s)
		}
	}
	if p.Blocked() {
		t.Fatalf("纯 pvf.replace 的计划不该阻断：%+v", p.Steps)
	}
}
