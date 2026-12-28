namespace Citris60.Server;

/// <summary>
/// 加百利神秘商店、NPC 商店购买、物品出售与诺顿标准装备分解处理器
/// （1:1 对应 C++ handlers/commerce.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal SecretShopPlan activeSecretShop()
    {
        if (character.dungeon.partyRun is { } run && partyRunSlot() is >= 0 and int slot)
            return run.Members[slot].SecretShop;

        return character.dungeon.World().SecretShop;
    }

    internal bool sendSecretShopItems()
    {
        SecretShopPlan shop = activeSecretShop();
        if (shop.Sales.Count == 0)
            return true;

        var body = new ByteBuffer(4 + shop.Sales.Count * 22);
        body.U32((uint)shop.Sales.Count);
        for (int i = 0; i < shop.Sales.Count; i++)
        {
            SecretShopSale sale = shop.Sales[i];
            body.U32(sale.Item);
            body.U8((byte)sale.Type);
            body.U32(sale.Price);
            body.U32(sale.Limit);
            body.U32(sale.Material);
            body.U32(sale.MaterialCount);
            body.U8(0);
        }

        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = 283,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        return TcpServer.SendAll(client, codec.EncodeServer(notice));
    }

    internal DispatchResult Handle_SECRET_SHOP_OPEN_CLOSE(WireFrame frame)
    {
        if (!character.selectedCharacterValid ||
            character.dungeon.activeDungeonId == 0 ||
            !character.dungeon.World().dungeonClearSent ||
            character.dungeon.dungeonLoadingPending ||
            frame.Body.Length < 1)
        {
            return DispatchResult.Continue;
        }

        using PartyRunGuard guard = lockPartyRun();
        if (character.dungeon.partyRun is { } run && partyRunSlot() is >= 0 and int slot)
        {
            SecretShopPlan shop = run.Members[slot].SecretShop;
            run.Members[slot].SecretShopOpen = frame.Body[0] != 0 && shop.Npc != 0 && shop.Npc != 1000 && shop.Sales.Count > 0;
        }

        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_SECRET_SHOP_BUY(WireFrame frame)
    {
        using PartyRunGuard guard = lockPartyRun();
        byte error = 17;
        bool bought = false;
        uint balance = 0;
        uint remaining = 0;
        uint materialKey = uint.MaxValue;
        uint materialRemaining = 0;
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();

        uint key = frame.Body.Length >= 8 ? BinaryHelpers.RdU32(frame.Body.AsSpan(0, 4)) : 0u;
        uint count = frame.Body.Length >= 8 ? BinaryHelpers.RdU32(frame.Body.AsSpan(4, 4)) : 0u;
        DungeonSessionState dungeon = character.dungeon;
        SecretShopPlan shop = activeSecretShop();

        if (character.selectedCharacterValid &&
            dungeon.activeDungeonId != 0 &&
            dungeon.World().dungeonClearSent &&
            !dungeon.dungeonLoadingPending &&
            frame.Body.Length >= 8 &&
            frame.Body.Length <= 16 &&
            ItemScriptSectionHelpers.AllZero(frame.Body.AsSpan(8)) &&
            count != 0 &&
            count <= int.MaxValue &&
            services.Pvf is not null)
        {
            int offerIndex = -1;
            for (int i = 0; i < shop.Sales.Count; i++)
            {
                if (shop.Sales[i].Item == key)
                {
                    offerIndex = i;
                    break;
                }
            }

            if (offerIndex >= 0)
            {
                SecretShopSale offer = shop.Sales[offerIndex];
                long characterId = character.selectedCharacter.CharacterId;
                if (!shop.Purchased.TryGetValue(characterId, out Dictionary<uint, uint>? charPurchases))
                {
                    charPurchases = [];
                    shop.Purchased[characterId] = charPurchases;
                }

                charPurchases.TryGetValue(key, out uint used);
                error = 95;

                if (used <= offer.Limit && count <= offer.Limit - used)
                {
                    ItemDefinition rule = services.ResolveItemDefinition(key);
                    if (rule.Valid &&
                        (rule.Stackable || count == 1) &&
                        (rule.Space == 0 || (rule.Space == 7 && rule.Begin == 140 && rule.End == 188)) &&
                        PvfScriptHelpers.CommerceProduct(offer.Price, count, out uint cost) &&
                        PvfScriptHelpers.CommerceProduct(offer.MaterialCount, count, out uint materialsCount))
                    {
                        var index = rule.Stackable ? services.StackableList : services.EquipmentList;
                        if (index.TryGetValue(key, out string? path))
                        {
                            string prefix = rule.Stackable ? "stackable/" : "equipment/";
                            ItemCommerce info = PvfScriptHelpers.ReadItemCommerce(services.Pvf.ReadText(prefix + path));

                            var grant = new QuestItemGrant
                            {
                                Item = new CharacterItem
                                {
                                    Space = rule.Space,
                                    ItemKey = key,
                                    ItemCount = count,
                                    Durability = info.Durability,
                                    Sealed = !rule.Stackable && (info.Attach == "`[sealing]`" || info.Attach == "`[sealing trade]`"),
                                },
                                Begin = rule.Begin,
                                End = rule.End,
                                Stackable = rule.Stackable,
                                StackLimit = rule.StackLimit,
                            };

                            var materials = new List<EntryItemCost>();
                            bool valid = info.Valid;
                            if (offer.Type == 1)
                            {
                                ItemDefinition material = services.ResolveItemDefinition(offer.Material);
                                valid = valid && material.Valid && material.Stackable && material.Space == 0 && materialsCount != 0;
                                materials.Add(new EntryItemCost
                                {
                                    Item = offer.Material,
                                    Count = materialsCount,
                                    Consume = true,
                                });
                            }

                            if (valid)
                            {
                                StoreItemResult result = services.Characters.TradeItems(
                                    characterId,
                                    [],
                                    [],
                                    materials,
                                    cost,
                                    0,
                                    [grant],
                                    delivered,
                                    consumed,
                                    out balance);

                                bought = result == StoreItemResult.Ok;
                                error = result == StoreItemResult.Full ? (byte)4 : (byte)10;
                                if (bought)
                                {
                                    used += count;
                                    charPurchases[key] = used;
                                    remaining = offer.Limit - used;
                                    character.selectedCharacter.Gold = balance;

                                    if (offer.Type == 1)
                                    {
                                        materialKey = offer.Material;
                                        List<CharacterItem> currentItems = services.Characters.ListItems(characterId);
                                        for (int i = 0; i < currentItems.Count; i++)
                                        {
                                            if (currentItems[i].Space == 0 && currentItems[i].ItemKey == materialKey)
                                                materialRemaining += currentItems[i].ItemCount;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        var codec = new WireCodec(services.Config.Mode);
        if (bought)
        {
            for (int i = 0; i < delivered.Count; i++)
            {
                CharacterItem item = delivered[i];
                var body = new ByteBuffer(30);
                body.U8(1);
                body.U32(balance);
                body.U16((ushort)item.SlotIndex);
                body.U32(item.ItemKey);
                body.U32(item.ItemCount);
                body.U8((byte)item.EnhanceType);
                body.U16((ushort)item.EnhanceValue);
                body.U32(materialKey);
                body.U32(materialRemaining);
                body.U32(remaining);

                var reply = new WireFrame
                {
                    Type = 1,
                    ProtocolId = 305,
                    Body = body.Raw(),
                };
                byte[] bytes = codec.EncodeServer(reply);
                if (!TcpServer.SendAll(client, bytes))
                    return DispatchResult.Disconnect;
            }

            consumed.AddRange(delivered);
            if (!syncTradeInventory(consumed, balance))
                return DispatchResult.Disconnect;
        }
        else
        {
            var reply = new WireFrame
            {
                Type = 1,
                ProtocolId = 305,
                Body = [0, error],
            };
            byte[] bytes = codec.EncodeServer(reply);
            if (!TcpServer.SendAll(client, bytes))
                return DispatchResult.Disconnect;
        }

        DnfLog.Info(
            "server",
            $"Citris secret shop buy item={key} count={count} committed={(bought ? 1u : 0u)} error={(bought ? (byte)0 : error)}");
        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_BUY_ITEM(WireFrame frame)
    {
        uint key = frame.Body.Length >= 12 ? BinaryHelpers.RdU32(frame.Body.AsSpan(0, 4)) : 0u;
        uint count = frame.Body.Length >= 12 ? BinaryHelpers.RdU32(frame.Body.AsSpan(4, 4)) : 0u;
        uint shop = frame.Body.Length >= 12 ? BinaryHelpers.RdU32(frame.Body.AsSpan(8, 4)) : 0u;

        byte error = 17;
        uint balance = 0;
        uint cost = 0;
        uint medalCost = 0;
        uint materialCount = 0;
        uint cera = 0;
        uint winPointsBalance = character.selectedCharacter.WinPoints;
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        bool bought = false;
        string knightBlockedReason = string.Empty;

        // 除地下城/高塔专用德利拉商店（1000/1001）外，其余收录在 itemshop/itemshop.lst 中的商店（含赛丽亚代币商店 7000）均允许城镇购买
        bool townPurchase = character.dungeon.activeDungeonId == 0 && shop != 1000 && shop != 1001;
        bool dungeonClearPurchase = character.dungeon.activeDungeonId != 0 &&
                                    character.dungeon.World().dungeonClearSent &&
                                    !character.dungeon.dungeonLoadingPending &&
                                    (shop == 1000 || shop == 1001);
        // 支持死亡之塔/迷妄之塔层间及通关后德利拉商店（1000/1001）购买
        bool towerPurchase = character.dungeon.activeDungeonId != 0 &&
                             character.dungeon.towerFloor != 0 &&
                             !character.dungeon.dungeonLoadingPending &&
                             (shop == 1000 || shop == 1001);

        if (character.selectedCharacterValid &&
            (townPurchase || dungeonClearPurchase || towerPurchase) &&
            services.Pvf is not null &&
            key != 0 &&
            count != 0 &&
            count <= int.MaxValue)
        {
            Dictionary<uint, string> shops = PvfScriptHelpers.ParseItemList(services.Pvf.ReadText("itemshop/itemshop.lst"));
            ItemDefinition rule = services.ResolveItemDefinition(key);
            var index = rule.Stackable ? services.StackableList : services.EquipmentList;

            if (shops.TryGetValue(shop, out string? shopPath) &&
                rule.Valid &&
                (rule.Space == 0 || (rule.Space == 7 && rule.Begin == 140 && rule.End == 188)) &&
                index.TryGetValue(key, out string? itemPath) &&
                PvfScriptHelpers.ShopContainsItem(services.Pvf.ReadText("itemshop/" + shopPath), key))
            {
                string prefix = rule.Stackable ? "stackable/" : "equipment/";
                ItemCommerce info = PvfScriptHelpers.ReadItemCommerce(services.Pvf.ReadText(prefix + itemPath));
                uint quantity = rule.Stackable ? count : 1u;

                if (info.Valid &&
                    (info.HasPrice || info.Material != 0 || info.Medal != 0) &&
                    !info.UnsupportedShopCurrency &&
                    (rule.Stackable || count == 1) &&
                    PvfScriptHelpers.CommerceProduct(info.Price, quantity, out cost) &&
                    (info.Material == 0 || PvfScriptHelpers.CommerceProduct(info.MaterialCount, quantity, out materialCount)) &&
                    (info.Medal == 0 || PvfScriptHelpers.CommerceProduct(info.Medal, quantity, out medalCost)))
                {
                    var materials = new List<EntryItemCost>();
                    bool validMaterial = true;
                    if (info.Material != 0)
                    {
                        ItemDefinition materialRule = services.ResolveItemDefinition(info.Material);
                        validMaterial = materialRule.Valid && materialRule.Stackable && materialRule.Space == 0;
                        if (validMaterial)
                        {
                            materials.Add(new EntryItemCost
                            {
                                Item = info.Material,
                                Count = materialCount,
                                Consume = true,
                            });
                        }
                    }

                    var grant = new QuestItemGrant
                    {
                        Item = new CharacterItem
                        {
                            Space = rule.Space,
                            ItemKey = key,
                            ItemCount = quantity,
                            Durability = info.Durability,
                            Sealed = !rule.Stackable && (info.Attach == "`[sealing]`" || info.Attach == "`[sealing trade]`"),
                        },
                        Begin = rule.Begin,
                        End = rule.End,
                        Stackable = rule.Stackable,
                        StackLimit = rule.StackLimit,
                    };

                    // s209：66 号活动「骑士源助力活动」—— 8 枚骑士币（7753..7760）只在活动销售窗口 [start, end-60) 内出售，
                    // 且单角色持币上限 999（卖店/丢弃/交易由 PVF `[attach type] `[trade delete]`` + CanDestroyItem/CanTransferItem 天然拦截）。
                    // s210：被拒时在回包后再补发一条 NOTI 12 系统消息（活动未开始 / 已结束准备结算）提示给玩家。
                    bool knightCoinBlocked = false;
#if !VANILLA
                    if (KnightDuelRules.IsCoinItem(key) &&
                        !services.KnightDuelCanBuy(character.selectedCharacter.CharacterId, key, quantity, out string knightReason))
                    {
                        knightCoinBlocked = true;
                        knightBlockedReason = knightReason;
                        error = 17;
                        DnfLog.Info(
                            "knight",
                            $"buy blocked character={character.selectedCharacter.CharacterId} item={key} qty={quantity} reason={knightReason}");
                    }
#endif

                    if (!knightCoinBlocked && validMaterial && services.Characters.LoadAccountCurrency(accountId, out cera))
                    {
                        var trade = new AccountTrade
                        {
                            AccountId = accountId,
                            WinPointsCost = medalCost,
                        };
                        StoreItemResult result = services.Characters.TradeItems(
                            character.selectedCharacter.CharacterId,
                            [],
                            [],
                            materials,
                            cost,
                            0,
                            [grant],
                            delivered,
                            consumed,
                            out balance,
                            trade);

                        bought = result == StoreItemResult.Ok;
                        if (bought)
                            winPointsBalance = trade.WinPointsBalance;
                        // 满包购买返回错误码 4 以弹出正常“物品栏空间不足”提示而非 18
                        error = result == StoreItemResult.Full
                            ? (byte)4
                            : trade.FundsFailure == TradeFundsFailure.Gold
                                ? (byte)10
                                : (byte)17;
                    }
                }
            }
        }

        var codec = new WireCodec(services.Config.Mode);
        bool sent = true;
        if (bought)
        {
            character.selectedCharacter.Gold = balance;
            character.selectedCharacter.WinPoints = winPointsBalance;
            for (int i = 0; i < delivered.Count; i++)
            {
                CharacterItem item = delivered[i];
                var body = new ByteBuffer(40);
                // A66 DisPatcher_BuyItem::send (0x81BE20A)：金币、胜点、决斗点数、点券余额。
                body.U8(1);
                body.U32(balance);
                body.U32(character.selectedCharacter.WinPoints);
                body.U32(0);
                body.U32(cera);
                body.U16((ushort)item.SlotIndex);
                body.U32(item.ItemKey);
                body.U32(item.ItemCount);
                body.U8((byte)item.EnhanceType);
                body.U16((ushort)item.EnhanceValue);
                body.U32(uint.MaxValue);
                body.U32(0);

                var reply = new WireFrame
                {
                    Type = 1,
                    ProtocolId = (ushort)ClientCommand.BUY_ITEM,
                    Body = body.Raw(),
                };
                byte[] bytes = codec.EncodeServer(reply);
                if (!TcpServer.SendAll(client, bytes))
                {
                    sent = false;
                    break;
                }
            }

            if (sent)
            {
                consumed.AddRange(delivered);
                sent = syncTradeInventory(consumed, balance);
            }
        }
        else
        {
            var reply = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.BUY_ITEM,
                Body = [0, error],
            };
            byte[] bytes = codec.EncodeServer(reply);
            sent = TcpServer.SendAll(client, bytes);
        }

#if !VANILLA
        // s210：66 号活动骑士币被拒购买 → 补发一条 NOTI 12 系统消息（聊天栏可见）提示原因。
        // 布局同 SkillHandlers 的聊天栏系统提示：U8(0) + U16(0) + WireString(gbk 文本)。
        if (!bought && !string.IsNullOrEmpty(knightBlockedReason))
        {
            string noticeText = KnightDuelRules.BuyBlockedNoticeText(knightBlockedReason);
            if (noticeText.Length > 0 &&
                ClientText.EncodeClientText(noticeText, 256, out byte[] noticeBytes) && noticeBytes.Length > 0)
            {
                var chatBody = new ByteBuffer(8 + noticeBytes.Length);
                chatBody.U8(0);
                chatBody.U16(0);
                chatBody.WireString(noticeBytes);
                var chatNotice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.CHAT,
                    Body = chatBody.Raw(),
                };
                byte[] chatEncoded = codec.EncodeServer(chatNotice);
                if (sent && !TcpServer.SendAll(client, chatEncoded))
                    sent = false;
                DnfLog.Info("knight", $"buy blocked notice sent character={character.selectedCharacter.CharacterId} reason={knightBlockedReason} text={noticeText}");
            }
        }
#endif

        DnfLog.Info(
            "server",
            $"Citris buy character={character.selectedCharacter.CharacterId} shop={shop} item={key} request={count} cost={cost} medal={medalCost} balance={balance} winPoints={character.selectedCharacter.WinPoints} delivered={delivered.Count} committed={(bought ? 1u : 0u)} error={(bought ? (byte)0 : error)}");

        return sent ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_SELL_ITEM(WireFrame frame)
    {
        byte space = frame.Body.Length == 0 ? byte.MaxValue : frame.Body[0];
        ushort slot = frame.Body.Length >= 5 ? BinaryHelpers.RdU16(frame.Body.AsSpan(1, 2)) : ushort.MaxValue;
        ushort count = frame.Body.Length >= 5 ? BinaryHelpers.RdU16(frame.Body.AsSpan(3, 2)) : (ushort)0;

        bool sold = false;
        uint credit = 0;
        uint balance = 0;
        uint itemKey = 0;
        byte error = 17;
        string reason = "invalid_request";

        if (character.selectedCharacterValid &&
            !character.dungeon.dungeonLoadingPending &&
            (character.dungeon.activeDungeonId == 0 || character.dungeon.World().dungeonClearSent || character.dungeon.towerFloor != 0) &&
            (space == 0 || space == 7) &&
            count != 0 &&
            services.Pvf is not null &&
            frame.Body.Length >= 9 &&
            BinaryHelpers.RdU32(frame.Body.AsSpan(5, 4)) == (uint)space + slot + count)
        {
            reason = "missing_item";
            List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            for (int i = 0; i < items.Count; i++)
            {
                CharacterItem item = items[i];
                if (item.Space != space || item.SlotIndex != slot)
                    continue;

                itemKey = item.ItemKey;

                ItemDefinition rule = services.ResolveItemDefinition(item.ItemKey);
                var index = rule.Stackable ? services.StackableList : services.EquipmentList;
                if (!PvfScriptHelpers.FitsInventorySlot(rule, space, slot) ||
                    !index.TryGetValue(item.ItemKey, out string? foundPath))
                {
                    reason = "invalid_item_slot";
                    break;
                }

                if (count > item.ItemCount)
                {
                    reason = "insufficient_count";
                    break;
                }

                if (!PvfScriptHelpers.ReadSellRate(services.Pvf.ReadText("equipment/pricetable.tbl"), out uint rate))
                {
                    reason = "invalid_sell_rate";
                    break;
                }

                string prefix = rule.Stackable ? "stackable/" : "equipment/";
                ItemCommerce policy = PvfScriptHelpers.ReadItemCommerce(services.Pvf.ReadText(prefix + foundPath));
                if (!PvfScriptHelpers.SellItemValue(policy, rule.Stackable, item.Durability, count, rate, out credit))
                {
                    error = 23;
                    reason = "sale_policy";
                    break;
                }

                var delivered = new List<CharacterItem>();
                var consumed = new List<CharacterItem>();
                sold = services.Characters.TradeItems(
                    character.selectedCharacter.CharacterId,
                    [item],
                    [rule.Stackable ? (uint)count : item.ItemCount],
                    [],
                    0,
                    credit,
                    [],
                    delivered,
                    consumed,
                    out balance) == StoreItemResult.Ok;

                reason = sold ? "ok" : "transaction_rejected";
                break;
            }
        }

        var body = new ByteBuffer(10);
        body.U8(sold ? (byte)1 : (byte)0);
        if (sold)
        {
            body.U32(balance);
            body.U8(space);
            body.U16(slot);
            body.U16(count);
            character.selectedCharacter.Gold = balance;
        }
        else
        {
            body.U8(error);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.SELL_ITEM,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);

        DnfLog.Info(
            "server",
            $"Citris sell character={character.selectedCharacter.CharacterId} slot={slot} count={count} gold={credit} committed={(sold ? 1u : 0u)} space={space} item={itemKey} error={(sold ? (byte)0 : error)} reason={reason}");

        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_DISJOINT_ITEM(WireFrame frame)
    {
        ushort slot = frame.Body.Length >= 3 ? BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2)) : ushort.MaxValue;
        byte space = frame.Body.Length >= 3 ? frame.Body[2] : byte.MaxValue;

        bool completed = false;
        byte error = 17;
        uint itemKey = 0;
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();

        if (character.selectedCharacterValid &&
            !character.dungeon.dungeonLoadingPending &&
            (space == 0 || space == 7) &&
            services.Pvf is not null)
        {
            List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            for (int i = 0; i < items.Count; i++)
            {
                CharacterItem item = items[i];
                if (item.Space != space || item.SlotIndex != slot)
                    continue;

                itemKey = item.ItemKey;

                ItemDefinition definition = services.ResolveItemDefinition(itemKey);
                if (!PvfScriptHelpers.FitsInventorySlot(definition, space, slot) ||
                    definition.Stackable ||
                    !services.EquipmentList.TryGetValue(itemKey, out string? scriptPath))
                {
                    break;
                }

                ItemCommerce policy = PvfScriptHelpers.ReadItemCommerce(services.Pvf.ReadText("equipment/" + scriptPath));
                if (space == 7 &&
                    policy.EquipmentType != "`[artifact red]`" &&
                    policy.EquipmentType != "`[artifact blue]`" &&
                    policy.EquipmentType != "`[artifact green]`")
                {
                    break;
                }

                if (!ItemDisjointRules.CanDisjointItem(policy, definition.Stackable))
                {
                    error = 23;
                    break;
                }

                var results = new List<(uint ItemId, uint Count)>();
                if (!PvfScriptHelpers.ReadSellRate(services.Pvf.ReadText("equipment/pricetable.tbl"), out uint rate) ||
                    !ItemDisjointRules.RollDisjoint(
                        ItemDisjointRules.ReadDisjointRules(services.Pvf.ReadText("etc/disjoint.etc")),
                        policy,
                        rate,
                        Random.Shared,
                        results,
                        DisjointPolicy.Load(services.Config.DatabasePath).AlwaysJackpot))
                {
                    break;
                }

                var grants = new List<QuestItemGrant>(results.Count);
                bool valid = true;
                for (int r = 0; r < results.Count; r++)
                {
                    var result = results[r];
                    ItemDefinition rule = services.ResolveItemDefinition(result.ItemId);
                    if (!rule.Valid || !rule.Stackable || rule.Space != 0)
                    {
                        valid = false;
                        break;
                    }

                    grants.Add(new QuestItemGrant
                    {
                        Item = new CharacterItem
                        {
                            ItemKey = result.ItemId,
                            ItemCount = result.Count,
                            Space = rule.Space,
                        },
                        Begin = rule.Begin,
                        End = rule.End,
                        Stackable = rule.Stackable,
                        StackLimit = rule.StackLimit,
                    });
                }

                if (!valid)
                    break;

                StoreItemResult status = services.Characters.TradeItems(
                    character.selectedCharacter.CharacterId,
                    [item],
                    [item.ItemCount],
                    [],
                    0,
                    0,
                    grants,
                    delivered,
                    consumed,
                    out _);

                completed = status == StoreItemResult.Ok;
                if (status == StoreItemResult.Full)
                    error = 4;
                break;
            }
        }

        var body = new ByteBuffer(8 + delivered.Count * 10);
        body.U8(completed ? (byte)1 : (byte)0);
        if (completed)
        {
            body.U16(slot);
            body.U8(space);
            body.U8((byte)delivered.Count);
            for (int i = 0; i < delivered.Count; i++)
            {
                CharacterItem item = delivered[i];
                body.U16((ushort)item.SlotIndex);
                body.U32(item.ItemKey);
                body.U32(item.ItemCount);
            }
        }
        else
        {
            body.U8(error);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.DISJOINT_ITEM,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);

        DnfLog.Info(
            "server",
            $"Citris disjoint character={character.selectedCharacter.CharacterId} slot={slot} item={itemKey} results={delivered.Count} committed={(completed ? 1u : 0u)} error={(completed ? (byte)0 : error)} body={BinaryHelpers.HexPrefix(reply.Body, 160)}");

        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        return DispatchResult.Continue;
    }
}
