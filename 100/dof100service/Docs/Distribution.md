# 构建与分发程序

Git源码分发包含代码、文档、入口和三个配套资源，不包含Script.pvf。PUBLISH.bat另生成Windows x64自包含Host程序目录，目标Windows机器无需.NET Runtime，但构建机器需SDK和NuGet访问，并需要本地已补齐匹配PVF。顶层许可待定，当前输出仅为待发布候选。

```powershell
.\构建Release.bat
# 自动化调用（不暂停窗口）：
.\Tool\Commands\PUBLISH.bat
```

一键入口经 `Tool/Build-Release.ps1` 冻结当前源码（包含未提交的源码修改），复用 `Publish-Original.ps1` 在独立 Git worktree 构建。默认输出 `dist/Server100-win-x64-时间戳/`、同名 `.zip` 和 `.zip.sha256`；`-Output 'dist/自定义名称'` 可指定仓库 dist 内尚不存在的目录。已有目录或归档拒绝覆盖，失败不替换旧发布包。成功/失败日志和源码快照留在 `Work/ReleaseBuilds/<id>/`，临时检出在结束时移除。不会覆盖 `Server/artifacts`，不启动或停止现有游戏及服务端，也不执行开发测试。

发布包是独立服务端，不包含客户端、启动器或资源兼容工具。它复用本地 `Server/Data/Pvf/Script.pvf` 及三个 Git 配套资源；个人 `config/local.json`、运行数据和抓包不进入源码快照或发布包。当前源码未提交时，发布清单保留 `SourceDirty` 与实际源码摘要，不能只用 HEAD 当作完整产物身份。

分发时提供完整ZIP，不能只拿EXE；config/local.json和runtime不会从源码运行目录复制。当前本地发布工具仍先核对清单列出的四个运行输入，再随Data目录复制到发布输出，包含用户自行提供的Script.pvf；`IncludedInGit=false` 只限定Git跟踪，不改变本地程序包复制行为。按输出README使用start-server.bat、stop-server.bat、capture-start.bat。

本地程序包与 `git archive` 源码ZIP的资源范围不同：后者不含PVF，运行或发布前按[Setup](Setup.md)自行提供并校验。此前四资源交接包属于历史范围，本次Git调整未更改那些包。

源码与程序目录的相对路径根不同：源码以Server，程序包以发布目录。发布配置使用服务端自己的Data/channel_info.etc与Data/Pvf目录。生成的init-config.bat创建本机配置，其他资源位置再修改。程序机器不要求游戏客户端或启动器；不要把个人local.json、玩家数据或清单以外的资源混入输出。

发布后先在独立目录验证实际启动、停止、数据库和端口，再配置匹配客户端验UI。当前程序没有--help/--version快捷运行入口；运行方法由README说明，使用已有--root/--request-stop等参数。其他平台未做本轮运行验收。

发布目录保留第三方许可和依赖metadata；源码来源/整仓许可状态见LICENSE_STATUS与THIRD_PARTY_NOTICES。PUBLISH成功不等于已推送、部署、UI通过或授权完成。正式发布应附实际被测提交与DLL哈希，源码后续变化重新生成测试身份。
