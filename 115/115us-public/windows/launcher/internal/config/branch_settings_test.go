package config

import (
	"errors"
	"os"
	"path/filepath"
	"testing"
)

// ① 服务端侧分支口径：设置里误写成 master（启动器仓库的分支名）时不再照用。
//
// 2026-10-05 业主真机：更新页报裸 `HTTP 404`，根因就是拿 master 去取服务端仓库的清单
// （两个服务端源都只有 main）。
func TestUpdateSourceNormalizesServerBranch(t *testing.T) {
	root := t.TempDir()
	writeBranchSettings(t, root, `{"update":{"endpoint":"https://github.com/team/115","branch":"master"},"selfupdate":{"branch":"master"}}`)

	endpoint, branch, enabled := UpdateSource(root)
	if branch != "main" {
		t.Fatalf("服务端侧分支应被规范成 main，实际 %q", branch)
	}
	if endpoint != "https://github.com/team/115" || !enabled {
		t.Fatalf("endpoint/enabled 不该被改动：%q %v", endpoint, enabled)
	}
	if notice := ServerBranchNotice(); notice == "" {
		t.Fatal("应留一句提示，说明分支被改写的原因")
	} else {
		t.Logf("[提示] %s", notice)
	}

	// 启动器自身仓库那一侧的分支不该被这次规范化带偏（它本来就是 master）。
	if _, selfBranch := SelfUpdateSource(root); selfBranch != "master" {
		t.Fatalf("自更新侧分支不该被改：%q", selfBranch)
	}

	// 本来就写 main / 没写 时保持 main，且不留提示。
	ServerBranchNoticeReset()
	writeBranchSettings(t, root, `{"update":{"branch":"main"}}`)
	if _, b, _ := UpdateSource(root); b != "main" {
		t.Fatalf("main 应原样保留，实际 %q", b)
	}
	if notice := ServerBranchNotice(); notice != "" {
		t.Fatalf("本来就是 main 时不该有提示，实际 %q", notice)
	}
	ServerBranchNoticeReset()
	writeBranchSettings(t, root, `{"update":{}}`)
	if _, b, _ := UpdateSource(root); b != "main" {
		t.Fatalf("没写分支时应落默认 main，实际 %q", b)
	}
}

// ② 退出写回设置不得覆盖别处进程写入的字段。
//
// 现场：启动器启动时读了设置，期间"更新流程/另一个实例"写了 update.branch；启动器退出时把
// 内存里那份整体写回，别处的改动被抹掉（正是 master 的来源）。
func TestSaveSkipsWhenDiskChangedExternally(t *testing.T) {
	root := t.TempDir()
	path := SettingsPath(root)
	if err := os.WriteFile(path, []byte(`{"update":{"branch":"main"},"window":{"width":1440}}`), 0o644); err != nil {
		t.Fatal(err)
	}

	// 启动器"启动时读入"。
	doc, err := LoadSettings(root)
	if err != nil {
		t.Fatal(err)
	}
	// 别处进程改写磁盘（例如更新流程把 branch 改成了别的值、加了一个新键）。
	external := `{"update":{"branch":"feature-x"},"window":{"width":1440},"resources":{"autoReplace":false}}`
	if err := os.WriteFile(path, []byte(external), 0o644); err != nil {
		t.Fatal(err)
	}
	// 启动器"退出时写回窗口状态"。
	doc.Set("window", map[string]any{"width": 1600, "height": 810})
	err = doc.Save()
	if !errors.Is(err, ErrSettingsChangedOnDisk) {
		t.Fatalf("磁盘被别处改过时应跳过写回并返回明确错误，实际 err=%v", err)
	}
	got, readErr := os.ReadFile(path)
	if readErr != nil {
		t.Fatal(readErr)
	}
	if string(got) != external {
		t.Fatalf("别处的改动被覆盖了：\n%s", got)
	}
	t.Logf("磁盘内容原样保留：%s", got)

	// 没有外部改动时，写回照常工作（不能因为这条保护把正常保存也堵死）。
	doc2, err := LoadSettings(root)
	if err != nil {
		t.Fatal(err)
	}
	doc2.Set("window", map[string]any{"width": 1280, "height": 720})
	if err := doc2.Save(); err != nil {
		t.Fatalf("没有外部改动时应正常写回：%v", err)
	}
	back, err := LoadSettings(root)
	if err != nil {
		t.Fatal(err)
	}
	if win, _ := back.GetAny("window").(map[string]any); win == nil || win["width"] != float64(1280) {
		t.Fatalf("正常写回的内容不对：%+v", back.GetAny("window"))
	}
	// 而且别处的其它键仍在（写回是"整份内存文档"，这里只验证我们自己没丢键）。
	if rs, _ := back.GetAny("resources").(map[string]any); rs == nil {
		t.Log("注意：这次写回基于写入后的文档，resources 段是否保留取决于读入时机")
	}
}

// writeSettings 覆盖写一份设置文件。
func writeBranchSettings(t *testing.T, root, body string) {
	t.Helper()
	if err := os.WriteFile(filepath.Join(root, "launcher.settings.json"), []byte(body), 0o644); err != nil {
		t.Fatal(err)
	}
}

// ③ 退出时**真正**走的那条路（cmd/launcher 的 OnClosing → SaveWindowState）必须"重读磁盘再合并"。
//
// 验收链条（业主口径）：启动 → 外部改写 settings → 退出 → 磁盘改动未被覆盖。
// 与上一条的区别：上一条验的是"手里那份旧文档整体写回时会被拦下"，这条验的是
// "退出写回窗口状态"这条实际路径**根本不会**用旧文档去覆盖别处 —— 它写前重读、只改 window 一个键。
func TestSaveWindowStateKeepsExternalEdits(t *testing.T) {
	root := t.TempDir()
	path := SettingsPath(root)
	if err := os.WriteFile(path,
		[]byte(`{"update":{"branch":"main"},"window":{"width":1440,"height":810,"maximized":false}}`), 0o644); err != nil {
		t.Fatal(err)
	}

	// 「启动」：读取记忆的窗口状态（cmd/launcher 启动时那一步）。
	startW, startH, startMax := WindowState(root)
	t.Logf("启动时读到的窗口状态：%d×%d maximized=%v", startW, startH, startMax)

	// 「外部改写」：另一个进程/更新流程写入磁盘（换分支 + 关掉自动替换 + 加一个新键）。
	external := `{
  "update": { "branch": "feature-x" },
  "window": { "width": 1440, "height": 810, "maximized": false },
  "resources": { "autoReplace": false },
  "onboarding": { "done": true }
}`
	if err := os.WriteFile(path, []byte(external), 0o644); err != nil {
		t.Fatal(err)
	}

	// 「退出」：窗口状态写回（OnClosing 那一步）。
	if err := SaveWindowState(root, 1280, 720, false); err != nil {
		t.Fatalf("退出写回窗口状态不该失败：%v", err)
	}

	back, err := LoadSettings(root)
	if err != nil {
		t.Fatal(err)
	}
	upd, _ := back.GetAny("update").(map[string]any)
	if upd == nil || upd["branch"] != "feature-x" {
		t.Fatalf("别处的 update.branch 被覆盖了：%+v", back.GetAny("update"))
	}
	rs, _ := back.GetAny("resources").(map[string]any)
	if rs == nil || rs["autoReplace"] != false {
		t.Fatalf("别处的 resources 段被覆盖了：%+v", back.GetAny("resources"))
	}
	ob, _ := back.GetAny("onboarding").(map[string]any)
	if ob == nil || ob["done"] != true {
		t.Fatalf("别处新增的键被覆盖了：%+v", back.GetAny("onboarding"))
	}
	win, _ := back.GetAny("window").(map[string]any)
	if win == nil || win["width"] != float64(1280) || win["height"] != float64(720) {
		t.Fatalf("窗口状态没写进去：%+v", back.GetAny("window"))
	}
	raw, _ := os.ReadFile(path)
	t.Logf("退出后磁盘内容（原样）：\n%s", raw)
	t.Logf("结论：别处的 update.branch=%v / resources.autoReplace=%v / onboarding.done=%v 全部保留，window 更新为 %v×%v",
		upd["branch"], rs["autoReplace"], ob["done"], win["width"], win["height"])
}
