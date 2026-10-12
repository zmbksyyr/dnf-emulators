# 协作开发指南

第一次编译或运行读[README](README.md)与[Setup](Docs/Setup.md)。开发者和AI按[AGENTS](AGENTS.md)、[RepairGuide](Docs/RepairGuide.md)选择所属模块，再读字节或保存相关文档。

## 第一次开始开发

确认当前分支和已有修改，按README准备Git/.NET10 SDK，执行BUILD.bat和TEST.bat --suite basic。基础检查不要求PVF；实际运行或full测试前按Setup自行提供匹配PVF，放到 `Server/Data/Pvf/Script.pvf` 并校验。其余三个配套资源随Git提供，所有运行资源保持只读；额外客户端或原始证据按Setup另行配置。打开Server/Serve100.Next.slnx可以编辑五项目。

首次追请求可看城镇移动：LocalEntryPackets读取35/623字段 → LocalEntryModule适配命令 → LocalEntryExecutor/LocalTownRoutes验证 → SqliteStateStore.LocalEntry保存 → GameSession发布结果。35/623当前没有通用成功回复，不能为了显示成功自行加ACK；具体边界见[Town](Docs/Modules/Town.md)。

## 任务与分支

采用Issue登记 → 范围及认领 → 任务分支/WIP PR → 验证和独立审阅 → 合入。Issue描述目标、触发、现状、依赖、复用及验收；PR描述最终行为、合同/数据影响和实际结果；模块文档维护最终事实。

允许已有功能修复、模块内小功能、客户端已有缺失功能及新设计；不要求先迁移整个模块。先查代码、功能表和相关Issue/PR，避免重复实现。任务使用[模板](Docs/Templates/FeatureTask.md)，较大功能分为可独立验收的子任务。

从目标仓库最新默认分支建立任务分支；默认分支名以实际仓库为准，不预设main/master。多人按模块与owner划分，公共接口、会话状态或表结构变更协调调用方和合入次序；不按“每人一个文件”代替业务边界。保留别人改动，未经授权不强推、重写历史或清理未知目录。

每个任务明确一位协调负责人；agent是执行者，不代替维护者的范围确认和独立审阅。共享能力由一个任务负责，其余任务声明依赖并复用，不并行创建第二套合同。范围扩大、负责人交接或依赖变化先更新任务说明；纯错别字、链接和文档整理可直接准备PR，不机械新建Issue。迁移编号与最终合入顺序按[Storage](Docs/Modules/Storage.md#当前结构与迁移边界)协调。

## 实现与验证

沿已有五项目、串行队列、prepared事务及诊断接入；数据/规则/协议职责见[Architecture](Docs/Architecture.md)。修复先保存失败证据，然后确认解析、允许/拒绝、共同不变量、保存、回复和消费者；不能用空成功包掩盖未实现。

请求、事务、长规划、广播与后台工作遵循[并发规范](Docs/ConcurrencyAndLatency.md)，物品、容器、钱包及奖励遵循[资产约束](Docs/AssetRules.md)。这些规范规定实现和验收边界，不表示相关玩法或性能目标已经完成；版本字段、概率、费用和资源语义仍需本版证据。

离线角色或存档变更遵循[维护与审计](Docs/OfflineMaintenance.md)，副本战斗及奖励接入遵循[事件约束](Docs/DungeonEventRules.md)。维护需先排他、备份并保存意图，提交后重读实际结果；副本事件需由当前实例的权威事实驱动，以稳定事件身份和同一事务保障重复恢复。

修改前保存Check基线，完成复用原基线，具体命令见[Testing](Docs/Testing.md)。存储变更补回滚/升级/恢复，字节变更补独立向量及真实TCP，组合变更补跨模块场景；外部兼容及客户端UI另记录。低影响文档/脚本任务检查真实路径和入口，不要求新增镜像玩法测试。

测试开发与精简按[分层覆盖](Docs/Testing.md#新增修改与精简测试的约束)和[预算](Docs/Testing.md#执行预算与停止边界)执行，不能重复整套规则矩阵或削弱失败断言来提速。算法、缓存或性能调整比较同配置、同输入及同覆盖的完整响应与资源成本，声明测量边界和停止条件。

## PR、冲突与交接

用[PR模板](Docs/Templates/PullRequest.md)，写清实际被测提交、命令、平台、通过/失败及待验项。解决冲突时比较双方规则、包序、接口和表变化，完成后验证最终差异，不套用解决冲突前的报告。

作者之外的开发者或维护者审阅；AI分析可辅助，但自评不等于独立审阅。意见必须关联具体代码、合同与复现；缺资源时如实保留待验，维护者决定是否实验性合入。仓库已提供[CI工作流](Docs/CI.md)，远端启用、runner可用性及运行结果需在实际平台核对；自动AI审核尚未接入，不虚构检查通过。

只有完整解决任务目标时使用关闭Issue的关联；分阶段PR不提前关闭总任务。平台模板或工作流文件存在不等于服务已启用、分支保护已生效或某个平台已通过。合入不自动代表部署、发布或客户端验收；远端操作继续遵守授权范围。

Issue/PR的正文以Docs/Templates为来源，平台副本通过[模板工具](Tool/Check-Templates.py)同步及校验。调整模板后先同步副本，再完成公共CHECK；不得只更新指南而让实际填写入口继续使用旧字段。

正式文档按[唯一归属](Docs/README.md#文档归属与修改规则)维护当前事实，不逐轮追加测试计数、日志路径、现场进程身份或开发记忆。需要复核的最终行为归入所属模块，不让本地笔记成为阅读前提。

交接使用[Handoff](Docs/Templates/Handoff.md)，给出分支/提交、已完成、未完成、运行命令和外部输入要求。Git资源交付范围以[资源清单](Server/Data/resource-manifest.json)的 `IncludedInGit` 标记为准；本地 `Script.pvf` 保留但不提交，禁止用 `git add -f` 绕过忽略规则。Issue/PR不另附PVF、其他profile、原始抓包、玩家库或客户端；保留第三方来源和署名，当前顶层许可见[LICENSE_STATUS](LICENSE_STATUS.md)。
