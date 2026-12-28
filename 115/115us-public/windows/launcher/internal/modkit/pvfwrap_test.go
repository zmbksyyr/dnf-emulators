package modkit

// pvfwrap_test.go —— 加壳的**决定性判据**：把现网内层重新加壳，必须逐字节等于现网外层。
//
//	PVF_WRAP_CLIENT=<DFO 客户端目录>（含 DFO.exe / sk.dat / Script.pvf）
//	PVF_WRAP_INNER=<内层归档路径>   （<root>/server/work/client-build/Script.inner.pvf）
//	PVF_WRAP_OUT=<产物路径>

import (
	"bytes"
	"os"
	"testing"
)

func TestWrapClientPVFReproducesOuter(t *testing.T) {
	clientDir := os.Getenv("PVF_WRAP_CLIENT")
	inner := os.Getenv("PVF_WRAP_INNER")
	out := os.Getenv("PVF_WRAP_OUT")
	if clientDir == "" || inner == "" || out == "" {
		t.Skip("未设 PVF_WRAP_CLIENT / PVF_WRAP_INNER / PVF_WRAP_OUT")
	}
	_ = os.Remove(out)
	res, err := WrapClientPVF(clientDir, inner, out)
	if err != nil {
		t.Fatalf("WrapClientPVF: %v", err)
	}
	orig, err := os.ReadFile(innerPathOr(clientDir, "Script.pvf"))
	if err != nil {
		t.Fatal(err)
	}
	got, err := os.ReadFile(out)
	if err != nil {
		t.Fatal(err)
	}
	t.Logf("产 %d 字节 / %d 段（段密钥 %d 把）；现网外层 %d 字节", res.Size, res.Segments, res.Keys, len(orig))
	if len(got) != len(orig) {
		t.Fatalf("长度不符：%d vs %d", len(got), len(orig))
	}
	if !bytes.Equal(got, orig) {
		// 报出首个差异与它落在哪一段，便于定位
		for i := 0; i < len(got); i++ {
			if got[i] != orig[i] {
				t.Fatalf("与现网外层不同：首个差异在偏移 0x%X（第 %d 段，段内偏移 0x%X）",
					i, i/pvfOuterBlockSize, i%pvfOuterBlockSize)
			}
		}
		t.Fatal("逐字节比对失败")
	}
	t.Logf("** 重新加壳逐字节还原出现网外层 Script.pvf ✅ **")
}

func innerPathOr(dir, name string) string {
	if len(dir) > 0 && dir[len(dir)-1] == '\\' || len(dir) > 0 && dir[len(dir)-1] == '/' {
		return dir + name
	}
	return dir + string(os.PathSeparator) + name
}

// TestUnwrapClientPVFReproducesInner 是反方向的决定性判据：剥壳现网外层，
// 必须逐字节等于现网内层归档（也就是启动器门禁当初从它生成的那一份）。
// 两个方向都对着同一对真文件验过，才算这对运算成立。
func TestUnwrapClientPVFReproducesInner(t *testing.T) {
	clientDir := os.Getenv("PVF_WRAP_CLIENT")
	inner := os.Getenv("PVF_WRAP_INNER")
	out := os.Getenv("PVF_WRAP_OUT")
	if clientDir == "" || inner == "" || out == "" {
		t.Skip("未设 PVF_WRAP_CLIENT / PVF_WRAP_INNER / PVF_WRAP_OUT")
	}
	// 用另一个名字，别踩加壳那条用例的产物
	out = out + ".unwrap"
	_ = os.Remove(out)
	res, err := UnwrapClientPVF(clientDir, innerPathOr(clientDir, "Script.pvf"), out)
	if err != nil {
		t.Fatalf("UnwrapClientPVF: %v", err)
	}
	want, err := os.ReadFile(inner)
	if err != nil {
		t.Fatal(err)
	}
	got, err := os.ReadFile(out)
	if err != nil {
		t.Fatal(err)
	}
	t.Logf("剥壳 %d 字节 / %d 段；现网内层 %d 字节", res.Size, res.Segments, len(want))
	if len(got) != len(want) {
		t.Fatalf("长度不符：%d vs %d", len(got), len(want))
	}
	if !bytes.Equal(got, want) {
		for i := 0; i < len(got); i++ {
			if got[i] != want[i] {
				t.Fatalf("与现网内层不同：首个差异在偏移 0x%X（第 %d 段，段内偏移 0x%X）",
					i, i/pvfOuterBlockSize, i%pvfOuterBlockSize)
			}
		}
	}
	t.Logf("** 剥壳逐字节还原出现网内层 Script.inner.pvf ✅ **")
	_ = os.Remove(out)
}
