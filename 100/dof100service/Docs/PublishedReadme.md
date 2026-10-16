# Windows x64 Release 使用说明

完整解压后保留 Serve100.Host.exe、DLL、原生依赖、ClientTools、config 和 Licenses。服务端和配套客户端启动工具均为自包含程序，不需要另装 .NET Runtime 或 SDK。游戏客户端需自行准备，与包内 PVF 保持匹配。

本页适用于本地PUBLISH工具生成的程序包。发布工具已经校验并复制四个运行输入到本程序目录：Data/channel_info.etc、Data/Pvf/Script.pvf、Data/Pvf/sk.dat和Data/Pvf/Client100Profile.json。PVF来自构建机器自行提供的匹配原始文件，profile用于封装读取；清单见Data/resource-manifest.json。这种完整程序包无需再补资源。Git仓库及Git源码ZIP仅提供另外三个资源，不提供PVF；清单的IncludedInGit标记说明Git范围，不改变本地程序包内容。

双击“一键启动.bat”。首次运行会提示选择完整客户端目录（包含 DNF.exe），检查通过后保存到本包 config/client.local.json；后续直接双击即可启动服务端和游戏。已保存目录失效时会重新提示选择。启动器要求管理员权限，出现系统提示时选择允许。服务端配置首次自动创建，已有 config/local.json 保留。

需要更换客户端时运行 `一键启动.bat -SelectClient`，也可传入 `-ClientDirectory "D:\游戏\DNF100"`。`-CheckOnly` 仅检查并保存目录，不启动游戏或服务端。取消选择或兼容检查失败不会替换原保存目录。

再次启动前请先退出游戏。一键启动会等待本包上一次服务端正常关闭、启动当前服务端并核对就绪身份后，再启动客户端；不会结束其他目录的同名进程。启动失败查看 runtime/logs 和 runtime/client-launch/runtime/logs。客户端启动失败或取消管理员提示时服务端仍运行，可以重试或执行 stop-server.bat。

仅运行服务端时使用 start-server.bat，独立监听本机频道 7001、游戏 10019；无需选择或安装客户端。init-config.bat 可用于提前生成服务端配置。默认相对路径以本程序目录为根。

当前匹配启动器和业务入口只支持已验收的本机地址，未宣称已适配远端。客户端启动器要求管理员权限，与服务端运行分开处理。

退出游戏后运行 stop-server.bat 关闭服务端；前台独立服务端也可按 Ctrl+C。Release 不附带抓包入口和抓包查看工具，不打开抓包窗口。服务端内部诊断日志仍保留在 runtime/logs，数据为 runtime/data/next-local.db，就绪记录为 runtime/next-ready.json。

当前没有--help/--version；普通运行只验证自己的配置和必要资源，不调用固定客户端研究预检。正常停服后备份数据，不只复制单个EXE，不要混入配套清单以外的profile、玩家数据库或完整抓包。

顶层许可PENDING，保留第三方许可。实际玩法与UI范围以各项收据为准，生成程序不代表全部玩法已完成。
