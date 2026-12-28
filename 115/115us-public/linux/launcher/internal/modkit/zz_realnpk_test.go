package modkit

import (
	"os"
	"path/filepath"
	"testing"
)

// TestZZValidateAgainstRealClientNPKs 用**真实客户端 NPK**验证解析口径。
// 这些文件不在仓库里（是业主的客户端），所以目录不存在时跳过。
func TestZZValidateAgainstRealClientNPKs(t *testing.T) {
	dir := `C:\Game\dof\115us\DFO\ImagePacks2`
	if _, err := os.Stat(dir); err != nil {
		t.Skip("本机没有真实客户端 NPK 目录，跳过")
	}
	var files []string
	entries, err := os.ReadDir(dir)
	if err != nil {
		t.Fatal(err)
	}
	for _, e := range entries {
		if e.IsDir() {
			continue
		}
		if filepath.Ext(e.Name()) != ".NPK" {
			continue
		}
		files = append(files, filepath.Join(dir, e.Name()))
		if len(files) >= 6 {
			break
		}
	}
	if len(files) == 0 {
		t.Skip("目录里没有 NPK")
	}
	for _, f := range files {
		st, err := os.Stat(f)
		if err != nil {
			t.Fatal(err)
		}
		names, err := listNPKEntries(f)
		if err != nil {
			t.Errorf("%s 解析失败（%d 字节）：%v", filepath.Base(f), st.Size(), err)
			continue
		}
		if len(names) == 0 {
			t.Errorf("%s 解析出 0 个条目（%d 字节）", filepath.Base(f), st.Size())
			continue
		}
		t.Logf("%-44s %10d 字节  条目 %5d  首个=%q",
			filepath.Base(f), st.Size(), len(names), names[0])
		// 抽样读载荷，确认偏移/长度自洽
		for _, n := range []string{names[0], names[len(names)/2]} {
			b, err := readNPKEntry(f, n)
			if err != nil {
				t.Errorf("%s 读条目 %s 失败：%v", filepath.Base(f), n, err)
				continue
			}
			if len(b) == 0 {
				t.Errorf("%s 条目 %s 载荷为空", filepath.Base(f), n)
			}
		}
	}
}
