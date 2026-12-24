// manifest_test.go —— 资源清单（zip 路线自校验的依据）的生成/解析/比对/修复路径。
//
// 业主 2026-10-05 验收口径：发布包解出来要能自校验 —— 报"完整 / 缺失 X / 被改坏 Y / 过期 Z"，
// 能修的按源链修。这里覆盖四件事：
//
//	① 生成清单：受管范围内的文件进清单，非受管（存档 / 设置 / 客户端）绝不进；
//	② 解析清单：schema / 版本 / 条目数；坏文件与不认识 schema 都要明确报错；
//	③ 比对：一致 → 完整；缺文件 → Missing；改一个字节 → Corrupt；清单没登记的历史残留 → Extra；
//	④ 修复路径：改坏的文件经 Repair（与"启动时校验"同一套）被换成清单版本 + 旧件进备份。
package resources

import (
	"context"
	"encoding/json"
	"os"
	"path/filepath"
	"testing"
	"time"

	"dfolauncher/internal/logbus"
)

// seedManagedPack 在 root 下摆一份"像发布包解出来的"最小受管集合。
func seedManagedPack(t *testing.T, root string) {
	t.Helper()
	writeLocal(t, root, "server/work/dfo-lan/configs/pvf-default.json", `{"binary":"bin/wireprobe-pvf.exe"}`)
	writeLocal(t, root, "server/work/dfo-lan/configs/channel.local35.json", `{"channels":[1]}`)
	writeLocal(t, root, "server/work/dfo-lan/cmd/wireprobe/testdata/town-entry-probe.json", `{"town":1}`)
	writeLocal(t, root, "server/work/dfo-lan/runtime/name_ok.bin", "NAME-OK")
	writeLocal(t, root, "server/work/dfo-lan/bin/wireprobe-pvf.exe", "MZ-server")
	writeLocal(t, root, "server/work/dfo_probe_tools/probe.exe", "MZ-probe")
	// 非受管：存档 / 设置 / 客户端 / 玩家自建文件
	writeLocal(t, root, "server/work/dfo-lan/runtime/storage/local.json", `{"driver":"sqlite"}`)
	writeLocal(t, root, "server/work/dfo-lan/runtime/roles_x/gateway.err", "log")
	writeLocal(t, root, "launcher.settings.json", `{}`)
	writeLocal(t, root, "client/DFO.exe", "MZ-client")
	writeLocal(t, root, "我的说明.txt", "player")
}

// ① 生成清单：受管范围内的进清单、非受管绝不进。
func TestBuildManifestCoversOnlyManagedFiles(t *testing.T) {
	root := t.TempDir()
	seedManagedPack(t, root)

	m, err := BuildManifest(root, "1.6.6")
	if err != nil {
		t.Fatalf("生成清单失败：%v", err)
	}
	if m.Schema != ManifestSchema || m.Version != "1.6.6" {
		t.Fatalf("清单头不对：%+v", m)
	}
	want := map[string]bool{
		"server/work/dfo-lan/configs/pvf-default.json":                        true,
		"server/work/dfo-lan/configs/channel.local35.json":                    true,
		"server/work/dfo-lan/cmd/wireprobe/testdata/town-entry-probe.json":    true,
		"server/work/dfo-lan/runtime/name_ok.bin":                             true,
		"server/work/dfo-lan/bin/wireprobe-pvf.exe":                           true,
		"server/work/dfo_probe_tools/probe.exe":                               true,
	}
	if len(m.Entries) != len(want) {
		t.Fatalf("受管文件数应为 %d，实际 %d：%+v", len(want), len(m.Entries), m.Entries)
	}
	for _, e := range m.Entries {
		if !want[e.Path] {
			t.Errorf("非受管文件进了清单：%s", e.Path)
		}
		if e.Size <= 0 || len(e.SHA256) != 64 {
			t.Errorf("条目字段不完整：%+v", e)
		}
	}
	// 存档 / 设置 / 客户端 / 玩家文件必须在清单之外。
	for _, bad := range []string{
		"server/work/dfo-lan/runtime/storage/local.json",
		"server/work/dfo-lan/runtime/roles_x/gateway.err",
		"launcher.settings.json",
		"client/DFO.exe",
		"我的说明.txt",
	} {
		for _, e := range m.Entries {
			if e.Path == bad {
				t.Errorf("非受管文件进了清单：%s", bad)
			}
		}
	}
}

// ② 解析清单：写出去能读回来；schema 不认识 / JSON 坏掉都要明确报错。
func TestManifestRoundTripAndRejectsBadSchema(t *testing.T) {
	root := t.TempDir()
	seedManagedPack(t, root)
	m, err := BuildManifest(root, "1.6.6")
	if err != nil {
		t.Fatal(err)
	}
	if err := WriteManifest(root, m); err != nil {
		t.Fatalf("写清单失败：%v", err)
	}
	back, ok, err := LoadManifest(root)
	if err != nil || !ok {
		t.Fatalf("读清单失败：ok=%v err=%v", ok, err)
	}
	if back.Version != m.Version || len(back.Entries) != len(m.Entries) {
		t.Fatalf("往返不一致：%+v vs %+v", back, m)
	}

	// schema 不认识 → 明确报错（不是静默当成空清单）。
	bad := Manifest{Schema: 99, Version: "1.6.6"}
	raw, _ := json.Marshal(bad)
	if err := os.WriteFile(filepath.Join(root, ManifestName), raw, 0o644); err != nil {
		t.Fatal(err)
	}
	if _, _, err := LoadManifest(root); err == nil {
		t.Error("不认识的 schema 必须报错")
	}

	// JSON 坏掉 → 明确报错。
	if err := os.WriteFile(filepath.Join(root, ManifestName), []byte("{not json"), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, _, err := LoadManifest(root); err == nil {
		t.Error("坏 JSON 必须报错")
	}

	// 没有清单 → ok=false 且不报错（非 zip 路线的包）。
	if err := os.Remove(filepath.Join(root, ManifestName)); err != nil {
		t.Fatal(err)
	}
	if _, ok, err := LoadManifest(root); ok || err != nil {
		t.Errorf("没有清单时应 (false, nil)，实际 ok=%v err=%v", ok, err)
	}
}

// ③ 比对：完整 / 缺失 / 被改坏 / 历史残留四种结论都要出得来。
func TestAuditReportsMissingCorruptAndExtra(t *testing.T) {
	root := t.TempDir()
	seedManagedPack(t, root)
	m, err := BuildManifest(root, "1.6.6")
	if err != nil {
		t.Fatal(err)
	}

	rep := Audit(root, m)
	if !rep.OK() || rep.Total != len(m.Entries) || len(rep.Intact) != len(m.Entries) {
		t.Fatalf("刚解出来的包应判完整：%+v", rep)
	}
	if !rep.OK() {
		t.Fatal("OK() 应为真")
	}

	// 改坏一个字节 → Corrupt。
	target := filepath.Join(root, filepath.FromSlash("server/work/dfo-lan/configs/pvf-default.json"))
	if err := os.WriteFile(target, []byte(`{"binary":"bin/wireprobe-pvf.exe"} `), 0o644); err != nil {
		t.Fatal(err)
	}
	// 删掉一个 → Missing。
	if err := os.Remove(filepath.Join(root, filepath.FromSlash("server/work/dfo-lan/runtime/name_ok.bin"))); err != nil {
		t.Fatal(err)
	}
	// 加一个受管范围内、清单没登记的文件 → Extra。
	writeLocal(t, root, "server/work/dfo-lan/configs/历史残留.json", "{}")

	rep = Audit(root, m)
	if rep.OK() {
		t.Fatal("有缺失/被改坏时 OK() 必须为假")
	}
	if len(rep.Corrupt) != 1 || rep.Corrupt[0] != "server/work/dfo-lan/configs/pvf-default.json" {
		t.Errorf("被改坏的条目不对：%v", rep.Corrupt)
	}
	if len(rep.Missing) != 1 || rep.Missing[0] != "server/work/dfo-lan/runtime/name_ok.bin" {
		t.Errorf("缺失的条目不对：%v", rep.Missing)
	}
	if len(rep.Extra) != 1 || rep.Extra[0] != "server/work/dfo-lan/configs/历史残留.json" {
		t.Errorf("历史残留的条目不对：%v", rep.Extra)
	}
	if verdict := rep.Verdict(); verdict == "" || len(verdict) < 4 {
		t.Errorf("结论文案不该为空：%q", verdict)
	}
}

// ④ 修复路径：改坏的受管文件被换成"发布版本"（与启动时校验同一套 SyncForced）+ 旧件进备份。
func TestAuditAndRepairFixesCorruptFile(t *testing.T) {
	root := t.TempDir()
	seedManagedPack(t, root)
	m, err := BuildManifest(root, "1.6.6")
	if err != nil {
		t.Fatal(err)
	}
	if err := WriteManifest(root, m); err != nil {
		t.Fatal(err)
	}

	// 改坏两个受管文件。
	corrupt1 := filepath.Join(root, filepath.FromSlash("server/work/dfo-lan/configs/pvf-default.json"))
	corrupt2 := filepath.Join(root, filepath.FromSlash("server/work/dfo-lan/bin/wireprobe-pvf.exe"))
	if err := os.WriteFile(corrupt1, []byte("被改坏了"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(corrupt2, []byte("旧版程序"), 0o644); err != nil {
		t.Fatal(err)
	}

	// 替身源：把"发布版本"的字节喂回来（走的是与线上相同的比对/备份/替换代码）。
	src := newFakeSource()
	var authoritative = map[string]string{
		"server/work/dfo-lan/configs/pvf-default.json": `{"binary":"bin/wireprobe-pvf.exe"}`,
		"server/work/dfo-lan/bin/wireprobe-pvf.exe":    "MZ-server",
	}
	src.files = authoritative
	withFakeSource(t, src, true)

	before := Audit(root, m)
	if before.OK() {
		t.Fatal("前提没凑齐：应当先判为不完整")
	}

	log := logbus.New(200)
	rep, err := AuditAndRepair(context.Background(), root, log)
	if err != nil {
		t.Fatalf("自检+修复失败：%v", err)
	}
	if !rep.OK() {
		t.Fatalf("修复后应当判完整，实际：%+v", rep)
	}
	if len(rep.Repaired) < 2 {
		t.Errorf("应报出被修复的条目（至少 2），实际 %v", rep.Repaired)
	}
	if rep.BackupDir == "" {
		t.Error("替换必须留下备份目录")
	}
	for _, rel := range []string{
		"server/work/dfo-lan/configs/pvf-default.json",
		"server/work/dfo-lan/bin/wireprobe-pvf.exe",
	} {
		got, readErr := os.ReadFile(filepath.Join(root, filepath.FromSlash(rel)))
		if readErr != nil {
			t.Fatal(readErr)
		}
		if string(got) != authoritative[rel] {
			t.Errorf("%s 没被换成发布版本：%q", rel, got)
		}
		backup := filepath.Join(rep.BackupDir, filepath.FromSlash(rel))
		if _, statErr := os.Stat(backup); statErr != nil {
			t.Errorf("旧文件应进备份：%s（%v）", backup, statErr)
		}
	}
}

var _ = time.Now
