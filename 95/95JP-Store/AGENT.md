# AGENT.md — 部署、客户端安装与开玩指南

本文件供 AI Agent 或新成员按顺序执行，用于在本机或局域网部署 95 联机服务端、安装客户端并进入游戏。

- 仓库：https://github.com/skyhen/95JP-Store （私有，需管理员邀请）
- 服务端：C# / .NET 10 / SQLite
- 客户端资源：README 网盘 + GitHub Releases
- 参考：`README.md`、`CONTRIBUTING.md`、`docs/KNOWN_ISSUES.md`、`docs/VALIDATION.md`

## 0. 前置条件

| 项目 | 要求 |
| --- | --- |
| 操作系统 | Windows 10/11 x64，或 Linux x64 |
| .NET | 构建需 .NET 10 SDK；只运行服务端可装 .NET 10 Runtime |
| 磁盘 | 源码、运行目录与 PVF，建议预留 ≥ 5 GB |
| 网络 | 局域网或公网，按下文放行端口 |
| 游戏资源 | 匹配版本的 `Script.pvf`（Releases 提供） |
| 客户端 | 从 README 网盘下载，或使用群内整合包 |

## 1. 获取源码

```powershell
git clone https://github.com/skyhen/95JP-Store.git
cd 95JP-Store
```

私有仓库需要仓库管理员先邀请你的 GitHub 账号。

## 2. 构建服务端

```powershell
dotnet --version          # 确认是 10.x
dotnet build ServerS5A9.slnx -c Release
dotnet ./Server/DfoServer/bin/Release/net10.0/DfoServer.dll --help
```

- 首次还原需要可访问 NuGet；构建不需要 PVF 或玩家数据库。
- Linux 安装 .NET 10 SDK 后使用相同命令，路径分隔符换成 `/`。

## 3. 准备 PVF

1. 从 Releases（tag `20261203`）下载 PVF，二选一：
   - `Script_NoMod.pvf` = Script无魔改.pvf
   - `Script_Mod.pvf` = Script魔改.pvf
2. 重命名为 `Script.pvf`，放到服务端可读路径，例如 `D:\game-resources\Script.pvf`。
3. 记录 SHA256，确保客户端与服务端使用同一文件：

```powershell
Get-FileHash 'D:\game-resources\Script.pvf' -Algorithm SHA256
```

参考值（Release 说明中的完整值）：
- 无魔改：`A20E2D50A65138154A0914AD5C8B127DD39F246DC62F4F162D749B7ACB4696DF`
- 魔改：`217AD55FC82DF615EFCABD3B8AE93756180E5EBEE4E761581E0BD52194D8962D`

## 4. 启动服务端

### 4.1 本机单机验证

```powershell
$root = (Get-Location).Path
$pvf = (Resolve-Path 'D:\game-resources\Script.pvf').Path
$run = Join-Path $root ('runtime\' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $run -ErrorAction Stop | Out-Null
$dll = Join-Path $root 'Server\DfoServer\bin\Release\net10.0\DfoServer.dll'
$resources = Join-Path $root 'Server\DfoServer\Resources'
dotnet $dll --listen-ip 127.0.0.1 --server-ip 127.0.0.1 --public-address 127.0.0.1 --channel-port 15100 --game-port 15101 --native-port 15106 --channel-entry-port-base 15300 --party-relay On --party-relay-base-port 15200 --party-relay-pool 64 --gm-port 0 --gm-web-port 0 --registration-port 0 --recharge-web-port 15104 --pvf-path $pvf --resources-dir $resources --data-dir "$run\Data" --log-dir "$run\Logs" --file-logs On
```

### 4.2 局域网 / 公网联机

把 `--listen-ip`、`--server-ip`、`--public-address` 改为玩家可达的服务器 IPv4（示例 `192.168.1.10`）：

```powershell
$ip = '192.168.1.10'
$root = (Get-Location).Path
$pvf = 'D:\game-resources\Script.pvf'
$run = Join-Path $root ('runtime\' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $run -ErrorAction Stop | Out-Null
$dll = Join-Path $root 'Server\DfoServer\bin\Release\net10.0\DfoServer.dll'
$resources = Join-Path $root 'Server\DfoServer\Resources'
dotnet $dll --listen-ip $ip --server-ip $ip --public-address $ip --channel-port 15100 --game-port 15101 --native-port 15106 --channel-entry-port-base 15300 --party-relay On --party-relay-base-port 15200 --party-relay-pool 64 --gm-port 0 --gm-web-port 0 --registration-port 0 --recharge-web-port 0 --pvf-path $pvf --resources-dir $resources --data-dir "$run\Data" --log-dir "$run\Logs" --file-logs On
```

- 建议显式填写 `--listen-ip`；若省略且 `--server-ip` 非回环，服务端会监听 `0.0.0.0`。
- 每次启动使用新的 `runtime` 目录，避免旧 `stop.request` 阻止启动。
- 公网部署时在路由器/安全组做端口映射，`--public-address` 填玩家实际访问的公网 IP。

### 4.3 端口清单（按上文示例参数）

| 端口 | 用途 | 协议 |
| --- | --- | --- |
| 15100 | 频道服务 | TCP |
| 15101 | 游戏服务（主频道） | TCP |
| 15106 | Native 传输 | TCP |
| 15300 起 | 分类频道入口，按频道数连续分配（本服 `channel.txt` 共 45 个频道，约 15300–15343） | TCP |
| 15200–15263 | 组队/副本/竞技场 UDP 中转（base + pool 64） | UDP |
| 15104 | 客户端网页与充值（不需要可设 `0`） | TCP |
| 23102/23103 | GM（示例中关闭；未配 token 时仅本机） | TCP |

Windows 防火墙示例：

```powershell
New-NetFirewallRule -DisplayName "S5A9-TCP" -Direction Inbound -Protocol TCP -LocalPort 15100,15101,15106,15104,15200-15263,15300-15360 -Action Allow
New-NetFirewallRule -DisplayName "S5A9-UDP" -Direction Inbound -Protocol UDP -LocalPort 15200-15263 -Action Allow
```

Linux（ufw）示例：

```bash
sudo ufw allow 15100,15101,15106,15104/tcp
sudo ufw allow 15200:15263/tcp
sudo ufw allow 15200:15263/udp
sudo ufw allow 15300:15360/tcp
```

### 4.4 停止服务端

在另一个终端向本次运行的 `Logs/stop.request` 写入空白内容，或在控制台按 Ctrl+C，等待正常退出。

## 5. 验证服务端

```powershell
Get-NetTCPConnection -State Listen | Where-Object LocalPort -in 15100,15101,15106
```

- 可选核心自测（缺少 PVF 时个别检查会 `SKIP`，`SKIP` 不等于通过）：

```powershell
dotnet ./Server/DfoServer/bin/Release/net10.0/DfoServer.dll --selftest-core
```

- 已知边界与未完成项见 `docs/KNOWN_ISSUES.md`。

## 6. 客户端安装

### 6.1 下载

1. 从 README 的网盘链接下载客户端整合包并解压（提取码见 README）。
2. 从 Releases（tag `20261203`）下载与服务端配套的文件：
   - `Script_NoMod.pvf`（无魔改）或 `Script_Mod.pvf`（魔改）
   - `DNF95__h2_20261003.exe`
3. 校验文件：

```powershell
certutil -hashfile Script_NoMod.pvf SHA256
certutil -hashfile Script_Mod.pvf SHA256
certutil -hashfile DNF95__h2_20261003.exe SHA256
```

EXE 参考值：`F2B080DACE6011957F6081EDAC9DA3027BAFD04A2C0A971C729E8BFB9835D209`。

### 6.2 替换文件

1. 备份客户端根目录原有的 `Script.pvf` 和启动 EXE。
2. 将下载的 PVF 重命名为 `Script.pvf`，覆盖客户端根目录同名文件（与游戏 EXE 同级；若整合包放在其他目录，以原位置为准）。
3. 用下载的 EXE 替换客户端游戏 EXE；若启动器写死了旧 EXE 名，同步修改启动器配置。
4. 客户端放在非系统目录，避免写权限问题。

### 6.3 配置服务器地址

- 打开客户端自带启动器/登录器，把服务器地址改为服务端 `--public-address` 的 IP，端口与服务端参数一致（示例频道 15100、游戏 15101）。
- 本仓库不包含启动器项目。若整合包没有启动器，让 Agent 在客户端目录查找 `*.ini`、`*.json`、`*.xml`、`*.cfg` 中的服务器地址字段并修改；找不到时向仓库维护者索取配套启动器。
- 本机测试时地址填 `127.0.0.1`；局域网填服务器 LAN IP；公网填公网 IP。

### 6.4 注册与登录

- 服务端保留默认开发账号入口（见 `Server/DfoServer/Game/Auth/LoginCredentials.cs`）。
- 对外部署前必须修改或移除默认开发入口，并备份玩家数据。
- 登录后创建角色，进入城镇与地下城，确认组队功能正常。

## 7. 首次游玩检查清单

- [ ] 服务端进程运行中，15100/15101/15106 处于监听
- [ ] 防火墙/安全组已放行 TCP 15100、15101、15106、15104、15300–15360 与 UDP 15200–15263
- [ ] 服务端与客户端的 PVF、EXE 来自同一版本并已核对 SHA256
- [ ] 客户端启动器地址指向 `--public-address`
- [ ] 能登录、创建角色、进入城镇和地下城
- [ ] 双人组队进图正常（验证 UDP 中继端口）
- [ ] `Logs` 目录没有持续报错

## 8. 常见问题

| 现象 | 排查 |
| --- | --- |
| 客户端一直连接中 | IP/端口不对；防火墙未放行；`--public-address` 不是玩家可达地址 |
| 登录提示版本不一致 | EXE 与 PVF 不是同一版，核对 SHA256 |
| 服务端启动即退出 | 复用了旧运行目录的 `stop.request`，换新目录 |
| 组队/副本异常 | UDP 15200–15263 未放行，或 `--party-relay-base-port`/`--party-relay-pool` 与实际端口不符 |
| 分类频道进不去 | 15300 起的入口端口未放行，或频道数与固定端口范围不匹配 |
| 自测出现 `SKIP` | 缺少 PVF 或资源；`SKIP` 不能当作通过 |
| GM 页面打不开 | GM 端口默认 0 关闭；未配置 token 时仅本机可访问 |
| 客户端打不开/闪退 | 用管理员权限、检查杀毒拦截、确认 EXE 与 PVF 完整 |

## 9. 安全与合规

- 仅供自己人小范围研究与联机修复，不对外宣传、不公开开服、不售卖。
- 尊重底板来源：**95JP 全体开发组**（本仓库维护者同属该组）；PVF 修改参考：**王富贵**。
- 参考开源仓库：https://gitgud.io/licocon/servers5a9
- 不要将生产账号、令牌、玩家数据写回源码或提交到仓库。
- 公开或对外部署前，先处理源码中的默认开发登录入口。

## 10. Agent 执行清单

1. 确认 .NET 10 SDK、磁盘与网络条件。
2. 克隆仓库（私有需邀请），`dotnet build` 通过。
3. 从 Releases 下载 PVF 与 EXE，核对 SHA256。
4. 用新 `runtime` 目录启动服务端，确认端口监听与日志正常。
5. 安装客户端，替换 `Script.pvf` 与 EXE，配置启动器 IP。
6. 登录、创建角色、进图、组队完成验收；记录日志与结果。
