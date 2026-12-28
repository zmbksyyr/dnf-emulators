星空登录器 V34
原客户端内通过“启动游戏.lnk”打开。更换大区后单击确定，自动保存到 2.0登录器/Config/launcher.json，保留频道端口。登录时可选择记住账号，不保存密码。注册使用当前 IP 的 5052 端口。沿用原服认证方式，请使用独立的游戏密码。
发布时更新 2.0登录器/dnf_launcher.exe，并将验证过的 AutoFireOn.bin、AutoFireOff.bin 随附在同目录的 PluginProfiles 子目录。不要单独移走 DnfBridge.dll、V34Boost 和其余游戏文件。需要 Microsoft Edge WebView2 Runtime。公告及轮播为内置素材，未配置的站外入口仅提示。更换活动内容需改 web/index.html 后重新发布。
构建命令为 dotnet publish -c Release -o ../StarRelease，使用 .NET 10 SDK。仅投放 dnf_launcher.exe。不要将测试目录、账号配置或日志打包给玩家。
登录后进程记录见 2.0登录器/Logs/star.log 及 launcher.log。退出码 0xC0000005 表示客户端访问冲突，不能只凭退出码确定崩溃模块。新版本不会自动反复重启游戏。
游戏启动前两秒采集模块名，十秒内如出现 0xC0000005，按当前进程的客户端日志在 Logs/star.log 中记录 startup-exception。unknown 表示没有采集到对应模块，不据此归因。

仓库只保存源码。请先在此目录执行 ./Import-Art.ps1 -Source <本地星空登录器源码目录>，从已有素材中校验并导入 app.ico 和 web 下的图片。请勿提交本地游戏资源。完成发布并安装到客户端后，在联机测试版目录运行 Sync-V34Boost.ps1 -Refresh。

自助服务可管理外置连发、DPS 统计、战斗力、装备切换、防止最小化和多开兼容。退出游戏后保存，下次启动生效。只改所选插件对应分区内的 Enabled，不覆盖玩家自定义快捷键。多开兼容不会移除登录器的重复启动限制。

外置连发以当前 100Plugins/100CNPlugins.dll 的实际版本判断是否加载。两个配置文件须与 PluginSettings.cs 中固定的 SHA256 匹配，文件缺失或用户自行更换 DLL 时该开关不可用。首次部署使用已验证的关闭版本，同时将 AutoFire.ini 的 General 下 Enabled 设为 0。启用外置版会恢复原有连发模块，可能复现启动崩溃。建议在游戏内的快捷键设置中开启普通攻击连发。
