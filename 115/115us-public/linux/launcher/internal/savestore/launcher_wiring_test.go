package savestore

// launcher_wiring_test.go 用源码断言钉住"接线接在哪一行"。
//
// 为什么不在 cmd/launcher 里写测试：那个包带一份要求提权的 rsrc.syso，
// 它的测试二进制在普通权限的终端里起不来（本仓既有约定，见 internal/buildenv 与
// internal/update 里同手法的用例）。所以：
//   - 存档的**机制**（快照、校验、备份、原子替换）在本包里用真实库文件做集成测试；
//   - "RPC 有没有接上、会话守卫有没有挡在前面"用源码断言钉住。
//
// 这一条尤其重要：2026-10-06 之前界面上那一页之所以是死的，就是因为后端一个 RPC 都没注册。

import (
	"os"
	"strings"
	"testing"
)

const launcherMain = "../../cmd/launcher/main.go"

// cutHandler 从源码里切出一个 RPC handler 的注册段（锚点到 "\n\t})" 为止）。
//
// 本仓 core.autocrlf=true：同一份源码在不同工作树里可能是 CRLF（merge-wt 实测：
// cmd/launcher/main.go 就是 CRLF），而终止符是按 LF 写的。CRLF 下能侥幸命中的那种写法
// （"\n\t})" 恰好是 "\r\n\t})" 的子串）不该成为依赖：只要终止符换成需要整行的形态
// （例如 "\n\t}\n"），strings.Index 就找不到，切片会一路截到文件结尾 —— 断言照样通过，
// 守门测试静默失去作用（本仓 87162f4 已经在 internal/buildenv、internal/check、
// internal/pairfix 三处按同一手法修过）。所以这里先把换行归一成 LF 再匹配：
// LF 树上与原样逐字等价，CRLF 树上行为一致，断言一个字都不改。
func cutHandler(t *testing.T, text, anchor string) string {
	t.Helper()
	text = strings.ReplaceAll(text, "\r\n", "\n")
	i := strings.Index(text, anchor)
	if i < 0 {
		t.Fatalf("cmd/launcher/main.go 里找不到 %q —— 存档页的入口又被摘掉了？", anchor)
	}
	rest := text[i:]
	j := strings.Index(rest, "\n\t})")
	if j < 0 {
		// 找不到终止符时**必须大声失败**：原来的写法是"返回剩下全部"，切片会一路截到文件结尾，
		// 下面的断言照样通过 —— 守门测试静默失去作用（这正是本仓 87162f4 修的那一类问题）。
		t.Fatalf("从 %q 起找不到 handler 的收尾（\\n\\t})）：切片会截到文件结尾让断言空转；"+
			"请先修锚点/终止符，不要让它静默通过", anchor)
	}
	return rest[:j]
}

// TestLauncherRegistersStoreRPCs 钉住四个 RPC 都真的注册了，并且写入口都用了异步注册。
//
// 为什么写入口必须 HandleAsync：导入/删除/导出都要弹**模态**的 Windows 文件对话框，
// 而 Handle 是同步通道 —— 模态框会阻塞调用线程直到玩家选完，同步通道下被卡住的正是
// WebView2 的 UI 线程（窗口看起来像死了）。这是"能跑"与"点了没反应"的分界。
func TestLauncherRegistersStoreRPCs(t *testing.T) {
	text := readLauncherMain(t)

	for _, want := range []string{
		`app.Handle("store.saveInfo"`,
		`app.HandleAsync("store.export"`,
		`app.HandleAsync("store.import"`,
		`app.HandleAsync("store.delete"`,
	} {
		if !strings.Contains(text, want) {
			t.Errorf("cmd/launcher/main.go 里缺少 %q：界面上的存档页会打到不存在的 RPC 上", want)
		}
	}

	// 旧的死 RPC 一个都不许回来（业主口径：不要 save.* / storage.syncInfo / storage.pg*）。
	for _, dead := range []string{
		`"save.info"`, `"save.backup"`, `"save.restore"`, `"save.pickZip"`,
		`"storage.syncInfo"`, `"storage.syncBackup"`, `"storage.syncRestore"`,
		`"storage.pgInspect"`, `"storage.pgApply"`, `"storage.resetPgPassword"`,
	} {
		if strings.Contains(text, dead) {
			t.Errorf("main.go 里出现了已经下线的死 RPC %s：留着只会让玩家点出「未知方法」", dead)
		}
	}
}

// TestLauncherSaveWritersGuardSessionFirst 钉住两个写入口的**顺序**：
// 会话守卫必须在文件对话框之前，而且必须调 guardIdle。
//
// 为什么顺序要紧：先弹对话框再拒绝，玩家会白白挑一遍文件（挑完才被告知"请先停止游戏"）；
// 更糟的是会话在跑时服务端握着库，任何一步都可能在写一半的状态上做判断。
func TestLauncherSaveWritersGuardSessionFirst(t *testing.T) {
	text := readLauncherMain(t)

	for _, tc := range []struct {
		name   string
		anchor string
		what   string
	}{
		{"导入", `app.HandleAsync("store.import"`, "导入存档"},
		{"删除", `app.HandleAsync("store.delete"`, "删除存档"},
	} {
		handler := cutHandler(t, text, tc.anchor)
		guard := strings.Index(handler, `guardIdle("`+tc.what+`")`)
		if guard < 0 {
			t.Errorf("%s 的 handler 里必须调 guardIdle(%q)：游戏在跑时绝不替换/删除存档", tc.name, tc.what)
			continue
		}
		if dialog := strings.Index(handler, "win32.Pick"); dialog >= 0 && dialog < guard {
			t.Errorf("%s 的 handler 里文件对话框出现在会话守卫**之前**：会让玩家白挑一遍文件才被拒绝", tc.name)
		}
	}
}

// TestLauncherNeverCopiesSaveFileByPath 钉住那条最贵的教训：
// **绝不按路径复制存档文件**（export/backup 都必须走 savestore 的只读快照）。
//
// 现场事实：活存档是 WAL 模式，主文件 737,280 B 时未 checkpoint 的 -wal 有 3,044,712 B。
// 只抄主文件得到的是残档 —— 打开就报 `database disk image is malformed`；
// 三个文件分开抄同样不是快照（抄的中间服务端还在提交）。所以这里禁止 main.go 里出现
// 任何"把存档路径交给 io.Copy/os.ReadFile 去拷文件"的写法。
func TestLauncherNeverCopiesSaveFileByPath(t *testing.T) {
	text := readLauncherMain(t)
	for _, bad := range []string{
		"io.Copy(",              // 直接拷字节
		"os.ReadFile(savePath)", // 一次性读进内存
		"os.ReadFile(st.Path)",  // 同上（状态里的路径）
		"copyFileSynced(save",   // savestore 的拷贝只用于"候选 → 临时文件"，不许拿存档当源
		"exec.Command(\"cmd\"",  // 也不许绕道 shell（copy /b）
	} {
		if strings.Contains(text, bad) {
			t.Errorf("main.go 里出现 %q：存档的导出/备份只能走只读快照（VACUUM INTO），"+
				"按路径抄文件会得到一份 database disk image is malformed 的残档", bad)
		}
	}
	// 正面的：导出必须调 savestore.Export（内部就是只读快照）。
	if !strings.Contains(text, "savestore.Export(savestore.ExportOptions{") {
		t.Error("导出必须走 savestore.Export（内部用 mode=ro + VACUUM INTO）")
	}
	// 删除必须带 confirm 参数：缺了就拒绝，误调用不可能删掉唯一一份存档。
	del := cutHandler(t, text, `app.HandleAsync("store.delete"`)
	if !strings.Contains(del, "Confirm:") {
		t.Error("store.delete 必须把 confirm 参数传给 savestore.Delete（后端侧要拒绝未确认的调用）")
	}
}

// readLauncherMain 读启动器主源文件（读不到就跳过：本用例只保证同仓可跑）。
func readLauncherMain(t *testing.T) string {
	t.Helper()
	src, err := os.ReadFile(launcherMain)
	if err != nil {
		t.Skipf("找不到启动器源码 %s（单测只保证同仓可跑）：%v", launcherMain, err)
	}
	return string(src)
}
