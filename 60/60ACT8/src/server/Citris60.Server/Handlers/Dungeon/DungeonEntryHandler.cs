namespace Citris60.Server;

/// <summary>
/// 地下城进入请求（SELECT_DUNGEON / 攻城战 282）全链路准入校验、迷宫抽选、随机深渊判定、
/// 疲劳与门票原子扣费、极限祭坛/死亡之塔/普通副本进图数据包突发下发及神秘商店刷新处理器
/// （对应 C++ handlers/dungeon.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    [ThreadStatic]
    private static Random? t_secretShopRandom;

    private static Random SecretShopRandom => t_secretShopRandom ??= new Random();

    internal DispatchResult Handle_SELECT_DUNGEON(WireFrame frame)
    {
        ushort entryReplyId = character.dungeon.siegeFight is not null
            ? (ushort)282
            : (ushort)ClientCommand.SELECT_DUNGEON;

        // s315-B：入图早退原因日志（排查组队入图静默返回；均为原本直接 Continue 无日志的分支）。
        void EarlyReturn(string why) => DnfLog.Info(
            "server",
            $"Citris entry early-return why={why} actor={character.selectedActorId} character={character.selectedCharacter.CharacterId} " +
            $"activeDungeon={character.dungeon.activeDungeonId} loadingPending={(character.dungeon.dungeonLoadingPending ? 1 : 0)} " +
            $"partyRun={(character.dungeon.partyRun is not null ? 1 : 0)}");

        if (!character.selectedCharacterValid ||
            character.characterLease is null ||
            !character.characterLease.IsActive ||
            character.characterLease.CharacterId != character.selectedCharacter.CharacterId)
        {
            EarlyReturn("invalid-character-or-lease");
            return DispatchResult.Continue;
        }

        if (character.dungeon.activeDungeonId != 0 ||
            character.dungeon.dungeonLoadingPending ||
            character.dungeon.partyRun is not null)
        {
            EarlyReturn("dungeon-or-party-busy");
            return DispatchResult.Continue;
        }

        if (!_frontend.SupportsBootstrapTutorial)
        {
            character.moduleDungeonRequestPending = false;
            character.moduleDungeonSelectPending = false;
        }

        PartyIdentity? entryParty = services.Parties.Get(character.selectedActorId);
        if (entryParty is not null && entryParty.Leader != character.selectedCharacter.CharacterId)
        {
            EarlyReturn($"not-party-leader(leader={entryParty.Leader})");
            return DispatchResult.Continue;
        }

        bool partyEntry = entryParty is not null && services.Parties.Count(character.selectedActorId) > 1;
        var entryMembers = new PartyEntrySnapshot();
        var entryCharges = new List<DungeonEntryCharge>();
        var entryPackets = new List<WireFrame>();
        PartyEntryLock? entryLock = null;

        try
        {
            if (partyEntry &&
                (!services.Parties.EntrySnapshot(services.Town, character.actorConnection, out entryMembers) ||
                 !ReferenceEquals(entryMembers.Identity, entryParty)))
            {
                EarlyReturn("party-snapshot-failed");
                return DispatchResult.Continue;
            }

            if (!services.Parties.HostSlot(services.Town, character.actorConnection, out byte hostSlot))
            {
                EarlyReturn("host-slot-failed");
                return DispatchResult.Continue;
            }

            var codec = new WireCodec(services.Config.Mode);
            ushort dungeonId = frame.Body.Length >= 2 ? BinaryHelpers.RdU16(frame.Body) : (ushort)0;

            if (dungeonId is >= 20000 and <= 20024 &&
                (character.dungeon.siegeFight is null || character.dungeon.siegeFight.Dungeon != dungeonId))
            {
                return DispatchResult.Continue;
            }

            if (character.tutorialActive &&
                services.TutorialDungeon.Valid &&
                dungeonId != services.TutorialDungeon.DungeonId)
            {
                character.tutorialActive = false;
            }

            var entryRequirement = new DungeonEntryRequirement();
            var requestedSpecial = new SpecialDungeonEntry();
            var entryCosts = new List<EntryItemCost>();
            DungeonTicketPolicy ticketPolicy = DungeonTicketPolicy.Load(
                services.Config.DatabasePath,
                Path.GetDirectoryName(Path.GetFullPath(services.Config.ChannelScriptPath)));
            string entryScript = string.Empty;
            string hellWorldScript = string.Empty;
            string hellAdmissionScript = string.Empty;
            byte hellAdmissionMaze = 0;
            // s175：105度深渊召唤活动（GM 活动 10#）—— 8+2 十张图深渊入口开关 + 每次进入每人 20 万金币。
            bool hellSummonDungeon = false;
            bool hellSummonClosed = false;
            bool hellSummonGoldShort = false;

            bool retry = frame.Body.Length >= 4 &&
                         character.dungeon.retryDungeonId == dungeonId &&
                         character.dungeon.retryDungeonId != 0 &&
                         character.dungeon.retryDifficulty == frame.Body[2];
            character.dungeon.retryDungeonId = 0;
            character.dungeon.retrySelectionOpened = false;

            // A66 CParty::RestartDungeon 传入模式 0；Citris 会重发缓存模式，因此在门票检查、迷宫生成与随机深渊检定前归一化为 0。
            byte requestedMode = retry ? (byte)0 : frame.Body.Length >= 4 ? frame.Body[3] : (byte)0;
            if (retry)
            {
                DnfLog.Info(
                    "server",
                    $"Citris retry ordinary entry dungeon={dungeonId} difficulty={frame.Body[2]} cachedMode={frame.Body[3]}");
            }

            bool entryValid = character.tutorialActive;
            if (!character.tutorialActive && services.Pvf is not null)
            {
                if (DungeonLoader.FindListPath(services.Pvf.ReadText("dungeon/dungeon.lst"), dungeonId, out string path))
                {
                    string script = services.Pvf.ReadText("dungeon/" + DungeonLoader.LowerPath(path));
                    entryScript = script;
                    entryValid = DungeonEntryRules.ReadDungeonEntryRequirement(script, out entryRequirement);

                    DnfLog.Info(
                        "server",
                        $"Citris entry rules dungeon={dungeonId} valid={(entryValid ? 1u : 0u)} altar={(entryRequirement.IsAltar ? 1u : 0u)} " +
                        $"revenge={(entryRequirement.VillageRevenge ? 1u : 0u)} tutorial={(character.tutorialActive ? 1u : 0u)}");

                    if (entryRequirement.IsTower)
                    {
                        List<ushort> towerMaps = [];
                        entryValid = entryValid &&
                                     requestedMode == 0 &&
                                     DungeonEntryRules.ReadTowerMaps(script, out towerMaps);
                        requestedSpecial.TowerMaps = towerMaps;
                    }

#if !VANILLA
                    // s284：极限祭坛默认关闭；s290：6 张隐藏副本（62/63/64/1502/112/100）同受 WebGM MOD 开关管理。
                    // 开关关闭时拒绝入图（防止残留选图 / 组包绕过）。
                    if (ModSwitches.TryGetDungeonSwitch(dungeonId, out string dungeonModKey) &&
                        !services.Characters.ReadModSwitch(dungeonModKey))
                    {
                        entryValid = false;
                        DnfLog.Info("server", $"Citris entry blocked by mod switch dungeon={dungeonId} mod={dungeonModKey}");
                    }
#endif

                    if (requestedMode == 1 && entryRequirement.UsesFatigue)
                    {
                        bool resolved = false;
                        var worldmaps = new List<ushort>();
                        DungeonLoader.ParseDungeonIds(services.Pvf.ReadText("worldmap/worldmap.lst"), worldmaps);
                        List<ushort> completed = services.Characters.CompletedQuests(character.selectedCharacter.CharacterId);
#if !VANILLA
                        // 2026-12-20 phase12 深渊燃魂：免门票（不查/不扣 [item condition]）+ 角色深渊全局解锁（跳过 [hell quest] 校验）。
                        bool abyssFreeTicket = services.Abyss.FreeTicket;
                        bool abyssUnlocked = services.Abyss.IsUnlocked(character.selectedCharacter.CharacterId);
#endif

                        // 封印门坐标归属单个迷宫布局而非整个地下城脚本。
                        bool mazeSelected = DungeonLoader.SelectDungeonMaze(
                            script,
                            frame.Body.Length >= 3 ? frame.Body[2] : (byte)0,
                            true,
                            [character.selectedCharacter],
                            new HashSet<ushort>(completed),
                            out hellAdmissionScript,
                            out hellAdmissionMaze,
                            false,
                            services.QuestCatalog);

                        string worldmapList = services.Pvf.ReadText("worldmap/worldmap.lst");
                        foreach (ushort worldmap in worldmaps)
                        {
                            if (!DungeonLoader.FindListPath(worldmapList, worldmap, out string worldPath))
                                continue;

                            string worldScript = services.Pvf.ReadText("worldmap/" + DungeonLoader.LowerPath(worldPath));
                            if (mazeSelected &&
                                DungeonEntryRules.ReadHellEntry(
                                    hellAdmissionScript,
                                    worldScript,
                                    dungeonId,
                                    completed,
                                    out SpecialDungeonEntry foundSpecial,
#if VANILLA
                                    ticket: true,
                                    bypassQuest: false))
#else
                                    ticket: !abyssFreeTicket,
                                    bypassQuest: abyssUnlocked))
#endif
                            {
                                requestedSpecial = foundSpecial;
                                resolved = true;
                                hellWorldScript = worldScript;
                                break;
                            }
                        }

                        entryValid = entryValid && resolved;

                        // s175：105度深渊召唤活动 —— 洛兰/洛兰深处 + 格兰之森 8 图（8+2 共 10 张）只在 GM 活动 10# 开启时开放深渊派对；
                        // 活动关闭一律拒绝进入（原 40 张深渊图不在此列）。
                        if (resolved && HellSummonRules.IsSummonDungeon(dungeonId))
                        {
                            hellSummonDungeon = true;
                            bool summonOpen = services.ActiveEventEffects(out EventEffects summonEffects) && summonEffects.HellSummon;
                            if (!summonOpen)
                            {
                                hellSummonClosed = true;
                                entryValid = false;
                                DnfLog.Info(
                                    "server",
                                    $"Citris hell summon closed dungeon={dungeonId} character={character.selectedCharacter.CharacterId}");
                            }
                        }
                    }
                }

                entryCosts = ticketPolicy.Costs(entryScript, entryRequirement, requestedSpecial.Costs);
                DnfLog.Info(
                    "server",
                    $"Citris dungeon tickets dungeon={dungeonId} ancient={(ticketPolicy.Ancient ? 1u : 0u)} " +
                    $"hell={(ticketPolicy.Hell ? 1u : 0u)} costs={entryCosts.Count}");

                foreach (EntryItemCost cost in entryCosts)
                {
                    ItemDefinition item = services.ResolveItemDefinition(cost.Item);
                    entryValid = entryValid && item.Valid && item.Stackable && item.Space == 0;
                    if (cost.PreferredItem != 0)
                    {
                        ItemDefinition preferred = services.ResolveItemDefinition(cost.PreferredItem);
                        entryValid = entryValid && preferred.Valid && preferred.Stackable && preferred.Space == 0;
                    }
                }
            }

            entryValid = entryValid && frame.Body.Length >= 4 && requestedMode <= 1 && frame.Body[2] <= 3;

            bool partySizeRejected = false;
            if (ticketPolicy.RequirePartySize && entryRequirement.NecessaryParty != 0)
            {
                int currentPartyCount = partyEntry ? services.Parties.Count(character.selectedActorId) : 1;
                if (currentPartyCount < entryRequirement.NecessaryParty)
                {
                    partySizeRejected = true;
                    entryValid = false;
                }
            }

            if (entryRequirement.VillageRevenge)
            {
                int members = partyEntry ? services.Parties.Count(character.selectedActorId) : 1;
                entryValid = entryValid &&
                             requestedMode == 0 &&
                             members >= entryRequirement.RevengeMinParty &&
                             members <= entryRequirement.RevengeMaxParty;
            }

            if (character.tutorialActive || character.dungeon.siegeFight is not null)
            {
                entryRequirement.UsesFatigue = false;
                entryRequirement.UsesCof = false;
                entryRequirement.WeaknessExempt = true;
            }

            if (character.dungeon.activeDungeonId != 0 || character.dungeon.dungeonLoadingPending)
                return DispatchResult.Continue;

            bool ignoredModuleRequest = !character.tutorialActive &&
                ((_frontend.SupportsBootstrapTutorial && character.moduleDungeonSelectPending) ||
                 (services.TutorialDungeon.Valid && dungeonId == services.TutorialDungeon.DungeonId));

            if (!ignoredModuleRequest)
            {
                CharacterRecord current = new();
                bool loaded = character.selectedCharacterValid &&
                              services.Characters.Get(accountId, character.selectedCharacter.Slot, out current);
                if (!loaded)
                    current = new CharacterRecord();

                entryValid = entryValid &&
                             loaded &&
                             current.Level >= entryRequirement.MinimumLevel &&
                             (character.tutorialActive ||
                              character.dungeon.siegeFight is not null ||
                              dungeonQuestAccess(accountId, current, dungeonId));

                if (!services.Characters.ReadUnlimitedFatigue(loaded ? current.CharacterId : 0, out bool unlimitedFatigue))
                    return DispatchResult.Disconnect;

                // s175：105度深渊召唤活动 —— 单人入图金币预检（组队在各成员循环里逐个预检）；管家免门票不豁免此金币。
                if (hellSummonDungeon && !partyEntry && current.Gold < HellSummonRules.EntryGoldCost)
                {
                    hellSummonGoldShort = true;
                    entryValid = false;
                }

                bool fatigueEmpty = entryRequirement.UsesFatigue &&
                                    !unlimitedFatigue &&
                                    current.UsedFatigue >= current.MaxFatigue;
                byte fatiguedMember = hostSlot;
                byte exhaustedMember = hostSlot;

                bool EntryExhausted(long memberAccount, CharacterRecord member)
                {
                    IReadOnlyList<byte> dimRemaining = member.DimensionRemaining;
                    return entryRequirement.DimensionGroup != 0 &&
                           entryRequirement.DailyEntryLimit != 0 &&
                           entryRequirement.DimensionGroup <= dimRemaining.Count &&
                           !services.Characters.GmEnabled(memberAccount) &&
                           dimRemaining[entryRequirement.DimensionGroup - 1] == 0;
                }

                bool exhausted = loaded && EntryExhausted(accountId, current);
                if (entryParty is not null)
                {
                    bool snapshotValid = services.Parties.EntrySnapshot(services.Town, character.actorConnection, out PartyEntrySnapshot members) &&
                                         ReferenceEquals(members.Identity, entryParty);
                    entryValid = entryValid && snapshotValid;

                    if (snapshotValid)
                    {
                        fatiguedMember = members.Leader;
                        for (byte slot = 0; slot < members.Members.Length; slot++)
                        {
                            PartyEntryMember member = members.Members[slot];
                            if (member.Connection is null)
                                continue;

                            if (!services.Characters.Get(member.State.AccountId, member.State.Slot, out CharacterRecord candidate) ||
                                candidate.CharacterId != member.State.CharacterId ||
                                candidate.Level < entryRequirement.MinimumLevel ||
                                (character.dungeon.siegeFight is null && !dungeonQuestAccess(member.State.AccountId, candidate, dungeonId)))
                            {
                                entryValid = false;
                                break;
                            }

                            if (!exhausted && EntryExhausted(member.State.AccountId, candidate))
                            {
                                exhausted = true;
                                exhaustedMember = slot;
                            }

                            if (requestedMode == 1)
                            {
#if VANILLA
                                if (!DungeonEntryRules.ReadHellEntry(
                                        hellAdmissionScript,
                                        hellWorldScript,
                                        dungeonId,
                                        services.Characters.CompletedQuests(candidate.CharacterId),
                                        out _,
                                        ticket: true,
                                        bypassQuest: false))
#else
                                if (!DungeonEntryRules.ReadHellEntry(
                                        hellAdmissionScript,
                                        hellWorldScript,
                                        dungeonId,
                                        services.Characters.CompletedQuests(candidate.CharacterId),
                                        out _,
                                        ticket: !services.Abyss.FreeTicket,
                                        bypassQuest: services.Abyss.IsUnlocked(candidate.CharacterId)))
#endif
                                {
                                    DnfLog.Info(
                                        "server",
                                        $"Citris party hell admission rejected character={candidate.CharacterId} slot={slot} dungeon={dungeonId}");
                                    entryValid = false;
                                    break;
                                }

                                // s175：105度深渊召唤活动 —— 组队时每个进入成员都要有 20 万金币（成员各自扣，免门票不豁免）。
                                if (hellSummonDungeon && candidate.Gold < HellSummonRules.EntryGoldCost)
                                {
                                    hellSummonGoldShort = true;
                                    DnfLog.Info(
                                        "server",
                                        $"Citris hell summon gold short character={candidate.CharacterId} slot={slot} dungeon={dungeonId} gold={candidate.Gold}");
                                    entryValid = false;
                                    break;
                                }
                            }

                            if (!fatigueEmpty &&
                                entryRequirement.UsesFatigue &&
                                !unlimitedFatigue &&
                                candidate.UsedFatigue >= candidate.MaxFatigue)
                            {
                                fatigueEmpty = true;
                                fatiguedMember = slot;
                            }
                        }
                    }
                }

                // 仅在显式激活客户端 GM 调试态（gmModeActive，如 client_gm_mode=1 或 DEBUG_COMMAND 0）时跳过副本难度解锁校验，
                // 避免默认带 GM 工具权限的单机账号绕过正常难度解锁约束。
                if (!character.tutorialActive && !character.gmModeActive && frame.Body.Length >= 3)
                {
#if VANILLA
                    entryValid = entryValid &&
                                 frame.Body[2] <= DungeonPermissionRules.HighestDungeonDifficulty(
                                     services.Characters.DungeonPermissions(accountId),
                                     dungeonId);
#else
                    // s305：101/102/103 隐藏副本（grim_low）DB 里没有任何难度解锁记录，豁免解锁校验，按入口所选的 0..3 难度直接放行
                    // s310：104~109、113（吞噬之穴 + 旧天空之城 6 图）同理豁免。
                    // （frame.Body[2] <= 3 的合法性校验已在上面第 227 行统一做过）。
                    if (!ModSwitches.IsHiddenDungeonExempt(dungeonId))
                    {
                        entryValid = entryValid &&
                                     frame.Body[2] <= DungeonPermissionRules.HighestDungeonDifficulty(
                                         services.Characters.DungeonPermissions(accountId),
                                         dungeonId);
                    }
#endif
                }

                if (!entryValid || !loaded || fatigueEmpty || exhausted || character.dungeon.activeDungeonId != 0)
                {
                    var refusal = new WireFrame
                    {
                        Type = 1,
                        ProtocolId = entryReplyId,
                        Body = exhausted
                            ? [0, 0xAC, exhaustedMember]
                            : partySizeRejected
                                ? [0, 0xAA]
                                : [0, entryValid ? (byte)0x16 : (byte)0x08],
                    };
                    byte[] bytes = codec.EncodeServer(refusal);
                    if (!TcpServer.SendAll(client, bytes))
                        return DispatchResult.Disconnect;

                    if (loaded && fatigueEmpty && !exhausted)
                    {
                        refusal.ProtocolId = (ushort)ClientCommand.START_GAME;
                        refusal.Body = [0, 0x16, fatiguedMember];
                        byte[] notice = codec.EncodeServer(refusal);
                        if (!TcpServer.SendAll(client, notice))
                            return DispatchResult.Disconnect;
                    }

                    // s175：105度深渊召唤活动 —— 拒绝时给玩家一条可见提示（NOTI 12 系统提示，与深渊缺门票提示同格式）。
                    if (hellSummonClosed)
                    {
                        DnfLog.Info("server", $"Citris hell summon closed notice character={character.selectedCharacter.CharacterId} dungeon={dungeonId}");
                        if (HellSummonRules.BuildNotice("【105度深渊召唤活动】未开启，无法进入该副本的深渊派对。", out WireFrame closedNotice))
                        {
                            byte[] closedBytes = codec.EncodeServer(closedNotice);
                            if (!TcpServer.SendAll(client, closedBytes))
                                return DispatchResult.Disconnect;
                        }
                    }
                    else if (hellSummonGoldShort && loaded && !exhausted)
                    {
                        DnfLog.Info("server", $"Citris hell summon gold short notice character={character.selectedCharacter.CharacterId} dungeon={dungeonId}");
                        if (HellSummonRules.BuildNotice($"金币不足：进入该深渊派对需要消耗 {HellSummonRules.EntryGoldCost} 金币。", out WireFrame goldNotice))
                        {
                            byte[] goldBytes = codec.EncodeServer(goldNotice);
                            if (!TcpServer.SendAll(client, goldBytes))
                                return DispatchResult.Disconnect;
                        }
                    }

                    DnfLog.Info(
                        "server",
                        $"Citris dungeon entry rejected character={character.selectedCharacter.CharacterId} dungeon={dungeonId} " +
                        $"loaded={(loaded ? 1u : 0u)} used={current.UsedFatigue} max={current.MaxFatigue} active={character.dungeon.activeDungeonId}");
                    return DispatchResult.Continue;
                }

                character.selectedCharacter = current;
            }

            // s320：已完成新手引导的角色绝不允许进入 10000 新手图：仅回包确认，不改任何对局状态。
            // 原实现放在 activeDungeonId=dungeonId 之后才拒绝返回 → 拒绝后 activeDungeonId 永久残留 10000，角色被判定「副本中」：
            // /gm move area 回「only available in town」、组队邀请 error=3、接受邀请 error=19、无法再进任何副本。
            // 触发场景：克隆/异常角色（tutorial_completed=1 但无引导模块记录）登录后停在城镇 1 区 1（赛丽亚房间），
            // 客户端自动 START_GAME→command 15→SELECT_DUNGEON 10000→服务端拒绝 → 中招（s316-C 真机 4 开时 Test3Nec/Test4Nec 实测）。
            if (!character.tutorialActive &&
                services.TutorialDungeon.Valid &&
                dungeonId == services.TutorialDungeon.DungeonId)
            {
                var refuse = new WireFrame
                {
                    Type = 1,
                    ProtocolId = entryReplyId,
                    Body = WorldAndPvpPackets.BuildCommandOk(),
                };
                byte[] refuseBytes = codec.EncodeServer(refuse);
                if (!TcpServer.SendAll(client, refuseBytes))
                    return DispatchResult.Disconnect;
                DnfLog.Info("server", $"Citris command 16 tutorial dungeon {dungeonId} REFUSED (tutorial inactive) - experiment");
                // 拒绝后把仍在城镇的会话从「选图态 (activity=1, 不可见)」恢复回城镇可见态，否则组队邀请 error=3、对方邀请 error=19。
                return enterTownPresence(false) ? DispatchResult.Continue : DispatchResult.Disconnect;
            }

            if (!clearTowerItems(true))
                return DispatchResult.Disconnect;
            if (!recoverStamina(false, true, true))
                return DispatchResult.Disconnect;

            DungeonWorldState world = character.dungeon.World();
            character.dungeon.activeDungeonId = dungeonId;
            services.ResetConsumableCooldownsOnDungeonExit(character.selectedCharacter.CharacterId);
            character.dungeon.partyLoading = null;
            // 每次开启新副本对局时将动态对象 UID 归位至安全高位基址（>= 10000），彻底避开同频道玩家 ActorId 区间 [1, 9999]，并防止连续多局刷图耗尽 16 位 UID 空间。
            world.nextDungeonObjectId = Math.Max(
                DungeonWorldState.MinRuntimeObjectId,
                unchecked((ushort)(character.selectedActorId + 1)));
            if (partyEntry)
            {
                foreach (PartyEntryMember member in entryMembers.Members)
                {
                    if (member.Connection is not null)
                    {
                        services.ResetConsumableCooldownsOnDungeonExit(member.State.CharacterId);
                        world.nextDungeonObjectId = Math.Max(
                            world.nextDungeonObjectId,
                            unchecked((ushort)(member.Connection.ActorId + 1)));
                    }
                }
            }

            character.dungeon.weaknessExempt = entryRequirement.WeaknessExempt || character.tutorialActive;
            character.dungeon.weaknessApplied = false;
            character.dungeon.dungeonUsesFatigue = entryRequirement.UsesFatigue;
            character.dungeon.dungeonUsesCof = entryRequirement.UsesCof;
            character.dungeon.specialEntry = requestedSpecial;
            character.dungeon.dungeonMode = requestedMode;
            character.dungeon.towerFloor = character.dungeon.specialEntry.TowerMaps.Count == 0 ? (ushort)0 : (ushort)1;
            character.dungeon.towerCube = entryRequirement.TowerCube;
            character.dungeon.towerConsumablesOnly = entryRequirement.TowerConsumablesOnly;

            world.towerStageState = 0;
            world.towerFloorStartMs = 0;
            world.towerSettlementDeadline = 0;
            world.towerSettlementFailed = false;
            world.RevivalsUsed = 0;
            world.RevivalLimit = entryRequirement.CoinLimit;
            world.HellRevivalLimit = entryRequirement.HellCoinLimit;
            world.HellCleared = false;
            world.HellActive = requestedMode == 1;
            world.HellAncient = false;
            world.HellProgress = null;
            world.HellDifficulty = 0;
            world.hellMonsters.Clear();
            world.hellGroups.Clear();
            world.bossHunt.Clear();
            world.questRoom = default;
            world.mazeScript = string.Empty;
            world.EventMonsterPlanKnown = false;
            world.EventMonsterPlan.Clear();
            world.clearConditionProgress.Clear();
            world.clearConditionRooms.Clear();
            world.dummyRoute.Clear();
            world.dummyPosition = 0;
            world.reloadRooms.Clear();
            world.dummyBosses.Clear();
            character.dungeon.CharacterRevivalLimit = entryRequirement.CharacterCoinLimit;
            character.dungeon.CharacterRevivalsUsed = 0;
            character.dungeon.towerReward = new TowerRewardState();

            // 进图开启全新对局：清理上一次进入同 ID 地下城残留的房间运行时状态。
            world.roomLiveUids.Clear();
            world.roomMaps.Clear();
            world.roomSeeds.Clear();
            world.monsterRoom.Clear();
            world.groundGold.Clear();
            world.groundItems.Clear();
            world.runtimeToTemplate.Clear();
            world.runtimeToLevel.Clear();
            world.runtimeToKind.Clear();
            world.runtimeToCamp.Clear();
            world.runtimeDropCounts.Clear();
            world.conditionalMonsters.Clear();
            character.dungeon.activeExperienceWeight = 0f;
            character.dungeon.activeBasisLevel = 0;
            world.dungeonKillCount = 0;
            Array.Clear(world.dungeonKillsByKind);
            world.championMarks = 0;
            character.dungeon.clearCards = new ClearCards();
            character.dungeon.clearExperienceAwarded = false;
            character.dungeon.eventDungeonTicketConsumed = false;
            character.dungeon.eventDungeonRewardAwarded = false;
            world.Altar = null;
            character.dungeon.clearQuestScore = -1;
            character.dungeon.lockedStyleScore = -1;
            character.dungeon.lockedTechnicScore = -1;
            character.dungeon.rewardedClearQuests.Clear();
            world.bossChecks.Clear();
            world.bossClearDeadline = 0;
            world.bossClearRoom = 0;
            world.dungeonClearSent = false;
            world.SecretShop = new SecretShopPlan();
            character.dungeon.playResultSent = false;
            world.roomPlayStarted = 0;
            world.dungeonPlayMs = 0;
            character.dungeon.dungeonDifficulty = frame.Body.Length >= 3 ? frame.Body[2] : (byte)0;
            world.currentRoomKey = 0;
            world.cofRooms.Clear();

            if (_frontend.SupportsBootstrapTutorial && character.moduleDungeonSelectPending)
            {
                character.moduleDungeonSelectPending = false;
                if (!character.tutorialActive)
                {
                    var moduleReply = new WireFrame
                    {
                        Type = 1,
                        ProtocolId = entryReplyId,
                        Body = WorldAndPvpPackets.BuildCommandOk(),
                    };
                    byte[] bytes = codec.EncodeServer(moduleReply);
                    TcpServer.SendAll(client, bytes);
                    DnfLog.Info("server", $"Citris module-generated command 16 acknowledged dungeon={dungeonId}");
                    return DispatchResult.Continue;
                }

                DnfLog.Info("server", $"Citris module-generated command 16 promoted to tutorial dungeon={dungeonId}");
            }

            // 成功进入副本通过通知 28/29 推进，不回发命令 16 响应包；拒绝时才返回 body[0]=0 错误码。
            const bool responseSent = true;
            DnfLog.Info(
                "server",
                $"Citris command 16 handled ok=1 dungeon={dungeonId} tutorial={(character.tutorialActive ? 1u : 0u)} (no reply sent by design)");

            var questMembers = new List<CharacterRecord>();
            var completedQuests = new HashSet<ushort>();
            if (partyEntry)
            {
                foreach (PartyEntryMember member in entryMembers.Members)
                {
                    if (member.Connection is null)
                        continue;

                    if (!services.Characters.Get(member.State.AccountId, member.State.Slot, out CharacterRecord record) ||
                        record.CharacterId != member.State.CharacterId)
                    {
                        entryValid = false;
                        break;
                    }
                    questMembers.Add(record);
                }
            }
            else
            {
                questMembers.Add(character.selectedCharacter);
            }

            foreach (CharacterRecord member in questMembers)
            {
                foreach (ushort q in services.Characters.CompletedQuests(member.CharacterId))
                    completedQuests.Add(q);
            }

            byte mazeIndex = 0;
            string mazeScript = string.Empty;
            if (!character.tutorialActive && character.dungeon.towerFloor == 0)
            {
                if (requestedMode == 1)
                {
                    mazeScript = hellAdmissionScript;
                    mazeIndex = hellAdmissionMaze;
                    entryValid = entryValid && !string.IsNullOrEmpty(mazeScript);
                }
                else
                {
                    entryValid = entryValid &&
                                 DungeonLoader.SelectDungeonMaze(
                                     entryScript,
                                     character.dungeon.dungeonDifficulty,
                                     false,
                                     questMembers,
                                     completedQuests,
                                     out mazeScript,
                                     out mazeIndex,
                                     false,
                                     services.QuestCatalog);
                }
            }

            TutorialDungeonDefinition? dungeon = null;
            TutorialDungeonDefinition loadedDungeon = new();
            if (character.tutorialActive &&
                services.TutorialDungeon.Valid &&
                dungeonId == services.TutorialDungeon.DungeonId)
            {
                loadedDungeon = services.TutorialDungeon.Clone();
                dungeon = loadedDungeon;
            }
            else if (dungeonId != 0 && services.Pvf is not null && services.Pvf.Ok)
            {
                bool loaded = character.dungeon.towerFloor != 0
                    ? DungeonLoader.LoadSpecialRoom(
                        services.Pvf,
                        dungeonId,
                        character.dungeon.specialEntry.TowerMaps[0],
                        out loadedDungeon)
                    : DungeonLoader.LoadDungeon(
                        services.Pvf,
                        dungeonId,
                        out loadedDungeon,
                        mazeScript);

                loadedDungeon.MazeIndex = mazeIndex;
                if (loaded)
                    dungeon = loadedDungeon;
            }

            bool TryResolveRandomHellSpecial(string singleMazeScript, bool bypassQuest, out SpecialDungeonEntry found)
            {
                found = new SpecialDungeonEntry();
                if (services.Pvf is null || string.IsNullOrEmpty(singleMazeScript))
                    return false;

                var wmpIds = new List<ushort>();
                string wmpList = services.Pvf.ReadText("worldmap/worldmap.lst");
                DungeonLoader.ParseDungeonIds(wmpList, wmpIds);
                foreach (ushort wid in wmpIds)
                {
                    if (!DungeonLoader.FindListPath(wmpList, wid, out string wpath))
                        continue;

                    if (DungeonEntryRules.ReadHellEntry(
                            singleMazeScript,
                            services.Pvf.ReadText("worldmap/" + DungeonLoader.LowerPath(wpath)),
                            dungeonId,
                            [],
                            out found,
                            ticket: false,
                            bypassQuest: bypassQuest))
                    {
                        return true;
                    }
                }

                return false;
            }

            string randomHellCandidateScript = entryScript;
            if (dungeon is not null &&
                entryValid &&
                requestedMode != 1 &&
                !character.tutorialActive &&
                character.dungeon.towerFloor == 0 &&
                DungeonLoader.SelectDungeonMaze(
                    entryScript,
                    character.dungeon.dungeonDifficulty,
                    false,
                    questMembers,
                    completedQuests,
                    out string preselectedHellScript,
                    out _,
                    true,
                    services.QuestCatalog))
            {
                randomHellCandidateScript = preselectedHellScript;
            }
            else if (!string.IsNullOrEmpty(mazeScript))
            {
                randomHellCandidateScript = mazeScript;
            }

            if (dungeon is not null && partyEntry)
                entryValid = entryValid && prepareRandomHell(dungeon, entryMembers, randomHellCandidateScript);

            if (dungeon is not null &&
                entryValid &&
                !world.HellActive &&
                !character.tutorialActive &&
                character.dungeon.towerFloor == 0 &&
                services.Pvf is not null &&
                (character.gmForceHellNext || character.gmHellLuckPoint >= 0))
            {
                bool triggerGmHell = character.gmForceHellNext ||
                                     (character.gmHellLuckPoint > 0 &&
                                      (character.gmHellLuckPoint >= 100 ||
                                       DungeonRandom.NextUInt32Inclusive(Random.Shared, 0, 99) < (uint)character.gmHellLuckPoint));
                if (triggerGmHell &&
                    TryResolveRandomHellSpecial(randomHellCandidateScript, bypassQuest: true, out SpecialDungeonEntry gmSpecial))
                {
                    character.dungeon.specialEntry = gmSpecial;
                    world.HellActive = true;
                    character.gmForceHellNext = false;
                    DnfLog.Info(
                        "server",
                        $"Citris GM hell triggered dungeon={dungeon.DungeonId} sealMap={gmSpecial.SealMap} seal={gmSpecial.SealX},{gmSpecial.SealY}");
                }
            }

            if (dungeon is not null && entryValid && requestedMode != 1 && world.HellActive)
            {
                if (DungeonLoader.SelectDungeonMaze(
                        entryScript,
                        character.dungeon.dungeonDifficulty,
                        false,
                        questMembers,
                        completedQuests,
                        out mazeScript,
                        out mazeIndex,
                        true,
                        services.QuestCatalog) &&
                    DungeonLoader.LoadDungeon(services.Pvf!, dungeonId, out loadedDungeon, mazeScript) &&
                    TryResolveRandomHellSpecial(mazeScript, bypassQuest: true, out SpecialDungeonEntry syncedSpecial))
                {
                    character.dungeon.specialEntry = syncedSpecial;
                    loadedDungeon.MazeIndex = mazeIndex;
                    dungeon = loadedDungeon;
                }
                else
                {
                    entryValid = false;
                    dungeon = null;
                }
            }

            if (world.HellActive)
            {
                entryValid = entryValid &&
                             services.Pvf is not null &&
                             HellPartyRoomBuilder.SelectHellDifficulty(services.Pvf, requestedMode == 1, ref world.HellDifficulty);
                entryValid = entryValid &&
                             services.Pvf is not null &&
                             DungeonLoader.LoadSpecialRoom(
                                 services.Pvf,
                                 dungeonId,
                                 character.dungeon.specialEntry.SealMap,
                                 out TutorialDungeonDefinition sealRoom) &&
                              ApplySealIfStartMatches(ref dungeon, sealRoom, character.dungeon.specialEntry);
            }

            static bool ApplySealIfStartMatches(
                ref TutorialDungeonDefinition? current,
                TutorialDungeonDefinition sealRoom,
                SpecialDungeonEntry special)
            {
                if (current is not null &&
                    current.StartX == special.SealX &&
                    current.StartY == special.SealY)
                {
                    TutorialDungeonDefinition copy = current.Clone();
                    copy.MapId = sealRoom.MapId;
                    copy.Monsters = sealRoom.Monsters;
                    current = copy;
                }
                return true;
            }

            if (!entryValid || dungeon is null)
            {
                character.dungeon.activeDungeonId = 0;
                var refusal = new WireFrame
                {
                    Type = 1,
                    ProtocolId = entryReplyId,
                    Body = [0, 0x08],
                };
                byte[] refusalBytes = codec.EncodeServer(refusal);
                if (!TcpServer.SendAll(client, refusalBytes))
                    return DispatchResult.Disconnect;

                DnfLog.Err(
                    "server",
                    $"Citris dungeon entry unavailable dungeon={dungeonId} valid={(entryValid ? 1u : 0u)} " +
                    $"loaded={(dungeon is not null ? 1u : 0u)} tower={(character.dungeon.dungeonUsesFatigue ? 0u : 1u)}");
                return DispatchResult.Continue;
            }

            if (character.dungeon.siegeFight is not null)
            {
                uint level = 1;
                foreach (CharacterRecord member in questMembers)
                    level = Math.Max(level, member.Level);
                level = Math.Min(level, 200u);

                dungeon.BasisLevel = (byte)level;
                foreach (DungeonMonsterDefinition monster in dungeon.Monsters)
                    monster.Level = (byte)level;

                DnfLog.Info("server", $"Citris village monster level dungeon={dungeonId} members={questMembers.Count} level={level}");
            }

            TutorialDungeonDefinition runDungeon = dungeon.Clone();
            if (!character.tutorialActive && character.dungeon.towerFloor == 0 && services.Pvf is not null)
            {
                if (DungeonLoader.FindListPath(services.Pvf.ReadText("dungeon/dungeon.lst"), dungeonId, out string bossPath))
                {
                    string bossSource = string.IsNullOrEmpty(runDungeon.MazeScript)
                        ? services.Pvf.ReadText("dungeon/" + DungeonLoader.LowerPath(bossPath))
                        : runDungeon.MazeScript;

                    if (DungeonLoader.ChooseBossMap(bossSource, out byte chosenBossX, out byte chosenBossY))
                    {
                        runDungeon.BossX = chosenBossX;
                        runDungeon.BossY = chosenBossY;
                    }
                }
            }

            dungeon = runDungeon;
            world.mazeScript = runDungeon.MazeScript;
            world.BossX = dungeon.BossX;
            world.BossY = dungeon.BossY;
            DnfLog.Info("server", $"Citris dungeon run boss dungeon={dungeonId} cell={world.BossX},{world.BossY}");

            bool sent = responseSent;
            if (sent)
            {
                character.dungeon.dungeonFatigueCharged = false;
                character.dungeon.activeExperienceWeight = dungeon.ExperienceWeight;
                character.dungeon.activeBasisLevel = dungeon.BasisLevel;

                if (!character.tutorialActive &&
                    character.dungeon.towerFloor == 0 &&
                    (services.Pvf is null ||
                     !DungeonLoader.BuildBossHuntPlan(services.Pvf, dungeon, world.bossHunt) ||
                     !DungeonLoader.BuildDummyRoute(services.Pvf, dungeon, world.dummyRoute)))
                {
                    dungeon.Valid = false;
                    DnfLog.Err("server", $"Citris boss hunt plan rejected dungeon={dungeonId}");
                }

                if (dungeon.Valid &&
                    !character.tutorialActive &&
                    character.dungeon.towerFloor == 0 &&
                    !world.HellActive &&
                    questMembers.Count == 1)
                {
                    if (services.Pvf is null ||
                        !DungeonLoader.BuildQuestRoom(
                            services.Pvf,
                            dungeon,
                            services.QuestCatalog,
                            questMembers,
                            out QuestRoomOverride questRoom))
                    {
                        dungeon.Valid = false;
                    }
                    else
                    {
                        world.questRoom = questRoom;
                    }
                }

                byte roomMembers = partyEntry
                    ? (byte)entryMembers.Members.Count(static m => m.Connection is not null)
                    : (byte)1;
                List<BoundObjectDrop> objectDrops = prepareObjectDrops(dungeon, false, roomMembers);

                if (entryRequirement.IsAltar)
                {
                    dungeon.Valid = dungeon.Valid &&
                                    services.Pvf is not null &&
                                    QuestRules.QuestNumbers(QuestRules.ReadQuestFields(entryScript), "[blood max round]", out List<int> maximum) &&
                                    maximum.Count == 1 &&
                                    maximum[0] == 15 &&
                                    DungeonLoader.FindListPath(services.Pvf.ReadText("map/map.lst"), dungeon.MapId, out string altarMapPath) &&
                                    AltarWaveRules.ReadAltarWavePlan(
                                        services.Pvf.ReadText("map/" + DungeonLoader.LowerPath(altarMapPath)),
                                        false,
                                        out _) &&
                                    dungeon.Monsters.Count == 0;
                }

                if (!dungeon.Valid)
                {
                    character.dungeon.activeDungeonId = 0;
                    var refusal = new WireFrame
                    {
                        Type = 1,
                        ProtocolId = entryReplyId,
                        Body = [0, 0x08],
                    };
                    byte[] bytes = codec.EncodeServer(refusal);
                    return TcpServer.SendAll(client, bytes) ? DispatchResult.Continue : DispatchResult.Disconnect;
                }

                if (!character.dungeon.dungeonFatigueCharged && character.selectedCharacterValid)
                {
                    ushort chargedUsed = character.selectedCharacter.UsedFatigue;
                    ushort chargedRemaining = character.selectedCharacter.Fatigue;
                    ushort chargedMaximum = character.selectedCharacter.MaxFatigue;
                    ushort chargedPrevious = character.selectedCharacter.UsedFatigue;
                    var changedTickets = new List<CharacterItem>();
                    // s175：105度深渊召唤活动金币扣费后的余额同步（与深渊邀请函 changedTickets 分开，避免污染 eventDungeonTicketConsumed 语义）。
                    var summonGoldSync = new List<CharacterItem>();
                    var summonGoldMemberFrames = new List<(TownPresence.Connection Connection, WireFrame Frame)>();

                    bool ChargeEntry()
                    {
                        if (entryRequirement.IsAltar)
                        {
                            var members = new (long AccountId, long CharacterId)[4];
                            if (partyEntry)
                            {
                                entryLock = services.Parties.LockEntry(services.Town, character.actorConnection, entryMembers);
                                if (!entryLock.OwnsLock)
                                    return false;

                                for (int i = 0; i < 4; i++)
                                {
                                    PartyEntryMember m = entryMembers.Members[i];
                                    if (m.Connection is null)
                                        continue;

                                    if (!services.Characters.Get(m.State.AccountId, m.State.Slot, out CharacterRecord current) ||
                                        current.CharacterId != m.State.CharacterId)
                                    {
                                        return false;
                                    }

                                    members[i] = (m.State.AccountId, m.State.CharacterId);
                                    entryCharges.Add(new DungeonEntryCharge
                                    {
                                        Account = m.State.AccountId,
                                        Character = m.State.CharacterId,
                                        UsesFatigue = false,
                                        Used = current.UsedFatigue,
                                        Remaining = current.Fatigue,
                                        Maximum = current.MaxFatigue,
                                    });
                                }
                            }
                            else
                            {
                                members[hostSlot] = (accountId, character.selectedCharacter.CharacterId);
                            }

                            var counts = new uint[4];
                            if (services.Pvf is null ||
                                !AltarRules.ReadAltarAdmissionRules(
                                    services.Pvf.ReadText("etc/serverparameter.etc"),
                                    out AltarAdmissionRules admission) ||
                                !services.Characters.AllocateAltarRewardRun(members, out long run, admission, counts))
                            {
                                if (services.Characters.ReadAltarEntryCounts(character.selectedCharacter.CharacterId, out uint rejectedDaily, out _))
                                {
                                    DnfLog.Info(
                                        "server",
                                        $"Citris altar entry rejected character={character.selectedCharacter.CharacterId} daily={rejectedDaily} " +
                                        $"limit={AltarAdmissionRules.DailyEntryLimit}");
                                }
                                return false;
                            }

                            var altar = new AltarRunState(run, 15)
                            {
                                SoloSeat = hostSlot,
                            };
                            Array.Copy(counts, altar.Entries, 4);
                            for (byte i = 0; i < 4; i++)
                            {
                                if (members[i].CharacterId != 0)
                                {
                                    altar.Accounts[i] = members[i].AccountId;
                                    altar.Finish.AddMember(i, members[i].CharacterId);
                                }
                            }

                            world.Altar = altar;
                            return true;
                        }

                        if (!partyEntry && !entryRequirement.VillageRevenge)
                        {
                            return services.Characters.ChargeDungeonEntry(
                                character.selectedCharacter.CharacterId,
                                entryCosts,
                                out chargedUsed,
                                out chargedRemaining,
                                out chargedMaximum,
                                out chargedPrevious,
                                changedTickets,
                                character.dungeon.dungeonUsesFatigue,
                                entryRequirement.DimensionGroup,
                                entryRequirement.DailyEntryLimit);
                        }

                        if (partyEntry)
                        {
                            entryLock = services.Parties.LockEntry(services.Town, character.actorConnection, entryMembers);
                            if (!entryLock.OwnsLock)
                                return false;

                            foreach (PartyEntryMember member in entryMembers.Members)
                            {
                                if (member.Connection is null)
                                    continue;

                                entryCharges.Add(new DungeonEntryCharge
                                {
                                    VillageRevenge = entryRequirement.VillageRevenge,
                                    Account = member.State.AccountId,
                                    Character = member.State.CharacterId,
                                    Costs = [.. entryCosts],
                                    UsesFatigue = character.dungeon.dungeonUsesFatigue,
                                    DimensionGroup = entryRequirement.DimensionGroup,
                                    DailyEntryLimit = entryRequirement.DailyEntryLimit,
                                });
                            }
                        }
                        else
                        {
                            entryCharges.Add(new DungeonEntryCharge
                            {
                                Account = accountId,
                                Character = character.selectedCharacter.CharacterId,
                                Costs = [.. entryCosts],
                                UsesFatigue = character.dungeon.dungeonUsesFatigue,
                                VillageRevenge = true,
                            });
                        }

                        if (!services.Characters.ChargePartyDungeonEntry(entryCharges))
                            return false;

                        DungeonEntryCharge? leaderCharge = null;
                        foreach (DungeonEntryCharge charge in entryCharges)
                        {
                            if (charge.Character == character.selectedCharacter.CharacterId)
                            {
                                leaderCharge = charge;
                                break;
                            }
                        }

                        if (leaderCharge is null)
                            return false;

                        chargedUsed = leaderCharge.Used;
                        chargedRemaining = leaderCharge.Remaining;
                        chargedMaximum = leaderCharge.Maximum;
                        chargedPrevious = leaderCharge.PreviousUsed;
                        if (!partyEntry)
                            changedTickets = leaderCharge.Changed;
                        return true;
                    }

                    if (ChargeEntry())
                    {
                        if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord refreshed) ||
                            refreshed.CharacterId != character.selectedCharacter.CharacterId)
                        {
                            return DispatchResult.Disconnect;
                        }

                        character.selectedCharacter.DimensionRemaining = refreshed.DimensionRemaining;
                        character.selectedCharacter.RevengeRemaining = refreshed.RevengeRemaining;
                        if (entryRequirement.IsAltar)
                        {
                            character.selectedCharacter.Gold = refreshed.Gold;
                            if (!partyEntry)
                                changedTickets.Add(new CharacterItem { Space = 0, SlotIndex = 0, ItemKey = 0, ItemCount = refreshed.Gold });
                        }

                        // s175：105度深渊召唤活动 —— 每次进入这 10 张图的深渊派对，每个进入成员各扣 200,000 金币。
                        // 管家「免门票模式」只免深渊邀请函（entryCosts），不豁免这笔金币；扣费已在上方校验阶段预检过余额。
                        if (hellSummonDungeon && entryRequirement.UsesFatigue)
                        {
                            var payers = new List<long>();
                            if (partyEntry)
                            {
                                foreach (PartyEntryMember member in entryMembers.Members)
                                {
                                    if (member.Connection is not null)
                                        payers.Add(member.State.CharacterId);
                                }
                            }
                            else
                            {
                                payers.Add(character.selectedCharacter.CharacterId);
                            }

                            bool goldPaid = payers.Count > 0 &&
                                            services.Characters.ChargeHellSummonGold(payers, HellSummonRules.EntryGoldCost);
                            DnfLog.Info(
                                "server",
                                $"Citris hell summon gold charge dungeon={dungeonId} payers={payers.Count} amount={HellSummonRules.EntryGoldCost} paid={(goldPaid ? 1u : 0u)}");
                            if (goldPaid)
                            {
                                if (!partyEntry)
                                {
                                    if (services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord goldRefreshed) &&
                                        goldRefreshed.CharacterId == character.selectedCharacter.CharacterId)
                                    {
                                        character.selectedCharacter.Gold = goldRefreshed.Gold;
                                        summonGoldSync.Add(new CharacterItem { Space = 0, SlotIndex = 0, ItemKey = 0, ItemCount = goldRefreshed.Gold });
                                    }
                                }
                                else
                                {
                                    foreach (PartyEntryMember member in entryMembers.Members)
                                    {
                                        if (member.Connection is null)
                                            continue;
                                        if (!services.Characters.Get(member.State.AccountId, member.State.Slot, out CharacterRecord goldMember) ||
                                            goldMember.CharacterId != member.State.CharacterId)
                                            continue;
                                        if (goldMember.CharacterId == character.selectedCharacter.CharacterId)
                                            character.selectedCharacter.Gold = goldMember.Gold;
                                        summonGoldMemberFrames.Add((
                                            member.Connection,
                                            new WireFrame
                                            {
                                                Type = 0,
                                                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                                                Body = InventoryPackets.BuildInventorySync(0,
                                                [
                                                    new CharacterItem { Space = 0, SlotIndex = 0, ItemKey = 0, ItemCount = goldMember.Gold },
                                                ]),
                                            }));
                                    }
                                }
                            }
                            else
                            {
                                DnfLog.Err("server", $"Citris hell summon gold charge failed dungeon={dungeonId} character={character.selectedCharacter.CharacterId}");
                            }
                        }

                        if (changedTickets.Count > 0)
                        {
                            var inventory = new WireFrame
                            {
                                Type = 0,
                                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                                Body = InventoryPackets.BuildInventorySync(0, changedTickets),
                            };
                            byte[] bytes = codec.EncodeServer(inventory);
                            if (!TcpServer.SendAll(client, bytes))
                                return DispatchResult.Disconnect;
                        }

                        // s175：105度深渊召唤活动金币扣费后的余额同步（单人：本连接；组队：每个进入成员各发一帧）。
                        if (summonGoldSync.Count > 0)
                        {
                            var goldInventory = new WireFrame
                            {
                                Type = 0,
                                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                                Body = InventoryPackets.BuildInventorySync(0, summonGoldSync),
                            };
                            byte[] goldBytes = codec.EncodeServer(goldInventory);
                            if (!TcpServer.SendAll(client, goldBytes))
                                return DispatchResult.Disconnect;
                        }

                        foreach ((TownPresence.Connection connection, WireFrame memberFrame) in summonGoldMemberFrames)
                        {
                            if (!services.Town.Send(connection, memberFrame))
                                return DispatchResult.Disconnect;
                        }
                        if (summonGoldMemberFrames.Count > 0 && !flushTownPresence())
                            return DispatchResult.Disconnect;

                        character.selectedCharacter.UsedFatigue = chargedUsed;
                        character.selectedCharacter.Fatigue = chargedRemaining;
                        character.selectedCharacter.MaxFatigue = chargedMaximum;
                        character.dungeon.dungeonFatigueCharged = true;
                        character.dungeon.eventDungeonTicketConsumed = changedTickets.Count > 0;
                        character.dungeon.pendingCreatureExperience = character.dungeon.dungeonUsesFatigue ? 1u : 0u;

                        DnfLog.Info(
                            "server",
                            $"Citris dungeon entry fatigue charged used={chargedUsed} max={chargedMaximum} remaining={chargedRemaining} (36/120 suppressed)");

                        // 事件 41 角色日：与原版 FatigueUp 一致，进本扣疲劳也走 _processCharacterDayEvent。
                        if (chargedUsed > chargedPrevious)
                            services.NotifyCharacterDayFatigue(character.selectedCharacter, chargedPrevious, chargedUsed);

                        if (partyEntry && entryCharges is not null)
                        {
                            foreach (DungeonEntryCharge charge in entryCharges)
                            {
                                if (charge.Character == character.selectedCharacter.CharacterId ||
                                    charge.Used <= charge.PreviousUsed)
                                    continue;
                                if (!services.Characters.TryGetCharacterJob(charge.Character, out byte memberJob))
                                    continue;
                                // 非队长成员：本地缓存里没有其完整记录，按 CharacterId+Job 构造最小记录做判定。
                                var memberRecord = new CharacterRecord { CharacterId = charge.Character, Job = memberJob };
                                services.NotifyCharacterDayFatigue(memberRecord, charge.PreviousUsed, charge.Used);
                            }
                        }
                    }
                    else
                    {
                        DnfLog.Err(
                            "server",
                            $"Citris dungeon entry fatigue charge failed character={character.selectedCharacter.CharacterId}");
                        character.dungeon.activeDungeonId = 0;

                        if (entryCosts.Count > 0)
                        {
                            List<ushort> missing = MissingHellTicketsForSession(
                                entryCosts,
                                character.selectedCharacter.CharacterId,
                                hostSlot,
                                partyEntry ? entryMembers : null);

                            if (missing.Count > 0)
                            {
                                var messages = new List<WireFrame>();
                                if (requestedMode == 1 &&
                                    !BuildHellEntryMessagesForSession(
                                        entryCosts,
                                        character.selectedCharacter,
                                        missing,
                                        partyEntry ? entryMembers : null,
                                        out messages))
                                {
                                    DnfLog.Warn("server", $"Citris hell ticket shortage message build failed dungeon={dungeonId}");
                                    messages = [];
                                }

                                ByteBuffer failure;
                                if (requestedMode == 1)
                                {
                                    failure = new ByteBuffer(3 + missing.Count * 2);
                                    failure.U8(0);
                                    failure.U8(27);
                                    failure.U8((byte)missing.Count);
                                    foreach (ushort slot in missing)
                                        failure.U16(slot);
                                }
                                else
                                {
                                    // DNF.exe @ 0x00412344 (OP 16 SELECT_DUNGEON, err=0x11) 严格按 3 字节定长读取：
                                    // [u8 ok=0][u8 err=0x11][u8 seatIndex(0..3)]，随后据此弹出
                                    // dnf.str[2100]「[%s]缺少[%s]%d个， 无法进入[%s]」并执行 0x0041270B 解锁选图界面；
                                    // 若误发 count(=1) 会被当成 SeatIndex=1 导致单人 GetMemberBySeatIndex(1)==NULL 跳过解锁而卡死。
                                    byte missingSeat = missing[0] < 4 ? (byte)missing[0] : (byte)0;
                                    failure = new ByteBuffer(3);
                                    failure.U8(0);
                                    failure.U8(0x11);
                                    failure.U8(missingSeat);
                                }

                                var ticketRefusal = new WireFrame
                                {
                                    Type = 1,
                                    ProtocolId = entryReplyId,
                                    Body = failure.Raw(),
                                };

                                entryLock?.Dispose();
                                entryLock = null;

                                if (partyEntry)
                                {
                                    foreach (PartyEntryMember member in entryMembers.Members)
                                    {
                                        if (member.Connection is null)
                                            continue;

                                        foreach (WireFrame message in messages)
                                        {
                                            if (!services.Town.Send(member.Connection, message))
                                                return DispatchResult.Disconnect;
                                        }

                                        if (!services.Town.Send(member.Connection, ticketRefusal))
                                            return DispatchResult.Disconnect;
                                    }

                                    if (!flushTownPresence())
                                        return DispatchResult.Disconnect;
                                }
                                else
                                {
                                    foreach (WireFrame message in messages)
                                    {
                                        byte[] bytes = codec.EncodeServer(message);
                                        if (!TcpServer.SendAll(client, bytes))
                                            return DispatchResult.Disconnect;
                                    }

                                    byte[] replyBytes = codec.EncodeServer(ticketRefusal);
                                    if (!TcpServer.SendAll(client, replyBytes))
                                        return DispatchResult.Disconnect;
                                }

                                DnfLog.Info("server", $"Citris dungeon ticket shortage dungeon={dungeonId} mode={requestedMode} missingMembers={missing.Count}");
                                return DispatchResult.Continue;
                            }
                        }

                        byte fallbackError = entryRequirement.IsAltar ? (byte)10 : (byte)0x16;
                        var refusal = new WireFrame
                        {
                            Type = 1,
                            ProtocolId = entryReplyId,
                            Body = [0, fallbackError],
                        };
                        if (partyEntry)
                        {
                            entryLock?.Dispose();
                            entryLock = null;
                            foreach (PartyEntryMember member in entryMembers.Members)
                            {
                                if (member.Connection is not null && !services.Town.Send(member.Connection, refusal))
                                    return DispatchResult.Disconnect;
                            }
                            if (!flushTownPresence())
                                return DispatchResult.Disconnect;
                        }
                        else
                        {
                            byte[] refusalBytes = codec.EncodeServer(refusal);
                            if (!TcpServer.SendAll(client, refusalBytes))
                                return DispatchResult.Disconnect;
                        }

                        if (services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current) &&
                            character.dungeon.dungeonUsesFatigue &&
                            current.UsedFatigue >= current.MaxFatigue)
                        {
                            refusal.ProtocolId = (ushort)ClientCommand.START_GAME;
                            refusal.Body = [0, 0x16, 0];
                            byte[] notice = codec.EncodeServer(refusal);
                            if (!TcpServer.SendAll(client, notice))
                                return DispatchResult.Disconnect;
                        }

                        return DispatchResult.Continue;
                    }
                }

                if (!ignoredModuleRequest)
                {
                    services.Town.EnterDungeon(character.actorConnection);
                    if (!flushTownPresence())
                        return DispatchResult.Disconnect;
                }

                if (character.tutorialActive)
                {
                    var stateNotice = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = (ushort)ServerNotification.USER_STATE,
                        Body = WorldAndPvpPackets.BuildUserState(character.selectedActorId, 1),
                    };
                    byte[] stateBytes = codec.EncodeServer(stateNotice);
                    bool stateSent = TcpServer.SendAll(client, stateBytes);
                    DnfLog.Info(
                        "server",
                        $"Citris tutorial dungeon-state notification 3 sent ok={(stateSent ? 1u : 0u)} body={stateNotice.Body.Length}");
                }

                ushort entryUidBefore = world.nextDungeonObjectId;
                var towerInfo = new ByteBuffer(6);
                towerInfo.U32(dungeonId);
                towerInfo.U16((ushort)character.dungeon.specialEntry.TowerMaps.Count);

                uint startRoomSeedKey = character.dungeon.towerFloor != 0
                    ? character.dungeon.towerFloor
                    : DungeonLoader.RoomKey(dungeon.DungeonId, dungeon.StartX, dungeon.StartY);

                (ushort ProtocolId, byte[] Body)[] notifications =
                [
                    (
                        2,
                        WorldAndPvpPackets.BuildCharacterDetails(
                            character.selectedCharacter,
                            character.selectedActorId,
                            services.Characters.ListItems(character.selectedCharacter.CharacterId),
                            channelId)
                    ),
                    ((ushort)ServerNotification.HOST_INFO, [hostSlot]),
                    (
                        27,
                        character.tutorialActive
                            ? DungeonAndTowerPackets.BuildTutorialSelection(1)
                            : BuildHellSelectionForSession(
                                character.selectedCharacter,
                                world.HellProgress is not null ? world.HellProgress.Percent() : 0u,
                                partyEntry ? entryMembers : null,
                                hostSlot,
                                false,
                                out _)
                    ),
                    (
                        character.dungeon.towerFloor != 0 ? (ushort)154 : (world.Altar is not null ? (ushort)226 : (ushort)28),
                        character.dungeon.towerFloor != 0
                            ? towerInfo.Raw()
                            : DungeonAndTowerPackets.BuildTutorialDungeonInfo(
                                dungeon,
                                character.dungeon.dungeonDifficulty,
                                character.dungeon.specialEntry.SealX,
                                character.dungeon.specialEntry.SealY)
                    ),
                    (
                        character.dungeon.towerFloor != 0 ? (ushort)155 : (world.Altar is not null ? (ushort)225 : (ushort)29),
                        DungeonAndTowerPackets.BuildTutorialStartMap(
                            dungeon,
                            world.RoomSeed(startRoomSeedKey),
                            ref world.nextDungeonObjectId,
                            world.runtimeToTemplate,
                            null,
                            false,
                            world.runtimeToLevel,
                            world.bossChecks,
                            world.runtimeToKind,
                            objectDrops,
                            world.runtimeDropCounts,
                            world.conditionalMonsters,
                            character.dungeon.towerFloor,
                            world.hellMonsters,
                            world.hellGroups,
                            world.dummyBosses)
                    ),
                ];

                if (character.dungeon.siegeFight is not null)
                {
                    var begin = new WireFrame { Type = 0, ProtocolId = 262 };
                    if (partyEntry)
                    {
                        entryPackets.Add(begin);
                    }
                    else
                    {
                        byte[] bytes = codec.EncodeServer(begin);
                        if (!TcpServer.SendAll(client, bytes))
                            return DispatchResult.Disconnect;
                    }
                }

                foreach (var notification in notifications)
                {
                    if (character.dungeon.towerFloor != 0 && notification.ProtocolId == 27)
                        continue;

                    var notice = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = notification.ProtocolId,
                        Body = notification.Body,
                    };

                    if (partyEntry)
                    {
                        entryPackets.Add(notice);
                        continue;
                    }

                    byte[] noticeBytes = codec.EncodeServer(notice);
                    bool noticeSent = TcpServer.SendAll(client, noticeBytes);
                    DnfLog.Info(
                        "server",
                        $"Citris dungeon notification {notification.ProtocolId} sent ok={(noticeSent ? 1u : 0u)} " +
                        $"body={notice.Body.Length} hex={BinaryHelpers.HexPrefix(notice.Body, 96)}");

                    if (!noticeSent)
                    {
                        sent = false;
                        break;
                    }
                }

                // 注册起始房间怪物与阵营索引，防止折返起始房时重复刷怪，并归属命令 42 击杀结算。
                uint entryKey = DungeonLoader.RoomKey(dungeon.DungeonId, dungeon.StartX, dungeon.StartY);
                var entryUids = new List<ushort>();
                for (int i = 0; i < dungeon.Monsters.Count; i++)
                {
                    if (dungeon.Monsters[i].Camp == 100)
                        entryUids.Add((ushort)(entryUidBefore + i));
                }

                world.roomLiveUids[entryKey] = entryUids;
                world.roomMaps[entryKey] = dungeon.MapId;
                for (int i = 0; i < dungeon.Monsters.Count; i++)
                {
                    ushort uid = (ushort)(entryUidBefore + i);
                    world.monsterRoom[uid] = entryKey;
                    world.runtimeToCamp[uid] = dungeon.Monsters[i].Camp;
                }
                world.currentRoomKey = entryKey;

                character.dungeon.dungeonLoadingPending = sent;

                if (character.dungeon.siegeFight is not null && sent)
                {
                    var ack = new WireFrame
                    {
                        Type = 1,
                        ProtocolId = 282,
                        Body = [1],
                    };
                    if (partyEntry)
                    {
                        entryPackets.Add(ack);
                    }
                    else
                    {
                        byte[] bytes = codec.EncodeServer(ack);
                        sent = TcpServer.SendAll(client, bytes);
                    }
                }

                if (sent)
                {
                    SecretShopPlan shop = world.SecretShop;
                    if (!character.tutorialActive && character.dungeon.towerFloor == 0 && world.Altar is null && services.Pvf is not null)
                    {
                        SecretShopRules rules = SecretShopRules.Read(services.Pvf.ReadText("etc/secretshop.etc"));
                        shop = rules.Roll(dungeonId, character.dungeon.activeBasisLevel, SecretShopRandom);
                        world.SecretShop = shop;
                    }

                    // Citris Notification 282 设置通关结算场景展示的加百利/神秘商店 NPC。
                    var npcBody = new ByteBuffer(4);
                    npcBody.U32(shop.Npc);
                    var npc = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = 282,
                        Body = npcBody.Raw(),
                    };

                    if (partyEntry)
                    {
                        entryPackets.Add(npc);
                    }
                    else
                    {
                        byte[] bytes = codec.EncodeServer(npc);
                        sent = TcpServer.SendAll(client, bytes);
                    }

                    DnfLog.Info(
                        "server",
                        $"Citris secret shop dungeon={dungeonId} npc={shop.Npc} offers={shop.Sales.Count}");
                }

                if (partyEntry && sent)
                    sent = sendPartyDungeon(entryMembers, entryCharges, entryPackets);

                if (sent && world.HellActive && world.HellProgress is not null)
                {
                    world.HellProgress.Reduce();
                    var progressBody = new ByteBuffer(4);
                    progressBody.U32(world.HellProgress.Percent());
                    var progress = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = (ushort)ServerNotification.HELL_PARTY_VALUE,
                        Body = progressBody.Raw(),
                    };

                    if (partyEntry)
                    {
                        foreach (PartyEntryMember member in entryMembers.Members)
                        {
                            if (member.Connection is not null)
                                sent = services.Town.Send(member.Connection, progress) && sent;
                        }
                    }
                    else
                    {
                        sent = sendDungeonPacket(progress);
                    }
                }
            }

            DnfLog.Info(
                "server",
                $"Citris command 16 handled ok={(sent ? 1u : 0u)} dungeon={dungeonId} tutorial={(character.tutorialActive ? 1u : 0u)} (no reply)");

            return DispatchResult.Continue;
        }
        finally
        {
            entryLock?.Dispose();
        }
    }
}
