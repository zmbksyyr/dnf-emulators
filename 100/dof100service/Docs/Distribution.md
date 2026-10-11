# 构建与分发程序

源码上传集合包含代码、文档和入口。PUBLISH.bat另生成Windows x64自包含Host程序目录，目标Windows机器无需.NET Runtime，但构建机器需SDK和NuGet访问。顶层许可待定，当前输出仅为待发布候选。

```powershell
.\Tool\Commands\PUBLISH.bat
```

默认创建新的dist/win-x64-时间目录，已有目录不覆盖。整个目录复制，不能只拿EXE；config/local.json和runtime不会从源码运行目录复制。本次清单列出的四个运行资源会先核对，再随Data目录复制到发布输出；按输出README使用start-server.bat、stop-server.bat、capture-start.bat。

源码与程序目录的相对路径根不同：源码以Server/Next，程序包以发布目录。发布配置使用服务端自己的Data/channel_info.etc与Data/Pvf目录。生成的init-config.bat创建本机配置，其他资源位置再修改。程序机器不要求游戏客户端或启动器；不要把个人local.json、玩家数据或清单以外的资源混入输出。

发布后先在独立目录验证实际启动、停止、数据库和端口，再配置匹配客户端验UI。当前程序没有--help/--version快捷运行入口；运行方法由README说明，使用已有--root/--request-stop等参数。其他平台未做本轮运行验收。

发布目录保留第三方许可和依赖metadata；源码来源/整仓许可状态见LICENSE_STATUS与THIRD_PARTY_NOTICES。PUBLISH成功不等于已推送、部署、UI通过或授权完成。正式发布应附实际被测提交与DLL哈希，源码后续变化重新生成测试身份。
