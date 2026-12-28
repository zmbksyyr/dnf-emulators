namespace Citris60.Server;

/// <summary>
/// 副职业分解师在线摆摊注册表（管理同区域分解机广播 NOTI 220、进场列表同步、收摊广播 NOTI 231-&gt;230 及跨玩家访问校验）。
/// </summary>
public sealed class DisjointShops
{
    public sealed class ShopEntry
    {
        public TownPresence.Connection? Player { get; init; }
        public long OwnerAccountId { get; init; }
        public long OwnerCharacterId { get; init; }
        public ushort OwnerSlot { get; init; }
        public byte Channel { get; init; }
        public byte Town { get; init; }
        public byte Area { get; init; }
        public long PrivateOwner { get; init; }
        public ushort X { get; init; }
        public ushort Y { get; init; }
        public uint Fee { get; init; }
        public string Title { get; init; } = string.Empty;
        public byte[] TitleBytes { get; init; } = [];
    }

    private readonly object _mutex = new();
    private readonly SortedDictionary<ushort, ShopEntry> _shops = new();

    public static WireFrame BuildOpenNotice(ushort actorId, ReadOnlySpan<byte> titleBytes, byte town, byte area, ushort x, ushort y)
    {
        var body = new ByteBuffer(10 + titleBytes.Length);
        body.U16(actorId);
        body.WireString(titleBytes);
        body.U8(town);
        body.U8(area);
        body.U16(x);
        body.U16(y);
        return new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.DISJOINT_STORE_INFO,
            Body = body.Raw(),
        };
    }

    public static WireFrame BuildCloseNotice(ushort actorId)
    {
        var body = new ByteBuffer(2);
        body.U16(actorId);
        return new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.DISJOINT_STORE_CLOSED,
            Body = body.Raw(),
        };
    }

    public bool Open(
        GameServices services,
        TownPresence.Connection? player,
        long accountId,
        CharacterRecord owner,
        uint fee,
        string title,
        byte[] titleBytes,
        ushort x,
        ushort y)
    {
        if (!SocialSessionHelpers.IsAlive(player) || !services.Town.Snapshot(player, out TownPresenceState live))
            return false;

        byte[] normalizedTitle = titleBytes ?? [];
        var entry = new ShopEntry
        {
            Player = player,
            OwnerAccountId = accountId,
            OwnerCharacterId = owner.CharacterId,
            OwnerSlot = owner.Slot,
            Channel = live.Channel,
            Town = owner.Town,
            Area = owner.Area,
            PrivateOwner = live.PrivateOwner,
            X = x,
            Y = y,
            Fee = fee,
            Title = title ?? string.Empty,
            TitleBytes = [.. normalizedTitle],
        };

        lock (_mutex)
        {
            _shops[player!.ActorId] = entry;
        }

        WireFrame notice = BuildOpenNotice(player.ActorId, entry.TitleBytes, entry.Town, entry.Area, entry.X, entry.Y);
        services.Town.SendToArea(player, notice);
        return true;
    }

    public bool Close(GameServices services, TownPresence.Connection? player, bool notifyOwnerQueue = false)
    {
        if (player is null)
            return false;

        ShopEntry? removed;
        lock (_mutex)
        {
            if (!_shops.TryGetValue(player.ActorId, out removed))
                return false;
            _shops.Remove(player.ActorId);
        }

        WireFrame closeNotice = BuildCloseNotice(player.ActorId);
        services.Town.SendToArea(player, closeNotice);
        if (notifyOwnerQueue && SocialSessionHelpers.IsAlive(player))
        {
            player.DisjointForceClosed = true;
            services.Town.Send(player, closeNotice.Clone(), removed.OwnerCharacterId);
        }
        return true;
    }

    public bool TryGetLiveShop(
        GameServices services,
        TownPresence.Connection? visitor,
        ushort sellerActorId,
        out ShopEntry shop)
    {
        shop = null!;
        if (!SocialSessionHelpers.IsAlive(visitor) || !services.Town.Snapshot(visitor, out TownPresenceState visitorState))
            return false;

        ShopEntry? found;
        lock (_mutex)
        {
            _shops.TryGetValue(sellerActorId, out found);
        }

        if (found is null ||
            !SocialSessionHelpers.IsAlive(found.Player) ||
            !services.Town.Snapshot(found.Player, out TownPresenceState sellerState) ||
            sellerState.CharacterId != found.OwnerCharacterId ||
            sellerState.Channel != visitorState.Channel ||
            sellerState.Town != found.Town ||
            sellerState.Area != found.Area ||
            sellerState.Town != visitorState.Town ||
            sellerState.Area != visitorState.Area ||
            sellerState.PrivateOwner != visitorState.PrivateOwner)
        {
            return false;
        }

        shop = found;
        return true;
    }

    public void List(GameServices services, TownPresence.Connection? visitor)
    {
        if (!SocialSessionHelpers.IsAlive(visitor) || !services.Town.Snapshot(visitor, out TownPresenceState visitorState))
            return;

        var notices = new List<WireFrame>();
        lock (_mutex)
        {
            foreach (var kv in _shops)
            {
                ShopEntry entry = kv.Value;
                if (!SocialSessionHelpers.IsAlive(entry.Player) ||
                    ReferenceEquals(entry.Player, visitor) ||
                    !services.Town.Snapshot(entry.Player, out TownPresenceState live) ||
                    live.CharacterId != entry.OwnerCharacterId ||
                    live.Channel != visitorState.Channel ||
                    live.Town != visitorState.Town ||
                    live.Area != visitorState.Area ||
                    live.PrivateOwner != visitorState.PrivateOwner)
                {
                    continue;
                }

                notices.Add(BuildOpenNotice(kv.Key, entry.TitleBytes, entry.Town, entry.Area, entry.X, entry.Y));
            }
        }

        for (int i = 0; i < notices.Count; i++)
            services.Town.Send(visitor, notices[i], visitorState.CharacterId);
    }

    public void Tick(GameServices services, TownPresence.Connection? player)
    {
        if (player is null)
            return;

        ShopEntry? found;
        lock (_mutex)
        {
            if (!_shops.TryGetValue(player.ActorId, out found))
                return;
        }

        if (!SocialSessionHelpers.IsAlive(found.Player) ||
            !ReferenceEquals(found.Player, player) ||
            !services.Town.Snapshot(player, out TownPresenceState live) ||
            live.CharacterId != found.OwnerCharacterId ||
            live.Channel != found.Channel ||
            live.Town != found.Town ||
            live.Area != found.Area)
        {
            Close(services, player, notifyOwnerQueue: true);
        }
    }
}
