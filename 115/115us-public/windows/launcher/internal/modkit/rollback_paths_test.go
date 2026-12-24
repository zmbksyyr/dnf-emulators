package modkit

import (
	"os"
	"path/filepath"
	"testing"
)

// 本文件钉住两条**已经是对的**路径，防止以后被重构弄坏。
// （2026-10-07 的"层内部分失败不回滚"是同一族里唯一真坏的一处，见 entries_rollback_test.go。）

// TestExePatchInvalidPatchLeavesBinaryUntouched 钉住 exe.patch 的"**先全量校验、再落盘**"。
//
// 为什么值得钉：一个 op 里可以有多处补丁。若哪天改成"边校验边写"，那么
// "补丁 #1 打了、补丁 #2 现场字节不符"就会留下一颗**半打补丁的 DFO.exe**——
// 客户端二进制被改坏，比任何资源错误都严重。实测（2026-10-07）现状是安全的：
// 补丁 #1 的改动**没有**留在盘上。
func TestExePatchInvalidPatchLeavesBinaryUntouched(t *testing.T) {
	client := t.TempDir()
	body := make([]byte, 512)
	for i := range body {
		body[i] = byte(i % 251)
	}
	exe := filepath.Join(client, "DFO.exe")
	if err := os.WriteFile(exe, body, 0o644); err != nil {
		t.Fatal(err)
	}
	origSHA := sha256Hex(body)

	hexAt := func(off int, n int) string {
		const digits = "0123456789abcdef"
		out := make([]byte, 0, n*2)
		for i := 0; i < n; i++ {
			b := body[off+i]
			out = append(out, digits[b>>4], digits[b&0x0F])
		}
		return string(out)
	}
	manifest := map[string]any{
		"schema": 2, "id": "probe.exepatch-partial", "version": "1.0.0", "name": "probe",
		"permissions": []string{"client.exe.patch"},
		"layers": map[string]any{
			"client": map[string]any{
				"ops": []map[string]any{{
					"kind": "exe.patch", "target": "DFO.exe", "sourceSHA256": origSHA,
					"patches": []map[string]any{
						{"offset": 100, "before": hexAt(100, 4), "after": "90909090"}, // 合法
						{"offset": 200, "before": "ffffffff", "after": "00000000"},   // 现场字节不符
					},
				}},
			},
		},
	}
	// client 层要求包内有 client/ 目录（哪怕没有 source 文件）
	zipPath := buildModZip(t, manifest, []pkgFile{{"client/PATCH-NOTES.md", []byte("probe\n")}})
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatalf("LoadPackage 失败：%v", err)
	}
	if _, err := InstallLayers(client, mm, &LayerOptions{}); err == nil {
		t.Fatal("补丁 #2 的现场字节不符时必须让安装失败")
	}
	got, err := os.ReadFile(exe)
	if err != nil {
		t.Fatal(err)
	}
	if sha256Hex(got) != origSHA {
		t.Fatalf("补丁失败后 EXE 必须逐字节未动：sha %s ≠ 原始 %s", sha256Hex(got), origSHA)
	}
	if string(got[100:104]) == string([]byte{0x90, 0x90, 0x90, 0x90}) {
		t.Fatal("补丁 #1 的改动留在了盘上（半打补丁的 EXE）")
	}
}

// TestCrossLayerFailureRollsBackEarlierLayer 钉住**跨层**回滚：
// 层序是 server → pvf → client → resource，前面整层成功、后面整层失败时，
// 前面那一层的落位必须被还原，注册表也不能留下记录。
func TestCrossLayerFailureRollsBackEarlierLayer(t *testing.T) {
	client := t.TempDir()
	const archive = "ImagePacks2/test-entries.NPK"
	full, _ := entriesTestArchive(t, client, 3)
	npkSHA := fileSHAOrFail(t, full)

	cfgDir := filepath.Join(client, "data")
	if err := os.MkdirAll(cfgDir, 0o755); err != nil {
		t.Fatal(err)
	}
	cfg := filepath.Join(cfgDir, "cfg.txt")
	if err := os.WriteFile(cfg, []byte("OLD"), 0o644); err != nil {
		t.Fatal(err)
	}
	cfgSHA := sha256Hex([]byte("OLD"))

	newCfg := []byte("NEW")
	manifest := map[string]any{
		"schema": 2, "id": "probe.crosslayer", "version": "1.0.0", "name": "probe",
		"permissions": []string{"client.file.write", "resource.npk", "resource.index"},
		"layers": map[string]any{
			"client": map[string]any{
				"ops": []map[string]any{{
					"kind": "file.replace", "target": "data/cfg.txt", "source": "client/cfg.txt",
					"size": len(newCfg), "sha256": sha256Hex(newCfg),
				}},
			},
			"resource": map[string]any{
				"ops": []map[string]any{{
					"kind": "npk.entries",
					"entries": []map[string]any{{
						"archive": archive, "entry": "sprite/does/not/exist.img",
						"source": "resource/x.img", "size": 3, "sha256": sha256Hex([]byte{1, 2, 3}),
					}},
				}},
			},
		},
	}
	zipPath := buildModZip(t, manifest, []pkgFile{
		{"client/cfg.txt", newCfg},
		{"resource/x.img", []byte{1, 2, 3}},
	})
	mm, err := LoadPackage(zipPath, false)
	if err != nil {
		t.Fatalf("LoadPackage 失败：%v", err)
	}
	if _, err := InstallLayers(client, mm, &LayerOptions{}); err == nil {
		t.Fatal("resource 层条目不存在时必须让安装失败")
	}

	// client 层整层成功过 → 它的改动必须被还原
	gotCfg, err := os.ReadFile(cfg)
	if err != nil {
		t.Fatal(err)
	}
	if sha256Hex(gotCfg) != cfgSHA {
		t.Fatalf("跨层失败必须还原前一层：cfg = %q，期望还原成 OLD", string(gotCfg))
	}
	if fileSHAOrFail(t, full) != npkSHA {
		t.Fatal("resource 层失败时归档不该被改动（这一条里它根本没落位）")
	}
	reg, err := LoadRegistry(client)
	if err != nil {
		t.Fatalf("读注册表失败：%v", err)
	}
	if rec := reg.find("probe.crosslayer"); rec != nil {
		t.Fatalf("跨层失败后注册表不该有记录：%+v", rec)
	}
}

func fileSHAOrFail(t *testing.T, path string) string {
	t.Helper()
	b, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	return sha256Hex(b)
}
