# 放在客户端目录的启动工具

将本目录的START_CLIENT.bat、INIT_CLIENT_CONFIG.bat、Start-Client.ps1与client-launch.example.json复制到完整客户端根目录，即DNF.exe旁边。匹配的外部DNF100Launcher.exe自行提供，默认放到客户端的LocalTools目录；它不在公开源码包中。

直接双击START_CLIENT.bat即可；首次运行会自动生成仅供本机的client-launch.local.json，已有配置不会覆盖。默认启动器路径为LocalTools/DNF100Launcher.exe；若使用其他路径，修改配置中的Launcher。INIT_CLIENT_CONFIG.bat仅供需要提前编辑配置时使用，不是启动前置步骤。按顺序：

1. 在服务端机器运行服务端Tool/Commands/START_SERVER.bat，等FoundationReady。
2. 在客户端目录运行START_CLIENT.bat。

客户端工具不访问服务端源码、数据库、PVF路径或next-ready.json，不启动/停止服务端。启动时只探测频道TCP端口，并将既有匹配启动器需要的兼容配置写在客户端client-start目录，使用--server-verified跳过旧控制器。

当前外部兼容启动器固定支持本机127.0.0.1:7001/10019；不能只改IP就声称已支持云端或局域网。远端部署需要另行实现并验证启动器地址、频道地址通知及相关服务端入口。当前分开启动的本机流程可独立使用。

匹配启动器SHA256为82726B29688FE82D2476EF68854F8984040D7EF34B87BC53849FBA04BEFC9D31，要求97,925,648字节版本DNF.exe及其完整配套文件。客户端自身版本检查在客户端执行，服务端启动不检查这些文件。启动器要求管理员权限；取消权限提示就不会启动游戏，服务端继续运行。

排查时在客户端终端执行：

```powershell
.\START_CLIENT.bat -CheckOnly
```

此命令只核对客户端配置、启动器和三个匹配文件的哈希，生成兼容配置，不启动游戏，不运行启动器，也不请求管理员权限。它不能证明游戏UI已进入。-PrepareOnly只检查文件存在/启动器并写兼容配置，不执行三个客户端文件的哈希检查。

兼容启动器日志在client-start/runtime/logs/client-launcher-latest.log；包装脚本的连接或权限错误见终端及client-start/runtime/logs/start-client.log。直接双击失败时保留窗口；在终端带参数运行时返回非零退出码。

服务端仓库已包含此次匹配客户端PVF的原样副本，两边仍应保持版本匹配；此工具没有两端整份PVF的联网哈希校验。客户端文件、LocalTools二进制、client-launch.local.json和client-start输出不提交公开仓库。
