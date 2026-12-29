namespace Citris60.Server;

/// <summary>
/// 每日免费复活币领取资格同步/发放、NPC 好感度/心情同步及赠送礼物结算处理器
/// （1:1 对应 C++ handlers/free_coin.cpp 与 handlers/npc_gifts.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    /// <summary>
    /// 当日免费复活币上限：活动 4「复活币每日赠送」开启时取 EventEffects.FreeCoinDailyLimit（默认 3），否则 1（原版）。
    /// s201：id=13 不再是「继续投币（复活币上限加成）」，已改为「点券狂欢活动」（每日进赛丽亚房间发点券邮件），此处只保留活动 4 的每日上限。
    /// </summary>
    private int FreeCoinDailyLimit()
    {
        if (!services.ActiveEventEffects(out EventEffects effects))
            return 1;
        int baseLimit = effects.FreeCoinDailyLimit == 0 ? 1 : Math.Clamp((int)effects.FreeCoinDailyLimit, 1, 10);
        return Math.Clamp(baseLimit, 1, 10);
    }

    internal bool syncFreeCoin(bool force)
    {
        if (!character.selectedCharacterValid || !character.areaInitialized)
            return true;

        ulong tick = TickMs();
        if (!force && tick < character.nextFreeCoinPoll)
            return true;
        character.nextFreeCoinPoll = tick + 1000UL;

        long day = ExperienceAndFatigueRules.CurrentGameDay();
        int dailyLimit = FreeCoinDailyLimit();
        if (!services.Characters.FreeRevivalCoinEligible(
                accountId,
                character.selectedCharacter.CharacterId,
                day,
                dailyLimit,
                out bool eligible))
        {
            return false;
        }

        int eligibleInt = eligible ? 1 : 0;
        if (!force && character.syncedFreeCoinEligibility == eligibleInt)
            return true;

        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.FREE_COIN_ELIGIBILITY,
            Body = [eligible ? (byte)0 : (byte)1],
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(notice);
        if (!TcpServer.SendAll(client, bytes))
            return false;

        character.syncedFreeCoinEligibility = eligibleInt;
        return true;
    }

    internal DispatchResult Handle_GET_FREE_COIN(WireFrame frame)
    {
        if (!character.selectedCharacterValid ||
            character.characterLease is null ||
            !character.characterLease.IsActive ||
            character.characterLease.CharacterId != character.selectedCharacter.CharacterId)
        {
            return DispatchResult.Continue;
        }

        bool valid = (frame.Body.Length == 0 || frame.Body.Length == 16) &&
                     ItemScriptSectionHelpers.AllZero(frame.Body);

        long day = ExperienceAndFatigueRules.CurrentGameDay();
        int dailyLimit = FreeCoinDailyLimit();
        bool granted = false;
        if (valid &&
            !services.Characters.ClaimFreeRevivalCoin(
                accountId,
                character.selectedCharacter.CharacterId,
                day,
                dailyLimit,
                out granted))
        {
            return DispatchResult.Disconnect;
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.GET_FREE_COIN,
            Body = [1, granted ? (byte)1 : (byte)0],
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (granted)
        {
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord refreshed))
                return DispatchResult.Disconnect;
            character.selectedCharacter = refreshed;

            var inventory = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(0, InventoryPackets.CharacterCurrencyItems(character.selectedCharacter)),
            };
            bytes = codec.EncodeServer(inventory);
            if (!TcpServer.SendAll(client, bytes))
                return DispatchResult.Disconnect;
        }

        DnfLog.Info(
            "server",
            $"Citris free coin character={character.selectedCharacter.CharacterId} valid={(valid ? 1u : 0u)} " +
            $"granted={(granted ? 1u : 0u)} day={day} dungeon={character.dungeon.activeDungeonId}");

        return syncFreeCoin(true) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal bool syncNpcFavor()
    {
        if (!character.selectedCharacterValid)
            return true;

        NpcFavorCatalog catalog = services.NpcFavorRules();
        sentNpcMoods.Clear();

        var favors = new ByteBuffer(2 + catalog.Npcs.Count * 4);
        var moods = new ByteBuffer(2 + catalog.Npcs.Count * 3);
        favors.U16((ushort)catalog.Npcs.Count);
        moods.U16((ushort)catalog.Npcs.Count);

        foreach (var row in catalog.Npcs)
        {
            if (!services.Characters.LoadNpcFavor(
                    accountId,
                    character.selectedCharacter.CharacterId,
                    row.Key,
                    row.Value.DefaultFavor,
                    out NpcFavorSnapshot snapshot))
            {
                return false;
            }

            favors.U16(row.Key);
            favors.U16(snapshot.Favor);

            byte mood = services.NpcCurrentMood(row.Key);
            moods.U16(row.Key);
            moods.U8(mood);
            sentNpcMoods[row.Key] = mood;
        }

        var codec = new WireCodec(services.Config.Mode);
        (ServerNotification Id, byte[] Body)[] packets =
        [
            (ServerNotification.NPC_FAVOR, favors.Raw()),
            (ServerNotification.NPC_MOOD, moods.Raw()),
        ];

        foreach ((ServerNotification id, byte[] body) in packets)
        {
            var outFrame = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)id,
                Body = body,
            };
            byte[] bytes = codec.EncodeServer(outFrame);
            if (!TcpServer.SendAll(client, bytes))
                return false;
        }

        return true;
    }

    internal bool syncNpcMoods()
    {
        ulong now = TickMs();
        if (now < nextNpcMoodPoll)
            return true;
        nextNpcMoodPoll = now + 2000UL;

        var changed = new SortedDictionary<ushort, byte>();
        foreach (var row in services.NpcFavorRules().Npcs)
        {
            byte mood = services.NpcCurrentMood(row.Key);
            if (!sentNpcMoods.TryGetValue(row.Key, out byte previous) || previous != mood)
                changed[row.Key] = mood;
        }

        if (changed.Count == 0)
            return true;

        var body = new ByteBuffer(2 + changed.Count * 3);
        body.U16((ushort)changed.Count);
        foreach (var row in changed)
        {
            body.U16(row.Key);
            body.U8(row.Value);
        }

        var outFrame = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.NPC_MOOD,
            Body = body.Raw(),
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(outFrame);
        if (!TcpServer.SendAll(client, bytes))
            return false;

        foreach (var row in changed)
            sentNpcMoods[row.Key] = row.Value;

        return true;
    }

    internal DispatchResult Handle_GIVE_GIFT_TO_NPC(WireFrame frame)
    {
        if (!character.selectedCharacterValid ||
            character.characterLease is null ||
            !character.characterLease.IsActive ||
            character.characterLease.CharacterId != character.selectedCharacter.CharacterId)
        {
            return DispatchResult.Continue;
        }

        var codec = new WireCodec(services.Config.Mode);
        bool SendPacket(byte type, ushort id, byte[] body)
        {
            var outFrame = new WireFrame
            {
                Type = type,
                ProtocolId = id,
                Body = body,
            };
            byte[] bytes = codec.EncodeServer(outFrame);
            return TcpServer.SendAll(client, bytes);
        }

        DispatchResult Fail(byte error) =>
            SendPacket(1, (ushort)ClientCommand.GIVE_GIFT_TO_NPC, [0, error])
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;

        byte[] raw = frame.Body;
        if ((raw.Length != 13 && raw.Length != 16) || !ItemScriptSectionHelpers.AllZero(raw.AsSpan(13)))
            return Fail(1);

        ushort npc = BinaryHelpers.RdU16(raw.AsSpan(0, 2));
        byte space = raw[2];
        ushort slot = BinaryHelpers.RdU16(raw.AsSpan(3, 2));
        uint item = BinaryHelpers.RdU32(raw.AsSpan(5, 4));
        uint count = BinaryHelpers.RdU32(raw.AsSpan(9, 4));

        NpcFavorCatalog catalog = services.NpcFavorRules();
        if (character.dungeon.activeDungeonId != 0 || character.dungeon.characterDead || !character.areaInitialized)
            return Fail(19);

        // DNF.exe @ 0x00414302..0x004144b5 仅对特定错误码弹出提醒框：
        // 1=出现未知错误(44013)、7=无法对该NPC赠送该物品(44015)、19=无法赠送的物品(44014)、22=要赠送的物品数量不正确(44012)；
        // 错误码 17(0x11) 仅写内部调试日志不弹窗，因此不可用 17 作为用户可见的拒绝码。
        if (services.Pvf is null)
            return Fail(1);

        if (count == 0 || count > int.MaxValue)
            return Fail(22);

        if (!catalog.Npcs.TryGetValue(npc, out NpcFavorRule? rule) || space != 0)
            return Fail(7);

        if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current))
            return DispatchResult.Disconnect;

        if (current.Level < catalog.MinimumLevel)
            return Fail(19);

        if (catalog.RequiredQuest != 0)
        {
            List<ushort> completed = services.Characters.CompletedQuests(current.CharacterId);
            if (!completed.Contains(catalog.RequiredQuest))
                return Fail(19);
        }

        List<CharacterItem> inventory = services.Characters.ListItems(current.CharacterId);
        CharacterItem? source = null;
        foreach (CharacterItem candidate in inventory)
        {
            if (candidate.Space == space && candidate.SlotIndex == slot)
            {
                source = candidate;
                break;
            }
        }

        if (source is null || source.ItemKey != item)
            return Fail(19);

        if (source.ItemCount < count)
            return Fail(22);

        ItemDefinition definition = services.ResolveItemDefinition(item);
        if (!definition.Valid || !definition.Stackable || definition.Begin == 105 || !PvfScriptHelpers.FitsMainBagSlot(definition, slot))
            return Fail(19);

        if (!services.StackableList.TryGetValue(item, out string? filePath))
            return Fail(19);

        IReadOnlyList<string> values = QuestRules.QuestValues(
            QuestRules.ReadQuestFields(services.Pvf.ReadText("stackable/" + filePath)),
            "[item group name]");
        string group = values.Count == 1 ? values[0] : string.Empty;

        bool moodGift = rule.KeyItems.TryGetValue(item, out uint keyReqCount) && count >= keyReqCount;
        if (moodGift && rule.MoodCycle.Count == 0)
            return Fail(19);

        var gift = new NpcGiftTrade
        {
            Npc = npc,
            Day = ExperienceAndFatigueRules.CurrentGameDay(),
            DefaultFavor = rule.DefaultFavor,
            DailyLimit = rule.DailyLimit,
            FriendlyThreshold = catalog.Thresholds[2],
            MaximumFriendlyNpcs = catalog.MaximumFriendlyNpcs,
        };

        if (!services.Characters.LoadNpcFavor(
                accountId,
                current.CharacterId,
                npc,
                rule.DefaultFavor,
                out NpcFavorSnapshot expectedSnapshot,
                catalog.Thresholds[2]))
        {
            return DispatchResult.Disconnect;
        }
        gift.Expected = expectedSnapshot;

        byte mood = services.NpcCurrentMood(npc);
        if (moodGift)
            gift.MoodCycle = [.. rule.MoodCycle];

        byte beforeLevel = (byte)catalog.Level(gift.Expected.Favor);
        bool dailyLimit = gift.Expected.Day == gift.Day && gift.Expected.Gifts >= gift.DailyLimit;
        bool insufficient = false;
        int delta = moodGift
            ? 0
            : SocialAndGuildRules.NpcGiftDelta(rule, beforeLevel, mood, item, group, count, out insufficient);

        int effectiveDelta = dailyLimit ? 0 : delta;
        gift.NewFavor = (ushort)Math.Clamp((int)gift.Expected.Favor + effectiveDelta, 0, (int)catalog.Thresholds[^1]);
        if (gift.MaximumFriendlyNpcs != 0 &&
            gift.Expected.Favor <= gift.FriendlyThreshold &&
            gift.NewFavor > gift.FriendlyThreshold &&
            gift.Expected.FriendlyNpcs >= gift.MaximumFriendlyNpcs)
        {
            gift.NewFavor = gift.FriendlyThreshold;
        }

        // 好感倾向按有效增量判定：当 NPC 好感度已达上限（如满值 3200）时，继续赠送喜欢的物品虽不再累加数值，
        // 仍应视为正向互动（change=1），确保正常触发 Lv.4 回礼池（如黄金粉末）及客户端开心反馈。
        byte change = effectiveDelta > 0
            ? (byte)1
            : (effectiveDelta < 0 ? (byte)2 : (byte)0);

        NpcGiftReward reward = default;
        var grants = new List<QuestItemGrant>();
        if (!dailyLimit && !moodGift)
        {
            if (rule.Rewards.TryGetValue(SocialAndGuildRules.NpcRewardKey(beforeLevel, mood, change), out List<NpcGiftReward>? rewards))
            {
                uint total = 0;
                foreach (NpcGiftReward row in rewards)
                    total += row.Weight;

                if (total != 0)
                {
                    uint roll = (uint)Random.Shared.NextInt64(0L, total);
                    foreach (NpcGiftReward row in rewards)
                    {
                        if (roll < row.Weight)
                        {
                            reward = row;
                            break;
                        }
                        roll -= row.Weight;
                    }
                }
            }

            if (reward.Item != 0)
            {
                ItemDefinition target = services.ResolveItemDefinition(reward.Item);
                if (!target.Valid || !target.Stackable || target.Space != 0)
                    return Fail(1);

                var grant = new QuestItemGrant
                {
                    Item = new CharacterItem
                    {
                        ItemKey = reward.Item,
                        ItemCount = reward.Count,
                    },
                    Begin = target.Begin,
                    End = target.End,
                    Stackable = true,
                    StackLimit = target.StackLimit,
                };
                if (target.Begin == 41 && target.End == 72)
                {
                    grant.ExtraStackBegin = 3;
                    grant.ExtraStackEnd = 8;
                }
                grants.Add(grant);
            }
        }

        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        if (!dailyLimit)
        {
            var owner = new AccountTrade
            {
                AccountId = accountId,
                NpcGift = gift,
            };
            StoreItemResult tradeRes = services.Characters.TradeItems(
                current.CharacterId,
                [source],
                [count],
                [],
                0,
                0,
                grants,
                delivered,
                consumed,
                out _,
                owner);

            if (tradeRes != StoreItemResult.Ok)
                return Fail(tradeRes == StoreItemResult.Full ? (byte)7 : (byte)19);

            if (moodGift)
                mood = gift.ResultMood;
        }

        byte afterLevel = (byte)catalog.Level(gift.NewFavor);
        var reply = new ByteBuffer(32);
        reply.U8(1);
        reply.U8(0);
        reply.U16(npc);
        reply.U8(0);
        reply.U8(mood);
        reply.U8(space);
        reply.U16(slot);
        reply.U32(item);
        reply.U32(source.ItemCount - (dailyLimit ? 0u : count));
        reply.U8(moodGift ? (byte)1 : (byte)0);
        reply.U8(afterLevel > beforeLevel ? (byte)1 : (afterLevel < beforeLevel ? (byte)2 : (byte)0));
        reply.U8(change);
        reply.U8(dailyLimit ? (byte)2 : (insufficient ? (byte)1 : (byte)0));
        reply.U16(gift.NewFavor);
        if (!moodGift)
        {
            reply.U32(reward.Item);
            reply.U32(reward.Count);
        }

        if (!SendPacket(1, (ushort)ClientCommand.GIVE_GIFT_TO_NPC, reply.Raw()))
            return DispatchResult.Disconnect;

        if (delivered.Count > 0)
        {
            List<CharacterItem> updated = services.Characters.ListItems(current.CharacterId);
            var changed = new List<CharacterItem>();
            foreach (CharacterItem row in updated)
            {
                bool matched = false;
                foreach (CharacterItem value in delivered)
                {
                    if (value.Space == row.Space && value.SlotIndex == row.SlotIndex)
                    {
                        matched = true;
                        break;
                    }
                }
                if (matched)
                    changed.Add(row);
            }

            if (!SendPacket(0, (ushort)ServerNotification.UPDATE_ITEM_LIST, InventoryPackets.BuildInventorySync(0, changed)))
                return DispatchResult.Disconnect;
        }

        DnfLog.Info(
            "server",
            $"Citris NPC gift character={current.CharacterId} npc={npc} item={item} count={count} " +
            $"favor={gift.Expected.Favor}->{gift.NewFavor} mood={mood} key_next_compat={(moodGift ? 1u : 0u)} " +
            $"exception={(dailyLimit ? 2u : (insufficient ? 1u : 0u))} reward={reward.Item}:{reward.Count}");

        return DispatchResult.Continue;
    }
}
