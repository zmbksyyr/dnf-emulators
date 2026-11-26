# 启动器现状与链 C（ClientBridge）补丁说明

> 日期：2026-11-26。依据：调查线 2026-11-26 10:59 的修正结论 + 本次实测。
> 链 B（v15 代理启动器）不在此文档的改动范围：调查线证实它的
> BuildArguments 与 TCLS 内存字段已取自 instance.json 的
> server.channelListen，没有写死点，不要在 v15 上找写死点。

## 三条链现状（已证实）

| 链 | 启动器 | IP 写死点 | 状态 |
|---|---|---|---|
| A | S100Launcher（`src/S100Launcher/`，本仓库） | 参数串（旧 :88）+ 环境变量（旧 :96-97） | **已改**：见下，本次提交 |
| B | DNF100Launcher.exe v15（`clienttools_rar/ClientTools/Launcher/`） | 无（BuildArguments 与 TCLS 字段取自 instance.json server.channelListen） | 不动 |
| C | DNF100.Launcher.ClientBridge.dll（反编译 `~/workspace/user/files/DNF100.Launcher.ClientBridge.decompiled.cs`，1440 行） | 启动参数（:936）+ TCLS 尾部 IP/端口（:1096-1097） | **改不动**：无源码、缺 Core DLL，见下 |

## 链 A 改了什么（本次提交）

`src/S100Launcher/Program.cs`：

- 启动参数与环境变量不再写死，改从客户端目录下的
  `client-launch.local.json` 解析（`ServerAddress` / `ChannelPort` /
  可选 `Account`，DNFLogin 写这个文件）；账号优先取 `DNF_MID`
  环境变量（DNFLogin / Start-Client-mid.ps1 设），再取配置的
  `Account`，最后回落 `local`。
- 缺文件 / 字段 / 非法值时回落默认值 `127.0.0.1:7001` + `local`，
  行为与旧版完全一致（旧版启动参数串逐字节相同）。
- 启动客户端前对 `{host}:7001` 做一次 TCP 探活（3 秒超时）；
  不通则报错退出，不让客户端起进死频道。
- 新增 `--self-test-server-config [目录]`：只解析并打印配置
  （host/port/account/启动参数/环境变量/探活结果），不启动客户端，
  可在 Linux 上跑。验证：缺配置、云 IP+账号、DNF_MID 优先、
  非法 host 回落，四种场景全部通过（见提交说明）。
- 账号校验：1–64 字符（100CN 插件要求），超限回落 `local`。
- 其余流程不动（管理员清单、DNF.exe 存在检查、防重复启动、
  15 秒监视、退出码）。

密码不进链 A：S100Launcher 是无界面的控制台启动器，密码校验
仍在 DNFLogin 里走 5052 HTTP（DNFLogin-exe 已实现登录/注册，
本次不用改）。

## 链 C 要改什么（只做到纸面，编不出来）

文件：`DNF100.Launcher.ClientBridge.decompiled.cs`（仅有反编译，
无源码）。两处写死：

1. **:936 启动参数**：
   `OwnedClientProcess.Create(plan.GameExecutablePath, "99?127.0.0.1?7001", ...)`
   → 改成用配置的 host/port 拼串，例如
   `$"99?{host}?{port}"`（其余字段与现有串一致）。
2. **:1096-1097 TCLS 尾部**：
   `Offset(num2 + 4, Record(Wide("127.0.0.1")));`
   `Offset(num2 + 8, Record(U(7001u)));`
   → `TclsMapping.Build(uint mid)` 改成 `Build(uint mid, string host, ushort port)`，
   尾部改用传入的 host/port（`plan.Mid` 已在 :944 传给 LaunchRunner，
   host/port 应走同一条路，从 plan 或 request.Settings 来）。

**为什么编不出来（卡点，需用户提供）：**

- 反编译引用 `DNF100.Launcher.Core.Packages` /
  `DNF100.Launcher.Core.Runtime`（:21-22），`LaunchPlan` /
  `LaunchPlanFactory` / `ClientBridgeProtocol` / `RuntimeProtocol` /
  `ClientBridgeBootstrap` / `ClientBridgeStartRequest` 等全部是 Core
  程序集里的类型，反编译文件里一个都没有。
- `DNF100.Launcher.Core.dll` 在工作区、两个启动器 zip、
  clienttools_rar、S9A1、deepseek 树里都不存在；:923 还在运行时
  校验它必须与 Bridge 同目录。没有它，看不到
  instance.json `client.mid` → `plan.Mid` 的解析代码，也跑不起来桥。
- 另外：plan 上除 `Mid` / `GameExecutablePath` / `PackageRoot` /
  `Files` / `Roots` / `ProxyPath` 之外有没有服务端地址字段，
  从反编译看不到——补丁的 host/port 来源字段名要等 Core 到手才定。
- 不要二进制改 DLL：IP 是变长的，同长字符串替换做不到可配 IP；
  改 IL 没有源码对照，属猜测，按规矩不做。

## Mid 注入缺口（未解决，如实报）

- 链 B 根本不注入 Mid：`client.mid` 写进 instance.json 后没人读
  （LoadConfiguration 不读 client.mid，BuildArguments 不带 Mid，
  PatchTcls 没有 Mid，RegisterAccount 只记日志）。
- 要接通要么改 v15 让它读 client.mid 并注入，要么走链 C
  （ClientBridge 的 `TclsMapping.Build(mid)` 字段 2 就是 Mid），
  但链 C 被上面 Core 缺失卡住。
- Mid 走哪个包现有材料定不下来：S100 服务端全树 grep Mid
  零命中，根本没有 Mid 概念；op1314 最可能（游戏阶段第一个
  C2S 包，29B 全零，u32 Mid 放得下）但只是排除法，未证实。
- **需用户提供**：(1) 一次 ClientBridge 路径抓包（用 distinctive
  Mid 如 123456789，看 `15 CD 5B 07` 出现在哪个预登录包）；
  (2) `DNF100.Launcher.Core.dll`。

## 服务端侧缺口（不属启动器，但 DNFLogin 的密码登录依赖它）

FreshRoot 目前没有任何 HTTP 端点；DNFLogin 的
`POST {serverIp}:5052/api/auth/login|register` 在服务端加上
5052 鉴权端点之前都会失败。这是服务端 P1 的活，不在本次范围。
