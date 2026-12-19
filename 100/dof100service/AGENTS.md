# AI开发约定

S9A1 是主仓库：服务端在 `Server`（Host / Protocol / Game / Infrastructure / Tests 五项目），测试插件在 `Plugins/QuickTest100`。本文是 agent 入口，只写本仓库特有的执行约定；协作合同以 [CONTRIBUTING](CONTRIBUTING.md) 为唯一来源，细则在 `rules/` 和 `Docs/`，**按需读对应章节，不通读**。

## 效率优先

- 目标是尽快交付可用结果：复用已有证据定位 → 最小正确修复 → 先验证故障路径再覆盖必要调用方 → 交付。不重复分析同一结论、不重复已通过的检查。
- 正确性、玩家数据保护、单 owner 与事务合同、可回滚部署始终适用。小修复不扩大成平台、报告、清理或全仓库重构。
- 纯文档/规则改动只做静态检查，不构建、不重启服务端。

## 本项目操作约定

- 根目录 `BUILD.bat` 生成成品 `dist\`（DNF控制台.exe + Console\ + Server\），日常入口是 DNF控制台.exe（见 Console/README.md）；其他入口在 `Tool/Commands`。原登录器流程启动前先执行统一关闭；编译并启动不跑测试。
- 小修复由单个 agent 完成，确能缩短关键路径才开子任务。模型与推理强度按用户指定（本机约定 `gpt-6.1-sol` / `xhigh`）。
- **默认只改服务端**。改客户端、启动器或客户端资源前，必须先说明服务端证据不足的具体原因并取得用户同意。
- 可结束已核对完整路径、PID、启动时间及归属的本项目客户端/启动器/服务端进程；不处理其他目录的同名进程，不结束其他实例。
- 提交标题 `[模块名] 中文改动描述`，正文中文。修复并通过必要验证后自动本地 `git commit`，只提交本任务改动并报告提交号；推送、发布、合入、对外发消息须用户明确指令。
- 可按需建隔离 worktree，完成后按 [worktree 生命周期](CONTRIBUTING.md#worktree-生命周期与清理) 移除本任务的检出与临时构建副本；不清理其他进行中任务。不 reset/clean 未知内容。
- 不设存储量或进程数固定上限；清理、压缩和全局扫描不作为普通修复的前置步骤。

## 修复与验收分工

- 用户负责客户端和游戏内验收；agent 负责修复、构建和代码层自动验证，不自行操作客户端、不为此准备测试账号或测试服。
- 交付时写明代码验证结果和交给用户的游戏内验收项；未观察到的客户端行为不得报告为通过（未运行填 NOT_RUN，未观察 UI 填 NOT_OBSERVED，Sent ≠ 客户端成功）。

## 按改动范围读什么

| 改动涉及 | 读 |
|---|---|
| 首次进入 | [README](README.md)；每轮检查分支、基线、工作树，保留已有修改 |
| 一般修复 | [CONTRIBUTING](CONTRIBUTING.md)、[修复阅读指南](Docs/RepairGuide.md) 中适用章节 |
| `Server/src` 任意 C# | [分层与 owner](rules/layering-and-ownership.mdc)；锁/事务/定时/广播再读 [并发](Docs/ConcurrencyAndLatency.md) |
| 帧/字段/包序/opcode | [协议依据](rules/protocol-evidence.mdc)、[Protocol](Docs/Protocol.md) 及对应 Protocol 代码 |
| 持久化/owner/取消 | [Storage](Docs/Modules/Storage.md)、[Framework](Docs/Modules/Framework.md) |
| 资源/PVF/物品/钱包/奖励 | [资源与存储](rules/resources-and-storage.mdc)、[资产接入约束](Docs/AssetRules.md) |
| 副本命中/死亡/掉落/结算 | [副本事件约束](Docs/DungeonEventRules.md) |
| 离线改档/恢复数据库 | [离线维护与审计](Docs/OfflineMaintenance.md) |
| 诊断/抓包/关闭流程 | [Capture](Docs/Capture.md) |
| `.ps1` / `.bat` / Tool | [脚本编码与入口](rules/scripts-and-encoding.mdc) |
| 测试选择与新增 | [测试](rules/testing.mdc)、[Testing](Docs/Testing.md#新增修改与精简测试的约束) |
| 注释/笔记/文档归属 | [笔记与注释](rules/notes-and-comments.mdc)、[文档归属](Docs/README.md#文档归属与修改规则) |
| 较大新功能 | [FeatureTask](Docs/Templates/FeatureTask.md)；小修复只需简述目标、范围、验证、待验项 |

允许：已有功能修复、小扩展、客户端已有但服务端缺失的功能、有明确设计的新规则。新设计写明规则与客户端入口，不伪装成已证实原生行为。

## 客户端逆向

- 仅在现有证据不足以定位时使用本地 REA + Ghidra（入口 `E:\DNF\100\rea-runtime\REA.bat`，首次先读其 README）；同一文件哈希的已有结果直接复用。
- 记录目标 SHA-256、版本、基址与 VA/RVA；输出保留函数地址、原始字节、工具版本。伪代码和推断类型不等于源码或已证实协议，关键结论对照汇编、PVF、实际帧和日志，分别标明已证实/推断/待验。
- 伤害异常先查公式输入、装备成长、技能学习和属性同步，不凭显示数字改 PVF。
- 原始输出放仓库外（`rea-runtime\analysis`），正式结论写入对应模块/协议文档。工具失败时如实记录未覆盖范围。

## 交付

- 说明最终行为、修改文件、真实命令/结果、待验项和风险；简单修复简短报告。PR 用 [PR模板](Docs/Templates/PullRequest.md)，Issue/PR 模板改动后运行模板一致性检查（见 [CI](Docs/CI.md)）。不虚构 Issue/PR/CI 状态。
- 不用玩家库测试，不覆盖在线输出。顶层许可待定，保留 [THIRD_PARTY_NOTICES](THIRD_PARTY_NOTICES.md)。
