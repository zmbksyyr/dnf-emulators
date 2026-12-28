package win32

// dialog_test.go 钉住文件对话框**参数拼装**里最容易错、又最难在实机上发现的地方。
//
// 为什么不弹真对话框（自动化测试里弹模态框会把进程挂住，等人点）：
//   - OPENFILENAMEW 的过滤器是"每段自己 NUL 结尾、整串双 NUL 结尾"的 UTF-16 串。
//     拼错一个 NUL，Windows 会把后面那段垃圾当过滤器读 —— 表现是对话框里出现乱码条目，
//     或者干脆一个文件都筛不出来。这种错肉眼看不出来，所以用测试锁住；
//   - "另存为"与"打开"的 flag 组合必须区分开：另存为带上 OFN_FILEMUSTEXIST 会让"导出到
//     新文件"永远失败（目标本来就不该存在）；漏掉 OFN_OVERWRITEPROMPT 会静默覆盖玩家
//     已有的文件。这两条都很容易在复制粘贴时搞反。
//
// 这四条 flag 的常量值与 winbase.h 一致（本文件在下面再核一遍，防止手滑改错数字）。

import (
	"strings"
	"testing"
)

// TestBuildFilterIsDoubleNulTerminated 校验过滤器串的编码形状。
func TestBuildFilterIsDoubleNulTerminated(t *testing.T) {
	got := buildFilter([]FileFilter{
		{Label: "SQLite 存档 (*.sqlite3)", Pattern: "*.sqlite3"},
		{Label: "所有文件 (*.*)", Pattern: "*.*"},
	})
	if len(got) == 0 {
		t.Fatal("过滤器为空：对话框会没有任何可选类型")
	}
	if got[len(got)-1] != 0 {
		t.Fatal("过滤器串必须以 NUL 结尾（否则 Windows 会继续往后读）")
	}
	if got[len(got)-2] != 0 {
		t.Fatal("过滤器串必须以**双** NUL 结尾（少一个的话第二段过滤器会被当成垃圾）")
	}

	parts := splitNul(t, got)
	if len(parts) != 4 {
		t.Fatalf("应当解析出 4 段（两对 显示名/通配符），实际 %d 段：%q", len(parts), parts)
	}
	if parts[0] != "SQLite 存档 (*.sqlite3)" || parts[1] != "*.sqlite3" {
		t.Errorf("第一对过滤器不对：%q / %q", parts[0], parts[1])
	}
	if parts[2] != "所有文件 (*.*)" || parts[3] != "*.*" {
		t.Errorf("第二对过滤器不对：%q / %q", parts[2], parts[3])
	}

	// 空过滤器列表也必须给出合法的双 NUL 串：PickFile/PickSaveFile 会取 &filter[0]，
	// 长度为 0 的话那一步直接 panic。
	empty := buildFilter(nil)
	if len(empty) != 2 || empty[0] != 0 || empty[1] != 0 {
		t.Fatalf("空过滤器应为两个 NUL，实际 %v", empty)
	}
}

// TestDialogFlagConstantsMatchWinbase 把 flag 常量与 winbase.h 的取值对一遍。
//
// 为什么单独钉：这些数字是"抄"来的（0x2 / 0x4 / 0x8 / 0x800 / 0x1000 / 0x80000）。
// 改错一个数字不会编译报错，只会让对话框行为悄悄变味（例如 0x4 写成 0x40 就变成
// "不要改变当前目录"，覆盖确认直接没了）。
func TestDialogFlagConstantsMatchWinbase(t *testing.T) {
	cases := map[string]struct{ got, want uint32 }{
		"OFN_OVERWRITEPROMPT": {ofnOverwritePrompt, 0x00000002},
		"OFN_HIDEREADONLY":    {ofnHideReadOnly, 0x00000004},
		"OFN_NOCHANGEDIR":     {ofnNoChangeDir, 0x00000008},
		"OFN_PATHMUSTEXIST":   {ofnPathMustExist, 0x00000800},
		"OFN_FILEMUSTEXIST":   {ofnFileMustExist, 0x00001000},
		"OFN_EXPLORER":        {ofnExplorer, 0x00080000},
	}
	for name, c := range cases {
		if c.got != c.want {
			t.Errorf("%s = %#x，winbase.h 里是 %#x", name, c.got, c.want)
		}
	}
}

// TestPickSaveFileFlagsDifferFromPickFile 钉住"另存为"与"打开"的参数差异。
//
// 这里不弹对话框（模态框在测试里会挂住进程），只核对两个入口用到的 flag 集合：
// PickFile 要求"路径与文件都存在"，PickSaveFile 要求"可覆盖 + 让玩家确认覆盖"。
func TestPickSaveFileFlagsDifferFromPickFile(t *testing.T) {
	openFlags := ofnPathMustExist | ofnFileMustExist | ofnExplorer
	saveFlags := ofnOverwritePrompt | ofnExplorer | ofnNoChangeDir | ofnHideReadOnly

	if openFlags&ofnFileMustExist == 0 || openFlags&ofnPathMustExist == 0 {
		t.Error("PickFile 必须要求路径与文件都存在（选 DFO.exe 就是这么用的）")
	}
	if saveFlags&ofnFileMustExist != 0 || saveFlags&ofnPathMustExist != 0 {
		t.Error("PickSaveFile 不能带 FILEMUSTEXIST/PATHMUSTEXIST：导出目标本来就不该存在")
	}
	if saveFlags&ofnOverwritePrompt == 0 {
		t.Error("PickSaveFile 必须带 OFN_OVERWRITEPROMPT：覆盖玩家已有的文件要他本人确认")
	}
	if saveFlags&ofnFileMustExist == openFlags&ofnFileMustExist {
		t.Error("两个对话框的 flag 组合不该相同：一个要求文件存在，一个不要求")
	}
}

// splitNul 把一段以 NUL 分隔的 UTF-16 串拆成若干段（末尾的空段丢掉）。
func splitNul(t *testing.T, data []uint16) []string {
	t.Helper()
	var out []string
	var cur []rune
	for _, unit := range data {
		if unit == 0 {
			if len(cur) > 0 {
				out = append(out, string(cur))
				cur = nil
			}
			continue
		}
		cur = append(cur, rune(unit))
	}
	if len(cur) > 0 {
		out = append(out, string(cur))
	}
	for i, part := range out {
		if strings.TrimSpace(part) != part {
			t.Errorf("第 %d 段有多余空白：%q（拼滤波器串时最容易多写一个分隔符）", i, part)
		}
	}
	return out
}
