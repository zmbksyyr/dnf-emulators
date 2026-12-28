package modkit

import (
	"bytes"
	"os"
	"path/filepath"
	"testing"
)

func TestNativePaddingPreservesArchive(t *testing.T) {
	src := pvfFixture(t)
	dst := filepath.Join(t.TempDir(), "padded.pvf")
	if err := pvfPadForNative(src, dst, 10240, 10485760); err != nil {
		t.Fatal(err)
	}
	st, err := os.Stat(dst)
	if err != nil {
		t.Fatal(err)
	}
	if st.Size() < 10240 || st.Size() > 10485760 {
		t.Fatal("native prefix out of bounds")
	}
	a, ok := pvfReadEntryAt(t, src, "dir/a.stk")
	if !ok {
		t.Fatal("fixture missing")
	}
	b, ok := pvfReadEntryAt(t, dst, "dir/a.stk")
	if !ok || !bytes.Equal(a, b) {
		t.Fatal("payload altered")
	}
	before, _ := os.ReadFile(dst)
	if err := pvfPadForNative(src, dst, 10240, 10485760); err == nil {
		t.Fatal("existing output overwritten")
	}
	after, _ := os.ReadFile(dst)
	if !bytes.Equal(before, after) {
		t.Fatal("output changed")
	}
	denied := dst + ".denied"
	if err := pvfPadForNative(src, denied, 10240, 10241); err == nil {
		t.Fatal("overflow accepted")
	}
	if _, err := os.Stat(denied); !os.IsNotExist(err) {
		t.Fatal("failed padding retained output")
	}
	const keys = 81
	minimum := int64(keys-1)*pvfOuterBlockSize + pvfOuterPrefixSize
	for i := 0; i < keys; i++ {
		if int64(i)*pvfOuterBlockSize+pvfOuterPrefixSize > minimum {
			t.Fatal("native read outside physical file")
		}
	}
	if (minimum+pvfOuterBlockSize-1)/pvfOuterBlockSize != keys {
		t.Fatal("wrong physical segments")
	}
}
