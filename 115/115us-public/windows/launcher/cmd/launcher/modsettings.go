package main

// modsettings.go —— mod 自带编辑页的本地 HTTP 服务与浏览器打开。
//
// 编辑页本体（settings/index.html）是 mod 作者按 modkit-web 的契约写的：
// 它读 location.search 里的 key、同源 fetch /api/settings 拿数据、POST 回去保存。
// 启动器的内嵌界面是 file:// 载体，直接开那份 HTML 会让这些请求全部落空，
// 所以在启动器进程里起一个只绑 127.0.0.1 的极简 HTTP 服务，把 modlib 的
// SettingsHandler 挂上去 —— 编辑页拿到的还是那个契约，只是宿主换成了启动器。
//
// 只绑本机、无鉴权（与 modkit-web 同口径）；端口用系统分配的空闲端口，
// 不在固定端口上跟别的本机工具打架。

import (
	"fmt"
	"net"
	"net/http"
	"os/exec"
	"sync"

	"dfolauncher/internal/config"
	"dfolauncher/internal/modlib"
)

// settingsSrv 是本机编辑页服务的单例：懒启动一次，进程生命周期内常驻。
var settingsSrv struct {
	once sync.Once
	url  string
	err  error
}

// ensureSettingsServer 确保编辑页 HTTP 服务在跑，返回它的基地址。
//
// 服务绑定 Store 的目录口径（库根/客户端根/服务端模块根）在第一次启动时定格；
// 启动器进程内这些路径只会随「重新选整合包目录」变化，而那一步会重建整个进程，
// 所以这里不需要随请求刷新。
func ensureSettingsServer(root string) (string, error) {
	settingsSrv.once.Do(func() {
		client := config.ClientDir(root)
		store, err := modlib.New(modlib.DefaultDir(root), client, root)
		if err != nil {
			settingsSrv.err = err
			return
		}
		ln, err := net.Listen("tcp", "127.0.0.1:0")
		if err != nil {
			settingsSrv.err = fmt.Errorf("监听本机端口失败：%w", err)
			return
		}
		srv := &http.Server{Handler: store.SettingsHandler()}
		go func() { _ = srv.Serve(ln) }()
		settingsSrv.url = "http://" + ln.Addr().String()
	})
	return settingsSrv.url, settingsSrv.err
}

// openInBrowser 用系统默认浏览器打开一个 URL。
//
// rundll32 url.dll,FileProtocolHandler 是 Windows 上最稳的"交给默认浏览器"入口：
// 不挑 exe 关联、不弹控制台（rundll32 是 GUI 子系统程序）。
func openInBrowser(url string) error {
	// 不隐藏：rundll32 是 GUI 子系统程序，不会分配控制台。
	return exec.Command("rundll32", "url.dll,FileProtocolHandler", url).Start()
}
