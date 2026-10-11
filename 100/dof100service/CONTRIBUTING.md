# 协作开发指南

第一次编译或运行读[README](README.md)与[Setup](Docs/Setup.md)。开发者和AI按[AGENTS](AGENTS.md)、[RepairGuide](Docs/RepairGuide.md)选择所属模块，再读字节或保存相关文档。

## 第一次开始开发

确认当前分支和已有修改，按README准备Git/.NET10 SDK，执行BUILD.bat和TEST.bat --suite basic。基础检查不要求PVF；实际运行使用仓库已配齐的只读Data资源；额外客户端或原始证据按Setup另行配置。打开Server/Next/Serve100.Next.slnx可以编辑五项目。

首次追请求可看城镇移动：LocalEntryPackets读取35/623字段 → LocalEntryModule适配命令 → LocalEntryExecutor/LocalTownRoutes验证 → SqliteStateStore.LocalEntry保存 → GameSession发布结果。35/623当前没有通用成功回复，不能为了显示成功自行加ACK；具体边界见[Town](Docs/Modules/Town.md)。

## 任务与分支

采用Issue登记 → 范围及认领 → 任务分支/WIP PR → 验证和独立审阅 → 合入。Issue描述目标、触发、现状、依赖、复用及验收；PR描述最终行为、合同/数据影响和实际结果；模块文档维护最终事实。

允许已有功能修复、模块内小功能、客户端已有缺失功能及新设计；不要求先迁移整个模块。先查代码、功能表和相关Issue/PR，避免重复实现。任务使用[模板](Docs/Templates/FeatureTask.md)，较大功能分为可独立验收的子任务。

从目标仓库最新默认分支建立任务分支；默认分支名以实际仓库为准，不预设main/master。多人按模块与owner划分，公共接口、会话状态或表结构变更协调调用方和合入次序；不按“每人一个文件”代替业务边界。保留别人改动，未经授权不强推、重写历史或清理未知目录。

## 实现与验证

沿已有五项目、串行队列、prepared事务及诊断接入；数据/规则/协议职责见[Architecture](Docs/Architecture.md)。修复先保存失败证据，然后确认解析、允许/拒绝、共同不变量、保存、回复和消费者；不能用空成功包掩盖未实现。

修改前保存Check基线，完成复用原基线，具体命令见[Testing](Docs/Testing.md)。存储变更补回滚/升级/恢复，字节变更补独立向量及真实TCP，组合变更补跨模块场景；外部兼容及客户端UI另记录。低影响文档/脚本任务检查真实路径和入口，不要求新增镜像玩法测试。

## PR、冲突与交接

用[PR模板](Docs/Templates/PullRequest.md)，写清实际被测提交、命令、平台、通过/失败及待验项。解决冲突时比较双方规则、包序、接口和表变化，完成后验证最终差异，不套用解决冲突前的报告。

作者之外的开发者或维护者审阅；AI分析可辅助，但自评不等于独立审阅。意见必须关联具体代码、合同与复现；缺资源时如实保留待验，维护者决定是否实验性合入。尚未配置远端CI/AI审核，不虚构检查通过。

交接使用[Handoff](Docs/Templates/Handoff.md)，给出分支/提交、已完成、未完成、运行命令和外部输入要求。本次配套资源交付范围以[资源清单](Server/Next/Data/resource-manifest.json)为准，Issue/PR不另外附其他profile、原始抓包、玩家库或客户端；保留第三方来源和署名，当前顶层许可见[LICENSE_STATUS](LICENSE_STATUS.md)。
