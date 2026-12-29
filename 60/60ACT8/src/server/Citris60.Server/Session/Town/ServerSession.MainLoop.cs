using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Citris60.Server;

/// <summary>
/// 客户端会话事件主循环、入口/频道协议自动嗅探与全量 ClientCommand 命令分发器
/// （1:1 对应 C++ session/server_session.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    // s281：opcode 118 是 ACT8 客户端房间 revisit 加载完成后 1.7–2.2s 固定发的 16B 遥测包（`80 00…` u32=128），
    // 无回包、无副作用；每 5 分钟记一条 INFO 便于取证，不再落 unhandled WARN。
    private static long _lastOpcode118LogMs;
    // s283：PVP 遥测 opcode 100（进房 1 次）/ 120（战斗中约每 10 秒 1 次），真机决斗场验证无回包无副作用。
    private static long _lastPvpTelemetryLogMs;
    // s331：opcode 267（攻城 CMD，s322 已定性：60ACT8 无表现、无回包）降为 5 分钟一条 INFO，不再落 unhandled WARN。
    private static long _lastOpcode267LogMs;
    // s340：opcode 176（城镇空闲约每 30s 一条 0 字节上行；s339 实测 5 次均 bytes=0）定性为空闲保活/遥测包，
    // 无回包、无副作用；吞掉并 5 分钟一条 INFO，不再落 unhandled WARN。
    private static long _lastOpcode176LogMs;
    // s331：连接识别日志（一次登录会连多条 TCP）限流为 60 秒一条聚合。
    private static long _lastIdentLogMs;
    private static int _identLogSuppressed;
#if !VANILLA
    // s331：内辅「决斗场」一键入口的房主自动开局（见 QolInternalHandlers.PvpAutoKick）。
    private bool _pvpAutoKick;
    private long _pvpAutoKickAt;
#endif

    public void Run()
    {
        using var frontendScope = new ScopedFrontendEncodeState(_frontend);

        while (isServerRunning())
        {
            PartyRunGuard? partyGuard = null;
            try
            {
                partyGuard = lockPartyRun();
                services.Trades.Tick(services, character.actorConnection);
                services.Enchants.Tick(services, character.actorConnection);
                services.Stores.Tick(services, character.actorConnection);
                services.DisjointShops.Tick(services, character.actorConnection);
                services.Pvp.Tick(services, character.actorConnection);
#if !VANILLA
                PvpAutoKick();   // s331：内辅「决斗场」房主等对手就绪后自动开局
#endif
                if (!flushTownPresence())
                    break;

                partyGuard.Dispose();
                partyGuard = lockPartyRun();

                if (character.selectedCharacterValid)
                {
                    if (!tickMentor())
                        break;

                    character.party = services.Parties.Get(character.selectedActorId);
                    services.Town.UpdateStatus(
                        character.actorConnection,
                        character.selectedCharacter.Fatigue,
                        character.selectedCharacter.Stamina);

                    if (!tickTowerSettlement())
                        break;
                    if (!tickAltar())
                        break;
                    if (!tickBossClear())
                        break;
                    if (character.areaInitialized && !syncPremiums(false))
                        break;
                    if (character.areaInitialized && !syncItemLocks())
                        break;
                    if (character.areaInitialized && !tickCreature())
                        break;
                    if (character.areaInitialized && !syncAuction())
                        break;
                    if (character.areaInitialized && !syncMail())
                        break;
                    if (character.areaInitialized && !syncNpcMoods())
                        break;

                    if (character.areaInitialized &&
                        character.dungeon.activeDungeonId == 0 &&
                        TickMs() >= character.nextReturnPoll)
                    {
                        character.nextReturnPoll = TickMs() + 5000UL;
                        if (!deliverPendingReturns(true))
                            break;
                    }

                    if (character.areaInitialized &&
                        !character.dungeon.dungeonLoadingPending &&
                        !syncEvents(false))
                    {
                        break;
                    }

                    // s253：活动 29「累计在线有奖活动」—— 角色已进入游戏（城镇/副本均计时）每秒累计在线时长，达标后邮件发六套奖励
                    // s254：活动 30「升级成长有礼活动」—— 同一秒节流里核对等级 / 转职 / 觉醒成长奖励（状态变化时才查库发邮件）
                    if (character.areaInitialized && TickMs() >= character.nextOnlineRewardTick)
                    {
                        character.nextOnlineRewardTick = TickMs() + 1000UL;
                        if (!services.TickOnlineReward(character.selectedCharacter.CharacterId))
                            DnfLog.Warn("event", $"event 29 online reward tick failed character={character.selectedCharacter.CharacterId}");
                        // s260：活动 71「COS装扮狂欢节」—— 活动期间累计在线达到设定分钟数后随机发 K 种 COS 消耗品（仅活动生效期间计时）
                        if (!services.TickCosParty(character.selectedCharacter.CharacterId))
                            DnfLog.Warn("event", $"event 71 cos party tick failed character={character.selectedCharacter.CharacterId}");
                        if (!services.TickSeriaCare(
                                character.selectedCharacter.CharacterId,
                                character.selectedCharacter.Town,
                                character.selectedCharacter.Area))
                            DnfLog.Warn("event", $"event 76 seria care tick failed character={character.selectedCharacter.CharacterId}");
                        string growthKey = character.lastGrowthRewardKey;
                        var growthChar = character.selectedCharacter;
                        if (!services.TickGrowthReward(growthChar.CharacterId, growthChar.Level, growthChar.Job, growthChar.GrowType, growthChar.AwakeningType, ref growthKey))
                            DnfLog.Warn("event", $"event 30 growth reward tick failed character={growthChar.CharacterId}");
                        character.lastGrowthRewardKey = growthKey;
                        // s258：活动 43「暗夜使者升级活动 / 越战越勇」—— 暗夜使者升级跨过每升 N 级档位时邮件发金币/点券/随机装备
                        string thiefKey = character.lastThiefRewardKey;
                        var thiefChar = character.selectedCharacter;
                        if (!services.TickThiefLevelReward(thiefChar.CharacterId, thiefChar.Level, thiefChar.Job, ref thiefKey))
                            DnfLog.Warn("event", $"event 43 thief reward tick failed character={thiefChar.CharacterId}");
                        character.lastThiefRewardKey = thiefKey;
                        // s259：活动 69「谁是幸运儿？」—— 全服每整点 X 分钟抽在线幸运儿发金币/点券（内部全局每秒只结算一次）
                        var luckyOnline = services.Town.ListOnlinePlayers();
                        var luckyIds = new List<long>(luckyOnline.Count);
                        foreach (var row in luckyOnline)
                        {
                            if (row.CharacterId > 0)
                                luckyIds.Add(row.CharacterId);
                        }
                        if (!services.TickLuckyDraw(luckyIds))
                            DnfLog.Warn("event", "event 69 lucky draw tick failed");
                        // s259：活动 70「来自阿拉德的先辈们」—— 全服每整点 X 分钟给在线玩家发 APC 人偶（内部全局每秒只结算一次，提前关闭不补发）
                        if (!services.TickApcDolls(luckyIds))
                            DnfLog.Warn("event", "event 70 apc doll distribution tick failed");
                    }

                    // phase9 (n46/n47/n48): 城镇初始化末尾客户端会把 F68/F70 重置为 0/0xFFFF（0x41b048 的 setter），
                    // 入场时立刻发的 FATIGUE(36) 会被清掉 → 延迟约 2s 再补发一次，值才能落到客户端（n47 GM sendnoti 实测有效）。
                    if (character.areaInitialized &&
                        character.fatigueResendAt != 0 &&
                        TickMs() >= character.fatigueResendAt)
                    {
                        character.fatigueResendAt = 0;
                        if (!syncFatigue(forceSend: true))
                            break;
                        DnfLog.Info("server", "Citris fatigue re-sent (delayed town-ready sync)");
                    }

                    if (character.areaInitialized && !syncVillageSiege())
                        break;
                    if (!tickChannelAura())
                        break;

                    if (character.areaInitialized &&
                        character.dungeon.activeDungeonId == 0 &&
                        character.selectedCharacter.Stamina < 100 &&
                        TickMs() >= character.nextStaminaPoll)
                    {
                        character.nextStaminaPoll = TickMs() + 1000UL;
                        if (!recoverStamina(false, false, true))
                            break;
                    }

                    long day = ExperienceAndFatigueRules.CurrentGameDay();
                    bool dailyOk = true;
                    OnDailyTick(day, ref dailyOk);
                    if (!dailyOk)
                        break;

                    if (character.areaInitialized &&
                        character.selectedCharacter.DisguiseType != 0 &&
                        character.selectedCharacter.DisguiseExpiresAt > 0 &&
                        UnixNow() >= character.selectedCharacter.DisguiseExpiresAt)
                    {
                        character.selectedCharacter.DisguiseType = 0;
                        character.selectedCharacter.DisguiseTargetId = 0;
                        character.selectedCharacter.DisguiseExpiresAt = 0;
                        refreshTownPresence(true);
                    }
                    if ((character.itemRefreshCharacter != character.selectedCharacter.CharacterId ||
                         day > character.itemRefreshDay ||
                         character.itemRefreshLevel != character.selectedCharacter.Level) &&
                        TickMs() >= character.nextItemRefreshTry)
                    {
                        bool allRefilled = true;
                        long nowUtc = UnixNow();
                        foreach (DailyItemRule rule in services.DailyItemRules)
                        {
                            if (character.selectedCharacter.Level < rule.MinimumLevel || nowUtc >= rule.ExpiresUtc)
                                continue;

                            ItemDefinition item = services.ResolveItemDefinition(rule.Item);
                            if (!item.Valid)
                            {
                                DnfLog.Warn("server", $"daily refill skipped missing PVF item={rule.Item}");
                                continue;
                            }
                            if (!item.Stackable || rule.TargetCount > item.StackLimit)
                            {
                                DnfLog.Err("server", $"Citris daily refill unsupported item={rule.Item} count={rule.TargetCount}");
                                allRefilled = false;
                                continue;
                            }

                            var grant = new QuestItemGrant
                            {
                                Item = new CharacterItem
                                {
                                    ItemKey = rule.Item,
                                    ItemCount = rule.TargetCount,
                                    Space = item.Space,
                                },
                                Begin = item.Begin,
                                End = item.End,
                                StackLimit = item.StackLimit,
                                Stackable = true,
                            };

                            if (!services.Characters.RefillDailyItem(
                                    character.selectedCharacter.CharacterId,
                                    day,
                                    grant,
                                    out List<CharacterItem> changed,
                                    rule.Replace))
                            {
                                allRefilled = false;
                                DnfLog.Warn("server", $"Citris daily refill pending character={character.selectedCharacter.CharacterId} item={rule.Item}");
                                continue;
                            }

                            if (changed.Count > 0)
                            {
                                var notice = new WireFrame
                                {
                                    Type = 0,
                                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                                    Body = InventoryPackets.BuildInventorySync(item.Space, changed),
                                };
                                byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(notice);
                                if (!TcpServer.SendAll(client, bytes))
                                {
                                    allRefilled = false;
                                    break;
                                }

                                DnfLog.Info(
                                    "server",
                                    $"Citris daily refill character={character.selectedCharacter.CharacterId} " +
                                    $"item={rule.Item} target={rule.TargetCount} day={day} replace={(rule.Replace ? 1u : 0u)}");
                            }
                        }

                        if (allRefilled)
                        {
                            character.itemRefreshCharacter = character.selectedCharacter.CharacterId;
                            character.itemRefreshDay = day;
                            character.itemRefreshLevel = character.selectedCharacter.Level;
                        }
                        character.nextItemRefreshTry = TickMs() + 5000UL;
                    }

                    if (character.refreshedCharacter != character.selectedCharacter.CharacterId || day > character.refreshedDay)
                    {
                        if (!services.Characters.RefreshDailyQuests(
                                character.selectedCharacter.CharacterId,
                                day,
                                services.DailyQuestIds,
                                out bool changed))
                        {
                            break;
                        }

                        character.refreshedCharacter = character.selectedCharacter.CharacterId;
                        character.refreshedDay = day;
                        if (changed)
                        {
                            var notice = new WireFrame
                            {
                                Type = 0,
                                ProtocolId = (ushort)ServerNotification.ACCEPTABLE_QUEST_LIST,
                                Body = WorldAndPvpPackets.BuildAcceptableQuests(character.selectedCharacter.Level, availableQuests()),
                            };
                            byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(notice);
                            if (!TcpServer.SendAll(client, bytes))
                                break;

                            DnfLog.Info(
                                "server",
                                $"Citris daily quests refreshed character={character.selectedCharacter.CharacterId} day={day} boundary=06:00+08:00");
                        }
                    }
                }

                if (!identified)
                {
                    if (_frontend.Profile != FrontendProfile.CitrisCore)
                    {
                        int ready = TcpServer.PollReadable(client, 500_000);
                        if (ready < 0 || !isServerRunning())
                            break;

                        if (ready > 0)
                        {
                            Span<byte> peek = stackalloc byte[10];
                            int got = TcpServer.Peek(client, peek);
                            if (got <= 0)
                                break;

                            identified = true;
                            isEntrance = true;
                            DnfLog.Info("citris", $"frontend={(uint)_frontend.Profile} connection identified as entrance (got={got})");
                        }
                        else
                        {
                            IReadOnlyList<byte> chIds = services.Channels.ChannelIds;
                            channelId = chIds.Count == 0 ? (byte)1 : chIds[0];
                            byte initServerGroup = services.ChannelServerGroup != 0 ? services.ChannelServerGroup : (byte)1;

                            byte[] channelInitBody;
                            if (_frontend.Profile == FrontendProfile.Citris2009)
                            {
                                if (ChannelList.ReadServerGroup(services.CitrisChannelScript, out byte citrisGroup) && citrisGroup != 0)
                                    initServerGroup = citrisGroup;
                                // channel_info_citris.etc 中 [server] 1 固定注册频道 1（ch01.Citris）
                                channelId = 1;

                                ServerConfig channelConfig = services.Config.Clone();
                                if (string.IsNullOrEmpty(channelConfig.AdvertisedHost) || channelConfig.AdvertisedHost == "0.0.0.0")
                                {
                                    if (client.LocalEndPoint is IPEndPoint localEp && localEp.AddressFamily == AddressFamily.InterNetwork)
                                        channelConfig.AdvertisedHost = localEp.Address.ToString();
                                    else
                                        channelConfig.AdvertisedHost = "127.0.0.1";
                                }
                                channelInitBody = ChannelCodec.BuildCitris2009ChannelInit(channelConfig, initServerGroup, channelId);
                            }
                            else
                            {
                                channelInitBody = new byte[26];
                            }

                            using (new ScopedFrontendEncodeState(null))
                            {
                                var rawCodec = new WireCodec(services.Config.Mode);

                                var channelInfo = new WireFrame
                                {
                                    Type = 0,
                                    ProtocolId = (ushort)ServerNotification.CHANNELINFO,
                                    Body = channelInitBody,
                                };
                                byte[] infoBytes = rawCodec.EncodeServer(channelInfo);
                                if (!TcpServer.SendAll(client, infoBytes))
                                    break;

                                Thread.Sleep(200);
                                if (!isServerRunning())
                                    break;

                                var checkFrame = new WireFrame
                                {
                                    Type = 0,
                                    ProtocolId = 0,
                                    Body = ChannelCodec.BuildCheckToken(),
                                };
                                byte[] checkBytes = rawCodec.EncodeServer(checkFrame);
                                if (!TcpServer.SendAll(client, checkBytes))
                                    break;
                            }

                            identified = true;
                            isEntrance = false;
                            DnfLog.Info(
                                "citris",
                                $"frontend={(uint)_frontend.Profile} channel session initialized group={initServerGroup} channel={channelId} name={services.Config.ChannelName} body={channelInitBody.Length}");
                        }
                    }
                    else if (channelId != 0)
                    {
                        ServerConfig channelConfig = services.Config.Clone();
                        if (string.IsNullOrEmpty(channelConfig.AdvertisedHost) || channelConfig.AdvertisedHost == "0.0.0.0")
                        {
                            if (client.LocalEndPoint is not IPEndPoint localEp || localEp.AddressFamily != AddressFamily.InterNetwork)
                                break;
                            channelConfig.AdvertisedHost = localEp.Address.ToString();
                        }

                        var init = new WireFrame
                        {
                            Type = 0,
                            ProtocolId = (ushort)ServerNotification.CHANNELINFO,
                            Body = WorldAndPvpPackets.BuildChannelInit(channelConfig, services.ChannelServerGroup, channelId),
                        };
                        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(init);
                        if (!TcpServer.SendAll(client, bytes))
                            break;

                        identified = true;
                        isEntrance = false;
                        DnfLog.Info(
                            "server",
                            $"channel init sent group={services.ChannelServerGroup} channel={channelId} " +
                            $"(proto 1, body={init.Body.Length}), tx={ChannelCodec.HexPrefix(bytes)}");
                    }
                    else
                    {
                        // 60ACT8（12-17 n40/n41）：客户端慢启动/系统高负载时，connect 后入口握手首包
                        // （00 0B 2B 00 00 00 …）可能 >250ms 才到。旧逻辑 250ms 超时直接 break 关连接 →
                        // 客户端 send 返回 -1（SOCKLOG ret=-1），网络线程抛 C++ 异常后进程崩溃。
                        // 改为最长等 15s：超时(0)继续等，有数据(1)或连接断开/出错(<0)才跳出。
                        int ready = 0;
                        long waitStart = Environment.TickCount64;
                        while (isServerRunning())
                        {
                            ready = TcpServer.PollReadable(client, 100_000);
                            if (ready != 0)
                                break;
                            if (Environment.TickCount64 - waitStart >= 15_000)
                                break;
                        }

                        if (ready <= 0)
                        {
                            DnfLog.Err("server", $"unclassified connection closed before entrance header (waited={Environment.TickCount64 - waitStart}ms)");
                            break;
                        }

                        Span<byte> peek = stackalloc byte[7];
                        int got = TcpServer.Peek(client, peek);
                        identified = true;
                        byte entranceId = got >= 2 ? peek[1] : (byte)0xFF;
                        uint entranceLength = got >= 6 ? BinaryHelpers.RdU32(peek.Slice(2, 4)) : 0u;
                        isEntrance = got >= 6 &&
                                     peek[0] == 0 &&
                                     EntranceHandler.IsEntrance(entranceId) &&
                                     entranceLength >= 6 &&
                                     entranceLength <= WireCodec.kMaxFrame;

                        ReadOnlySpan<byte> prefix = got > 0 ? peek[..got] : ReadOnlySpan<byte>.Empty;
                        long identNow = Environment.TickCount64;
                        long identLast = Interlocked.Read(ref _lastIdentLogMs);
                        if (identNow - identLast >= 60_000 &&
                            Interlocked.CompareExchange(ref _lastIdentLogMs, identNow, identLast) == identLast)
                        {
                            int identSup = Interlocked.Exchange(ref _identLogSuppressed, 0);
                            DnfLog.Info(
                                "server",
                                $"connection identified as {(isEntrance ? "entrance" : "channel")} (client-first), peek={ChannelCodec.HexPrefix(prefix)} (+{identSup} suppressed in 60s)");
                        }
                        else
                        {
                            Interlocked.Increment(ref _identLogSuppressed);
                        }
                    }
                }

                if (character.dungeon.clearCards.SelectionStarted && !character.dungeon.clearCards.SelectionClosed)
                {
                    if (character.dungeon.clearCards.SelectionExpired(TickMs()))
                    {
                        bool awarded = character.dungeon.clearCards.FreeSelection != -1 || claimClearCard(0, 0, true);
                        if (awarded)
                            character.dungeon.clearCards.FinishSelection(TickMs());

                        DnfLog.Info(
                            "server",
                            $"Citris card timeout free={character.dungeon.clearCards.FreeSelection} " +
                            $"paid={character.dungeon.clearCards.PaidSelection} awarded={(awarded ? 1u : 0u)}");
                    }
                }

                if (character.dungeon.World().Altar is null &&
                    character.dungeon.towerFloor == 0 &&
                    character.dungeon.characterDead &&
                    character.dungeon.deathReturnDeadline != 0 &&
                    TickMs() >= character.dungeon.deathReturnDeadline)
                {
                    DnfLog.Info("server", "Citris all members dead: return timeout");
                    if (character.dungeon.partyRun is not null)
                    {
                        character.dungeon.partyRun.Returning = true;
                        character.dungeon.partyReturnTogether = true;
                    }
                    if (!returnToTown())
                        break;
                }

                if (character.dungeon.clearCards.ReturnExpired(TickMs()))
                {
                    PartyDungeonRun? run = character.dungeon.partyRun;
                    if (run is null || (!run.Returning && partyRunSlot() == run.Leader))
                    {
                        DnfLog.Info("server", "Citris settlement return timeout");
                        var request = new WireFrame
                        {
                            ProtocolId = (ushort)ClientCommand.EPLP_COMMAND,
                            Body = [1, 2],
                        };
                        if (Handle_GIVEUP_GAME(request) == DispatchResult.Disconnect)
                            break;
                    }
                }
            }
            finally
            {
                partyGuard?.Dispose();
            }

            {
                int ready = TcpServer.PollReadable(client, 100_000);
                if (ready < 0)
                    break;
                if (!isServerRunning())
                    break;
                if (ready == 0)
                    continue;
            }

            if (!TcpServer.RecvSome(client, buffer))
                break;

            int headerLength = isEntrance
                ? (_frontend.Profile != FrontendProfile.CitrisCore ? WireCodec.kHeaderLength : 6)
                : WireCodec.kClientCommandHeaderLength;

            while (buffer.Count >= headerLength)
            {
                ReadOnlySpan<byte> bufSpan = CollectionsMarshal.AsSpan(buffer);
                uint total = isEntrance
                    ? BinaryHelpers.RdU32(bufSpan.Slice(2, 4))
                    : BinaryHelpers.RdU32(bufSpan.Slice(3, 4));

                if (total < (uint)headerLength || total > WireCodec.kMaxFrame)
                {
                    buffer.Clear();
                    break;
                }

                if (buffer.Count < (int)total)
                    break;

                bool decoded = isEntrance
                    ? WireCodec.DecodeRaw(bufSpan[..(int)total], out WireFrame frame)
                    : WireCodec.DecodeChannel(bufSpan[..(int)total], out frame);

                if (!decoded)
                {
                    buffer.Clear();
                    break;
                }

                buffer.RemoveRange(0, (int)total);

                if (isEntrance && _frontend.Profile != FrontendProfile.CitrisCore)
                {
                    if (frame.Type == 0 && Hf2009EntranceSession.IsEntranceId(frame.ProtocolId))
                    {
                        byte[] script = _frontend.Profile == FrontendProfile.Citris2009
                            ? services.CitrisChannelScript
                            : services.ChannelScript;
                        ushort advPort = services.Config.Hf2009Port != 0 ? services.Config.Hf2009Port : (ushort)17001;
                        if (_hf2009Entrance.Handle(frame, services.Config.AdvertisedHost, advPort, script, out byte[] encodedReply))
                        {
                            Thread.Sleep(50);
                            if (!TcpServer.SendAll(client, encodedReply))
                                return;
                        }
                    }
                    continue;
                }

                if (frame.Type == 0 && EntranceHandler.IsEntrance(frame.ProtocolId))
                {
                    if (entrance.Handle(frame, out byte[] replyPayload))
                    {
                        var codec = new WireCodec(services.Config.Mode);
                        byte outProto = frame.ProtocolId switch
                        {
                            11 => 12,
                            (ushort)ClientCommand.CREATE_CHARACTER => 6,
                            9 => 10,
                            17 => 18,
                            _ => 3,
                        };
                        byte[] reply = codec.EncodeEntrance(outProto, replyPayload);
                        if (!TcpServer.SendAll(client, reply))
                            break;
                    }
                    continue;
                }

                string cipherHex = ChannelCodec.HexPrefix(frame.Body, 64);
                bool decrypted = services.Config.Mode == WireMode.Plaintext
                    ? true
                    : (_frontend.Profile != FrontendProfile.CitrisCore
                        ? CitrisCompat.DecryptHf2009Command(frame.Body, 0)
                        : ChannelCodec.DecryptChannelCommand(frame.Body));

                DnfLog.Info(
                    "server",
                    $"channel frame account={accountId} character={character.selectedCharacter.CharacterId} " +
                    $"actor={character.selectedActorId} type={frame.Type} id={frame.ProtocolId} " +
                    $"seq={frame.Sequence} crc={frame.DeclaredCrc:X8} len={frame.Body.Length} " +
                    $"aes={(decrypted ? "ok" : "fail")} cipher={cipherHex} " +
                    $"plain={(decrypted ? ChannelCodec.HexPrefix(frame.Body, 96) : "-")}");

                if (decrypted && frame.Type == 1)
                {
                    bool fresh = commerceSequence.Observe(frame.Sequence);
                    if (!fresh && services.Config.Mode == WireMode.Encrypted)
                    {
                        DnfLog.Warn("server", $"Citris rejected repeated/stale command id={frame.ProtocolId} seq={frame.Sequence}");
                        continue;
                    }

                    if (_frontend.Profile != FrontendProfile.CitrisCore)
                    {
                        if (!CitrisCompat.AdaptFrontendCommand(
                                _frontend.Profile,
                                frame,
                                accountId != 0,
                                out WireFrame immediateReply,
                                out bool skipDispatch))
                        {
                            DnfLog.Warn(
                                "citris",
                                $"invalid frontend command layout profile={(uint)_frontend.Profile} opcode={frame.ProtocolId} bytes={frame.Body.Length}");
                            continue;
                        }

                        if (skipDispatch)
                        {
                            if (immediateReply.ProtocolId != 0)
                            {
                                using (new ScopedFrontendEncodeState(null))
                                {
                                    var rawCodec = new WireCodec(services.Config.Mode);
                                    byte[] replyBytes = rawCodec.EncodeServer(immediateReply);
                                    if (!TcpServer.SendAll(client, replyBytes))
                                        return;
                                }
                            }
                            continue;
                        }
                    }
                }

                using var packetPartyGuard = lockPartyRun();
                if (decrypted && frame.Type == 1 && !flushPartyDungeon())
                    return;
                if (decrypted && frame.Type == 1 && !tickCreature(true))
                    return;
                if (decrypted && frame.Type == 1 && Dispatch(frame) == DispatchResult.Disconnect)
                    return;
                if (decrypted && frame.Type == 1 && !tickCreature(true))
                    return;
                if (decrypted && frame.Type == 1 && !syncGmMode())
                    return;
            }
        }
    }

    internal DispatchResult Dispatch(WireFrame frame)
    {
        using var partyGuard = lockPartyRun();
        services.Stores.BeforeCommand(services, character.actorConnection, frame);
        if (services.Trades.BeforeCommand(services, character.actorConnection, frame) && !flushTownPresence())
            return DispatchResult.Disconnect;
        if (services.Enchants.BeforeCommand(services, character.actorConnection, frame) && !flushTownPresence())
            return DispatchResult.Disconnect;

        if (character.disjointShop.Open)
        {
            var command = (ClientCommand)frame.ProtocolId;
            bool moving = false;
            if (command == ClientCommand.SET_USER_POSITION && frame.Body.Length >= 4)
            {
                ushort nx = BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2));
                ushort ny = BinaryHelpers.RdU16(frame.Body.AsSpan(2, 2));
                int dx = Math.Abs((int)nx - character.disjointShop.X);
                int dy = Math.Abs((int)ny - character.disjointShop.Y);
                if (character.disjointApproaching)
                {
                    if (dx <= 24 && dy <= 24)
                    {
                        character.disjointApproaching = false;
                    }
                    else if (TickMs() >= character.disjointApproachDeadline)
                    {
                        character.disjointApproaching = false;
                        moving = dx > 24 || dy > 24;
                    }
                }
                else
                {
                    moving = dx > 16 || dy > 16;
                }
            }

            if ((moving ||
                 command == ClientCommand.SET_USER_AREA ||
                 command == ClientCommand.TELEPORT ||
                 command == (ClientCommand)254 || // 60ACT8 客户端传送药剂命令号 = 254（内部枚举 TELEPORT=256）
                 command == ClientCommand.SELECT_DUNGEON ||
                 command == ClientCommand.START_GAME ||
                 command == ClientCommand.RETURN_SELECT_CHARACTER ||
                 command == ClientCommand.GIVEUP_GAME ||
                 command == ClientCommand.EXIT) &&
                !closeDisjointShop())
            {
                return DispatchResult.Disconnect;
            }
        }

        // s285：60ACT8 客户端血色副本命令号比 CitrisCore 内部枚举分别小 2 / 2：
        //   272 = 血色怪批量死亡上报（内部 274 DIE_BLOOD_MONSTER，body 为 u8 count + count*u16 uid 并 16 字节对齐）
        //   275 = 回合准备完成（内部 277 BLOOD_ROUND_UI_PREPARE_FINISH，body 为空）
        // 仅在祭坛会话内重定位，避免影响祭坛外的 275（装扮徽章合成）。
        if (character.dungeon.World().Altar is not null)
        {
            if (frame.ProtocolId == 272)
                frame.ProtocolId = (ushort)ClientCommand.DIE_BLOOD_MONSTER;
            else if (frame.ProtocolId == 275 && frame.Body.Length == 0)
                frame.ProtocolId = (ushort)ClientCommand.BLOOD_ROUND_UI_PREPARE_FINISH;
        }

        switch ((ClientCommand)frame.ProtocolId)
        {
            case ClientCommand.DIE_BLOOD_MONSTER:
            case ClientCommand.BLOOD_ROUND_UI_PREPARE_FINISH:
                return Handle_ALTAR(frame);

            case ClientCommand.MAILBOX_SEND:
            case ClientCommand.MAILBOX_SEND_MULTI:
                return Handle_MAILBOX_SEND(frame);

            case ClientCommand.MAILBOX_EXTRACT_ITEM:
            case ClientCommand.MAILBOX_OPEN:
            case ClientCommand.QUERY_CHARAC_INFO_MAILBOX:
            case ClientCommand.CHANGE_LETTER_STAT:
                return Handle_MAILBOX(frame);

            case ClientCommand.QUERY_CASH_GIFT_RECIPIENT:
                return Handle_QUERY_CASH_GIFT_RECIPIENT(frame);

            case ClientCommand.AUCTION_ASK_AVERAGE_PRICE:
            case ClientCommand.AUCTION_REGIST_ITEM:
            case ClientCommand.AUCTION_REGIST_CANCEL:
            case ClientCommand.AUCTION_BIDDING:
            case ClientCommand.AUCTION_SEARCH_BY_ITEM_KEY:
            case ClientCommand.AUCTION_SEARCH_BY_NO_ITEM_KEY:
            case ClientCommand.AUCTION_MY_REGISTED_ITEM_INFO:
            case ClientCommand.AUCTION_MY_BIDDING_INFO:
                return Handle_AUCTION(frame);

            case ClientCommand.COMPOUND_AVATAR:
                return Handle_COMPOUND_AVATAR(frame);
            case ClientCommand.COMPOUND_EMBLEM:
                return Handle_COMPOUND_EMBLEM(frame);
            case ClientCommand.ADD_AVATAR_SOCKET:
                return Handle_ADD_AVATAR_SOCKET(frame);
            case ClientCommand.USE_AVATAR_EMBLEM:
                return Handle_USE_AVATAR_EMBLEM(frame);
            case ClientCommand.DISJOINT_AVATAR:
                return Handle_DISJOINT_AVATAR(frame);
            case ClientCommand.UPGRADE_ITEM:
                return Handle_UPGRADE_ITEM(frame);
            case ClientCommand.INVEST_ITEM_AMPLIFY_OPTION:
                return Handle_INVEST_ITEM_AMPLIFY_OPTION(frame);
            case ClientCommand.BUY_CERASHOP_ITEM:
                return Handle_BUY_CERASHOP_ITEM(frame);
            case ClientCommand.CITRIS_CASH_BUTTON_PROBE:
                return Handle_CITRIS_CASH_BUTTON_PROBE(frame);
            case ClientCommand.GET_FREE_COIN:
                return Handle_GET_FREE_COIN(frame);
            case ClientCommand.GIVE_GIFT_TO_NPC:
                return Handle_GIVE_GIFT_TO_NPC(frame);
            case ClientCommand.CHANGE_EMOTION:
                return Handle_CHANGE_EMOTION(frame);
            case ClientCommand.LOGIN:
                return Handle_LOGIN(frame);
            case ClientCommand.SET_IP:
                return Handle_SET_IP(frame);
            case ClientCommand.UDP_CHARACTERISTIC:
                return Handle_UDP_CHARACTERISTIC(frame);
            // 60ACT8 客户端 P2P/UDP 特征统计 wire 号 = 225（内部枚举 227 − 2，与 232 售货机 / 251..259 副职同规则）。
            // 2026-12-21 真机实测：进本（CMD16 组队进入后，3 条：category 1/0/2 各 first=1）与回城（2 条：category 1/2）都会发，
            // 正文 16B = [u16 category 0..2][u16 first][u16 second][10B 零]，此前落到 unhandled WARN。路由到同一处理器记录即可。
            case (ClientCommand)225:
                return Handle_UDP_CHARACTERISTIC(frame);
            case ClientCommand.GET_USERINFO:
                return Handle_GET_USERINFO(frame);
            case ClientCommand.RECOVER_STAMINA:
                return Handle_RECOVER_STAMINA(frame);
            case ClientCommand.USE_EQUIP:
                return Handle_USE_EQUIP(frame);
            case ClientCommand.REPAIR_EQUIP:
                return Handle_REPAIR_EQUIP(frame);

            case ClientCommand.ADD_FRIEND:
            case ClientCommand.REMOVE_FRIEND:
                return Handle_FRIEND_CHANGE(frame);

            case ClientCommand.CREATE_PRIVATE_STORE:
            case ClientCommand.BUY_PRIVATE_STORE_ITEM:
            case ClientCommand.ENTER_PRIVATE_STORE:
            case ClientCommand.EXIT_PRIVATE_STORE:
            case ClientCommand.COMPLETE_PRIVATE_STORE:
            case ClientCommand.REMOVE_PRIVATE_STORE:
                return Handle_PRIVATE_STORE(frame);

            case ClientCommand.SET_SUB_GUILD_MASTER:
            case ClientCommand.REQUEST_GUILD_SECEDE:
            case ClientCommand.GUILD_MASTER_DELEGATE:
                return Handle_GUILD_MANAGEMENT(frame);

            case ClientCommand.CALL_GUILD_INVITE:
            case ClientCommand.REPLY_GUILD_INVITE:
                return Handle_GUILD_INVITATION(frame);

            case ClientCommand.CALL_GUILD_LEVEL_UP:
                return Handle_GUILD_LEVEL_UP(frame);

            case ClientCommand.CALL_GUILD_MEMBERS:
            case ClientCommand.CALL_GUILD_ALL_MEMBERS:
                return Handle_GUILD_MEMBERS(frame);

            case ClientCommand.NOTIFY_MESSAGE_TO_GUILD:
            case ClientCommand.CALL_GUILD_CREATE_RIGHT:
            case ClientCommand.CHECK_GUILD_NAME_DOUBLE:
            case ClientCommand.CHECK_GUILD_ADDRESS_DOUBLE:
            case ClientCommand.OPEN_GUILD_CREATE_WINDOW:
                return Handle_GUILD_REGISTRATION(frame);

            case ClientCommand.QUICK_JOIN_ROOM:
            case ClientCommand.MAKE_PVP_ROOM:
            case ClientCommand.ENTER_PVP_ROOM:
            case ClientCommand.SET_PVP_SEAT_STATE:
            case ClientCommand.SET_PVP_READY_STATE:
            case ClientCommand.SET_PVP_TEAM_MODE:
            case ClientCommand.DIE_PVP_CHARACTER:
            case ClientCommand.END_PVP_RESULT:
            case ClientCommand.RES_PVP_RANK:
            case ClientCommand.SET_PVP_MAP_INDEX:
                return Handle_PVP(frame);

            case ClientCommand.PVP_TIME_OUT:
                return Handle_PVP_TIME_OUT(frame);

            case ClientCommand.REQ_PEER:
            case ClientCommand.RES_PEER:
                return Handle_PEER(frame);

            case ClientCommand.SELECT_CHARACTER:
                return Handle_SELECT_CHARACTER(frame);
            case ClientCommand.GIVEUP_GAME:
            case ClientCommand.EPLP_COMMAND:
            case ClientCommand.CITRIS_COMMAND_142:
                return Handle_GIVEUP_GAME(frame);

            case ClientCommand.SET_USER_POSITION:
                return Handle_SET_USER_POSITION(frame);
            case ClientCommand.SET_USER_AREA:
                return Handle_SET_USER_AREA(frame);
            case ClientCommand.RETURN_SELECT_CHARACTER:
                return Handle_RETURN_SELECT_CHARACTER(frame);
            case ClientCommand.DELETE_ITEM:
                return Handle_DELETE_ITEM(frame);
            case ClientCommand.SORT_ITEM:
                return Handle_SORT_ITEM(frame);
            case ClientCommand.MULTI_BOX_LOTTERY:
                return Handle_MULTI_BOX_LOTTERY(frame);
            case ClientCommand.USE_VENDING_MACHINE:
                // 60ACT8 通知回执型 CMD 234 (16B 01 26 … / 00 23 … / 01 43 …) 与售货机无关（见 CitrisMiscHandlers.IsAct8Ack234）。
                if (IsAct8Ack234(frame))
                    return Handle_CITRIS_COMMAND_234_ACT8(frame);
                return Handle_USE_VENDING_MACHINE(frame);
            case (ClientCommand)232:
                // 60ACT8 黑钻售货机投币请求：正文 u32 machine + u32 group + u16 slot + 6B 零（与 Citris 布局相同），回包回显 232。
                return Handle_USE_VENDING_MACHINE(frame, 232);
            case ClientCommand.LOTTERY:
                return Handle_LOTTERY(frame);
            case ClientCommand.USE_BOOSTER_ITEM:
                return Handle_USE_BOOSTER_ITEM(frame);
            case ClientCommand.BUY_ITEM:
                return Handle_BUY_ITEM(frame);
            case ClientCommand.SECRET_SHOP_BUY:
                return Handle_SECRET_SHOP_BUY(frame);
            case ClientCommand.SECRET_SHOP_OPEN_CLOSE:
                return Handle_SECRET_SHOP_OPEN_CLOSE(frame);
            case ClientCommand.COMPOUND:
                return Handle_COMPOUND(frame);
            case ClientCommand.SELL_ITEM:
                return Handle_SELL_ITEM(frame);
            case ClientCommand.DISJOINT_ITEM:
                return Handle_DISJOINT_ITEM(frame);
            case ClientCommand.DROP_ITEM:
                return Handle_DROP_ITEM(frame);
            case ClientCommand.INCREASE_STATUS:
                return Handle_INCREASE_STATUS(frame);
            case ClientCommand.USE_STACKABLE:
                return Handle_USE_STACKABLE(frame);

            case ClientCommand.REQUEST_ITEM_LOCK:
            case ClientCommand.REQUEST_ITEM_UNLOCK:
            case ClientCommand.REQUEST_ITEM_UNLOCK_CANCEL:
                return Handle_ITEM_LOCK(frame);

            case ClientCommand.MOD_ITEM_ATTR:
                return Handle_MOD_ITEM_ATTR(frame);
            case ClientCommand.MOVE_ITEMSPACE:
                return Handle_MOVE_ITEMSPACE(frame);

            // ===== 60ACT8 真机副职业/分解机命令号（与内部 CitrisCore 枚举差 -2）=====
            // 实证：2026-12-20 12:17:17 客户端「架设分解机」发出的 CMD 251 正文 =
            // u32(名称长度) + 名称 + u32(手续费) + u16 x + u16 y，与 ReadDisjointStoreRequest 逐字节吻合；
            // 232 黑钻售货机同样 = 内部枚举 234 - 2。整段顺移：251 架设 / 252 请求分解 / 253 修理 / 254 传送药剂 /
            // 255 副职制作 / 256 放弃副职业 / 257 升级分解机 / 258 进入分解商店 / 259 关闭分解商店。
            // 处理时把 frame.ProtocolId 换回内部枚举值（处理器内部按枚举判断），回包回显客户端原号 wire。
            case (ClientCommand)255:
            {
                ushort wire = frame.ProtocolId;
                frame.ProtocolId = (ushort)ClientCommand.COMPOUND_ITEM_BY_EXPERT_JOB;
                return Handle_EXPERT_RECIPE(frame, wire);
            }
            case (ClientCommand)253:
            {
                ushort wire = frame.ProtocolId;
                frame.ProtocolId = (ushort)ClientCommand.REPAIR_DISJOINT_MACHINE;
                return Handle_EXPERT_MANAGEMENT(frame, wire);
            }
            case (ClientCommand)256:
            {
                ushort wire = frame.ProtocolId;
                frame.ProtocolId = (ushort)ClientCommand.GIVEUP_EXPERT_JOB;
                return Handle_EXPERT_MANAGEMENT(frame, wire);
            }
            case (ClientCommand)257:
            {
                ushort wire = frame.ProtocolId;
                frame.ProtocolId = (ushort)ClientCommand.UPGRADE_DISJOINT_MACHINE;
                return Handle_EXPERT_MANAGEMENT(frame, wire);
            }
            case ClientCommand.LEARN_EXPERT_RECIPE:
                return Handle_EXPERT_RECIPE(frame);

            case ClientCommand.ENCHANT_BY_BEAD:
                return Handle_ENCHANT_BY_BEAD(frame);
            case ClientCommand.AGREE_ENCHANT:
            case ClientCommand.TRY_ENCHANT:
            case ClientCommand.PUT_ITEM_FOR_ENCHANT:
                return Handle_TRY_ENCHANT(frame);
            case (ClientCommand)254:
                return Handle_TELEPORT(frame, 254);
            case ClientCommand.DISGUISE_REQUEST:
            case ClientCommand.DISGUISE_CANCEL:
                return Handle_DISGUISE(frame);

            case (ClientCommand)251:
            {
                ushort wire = frame.ProtocolId;
                frame.ProtocolId = (ushort)ClientCommand.CREATE_DISJOINT_STORE;
                return Handle_DISJOINT_STORE(frame, wire);
            }
            case (ClientCommand)258:
            {
                ushort wire = frame.ProtocolId;
                frame.ProtocolId = (ushort)ClientCommand.ENTER_DISJOINT_STORE;
                return Handle_DISJOINT_STORE(frame, wire);
            }
            case (ClientCommand)259:
            {
                ushort wire = frame.ProtocolId;
                frame.ProtocolId = (ushort)ClientCommand.CLOSE_DISJOINT_STORE;
                return Handle_DISJOINT_STORE(frame, wire);
            }
            case (ClientCommand)252:
            {
                ushort wire = frame.ProtocolId;
                frame.ProtocolId = (ushort)ClientCommand.REQUEST_DISJOINT_ITEM;
                return Handle_REQUEST_DISJOINT_ITEM(frame, wire);
            }
            case ClientCommand.HATCH_CREATURE:
                return Handle_HATCH_CREATURE(frame);
            case ClientCommand.RENAME_CREATURE:
                return Handle_RENAME_CREATURE(frame);
            case ClientCommand.CREATURE_SCRIPT_MESSAGE:
                return Handle_CREATURE_SCRIPT_MESSAGE(frame);
            case ClientCommand.LETHE_RESET_SKILL:
                // 60ACT8 客户端「魔锤开启魔盒」确认框点「确认」也发 CMD 223（16B: u16 boxSlot + u16 keySlot + 12B 零），
                // 与遗忘之契约洗点（u8(1)）同号。按包体形状分流到多倍魔盒开盒处理器，回包 id 仍用 223。
                if (IsAct8BoxOpen223(frame))
                    return Handle_MULTI_BOX_LOTTERY(frame, (ushort)ClientCommand.LETHE_RESET_SKILL);
                return Handle_LETHE_RESET_SKILL(frame);

            case ClientCommand.CLIENT_STATISTICS:
            {
                byte[] b = frame.Body;
                if (_frontend.Profile != FrontendProfile.CitrisCore)
                {
                    DnfLog.Info(
                        "server",
                        $"Citris frame lag statistics account={accountId} character={character.selectedCharacter.CharacterId} bytes={b.Length}");
                    return DispatchResult.Continue;
                }

                // sub_C3F020: 24 字节头，6 个 56 字节采样，count + 3 字节项。
                int used = b.Length > 360 ? 361 + 3 * b[360] : 0;
                if (used == 0 ||
                    b[360] > 6 ||
                    used > b.Length ||
                    b.Length - used > 15 ||
                    !ItemScriptSectionHelpers.AllZero(b.AsSpan(used)))
                {
                    DnfLog.Warn("server", $"Citris malformed client statistics account={accountId} bytes={b.Length}");
                    return DispatchResult.Continue;
                }

                DnfLog.Info(
                    "server",
                    $"Citris client statistics account={accountId} character={character.selectedCharacter.CharacterId} bytes={b.Length}");
                return DispatchResult.Continue;
            }

            case ClientCommand.HELLPARTY_START:
            case ClientCommand.CITRIS_LOADING_TIME_REPORT:
            case ClientCommand.CITRIS_UNMAPPED_EXTENSION:
            {
                DnfLog.Info(
                    "server",
                    $"Citris client telemetry/extension command={frame.ProtocolId} account={accountId} character={character.selectedCharacter.CharacterId} bytes={frame.Body.Length}");
                return DispatchResult.Continue;
            }

            case ClientCommand.START_GAME:
                return Handle_START_GAME(frame);
            case ClientCommand.SELECT_DUNGEON:
                return Handle_SELECT_DUNGEON(frame);

            case (ClientCommand)282:
            case (ClientCommand)283:
                return Handle_VILLAGE_SIEGE(frame);

            case ClientCommand.DUNGEON_EVENT_STORY_PAUSE:
                return Handle_DUNGEON_EVENT_STORY_PAUSE(frame);
            case ClientCommand.CHANGE_CHARAC_SLOT:
                return Handle_CHANGE_CHARAC_SLOT(frame);
            case ClientCommand.CITRIS_COMMAND_297:
                return Handle_CITRIS_COMMAND_297(frame);
            case ClientCommand.FINISH_LOADING:
                return Handle_FINISH_LOADING(frame);
            case ClientCommand.BUY_SKILL:
                return Handle_BUY_SKILL(frame);
            case ClientCommand.ACCEPT_QUEST:
                return Handle_ACCEPT_QUEST(frame);
            case ClientCommand.GIVEUP_QUEST:
                return Handle_GIVEUP_QUEST(frame);
            case ClientCommand.SET_QUEST_TRIGGER:
            case ClientCommand.FINISH_QUEST:
                return Handle_SET_QUEST_TRIGGER(frame);
            case ClientCommand.CHANGE_SKILLSLOT:
                return Handle_CHANGE_SKILLSLOT(frame);
            case ClientCommand.CHANGE_ANOTHER_SKILL_TREE:
                return Handle_CHANGE_ANOTHER_SKILL_TREE(frame);

            case ClientCommand.REQUEST_MEMBER_ENTER:
            case ClientCommand.REQUEST_MEMBER_ENTER_REPLY:
            case ClientCommand.MEMBER_SECEDE:
            case ClientCommand.CALL_MEMBER_LIST:
                return Handle_MENTOR(frame);

            case ClientCommand.REQUEST_BLACKLIST:
                return Handle_REQUEST_BLACKLIST(frame);

            case ClientCommand.REGISTER_TO_BLACKLIST:
            case ClientCommand.DELETE_TO_BLACKLIST:
                return Handle_BLACKLIST_CHANGE(frame);

            case ClientCommand.SAVE_GAME_OPTION_1:
                return Handle_SAVE_GAME_OPTION_1(frame);
            case ClientCommand.SAVE_GAME_OPTION_2:
                return Handle_SAVE_GAME_OPTION_2(frame);
            case ClientCommand.EXIT:
                return Handle_EXIT(frame);
            case ClientCommand.CREATE_CHARACTER:
                return Handle_CREATE_CHARACTER(frame);
            case ClientCommand.DELETE_CHARACTER:
                return Handle_DELETE_CHARACTER(frame);
            case ClientCommand.MOVE_MAP:
                return Handle_MOVE_MAP(frame);
            case ClientCommand.SET_PARTY_INFO:
                return Handle_SET_PARTY_INFO(frame);
            case ClientCommand.SET_TRADE_STATE:
                return Handle_SET_TRADE_STATE(frame);
            case ClientCommand.LEAVE_PARTY:
                return Handle_LEAVE_PARTY(frame);

            case ClientCommand.WALKOUT_PARTY:
            case ClientCommand.CHANGE_HOST:
                return Handle_PARTY_MEMBER_CONTROL(frame);

            case ClientCommand.DEATHTOWER_STAGE_COMMAND:
                return Handle_DEATHTOWER_STAGE_COMMAND(frame);
            case ClientCommand.SET_PLAY_RESULT:
                return Handle_SET_PLAY_RESULT(frame);
            case ClientCommand.SCORE_SCROLL_STATE:
                return Handle_SCORE_SCROLL_STATE(frame);
            case ClientCommand.CARD_SELECT_RIGHT_STATE:
                return Handle_CARD_SELECT_RIGHT_STATE(frame);
            case ClientCommand.SELECT_CARD:
                return Handle_SELECT_CARD(frame);
            case ClientCommand.CITRIS_COMMAND_127:
                return Handle_CITRIS_COMMAND_127(frame);
            case ClientCommand.CITRIS_COMMAND_148:
                return Handle_CITRIS_COMMAND_148(frame);
            case ClientCommand.CITRIS_COMMAND_181:
                return Handle_CITRIS_COMMAND_181(frame);
            case ClientCommand.CITRIS_COMMAND_233:
                return Handle_CITRIS_COMMAND_233(frame);
            case ClientCommand.USE_SKILL:
                return Handle_USE_SKILL(frame);
            case ClientCommand.DIE_MONSTER:
                return Handle_DIE_MONSTER(frame);
            case ClientCommand.DIE_CHARACTER:
                return Handle_DIE_CHARACTER(frame);
            case ClientCommand.USE_COIN:
                return Handle_USE_COIN(frame);
            case ClientCommand.CHAT:
                return Handle_CHAT(frame);
            case ClientCommand.DEBUG_COMMAND:
                return Handle_DEBUG_COMMAND(frame);
            case ClientCommand.CHANGE_TUTORIAL_FLAG:
                return Handle_CHANGE_TUTORIAL_FLAG(frame);
            case ClientCommand.GET_ITEM:
            case ClientCommand.CITRIS_COMMAND_483:
                return Handle_GET_ITEM(frame);

            // 60ACT8 客户端 118：revisit 完成后 1.7–2.2s 发送，正文固定 16B `80 00 00 00` + 12B 零（u32=128）。
            // 2026-12-25 多次真机复盘无回包、无卡加载/掉线，按无副作用遥测包吞掉（5 分钟一条 INFO）。
            case (ClientCommand)118:
            {
                long nowMs = Environment.TickCount64;
                long last = Interlocked.Read(ref _lastOpcode118LogMs);
                if (nowMs - last >= 300_000 &&
                    Interlocked.CompareExchange(ref _lastOpcode118LogMs, nowMs, last) == last)
                {
                    DnfLog.Info(
                        "server",
                        $"Citris opcode118 telemetry ignored account={accountId} bytes={frame.Body.Length} " +
                        $"body={ChannelCodec.HexPrefix(frame.Body, 32)}");
                }
                return DispatchResult.Continue;
            }

            // s283：PVP 客户端 100（进房后一次 16B `01 03 00…`）与 120（战斗中约 10 秒一次空 body）
            // 经双客户端真机决斗场全流程验证无回包、无副作用，按遥测吞掉并合并 5 分钟一条 INFO。
            case (ClientCommand)100:
            case (ClientCommand)120:
            {
                long nowMs = Environment.TickCount64;
                long last = Interlocked.Read(ref _lastPvpTelemetryLogMs);
                if (nowMs - last >= 300_000 &&
                    Interlocked.CompareExchange(ref _lastPvpTelemetryLogMs, nowMs, last) == last)
                {
                    DnfLog.Info(
                        "server",
                        $"Citris pvp telemetry ignored account={accountId} opcode={frame.ProtocolId} bytes={frame.Body.Length} " +
                        $"body={ChannelCodec.HexPrefix(frame.Body, 32)}");
                }
                return DispatchResult.Continue;
            }

            // s331：opcode 267（64B 攻城/据点战 CMD，s322 已定性：60ACT8 无表现、无回包）→ 吞包 + 5 分钟一条 INFO，不再落 WARN。
            case (ClientCommand)267:
            {
                long nowMs267 = Environment.TickCount64;
                long last267 = Interlocked.Read(ref _lastOpcode267LogMs);
                if (nowMs267 - last267 >= 300_000 &&
                    Interlocked.CompareExchange(ref _lastOpcode267LogMs, nowMs267, last267) == last267)
                {
                    DnfLog.Info(
                        "server",
                        $"Citris opcode267 (siege cmd, known no-op) ignored account={accountId} bytes={frame.Body.Length} " +
                        $"body={ChannelCodec.HexPrefix(frame.Body, 32)}");
                }
                return DispatchResult.Continue;
            }

            // s340：opcode 176（0 字节空闲上行，约每 30 秒一条）→ 已知无副作用保活包，吞掉 + 5 分钟一条 INFO，不再落 WARN。
            case (ClientCommand)176:
            {
                long nowMs176 = Environment.TickCount64;
                long last176 = Interlocked.Read(ref _lastOpcode176LogMs);
                if (nowMs176 - last176 >= 300_000 &&
                    Interlocked.CompareExchange(ref _lastOpcode176LogMs, nowMs176, last176) == last176)
                {
                    DnfLog.Info(
                        "server",
                        $"Citris opcode176 (idle keepalive, known no-op) ignored account={accountId} bytes={frame.Body.Length}");
                }
                return DispatchResult.Continue;
            }

            default:
                DnfLog.Warn(
                    "server",
                    $"Citris unhandled command account={accountId} character={character.selectedCharacter.CharacterId} " +
                    $"actor={character.selectedActorId} opcode={frame.ProtocolId} bytes={frame.Body.Length} " +
                    $"body={ChannelCodec.HexPrefix(frame.Body, 64)}");
                return DispatchResult.Continue;
        }
    }
}
