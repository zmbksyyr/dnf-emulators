本适配代码包含 ServerS5A9 项目的移植部分。

来源：https://gitgud.io/licocon/servers5a9
参考提交：b113652ba895480f4194be9ef1a4081452a88ca0
上游声明的许可证：AGPL-3.0-only；完整正文保留于 LICENSES/ServerS5A9-AGPL-3.0.txt。

实际移植部分位于 Raids/FiendwarScript.cs、Raids/FiendwarBattlefield.cs、
Raids/FiendwarDungeonTarget.cs、Raids/RaidScriptDeclarations.cs；
Raids/FiendwarClient100Packets.cs 和 Raids/FiendwarBoardProjection.cs 根据同提交的
构包和发布实现适配。修改包含本项目命名空间、100 资源 token、索引和协议格式、
连接时钟及发布边界。各文件保留来源说明；原件哈希见部署目录的 v57 移植清单。

Raids/FiendwarBossRound.cs 和 Raids/FiendwarBossProgress.cs 来自同提交的
FiendwarEncounter.cs、AntonRaidBattle.FiendwarBoss.cs，保留双世界机制和血量合并。
100 版默认保留原倍率，增加角色标识、轮次和协议边界校验；命令号按当前客户端
核定为 1546，未沿用 95 的 1554。原件和改动记录见 v58-fiendwar-import.json。

SharedPassiveObjects.cs 参考同提交 GameSession.QuestScene.cs 和
PartyDungeonInstance.ObservePassive 的房间指纹去重、资源槽额度与成员分发。
100 的 C39 格式及完成屏障按匹配解析器和真实原生服务验证，没有复制 95 的包号。
普通场景允许已入场队员上报，未把上游特定团本的队长限制扩大到普通副本。
来源原件、失败修正过程、四人原生刷图和资产核对记录见 v59 移植清单。

本声明不对用户提供的 DNF 客户端、PVF 或其他第三方程序集重新授予许可。
源代码快照不含这些二进制资源或运行凭据。
