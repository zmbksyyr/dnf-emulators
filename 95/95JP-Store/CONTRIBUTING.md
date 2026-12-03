# 一起修复服务端

## 提交一个可复现的问题

每个问题请写明客户端与 PVF 版本、发生模块、预期行为、实际行为、复现步骤和人数。涉及组队、跨频道或团本时，附上队长／队员视角、角色所处阶段和事件先后顺序。日志或抓包先删除账号、IP、令牌等个人与管理信息，再以最小片段提交。

## 分工与分支

从默认分支拉取最新代码，每人创建独立分支，例如 `fix/fiendwar-return`、`fix/party-relay`。一个提交或合并请求集中解决一个问题，先说明触发条件、变化后的行为和验证结果。涉及持久化变更时，同时说明旧库升级、回滚范围和数据一致性。建议通过合并请求由另一人检查后合并。

## 构建

在仓库根目录执行：

```powershell
dotnet build ServerS5A9.slnx -c Release
dotnet run --project Tools/ArchitectureCheck/ArchitectureCheck.csproj -c Release --no-build
dotnet ./Server/DfoServer/bin/Release/net10.0/DfoServer.dll --help
```

分层分析器由项目引用自动加载。`ArchitectureCheck` 是编译时工具，`PvfLib` 是主项目的源码依赖，两个目录都必须保留。网页、SQL、Resources 和 SelfTests/Fixtures 中的文件也是构建输入。

## 验证

无实际 PVF 的核心自测入口：

```powershell
dotnet ./Server/DfoServer/bin/Release/net10.0/DfoServer.dll --selftest-core
```

核心自测覆盖大量模块，可能建立临时数据库、启动回环 HTTP 服务或测试子进程。输出 `SKIP` 的资源项未被验证；已有失败应按 `docs/VALIDATION.md` 对照记录。失败时先比较未修改版本与修改版本在同环境下的首个错误，避免无关改动扩散。

查看 TCP 测试注册表（只列出，不执行）：

```powershell
dotnet ./Server/DfoServer/bin/Release/net10.0/DfoServer.dll --selftest-tcp-list-json
```

有匹配 PVF 后，在仓库根目录执行以下示例：

```powershell
$pvf = (Resolve-Path 'D:\game-resources\Script.pvf').Path
dotnet ./Server/DfoServer/bin/Release/net10.0/DfoServer.dll --pvf-path $pvf --selftest-tcp fiendwar-board-rules,fiendwar-recovery
```

运行参数必须放在测试命令前；所有外部资源路径优先使用绝对路径。完整资源自测入口是 `--pvf-path <绝对路径> --selftest`，具体 TCP 组从注册表选择。不要把全套执行当作每个小改动的唯一验收；先选择与改动有关的组，再按需要扩展。资源、TCP 回归和完整 Boss 实机流程属于不同验证范围。

打包来源目录内的旧外置验证器依赖原开发机的绝对路径和冻结运行环境，本仓库没有复制它们。旧验证结果仅作版本背景，不能当作在你电脑上重新执行的结果。

## 合并前核对

- 编译成功；相关用例结果、失败与跳过如实填写。
- 修复协议行为时，检查封包顺序、队长／队员和退出／断线分支。
- 处理数据时，使用合成或专用测试库，说明事务边界与重启后的行为。
- 保留现有版权和来源声明；上游许可证补齐情况见 `THIRD-PARTY.md`。
- `git status` 确认只包含源码、必要资源与文档。数据库、PVF、证书、日志、抓包、构建输出和管理凭据留在本机。

部署由负责运维的人另行执行。本包没有自动部署动作，合并代码本身不会更新运行中的正式服。
