namespace Citris60.Server;

/// <summary>
/// 玩家面对面交易邀请、报价移动、锁定确认与原子交割状态机（对应 C++ session/player_trade.h、session/player_trade.cpp、session/player_trade_offer.cpp）。
/// </summary>
public sealed partial class PlayerTrades
{
    private sealed class Offer
    {
        public CharacterItem Original { get; set; } = new();
        public QuestItemGrant Grant { get; set; } = new();
        public ushort Slot { get; set; }

        public Offer Clone() => new()
        {
            Original = Original.Clone(),
            Grant = Grant.Clone(),
            Slot = Slot,
        };
    }

    private sealed class Member
    {
        public TownPresence.Connection? Player { get; set; }
        public TownPresenceState Identity { get; set; } = new();
        public List<Offer> Items { get; set; } = [];
        public uint Gold { get; set; }
        public byte State { get; set; }
    }

    private sealed class Trade
    {
        public Member[] Members { get; } = [new Member(), new Member()];
    }

    private sealed class Invitation
    {
        public TownPresence.Connection? Source { get; init; }
        public TownPresence.Connection? Target { get; init; }
        public long ExpiresTick { get; init; }
        public long SourceCharacter { get; init; }
        public long TargetCharacter { get; init; }
    }

    private readonly object _mutex = new();
    private readonly SortedDictionary<ushort, Trade> _trades = new();
    private readonly SortedDictionary<ushort, Invitation> _invitations = new();

    public bool Contains(TownPresence.Connection? player)
    {
        if (player is null)
            return false;

        lock (_mutex)
        {
            return Find(player) is not null;
        }
    }

    private Trade? Find(TownPresence.Connection? player)
    {
        if (player is null)
            return null;

        if (!_trades.TryGetValue(player.ActorId, out Trade? found))
            return null;

        foreach (Member member in found.Members)
        {
            if (ReferenceEquals(member.Player, player))
                return found;
        }
        return null;
    }

    private static bool Valid(GameServices services, Trade trade)
    {
        Member a = trade.Members[0];
        Member b = trade.Members[1];
        if (!SocialSessionHelpers.IsAlive(a.Player) || !SocialSessionHelpers.IsAlive(b.Player))
            return false;

        return services.Town.Snapshot(a.Player, out TownPresenceState state) &&
               state.CharacterId == a.Identity.CharacterId &&
               services.Town.LookupChannel(a.Player, b.Player!.ActorId, out TownPresenceState other, out TownPresence.Connection? peer) &&
               ReferenceEquals(peer, b.Player) &&
               other.CharacterId == b.Identity.CharacterId;
    }

    public byte Invite(GameServices services, TownPresence.Connection? source, ushort target, uint argument)
    {
        lock (_mutex)
        {
            long now = Environment.TickCount64;
            var expiredKeys = new List<ushort>();
            foreach (var kv in _invitations)
            {
                Invitation inv = kv.Value;
                if (inv.ExpiresTick <= now ||
                    !SocialSessionHelpers.IsAlive(inv.Source) ||
                    !SocialSessionHelpers.IsAlive(inv.Target))
                {
                    expiredKeys.Add(kv.Key);
                }
            }
            foreach (ushort key in expiredKeys)
                _invitations.Remove(key);

            if (source is null ||
                !services.Town.Snapshot(source, out TownPresenceState state) ||
                !services.Town.LookupChannel(source, target, out TownPresenceState other, out TownPresence.Connection? targetConn) ||
                targetConn is null ||
                ReferenceEquals(targetConn, source))
            {
                return 3;
            }

            if (Find(source) is not null || Find(targetConn) is not null || _invitations.ContainsKey(target))
                return 18;

            if (!services.Characters.CharacterCreatedAt(state.AccountId, state.CharacterId, out uint created))
                return 19;

            var body = new ByteBuffer(11);
            body.U16(source.ActorId);
            body.U8(1);
            body.U32(argument);
            body.U32(created);

            var packet = new WireFrame
            {
                Type = 0,
                ProtocolId = 7,
                Body = body.Raw(),
            };
            if (!services.Town.Send(targetConn, packet))
                return 3;

            _invitations[target] = new Invitation
            {
                Source = source,
                Target = targetConn,
                ExpiresTick = now + 30_000L,
                SourceCharacter = state.CharacterId,
                TargetCharacter = other.CharacterId,
            };
            return 0;
        }
    }

    public byte Accept(GameServices services, TownPresence.Connection? target, ushort source, uint argument)
    {
        lock (_mutex)
        {
            if (!SocialSessionHelpers.IsAlive(target))
                return 19;

            if (!_invitations.TryGetValue(target!.ActorId, out Invitation? invitation))
                return 19;

            TownPresence.Connection? sourceConn = SocialSessionHelpers.IsAlive(invitation.Source) ? invitation.Source : null;
            TownPresence.Connection? expectedTarget = SocialSessionHelpers.IsAlive(invitation.Target) ? invitation.Target : null;
            if (sourceConn is null || sourceConn.ActorId != source || !ReferenceEquals(expectedTarget, target))
                return 19;

            _invitations.Remove(target.ActorId);
            if (invitation.ExpiresTick <= Environment.TickCount64)
                return 19;

            if (Find(sourceConn) is not null || Find(target) is not null)
                return 18;

            var trade = new Trade();
            trade.Members[0].Player = sourceConn;
            trade.Members[1].Player = target;

            for (int i = 0; i < trade.Members.Length; i++)
            {
                if (!services.Town.Snapshot(trade.Members[i].Player, out TownPresenceState memberIdentity))
                    return 3;
                trade.Members[i].Identity = memberIdentity;
            }

            if (trade.Members[0].Identity.CharacterId != invitation.SourceCharacter ||
                trade.Members[1].Identity.CharacterId != invitation.TargetCharacter)
            {
                return 19;
            }

            if (!Valid(services, trade))
                return 3;

            TownPresenceState identity = trade.Members[1].Identity;
            if (!services.Characters.CharacterCreatedAt(identity.AccountId, identity.CharacterId, out uint created))
                return 19;

            var body = new ByteBuffer(12);
            body.U16(target.ActorId);
            body.U8(1);
            body.U32(argument);
            body.U8(0);
            body.U32(created);

            var packet = new WireFrame
            {
                Type = 0,
                ProtocolId = 8,
                Body = body.Raw(),
            };
            if (!services.Town.Send(sourceConn, packet))
                return 3;

            _trades[sourceConn.ActorId] = trade;
            _trades[target.ActorId] = trade;
            return 0;
        }
    }

    public byte Reject(GameServices services, TownPresence.Connection? target, ushort source)
    {
        lock (_mutex)
        {
            if (!SocialSessionHelpers.IsAlive(target))
                return 19;

            if (!_invitations.TryGetValue(target!.ActorId, out Invitation? invitation))
                return 19;

            TownPresence.Connection? sourceConn = SocialSessionHelpers.IsAlive(invitation.Source) ? invitation.Source : null;
            TownPresence.Connection? expectedTarget = SocialSessionHelpers.IsAlive(invitation.Target) ? invitation.Target : null;
            if (sourceConn is null || sourceConn.ActorId != source || !ReferenceEquals(expectedTarget, target))
                return 19;

            _invitations.Remove(target.ActorId);

            if (invitation.ExpiresTick <= Environment.TickCount64 ||
                !services.Town.Snapshot(sourceConn, out TownPresenceState sourceState) ||
                !services.Town.Snapshot(target, out TownPresenceState targetState) ||
                sourceState.CharacterId != invitation.SourceCharacter ||
                targetState.CharacterId != invitation.TargetCharacter)
            {
                return 19;
            }

            var reply = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.RES_PEER,
                Body = [0, 0x83, 1],
            };
            return services.Town.Send(sourceConn, reply) ? (byte)0 : (byte)3;
        }
    }

    private static void PublishState(GameServices services, Trade trade)
    {
        foreach (Member member in trade.Members)
        {
            if (member.Player is null)
                continue;

            var body = new ByteBuffer(3);
            body.U16(member.Player.ActorId);
            body.U8(member.State);

            var packet = new WireFrame
            {
                Type = 0,
                ProtocolId = 17,
                Body = body.Raw(),
            };
            foreach (Member recipient in trade.Members)
                services.Town.Send(recipient.Player, packet.Clone());
        }
    }

    private void Close(GameServices services, Trade trade, bool completed, PlayerExchange? exchange = null)
    {
        foreach (Member member in trade.Members)
        {
            if (member.Player is not null)
                _trades.Remove(member.Player.ActorId);
        }

        ReadOnlySpan<byte> spaces = [0, 1];
        for (int idx = 0; idx < trade.Members.Length; idx++)
        {
            Member member = trade.Members[idx];
            // 成功完成时由 SetState 先行下发带提交后槽位映射的通知 18。
            if (!completed)
            {
                var close = new WireFrame
                {
                    Type = 0,
                    ProtocolId = 16,
                    Body = [0, 0],
                };
                services.Town.Send(member.Player, close);
            }

            if (!services.Characters.Get(member.Identity.AccountId, member.Identity.Slot, out CharacterRecord character) ||
                character.CharacterId != member.Identity.CharacterId)
            {
                continue;
            }

            List<CharacterItem> items = services.Characters.ListItems(character.CharacterId);
            foreach (byte space in spaces)
            {
                List<CharacterItem> rows = space == 0 ? InventoryPackets.CharacterCurrencyItems(character) : [];
                foreach (CharacterItem item in items)
                {
                    if (item.Space == space)
                        rows.Add(item);
                }

                var sync = new WireFrame
                {
                    Type = 0,
                    ProtocolId = 13,
                    Body = InventoryPackets.BuildInventorySync(space, rows),
                };
                services.Town.Send(member.Player, sync);
            }

            // 对双方涉及的宠物栏（Space == 7）变动槽位补发增量 NOTI 14 (UPDATE_ITEM_LIST, space=7)
            var petChanges = new SortedDictionary<uint, CharacterItem>();
            var petReplacements = new SortedDictionary<uint, CharacterItem>();
            foreach (Offer offer in member.Items)
            {
                if (offer.Original.Space == 7)
                {
                    petChanges[offer.Original.SlotIndex] = new CharacterItem
                    {
                        Space = 7,
                        SlotIndex = offer.Original.SlotIndex,
                        ItemKey = uint.MaxValue,
                        ItemCount = 0,
                    };
                }
            }

            if (completed && exchange is not null)
            {
                foreach (CharacterItem rec in exchange.Sides[idx].Received)
                {
                    if (rec.Space == 7)
                    {
                        petChanges[rec.SlotIndex] = new CharacterItem
                        {
                            Space = 7,
                            SlotIndex = rec.SlotIndex,
                            ItemKey = uint.MaxValue,
                            ItemCount = 0,
                        };
                    }
                }
            }

            if (petChanges.Count > 0)
            {
                foreach (CharacterItem row in items)
                {
                    if (row.Space == 7 && petChanges.ContainsKey(row.SlotIndex))
                        petChanges[row.SlotIndex] = row;
                }

                foreach (Offer offer in member.Items)
                {
                    if (offer.Original.Space == 7 &&
                        petChanges.TryGetValue(offer.Original.SlotIndex, out CharacterItem? after) &&
                        after.ItemKey != uint.MaxValue &&
                        after.ItemKey != offer.Original.ItemKey)
                    {
                        petReplacements[offer.Original.SlotIndex] = new CharacterItem
                        {
                            Space = 7,
                            SlotIndex = offer.Original.SlotIndex,
                            ItemKey = uint.MaxValue,
                            ItemCount = 0,
                        };
                    }
                }

                if (petReplacements.Count > 0)
                {
                    var clearRows = new List<CharacterItem>(petReplacements.Count);
                    foreach (var kv in petReplacements)
                        clearRows.Add(kv.Value);

                    var clearSync = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                        Body = InventoryPackets.BuildInventorySync(7, clearRows),
                    };
                    services.Town.Send(member.Player, clearSync, character.CharacterId);
                }

                var petRows = new List<CharacterItem>(petChanges.Count);
                foreach (var kv in petChanges)
                    petRows.Add(kv.Value);

                var petSync = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = InventoryPackets.BuildInventorySync(7, petRows),
                };
                services.Town.Send(member.Player, petSync, character.CharacterId);
            }
        }
    }

    public void Cancel(GameServices services, TownPresence.Connection? player)
    {
        lock (_mutex)
        {
            if (Find(player) is { } trade)
                Close(services, trade, false);

            var removeKeys = new List<ushort>();
            foreach (var kv in _invitations)
            {
                Invitation inv = kv.Value;
                if (ReferenceEquals(inv.Source, player) || ReferenceEquals(inv.Target, player))
                    removeKeys.Add(kv.Key);
            }
            foreach (ushort key in removeKeys)
                _invitations.Remove(key);
        }
    }

    public bool BeforeCommand(GameServices services, TownPresence.Connection? player, WireFrame frame)
    {
        switch ((ClientCommand)frame.ProtocolId)
        {
            case ClientCommand.CHAT:
                if (frame.Body.Length == 0 || frame.Body[0] < 13 || frame.Body[0] > 15)
                    return false;
                break;

            case ClientCommand.MOVE_ITEMSPACE:
                if (frame.Body.Length > 11 && (frame.Body[0] == 4 || frame.Body[11] == 4))
                    return false;
                break;

            case ClientCommand.EXIT:
            case ClientCommand.RETURN_SELECT_CHARACTER:
            case ClientCommand.SELECT_DUNGEON:
            case (ClientCommand)282:
            case ClientCommand.START_GAME:
            case ClientCommand.SET_USER_AREA:
            case ClientCommand.RECOVER_STAMINA:
            case ClientCommand.DELETE_ITEM:
            case ClientCommand.SORT_ITEM:
            case ClientCommand.CALL_GUILD_CREATE_RIGHT:
            case ClientCommand.BUY_ITEM:
            case ClientCommand.BUY_PRIVATE_STORE_ITEM:
            case ClientCommand.ENTER_PRIVATE_STORE:
            case ClientCommand.SELL_ITEM:
            case ClientCommand.DISJOINT_ITEM:
            case ClientCommand.COMPOUND:
            case ClientCommand.LOTTERY:
            case ClientCommand.USE_BOOSTER_ITEM:
            case ClientCommand.USE_STACKABLE:
            case ClientCommand.REQUEST_ITEM_LOCK:
            case ClientCommand.REQUEST_ITEM_UNLOCK:
            case ClientCommand.REQUEST_ITEM_UNLOCK_CANCEL:
            case ClientCommand.MOD_ITEM_ATTR:
            case ClientCommand.USE_EQUIP:
            case ClientCommand.REPAIR_EQUIP:
            case ClientCommand.DROP_ITEM:
            case ClientCommand.DEBUG_COMMAND:
            case ClientCommand.BUY_CERASHOP_ITEM:
            case ClientCommand.MAILBOX_SEND:
            case ClientCommand.MAILBOX_SEND_MULTI:
            case ClientCommand.MAILBOX_EXTRACT_ITEM:
            case ClientCommand.ADD_AVATAR_SOCKET:
            case ClientCommand.USE_AVATAR_EMBLEM:
            case ClientCommand.DISJOINT_AVATAR:
            case ClientCommand.COMPOUND_AVATAR:
            case ClientCommand.COMPOUND_EMBLEM:
            case ClientCommand.HATCH_CREATURE:
            case ClientCommand.RENAME_CREATURE:
            case ClientCommand.SECRET_SHOP_BUY:
            case ClientCommand.ENCHANT_BY_BEAD:
            case ClientCommand.TRY_ENCHANT:
            case ClientCommand.REQUEST_DISJOINT_ITEM:
            case ClientCommand.COMPOUND_ITEM_BY_EXPERT_JOB:
            case ClientCommand.REPAIR_DISJOINT_MACHINE:
            case ClientCommand.UPGRADE_DISJOINT_MACHINE:
            case ClientCommand.LEARN_EXPERT_RECIPE:
            case ClientCommand.UPGRADE_ITEM:
            case ClientCommand.INVEST_ITEM_AMPLIFY_OPTION:
            case ClientCommand.AUCTION_REGIST_ITEM:
            case ClientCommand.AUCTION_BIDDING:
            case ClientCommand.MULTI_BOX_LOTTERY:
            case ClientCommand.USE_VENDING_MACHINE:
            case ClientCommand.GIVE_GIFT_TO_NPC:
            case ClientCommand.FINISH_QUEST:
                break;

            default:
                return false;
        }

        Cancel(services, player);
        return true;
    }

    public void Tick(GameServices services, TownPresence.Connection? player)
    {
        lock (_mutex)
        {
            if (Find(player) is { } trade && !Valid(services, trade))
                Close(services, trade, false);
        }
    }

    public byte Move(GameServices services, TownPresence.Connection? player, byte[] body, out byte[] reply) =>
        Move(services, player, body is null ? ReadOnlySpan<byte>.Empty : body.AsSpan(), out reply);

    public byte Move(GameServices services, TownPresence.Connection? player, ReadOnlySpan<byte> raw, out byte[] response)
    {
        lock (_mutex)
        {
            response = [];
            Trade? trade = Find(player);
            if (trade is null || !Valid(services, trade) || player is null)
                return 23;

            if (raw.Length < 22 ||
                (raw.Length != 22 && raw.Length != 32) ||
                !ItemScriptSectionHelpers.AllZero(raw[22..]))
            {
                return 23;
            }

            int ownerIdx = ReferenceEquals(trade.Members[0].Player, player) ? 0 : 1;
            Member owner = trade.Members[ownerIdx];
            Member peer = trade.Members[1 - ownerIdx];

            if (owner.State == 3 || peer.State == 3 || (owner.State != 0 && peer.State != 0))
                return 17;

            byte fromSpace = raw[0];
            byte toSpace = raw[11];
            ushort fromSlot = BinaryHelpers.RdU16(raw.Slice(1, 2));
            uint itemId = BinaryHelpers.RdU32(raw.Slice(3, 4));
            uint amount = BinaryHelpers.RdU32(raw.Slice(7, 4));

            bool adding = toSpace == 4 && (fromSpace == 0 || fromSpace == 1 || fromSpace == 7);
            bool removing = fromSpace == 4 && (toSpace == 0 || toSpace == 1 || toSpace == 7);
            if ((!adding && !removing) || amount == 0 || amount > int.MaxValue)
                return 23;

            if (!services.Characters.Get(owner.Identity.AccountId, owner.Identity.Slot, out CharacterRecord current) ||
                current.CharacterId != owner.Identity.CharacterId)
            {
                return 23;
            }

            List<Offer> pending = owner.Items.Select(static x => x.Clone()).ToList();
            uint offeredGold = owner.Gold;
            ushort destination = 0;
            ushort tradeSlot = 0;
            var visible = new CharacterItem();
            bool erased = false;
            long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            if (fromSlot == 0 && itemId == 0 && (adding ? fromSpace == 0 : toSpace == 0))
            {
                if (adding)
                {
                    if ((ulong)offeredGold + amount > current.Gold || (ulong)offeredGold + amount > int.MaxValue)
                        return 17;
                    offeredGold += amount;
                }
                else
                {
                    if (amount > offeredGold)
                        return 17;
                    offeredGold -= amount;
                }
                visible.ItemCount = offeredGold;
            }
            else if (adding)
            {
                List<CharacterItem> inventory = services.Characters.ListItems(current.CharacterId);
                CharacterItem? source = null;
                foreach (CharacterItem row in inventory)
                {
                    if (row.Space == fromSpace && row.SlotIndex == fromSlot && row.ItemKey == itemId)
                    {
                        source = row;
                        break;
                    }
                }

                if (source is null ||
                    amount > source.ItemCount ||
                    source.CreatureUid != 0 ||
                    (source.ExpiresAt != 0 && source.ExpiresAt <= nowSec))
                {
                    return 23;
                }

                ItemDefinition rule = services.ResolveItemDefinition(itemId);
                IReadOnlyDictionary<uint, string> index = rule.Stackable ? services.StackableList : services.EquipmentList;
                if (!PvfScriptHelpers.FitsInventorySlot(rule, fromSpace, fromSlot) ||
                    services.Pvf is null ||
                    !index.TryGetValue(itemId, out string? relPath) ||
                    (!rule.Stackable && amount != 1))
                {
                    return 23;
                }

                string scriptText = services.Pvf.ReadText((rule.Stackable ? "stackable/" : "equipment/") + relPath);
                if (fromSpace == 7 && fromSlot < 140 && CreatureRules.ReadCreatureEquipment(scriptText).Subtype != 1)
                    return 23;

                ItemCommerce commerce = PvfScriptHelpers.ReadItemCommerce(scriptText);
                if (!PvfScriptHelpers.CanTransferItem(commerce, source.Sealed))
                    return 23;

                var locks = new List<ItemLockState>();
                if (!services.Characters.ListItemLocks(current.CharacterId, locks))
                    return 19;

                foreach (ItemLockState lockRow in locks)
                {
                    if (lockRow.Space == fromSpace && lockRow.Slot == fromSlot)
                        return 23;
                }

                Offer? offered = null;
                foreach (Offer row in pending)
                {
                    if (row.Original.Space == fromSpace && row.Original.SlotIndex == fromSlot)
                    {
                        offered = row;
                        break;
                    }
                }

                if (offered is not null)
                {
                    if (!rule.Stackable ||
                        offered.Original.ItemKey != itemId ||
                        offered.Original.ItemCount != source.ItemCount ||
                        (ulong)offered.Grant.Item.ItemCount + amount > source.ItemCount)
                    {
                        return 23;
                    }
                    offered.Grant.Item.ItemCount += amount;
                }
                else
                {
                    ushort slot = 3;
                    while (slot < 27)
                    {
                        bool taken = false;
                        foreach (Offer row in pending)
                        {
                            if (row.Slot == slot)
                            {
                                taken = true;
                                break;
                            }
                        }
                        if (!taken)
                            break;
                        slot++;
                    }
                    if (slot == 27)
                        return 4;

                    if (!ItemRewardGrantRules.MakeItemRewardGrant(services, itemId, amount, out QuestItemGrant grant))
                        return 23;

                    CharacterItem grantItem = source.Clone();
                    grantItem.ItemCount = amount;
                    grant.Item = grantItem;

                    offered = new Offer
                    {
                        Original = source.Clone(),
                        Grant = grant,
                        Slot = slot,
                    };
                    pending.Add(offered);
                }

                destination = tradeSlot = offered.Slot;
                visible = offered.Grant.Item.Clone();
            }
            else
            {
                int offeredIndex = -1;
                for (int i = 0; i < pending.Count; i++)
                {
                    if (pending[i].Slot == fromSlot)
                    {
                        offeredIndex = i;
                        break;
                    }
                }

                if (offeredIndex < 0)
                    return 23;

                Offer offered = pending[offeredIndex];
                if (offered.Original.Space != toSpace ||
                    offered.Original.ItemKey != itemId ||
                    amount > offered.Grant.Item.ItemCount)
                {
                    return 23;
                }

                destination = (ushort)offered.Original.SlotIndex;
                tradeSlot = offered.Slot;
                offered.Grant.Item.ItemCount -= amount;
                visible = offered.Grant.Item.Clone();
                if (visible.ItemCount == 0)
                {
                    erased = true;
                    pending.RemoveAt(offeredIndex);
                }
            }

            uint auctionAverage = 0;
            if (!erased &&
                visible.ItemKey != 0 &&
                !services.Characters.AuctionAverage(visible.ItemKey, (byte)(visible.ItemAttr & 31), out auctionAverage))
            {
                DnfLog.Warn("trade", $"auction average unavailable item={visible.ItemKey} enhancement={(uint)(visible.ItemAttr & 31)}");
            }

            var notice = new ByteBuffer(64);
            notice.U16(tradeSlot);
            notice.U32(erased ? uint.MaxValue : visible.ItemKey);
            notice.U32(visible.Space == 1
                ? InventoryPackets.AvatarRemainingSeconds(visible, nowSec)
                : CharacterItem.ItemAdditionalInfo(visible));
            notice.U8(visible.ItemAttr);
            notice.U16((ushort)visible.Durability);
            notice.U32(visible.EnchantCard);
            notice.U8((byte)visible.EnhanceType);
            notice.U16((ushort)visible.EnhanceValue);

            if (!erased && visible.Space == 1)
            {
                notice.U32(30);
                InventoryPackets.WriteAvatarSockets(notice, visible.AvatarSockets);
            }
            notice.U32(auctionAverage);

            var update = new WireFrame
            {
                Type = 0,
                ProtocolId = 15,
                Body = notice.Raw(),
            };
            if (!services.Town.Send(peer.Player, update))
            {
                Close(services, trade, false);
                return 19;
            }

            owner.Items = pending;
            owner.Gold = offeredGold;
            owner.State = 0;
            peer.State = 0;

            var replyBuf = new ByteBuffer(16);
            replyBuf.U8(1);
            replyBuf.U8(fromSpace);
            replyBuf.U16(fromSlot);
            replyBuf.U32(amount);
            replyBuf.U8(toSpace);
            replyBuf.U16(destination);
            if (adding)
                replyBuf.U32(auctionAverage);

            response = replyBuf.Raw();
            DnfLog.Info("trade", $"offer actor={player.ActorId} from={fromSpace}:{fromSlot} item={itemId} amount={amount} to={toSpace}:{destination} items={owner.Items.Count} gold={owner.Gold} auction_average={auctionAverage}");
            return 0;
        }
    }

    public byte SetState(GameServices services, TownPresence.Connection? player, byte state)
    {
        lock (_mutex)
        {
            Trade? trade = Find(player);
            if (trade is null)
                return 1;

            if (!Valid(services, trade))
            {
                Close(services, trade, false);
                return 19;
            }

            int ownerIdx = ReferenceEquals(trade.Members[0].Player, player) ? 0 : 1;
            Member owner = trade.Members[ownerIdx];
            Member peer = trade.Members[1 - ownerIdx];

            if (state == 2)
            {
                Close(services, trade, false);
                return 0;
            }

            if (state == 4)
            {
                if (owner.State == 0 || peer.State == 0)
                    return 7;
                owner.State = 0;
                peer.State = 0;
                PublishState(services, trade);
                return 0;
            }

            if (state <= 1)
            {
                if ((owner.State != 0 && peer.State != 0) || owner.State == 3 || peer.State == 3)
                    return 7;
                owner.State = state;
                PublishState(services, trade);
                return 0;
            }

            if (state != 3 || owner.State != 1 || (peer.State != 1 && peer.State != 3))
                return 7;

            owner.State = 3;
            if (peer.State != 3)
                return 0;

            var exchange = new PlayerExchange();
            for (int i = 0; i < trade.Members.Length; i++)
            {
                Member member = trade.Members[i];
                PlayerExchangeSide side = exchange.Sides[i];
                side.Account = member.Identity.AccountId;
                side.Character = member.Identity.CharacterId;
                side.Gold = member.Gold;
                // s258：活动 29 —— 玩家间交易：本侧作为收款方，按自身有效黑名单层数扣金币手续费（0 层或活动未生效 = 0）
                if (EventStubbornRules.Current is not null)
                {
                    uint stacks = services.Characters.GetBlacklistPoints(member.Identity.CharacterId);
                    side.GoldFeePercent = EventStubbornRules.TradeFeeExtraPercent(stacks);
                }

                foreach (Offer offer in member.Items)
                {
                    side.Expected.Add(offer.Original.Clone());
                    side.Amounts.Add(offer.Grant.Item.ItemCount);
                    side.Grants.Add(offer.Grant.Clone());
                }
            }

            StoreItemResult result = services.Characters.ExchangePlayersWithPetSupport(exchange);
            DnfLog.Info("trade", $"exchange characters={exchange.Sides[0].Character},{exchange.Sides[1].Character} offers={exchange.Sides[0].Expected.Count},{exchange.Sides[1].Expected.Count} gold={exchange.Sides[0].Gold},{exchange.Sides[1].Gold} result={(uint)result}");

            if (result == StoreItemResult.Ok)
            {
                for (int i = 0; i < trade.Members.Length; i++)
                {
                    Member sender = trade.Members[1 - i];
                    List<CharacterItem> received = exchange.Sides[i].Received;
                    var mappings = new ByteBuffer();
                    ushort count = 0;

                    if (sender.Gold != 0)
                    {
                        mappings.U16(0);
                        mappings.U16(0);
                        count++;
                    }

                    int row = 0;
                    bool valid = true;
                    // TradeItemsLocked 保持发放顺序并记录每次分堆插入的增量。
                    // 每个交易槽位在通知 18 中仅映射一次，分堆后的最终数量与其余目标槽位由随后的背包全量同步包负责下发。
                    foreach (Offer offer in sender.Items)
                    {
                        if (row >= received.Count)
                        {
                            valid = false;
                            break;
                        }

                        uint destination = received[row].SlotIndex;
                        uint remaining = offer.Grant.Item.ItemCount;
                        while (remaining != 0 && row < received.Count)
                        {
                            CharacterItem item = received[row];
                            if (item.Space != offer.Grant.Item.Space ||
                                item.ItemKey != offer.Grant.Item.ItemKey ||
                                item.ItemCount == 0 ||
                                item.ItemCount > remaining ||
                                item.SlotIndex > ushort.MaxValue)
                            {
                                break;
                            }
                            remaining -= item.ItemCount;
                            row++;
                        }

                        if (remaining != 0)
                        {
                            valid = false;
                            break;
                        }

                        mappings.U16(offer.Slot);
                        mappings.U16((ushort)destination);
                        count++;
                    }

                    valid = valid && row == received.Count;
                    var body = new ByteBuffer(2 + mappings.Size);
                    body.U16(valid ? count : (ushort)0);
                    if (valid)
                    {
                        if (mappings.Size > 0)
                            body.Append(mappings.Raw());
                    }
                    else
                    {
                        DnfLog.Err("trade", $"committed result mapping mismatch character={exchange.Sides[i].Character} offers={sender.Items.Count} received={received.Count}");
                    }

                    var complete = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = 18,
                        Body = body.Raw(),
                    };
                    services.Town.Send(trade.Members[i].Player, complete, exchange.Sides[i].Character);
                    DnfLog.Info("trade", $"completed result character={exchange.Sides[i].Character} entries={(valid ? count : (ushort)0)} received={received.Count}");
                }
            }

            // 最后确认的一方由其会话处理器返回命令响应；另一方此前已确认，背包满时也需收到原生失败响应而不仅是关闭通知。
            if (result == StoreItemResult.Full)
            {
                var failure = new WireFrame
                {
                    Type = 1,
                    ProtocolId = (ushort)ClientCommand.SET_TRADE_STATE,
                    Body = [0, 4],
                };
                services.Town.Send(peer.Player, failure, peer.Identity.CharacterId);
            }

            Close(services, trade, result == StoreItemResult.Ok, exchange);
            return result == StoreItemResult.Ok
                ? (byte)0
                : result == StoreItemResult.Full
                    ? (byte)4
                    : (byte)1;
        }
    }
}
