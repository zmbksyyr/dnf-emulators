# 单人功能抓包清单

> 只列有封包、单人可触发的功能。铁律：**先开抓包、再连游戏**；每换一个功能在聊天框打 `#编号` 便于切分。
> 这是 2026-12-15 的现场清单，实际状态以 `Scan/feature-ledger-2026-12-15.csv` 为准。

## A组：赛丽亚房间/城镇菜单直接触发（无需移动）

- ⬜待抓 **任务答题/接任务** `questquestion` — `LocalQuestQuestionModule.cs`
- ⬜待抓 **过去的任务（翻任务）** `pastquest` — `LocalPastQuestsPackets.cs`
- ⬜待抓 **魔法封印（赛丽亚菜单）** `magicseal` — `LocalMagicSealPackets.cs`
- ✅已有样本 **物品合成（赛丽亚菜单）** `equipmentcraft` — `LocalEquipmentCraftModule.cs`
- ⬜待抓 **时装合成** `avatarcompound` — `LocalAvatarCompoundModule.cs`
- ⬜待抓 **时装转换** `avatarconversion` — `LocalAvatarConversionModule.cs`
- ⬜待抓 **时装能力变更** `avatarabilitychange` — `LocalAvatarAbilityChangeModule.cs`
- ⬜待抓 **时装染色** `avatardye` — `LocalAvatarDyeModule.cs`
- ⬜待抓 **时装徽章钻孔** `avatardrill` — `LocalAvatarDrillModule.cs`
- ⬜待抓 **绝对装扮** `absoluteavatar` — `LocalAbsoluteAvatarModule.cs`
- ⬜待抓 **稀有装扮** `uniqueavatar` — `LocalUniqueAvatarModule.cs`
- ⬜待抓 **稀有装扮动作** `uniqueavataraction` — `LocalUniqueAvatarActionModule.cs`
- ⬜待抓 **纹章镶嵌** `emblem` — `LocalEmblemModule.cs`
- ⬜待抓 **纹章合成** `emblemcompound` — `LocalEmblemCompoundModule.cs`
- ⬜待抓 **宠物照料** `petcare` — `LocalPetCareModule.cs`
- ⬜待抓 **宠物孵化** `pethatch` — `LocalPetHatchModule.cs`
- ⬜待抓 **宠物改名** `petrename` — `LocalPetRenameModule.cs`
- ⬜待抓 **角色改名卡** `characterrename` — `LocalCharacterRenameModule.cs`
- ⬜待抓 **品级调整箱** `qualitybox` — `LocalQualityBoxModule.cs`
- ⬜待抓 **抽奖** `lottery` — `LocalLotteryModule.cs`
- ⬜待抓 **命运硬币** `fate` — `LocalFateModule.cs`
- ⬜待抓 **命运箱** `fatebox` — `LocalFateBoxModule.cs`
- ⬜待抓 **容器扩展券** `containercoupon` — `LocalContainerCouponModule.cs`
- ⬜待抓 **结晶契约** `crystalcontract` — `LocalCrystalContractModule.cs`
- ⬜待抓 **金库扩展** `goldexpansion` — `LocalGoldExpansionModule.cs`
- ⬜待抓 **背包获取** `inventoryacquisition` — `LocalInventoryAcquisitionModule.cs`
- ⬜待抓 **100级胶囊** `level100capsule` — `LocalLevel100CapsuleModule.cs`
- ⬜待抓 **七日buff** `sevenbuff` — `LocalSevenBuffModule.cs`
- ⬜待抓 **战令** `battlepass` — `LocalBattlePassModule.cs`
- ⬜待抓 **通讯/好友** `communicator` — `LocalCommunicatorModule.cs`
- ⬜待抓 **经验道具** `experienceitem` — `LocalExperienceItemModule.cs`
- ⬜待抓 **等级礼包券** `levelticket` — `LocalLevelTicketModule.cs`
- ⬜待抓 **转职书** `classticket` — `LocalClassTicketResources.cs`
- ⬜待抓 **经验书** `experiencebook` — `LocalExperienceBookPackets.cs`
- ⬜待抓 **快捷键** `hotkey` — `LocalHotkeyPackets.cs`
- ⬜待抓 **远古英雄幸运箱** `ancientheroluckybox` — `LocalAncientHeroLuckyBoxModule.cs`

## B组：需走到特定 NPC/区域

- ⬜待抓 **传送/区域移动** `teleport` — `LocalTeleportModule.cs`
- ⬜待抓 **装备耐久/修理** `equipmentdurability` — `LocalEquipmentDurabilityModule.cs`
- ⬜待抓 **装备修理** `equipmentrepair` — `LocalEquipmentRepairPackets.cs`
- ⬜待抓 **时装分解** `avatardisassembly` — `LocalAvatarDisassemblyModule.cs`
- ⬜待抓 **命运兑换** `fateexchange` — `LocalFateExchangeModule.cs`
- ⬜待抓 **转职** `classchange` — `LocalClassChangeModule.cs`
- ⬜待抓 **竞技/擂台** `tournament` — `LocalTournamentModule.cs`
- ⬜待抓 **街机** `arcade` — `LocalArcadeModule.cs`
- ⬜待抓 **视频通讯** `videocommunication` — `LocalVideoCommunicationModule.cs`

## C组：进副本内触发

- ⬜待抓 **复活** `revival` — `LocalRevivalModule.cs`
- ⬜待抓 **死亡** `death` — `LocalDeathLifecycle.cs`
- ⬜待抓 **副本掉落** `dungeondrop` — `LocalDungeonDropsModule.cs`
- ⬜待抓 **副本结算** `dungeonsettlement` — `LocalDungeonSettlementModule.cs`
- ⬜待抓 **副本特殊奖励** `dungeonspecialreward` — `LocalDungeonSpecialRewardsModule.cs`
- ⬜待抓 **阿巴顿副本** `abaddon` — `LocalAbaddonModule.cs`
- ⬜待抓 **奥库洛副本** `oculu` — `LocalOculusModule.cs`

## X组：需要多开，暂时搁置

- ⬜待抓 **组队** `party` — `LocalPartyPackets.cs`
- ⬜待抓 **创建队伍** `partycreate` — `LocalPartyCreatePackets.cs`

## 抓包后怎么交

1. 在本地解码 `.bin` 成 `.jsonl`，用 `#编号` 或聊天记录定位功能。
2. 把成功请求/响应整理成脱敏摘要：功能键、opcode、方向、长度、成功判定、前置状态。
3. 只把结果写到 `Scan/shards/shard-XX.csv` 和 `Scan/reports/`；原始抓包不要提交。
