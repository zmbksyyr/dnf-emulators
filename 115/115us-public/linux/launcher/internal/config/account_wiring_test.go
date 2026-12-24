package config

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 账号功能的两端接线守门：internal/config 这套读写得再齐，主窗口没注册 RPC、启动时没注入
// 变量，界面上就是"选了就等于没选"。
//
// 为什么按源码文本守而不是写正常用例：cmd/launcher 带着 requireAdministrator 的 rsrc.syso，
// 它的测试二进制在非管理员终端起不来（本仓该包因此没有测试文件），只能像 buildenv /
// savestore / pairfix 那几个包一样读源文件（口径见 internal/savestore/launcher_wiring_test.go）。
func TestAccountWiringInLauncherMain(t *testing.T) {
	mainSrc := readLauncherSource(t, "main.go")
	gmSrc := readLauncherSource(t, "gm_window.go")

	// 首页下拉与新建入口打的 RPC。
	if !strings.Contains(mainSrc, `app.Handle("config.setAccount"`) {
		t.Error(`cmd/launcher/main.go 里缺少 config.setAccount 的注册：界面选完账号打到的是"未知方法"`)
	}
	// 下拉的数据来源（当前账号 + 清单）随 config.get 一起回，界面不再自己猜。
	if !strings.Contains(mainSrc, `"accounts": config.KnownAccounts(root)`) {
		t.Error(`cmd/launcher/main.go 的 config.get 没回 accounts：下拉只剩界面上那一项`)
	}
	// 真正生效的那一步：把账号名交给会话编排。
	if !strings.Contains(mainSrc, `config.AccountEnv(`) {
		t.Error(`cmd/launcher/main.go 没有用 AccountEnv 注入登录账号：设置存了名字但启动时没人读它`)
	}
	// GM 窗口负责把服务端已有的账号名报回来（启动器不建档，清单只有服务端知道）。
	if !strings.Contains(gmSrc, `app.Handle("account.remember"`) {
		t.Error(`cmd/launcher/gm_window.go 里缺少 account.remember 的注册：首页下拉列不出服务端已有的旧账号`)
	}
	if !strings.Contains(gmSrc, "config.RememberAccounts(root,") {
		t.Error(`cmd/launcher/gm_window.go 没有落盘 RememberAccounts：报上来的清单被丢掉`)
	}
}

// 账号名只走环境变量，不许混进命令行的能力探测口径：认不出的参数会被探测剪掉，业主看到的
// 就是"选了新账号但登的还是旧账号"，而且界面上一个字都不报。
//
// 这条判据的落点在 AccountEnv 自己身上（它只产出一个 K=V），这里守的是调用侧别再改道。
func TestAccountEnvShapeIsInjectableOnly(t *testing.T) {
	if got := AccountEnv(AccountDefault); got != "" {
		t.Fatalf("默认账号应返回空串，实际 %q", got)
	}
	got := AccountEnv("Tomeu-2")
	if !strings.HasPrefix(got, "DFO_ACCOUNT=") || strings.Contains(got, " ") {
		t.Fatalf("注入形态要是单个 K=V（会话编排按空格切分进子进程环境），实际 %q", got)
	}
}

func readLauncherSource(t *testing.T, name string) string {
	t.Helper()
	thisFile, err := filepath.Abs("account_wiring_test.go")
	if err != nil {
		t.Fatalf("定位本测试文件失败：%v", err)
	}
	path := filepath.Join(filepath.Dir(thisFile), "..", "..", "cmd", "launcher", name)
	body, err := os.ReadFile(path)
	if err != nil {
		t.Fatalf("读 %s 失败：%v", path, err)
	}
	return string(body)
}
