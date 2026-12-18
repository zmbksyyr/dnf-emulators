# RSFeatures 开发与接手说明

## 1. 交付目的与实现边界

这是给 AI / 研发接手的源码和必要数据集合，不是安装包。C++ 工程构建 RS.dll；配套 C# 服务端以新文件和补丁交付，未包含完整宿主、服务端项目和运行载荷。下述链路来自本次读取的实际源码与 patch，不以历史回执代替现状。

| 功能 | 真实实现 | 关键位置 / 符号 |
| --- | --- | --- |
| 账号统计 | 今日/本周/累计、账号/角色切换；串行查询、请求合并、1100ms 完成后冷却、过期结果丢弃；展示角色、装备、疲劳、金币与来源等服务端数据 | [features.cpp](src/features.cpp)：QueryStats、PumpStatsQuery、ApplyStatsResult、QueryThread；[统计仓储](server/new/Server/DfoServer/Persistence/CharacterRepository.AccountStats.cs)：AddAccountStat、ReadAccountStats |
| 每日活跃度 | 从服务端读任务/奖励目录与进度；8 任务、3 奖励档；领取请求含角色/日期/目录指纹/owner generation/nonce；服务端事务发邮件并幂等 | features.cpp：ParseActivityResponse、ApplyActivityResult、QueryThread；[ActivenessService](server/new/Server/DfoServer/Game/Activity/ActivenessService.cs)、[Activity 仓储](server/new/Server/DfoServer/Persistence/CharacterRepository.Activity.cs) |
| 按键连发 | 键位与频率配置写入 RSFeatures 目录；生成宿主 AutoFire.ini，优先加载同目录 AutoFire.dll 并调用 ClientPatchPluginInit；失败时有 RepeatThread 本地回退 | features.cpp：LoadKeyboardConfig、SaveKeyboardConfig、WriteAutoFireConfig、LoadAutoFirePlugin、RepeatThread；[键位 ID](src/keyboard_ids.h) |

连发并非服务端功能。当前工程保留旧导出 Run（RS.cpp 中空实现），实际启动来自 DllMain → RSFeaturesStartAsync，不应误将空导出判为三个功能未实现。

## 2. 客户端端到端链路

`dllmain.cpp / DllMain` → `RSFeaturesStartAsync` 初始化锁/队列 → `InitThread` 校验 EXE 与 95JP 文件摘要 → `PatchImports` → `BindGameNative` → 复制宿主窗口类 → `MountPanel` 挂载三份磁盘面板 → `ReservePanels` / `RegisterFactory` → 键盘配置和 AutoFire → `InstallHooks` → ControllerThread / QueryThread。

- 三份主面板磁盘路径是游戏根 `RSFeatures/Keyboard.xui`、`Stats.xui`、`Activity.xui`，虚拟路径为 `ui/rs-features/*.xui`；第四份 `HudBar.xui` 作为磁盘兼容数据保留，而初始化代码注释与行为将 HUD 条交给 PVF 的 `ui/hud/rsfeatures_hudbar.xui` 加载。
- `BindGameNative` 对已加载的 `95JP.dll` 解析 `ClientPatchGetGameNativeApi`，请求 version=1，使用 mount/unmount、窗口 ID 预留、factory、通知等回调；具体结构见 features.cpp 的 GameNativeApi。
- HUD 的统计/活跃度/连发入口 ID 是 65001/65002/65003。`BindNativeHudEntryEvents` / `NativeHudEntryHandler`、`BindNativeMenuEntryEvents` 将点击交给 TogglePanel；隐藏探针 ID5099 用来判断游戏 HUD 存在。资源中有探针不等于安装器一定插入：安装器 Merge 只补 65001—65003，接入时必须核对目标 HUD 对探针的支持。
- `PatchImports` 包装 connect / send / closesocket，`ObserveConnect` 和 `ObserveSend` 获取 native endpoint 与会话信息；`NativeQuery` 在工作线程另建 TCP 连接发 native frame，不在 UI 线程等待。结果用消息派发回 UI。不是任意 HTTP 接口。
- 统计：`ASQ1 + period + scope`（6 字节）→ route `0x31545341`（AST1）→ ASR1 UTF-8 文本 → ApplyStatsResult / RenderStats。
- 活跃度目录：ACQ1（8 字节）→ route `0x31505041`（APP1）→ ACP1 文本；状态/领取 APQ2（48 字节）→ APS2（184 字节，version=2）→ nonce 等一致性检查 → 面板刷新。领取成功另有邮件通知。
- `ReopenPanel` 按真实注册状态重建窗口，避免分辨率变化时用旧 open 缓存把已关闭面板重新打开。隔离用例只验证这段逻辑，不证明所有分辨率视觉正确。

## 3. 精确模块依赖与地址含义

| 模块 | SHA256 | 约束 |
| --- | --- | --- |
| ARAD.exe | `26C0E1DB8A0F9BE569C116AD4BEC6419B075126C9DC68DF0BD17DD5185AF037F` | InitThread 强制校验；不随交付附带 |
| 95JP.dll | `8186FA30479B45E9BDD7D9FF7D56D7B63FFCDE9655C1EC521F6004C9AB5D590D` | InitThread 强制校验；导出 GameNative API；不附带 |
| AutoFire.dll | `c184fbfa28183a915b6d4280ec1a781b97c807bc3804f794dc7079eaed7c1c23` | 历史载荷身份，不是当前 LoadAutoFirePlugin 的强制摘要校验；不附带 |

features.cpp 将 ARAD 地址经 `Arad(address)` 按 image base `0x400000` 重定位，不能把所有数值当 RVA。示例：manager `0x62EF53C`、open `0x36DB2F0`、close `0x36D5AD0`、lookup `0x2DE6310`。95JP 的 `Jp(offset)` 使用相对偏移，例如 buildWindow `0x68730`、setText `0x9F520`、classObject `0x5E4280`、classHandler `0xF3F50`。还涉及 vtable、类副本长度 `0x180` 和具体对象字段；接口能解析不代表对象布局兼容。换 EXE/宿主时须重新取证、适配与实机验收，不能只改哈希。

[host-reference](host-reference/README.md) 是宿主/GameNative/AutoFire 的参考源码，不承诺构建出上述精确宿主 SHA；缺少完整工程与精确源码映射属于已知限制。

## 4. C# 服务端接入、数据库与回包

服务端基准提交为 `410b7ecca1618eb65425bee5f7f53b8b0895ab7e`，涉及文件列表在 [base.json](server/base.json)。先将 [new/](server/new/) 的 9 个新增文件按相对路径审查合并，再审查 [integration.patch](server/integration.patch)；不是只复制 partial 类即可生效。

1. patch 给 NativeChannel 构造器接入 `CharacterRepository` 与 `ActivenessService`；native frame 按 AST1 / APP1 route 分流至 RunAccountStatsAsync / RunActivityAsync。会话 association 必须已注册，状态/领取通过 CommandGate 和 owner.Execute 串行化，再检验 selected character / owner generation。
2. `RunAccountStatsAsync` 校验 kind、6 字节 ASQ1、period/scope，服务端 1000ms 限流；调用 ReadAccountStats，`NativeFrame.Build` 携 association 与 route，UTF-8 ASR1 文本回连接。
3. `RunActivityAsync` 先处理无玩家状态的 ACQ1 目录；APQ2 校验保留位、nonce、身份、领取档位等。ActivenessService 读目录与仓储，Encode 生成 184 字节 APS2；写连接后若领取成功，经 Notify / MAILBOX_ALARM 提示邮件。
4. 迁移 221 建 `account_stats_daily` / `account_stats_receipts`；迁移 222 建 `character_daily_activity`，随后 idempotent AddColumn 补 progress_1—8；game_schema.sql 同步。接收仓库可能已有这些迁移，必须先查重并为该分支安排不冲突的迁移号，不能重复执行或覆盖其他迁移。
5. AddAccountStat 使用已有 SQLite 资产/掉落/疲劳/结算事务写入，event_id 去重；金币收入/支出、掉落品质、深渊、副本/团本等事件由 patch 的权威业务调用点记录，不接受客户端自行上报统计。统计日按 UTC+8 的 06:00 边界计算。
6. ApplyActiveness / ApplyActivenessClear 同事务推进任务；ClaimActiveness 校验 day、fingerprint、generation 和角色归属，claimed bit 与 MailboxDelivery 同写入事务，重复领取返回 Replayed 而不是重复发奖。奖励物品经 ItemCatalog、堆叠和邮件附件上限校验，不得伪造不存在的道具。
7. ServerRuntime 创建服务并读 `config/activeness.json`；任务/奖励示例字段和校验见 [ActivenessConfig.cs](server/new/Server/DfoServer/Game/Activity/ActivenessConfig.cs)。`SelfTestRunner` 挂接 AccountStatsTests.Run / ActivenessTests.Run。本交付没有完整 .csproj 与依赖环境，未执行 C# 构建/自测；需在接收的完整 C# 工程按其原有命令运行，不虚构独立 dotnet 命令。

## 5. PVF / NPK 接入

唯一 overlay 为 [resources/pvf-overlay/](resources/pvf-overlay/)，7 份 XUI。整理时已用最终运行版本逐文件覆盖旧研发参考；无第二套 overlay。完整 hud.xui / hud2.xui / mainmenuwindowver2.xui 只作语义合并参考，不能整文件覆盖目标其他功能。

- 两套 HUD 根 CONTROL 按 ID65001/65002/65003 插入或比对，冲突立即停止；菜单保留原结构并查重，不盲插第二套入口。
- 四份磁盘 XUI 与 PVF 功能面板按真实虚拟路径/磁盘路径分别检查，不能互相视为已安装。
- 两份新增 NPK 保留在 resources/client/ImagePacks2，映射见 [npk-map.json](resources/npk-map.json)。同名异内容需按内部 IMG 路径/帧语义合并；目标已有 WindowCommon、keyoption、ActionPointSystem、HUD、privilege 等依赖 NPK 不附带。
- `resources/resource-map.json` 已按最终 overlay 重建；`pvf-additions.json` 是目标 HUD 添加节点描述；verification/resource-map.json 是历史完整安装环境的 IMG 帧检查，不等于交付包含其中所有 NPK。
- 不新增 `.stk` / `.equ` 等物品，故无需 `.lst` 新增登记。详细步骤及冲突策略见 [PVF与NPK接入.md](PVF与NPK接入.md)。

## 6. 本机构建与回归

依赖：Windows、VS2022 C++ 桌面工具链（v143、MSBuild、Windows SDK）、Python 3（脚本用 pathlib/re/subprocess 等标准库，不需 pip 包）。根目录执行：

```bat
build.cmd
tests\verify.cmd
```

build.cmd 用 vswhere 找 MSBuild，构建 `src/RS.vcxproj /p:Configuration=Release /p:Platform=Win32 /m:1`，输出 `build/bin/RS.dll`。verify.cmd 依次由 Python 生成真实函数 harness，再用 VS2022 x86 cl `/std:c++17 /EHsc /W3` 编译并执行：统计调度、resize、HUD/菜单绑定。测试没有加载游戏或连接服务端。

安装器只按需编译参考源码：`installer\build-installer.cmd`。要求可用的 .NET Framework 2.0 编译器（安装 .NET 3.5 功能后视系统情况提供）；输出 `build/installer/RSFeaturesSetup.exe`，不纳入 ZIP，不会运行安装动作。完整载荷和外置 CLI 的契约见 [installer/README.md](installer/README.md)。

## 7. 为什么不能当 Go 90CN 插件

该客户端绑定 32 位 95JP ARAD 的精确摘要、固定地址/对象布局和专有 GameNative API；配套服务端是 DfoServer 的 C# partial 类、SQLite 表/事务和 NativeChannel route。Go 90CN 不具备这些 C# 类型、迁移/邮件实现及已证明兼容的 native route。迁移需分别实现服务端权威事件/存储/会话/协议，再做匹配客户端适配；复制 DLL 或 C# 文件不构成接入。

## 8. 接手步骤与验收矩阵

先校验 MANIFEST → 读来源授权 → 用匹配模块身份核对接口/地址 → 在独立源码工作树构建与隔离回归 → 对完整 C# 接收工程审查并测试 patch / 迁移 → 在独立 PVF 候选语义合并与回读 → 经明确授权后做游戏内验收。当前任务只完成本地研发整理，不启动游戏、不部署、不发布。

| 项目 | 当前证据 | 尚需完成 |
| --- | --- | --- |
| C++ 源码/项目文件 | 本次构建和工程引用检查见 verification/developer-validation.json | 换工具链或代码后重跑 |
| 统计节流、resize、HUD 绑定 | 本次 tests/verify.cmd 隔离回归；历史 regression.txt 另存 | 真实 UI 的多分辨率/切页/超时交互 |
| 资源身份/链接 | MANIFEST 和本次 JSON、MD 链接、引用检查 | 目标现有资源冲突检查及 PVF CLI 深检 |
| 安装/回滚 | install-test.json、report.json 是历史回执，含人工冲突与幂等检查 | 当前授权组合的重组载荷验收；源码包本身不可安装 |
| C# 统计/活跃度 | 实际新增源码、patch、自测源码俱在 | 完整工程构建、自测、迁移回归、资产事务与协议联调 |
| 游戏内三个功能 | 当前整理未启动游戏；历史回执也标记未做本组合游戏验收 | 连发行为、统计真实性、任务进度/奖励幂等/邮件、多分辨率 |
| 宿主复现与授权 | 参考源码和历史模块摘要 | 当前宿主的完整工程/精确源码映射；内核再分发授权核实 |

已知不足集中在精确宿主可复现性、完整 C# 工程验证、当前组合的资源/协议联调及实机验收；构建成功和历史安装证据均不抹去这些缺口。
