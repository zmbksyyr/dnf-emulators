# Windows x64独立服务端程序

完整保留Serve100.Host.exe、DLL、原生依赖、config和Licenses。自包含程序不要求另装.NET Runtime，也不要求安装游戏客户端或客户端启动器。

本页适用于本地PUBLISH工具生成的程序包。发布工具已经校验并复制四个运行输入到本程序目录：Data/channel_info.etc、Data/Pvf/Script.pvf、Data/Pvf/sk.dat和Data/Pvf/Client100Profile.json。PVF来自构建机器自行提供的匹配原始文件，profile用于封装读取；清单见Data/resource-manifest.json。这种完整程序包无需再补资源。Git仓库及Git源码ZIP仅提供另外三个资源，不提供PVF；清单的IncludedInGit标记说明Git范围，不改变本地程序包内容。

运行init-config.bat生成config/local.json，已有配置保留。默认相对路径以本程序目录为根，资源另放时修改配置的三个路径，不填写客户端位置。

先运行start-server.bat，等待ResourceReady及FoundationReady；服务端独立监听本机频道7001、游戏10019。再在客户端自己的目录运行配套START_CLIENT.bat，详见源码仓库ClientTools与Docs/ClientStartup.md。客户端机器不需要服务端源码或DLL，服务端机器不需要DNF.exe。

当前匹配启动器和业务入口只支持已验收的本机地址，未宣称已适配远端。客户端启动器要求管理员权限，与服务端运行分开处理。

停止用stop-server.bat或前台Ctrl+C。capture-start.bat启动同一应用层帧记录模式。日志runtime/logs/frames.jsonl，数据runtime/data/next-local.db，就绪runtime/next-ready.json。

当前没有--help/--version；普通运行只验证自己的配置和必要资源，不调用固定客户端研究预检。正常停服后备份数据，不只复制单个EXE，不要混入配套清单以外的profile、玩家数据库或完整抓包。

顶层许可PENDING，保留第三方许可。实际玩法与UI范围以各项收据为准，生成程序不代表全部玩法已完成。
