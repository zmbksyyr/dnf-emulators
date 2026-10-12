# 放在客户端目录的启动工具

将本目录的START_CLIENT.bat、INIT_CLIENT_CONFIG.bat、Start-Client.ps1、Resource-Launcher.ps1、QuickTest-Plugin.ps1与client-launch.example.json复制到完整客户端根目录，即DNF.exe旁边。匹配的外部DNF100Launcher.exe及DNF100ResourceLauncher的exe、dll、deps.json、runtimeconfig.json四件套自行提供，放到客户端的LocalTools目录；这些二进制不在公开源码包中。资源兼容工具需要Windows x64 .NET10运行时。

直接双击START_CLIENT.bat即可；首次运行会自动生成仅供本机的client-launch.local.json，已有配置不会覆盖。默认启动器路径为LocalTools/DNF100Launcher.exe；若使用其他路径，修改配置中的Launcher。INIT_CLIENT_CONFIG.bat仅供需要提前编辑配置时使用，不是启动前置步骤。按顺序：

1. 在服务端机器运行服务端Tool/Commands/START_SERVER.bat，等FoundationReady。
2. 在客户端目录运行START_CLIENT.bat。

客户端工具不访问服务端源码、数据库、PVF路径或next-ready.json，不启动/停止服务端。启动时只探测频道TCP端口，并将既有匹配启动器需要的兼容配置写在客户端client-start目录，使用--server-verified跳过旧控制器。

独立客户端入口和仓库的一键启动均通过资源兼容工具委托上述匹配启动器。工具仅追踪本次新启动的匹配DNF后代，在原生入口签名匹配时将ImagePacks2和Music相对路径补为固定客户端绝对路径，避免工作目录变化后贴图重开失败，以及进出副本、回城或换房时音乐文件打开失败。音乐兼容核对fmodex64.dll完整路径和固定SHA256，覆盖ANSI与Unicode打开入口，保留原调用参数、实时IAT和LastError。贴图与音乐兼容均成功后才报告启动就绪，不修改资源或客户端磁盘文件。已有本项目游戏进程时拒绝附加，需先关闭游戏再从正常入口启动。启动成功只证明资源兼容安装完成，游戏内贴图和音乐切换仍由用户验收。

当前外部兼容启动器固定支持本机127.0.0.1:7001/10019；不能只改IP就声称已支持云端或局域网。远端部署需要另行实现并验证启动器地址、频道地址通知及相关服务端入口。当前分开启动的本机流程可独立使用。

匹配启动器SHA256为82726B29688FE82D2476EF68854F8984040D7EF34B87BC53849FBA04BEFC9D31，要求97,925,648字节版本DNF.exe及其完整配套文件。客户端自身版本检查在客户端执行，服务端启动不检查这些文件。启动器要求管理员权限；取消权限提示就不会启动游戏，服务端继续运行。

排查时在客户端终端执行：

```powershell
.\START_CLIENT.bat -CheckOnly
```

此命令只核对客户端配置、启动器、资源兼容四件套和三个匹配客户端文件的哈希，生成兼容配置，不启动游戏，不运行启动器，也不请求管理员权限。它不能证明游戏UI已进入。-PrepareOnly检查文件存在及两项启动工具版本并写兼容配置，不执行三个客户端文件的哈希检查。

兼容启动器日志在client-start/runtime/logs/client-launcher-latest.log；资源修复日志为同目录的texture-path-latest.log，成功分别记录NPK_ABSOLUTE_PATH_READY和MUSIC_ABSOLUTE_PATH_READY，写明PID和资源根目录；最终RESOURCE_STARTUP_READY要求两项均完成。一键启动的日志位于Server/runtime/client-launch/runtime/logs。包装脚本的连接或权限错误见终端及client-start/runtime/logs/start-client.log。直接双击失败时保留窗口；在终端带参数运行时返回非零退出码。

服务端Git仓库不提供PVF，运行前按[Setup](../Docs/Setup.md)自行提供匹配的原始Script.pvf作为本地只读输入并校验，两边仍应保持版本匹配；此工具没有两端整份PVF的联网哈希校验。本地PVF、客户端文件、LocalTools二进制、client-launch.local.json和client-start输出不提交公开仓库。

## 本地秒杀与移速测试插件

插件源码现由主仓库的 [Plugins/QuickTest100](../Plugins/QuickTest100/README.md) 统一管理；构建入口和编译器配置见该目录说明。源码目录与下面的本机运行包分别保存。

可选插件包放在服务端根目录的 `runtime/plugins/QuickTest100`，`current.json` 选择 `releases` 下的版本目录。每个版本包含原生 DLL、QuickTestLoader 四件套及记录五个文件 SHA256 的 `manifest.json`。这些本机二进制及日志不加入公开源码包。

服务端一键启动发现该插件包后，在客户端贴图、音乐修复就绪后自动加载。独立客户端入口可在 `client-launch.local.json` 增加 `QuickTestDirectory`，值为本机插件根目录的绝对路径；未配置时保持独立启动行为。`-CheckOnly` 与 `-PrepareOnly` 不加载插件。

插件自动加载后两项功能默认关闭：单独按 `Insert（Ins）` 切换当前及后续房间秒杀；单独按反引号键（键盘 Esc 下方、数字 1 左侧的键）切换移速，城镇 ×10、副本 ×3，再按恢复。原 `Ctrl+Home` 不再控制移速；按住不重复切换，游戏不在前台时不触发。

共享脚本 [QuickTest-Plugin.ps1](QuickTest-Plugin.ps1) 只选择本次资源启动记录中路径、PID、精确启动时间一致的游戏。加载器从服务端版本目录直接加载 DLL，不复制到客户端；重复加载、版本不匹配或身份变化均拒绝。自动加载器完成后退出，不保留后台轮询进程。插件失败会保留已经启动的游戏和服务端、返回非零启动结果，并记录错误；修复后重新启动客户端，不在同一进程盲目重试。

插件根目录 `Logs/autostart-*.json` 记录加载状态，版本目录的 `Logs/quicktest-loader-*.log` 记录原生安装返回码，`quicktest100-<PID>.log` 持续记录开关、场景倍率和错误。自动加载成功只证明插件安装完成，秒杀及移动效果由用户在游戏内验收。

双击服务端 [Tool/Commands/QUICKTEST_LOG.bat](../Tool/Commands/QUICKTEST_LOG.bat) 可实时查看当前游戏的插件日志。入口按自动加载记录核对游戏路径、PID 和启动时间；关闭窗口或按 Ctrl+C 只停止查看，不关闭插件。启动失败时查看上述 `autostart-*.json` 中的错误。

匹配的诊断版插件还在同一日志中记录 `[音频]` 状态变化，包括主窗口前后台、场景、配置音量和原生音频状态。复现失声时可直接分析该文件；这些只读诊断记录不代表声音故障已修复。
