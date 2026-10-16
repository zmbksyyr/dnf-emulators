# 构建与分发程序

Git源码分发包含代码、文档、入口和三个配套资源，不包含Script.pvf。PUBLISH.bat另生成Windows x64自包含Host程序目录，目标Windows机器无需.NET Runtime，但构建机器需SDK和NuGet访问，并需要本地已补齐匹配PVF。顶层许可待定，当前输出仅为待发布候选。

```powershell
.\构建Release.bat
# 自动化调用（不暂停窗口）：
.\Tool\Commands\PUBLISH.bat
```

一键入口经 `Tool/Build-Release.ps1` 冻结当前源码（包含未提交的源码修改），复用 `Publish-Original.ps1` 在独立 Git worktree 构建。默认输出 `dist/Server100-win-x64-时间戳/`、同名 `.zip` 和 `.zip.sha256`；`-Output 'dist/自定义名称'` 可指定仓库 dist 内尚不存在的目录。已有目录或归档拒绝覆盖，失败不替换旧发布包。成功/失败日志和源码快照留在 `Work/ReleaseBuilds/<id>/`，临时检出在结束时移除。不会覆盖 `Server/artifacts`，不启动或停止现有游戏及服务端，也不执行开发测试。

发布包包含独立服务端、自包含的成对客户端启动器与资源兼容工具，以及“一键启动.bat”；不包含游戏客户端、抓包入口或抓包查看工具。启动器先编译，实际 EXE 的 SHA256 编入资源兼容工具，两个工具均无需目标机器安装 .NET。它复用本地 `Server/Data/Pvf/Script.pvf` 及三个 Git 配套资源；个人配置、运行数据和抓包不进入源码快照或发布包。当前源码未提交时，发布清单保留 `SourceDirty` 与实际源码摘要，不能只用 HEAD 当作完整产物身份。

分发时提供完整ZIP，不能只拿EXE；config/local.json和runtime不会从源码运行目录复制。当前本地发布工具仍先核对清单列出的四个运行输入，再随Data目录复制到发布输出，包含用户自行提供的Script.pvf；`IncludedInGit=false` 只限定Git跟踪，不改变本地程序包复制行为。按输出README使用“一键启动.bat”启动两端，或使用start-server.bat、stop-server.bat独立启停服务端。

首次一键启动选择含 DNF.exe 的完整客户端目录，静态兼容检查通过后原子保存 config/client.local.json；路径失效重新选择，`-SelectClient` 主动更换，`-ClientDirectory` 显式指定，`-CheckOnly` 只检查和保存目录。启动时拒绝仍在运行的所选客户端，正常关闭本包上次服务端并等待退出，再核对新进程、启动时间、RunId、Host 路径/哈希和端口就绪，才调用配套客户端工具。客户端 UAC 取消或启动失败保留服务端供重试。Release 不打开抓包窗口，服务端内建诊断日志继续记录。真实客户端界面与游戏流程由用户验收。

本地程序包与 `git archive` 源码ZIP的资源范围不同：后者不含PVF，运行或发布前按[Setup](Setup.md)自行提供并校验。此前四资源交接包属于历史范围，本次Git调整未更改那些包。

源码与程序目录的相对路径根不同：源码以Server，程序包以发布目录。发布配置使用服务端自己的Data/channel_info.etc与Data/Pvf目录。生成的init-config.bat创建本机配置，其他资源位置再修改。程序机器不要求游戏客户端或启动器；不要把个人local.json、玩家数据或清单以外的资源混入输出。

发布后先在独立目录验证实际启动、停止、数据库和端口，再配置匹配客户端验UI。当前程序没有--help/--version快捷运行入口；运行方法由README说明，使用已有--root/--request-stop等参数。其他平台未做本轮运行验收。

启动编排专项可从仓库根使用 Windows PowerShell 5.1 执行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Tool\Test-ReleaseStartup.ps1`。该测试使用独立合成客户端文件和服务端进程，覆盖选择与取消、目录复用、并发启动拒绝、旧就绪记录拒绝、正常重启与启动失败，不启动真实游戏。发布后的真实工具另运行 `ClientTools/ResourceCompatibility/DNF100ResourceLauncher.exe --self-test`；`一键启动.bat -CheckOnly` 可核对真实客户端兼容性，但不代表游戏界面已验收。

发布目录保留第三方许可和依赖metadata；源码来源/整仓许可状态见LICENSE_STATUS与THIRD_PARTY_NOTICES。PUBLISH成功不等于已推送、部署、UI通过或授权完成。正式发布应附实际被测提交与DLL哈希，源码后续变化重新生成测试身份。
