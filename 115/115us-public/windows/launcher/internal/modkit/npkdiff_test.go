package modkit

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// npkTestEntry 是 buildNPK（layer2_test.go）期望的元素类型。
// 用类型别名而不是新定义结构体：别名与匿名结构体是**同一个类型**，能直接传进去。
type npkTestEntry = struct {
	Name string
	Data []byte
}

func writeTestNPK(t *testing.T, dir, name string, entries []npkTestEntry) string {
	t.Helper()
	p := filepath.Join(dir, name)
	if err := os.WriteFile(p, buildNPK(t, entries), 0o644); err != nil {
		t.Fatal(err)
	}
	return p
}

// TestDiffNPKArchivesClassifiesEveryCase 钉住四类判定：相同 / 变化 / 新增 / 删除。
func TestDiffNPKArchivesClassifiesEveryCase(t *testing.T) {
	dir := t.TempDir()
	oldPath := writeTestNPK(t, dir, "old.NPK", []npkTestEntry{
		{"same.img", []byte("AAAA")},
		{"changed.img", []byte("BBBB")},
		{"removed.img", []byte("CCCC")},
	})
	newPath := writeTestNPK(t, dir, "new.NPK", []npkTestEntry{
		{"same.img", []byte("AAAA")},
		{"changed.img", []byte("BBBBBB")},
		{"added.img", []byte("DDDD")},
	})

	res, err := DiffNPKArchives(oldPath, newPath)
	if err != nil {
		t.Fatalf("DiffNPKArchives 失败：%v", err)
	}
	if res.OldEntries != 3 || res.NewEntries != 3 {
		t.Fatalf("条目数不对：old=%d new=%d", res.OldEntries, res.NewEntries)
	}
	if res.Identical != 1 {
		t.Errorf("逐字节相同应为 1，得到 %d", res.Identical)
	}
	added, removed, changed := res.Counts()
	if added != 1 || removed != 1 || changed != 1 {
		t.Fatalf("分类计数不对：added=%d removed=%d changed=%d", added, removed, changed)
	}
	// 稳定排序：条目名升序，让同一对归档每次输出一致。
	want := []string{"added.img", "changed.img", "removed.img"}
	for i, d := range res.Diffs {
		if d.Name != want[i] {
			t.Fatalf("排序不对：第 %d 条 = %q，期望 %q（全部：%v）", i, d.Name, want[i], res.Diffs)
		}
	}
	if res.Diffs[0].Status != NPKDiffAdded || res.Diffs[0].NewSize != 4 {
		t.Errorf("added 记录不对：%+v", res.Diffs[0])
	}
	if res.Diffs[1].Status != NPKDiffChanged || res.Diffs[1].OldSize != 4 || res.Diffs[1].NewSize != 6 {
		t.Errorf("changed 记录不对：%+v", res.Diffs[1])
	}
	if res.Diffs[2].Status != NPKDiffRemoved || res.Diffs[2].OldSize != 4 {
		t.Errorf("removed 记录不对：%+v", res.Diffs[2])
	}
	// ChangedBytes 是"必须放进包里的数据量"：只算 added + changed 的新载荷。
	if got := res.ChangedBytes(); got != 10 {
		t.Errorf("ChangedBytes = %d，期望 10（added 4 + changed 6；removed 不计）", got)
	}
}

// TestDiffNPKArchivesDetectsSameSizeDifferentContent 钉住判据是"逐字节"而不是"看大小"：
// 同尺寸不同内容必须报变化（换压缩参数就会这样）。
func TestDiffNPKArchivesDetectsSameSizeDifferentContent(t *testing.T) {
	dir := t.TempDir()
	oldPath := writeTestNPK(t, dir, "old.NPK", []npkTestEntry{{"a.img", []byte("XXXX")}})
	newPath := writeTestNPK(t, dir, "new.NPK", []npkTestEntry{{"a.img", []byte("YYYY")}})

	res, err := DiffNPKArchives(oldPath, newPath)
	if err != nil {
		t.Fatal(err)
	}
	if _, _, changed := res.Counts(); changed != 1 {
		t.Fatalf("同尺寸不同内容必须报 changed，得到 %+v", res.Diffs)
	}
	if res.Identical != 0 {
		t.Errorf("不该算作相同：%d", res.Identical)
	}
}

func TestDiffNPKArchivesIdenticalArchives(t *testing.T) {
	dir := t.TempDir()
	e := []npkTestEntry{{"a.img", []byte("AAAA")}, {"b.img", []byte("BBBB")}}
	oldPath := writeTestNPK(t, dir, "old.NPK", e)
	newPath := writeTestNPK(t, dir, "new.NPK", e)

	res, err := DiffNPKArchives(oldPath, newPath)
	if err != nil {
		t.Fatal(err)
	}
	if len(res.Diffs) != 0 || res.Identical != 2 {
		t.Fatalf("完全相同的归档应零差异：%+v", res)
	}
	if res.ChangedBytes() != 0 {
		t.Errorf("零差异时 ChangedBytes 应为 0，得到 %d", res.ChangedBytes())
	}
}

// TestReadNPKEntryPayloadMatchesStoredBytes 钉住读出的就是**归档里的原始压缩载荷**
// （与 replaceNPKEntry 的写回口径同源：逐字节搬运，不重新压缩）。
func TestReadNPKEntryPayloadMatchesStoredBytes(t *testing.T) {
	dir := t.TempDir()
	want := []byte{0x78, 0x9c, 0x01, 0x02, 0x03, 0x04, 0xFF}
	p := writeTestNPK(t, dir, "a.NPK", []npkTestEntry{{"a.img", want}, {"b.img", []byte("BB")}})

	got, err := ReadNPKEntryPayload(p, "a.img")
	if err != nil {
		t.Fatalf("读条目失败：%v", err)
	}
	if string(got) != string(want) {
		t.Fatalf("载荷不是逐字节原样：%x ≠ %x", got, want)
	}
	if _, err := ReadNPKEntryPayload(p, "missing.img"); err == nil {
		t.Fatal("条目不存在时必须报错，而不是返回空")
	} else if !strings.Contains(err.Error(), "missing.img") {
		t.Errorf("报错应点名缺失的条目：%v", err)
	}
}

// TestDiffNPKArchivesRejectsNonNPK 钉住"拿不准就拒绝"：非 NPK 输入必须显式报错。
func TestDiffNPKArchivesRejectsNonNPK(t *testing.T) {
	dir := t.TempDir()
	good := writeTestNPK(t, dir, "good.NPK", []npkTestEntry{{"a.img", []byte("AA")}})
	bad := filepath.Join(dir, "bad.NPK")
	if err := os.WriteFile(bad, []byte("this is not an npk archive at all"), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := DiffNPKArchives(good, bad); err == nil {
		t.Fatal("非 NPK 输入必须报错")
	}
	if _, err := DiffNPKArchives(bad, good); err == nil {
		t.Fatal("非 NPK 输入（旧侧）必须报错")
	}
}
