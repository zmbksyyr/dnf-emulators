namespace Citris60.Server;

/// <summary>
/// 个人商店（驴子摆摊）创建、上架开张、浏览、购买与收摊注册表
/// （对应 C++ session/private_store.h、private_store_registry.cpp、private_store_open.cpp、private_store_browse.cpp、private_store_buy.cpp）。
/// </summary>
public sealed partial class PrivateStores
{
    private sealed class Store
    {
        public sealed class Listing
        {
            public ushort Slot { get; set; }
            public uint Price { get; set; }
            public CharacterItem Item { get; set; } = new();
        }

        public TownPresence.Connection? Player { get; init; }
        public TownPresenceState Owner { get; init; } = new();
        public ulong NextPermissionCheck { get; set; }
        public bool Open { get; set; }
        public byte[] TitleBytes { get; set; } = [];
        public List<Listing> Items { get; } = [];
    }

    private sealed class Browser
    {
        public TownPresence.Connection? Player { get; init; }
        public long Character { get; init; }
        public ushort Seller { get; init; }
    }

    private readonly object _mutex = new();
    private readonly SortedDictionary<ushort, Store> _stores = new();
    private readonly SortedDictionary<ushort, Browser> _browsers = new();

    public bool Contains(TownPresence.Connection? player)
    {
        if (player is null)
            return false;

        lock (_mutex)
        {
            if (_stores.TryGetValue(player.ActorId, out Store? store) && ReferenceEquals(store.Player, player))
                return true;
            if (_browsers.TryGetValue(player.ActorId, out Browser? browser) && ReferenceEquals(browser.Player, player))
                return true;
            return false;
        }
    }

    public byte Create(GameServices services, TownPresence.Connection? player, byte[] request) =>
        Create(services, player, request is null ? ReadOnlySpan<byte>.Empty : request.AsSpan());

    public byte Create(GameServices services, TownPresence.Connection? player, ReadOnlySpan<byte> request)
    {
        lock (_mutex)
        {
            if (!SocialSessionHelpers.IsAlive(player) ||
                !services.Town.Snapshot(player, out TownPresenceState owner) ||
                owner.PrivateOwner != 0)
            {
                return 3;
            }

            if ((request.Length != 6 && request.Length != 16) ||
                !ItemScriptSectionHelpers.AllZero(request[6..]))
            {
                return 3;
            }

            if (request[0] != owner.Town || request[1] != owner.Area)
                return 3;

            byte type = services.Channels.ChannelType(owner.Channel);
            if (type is (>= 4 and <= 10) or 13)
                return 3;

            if (!services.Characters.Get(owner.AccountId, owner.Slot, out CharacterRecord current) ||
                current.CharacterId != owner.CharacterId ||
                !current.PrivateStoreEnabled)
            {
                return 3;
            }

            if (_stores.ContainsKey(player!.ActorId))
                return 3;

            TownPresenceState stallOwner = owner.Clone();
            stallOwner.X = BinaryHelpers.RdU16(request.Slice(2, 2));
            stallOwner.Y = BinaryHelpers.RdU16(request.Slice(4, 2));

            _stores[player.ActorId] = new Store
            {
                Player = player,
                Owner = stallOwner,
            };

            // A66 先回复摊主创建确认，再向区域广播新摊位。
            var accepted = new WireFrame
            {
                Type = 1,
                ProtocolId = 88,
                Body = [1],
            };
            if (!services.Town.Send(player, accepted, stallOwner.CharacterId))
            {
                _stores.Remove(player.ActorId);
                return 3;
            }

            var body = new ByteBuffer(8);
            body.U16(player.ActorId);
            body.U8(stallOwner.Town);
            body.U8(stallOwner.Area);
            body.U16(stallOwner.X);
            body.U16(stallOwner.Y);

            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = 78,
                Body = body.Raw(),
            };
            services.Town.SendToArea(player, notice);
            DnfLog.Info("stall", $"create character={stallOwner.CharacterId} actor={player.ActorId} town={stallOwner.Town} area={stallOwner.Area} x={stallOwner.X} y={stallOwner.Y}");
            return 0;
        }
    }

    private bool CloseLocked(GameServices services, TownPresence.Connection? player, bool forced)
    {
        if (player is null)
            return false;

        if (!_stores.TryGetValue(player.ActorId, out Store? found))
            return true;

        TownPresence.Connection? ownerConn = SocialSessionHelpers.IsAlive(found.Player) ? found.Player : null;
        if (found.Player is not null && !ReferenceEquals(found.Player, player))
            return false;
        _ = ownerConn;

        var returned = new List<CharacterItem>();
        if (!services.Characters.ClosePrivateStore(found.Owner.CharacterId, returned))
        {
            DnfLog.Err("stall", $"return failed character={found.Owner.CharacterId}");
            return false;
        }

        var closingBrowsers = new List<ushort>();
        foreach (var kv in _browsers)
        {
            if (kv.Value.Seller != player.ActorId)
                continue;

            if (SocialSessionHelpers.IsAlive(kv.Value.Player))
            {
                var closeNotice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = 80,
                    Body = [],
                };
                services.Town.Send(kv.Value.Player, closeNotice, kv.Value.Character);
            }
            closingBrowsers.Add(kv.Key);
        }
        foreach (ushort key in closingBrowsers)
            _browsers.Remove(key);

        if (services.Characters.Get(found.Owner.AccountId, found.Owner.Slot, out CharacterRecord refreshed) &&
            refreshed.CharacterId == found.Owner.CharacterId)
        {
            List<CharacterItem> inventory = services.Characters.ListItems(refreshed.CharacterId);
            ReadOnlySpan<byte> spaces = [0, 1];
            foreach (byte space in spaces)
            {
                var update = new WireFrame
                {
                    Type = 0,
                    ProtocolId = 13,
                    Body = InventoryPackets.BuildCharacterInventorySync(space, refreshed, inventory),
                };
                services.Town.Send(player, update, refreshed.CharacterId);
            }

            SendPetInventoryDelta(services, player, refreshed.CharacterId, returned, inventory);
        }

        var body = new ByteBuffer(2);
        body.U16(player.ActorId);
        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = 79,
            Body = body.Raw(),
        };
        services.Town.SendToArea(player, notice);

        if (forced)
        {
            var reply = new WireFrame
            {
                Type = 1,
                ProtocolId = 89,
                Body = [1],
            };
            services.Town.Send(player, reply, found.Owner.CharacterId);
        }

        DnfLog.Info("stall", $"close character={found.Owner.CharacterId} actor={player.ActorId}");
        _stores.Remove(player.ActorId);
        return true;
    }

    public bool Close(GameServices services, TownPresence.Connection? player, bool forced)
    {
        lock (_mutex)
        {
            if (player is not null)
                _browsers.Remove(player.ActorId);
            return CloseLocked(services, player, forced);
        }
    }

    public void BeforeCommand(GameServices services, TownPresence.Connection? player, WireFrame frame)
    {
        switch ((ClientCommand)frame.ProtocolId)
        {
            case ClientCommand.EXIT:
            case ClientCommand.RETURN_SELECT_CHARACTER:
            case ClientCommand.SELECT_DUNGEON:
            case (ClientCommand)282:
            case ClientCommand.START_GAME:
            case ClientCommand.SET_USER_AREA:
            case ClientCommand.CREATE_DISJOINT_STORE:
                Close(services, player, true);
                break;
        }
    }

    public void List(GameServices services, TownPresence.Connection? player)
    {
        lock (_mutex)
        {
            if (!services.Town.Snapshot(player, out TownPresenceState visitor))
                return;

            var body = new ByteBuffer();
            body.U8(0);
            byte count = 0;

            foreach (var entry in _stores)
            {
                Store store = entry.Value;
                TownPresenceState owner = store.Owner;
                TownPresence.Connection? seller = SocialSessionHelpers.IsAlive(store.Player) ? store.Player : null;
                if (seller is null ||
                    ReferenceEquals(seller, player) ||
                    !services.Town.Snapshot(seller, out TownPresenceState live) ||
                    live.CharacterId != owner.CharacterId ||
                    live.Channel != visitor.Channel ||
                    live.Town != visitor.Town ||
                    live.Area != visitor.Area ||
                    live.PrivateOwner != visitor.PrivateOwner)
                {
                    continue;
                }

                body.U16(seller.ActorId);
                body.WireString(store.TitleBytes);
                body.U8(store.Open ? (byte)1 : (byte)0);
                body.U8(owner.Town);
                body.U8(owner.Area);
                body.U16(owner.X);
                body.U16(owner.Y);

                if (++count == byte.MaxValue)
                    break;
            }

            body.RawList[0] = count;
            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = 84,
                Body = body.Raw(),
            };
            services.Town.Send(player, notice, visitor.CharacterId);
        }
    }

    public void Tick(GameServices services, TownPresence.Connection? player)
    {
        lock (_mutex)
        {
            if (player is null)
                return;

            if (_browsers.TryGetValue(player.ActorId, out Browser? browser))
            {
                _stores.TryGetValue(browser.Seller, out Store? sellerStore);
                TownPresence.Connection? seller = sellerStore is not null && SocialSessionHelpers.IsAlive(sellerStore.Player)
                    ? sellerStore.Player
                    : null;
                TownPresence.Connection? browserPlayer = SocialSessionHelpers.IsAlive(browser.Player)
                    ? browser.Player
                    : null;

                if (!ReferenceEquals(browserPlayer, player) ||
                    seller is null ||
                    sellerStore is null ||
                    !services.Town.Snapshot(player, out TownPresenceState visitor) ||
                    visitor.CharacterId != browser.Character ||
                    !services.Town.Snapshot(seller, out TownPresenceState sellerLive) ||
                    sellerLive.CharacterId != sellerStore.Owner.CharacterId ||
                    sellerLive.Channel != visitor.Channel ||
                    sellerLive.Town != visitor.Town ||
                    sellerLive.Area != visitor.Area ||
                    sellerLive.PrivateOwner != visitor.PrivateOwner)
                {
                    var close = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = 80,
                        Body = [],
                    };
                    services.Town.Send(player, close, browser.Character);
                    _browsers.Remove(player.ActorId);
                }
            }

            if (!_stores.TryGetValue(player.ActorId, out Store? found))
                return;

            TownPresenceState owner = found.Owner;
            TownPresence.Connection? storePlayer = SocialSessionHelpers.IsAlive(found.Player) ? found.Player : null;
            if (!ReferenceEquals(storePlayer, player) ||
                !services.Town.Snapshot(player, out TownPresenceState live) ||
                live.CharacterId != owner.CharacterId ||
                live.Channel != owner.Channel ||
                live.Town != owner.Town ||
                live.Area != owner.Area)
            {
                CloseLocked(services, player, true);
                return;
            }

            ulong now = (ulong)Environment.TickCount64;
            if (now < found.NextPermissionCheck)
                return;

            found.NextPermissionCheck = now + 1000UL;
            if (!services.Characters.Get(owner.AccountId, owner.Slot, out CharacterRecord current) ||
                current.CharacterId != owner.CharacterId ||
                !current.PrivateStoreEnabled)
            {
                CloseLocked(services, player, true);
            }
        }
    }

    public byte Complete(GameServices services, TownPresence.Connection? player, byte[] request) =>
        Complete(services, player, request is null ? ReadOnlySpan<byte>.Empty : request.AsSpan());

    public byte Complete(GameServices services, TownPresence.Connection? player, ReadOnlySpan<byte> request)
    {
        lock (_mutex)
        {
            if (!SocialSessionHelpers.IsAlive(player) || request.Length < 5)
                return 3;

            if (!_stores.TryGetValue(player!.ActorId, out Store? store) ||
                !ReferenceEquals(store.Player, player) ||
                store.Open)
            {
                return 3;
            }

            if (!services.Town.Snapshot(player, out TownPresenceState live) ||
                live.CharacterId != store.Owner.CharacterId ||
                live.Channel != store.Owner.Channel ||
                live.Town != store.Owner.Town ||
                live.Area != store.Owner.Area ||
                !services.Characters.Get(live.AccountId, live.Slot, out CharacterRecord current) ||
                current.CharacterId != live.CharacterId ||
                !current.PrivateStoreEnabled)
            {
                return 3;
            }

            uint titleSize = BinaryHelpers.RdU32(request[..4]);
            if (titleSize == 0 || titleSize > 40 || titleSize + 5 > (uint)request.Length)
                return 3;

            ReadOnlySpan<byte> titleSlice = request.Slice(4, (int)titleSize);
            if (titleSlice.IndexOf((byte)0) >= 0)
                return 3;

            int pos = 4 + (int)titleSize;
            byte count = request[pos++];
            if (count == 0 || count > 14 || pos + count * 13 > request.Length)
                return 3;

            List<CharacterItem> inventory = services.Characters.ListItems(live.CharacterId);
            var itemLocks = new List<ItemLockState>();
            if (!services.Characters.ListItemLocks(live.CharacterId, itemLocks))
                return 3;

            var expected = new List<CharacterItem>(count);
            var consumed = new List<CharacterItem>();
            var grants = new List<QuestItemGrant>(count);
            var slots = new List<ushort>(count);
            var prices = new List<uint>(count);
            var used = new HashSet<ushort>();
            var sources = new HashSet<(byte Space, ushort Slot)>();
            ulong total = 0;
            long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            for (int i = 0; i < count; i++, pos += 13)
            {
                ushort slot = BinaryHelpers.RdU16(request.Slice(pos, 2));
                uint price = BinaryHelpers.RdU32(request.Slice(pos + 2, 4));
                byte space = request[pos + 6];
                ushort sourceSlot = BinaryHelpers.RdU16(request.Slice(pos + 7, 2));
                uint rawAmount = BinaryHelpers.RdU32(request.Slice(pos + 9, 4));

                if (slot >= 14 ||
                    !used.Add(slot) ||
                    !sources.Add((space, sourceSlot)) ||
                    price == 0 ||
                    (space != 0 && space != 1 && space != 7))
                {
                    return 3;
                }

                bool locked = false;
                foreach (ItemLockState lockRow in itemLocks)
                {
                    if (lockRow.Space == space && lockRow.Slot == sourceSlot)
                    {
                        locked = true;
                        break;
                    }
                }
                if (locked)
                    return 3;

                CharacterItem? source = null;
                foreach (CharacterItem item in inventory)
                {
                    if (item.Space == space && item.SlotIndex == sourceSlot)
                    {
                        source = item;
                        break;
                    }
                }

                if (source is null ||
                    source.CreatureUid != 0 ||
                    (source.ExpiresAt != 0 && source.ExpiresAt <= nowSec))
                {
                    return 3;
                }

                ItemDefinition rule = services.ResolveItemDefinition(source.ItemKey);
                // DNF.exe 0x00983BF5 在 CMD 90 每条 +9..+12 对非堆叠物品写入的是品级/剩余秒数而非数量 1，此处非堆叠固定按 1 件处理
                uint amount = rule.Stackable ? rawAmount : 1u;
                if (amount == 0 || amount > source.ItemCount)
                    return 3;

                total += (ulong)price * amount;
                if (total > int.MaxValue)
                    return 3;

                IReadOnlyDictionary<uint, string> index = rule.Stackable ? services.StackableList : services.EquipmentList;
                if (!PvfScriptHelpers.FitsInventorySlot(rule, space, sourceSlot) ||
                    services.Pvf is null ||
                    !index.TryGetValue(source.ItemKey, out string? relPath))
                {
                    return 3;
                }

                string scriptText = services.Pvf.ReadText((rule.Stackable ? "stackable/" : "equipment/") + relPath);
                if (space == 7 && sourceSlot < 140 && CreatureRules.ReadCreatureEquipment(scriptText).Subtype != 1)
                    return 3;

                ItemCommerce commerce = PvfScriptHelpers.ReadItemCommerce(scriptText);
                if (!PvfScriptHelpers.CanTransferItem(commerce, source.Sealed))
                    return 3;

                if (!ItemRewardGrantRules.MakeItemRewardGrant(services, source.ItemKey, amount, out QuestItemGrant grant))
                    return 3;

                CharacterItem grantItem = source.Clone();
                grantItem.ItemCount = amount;
                grant.Item = grantItem;

                expected.Add(source.Clone());
                grants.Add(grant);
                slots.Add(slot);
                prices.Add(price);
            }

            if (request.Length - pos > 15 || !ItemScriptSectionHelpers.AllZero(request[pos..]))
                return 3;

            if (services.Characters.OpenPrivateStore(live.AccountId, live.CharacterId, expected, grants, slots, prices, consumed) != StoreItemResult.Ok)
                return 3;

            store.Open = true;
            store.TitleBytes = titleSlice.ToArray();
            for (int i = 0; i < grants.Count; i++)
            {
                store.Items.Add(new Store.Listing
                {
                    Slot = slots[i],
                    Price = prices[i],
                    Item = grants[i].Item.Clone(),
                });
            }

            if (services.Characters.Get(live.AccountId, live.Slot, out CharacterRecord refreshed) &&
                refreshed.CharacterId == live.CharacterId)
            {
                List<CharacterItem> inventoryNow = services.Characters.ListItems(live.CharacterId);
                ReadOnlySpan<byte> spaces = [0, 1];
                foreach (byte space in spaces)
                {
                    var update = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = 13,
                        Body = InventoryPackets.BuildCharacterInventorySync(space, refreshed, inventoryNow),
                    };
                    services.Town.Send(player, update, live.CharacterId);
                }

                SendPetInventoryDelta(services, player, live.CharacterId, expected, inventoryNow);
            }

            var body = new ByteBuffer(6 + store.TitleBytes.Length);
            body.U16(player.ActorId);
            body.WireString(store.TitleBytes);

            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = 81,
                Body = body.Raw(),
            };
            services.Town.SendToArea(player, notice);
            DnfLog.Info("stall", $"open character={live.CharacterId} actor={player.ActorId} rows={count} total={total}");
            return 0;
        }
    }

    public byte Browse(GameServices services, TownPresence.Connection? player, byte[] request, out byte[] response) =>
        Browse(services, player, request is null ? ReadOnlySpan<byte>.Empty : request.AsSpan(), out response);

    public byte Browse(GameServices services, TownPresence.Connection? player, ReadOnlySpan<byte> request, out byte[] response)
    {
        lock (_mutex)
        {
            response = [];
            if (!SocialSessionHelpers.IsAlive(player) ||
                (request.Length != 2 && request.Length != 4 && request.Length != 16) ||
                !ItemScriptSectionHelpers.AllZero(request[2..]))
            {
                return 3;
            }

            _browsers.Remove(player!.ActorId);
            ushort sellerId = BinaryHelpers.RdU16(request[..2]);
            if (sellerId == player.ActorId ||
                !_stores.TryGetValue(sellerId, out Store? store) ||
                !store.Open)
            {
                return 3;
            }

            TownPresence.Connection? seller = SocialSessionHelpers.IsAlive(store.Player) ? store.Player : null;
            if (seller is null ||
                !services.Town.Snapshot(player, out TownPresenceState visitor) ||
                !services.Town.Snapshot(seller, out TownPresenceState owner) ||
                owner.CharacterId != store.Owner.CharacterId ||
                owner.Channel != store.Owner.Channel ||
                owner.Town != store.Owner.Town ||
                owner.Area != store.Owner.Area ||
                owner.Channel != visitor.Channel ||
                owner.Town != visitor.Town ||
                owner.Area != visitor.Area ||
                owner.PrivateOwner != visitor.PrivateOwner)
            {
                return 3;
            }

            if (!services.Characters.Get(owner.AccountId, owner.Slot, out CharacterRecord current) ||
                current.CharacterId != owner.CharacterId ||
                !current.PrivateStoreEnabled)
            {
                return 3;
            }

            var body = new ByteBuffer();
            body.U8(1);
            body.U16(sellerId);
            body.U8(0);

            byte count = 0;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (Store.Listing row in store.Items)
            {
                CharacterItem item = row.Item;
                if (item.ItemCount == 0 || (item.ExpiresAt != 0 && item.ExpiresAt <= now))
                    continue;

                body.U16(row.Slot);
                body.U32(row.Price);
                body.U32(item.ItemKey);
                body.U32(item.Space == 1
                    ? InventoryPackets.AvatarRemainingSeconds(item, now)
                    : CharacterItem.ItemAdditionalInfo(item));
                body.U8(item.ItemAttr);
                body.U16((ushort)item.Durability);
                body.U32(item.EnchantCard);
                body.U8((byte)item.EnhanceType);
                body.U16((ushort)item.EnhanceValue);

                if (item.Space == 1)
                {
                    body.U32(30);
                    InventoryPackets.WriteAvatarSockets(body, item.AvatarSockets);
                }

                count++;
            }

            body.RawList[3] = count;
            response = body.Raw();

            _browsers[player.ActorId] = new Browser
            {
                Player = player,
                Character = visitor.CharacterId,
                Seller = sellerId,
            };
            DnfLog.Info("stall", $"browse character={visitor.CharacterId} seller={owner.CharacterId} actor={sellerId} rows={count}");
            return 0;
        }
    }

    public void LeaveBrowser(TownPresence.Connection? player)
    {
        lock (_mutex)
        {
            if (player is null)
                return;

            if (_browsers.TryGetValue(player.ActorId, out Browser? found) && ReferenceEquals(found.Player, player))
                _browsers.Remove(player.ActorId);
        }
    }

    public byte Buy(GameServices services, TownPresence.Connection? player, ushort slot, uint quantity)
    {
        lock (_mutex)
        {
            if (!SocialSessionHelpers.IsAlive(player) || quantity == 0 || quantity > int.MaxValue || slot >= 14)
                return 57;

            if (!_browsers.TryGetValue(player!.ActorId, out Browser? browser) ||
                !ReferenceEquals(browser.Player, player))
            {
                return 21;
            }

            if (!_stores.TryGetValue(browser.Seller, out Store? store) || !store.Open)
                return 58;

            TownPresence.Connection? seller = SocialSessionHelpers.IsAlive(store.Player) ? store.Player : null;
            if (seller is null ||
                ReferenceEquals(seller, player) ||
                !services.Town.Snapshot(player, out TownPresenceState visitor) ||
                !services.Town.Snapshot(seller, out TownPresenceState owner) ||
                visitor.CharacterId != browser.Character ||
                owner.CharacterId != store.Owner.CharacterId ||
                owner.Channel != store.Owner.Channel ||
                owner.Town != store.Owner.Town ||
                owner.Area != store.Owner.Area ||
                owner.Channel != visitor.Channel ||
                owner.Town != visitor.Town ||
                owner.Area != visitor.Area ||
                owner.PrivateOwner != visitor.PrivateOwner)
            {
                return 21;
            }

            Store.Listing? listing = null;
            foreach (Store.Listing row in store.Items)
            {
                if (row.Slot == slot)
                {
                    listing = row;
                    break;
                }
            }
            if (listing is null || listing.Item.ItemCount < quantity)
                return 57;

            if (!services.Characters.Get(visitor.AccountId, visitor.Slot, out CharacterRecord buyerRecord) ||
                buyerRecord.CharacterId != visitor.CharacterId ||
                !services.Characters.LoadAccountCurrency(visitor.AccountId, out uint cera))
            {
                return 21;
            }

            if (!ClientText.EncodeClientText(visitor.Name, 20, out byte[] buyerNameBytes) ||
                buyerNameBytes.Length == 0 ||
                buyerNameBytes.AsSpan().IndexOf((byte)0) >= 0)
            {
                return 21;
            }

            if (services.Pvf is null ||
                !GoldLimitRules.ReadGoldLimits(services.Pvf.ReadText("etc/goldlimitbylevel.etc"), out uint[] goldLimits))
            {
                return 21;
            }

            byte percent = services.Channels.ChannelType(owner.Channel) == 3 ? (byte)3 : (byte)4;
            // s258：活动 29 —— 各类交易手续费：玩家摆摊按卖家有效黑名单层数在原费率上 +配置%×层数（总费率封顶 100%）
            uint stubbornStoreStacks = services.Characters.GetBlacklistPoints(owner.CharacterId);
            int stubbornStoreExtra = EventStubbornRules.TradeFeeExtraPercent(stubbornStoreStacks);
            if (stubbornStoreExtra > 0)
            {
                int finalPercent = Math.Clamp(percent + stubbornStoreExtra, 0, 100);
                DnfLog.Info("event", $"event 29 private store fee seller={owner.CharacterId} stacks={stubbornStoreStacks} base={percent}% extra={stubbornStoreExtra}% final={finalPercent}%");
                percent = (byte)finalPercent;
            }
            var received = new List<CharacterItem>();
            byte error = services.Characters.BuyPrivateStore(
                visitor.AccountId,
                visitor.CharacterId,
                owner.AccountId,
                owner.CharacterId,
                slot,
                quantity,
                percent,
                goldLimits,
                received,
                out uint buyerGold,
                out uint sellerGold,
                out uint gross,
                out uint fee,
                out uint remaining);

            if (error != 0)
            {
                if (error == 22)
                {
                    var notice = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = 82,
                        Body = [0, error],
                    };
                    services.Town.Send(seller, notice, owner.CharacterId);
                }
                return error;
            }

            listing.Item.ItemCount = remaining;

            var update = new ByteBuffer(6);
            update.U16(slot);
            update.U32(quantity);
            var changed = new WireFrame
            {
                Type = 0,
                ProtocolId = 83,
                Body = update.Raw(),
            };
            foreach (var entry in _browsers)
            {
                if (entry.Value.Seller == seller.ActorId && SocialSessionHelpers.IsAlive(entry.Value.Player))
                    services.Town.Send(entry.Value.Player, changed.Clone(), entry.Value.Character);
            }

            var sale = new ByteBuffer(27 + buyerNameBytes.Length);
            sale.U8(1);
            sale.U32(sellerGold);
            sale.U32(listing.Item.ItemKey);
            sale.U16(slot);
            sale.U32(quantity);
            sale.WireString(buyerNameBytes);
            sale.U32(gross);
            sale.U32(fee);

            var sold = new WireFrame
            {
                Type = 0,
                ProtocolId = 82,
                Body = sale.Raw(),
            };
            services.Town.Send(seller, sold, owner.CharacterId);

            long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (CharacterItem item in received)
            {
                var body = new ByteBuffer(72);
                body.U8(1);
                body.U32(buyerGold);
                body.U32(buyerRecord.WinPoints);
                body.U32(cera);
                body.U16((ushort)item.SlotIndex);
                body.U32(item.ItemKey);
                body.U32(item.Space == 1
                    ? InventoryPackets.AvatarRemainingSeconds(item, nowSec)
                    : CharacterItem.ItemAdditionalInfo(item));
                body.U8(item.ItemAttr);
                body.U16((ushort)item.Durability);
                body.U32(item.EnchantCard);
                body.U8((byte)item.EnhanceType);
                body.U16((ushort)item.EnhanceValue);

                if (item.Space == 1)
                {
                    body.U32(30);
                    InventoryPackets.WriteAvatarSockets(body, item.AvatarSockets);
                }

                var reply = new WireFrame
                {
                    Type = 1,
                    ProtocolId = 85,
                    Body = body.Raw(),
                };
                services.Town.Send(player, reply, visitor.CharacterId);
            }

            buyerRecord.Gold = buyerGold;
            List<CharacterItem> inventory = services.Characters.ListItems(visitor.CharacterId);
            ReadOnlySpan<byte> spaces = [0, 1];
            foreach (byte space in spaces)
            {
                var sync = new WireFrame
                {
                    Type = 0,
                    ProtocolId = 13,
                    Body = InventoryPackets.BuildCharacterInventorySync(space, buyerRecord, inventory),
                };
                services.Town.Send(player, sync, visitor.CharacterId);
            }

            SendPetInventoryDelta(services, player, visitor.CharacterId, received, inventory);

            DnfLog.Info("stall", $"purchase buyer={visitor.CharacterId} seller={owner.CharacterId} slot={slot} item={listing.Item.ItemKey} qty={quantity} gross={gross} fee={fee} percent={percent} buyer_gold={buyerGold} seller_gold={sellerGold} remaining={remaining}");
            return 0;
        }
    }

    /// <summary>
    /// 针对摆摊上架、收摊退回或购买成交中涉及的宠物栏（Space == 7）槽位，向对应玩家补发增量 NOTI 14 (UPDATE_ITEM_LIST, space=7)。
    /// </summary>
    private static void SendPetInventoryDelta(
        GameServices services,
        TownPresence.Connection? player,
        long characterId,
        IReadOnlyList<CharacterItem> affected,
        IReadOnlyList<CharacterItem> currentInventory)
    {
        if (player is null || affected.Count == 0)
            return;

        var changes = new SortedDictionary<uint, CharacterItem>();
        for (int i = 0; i < affected.Count; i++)
        {
            CharacterItem item = affected[i];
            if (item.Space != 7)
                continue;

            changes[item.SlotIndex] = new CharacterItem
            {
                Space = 7,
                SlotIndex = item.SlotIndex,
                ItemKey = uint.MaxValue,
                ItemCount = 0,
            };
        }

        if (changes.Count == 0)
            return;

        for (int i = 0; i < currentInventory.Count; i++)
        {
            CharacterItem row = currentInventory[i];
            if (row.Space == 7 && changes.ContainsKey(row.SlotIndex))
                changes[row.SlotIndex] = row;
        }

        var rows = new List<CharacterItem>(changes.Count);
        foreach (var kv in changes)
            rows.Add(kv.Value);

        var sync = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
            Body = InventoryPackets.BuildInventorySync(7, rows),
        };
        services.Town.Send(player, sync, characterId);
    }
}
