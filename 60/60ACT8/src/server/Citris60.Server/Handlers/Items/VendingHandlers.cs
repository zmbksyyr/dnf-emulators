namespace Citris60.Server;

/// <summary>
/// 自动售货机投币摇奖处理器
/// （1:1 对应 C++ handlers/vending.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_USE_VENDING_MACHINE(WireFrame frame) =>
        Handle_USE_VENDING_MACHINE(frame, (ushort)ClientCommand.USE_VENDING_MACHINE);

    /// <summary>
    /// 60ACT8 客户端黑钻售货机请求走 CMD 232（而非内部 CitrisCore 枚举的 234）。
    /// 包体与 Citris 布局一致：u32 machine + u32 group + u16 slot + 6 字节零填充；
    /// 回包 ProtocolId 必须回显 232，否则客户端不认领投币结果。
    /// </summary>
    internal DispatchResult Handle_USE_VENDING_MACHINE(WireFrame frame, ushort replyOpcode)
    {
        bool sized = (frame.Body.Length == 10 || frame.Body.Length == 16) &&
                     ItemScriptSectionHelpers.AllZero(frame.Body.AsSpan(10));
        uint machine = sized ? BinaryHelpers.RdU32(frame.Body.AsSpan(0, 4)) : 0u;
        uint groupId = sized ? BinaryHelpers.RdU32(frame.Body.AsSpan(4, 4)) : 0u;
        ushort slot = sized ? BinaryHelpers.RdU16(frame.Body.AsSpan(8, 2)) : ushort.MaxValue;

        bool success = false;
        byte error = 17;
        uint remaining = 0;
        uint originalCoinCount = 0;
        uint gold = 0;
        LotteryChoice reward = default;
        var trade = new AccountTrade { AccountId = accountId };
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();

        if (sized &&
            character.selectedCharacterValid &&
            character.characterLease is { IsActive: true } lease &&
            lease.CharacterId == character.selectedCharacter.CharacterId &&
            services.Pvf is not null &&
            character.dungeon.activeDungeonId == 0 &&
            !character.dungeon.characterDead &&
            character.areaInitialized)
        {
            Dictionary<uint, string> machines = PvfScriptHelpers.ParseItemList(services.Pvf.ReadText("etc/vendingmachine.lst"));
            if (machines.TryGetValue(machine, out string? path) &&
                VendingRules.ReadVendingGroups(services.Pvf.ReadText("etc/" + path), out List<VendingGroup> groups))
            {
                VendingGroup? group = null;
                for (int i = 0; i < groups.Count; i++)
                {
                    if (groups[i].Id == groupId)
                    {
                        group = groups[i];
                        break;
                    }
                }

                List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
                CharacterItem? source = null;
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i].Space == 0 && items[i].SlotIndex == slot)
                    {
                        source = items[i];
                        break;
                    }
                }

                long now = UnixNow();
                if (group is not null &&
                    source is not null &&
                    source.ItemKey == group.Material &&
                    !(source.ExpiresAt != 0 && source.ExpiresAt <= now) &&
                    PvfScriptHelpers.FitsMainBagSlot(services.ResolveItemDefinition(source.ItemKey), slot))
                {
                    if (source.ItemCount < group.Cost)
                    {
                        error = 22;
                    }
                    else
                    {
                        originalCoinCount = source.ItemCount;
                        if (source.ItemCount == group.Cost)
                            trade.AvoidMainBagSlot = slot;

                        ulong roll = (ulong)Random.Shared.NextInt64(0L, (long)group.Total);
                        reward = VendingRules.SelectVendingReward(group, roll);
                        var grants = new List<QuestItemGrant>();
                        bool valid = reward.Count != 0;
                        uint credit = 0;

                        if (reward.Item == 0)
                        {
                            credit = reward.Count;
                        }
                        else if (reward.Item == 1)
                        {
                            trade.RevivalCredit = reward.Count;
                        }
                        else if (PremiumRules.ResolvePremiumPurchase(
                                     reward.Item,
                                     reward.Count,
                                     services.PremiumDefinitions(),
                                     out PremiumPurchase resolvedPremium))
                        {
                            trade.Premium = resolvedPremium;
                        }
                        else
                        {
                            ItemDefinition definition = services.ResolveItemDefinition(reward.Item);
                            var index = definition.Stackable ? services.StackableList : services.EquipmentList;
                            ItemExpiryRule expiry = default;

                            valid = valid &&
                                    definition.Valid &&
                                    index.TryGetValue(reward.Item, out string? itemPath) &&
                                    ItemExpiryRules.ReadItemExpiry(
                                        services.Pvf.ReadText((definition.Stackable ? "stackable/" : "equipment/") + itemPath),
                                        out expiry);

                            if (valid)
                            {
                                long expiresAt = expiry.Days != 0
                                    ? now + (long)expiry.Days * 86400L
                                    : expiry.Absolute;
                                valid = ItemRewardGrantRules.AppendItemRewardGrants(
                                    services,
                                    reward.Item,
                                    reward.Count,
                                    grants,
                                    expiresAt);
                            }
                        }

                        if (valid)
                        {
                            StoreItemResult result = services.Characters.TradeItems(
                                character.selectedCharacter.CharacterId,
                                [source],
                                [group.Cost],
                                [],
                                0,
                                credit,
                                grants,
                                delivered,
                                consumed,
                                out gold,
                                trade);

                            success = result == StoreItemResult.Ok;
                            error = result == StoreItemResult.Full ? (byte)4 : (byte)17;
                            if (success)
                                remaining = source.ItemCount - group.Cost;
                        }
                    }
                }
            }
        }

        var body = new ByteBuffer(64);
        body.U8(success ? (byte)1 : (byte)0);
        if (!success)
        {
            body.U8(error);
        }
        else
        {
            body.U16(slot);
            body.U32(remaining);
            body.U32(reward.Item);
            body.U32(reward.Count);
            body.U32(uint.MaxValue);
            body.U32(0);

            character.selectedCharacter.Gold = gold;
            character.selectedCharacter.RevivalCoins = trade.RevivalBalance;

            var updates = new List<CharacterItem>();
            if (delivered.Count > 0 && !readTradeResults(delivered, updates))
                return DispatchResult.Disconnect;

            // 当硬币堆叠数 > 1 且本次刚好扣完（remaining == 0）时，显式追加 ItemKey = uint.MaxValue 清空客户端残留的 0 数量硬币对象
            if (originalCoinCount > 1 && remaining == 0)
            {
                updates.Add(new CharacterItem
                {
                    Space = 0,
                    SlotIndex = slot,
                    ItemKey = uint.MaxValue,
                    ItemCount = 0,
                });
            }

            List<CharacterItem> currencies = InventoryPackets.CharacterCurrencyItems(character.selectedCharacter);
            if (reward.Item == 0)
                updates.Add(currencies[0]);
            if (trade.RevivalCredit != 0)
                updates.Add(currencies[1]);

            body.U16((ushort)updates.Count);
            for (int i = 0; i < updates.Count; i++)
            {
                CharacterItem item = updates[i];
                byte[] encoded = InventoryPackets.BuildInventorySync(item.Space, [item], 0, includeCargoCapacity: false);
                body.U8(item.Space);
                if (encoded.Length > 3)
                    body.Append(encoded.AsSpan(3));
            }
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = replyOpcode,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        DnfLog.Info(
            "server",
            $"Citris vending machine={machine} group={groupId} slot={slot} reward={reward.Item} count={reward.Count} committed={(success ? 1u : 0u)} error={(success ? (byte)0 : error)}");

        if (success && trade.Premium.Kind != 0 && !syncPremiums(true))
            return DispatchResult.Disconnect;

        return DispatchResult.Continue;
    }
}
