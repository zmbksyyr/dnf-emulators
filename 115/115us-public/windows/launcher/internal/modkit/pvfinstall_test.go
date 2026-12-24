package modkit

// pvfinstall_test.go —— pvf 片段树的**端到端装卸**验证。
//
// 跑在真客户端三件套的**临时副本**上（DFO.exe 258 MB + sk.dat + Script.pvf 726 MB），
// **绝不碰现役客户端**：
//
//	PVF_INSTALL_SRC_CLIENT=C:\Game\dof\115us\DFO
//
// 判据：装完能把片段读出来、别的条目没被碰；卸载后外层**逐字节**回到原样。

import (
	"bytes"
	"encoding/binary"
	"os"
	"path/filepath"
	"testing"
)

func copyForTest(t *testing.T, src, dst string) {
	t.Helper()
	in, err := os.Open(src)
	if err != nil {
		t.Fatal(err)
	}
	defer in.Close()
	out, err := os.OpenFile(dst, os.O_CREATE|os.O_TRUNC|os.O_WRONLY, 0o600)
	if err != nil {
		t.Fatal(err)
	}
	defer out.Close()
	if _, err := out.ReadFrom(in); err != nil {
		t.Fatal(err)
	}
}

func TestInstallAndUninstallPVFTreeOnClientCopy(t *testing.T) {
	src := os.Getenv("PVF_INSTALL_SRC_CLIENT")
	if src == "" {
		t.Skip("未设 PVF_INSTALL_SRC_CLIENT")
	}
	base := t.TempDir()
	client := filepath.Join(base, "client")
	if err := os.MkdirAll(client, 0o755); err != nil {
		t.Fatal(err)
	}
	t.Log("复制真客户端三件套到临时目录（约 985 MB）…")
	copyForTest(t, filepath.Join(src, "DFO.exe"), filepath.Join(client, "DFO.exe"))
	copyForTest(t, filepath.Join(src, "sk.dat"), filepath.Join(client, "sk.dat"))
	copyForTest(t, filepath.Join(src, "Script.pvf"), filepath.Join(client, "Script.pvf"))

	outer := filepath.Join(client, "Script.pvf")
	origSHA, origSize, err := fileSHA256Of(outer)
	if err != nil {
		t.Fatal(err)
	}
	t.Logf("临时客户端外层：%d 字节  sha=%s", origSize, origSHA[:16])

	// 覆盖一个真实存在的条目（内容随意，临时档只验结构）+ 织入一条新路径
	coverCells := mkCells(t, 10, 0x77)
	wovenCells := mkCells(t, 15, 0x88)
	edits := []PVFEdit{
		{Path: "equipment/character/archer/avatar/belt/117530000.equ", Cells: coverCells},
		{Path: "pvfmod/selfcheck/e2e.txt", Cells: wovenCells},
	}

	res, err := InstallPVFTree(PVFInstallOptions{
		ClientDir: client,
		OuterPath: outer,
		BackupDir: filepath.Join(base, "backup"),
		WorkDir:   filepath.Join(base, "work"),
	}, edits)
	if err != nil {
		t.Fatalf("InstallPVFTree: %v", err)
	}
	t.Logf("装载：片段 %d（覆盖 %d / 织入 %d）；外层 %d → %d 字节",
		res.Fragments, res.Covered, res.Woven, res.OriginalSize, res.InstalledSize)
	if res.Covered != 1 || res.Woven != 1 {
		t.Fatalf("计数不对：覆盖 %d / 织入 %d", res.Covered, res.Woven)
	}
	if res.OriginalSHA256 != origSHA {
		t.Fatalf("登记的原始 sha 不对")
	}

	// 验：把装完的外层重新剥壳，片段应当都在
	check := filepath.Join(base, "check.inner.pvf")
	if _, err := UnwrapClientPVF(client, outer, check); err != nil {
		t.Fatalf("剥壳装完的外层失败：%v", err)
	}
	gotCover, ok := pvfReadEntryAt(t, check, "equipment/character/archer/avatar/belt/117530000.equ")
	if !ok || !bytes.Equal(gotCover, coverCells) {
		t.Fatalf("覆盖没落位（ok=%v len=%d/%d）", ok, len(gotCover), len(coverCells))
	}
	gotWoven, ok := pvfReadEntryAt(t, check, "pvfmod/selfcheck/e2e.txt")
	if !ok || !bytes.Equal(gotWoven, wovenCells) {
		t.Fatalf("织入没落位（ok=%v）", ok)
	}
	// 条目数 +1
	f, err := os.Open(check)
	if err != nil {
		t.Fatal(err)
	}
	h := make([]byte, pvfHeaderSize)
	if _, err := f.ReadAt(h, 0); err != nil {
		t.Fatal(err)
	}
	f.Close()
	pvfDecryptProtected("iNfO", h)
	if got := int(int32(binary.LittleEndian.Uint32(h[24:28]))); got != 5650174 {
		t.Fatalf("装完的条目数 = %d，期望 5650174", got)
	}
	os.Remove(check)
	t.Log("装载判据通过：覆盖与织入都读得回来，条目数 5650174 ✅")

	// 卸载：外层必须逐字节回到原样
	if err := RestoreClientPVF(outer, res.BackupPath, res.InstalledSHA256); err != nil {
		t.Fatalf("RestoreClientPVF: %v", err)
	}
	backSHA, backSize, err := fileSHA256Of(outer)
	if err != nil {
		t.Fatal(err)
	}
	if backSHA != origSHA || backSize != origSize {
		t.Fatalf("卸载后外层没回到原样：%s/%d ≠ %s/%d", backSHA[:16], backSize, origSHA[:16], origSize)
	}
	t.Logf("** 卸载后外层逐字节回到原样（%d 字节 / %s）✅ **", backSize, backSHA[:16])

	// 还原闸：外面被改过时必须拒绝
	if err := os.WriteFile(outer, []byte("tampered"), 0o600); err != nil {
		t.Fatal(err)
	}
	if err := RestoreClientPVF(outer, res.BackupPath, res.InstalledSHA256); err == nil {
		t.Fatal("外层被第三方改动后必须拒绝还原")
	}
	t.Log("第三方改动闸生效：拒绝还原 ✅")
}
