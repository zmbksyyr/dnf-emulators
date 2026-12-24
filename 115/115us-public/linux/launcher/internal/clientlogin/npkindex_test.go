package clientlogin

import (
	"bytes"
	"encoding/binary"
	"os"
	"path/filepath"
	"testing"
	"time"
)

func buildTestNPK(t *testing.T, path string, entries []struct {
	name    []byte
	payload []byte
}) {
	t.Helper()
	key := makeNPKKey()
	indexEnd := uint32(npkHeaderLen + len(entries)*npkRecordLen)
	cursor := indexEnd

	var buf bytes.Buffer
	var hdr [npkHeaderLen]byte
	copy(hdr[:16], npkMagic)
	binary.LittleEndian.PutUint32(hdr[16:20], uint32(len(entries)))
	buf.Write(hdr[:])

	for _, e := range entries {
		var rec [npkRecordLen]byte
		binary.LittleEndian.PutUint32(rec[0:4], cursor)
		binary.LittleEndian.PutUint32(rec[4:8], uint32(len(e.payload)))
		for j := 0; j < npkNameLen; j++ {
			var b byte
			if j < len(e.name) {
				b = e.name[j]
			}
			rec[8+j] = b ^ key[j]
		}
		buf.Write(rec[:])
		cursor += uint32(len(e.payload))
	}
	for _, e := range entries {
		buf.Write(e.payload)
	}
	if err := os.WriteFile(path, buf.Bytes(), 0o644); err != nil {
		t.Fatal(err)
	}
}

func TestEnsureNpkIndexHotCacheAndInvalidation(t *testing.T) {
	dir := t.TempDir()
	clientExe := filepath.Join(dir, "DFO.exe")
	if err := os.WriteFile(clientExe, []byte("exe"), 0o644); err != nil {
		t.Fatal(err)
	}
	imgDir := filepath.Join(dir, "ImagePacks2")
	if err := os.MkdirAll(imgDir, 0o755); err != nil {
		t.Fatal(err)
	}

	// 验证根目录残留旧索引会被清掉
	staleRoot := filepath.Join(dir, npkIndexFileName)
	if err := os.WriteFile(staleRoot, []byte("stale"), 0o644); err != nil {
		t.Fatal(err)
	}

	rawNameKr := []byte("sprite/test/\xba\xb9\xbb\xe7\xba\xbb.img")
	buildTestNPK(t, filepath.Join(imgDir, "b.NPK"), []struct {
		name    []byte
		payload []byte
	}{
		{name: rawNameKr, payload: []byte("PAYLOAD_B")},
	})
	buildTestNPK(t, filepath.Join(imgDir, "a.NPK"), []struct {
		name    []byte
		payload []byte
	}{
		{name: []byte("sprite/a.img"), payload: []byte("PAYLOAD_A")},
	})

	// 1. 首次启动：重建 NpkIndex.etc
	st1, err := EnsureNpkIndex(clientExe)
	if err != nil {
		t.Fatalf("first EnsureNpkIndex failed: %v", err)
	}
	if st1.Action != "rebuilt" || st1.Packs != 2 || st1.Entries != 2 {
		t.Fatalf("unexpected first status: %+v", st1)
	}
	if _, err := os.Stat(staleRoot); !os.IsNotExist(err) {
		t.Fatalf("stale root NpkIndex.etc should be removed")
	}

	idxPath := filepath.Join(imgDir, npkIndexFileName)
	data, err := os.ReadFile(idxPath)
	if err != nil {
		t.Fatal(err)
	}
	packs, err := DecodeNpkIndex(data)
	if err != nil {
		t.Fatalf("DecodeNpkIndex failed: %v", err)
	}
	if len(packs) != 2 || packs[0].RelPath != "imagepacks2/a.NPK" || packs[1].RelPath != "imagepacks2/b.NPK" {
		t.Fatalf("unexpected decoded packs: %+v", packs)
	}
	if !bytes.Equal(packs[1].Entries[0].Name, rawNameKr) {
		t.Fatalf("raw non-ASCII entry name altered: got %x want %x", packs[1].Entries[0].Name, rawNameKr)
	}

	// 2. 再次启动（NPK 未变）：命中热启动缓存，NpkIndex.etc 不被重写
	infoBefore, err := os.Stat(idxPath)
	if err != nil {
		t.Fatal(err)
	}
	st2, err := EnsureNpkIndex(clientExe)
	if err != nil {
		t.Fatalf("second EnsureNpkIndex failed: %v", err)
	}
	if st2.Action != "hit" || st2.Packs != 2 || st2.Entries != 2 {
		t.Fatalf("expected cache hit, got: %+v", st2)
	}
	infoAfter, err := os.Stat(idxPath)
	if err != nil {
		t.Fatal(err)
	}
	if infoAfter.ModTime() != infoBefore.ModTime() || infoAfter.Size() != infoBefore.Size() {
		t.Fatalf("NpkIndex.etc should not be rewritten on cache hit")
	}

	// 3. 新增/修改 NPK 后：自动失效并重建
	time.Sleep(20 * time.Millisecond)
	buildTestNPK(t, filepath.Join(imgDir, "c.NPK"), []struct {
		name    []byte
		payload []byte
	}{
		{name: []byte("sprite/c.img"), payload: []byte("PAYLOAD_C")},
	})
	st3, err := EnsureNpkIndex(clientExe)
	if err != nil {
		t.Fatalf("third EnsureNpkIndex failed: %v", err)
	}
	if st3.Action != "rebuilt" || st3.Packs != 3 || st3.Entries != 3 {
		t.Fatalf("expected rebuild after NPK change, got: %+v", st3)
	}

	// 4. 外部篡改 NpkIndex.etc 后：必须重新识别并重建
	if err := os.WriteFile(idxPath, []byte("corrupted-external-index"), 0o644); err != nil {
		t.Fatal(err)
	}
	st4, err := EnsureNpkIndex(clientExe)
	if err != nil {
		t.Fatalf("fourth EnsureNpkIndex failed: %v", err)
	}
	if st4.Action != "rebuilt" || st4.Packs != 3 || st4.Entries != 3 {
		t.Fatalf("expected rebuild after external NpkIndex change, got: %+v", st4)
	}
}
