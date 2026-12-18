# 验证材料说明

这里不保存玩家交付回执或完整日志。材料分为当前源码检查、历史安装环境证据和尚未实机验收三类，不得互相替代。

| 文件 | 类型和解释 |
| --- | --- |
| [developer-validation.json](developer-validation.json) | 本次整理后的 C++ 构建、隔离回归、工程/资源/链接检查结果；不含开发机路径或完整构建日志 |
| [resource-map.json](resource-map.json) | 历史完整运行环境的 IMG → NPK 与帧号/帧数映射；其中不止两份 NPK，不能视为本次文件清单 |
| [regression.txt](regression.txt) | 历史隔离回归输出（统计调度、resize、HUD 绑定）；当前结果单独记录，不沿用为本次通过 |
| [install-test.json](install-test.json) | 历史安装、重复运行幂等、检查、回滚、资源冲突拒绝等结果；仅证明当时独立测试组合 |
| [report.json](report.json) | 历史完整安装包文件/PVF 检查与模块身份；明确 in_game_acceptance 为 NOT_PERFORMED_THIS_PACKAGE |

资源映射中的旧载荷根文件名是历史身份引用，不表示源码包附带这些文件。当前唯一资源来源在 [resources/](../resources/)，构建/安装器输出不得纳入交付。实际现存文件使用 [MANIFEST.sha256](../MANIFEST.sha256) 校验。

本次不启动游戏、不运行安装器、不改原始 PVF/客户端或服务端。当前组合的 UI 显示、多分辨率、实际连发、统计真实性、活跃任务和领取邮件仍需目标环境验收；C# 也需完整接收工程构建/自测。详见 [DEVELOPMENT 验收矩阵](../DEVELOPMENT.md#8-接手步骤与验收矩阵)。
