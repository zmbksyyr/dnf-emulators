# GM 工具（.NET 3.5 + Miniblink）—— 给智能体的项目说明

- **写代码前先看 [共用函数.md](共用函数.md)**：前端组件（GmUI）、页面工具（gmUtil / gmItem）、167 个后端接口、C# 公共方法都在里面。两处以上会用到的逻辑放公共模块，并在那里登记。
- 最近一次改动记录：[交接日志_服务器页SSH_20261208.md](交接日志_服务器页SSH_20261208.md)（服务器页 SSH / SFTP / tar 压缩传输）；再往前 [交接日志_版本号与PVF增量_20261208.md](交接日志_版本号与PVF增量_20261208.md)（更早的看其它 `交接日志*.md`）。
- **版本号**：`日期_序号`（如 `20261208_1`），在 `src/GmTool.Core/Utils/AppVersion.cs`。**每次发布到 dist 前**运行 `powershell -ExecutionPolicy Bypass -File devtools\bump_version.ps1` 再编译（同一天递增序号，换天从 _1 开始）。
- **正式服数据库在公网**：每条 SQL 多一个网络来回，常用操作要用 `DbService.TryQueryBatch` 合并查询，别一条一条查；`GMTOOL_TRACE=1` 能看每个接口查了几次库。

## 结构
- `src/GmTool.Host`：WinForms 宿主 + Miniblink（`node.dll`）；`src/GmTool.Core`：业务 Service + `GmApiDispatcher`（前端接口总表）；`src/GmTool.Tests`：单元测试。
- `frontend/`：Vue 3 免构建页面（无 Element Plus，界面组件在 `js/ui.js`）。**换行符每个文件不一样**（如 pages.js / util.js / LauncherService.cs 是 CRLF，app.js 和大多数 .cs 是 LF），改之前先看原文件，保持原样；别用 `sed -i`；Python 在 Windows 上用文本模式写会把 LF 改成 CRLF，要用二进制读写。
- `dist/GmTool/`：发布目录；`devtools/`：检查与冒烟自测工具。

## 编译与验证
- 编译：`"C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe" GmTool.sln /m /t:Build /p:Configuration=Release /p:Platform=x86`
- **不要运行 `build_net35.bat`**：它第一步 `taskkill /IM GmTool.exe`，会杀掉用户正在用的同名进程。
- 单元测试：`src\GmTool.Tests\bin\Release\GmTool.Tests.exe`
- 前端检查：`node devtools\tplcheck.js frontend`（模板编译）、`node --check frontend\js\xxx.js`
- 真机冒烟：`powershell -ExecutionPolicy Bypass -File devtools\run_smoke.ps1 [-ConnectHost 测试库IP] [-Script devtools\smoke_interaction.js]`（自动用改名的副本 GmToolSmoke.exe，截图 + 耗时）。
- 测试只连虚拟机测试库 192.168.200.131，只做读取；不要连正式服。测试副本的 exe 名不能是 GmTool.exe / GmToolMinimal.exe。

## Miniblink（Blink 60）限制
- 不支持 `?.`、`??`、`flat()`、flex `gap`、`position: sticky`、JS 设置 CSS 变量；主题变量写在 `css/minimal.css`。
- F5 不重载页面，改前端要重启进程；表格行固定单行（虚拟滚动按行高算）。
- 服务端规则（炸角色 / 背包格子 / PVF 检测）以 `ServerItemRules.cs`（来自服务端源码）为准，不要凭经验猜。
