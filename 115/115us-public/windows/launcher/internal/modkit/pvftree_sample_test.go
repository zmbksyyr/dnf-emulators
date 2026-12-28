package modkit

// pvftree_sample_test.go —— pvf 片段树的**样例包生成 + 计划级护栏**。
//
// 它同时干两件事：
//  1. 产出一份可实机验收的样例包（`115/.tmp/pvf-tree-sample/`）——内容**零语义变化**：
//     织入一条谁都不读的新路径 + 覆盖一条真实条目但用**它自己的原字节**。
//     所以装上后游戏行为不该有任何不同；实机若出问题，就是容器代码的问题，不是内容的问题。
//  2. 断言这条清单走出来的计划**逐片段**列出 覆盖 / 织入，且没有阻断行 —— 这是 `pvf.tree`
//     接线的计划级回归护栏（应用落位那一侧由 pvftree_e2e_test.go 覆盖）。
//
// 依赖真环境（客户端 + 内层归档），缺失即跳过。

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

const (
	sampleClientDir = `C:\Game\dof\115us\DFO`
	sampleRootDir   = `C:\Game\dof\115us\115`
	sampleInnerPVF  = `C:\Game\dof\115us\115\server\work\client-build\Script.inner.pvf`
	// 覆盖目标：读它自己的原字节（430 = 86×5，天然 5 字节对齐）
	sampleCoverPath = "equipment/character/archer/avatar/belt/117530000.equ"
)

func TestPVFTreeSamplePackagePlan(t *testing.T) {
	if _, err := os.Stat(sampleInnerPVF); err != nil {
		t.Skip("没有内层归档，跳过样例生成")
	}
	if _, err := os.Stat(filepath.Join(sampleClientDir, "Script.pvf")); err != nil {
		t.Skip("没有客户端外层，跳过样例生成")
	}
	outDir := filepath.Join(sampleRootDir, ".tmp", "pvf-tree-sample")
	if err := os.MkdirAll(outDir, 0o755); err != nil {
		t.Fatal(err)
	}
	coverBytes, ok := pvfReadEntryAt(t, sampleInnerPVF, sampleCoverPath)
	if !ok {
		t.Fatalf("内层里没有 %s", sampleCoverPath)
	}
	if len(coverBytes)%5 != 0 {
		t.Fatalf("覆盖目标字节数 %d 不是 5 的倍数", len(coverBytes))
	}
	woven := make([]byte, 20)
	for i := range woven {
		woven[i] = byte(i)
	}

	manifest := map[string]any{
		"schema": 2, "id": "demo.pvf-tree", "version": "1.0.0",
		"name":        "PVF 片段树样例（覆盖 + 织入）",
		"author":      "DFO 115us",
		"description": "演示 pvf 层的**片段树**：包内 pvf/ 目录就是一棵 PVF 子树的镜像，相对路径 = PVF 路径。" +
			"装载时逐片段按目标 PVF 现况判定：已存在 ⇒ 覆盖，不存在 ⇒ 织入。内容零语义变化。",
		// 只声明 pvf.merge —— tree 不执行任何脚本，不该被迫声明 exec.script。
		"permissions": []string{"pvf.merge"},
		"layers": map[string]any{
			"pvf": map[string]any{"ops": []map[string]any{{
				"kind": "tree",
				"note": "片段树：覆盖 1 条（原字节）+ 织入 1 条",
			}}},
		},
	}
	files := []pkgFile{
		{"pvf/" + sampleCoverPath, coverBytes},
		{"pvf/pvfmod/selfcheck/sample.txt", woven},
		// 说明文档**不能**放进 pvf/ —— 那里每个文件都会被当成一个片段
		//（放 README.txt 进去会真的织入一条 PVF 路径 readme.txt）。放包根。
		{"SAMPLE-NOTES.md", []byte(
			"# PVF 片段树样例\n\n" +
				"包内 `pvf/` 目录**就是**一棵 PVF 子树的镜像：**相对路径 = PVF 里的路径**。\n\n" +
				"装载时逐片段按目标 PVF 的**现况**判定（不靠 mod 自己声明，声明会与现况漂移）：\n\n" +
				"- 路径**已存在** ⇒ **覆盖**（只换这一条，不碰串池）\n" +
				"- 路径**不存在** ⇒ **织入**（新增路径 + 串池 + 文件记录 + chunk 追加）\n\n" +
				"## 本样例\n\n" +
				"- `pvf/equipment/character/archer/avatar/belt/117530000.equ`：覆盖，内容是**它自己的原字节**\n" +
				"- `pvf/pvfmod/selfcheck/sample.txt`：织入一条谁都不读的新路径\n\n" +
				"两者都**零语义变化** ⇒ 装上后游戏行为不该有任何不同。\n\n" +
				"## 作者须知\n\n" +
				"1. `pvf/` 里**每个文件都是一个片段** —— 说明文档放包根。\n" +
				"2. 片段内容是**原始单元字节**：非空、长度是 **5 的倍数**（PVF 单元 = type + u32）、≤1 MB。\n" +
				"3. 装载会**整档备份**客户端 `Script.pvf`（真档约 726 MB）并重写它；卸载按登记的哈希**逐字节还原**。\n" +
				"4. 装的是**外层** `Script.pvf`：外层一变，启动器自动从新外层重生成内层 ⇒ 客户端与服务端同时生效。\n"),
		},
	}
	dst := filepath.Join(outDir, "115us.pvf-tree-sample-1.0.0.zip")
	if err := os.Remove(dst); err != nil && !os.IsNotExist(err) {
		t.Fatal(err)
	}
	if err := copyFile(buildModZip(t, manifest, files), dst); err != nil {
		t.Fatal(err)
	}
	if st, err := os.Stat(dst); err == nil {
		t.Logf("样例包：%s（%d 字节）", dst, st.Size())
	}

	// ---- 计划级判据 ----
	m, err := LoadPackage(dst, false)
	if err != nil {
		t.Fatalf("LoadPackage: %v", err)
	}
	reg, err := LoadRegistry(sampleClientDir)
	if err != nil {
		t.Fatal(err)
	}
	plan, err := BuildLayerPlanWithRoot(m, sampleClientDir, reg, sampleRootDir)
	if err != nil {
		t.Fatalf("BuildLayerPlanWithRoot: %v", err)
	}
	cover, weave := 0, 0
	for _, s := range plan.Steps {
		if s.Status == StepBlocked {
			// 现役客户端上**已经**装着另一个 pvf 片段树 mod（例如龙袍完整包）时，
			// 跨 mod 占用护栏会正当阻断 —— 那是护栏在起作用，不是本用例要验的东西。
			if s.Kind == "pvf.tree" && strings.Contains(s.Reason, "占用") {
				t.Logf("跳过：现役客户端的 Script.pvf 已被别的片段树 mod 占用 —— %s", s.Reason)
				return
			}
			t.Fatalf("计划出现阻断行：%s %s —— %s", s.Kind, s.Target, s.Reason)
		}
		switch s.Kind {
		case "pvf.覆盖":
			cover++
		case "pvf.织入":
			weave++
		case "pvf.tree":
			t.Fatalf("片段树动作本身不该留成一行（应当逐片段展开）：%+v", s)
		}
	}
	if len(plan.Conflicts) > 0 {
		t.Fatalf("计划有冲突：%v", plan.Conflicts)
	}
	if cover != 1 || weave != 1 {
		t.Fatalf("计划应列出 覆盖 1 / 织入 1，实为 %d / %d", cover, weave)
	}
	t.Logf("计划判据通过：覆盖 %d 条 / 织入 %d 条，无阻断 ✅", cover, weave)
	for _, w := range plan.Warnings {
		t.Logf("  警告：%s", w)
	}
}
