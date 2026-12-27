星空登录器 V34
原客户端内通过“启动游戏.lnk”打开。更换大区后单击确定，自动保存到 2.0登录器/Config/launcher.json，保留频道端口。登录时可选择记住账号，不保存密码。注册使用当前 IP 的 5052 端口。沿用原服认证方式，请使用独立的游戏密码。
发布时只替换完整客户端 2.0登录器/dnf_launcher.exe。不要单独移走 DnfBridge.dll、V34Boost 和其余游戏文件。需要 Microsoft Edge WebView2 Runtime。公告及轮播为内置素材，未配置的站外入口仅提示。更换活动内容需改 web/index.html 后重新发布。
构建命令为 dotnet publish -c Release -o ../StarRelease，使用 .NET 10 SDK。仅投放 dnf_launcher.exe。不要将测试目录、账号配置或日志打包给玩家。
登录后进程记录见 2.0登录器/Logs/star.log 及 launcher.log。退出码 0xC0000005 表示客户端访问冲突，不能只凭退出码确定崩溃模块。新版本不会自动反复重启游戏。
游戏启动前两秒采集模块名，十秒内如出现 0xC0000005，按当前进程的客户端日志在 Logs/star.log 中记录 startup-exception。unknown 表示没有采集到对应模块，不据此归因。

仓库只保存源码。请先在此目录执行 ./Import-Art.ps1 -Source <本地星空登录器源码目录>，从已有素材中校验并导入 app.ico 和 web 下的图片。请勿提交本地游戏资源。完成发布并安装到客户端后，在联机测试版目录运行 Sync-V34Boost.ps1 -Refresh。
