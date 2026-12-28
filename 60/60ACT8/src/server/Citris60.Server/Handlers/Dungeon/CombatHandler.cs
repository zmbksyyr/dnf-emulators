namespace Citris60.Server;

/// <summary>
/// 领主校验（Command 127）、阵营清空（Command 148）、被动建筑破坏、怪物击杀掉落（DIE_MONSTER）、
/// 领主房/副本通关结算及领主残怪超时清场处理器（对应 C++ handlers/combat.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    [ThreadStatic]
    private static Random? t_combatRandom;

    private static Random CombatRandom => t_combatRandom ??= new Random();

    internal DispatchResult Handle_CITRIS_COMMAND_127(WireFrame frame)
    {
        if (!character.selectedCharacterValid || character.dungeon.activeDungeonId == 0 || frame.Body.Length < 8)
            return DispatchResult.Continue;

        if (character.dungeon.dungeonLoadingPending ||
            (character.dungeon.partyRun is not null &&
             (partyRunSlot() < 0 || character.dungeon.partyRun.Loading || character.dungeon.partyRun.Returning)))
        {
            return DispatchResult.Continue;
        }

        ushort actorId = BinaryHelpers.RdU16(frame.Body);
        ushort bossUid = BinaryHelpers.RdU16(frame.Body, 2);
        DungeonWorldState world = character.dungeon.World();

        bool hasBoss = world.bossChecks.TryGetValue(bossUid, out bool bossChecked);
        bool hasRoom = world.monsterRoom.TryGetValue(bossUid, out uint bossRoom);

        if (world.dummyBosses.ContainsKey(bossUid) &&
            hasRoom &&
            bossRoom == world.currentRoomKey)
        {
            var refused = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_127,
                Body = [0, 21],
            };
            return sendDungeonPacket(refused) ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        if (!hasBoss || !hasRoom || bossRoom != world.currentRoomKey)
        {
            DnfLog.Warn("server", $"Citris boss-check ignored actor={actorId} boss={bossUid} room={world.currentRoomKey}");
            return DispatchResult.Continue;
        }

        if (bossChecked)
        {
            // 重复的 boss-check：同一领主已确认过（GM killall 先代答后客户端又补发 / 客户端在 noti31 后重发）。
            // 幂等忽略：不重复触发通关流程、不回包（n80 实测不回包客户端照常走完结算→翻牌→回城）。
            DnfLog.Info(
                "server",
                $"Citris boss-check repeat actor={actorId} boss={bossUid} room={world.currentRoomKey} clear={(world.dungeonClearSent ? 1u : 0u)}");
            return DispatchResult.Continue;
        }

        int remaining = 0;
        foreach (var entry in world.bossChecks)
        {
            if (entry.Key != bossUid &&
                !entry.Value &&
                world.monsterRoom.TryGetValue(entry.Key, out uint otherRoom) &&
                otherRoom == world.currentRoomKey)
            {
                remaining++;
            }
        }

        var body = new ByteBuffer(4);
        body.U8(1);
        body.U8(remaining == 0 ? (byte)1 : (byte)0);
        body.U16(bossUid);

        var reply = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_127,
            Body = body.Raw(),
        };

        bool sent = sendDungeonPacket(reply);
        if (sent)
        {
            world.bossChecks[bossUid] = true;
            if (remaining == 0 && character.dungeon.towerFloor == 0 && !character.tutorialActive)
            {
                world.bossClearDeadline = TickMs() + 1000UL;
                world.bossClearRoom = world.currentRoomKey;
            }
        }

        DnfLog.Info(
            "server",
            $"Citris boss-check 127 boss={bossUid} remaining={remaining} clear={(remaining == 0 ? 1u : 0u)} ok={(sent ? 1u : 0u)}");

        return sent && finishBossRoom() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_USE_SKILL(WireFrame frame)
    {
        if (!character.selectedCharacterValid || character.dungeon.activeDungeonId == 0)
            return DispatchResult.Continue;

        // ACT8 客户端普通攻击/技能请求：客户端本地结算伤害，服务端只需记录（不再走 unhandled WARN）。
        DnfLog.Info(
            "server",
            $"Citris use-skill command 41 actor={character.selectedActorId} bytes={frame.Body.Length} " +
            $"head={BinaryHelpers.HexPrefix(frame.Body, 16)}");
        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_CITRIS_COMMAND_148(WireFrame frame)
    {
        DnfLog.Info("server", $"Citris client camp-clear 148 room={character.dungeon.World().currentRoomKey}");
        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_DIE_MONSTER(WireFrame frame)
    {
        if (frame.Body.Length < 4)
            return DispatchResult.Continue;

        // A66 DieMob：U8 计数的 10 字节伤害贡献行之后跟 U16/U16/U8/U8 与被动对象标志。被动对象 ID 为模板号而非运行时 UID。
        if (frame.Body.Length > 20)
        {
            int objectFlag = 26 + 10 * frame.Body[20];
            if (objectFlag >= frame.Body.Length)
                return DispatchResult.Continue;
            if (frame.Body[objectFlag] == 1)
                return processPassiveObjectDestruction(BinaryHelpers.RdU16(frame.Body));
            if (frame.Body[objectFlag] != 0)
                return DispatchResult.Continue;
        }

        return processMonsterDeath(BinaryHelpers.RdU16(frame.Body), BinaryHelpers.RdU16(frame.Body, 2), frame.Body.Length);
    }

    internal DispatchResult processPassiveObjectDestruction(ushort objectId)
    {
        DungeonSessionState dungeon = character.dungeon;
        DungeonWorldState world = dungeon.World();

        if (!character.selectedCharacterValid ||
            dungeon.activeDungeonId == 0 ||
            services.Pvf is null ||
            dungeon.dungeonLoadingPending ||
            dungeon.towerFloor != 0 ||
            character.tutorialActive ||
            world.dungeonClearSent ||
            (dungeon.partyRun is not null &&
             (partyRunSlot() < 0 || dungeon.partyRun.Loading || dungeon.partyRun.Returning)))
        {
            return DispatchResult.Continue;
        }

        if (!world.roomMaps.TryGetValue(world.currentRoomKey, out ushort mapId) ||
            !DungeonLoader.FindListPath(services.Pvf.ReadText("map/map.lst"), mapId, out string path) ||
            !DungeonClearConditionRules.MapContainsPassiveObject(services.Pvf.ReadText("map/" + DungeonLoader.LowerPath(path)), objectId))
        {
            return DispatchResult.Continue;
        }

        bool cleared = DungeonClearConditionRules.AdvanceDungeonClearTarget(
            DungeonClearConditionRules.ReadDungeonClearTargets(world.mazeScript),
            world.clearConditionProgress,
            "[destroy object]",
            objectId);

        DnfLog.Info(
            "server",
            $"Citris passive-object destroyed dungeon={dungeon.activeDungeonId} map={mapId} object={objectId} clear={(cleared ? 1u : 0u)}");

        return !cleared || finishDungeon() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult processMonsterDeath(ushort monsterRuntimeId, ushort killerUserId, int requestBytes)
    {
        DungeonWorldState world = character.dungeon.World();
        if (world.Altar is not null && world.Altar.Waves.Living().Contains(monsterRuntimeId))
        {
            if (!character.selectedCharacterValid ||
                character.dungeon.dungeonLoadingPending ||
                (character.dungeon.partyRun is not null &&
                 (partyRunSlot() < 0 || character.dungeon.partyRun.Loading || character.dungeon.partyRun.Returning)))
            {
                return DispatchResult.Continue;
            }

            // 狂暴/领主血色怪物使用命令 42 并等待通知 38；普通血色怪使用命令 274 批量上报。
            var body = new ByteBuffer(6);
            body.U16(monsterRuntimeId);
            body.U8(0);
            body.U8(0);
            body.U8(byte.MaxValue);
            body.U8(0);

            var died = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.DIE_MONSTER,
                Body = body.Raw(),
            };
            if (!sendDungeonPacket(died))
                return DispatchResult.Disconnect;

            DnfLog.Info("server", $"Citris altar individual death acknowledged uid={monsterRuntimeId}");

            var report = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.DIE_BLOOD_MONSTER,
                Body = [1, (byte)(monsterRuntimeId & 0xFF), (byte)(monsterRuntimeId >> 8)],
            };
            return Handle_ALTAR(report);
        }

        if (!character.selectedCharacterValid ||
            character.dungeon.activeDungeonId == 0 ||
            character.dungeon.dungeonLoadingPending)
        {
            return DispatchResult.Continue;
        }

        if (character.dungeon.partyRun is not null)
        {
            if (partyRunSlot() < 0 || character.dungeon.partyRun.Returning || character.dungeon.partyRun.Loading)
                return DispatchResult.Continue;
        }

        bool hasTemplate = world.runtimeToTemplate.TryGetValue(monsterRuntimeId, out ushort templateId);
        bool hasDeathRoom = world.monsterRoom.TryGetValue(monsterRuntimeId, out uint sourceRoom);
        bool trackedDeath = world.CanReportActorDeath(monsterRuntimeId);
        if (!trackedDeath || !hasTemplate || !hasDeathRoom)
            return DispatchResult.Continue;

        uint towerPoints = 0;
        if (character.dungeon.towerFloor != 0 &&
            world.runtimeToCamp.TryGetValue(monsterRuntimeId, out ushort camp) &&
            camp is 100 or 200 &&
            world.runtimeToKind.TryGetValue(monsterRuntimeId, out byte towerKind) &&
            towerKind is >= 5 and <= 8 &&
            services.Pvf is not null)
        {
            if (!DungeonLoader.FindListPath(services.Pvf.ReadText("aicharacter/aicharacter.lst"), templateId, out string aiPath))
            {
                DnfLog.Warn("server", $"Citris tower APC missing in aicharacter.lst template={templateId}; towerPoints=0");
            }
            else
            {
                List<double> bounds = DropRules.DropNumbers(
                    DropRules.ReadDropSections(services.Pvf.ReadText("aicharacter/" + DungeonLoader.LowerPath(aiPath))),
                    "[pvp win point]");

                if (bounds.Count > 0)
                {
                    if (bounds.Count != 2 ||
                        bounds[0] < 0 ||
                        bounds[1] < bounds[0] ||
                        bounds[1] > int.MaxValue ||
                        Math.Floor(bounds[0]) != bounds[0] ||
                        Math.Floor(bounds[1]) != bounds[1])
                    {
                        DnfLog.Warn("server", $"Citris tower APC invalid [pvp win point] bounds template={templateId} path={aiPath}; towerPoints=0");
                    }
                    else
                    {
                        towerPoints = DungeonRandom.NextUInt32Inclusive(CombatRandom, (uint)bounds[0], (uint)bounds[1]);
                    }
                }
            }
        }

        List<ushort> liveActors = world.roomLiveUids[sourceRoom];
        if (!liveActors.Contains(monsterRuntimeId))
        {
            if (!world.RemoveNonBlockingActor(monsterRuntimeId))
                return DispatchResult.Continue;

            DnfLog.Info(
                "server",
                $"Citris nonblocking actor death character={character.selectedCharacter.CharacterId} uid={monsterRuntimeId} " +
                $"template={templateId} sourceRoom={sourceRoom} currentRoom={world.currentRoomKey} party={(character.dungeon.partyRun is not null ? 1u : 0u)}");

            if (towerPoints != 0)
            {
                if (character.dungeon.partyRun is not null)
                {
                    queuePartyEvent(new PartyDungeonEvent
                    {
                        Type = PartyDungeonEvent.Kind.Kill,
                        Monster = templateId,
                        MonsterKind = 5,
                        TowerPoints = towerPoints,
                    });
                }
                else if (!awardMonsterKill(templateId, 0, 5, 1, !character.dungeon.characterDead, 1, towerPoints))
                {
                    return DispatchResult.Disconnect;
                }
            }

            var nonBlockingBody = new ByteBuffer(6);
            nonBlockingBody.U16(monsterRuntimeId);
            nonBlockingBody.U8(0);
            nonBlockingBody.U8(0);
            nonBlockingBody.U8(byte.MaxValue);
            nonBlockingBody.U8(0);

            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.DIE_MONSTER,
                Body = nonBlockingBody.Raw(),
            };
            return sendDungeonPacket(notice) ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        bool revealBoss = world.dummyBosses.ContainsKey(monsterRuntimeId);
        byte expMonsterLevel = world.runtimeToLevel.TryGetValue(monsterRuntimeId, out byte lvl) ? lvl : (byte)0;
        byte expMonsterKind = world.runtimeToKind.TryGetValue(monsterRuntimeId, out byte knd) ? knd : byte.MaxValue;
        byte role = MonsterLevelRules.MonsterRole(expMonsterKind);

        var hellReward = new HellMonsterReward();
        bool isHell = world.hellMonsters.TryGetValue(monsterRuntimeId, out HellMonsterReward foundHell);
        if (isHell)
        {
            hellReward = foundHell;
            if (!world.hellGroups.TryGetValue(hellReward.GroupKey, out ushort groupRemaining) || groupRemaining == 0)
                return DispatchResult.Continue;
            hellReward.LastInGroup = groupRemaining == 1;
        }

        List<GeneratedDrop> rolled = [];
        if (character.dungeon.towerFloor != 0)
        {
            rolled = services.GenerateTowerDrops(templateId, character.dungeon.activeDungeonId, expMonsterKind, partyRunCount());
        }
        else if (world.runtimeDropCounts.TryGetValue(monsterRuntimeId, out var counts))
        {
            rolled = services.GenerateMonsterDrops(
                templateId,
                character.dungeon.activeDungeonId,
                expMonsterLevel,
                character.dungeon.activeBasisLevel,
                expMonsterKind,
                character.dungeon.dungeonDifficulty,
                counts.RandomCount,
                counts.SpecificCount,
                partyRunCount(),
                isHell ? hellReward : null);
        }

        // s178：105度深渊召唤 10 图深渊房必掉附加（6 宇宙之眼 + 1 设计图 + 1 卷轴 + 1 卡片）。
        // 仅在该房最后一波尾怪（此时 hellGroups 只剩当前这一组，击杀后 HellCleared=true）触发一次。
        if (isHell && hellReward.LastInGroup && world.hellGroups.Count == 1 &&
            character.dungeon.towerFloor == 0 && HellSummonRules.IsSummonDungeon(character.dungeon.activeDungeonId))
        {
            services.AppendHellSummonBonusDrops(rolled);
        }

        EventEffects? effects = null;
        if (services.ActiveEventEffects(out EventEffects activeEffects))
            effects = activeEffects;
        else if (!revealBoss)
            return DispatchResult.Disconnect;

        if (!revealBoss && effects?.SeriaDecoration == true)
        {
            SeriaDecorationDrops.Load(services.Config.DatabasePath).Roll(true, CombatRandom, rolled);
            // 60ACT8 的 PVF（stackable.lst / equipment.lst 共 13 万+ 条目）里没有 event76 的 2680717/2680718 这两件材料，
            // 掉落出去客户端只能显示成未知物品（列表外 id 既无法命名也无法拾取 → 地上留下垃圾掉落）。
            // 只保留 PVF 里确实有定义的 item，避免把不存在的 id 发到客户端。
            rolled.RemoveAll(d => d.Source == "event76-material" &&
                !services.StackableList.ContainsKey(d.ItemId) && !services.EquipmentList.ContainsKey(d.ItemId));
        }

        // s244：58# 105度的宝库 —— 按频道/地区/怪物类别/深渊难度筛选，对每个配置物品独立按概率额外掉落。
        if (effects?.TreasureVault is { } vaultCfg && character.selectedCharacterValid)
        {
            EventVaultRules.TryRoll(
                vaultCfg,
                channelId,
                character.dungeon.activeDungeonId,
                isHell ? hellReward.Difficulty : character.dungeon.dungeonDifficulty,
                expMonsterKind,
                isHell,
                services.Pvf,
                CombatRandom,
                rolled);
            // 同 event76：只保留 PVF 中确实定义的物品，避免地面出现无法拾取的未知物品
            rolled.RemoveAll(d => d.Source == EventVaultRules.DropSource &&
                !services.StackableList.ContainsKey(d.ItemId) && !services.EquipmentList.ContainsKey(d.ItemId));
        }

        uint goldAmount = 0;

        if (world.monsterRoom.TryGetValue(monsterRuntimeId, out uint mRoom) &&
            world.roomLiveUids.TryGetValue(mRoom, out List<ushort>? live))
        {
            live.Remove(monsterRuntimeId);
        }

        if (isHell)
        {
            if (world.hellGroups.TryGetValue(hellReward.GroupKey, out ushort countLeft))
            {
                if (countLeft <= 1)
                    world.hellGroups.Remove(hellReward.GroupKey);
                else
                    world.hellGroups[hellReward.GroupKey] = (ushort)(countLeft - 1);
            }
            world.hellMonsters.Remove(monsterRuntimeId);
            world.HellCleared = world.hellGroups.Count == 0;
            DnfLog.Info(
                "server",
                $"Citris hell death uid={monsterRuntimeId} group={hellReward.GroupKey} last={(hellReward.LastInGroup ? 1u : 0u)} " +
                $"remainingGroups={world.hellGroups.Count} cleared={(world.HellCleared ? 1u : 0u)}");
        }

        foreach (BossHuntCondition rule in world.bossHunt)
        {
            if (rule.Monster == templateId && expMonsterKind < 5 && rule.Killed < uint.MaxValue)
                rule.Killed++;
        }

        world.dummyBosses.Remove(monsterRuntimeId);
        world.runtimeToTemplate.Remove(monsterRuntimeId);
        world.runtimeToLevel.Remove(monsterRuntimeId);
        world.runtimeToKind.Remove(monsterRuntimeId);
        world.runtimeDropCounts.Remove(monsterRuntimeId);

        const int freeGroundIds = byte.MaxValue;
        if (rolled.Count > freeGroundIds)
        {
            DnfLog.Warn("server", "Citris ground item capacity reached; limiting new drops");
            rolled.RemoveRange(freeGroundIds, rolled.Count - freeGroundIds);
        }

        // 60ACT8 DIE_MONSTER(38) 掉落行 = 17 字节（IDA 反汇编客户端 noti38 处理函数 0x432be0 起逐字段确认）：
        // U16 uid + U32 itemId + U32 附加值 + U16 耐久 + U8 amplifyA + U16 amplifyB + U16 hint(0xFFFF)。
        // 证据：客户端按 0xc2a7a0(u16)/0xc2a7d0(u32)/0xc2a770(u8) 依次读 2+4+4+2+1+2+2=17 字节，再以
        // (count, itemId, addInfo, uid, dur, ampA, ampB, hint) 调虚函数 [eax+0x68c] 生成地面掉落。
        // 此前改 14 字节会让第 2 条起的掉落全部读歪（客户端显示垃圾名称/发回垃圾 uid → 无法拾取）。
        var dieBody = new ByteBuffer(8 + rolled.Count * 17);
        dieBody.U16(monsterRuntimeId);
        dieBody.U8((byte)rolled.Count);

        for (int i = 0; i < rolled.Count; i++)
        {
            ushort groundUid = allocateGroundUid();
            if (groundUid == 0)
            {
                rolled.RemoveRange(i, rolled.Count - i);
                dieBody.RawList[2] = (byte)i;
                break;
            }

            // 兜底高塔或特殊掉落路径生成的金币袋（1199），确保按怪物/副本等级计算动态金币数而非 1 金币
            if (rolled[i].ItemId == 1199 && rolled[i].AddInfo <= 1)
            {
                uint fallbackLevel = expMonsterLevel != 0
                    ? expMonsterLevel
                    : (character.dungeon.activeBasisLevel != 0
                        ? character.dungeon.activeBasisLevel
                        : Math.Max(1u, (uint)character.selectedCharacter.Level));
                rolled[i].AddInfo = services.DropRules.RollGoldBundleAmount(fallbackLevel, CombatRandom);
            }

            // s308：金币袋（1199）对客户端按普通金币下发（itemId=0 + addInfo=金币数），地面显示 NNNG、拾取直接加金币；
            // 服务端仍走 groundGold 分支（world.groundGold）。
            uint wireItemId = rolled[i].ItemId == 1199 ? 0u : rolled[i].ItemId;
            var dropped = new DungeonWorldState.GroundItem
            {
                Room = world.currentRoomKey,
                Item = new CharacterItem
                {
                    ItemKey = wireItemId,
                    ItemCount = rolled[i].AddInfo,
                    QualitySeed = rolled[i].QualitySeed,
                    Durability = rolled[i].Durability,
                    EnhanceType = rolled[i].Upgrade,
                    EnhanceValue = rolled[i].UpgradeValue,
                    Sealed = rolled[i].Sealed,
                },
            };

            dieBody.U16(groundUid);
            dieBody.U32(wireItemId);
            dieBody.U32(rolled[i].AdditionalInfo());
            dieBody.U16((ushort)dropped.Item.Durability);
            dieBody.U8((byte)dropped.Item.EnhanceType);
            dieBody.U16((ushort)dropped.Item.EnhanceValue);
            dieBody.U16(0xFFFF);

            if (rolled[i].ItemId == 0 || rolled[i].ItemId == 1199)
            {
                world.groundGold[groundUid] = new DungeonWorldState.GroundGold
                {
                    Amount = dropped.Item.ItemCount,
                    Room = world.currentRoomKey,
                };
                goldAmount += dropped.Item.ItemCount;
            }
            else
            {
                world.groundItems[groundUid] = dropped;
            }

            DnfLog.Info(
                "server",
                $"Citris ground-drop uid={groundUid} item={rolled[i].ItemId} addInfo={rolled[i].AddInfo} source={rolled[i].Source}");
        }

        dieBody.U8(0);
        if (role == 1 && world.championMarks < sbyte.MaxValue)
        {
            if (DungeonRandom.NextUInt32Inclusive(CombatRandom, 0, 99) > 0)
                world.championMarks++;
        }

        dieBody.U8(role is > 0 and <= 3 ? world.championMarks : byte.MaxValue);
        dieBody.U8(revealBoss ? (byte)1 : (byte)0);
        if (revealBoss)
        {
            dieBody.U8(world.BossX);
            dieBody.U8(world.BossY);
        }

        var dieNotice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.DIE_MONSTER,
            Body = dieBody.Raw(),
        };

        bool dieSent = sendDungeonPacket(dieNotice);
        if (dieSent && world.dungeonKillCount < uint.MaxValue)
        {
            world.dungeonKillCount++;
            if (role < world.dungeonKillsByKind.Length)
                world.dungeonKillsByKind[role]++;
        }

#if !VANILLA
        // s209：66 号活动「骑士源助力活动」—— 据点频道击杀计数：每只怪物只在此处（DIE_MONSTER 下发成功后）计 1 次；
        // 不按怪物等级加权，深渊 APC 同样计入；每角色每小时 3600 上限与「是否处于销售窗口」由引擎侧判定。
        if (dieSent && character.selectedCharacterValid)
            services.NotifyKnightDuelKill(character.selectedCharacter.CharacterId, channelId, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
#endif

        DnfLog.Info(
            "server",
            $"Citris monster-death command 42 -> notification 38 uid={monsterRuntimeId} killer={killerUserId} " +
            $"template={templateId} drops={rolled.Count} gold={goldAmount} cmdLen={requestBytes} ok={(dieSent ? 1u : 0u)}");

        if (dieSent)
        {
            if (role == 1)
            {
                var champion = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_50,
                    Body = [world.championMarks],
                };
                if (!sendDungeonPacket(champion))
                    return DispatchResult.Disconnect;

                DnfLog.Info("server", $"Citris champion mark uid={monsterRuntimeId} kind={expMonsterKind} marks={world.championMarks}");
            }

            if (character.dungeon.partyRun is not null)
            {
                queuePartyEvent(new PartyDungeonEvent
                {
                    Type = PartyDungeonEvent.Kind.Kill,
                    Monster = templateId,
                    Level = expMonsterLevel,
                    MonsterKind = expMonsterKind,
                    ExperienceMultiplier = isHell ? hellReward.Experience : (ushort)1,
                    TowerPoints = towerPoints,
                });
            }
            else if (!awardMonsterKill(
                         templateId,
                         expMonsterLevel,
                         expMonsterKind,
                         1,
                         !character.dungeon.characterDead,
                         isHell ? hellReward.Experience : (ushort)1,
                         towerPoints))
            {
                DnfLog.Warn("server", $"Citris monster-death disconnect: awardMonsterKill failed uid={monsterRuntimeId} template={templateId} level={expMonsterLevel} kind={expMonsterKind}");
                return DispatchResult.Disconnect;
            }
            else if (!character.dungeon.characterDead && !grantKillCera(expMonsterKind))
            {
                return DispatchResult.Disconnect;
            }
        }

        if (dieSent &&
            character.dungeon.towerFloor == 0 &&
            !world.dungeonClearSent &&
            !character.tutorialActive)
        {
            if (world.roomLiveUids.TryGetValue(world.currentRoomKey, out List<ushort>? currentLive))
            {
                bool hasBlockingMonsters = false;
                foreach (ushort uid in currentLive)
                {
                    if (!world.conditionalMonsters.TryGetValue(uid, out bool dormant) || !dormant)
                    {
                        hasBlockingMonsters = true;
                        break;
                    }
                }

                if (!hasBlockingMonsters)
                {
                    if (character.dungeon.partyRun is not null)
                        queuePartyEvent(new PartyDungeonEvent { Type = PartyDungeonEvent.Kind.RoomCleared });
                    else if (!awardCreatureExperience())
                    {
                        DnfLog.Warn("server", $"Citris monster-death disconnect: awardCreatureExperience failed uid={monsterRuntimeId}");
                        return DispatchResult.Disconnect;
                    }
                }
            }

            if (!finishBossRoom())
            {
                DnfLog.Warn("server", $"Citris monster-death disconnect: finishBossRoom failed uid={monsterRuntimeId}");
                return DispatchResult.Disconnect;
            }
        }

        return DispatchResult.Continue;
    }

    /// <summary>
    /// 杀怪送点券（对照原版 A12 的 kill_cera.ini）：按概率给点券，每日封顶，成功则发 noti 53（u8 1 + u32 余额）。
    /// 未配置 kill_cera.ini 时什么都不做。目前只接了单人副本；组队副本里的击杀还没接。
    /// </summary>
    internal bool grantKillCera(byte monsterKind)
    {
        KillCeraRules rules = services.Config.KillCera;
        if (!rules.Enabled || rules.ChancePercent == 0 || character.tutorialActive)
            return true;
        if (Random.Shared.Next(100) >= rules.ChancePercent)
            return true;

        uint amount = rules.AmountFor(MonsterLevelRules.MonsterRole(monsterKind));
        if (amount == 0)
            return true;

        long day = ExperienceAndFatigueRules.CurrentGameDay();
        if (!services.Characters.GrantKillCera(accountId, day, amount, rules.DailyLimit, out uint granted, out uint balance))
        {
            DnfLog.Warn("server", $"Citris kill-cera grant failed account={accountId} amount={amount}");
            return true; // 送点券失败不影响战斗
        }
        if (granted == 0)
            return true;

        var body = new ByteBuffer(5);
        body.U8(1);
        body.U32(balance);
        var notice = new WireFrame { Type = 0, ProtocolId = (ushort)ServerNotification.CERA, Body = body.Raw() };
        DnfLog.Info("server", $"Citris kill-cera account={accountId} kind={monsterKind} granted={granted} balance={balance}");
        return sendDungeonPacket(notice);
    }

    internal bool finishBossRoom()
    {
        if (character.dungeon.World().Altar is not null)
            return true;

        DungeonSessionState dungeon = character.dungeon;
        DungeonWorldState world = dungeon.World();
        if (dungeon.activeDungeonId == 0 ||
            dungeon.towerFloor != 0 ||
            character.tutorialActive ||
            dungeon.dungeonLoadingPending ||
            world.dungeonClearSent)
        {
            return true;
        }

        if (dungeon.siegeFight is not null)
        {
            return !world.roomLiveUids.TryGetValue(world.currentRoomKey, out List<ushort>? siegeLive) ||
                   siegeLive.Count > 0 ||
                   finishDungeon();
        }

        List<DungeonClearTarget> conditions = DungeonClearConditionRules.ReadDungeonClearTargets(world.mazeScript);
        if (conditions.Count > 0)
        {
            if (!world.roomLiveUids.TryGetValue(world.currentRoomKey, out List<ushort>? condLive) ||
                !world.roomMaps.TryGetValue(world.currentRoomKey, out ushort mapId))
            {
                return true;
            }

            foreach (ushort uid in condLive)
            {
                if (!world.conditionalMonsters.TryGetValue(uid, out bool dormant) || !dormant)
                    return true;
            }

            if (world.clearConditionRooms.Add(world.currentRoomKey) &&
                DungeonClearConditionRules.AdvanceDungeonClearTarget(conditions, world.clearConditionProgress, "[clear map]", mapId))
            {
                return finishDungeon();
            }

            return true;
        }

        bool hasBoss = false;
        foreach (var boss in world.bossChecks)
        {
            if (!world.monsterRoom.TryGetValue(boss.Key, out uint room) || room != world.currentRoomKey)
                continue;
            hasBoss = true;
            if (!boss.Value)
                return true;
        }

        if (!hasBoss)
            return true;

        if (world.roomLiveUids.TryGetValue(world.currentRoomKey, out List<ushort>? live))
        {
            foreach (ushort uid in live)
            {
                if (!world.conditionalMonsters.TryGetValue(uid, out bool dormant) || !dormant)
                    return true;
            }
        }

        return finishDungeon();
    }

    internal bool finishDungeon()
    {
        if (character.dungeon.World().Altar is not null)
            return true;

        DungeonSessionState dungeon = character.dungeon;
        DungeonWorldState world = dungeon.World();
        if (dungeon.activeDungeonId == 0 ||
            dungeon.towerFloor != 0 ||
            character.tutorialActive ||
            dungeon.dungeonLoadingPending ||
            world.dungeonClearSent)
        {
            return true;
        }

        var clear = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_31,
        };

        if (world.roomPlayStarted != 0)
        {
            world.dungeonPlayMs += TickMs() - world.roomPlayStarted;
            world.roomPlayStarted = 0;
        }

        if (dungeon.partyRun is not null)
        {
            PartyDungeonRun run = dungeon.partyRun;
            if (!services.ActiveEventEffects(out EventEffects effects))
                return false;

            Span<byte> jobs = [byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue];
            for (int i = 0; i < run.Members.Length; i++)
            {
                PartyDungeonMember member = run.Members[i];
                if (!member.Active || member.Character == 0)
                    continue;
                if (!services.Characters.Get(member.Account, member.Slot, out CharacterRecord current) ||
                    current.CharacterId != member.Character)
                {
                    return false;
                }
                jobs[i] = current.Job;
            }

            if (!ExperienceAndFatigueRules.PartyEventExperiencePercent(effects, jobs, out uint percent))
                return false;

            run.ClearMemberCount = partyRunCount();
            run.ClearEvents = effects;
            run.ClearPartyEventPercent = percent;
            run.ClearEventsKnown = true;
        }

        long clearedAt = UnixNow();
        world.dungeonClearSent = sendDungeonPacket(clear);
        if (!world.dungeonClearSent)
            return false;

        if (dungeon.partyRun is null && !sendSecretShopItems())
            return false;

        if (dungeon.siegeFight is not null)
        {
            DateTime local = DateTimeOffset.FromUnixTimeSeconds(clearedAt).LocalDateTime;
            if (VillageSiegePolicy.Load(services.Config.DatabasePath).Open(local))
                dungeon.siegeFight.ClearedAt = clearedAt;
        }

        world.bossClearDeadline = 0;
        if (!growRandomHell())
            return false;

        if (dungeon.partyRun is not null)
            queuePartyEvent(new PartyDungeonEvent { Type = PartyDungeonEvent.Kind.Clear });
        else if (!advanceQuestObjectives(0, true))
            return false;

        DnfLog.Info("server", $"Citris dungeon-clear 31 room={world.currentRoomKey} ok=1");
        return true;
    }

    internal bool tickBossClear()
    {
        DungeonSessionState dungeon = character.dungeon;
        DungeonWorldState world = dungeon.World();
        if (world.bossClearDeadline == 0)
            return true;

        if (dungeon.activeDungeonId == 0 ||
            dungeon.towerFloor != 0 ||
            character.tutorialActive ||
            world.dungeonClearSent ||
            world.bossClearRoom != world.currentRoomKey)
        {
            world.bossClearDeadline = 0;
            return true;
        }

        if (dungeon.dungeonLoadingPending ||
            (dungeon.partyRun is not null &&
             (partyRunSlot() < 0 || dungeon.partyRun.Loading || dungeon.partyRun.Returning)) ||
            TickMs() < world.bossClearDeadline)
        {
            return true;
        }

        world.bossClearDeadline = 0;
        bool hasBoss = false;
        foreach (var boss in world.bossChecks)
        {
            if (!world.monsterRoom.TryGetValue(boss.Key, out uint room) || room != world.currentRoomKey)
                continue;
            hasBoss = true;
            if (!boss.Value)
                return true;
        }

        if (!hasBoss)
            return true;

        var targets = new List<ushort>();
        if (world.roomLiveUids.TryGetValue(world.currentRoomKey, out List<ushort>? live))
        {
            foreach (ushort uid in live)
            {
                if (world.runtimeToTemplate.ContainsKey(uid) &&
                    (!world.conditionalMonsters.TryGetValue(uid, out bool dormant) || !dormant))
                {
                    targets.Add(uid);
                }
            }
        }

        DnfLog.Info("server", $"Citris final-boss timeout room={world.currentRoomKey} remainingHostile={targets.Count}");
        foreach (ushort uid in targets)
        {
            if (processMonsterDeath(uid, ushort.MaxValue, 0) == DispatchResult.Disconnect)
                return false;
        }

        return finishBossRoom();
    }
}
