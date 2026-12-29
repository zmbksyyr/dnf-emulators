namespace Citris60.Server;

/// <summary>
/// 拍卖行服务开启通知、均价查询、上架撤单、竞拍一口价与条件检索处理器（对应 C++ handlers/auction.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    /// <summary>
    /// 解析物品拍卖行分类号：优先查询 etc/iteminfo.dat 目录，对未收录的宠物蛋/宠物装备/宠物消耗品按脚本类型兜底映射至 132..136 段。
    /// </summary>
    private static bool TryResolveAuctionCategory(GameServices services, uint itemKey, out ushort category)
    {
        if (services.AuctionCategories.TryGetValue(itemKey, out category))
            return true;

        category = 0;
        if (services.Pvf is null)
            return false;

        if (services.EquipmentList.TryGetValue(itemKey, out string? eqPath))
        {
            ItemCommerce commerce = PvfScriptHelpers.ReadItemCommerce(services.Pvf.ReadText("equipment/" + eqPath));
            category = commerce.EquipmentType switch
            {
                "`[creature]`" => 132,
                "`[artifact red]`" => 133,
                "`[artifact blue]`" => 134,
                "`[artifact green]`" => 135,
                _ => (ushort)0,
            };
            return category != 0;
        }

        if (services.StackableList.TryGetValue(itemKey, out _))
        {
            ItemDefinition def = services.ResolveItemDefinition(itemKey);
            if (def.Valid && def.Space == 7)
            {
                category = 136;
                return true;
            }
        }

        return false;
    }

    internal bool syncAuction()
    {
        if (character.auctionStateSent || !character.selectedCharacterValid)
            return true;

        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.AUCTION_SERVICE_STATE,
            Body = [1],
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(notice);
        if (!TcpServer.SendAll(client, bytes))
            return false;

        character.auctionStateSent = true;
        return true;
    }

    internal DispatchResult Handle_AUCTION(WireFrame frame)
    {
        if (!HasValidSelectedCharacterLease())
            return DispatchResult.Continue;

        var command = (ClientCommand)frame.ProtocolId;
        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = command == ClientCommand.AUCTION_SEARCH_BY_NO_ITEM_KEY
                ? (ushort)ClientCommand.AUCTION_SEARCH_BY_ITEM_KEY
                : frame.ProtocolId,
            Body = [0, 151],
        };

        long id = character.selectedCharacter.CharacterId;
        long now = UnixNow();
        bool changed = false;
        uint gold = 0;
        var affected = new List<CharacterItem>();

        if (AuctionPackets.ValidAuctionRequest(command, frame.Body) && character.dungeon.activeDungeonId == 0)
        {
            if (command == ClientCommand.AUCTION_ASK_AVERAGE_PRICE)
            {
                if (services.Characters.AuctionAverage(
                        BinaryHelpers.RdU32(frame.Body.AsSpan(0, 4)),
                        frame.Body[4],
                        out uint average))
                {
                    var body = new ByteBuffer(5);
                    body.U8(1);
                    body.U32(average);
                    reply.Body = body.Raw();
                }
            }
            else if (command == ClientCommand.AUCTION_REGIST_ITEM)
            {
                if (!AuctionRules.ReadAuctionRegistration(frame.Body, out AuctionRegistration request))
                {
                    reply.Body = [0, 150];
                }
                else
                {
                    List<CharacterItem> items = services.Characters.ListItems(id);
                    CharacterItem? source = null;
                    foreach (CharacterItem item in items)
                    {
                        if (item.Space == request.Space && item.SlotIndex == request.Slot)
                        {
                            source = item;
                            break;
                        }
                    }

                    if (source is null || source.ItemKey != request.Item)
                    {
                        reply.Body = [0, 146];
                    }
                    else if (source.ItemCount < request.Count)
                    {
                        reply.Body = [0, 144];
                    }
                    else
                    {
                        ItemDefinition rule = services.ResolveItemDefinition(source.ItemKey);
                        IReadOnlyDictionary<uint, string> index = rule.Stackable ? services.StackableList : services.EquipmentList;
                        var premiums = new List<PremiumState>();
                        var itemLocks = new List<ItemLockState>();

                        if (rule.Valid &&
                            (source.Space == 0 || source.Space == 1 || source.Space == 7) &&
                            source.CreatureUid == 0 &&
                            index.TryGetValue(source.ItemKey, out string? relPath) &&
                            services.Pvf is not null &&
                            PvfScriptHelpers.FitsInventorySlot(rule, source.Space, source.SlotIndex) &&
                            services.Characters.LoadPremiums(accountId, premiums) &&
                            services.Characters.ListItemLocks(id, itemLocks))
                        {
                            bool isLocked = false;
                            foreach (ItemLockState lockRow in itemLocks)
                            {
                                if (lockRow.Space == source.Space && lockRow.Slot == source.SlotIndex)
                                {
                                    isLocked = true;
                                    break;
                                }
                            }

                            string scriptText = services.Pvf.ReadText((rule.Stackable ? "stackable/" : "equipment/") + relPath);
                            bool validPetContainer = source.Space != 7 ||
                                                     source.SlotIndex >= 140 ||
                                                     CreatureRules.ReadCreatureEquipment(scriptText).Subtype == 1;
                            ItemCommerce info = PvfScriptHelpers.ReadItemCommerce(scriptText);

                            bool coupon = false;
                            foreach (PremiumState state in premiums)
                            {
                                if (state.Kind == 29 && state.ExpiresAt > now)
                                {
                                    coupon = true;
                                    break;
                                }
                            }

                            if (!isLocked &&
                                validPetContainer &&
                                PvfScriptHelpers.CanTransferItem(info, source.Sealed) &&
                                (source.ExpiresAt == 0 || source.ExpiresAt > now) &&
                                !(source.Space == 1 && source.ExpiresAt != 0) &&
                                (!info.OtherCurrency || coupon) &&
                                (rule.Stackable || request.Count == 1))
                            {
                                CharacterItem listingItem = source.Clone();
                                listingItem.ItemCount = request.Count;

                                // s255：活动 57「消费陷阱与拍卖行的保护费」—— 上架押金 / 成交手续费按活动配置（未配置走系统默认 10,000 金币 / 3~5%）。
                                EventProtectionFeeConfig? protectionFee = services.ActiveEventEffects(out EventEffects protectionEvents)
                                    ? protectionEvents.ProtectionFee
                                    : null;
                                uint listingDeposit = protectionFee?.EffectiveDepositGold ?? 10_000u;
                                int feeOverride = protectionFee is { FeePercent: >= 0 } ? protectionFee.FeePercent : -1;
                                // s258：活动 29「层层阻力，寸步难行」—— 各类交易手续费：拍卖行成交费率在原费率（活动 57 覆盖值或系统默认）上 +配置%×卖家有效黑名单层数，封顶 100%
                                uint stubbornTradeStacks = services.Characters.GetBlacklistPoints(id);
                                int stubbornTradeExtra = EventStubbornRules.TradeFeeExtraPercent(stubbornTradeStacks);
                                if (stubbornTradeExtra > 0)
                                {
                                    int baseFee = feeOverride >= 0 ? feeOverride : (coupon ? 3 : 5);
                                    feeOverride = Math.Clamp(baseFee + stubbornTradeExtra, 0, 100);
                                    DnfLog.Info("event", $"event 29 auction fee seller={id} stacks={stubbornTradeStacks} base={baseFee}% extra={stubbornTradeExtra}% final={feeOverride}%");
                                }

                                var trade = new AuctionTrade();
                                trade.Listing.Seller = id;
                                trade.Listing.CreatedAt = now;
                                trade.Listing.Item = listingItem;
                                trade.Listing.Bid = request.Bid;
                                trade.Listing.Buyout = request.Buyout;
                                trade.Listing.DepositGold = listingDeposit;
                                trade.FeePercentOverride = feeOverride;

                                var owner = new AccountTrade
                                {
                                    AccountId = accountId,
                                    Auction = trade,
                                };
                                var added = new List<CharacterItem>();
                                var removed = new List<CharacterItem>();

                                StoreItemResult result = services.Characters.TradeItemsWithPetSupport(
                                    id,
                                    [source.Clone()],
                                    [request.Count],
                                    listingDeposit,
                                    added,
                                    removed,
                                    out gold,
                                    owner);

                                if (result == StoreItemResult.Ok)
                                {
                                    reply.Body = [1];
                                    changed = true;
                                    affected.Add(source.Clone());
                                }
                                else
                                {
                                    byte errCode = trade.ListingLimitReached
                                        ? (byte)149
                                        : owner.FundsFailure == TradeFundsFailure.Gold
                                            ? (byte)145
                                            : (byte)151;
                                    reply.Body = [0, errCode];
                                }
                            }
                            else
                            {
                                reply.Body = [0, 149];
                            }
                        }
                    }
                }
            }
            else if (command == ClientCommand.AUCTION_REGIST_CANCEL)
            {
                ulong listing = BinaryHelpers.RdU64(frame.Body.AsSpan(0, 8));
                if (listing != 0 && listing <= long.MaxValue)
                {
                    var trade = new AuctionTrade { Cancel = true };
                    trade.Listing.Id = (long)listing;
                    trade.Listing.Seller = id;

                    var owner = new AccountTrade
                    {
                        AccountId = accountId,
                        Auction = trade,
                    };
                    var added = new List<CharacterItem>();
                    var removed = new List<CharacterItem>();

                    if (services.Characters.TradeItems(id, [], [], [], 0, 0, [], added, removed, out gold, owner) == StoreItemResult.Ok)
                        reply.Body = [1];
                }
            }
            else if (command == ClientCommand.AUCTION_BIDDING)
            {
                ulong listing = BinaryHelpers.RdU64(frame.Body.AsSpan(4, 8));
                if (listing != 0 && listing <= long.MaxValue)
                {
                    uint bidAmount = BinaryHelpers.RdU32(frame.Body.AsSpan(0, 4));
                    byte error = services.Characters.BidAuction(accountId, id, (long)listing, bidAmount, out gold);
                    if (error != 0)
                    {
                        reply.Body = [0, error];
                    }
                    else
                    {
                        reply.Body = [1];
                        changed = true;
                    }
                }
            }
            else
            {
                bool mine = command == ClientCommand.AUCTION_MY_REGISTED_ITEM_INFO;
                bool bids = command == ClientCommand.AUCTION_MY_BIDDING_INFO;
                var rows = new List<AuctionEscrow>();
                byte scope = mine ? (byte)0 : bids ? (byte)1 : (byte)2;

                if (services.Characters.ListAuctionEscrow(accountId, id, rows, scope))
                {
                    uint offset = 0;
                    if (!mine && !bids)
                    {
                        offset = BinaryHelpers.RdU32(frame.Body.AsSpan(0, 4));
                        bool keyed = command == ClientCommand.AUCTION_SEARCH_BY_ITEM_KEY;
                        byte minimum = frame.Body[keyed ? 4 : 7];
                        byte maximum = frame.Body[keyed ? 5 : 8];
                        ushort category = AuctionPackets.AuctionSearchCategory(command, frame.Body);

                        rows.RemoveAll(row =>
                        {
                            if (category != ushort.MaxValue && category != 10002)
                            {
                                if (!TryResolveAuctionCategory(services, row.Item.ItemKey, out ushort actualCategory) ||
                                    !AuctionCatalogRules.AuctionCategoryMatches(category, actualCategory))
                                {
                                    return true;
                                }
                            }

                            byte enhance = (byte)(row.Item.ItemAttr & 31);
                            if (enhance < minimum || enhance > maximum)
                                return true;

                            if (keyed)
                            {
                                int keyCount = frame.Body[6];
                                for (int i = 0; i < keyCount; i++)
                                {
                                    if (BinaryHelpers.RdU32(frame.Body.AsSpan(9 + i * 4, 4)) == row.Item.ItemKey)
                                        return false;
                                }
                                return true;
                            }

                            ItemDefinition definition = services.ResolveItemDefinition(row.Item.ItemKey);
                            IReadOnlyDictionary<uint, string> index = definition.Stackable ? services.StackableList : services.EquipmentList;
                            if (!index.TryGetValue(row.Item.ItemKey, out string? relPath) || services.Pvf is null)
                                return true;

                            string text = services.Pvf.ReadText((definition.Stackable ? "stackable/" : "equipment/") + relPath);
                            ItemCommerce info = PvfScriptHelpers.ReadItemCommerce(text);
                            if (frame.Body[6] != 6 && frame.Body[6] != info.Rarity)
                                return true;

                            var fields = QuestRules.ReadQuestFields(text);
                            List<string> values = QuestRules.QuestValues(fields, "[minimum level]");
                            if (values.Count == 0)
                                values = QuestRules.QuestValues(fields, "[creature minimum level]");
                            int level = 0;
                            if (values.Count > 0 && !QuestRules.QuestInteger(values[0], out level))
                                return true;

                            return (frame.Body[9] != 0 || frame.Body[10] != 0) &&
                                   (level < frame.Body[9] || level > frame.Body[10]);
                        });
                    }

                    uint total = (uint)rows.Count;
                    IReadOnlyList<AuctionEscrow> pageRows = rows;
                    if (!mine && !bids)
                    {
                        int first = (int)Math.Min((long)offset, rows.Count);
                        int last = Math.Min(first + 60, rows.Count);
                        pageRows = rows.GetRange(first, last - first);
                    }
                    reply.Body = AuctionPackets.BuildAuctionRows(
                        command,
                        pageRows,
                        total,
                        now,
                        citris2009: _frontend.Profile == FrontendProfile.Citris2009);
                }
            }
        }

        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(reply);
        DnfLog.Info("auction", $"character={id} command={frame.ProtocolId} request={BinaryHelpers.HexPrefix(frame.Body, 96)} reply={BinaryHelpers.HexPrefix(reply.Body, 128)}");
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (changed && !syncTradeInventory(affected, gold))
            return DispatchResult.Disconnect;

        nextMailPoll = 0;
        return DispatchResult.Continue;
    }
}
