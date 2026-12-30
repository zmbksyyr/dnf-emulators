# Retry Alley · 续关巷

> **巷口集合，关底见。**

续关巷是一个用 C# 和 .NET 10 编写的 2D 横版动作游戏服务端研究项目。仓库包含游戏服务端、Windows 启动器、GM 管理后台和 SQLite 存档模块。

**[🎮 加入 Discord 交流群](https://discord.gg/8SaMXwBT4A)** · 永久邀请 · [反馈问题](https://gitgud.io/yuanshenqd/retry-alley/-/work_items) · [合并请求](https://gitgud.io/yuanshenqd/retry-alley/-/merge_requests)

## 协作与交流

欢迎一起完善角色、背包、组队副本、战利品结算和管理工具。遇到问题时，请写明所用的提交号、客户端版本、复现步骤，以及预期和实际结果。附日志前请隐去账号、令牌和个人路径。

提交修复时，建议一次只改一个问题，并在合并请求里写清改动范围和验证方法。涉及存档格式时，请说明旧存档如何升级。

## 快速开始

仓库提供源码和构建依赖，**不含预编译运行包、游戏客户端、运行配置或玩家存档**。只想检查代码能否编译，可直接运行根目录的 `build.cmd` 和 `build_launcher.cmd`。要通过启动器在本机联调，请按下面的步骤生成配套目录。

### 1. 从源码发布

准备 Windows x64 和 [.NET 10 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)。首次构建需要联网还原依赖。在仓库根目录打开 PowerShell，运行以下命令。

```powershell
$project = Get-Item .\src\*.Server\*.Server.csproj
dotnet publish $project.FullName -c Release -o .\server
dotnet publish .\launcher_src\Launcher.csproj -c Release -o .\launcher
```

保留同级的 `server/` 和 `launcher/` 两个目录。启动器会从上一级目录查找服务端。请保留整个 `server/` 目录，包括 `Schema/`、`wwwroot/` 和依赖库。

### 2. 准备本机配置

自行准备有权使用且版本匹配的客户端。当前版本以 `56.2.17.0` 为基线，客户端目录应包含主程序、`Script.pvf` 和 `sk.dat`。

首次使用时，在 `server/` 下新建 `config/` 目录，将下面的示例保存为 `server/config/server.json`。把 `D:/Games/Client` 换成客户端实际所在的目录。已有配置请先备份，再按需合并。

```json
{
  "clientDirectory": "D:/Games/Client",
  "bindAddress": "127.0.0.2",
  "gameBindAddress": "127.0.0.2",
  "advertiseAddress": "127.0.0.2",
  "httpPort": 7000,
  "channelPort": 7001,
  "dataDirectory": "../data"
}
```

这份配置用于本机预检，只有本机可以连接。默认单频道使用游戏端口 `10011`。如果使用独立频道表，还需按 `serversFile` 指定的路径提供对应文件。

### 3. 预检与启动

在仓库根目录执行预检。它会检查地址、端口和客户端数据，可能生成缓存，但不会启动监听或迁移存档。

```powershell
$service = Get-Item .\server\*.Server.exe
& $service.FullName --config .\server\config\server.json --check
```

出现 `Error` 时先解决对应问题。示例配置出现回环地址警告是正常现象，表示仅限本机使用。若提示缺少频道脚本，服务端会采用内置的简化脚本，具体兼容性需结合客户端验证。

预检通过后，打开 `launcher/` 下的启动器，选择同一个客户端目录，启动本地服务。首次读取客户端数据并建立缓存可能需要几分钟。服务就绪后，可在本机打开 [GM 管理后台](http://127.0.0.2:7000/gm)。如果修改了 `httpPort`，请同步调整访问地址。

## 数据库与存档

服务端使用 SQLite，无需单独安装数据库服务。`dataDirectory` 相对于 `server.json` 所在目录解析，示例中的 `../data` 指向 `server/data/`。

首次正常启动进入存档初始化阶段时，服务端会新建主库、执行 `Schema/BootstrapSchema.sql`，再由代码完成后续迁移。无需手动导入 SQL。升级前请先停服，备份整个存档目录，保留主库及拍卖行等模块的独立数据。

## 常见问题

| 现象 | 先检查什么 |
| --- | --- |
| 启动器找不到服务端 | 确认 `launcher/` 与 `server/` 同级，并且服务端已完整发布。 |
| 提示缺少配置 | 发布命令不会生成 `server.json`，请检查文件名和 `server/config/` 目录。 |
| 预检显示 `Error pvf` | 核对 `clientDirectory` 是否直接指向含 `Script.pvf` 的客户端目录，并检查文件版本。 |
| 提示端口已占用 | 检查是否已有服务端进程，核对 HTTP、频道和游戏端口是否互相冲突。 |
| GM 页面打不开 | 确认服务已就绪、访问端口与配置一致，且 `server/wwwroot/gm/index.html` 存在。 |

## 项目结构

| 路径 | 用途 |
| --- | --- |
| [src/](src/) | 服务端主程序、游戏逻辑、数据持久化、协议与资源读取，包含 GM 页面和建库脚本 |
| [launcher_src/](launcher_src/) | WPF 启动器、本地服务管理与客户端目录选择 |
| [third_party/](third_party/) | 工程引用的第三方依赖库 |
| [build.cmd](build.cmd) | 编译服务端的 Release 版本 |
| [build_launcher.cmd](build_launcher.cmd) | 发布 Windows x64 自包含启动器 |
