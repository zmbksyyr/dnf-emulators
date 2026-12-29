#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

// Adapted from both 1229 marriage handoffs. Single relation/store for online and local play.
public sealed partial class Cn115Marriage
{
    // 115CN 的通知 opcode 相比 95 参考表整体前移约 12 位（已用 938=累积金币、1018=收集盒两个锚点校准）。
    private const ushort NotiWeddingInfo = 991;      // 95: 1003 WEDDING_INFO
    private const ushort NotiWeddingUpgradeRing = 992; // 95: 1004 WEDDING_UPGRADE_RING
    private const ushort NotiWeddingDivorce = 993;   // 95: 1005 WEDDING_DIVORCE
    private const ushort NotiCharacLovePoint = 994;  // 95: 1006 CHARAC_LOVE_POINT
    private const ushort NotiCoupleRoom = 999;       // 95: 1011 COUPLE_ROOM
    private const ushort NotiCoupleInven = 1000;     // 95: 1012 COUPLE_INVEN
    private const ushort NotiCoupleRoomRefresh = 1002; // 95: 1014 COUPLE_ROOM_REFRESH
    private const ushort NotiCoupleTree = 1003;      // 95: 1015 COUPLE_TREE
    private const ushort NotiCoupleAttributes = 1004; // 95: 1016 远端婚姻属性（含装饰分）
    private const ushort NotiCoupleTreeReward = 1005; // 收获奖励
    private const ushort NotiResponse = 989;         // 95: 1001 RESPONSE

    // 115CN 的婚姻 CMD 相比 95 整体前移 8 位（1026~1041 ↔ 95 1034~1049）。
    // 实机日志已确认：客户端打开婚姻信息会发 C2S 1029（伴侣卡请求），婚房保管箱开关是 1039。
    private const ushort CmdProposal = 1026;      // 95: 1034 WEDDING_REQUEST
    private const ushort CmdResponse = 1027;      // 95: 1035 WEDDING_RESPONSE
    private const ushort CmdPartnerCard = 1029;   // 95: 1037 WEDDING_CHARAC
    private const ushort CmdRingUpgrade = 1030;   // 95: 1038 UPGRADE_RING
    private const ushort CmdLovePointItem = 1031; // 95: 1039 USE_LOVE_POINT_ITEM
    private const ushort CmdStorageToggle = 1039; // 95: 1047 COUPLE_INVEN_OPEN_CLOSE
    private const ushort CmdFurnitureMove = 1040; // 95: 1048
    private const ushort CmdFurnitureDelete = 1041; // 95: 1049
    private const ushort CmdTreePlant = 1042;     // 95: 1050
    private const ushort CmdTreeWater = 1043;     // 95: 1051
    private const ushort CmdTreeHarvest = 1044;   // 95: 1052
    private const ushort CmdTreeRemove = 1045;    // 95: 1053
    private const int TreeMaxGrowth = 30;
    private const int TreeDailyWaters = 2;
    private const int TreeExpireSeconds = 30 * 86400;

    // 115CN 客户端 etc/weddingsystem.etc 参数。
    private const int LoveMax = 999;
    private const int MinMarriageLevel = 30;

    private readonly SqliteConnectionFactory _database;
    private readonly SqliteMarriageStore _store;
    private readonly ICharacterStore _characters;
    private readonly Cn115Inventory _inventory;
    private readonly IProtocolLog _log;

    public static ReadOnlySpan<ushort> Commands =>
        [CmdProposal, CmdResponse, CmdPartnerCard, CmdRingUpgrade, CmdLovePointItem, CmdStorageToggle,
         CmdFurnitureMove, CmdFurnitureDelete, CmdTreePlant, CmdTreeWater, CmdTreeHarvest, CmdTreeRemove, 1037, 1038, 1046, 1047, 1048];

    private readonly Cn115TownPresence? _town;
    private Func<uint, uint>? ScoreResolver;

    public void ConfigureScoreCatalog(PvfContentStore content)
    {
        ScoreResolver = (uint itemId) =>
        {
            PvfContentRecord? record = content.FindStackable(checked((long)itemId)) ?? content.FindEquipment(checked((long)itemId));
            if (record is null) return 0;
            uint[] numbers = PvfNpcShopCatalog.FindRootIntegers(record, "[need material]") ?? Array.Empty<uint>();
            ulong sum = 0;
            for (int i = 1; i < numbers.Length; i += 2) sum += numbers[i];
            return sum > uint.MaxValue ? uint.MaxValue : (uint)sum;
        };
    }

    public Cn115Marriage(SqliteConnectionFactory database, ICharacterStore characters, Cn115Inventory inventory, IProtocolLog log, Cn115TownPresence? town)
    {
        _town = town;
        _database = database;
        _store = new SqliteMarriageStore(database);
        _store.EnsureSchema();
        _characters = characters;
        _inventory = inventory;
        _inventory.MarriageState = ActorState;
        _log = log;
    }

    public bool CanEnterHome(long characterId) => _store.FindByCharacter(characterId) is { State: 4 };

    public MarriageRelation? Married(long selfId)
    {
        MarriageRelation? relation = _store.FindByCharacter(selfId);
        return relation is { State: 4 } ? relation : null;
    }

    public const uint CoupleDungeonId = 3541;
    private const uint CoupleTicketItem = 10002609;
    private const int CoupleTicketDaily = 3;
    private static string SupplyDayKey() => DateTimeOffset.Now.AddHours(-6).ToString("yyyyMMdd");

    private long CountMainStack(CharacterRecord character, uint item)
    {
        long total = 0;
        foreach (InventoryItemRecord i in _inventory.Items(character))
        {
            if (i.Address.Space != 0 || i.Item != item || i.State.Length < 10) continue;
            total += BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(6));
        }
        return total;
    }

    private bool GrantDailyTickets(CharacterRecord character, uint item, uint count, string day)
    {
        Cn115StackGrantPlanner.Plan? plan = _inventory.PlanStackableReward(character, item, count, allowCoupleTicket: true);
        if (plan is null) return false;
        SqliteCashShopStore cash = new(_database);
        CashShopResult res = cash.Purchase(character.AccountId, character.Id, "WG" + Guid.NewGuid().ToString("N"), item, 0, plan.NewItems, 0L, plan.Updates,
            commitCondition: (db,tx) => SqliteMarriageStore.MarkDailySupplyDay(db,tx,character.Id,day));
        return res.Status == CashShopStatus.Applied;
    }

    // 夫妻副本每日 06:00 补发到 3 张门票 10002609：只补差额、不截断已有数量；满包不记天数，下次重试。
    public bool EnsureDailyTickets(CharacterRecord character, out bool granted)
    {
        granted = false;
        MarriageRelation? relation = _store.FindByCharacter(character.Id);
        if (relation is null || relation.State != 4) return false;
        string day = SupplyDayKey();
        string? claimed = _store.DailySupplyDay(character.Id);
        if (claimed is not null && string.CompareOrdinal(claimed, day) >= 0) return false;
        long have = CountMainStack(character, CoupleTicketItem);
        if (have >= CoupleTicketDaily)
        {
            _store.MarkDailySupplyDay(character.Id, day);
            return false;
        }
        uint need = checked((uint)(CoupleTicketDaily - have));
        try
        {
            if (!GrantDailyTickets(character, CoupleTicketItem, need, day)) return false;
            granted = true;
            _log.Write(ProtocolLogLevel.Info, "MARRIAGE", $"daily couple tickets granted self={character.Id} count={need} previous={have}", 0);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
        {
            _log.Write(ProtocolLogLevel.Warn, "MARRIAGE", $"daily couple tickets deferred self={character.Id} error={ex.Message}", 0);
            return false;
        }
    }

    public bool CheckCoupleDungeonMembers(IReadOnlyList<long> memberIds, out string? error)
    {
        error = null;
        if (memberIds.Count != 2 || memberIds[0] == memberIds[1]) { error = "夫妻副本需要恰好两名队员。"; return false; }
        MarriageRelation? first = _store.FindByCharacter(memberIds[0]);
        MarriageRelation? second = _store.FindByCharacter(memberIds[1]);
        if (first is null || second is null || first.State != 4 || second.State != 4 || first.Id != second.Id || PartnerOf(first, memberIds[0]) != memberIds[1])
        {
            error = "夫妻副本只能由同一对已婚夫妻共同进入。";
            return false;
        }
        foreach (long id in memberIds)
        {
            CharacterRecord? character = _store.FindCharacter(id);
            if (character is null) { error = "队员角色不存在。"; return false; }
            EnsureDailyTickets(character, out _);
        }
        return true;
    }

    public bool ChargeCoupleDungeonTickets(IReadOnlyList<long> memberIds, out string? error)
    {
        error = null;
        if (memberIds.Count != 2) { error = "夫妻副本需要恰好两名队员。"; return false; }
        MarriageRelation? relation = _store.FindByCharacter(memberIds[0]);
        if (relation is null || relation.State != 4) { error = "夫妻副本只能由同一对已婚夫妻共同进入。"; return false; }
        if (!_store.ConsumeCoupleTickets(relation.Id, memberIds[0], memberIds[1], CoupleTicketItem, CoupleTicketDaily))
        {
            error = "夫妻副本门票不足：每位成员每天需要 3 张[夫妻副本入场券]。";
            return false;
        }
        _log.Write(ProtocolLogLevel.Info, "MARRIAGE", $"couple dungeon entry couple={relation.Id} first={memberIds[0]} second={memberIds[1]} tickets={CoupleTicketDaily}", 0);
        return true;
    }

    public async Task RefreshBagsPublicAsync(GameConnectionState c, long characterId, CancellationToken ct) => await RefreshBagsAsync(c, characterId, ct);

    public async Task SendCoupleHomeAsync(GameConnectionState c, long coupleId, bool includeStorage, bool includeTree, CancellationToken ct)
    {
        await SendAsync(c, 0, NotiCoupleRoom, RoomInfo(coupleId), ct);
        if (includeTree)
            await SendAsync(c, 0, NotiCoupleTree, TreeBody(coupleId), ct);
        if (includeStorage)
            await SendAsync(c, 0, NotiCoupleInven, Storage(coupleId), ct);
        await SendAttributesAsync(c, ct);
    }

    public async Task<string?> HandleChatCommandAsync(GameConnectionState c, long accountId, long selfId, string text, CancellationToken ct)
    {
        string command = text.Trim();
        if (c.Session.AccountId != accountId || !AtTown(c,selfId)) return "请在城镇使用婚姻指令。";
        bool divorce = command == "#离婚";
        if (command.StartsWith("#离婚", StringComparison.Ordinal) && !divorce) return "用法：#离婚";
        string? targetName = null;
        if (!divorce)
        {
            if (command.StartsWith("#结婚", StringComparison.Ordinal)) targetName = command.Substring(3).Trim();
            else if (command.StartsWith("#marry", StringComparison.OrdinalIgnoreCase)) targetName = command.Substring(6).Trim();
            else return null;
        }
        if (divorce)
        {
            MarriageRelation? current = _store.FindByCharacter(selfId);
            if (current is null) return "当前角色没有婚姻或订婚关系。";
            if (!await EndRelationshipAsync(c,selfId,current,7,ct)) return "婚姻状态已变化，请重试。";
            return "已解除婚姻/订婚关系。";
        }
        if (string.IsNullOrWhiteSpace(targetName)) return "用法：#结婚 对方角色名（例如 #结婚 白鹭上青天）";
        CharacterRecord? target = null;
        foreach (CharacterRecord candidate in _characters.List(accountId))
        {
            if (candidate.Name == targetName || System.Text.Encoding.GetEncoding(936).GetString(candidate.NameBytes) == targetName)
            {
                target = candidate;
                break;
            }
        }
        if (target is null) return $"未在当前账号下找到角色：{targetName}";
        if (target.Id == selfId) return "不能和自己结婚。";
        MarriageRelation? own = _store.FindByCharacter(selfId);
        if (own is not null)
        {
            if (own.State == 4 && PartnerOf(own, selfId) == target.Id)
            {
                await PublishStateAsync(c, selfId, own, false, ct);
                return $"已经与 {target.Name} 结婚。";
            }
            return "当前角色已有婚约，请先使用 #离婚。";
        }
        MarriageRelation? targetRelation = _store.FindByCharacter(target.Id);
        if (targetRelation is not null)
        {
            return "对方角色已有婚约。";
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        MarriageRelation? married = _store.CreateLocal(accountId, selfId, target.Id, now);
        if (married is null) return "一键结婚失败：角色状态冲突。";
        await PublishStateAsync(c, selfId, married, false, ct);
        _log.Write(ProtocolLogLevel.Info, "MARRIAGE", $"GM chat one-click marriage self={selfId} partner={target.Id} couple={married.Id}", c.ConnectionId);
        return $"已与 {target.Name} 直接结婚，婚戒和婚房已激活。";
    }

    public async Task InitializeOnTownAsync(GameConnectionState c, CharacterRecord character, CancellationToken ct)
    {
        if (!AtTown(c,character.Id)) return;
        uint town = c.QuestTownId ?? character.TownId;
        uint area = c.QuestTownId.HasValue ? c.QuestTownArea : character.AreaId;
        MarriageRelation? relation = _store.FindByCharacter(character.Id);
        bool home = town == 101 && area == 0;
        if (relation is { State: 4 })
        {
            _store.GrantDailyLove(relation.Id, character.Id, DayKey());
            if (EnsureDailyTickets(character, out bool ticketGranted) && ticketGranted)
            {
                try { await _inventory.SendBagsAsync(c, character, ct); }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { _log.Write(ProtocolLogLevel.Warn, "MARRIAGE", $"ticket bags refresh skipped: {ex.Message}", c.ConnectionId); }
            }
        }
        if (relation is null)
            await SendAsync(c, 0, NotiWeddingInfo, Info(0, 0, 0, 0, 0), ct);
        else
            await PublishStateAsync(c, character.Id, relation, home, ct);
        // 不再把同账号角色投影到城镇：离线结婚不需要对方在线，投影会把伴侣/小号刷进城镇并干扰客户端。
    }

    public async Task AfterTownTravelAsync(GameConnectionState c, long characterId, uint town, uint area, CancellationToken ct)
    {
        if (!AtTown(c,characterId)) return;
        CharacterRecord? character = _store.FindCharacter(characterId);
        if (character is null) return;
        MarriageRelation? relation = _store.FindByCharacter(characterId);
        bool home = town == 101 && area == 0;
        if (relation is not null && EnsureDailyTickets(character, out bool ticketGranted) && ticketGranted)
        {
            try { await _inventory.SendBagsAsync(c, character, ct); }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { _log.Write(ProtocolLogLevel.Warn, "MARRIAGE", $"ticket bags refresh skipped: {ex.Message}", c.ConnectionId); }
        }
        if (relation is null)
            await SendAsync(c, 0, NotiWeddingInfo, Info(0, 0, 0, 0, 0), ct);
        else
            await PublishStateAsync(c, characterId, relation, home, ct);
    }

    public async Task HandleAsync(GameConnectionState c, ushort op, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (frame.Length < 13 || c.Cn115KeyMaterial is not { Length: 334 } keys
            || c.Session.State != SessionState.CharacterSelected
            || c.Session.SelectedCharacterId is not long selfId || c.Session.AccountId is not long accountId
            || !c.Session.Owns(c.Session.ReadIdentity()))
            return;
        byte[] body;
        try { body = frame.Length == 13 ? Array.Empty<byte>() : Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), encrypt: false); }
        catch (ArgumentException) { return; }

        if (!AtTown(c,selfId) || (op is >= CmdFurnitureMove and <= CmdTreeRemove && (c.QuestTownId != 101 || c.QuestTownArea != 0)))
        {
            await SendAsync(c, 1, op, AckResult(-1), ct);
            return;
        }
        try
        {
            switch (op)
            {
                case 1037 or 1038: await VisitAsync(c,selfId,op,ct); return;
                case 1046 or 1047 or 1048: await CapsuleAsync(c,selfId,op,ct); return;
                case CmdProposal: await HandleProposalAsync(c, selfId, body, ct); return;
                case CmdResponse: await HandleResponseAsync(c, selfId, body, ct); return;
                case CmdPartnerCard: await HandlePartnerCardAsync(c, selfId, body, ct); return;
                case CmdRingUpgrade: await HandleRingUpgradeAsync(c, selfId, body, ct); return;
                case CmdLovePointItem: await HandleLovePointItemAsync(c, selfId, body, ct); return;
                case CmdStorageToggle: await HandleStorageToggleAsync(c, selfId, body, ct); return;
                case CmdFurnitureMove: await HandleFurnitureMoveAsync(c, selfId, body, ct); return;
                case CmdFurnitureDelete: await HandleFurnitureDeleteAsync(c, selfId, body, ct); return;
                case CmdTreePlant: await HandleTreePlantAsync(c, selfId, body, ct); return;
                case CmdTreeWater: await HandleTreeWaterAsync(c, selfId, body, ct); return;
                case CmdTreeHarvest: await HandleTreeHarvestAsync(c, selfId, body, ct); return;
                case CmdTreeRemove: await HandleTreeRemoveAsync(c, selfId, body, ct); return;
                default:
                    return;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 婚姻功能内的异常不能冒泡到连接层，否则会被当成协议致命错误直接断开玩家连接。
            _log.Write(ProtocolLogLevel.Warn, "WEDDING", $"C{op}-ERROR self={selfId} error={ex.Message}", c.ConnectionId);
            try
            {
                byte[] failure = op == CmdStorageToggle ? OpenCloseAck(-1, true)
                    : op == CmdFurnitureDelete ? new byte[] { 0 }
                    : AckResult(-1);
                await SendAsync(c, 1, op, failure, ct);
            }
            catch (Exception) { }
        }
    }

    private async Task HandlePartnerCardAsync(GameConnectionState c, long selfId, byte[] body, CancellationToken ct)
    {
        // 115CN 请求体为 8 字节（实机：C2 00 00 00 00 00 00 00），并非 95 的 13 字节前缀+4 字节角色号；
        // 最小系统只用于查看本人婚姻信息/婚房保管箱，因此忽略请求里的目标字段，始终返回本人伴侣的卡片。
        _log.Write(ProtocolLogLevel.Info, "MARRIAGE", $"C2S {CmdPartnerCard} partner card request self={selfId}", c.ConnectionId);
        MarriageRelation? relation = _store.FindByCharacter(selfId);
        if (relation is null)
        {
            await SendAsync(c, 1, CmdPartnerCard, new byte[] { 0 }, ct);
            return;
        }
        byte[]? card = await TryBuildPartnerCardAsync(c, selfId, relation, ct);
        if (card is null)
            await SendAsync(c, 1, CmdPartnerCard, new byte[] { 0 }, ct);
    }

    private async Task<byte[]?> TryBuildPartnerCardAsync(GameConnectionState c, long selfId, MarriageRelation relation, CancellationToken ct)
    {
        CharacterRecord? partner = _store.FindCharacter(PartnerOf(relation, selfId));
        if (partner is null)
        {
            _log.Write(ProtocolLogLevel.Warn, "MARRIAGE", $"partner card skipped: partner character missing self={selfId} couple={relation.Id}", c.ConnectionId);
            return null;
        }
        byte[] card = PartnerCard(c, ContextOf(relation), partner);
        await SendAsync(c, 1, CmdPartnerCard, card, ct);
        return card;
    }

    private async Task HandleRingUpgradeAsync(GameConnectionState c, long selfId, byte[] body, CancellationToken ct)
    {
        _log.Write(ProtocolLogLevel.Info, "MARRIAGE", $"C2S {CmdRingUpgrade} ring upgrade self={selfId}", c.ConnectionId);
        MarriageRelation? relation = _store.FindByCharacter(selfId);
        int current = relation?.RingLevel ?? 0;
        if (relation is null || relation.State != 4)
        {
            await SendAsync(c, 1, CmdRingUpgrade, RingAck(-4, (byte)Math.Clamp(current, 0, 5)), ct);
            return;
        }
        if (body.Length < 6)
        {
            await SendAsync(c, 1, CmdRingUpgrade, RingAck(-2, (byte)Math.Clamp(current, 0, 5)), ct);
            return;
        }
        // 115CN C1030 实机包体：byte1..2=物品槽位，byte5=目标等级（8 字节）。
        uint slot = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1));
        byte newLevel = body[5];
        if (newLevel < 1 || newLevel > 5 || newLevel != current + 1)
        {
            await SendAsync(c, 1, CmdRingUpgrade, RingAck(-2, (byte)Math.Clamp(current, 0, 5)), ct);
            return;
        }
        uint ticketId = checked((uint)(10002610 + newLevel));
        CharacterRecord? character = _store.FindCharacter(selfId);
        InventoryItemRecord? slotItem = null;
        if (character is not null)
        {
            foreach (InventoryItemRecord item in _inventory.Items(character))
            {
                if (item.Address.Space == 0 && item.Address.Slot == slot) { slotItem = item; break; }
            }
        }
        if (slotItem is null || slotItem.Item != ticketId)
        {
            _log.Write(ProtocolLogLevel.Warn, "MARRIAGE", $"ring upgrade rejected: slot item mismatch self={selfId} slot={slot} expectedTicket={ticketId} actual={slotItem?.Item}", c.ConnectionId);
            await SendAsync(c, 1, CmdRingUpgrade, RingAck(-7, (byte)Math.Clamp(current, 0, 5)), ct);
            return;
        }
        if (!_store.UpgradeRing(relation.Id, selfId, checked((int)slot), newLevel))
        {
            await SendAsync(c, 1, CmdRingUpgrade, RingAck(-2, (byte)Math.Clamp(current, 0, 5)), ct);
            return;
        }
        MarriageRelation updated = relation with { RingLevel = newLevel };
        await SendAsync(c, 1, CmdRingUpgrade, RingAck(0, newLevel), ct);
        await SendAsync(c, 0, NotiWeddingUpgradeRing, new byte[] { newLevel }, ct);
        await SendInfoWithPartnerAsync(c, selfId, updated, ct);
        await RefreshBagsAsync(c, selfId, ct);
        _log.Write(ProtocolLogLevel.Info, "MARRIAGE", $"ring upgraded couple={relation.Id} self={selfId} level={newLevel}", c.ConnectionId);
    }

    private async Task HandleLovePointItemAsync(GameConnectionState c, long selfId, byte[] body, CancellationToken ct)
    {
        _log.Write(ProtocolLogLevel.Info, "MARRIAGE", $"C2S {CmdLovePointItem} love item self={selfId}", c.ConnectionId);
        MarriageRelation? relation = _store.FindByCharacter(selfId);
        if (relation is null || relation.State != 4)
        {
            await SendAsync(c, 1, CmdLovePointItem, AckResult(-4), ct);
            return;
        }
        if (body.Length < 3)
        {
            await SendAsync(c, 1, CmdLovePointItem, AckResult(-1), ct);
            return;
        }
        // 115CN C1031 实机包体：byte1..2=物品槽位，与 C1030 一致。
        uint slot = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1));
        CharacterRecord? character = _store.FindCharacter(selfId);
        uint itemId = 0;
        if (character is not null)
        {
            foreach (InventoryItemRecord item in _inventory.Items(character))
            {
                if (item.Address.Space == 0 && item.Address.Slot == slot)
                {
                    var rule = _inventory.Stackable(item.Item);
                    if (rule != null && !Cn115ItemExpiration.IsExpired(item.State,
                        PvfStackableInventoryRules.Read(rule).ExpirationLocal,Clock.GetUtcNow(),_inventory.ItemsNeverExpire))
                        itemId = item.Item;
                    break;
                }
            }
        }
        int points = SqliteMarriageStore.CouponPoints(itemId);
        if (points <= 0)
        {
            _log.Write(ProtocolLogLevel.Warn, "MARRIAGE", $"love item rejected: slot={slot} item={itemId} self={selfId}", c.ConnectionId);
            await SendAsync(c, 1, CmdLovePointItem, AckResult(-1), ct);
            return;
        }
        long current = _store.LovePoints(relation.Id, selfId);
        if (current + points > LoveMax)
        {
            await SendAsync(c, 1, CmdLovePointItem, AckResult(-2), ct);
            return;
        }
        if (!_store.UseLoveItem(relation.Id, selfId, checked((int)slot), itemId, out long total))
        {
            await SendAsync(c, 1, CmdLovePointItem, AckResult(-2), ct);
            return;
        }
        await SendAsync(c, 1, CmdLovePointItem, AckResult(0), ct);
        byte[] notify = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(notify.AsSpan(0), checked((uint)selfId));
        BinaryPrimitives.WriteUInt32LittleEndian(notify.AsSpan(4), checked((uint)total));
        await SendAsync(c, 0, NotiCharacLovePoint, notify, ct);
        await SendInfoWithPartnerAsync(c, selfId, relation, ct);
        await RefreshBagsAsync(c, selfId, ct);
        _log.Write(ProtocolLogLevel.Info, "MARRIAGE", $"love item used couple={relation.Id} self={selfId} slot={slot} item={itemId} points={points} total={total}", c.ConnectionId);
    }
    private async Task SendInfoWithPartnerAsync(GameConnectionState c, long selfId, MarriageRelation relation, CancellationToken ct)
    {
        long love = _store.LovePoints(relation.Id, selfId);
        await SendAsync(c, 0, NotiWeddingInfo, Info(ContextOf(relation), VisibleState(relation), relation.MarriedAt, love, relation.RingLevel), ct);
        if (relation.State == 4)
            await TryBuildPartnerCardAsync(c, selfId, relation, ct);
    }

    private async Task RefreshBagsAsync(GameConnectionState c, long selfId, CancellationToken ct)
    {
        CharacterRecord? character = _store.FindCharacter(selfId);
        if (character is null) return;
        try { await _inventory.SendBagsAsync(c, character, ct); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            _log.Write(ProtocolLogLevel.Warn, "MARRIAGE", $"bags refresh skipped: {ex.Message}", c.ConnectionId);
        }
    }

    private async Task HandleStorageToggleAsync(GameConnectionState c, long selfId, byte[] body, CancellationToken ct)
    {
        // 115CN 实机请求 16 字节：byte1=开关（0=打开，1=关闭）；早先读 body[13] 恒 0 导致关不掉。
        byte close = body.Length > 1 ? body[1] : (body.Length > 0 ? body[0] : (byte)0);
        _log.Write(ProtocolLogLevel.Info, "MARRIAGE", $"C2S {CmdStorageToggle} storage toggle self={selfId} close={close}", c.ConnectionId);
        MarriageRelation? relation = _store.FindByCharacter(selfId);
        if (relation is null || relation.State != 4)
        {
            await SendAsync(c, 1, CmdStorageToggle, OpenCloseAck(-2, close != 0), ct);
            return;
        }
        await SendAsync(c, 1, CmdStorageToggle, OpenCloseAck(0, close != 0), ct);
        if (close == 0)
            await SendAsync(c, 0, NotiCoupleInven, Storage(relation.Id), ct);
    }

    // Shelf costs supplied by the NPC handler already include the number of exchanges.
    // A template cost, on the other hand, is per delivered item. Never waive a second currency.
    public static uint FurnitureCost(uint item, IReadOnlyDictionary<uint,uint>? shelf, uint[]? template, uint count)
    {
        const uint love = 10002606;
        if (!IsFurnitureItem(item)) return 0;
        if (shelf != null)
        {
            if (!shelf.TryGetValue(love,out uint cost)) return 0;
            if (shelf.Count != 1 || cost == 0) throw new InvalidDataException("Mixed wedding shelf price");
            return cost;
        }
        return template is [love, > 0] ? checked(template[1] * count) : 0;
    }

    public static bool IsFurnitureItem(uint itemId) =>
        (itemId >= 10002684u && itemId <= 10002726u) || (itemId >= 10002769u && itemId <= 10002802u);

    private async Task HandleFurnitureMoveAsync(GameConnectionState c, long selfId, byte[] body, CancellationToken ct)
    {
        int srcC = -1, dstC = -1;
        int srcSlot = -1, dstSlot = -1;
        uint srcItem = 0, dstItem = 0;
        if (body.Length >= 15)
        {
            srcC = body[1];
            srcSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2));
            srcItem = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4));
            dstC = body[8];
            dstSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(9));
            dstItem = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(11));
        }
        _log.Write(ProtocolLogLevel.Info, "MARRIAGE", $"C2S {CmdFurnitureMove} move self={selfId} src={srcC}:{srcSlot}:{srcItem} dst={dstC}:{dstSlot}:{dstItem}", c.ConnectionId);
        MarriageRelation? relation = Married(selfId);
        if (relation is null)
        {
            await SendAsync(c, 1, CmdFurnitureMove, AckResult(-2), ct);
            return;
        }
        int result = _store.MoveFurniture(relation.Id, srcC < 0 ? (byte)0 : (byte)srcC, srcSlot, srcItem, dstC < 0 ? (byte)0 : (byte)dstC, dstSlot, dstItem);
        await SendAsync(c, 1, CmdFurnitureMove, AckResult(result), ct);
        if (result == 0)
            await SendCoupleHomeAsync(c, relation.Id, includeStorage: true, includeTree: true, ct);
    }

    private async Task HandleFurnitureDeleteAsync(GameConnectionState c, long selfId, byte[] body, CancellationToken ct)
    {
        int slot = body.Length >= 3 ? BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)) : -1;
        uint itemId = body.Length >= 7 ? BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(3)) : 0;
        int count = body.Length >= 11 ? BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(7)) : 1;
        if (!IsFurnitureItem(itemId))
        {
            for (int off = 0; off + 4 <= body.Length; off++)
            {
                uint cand = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off));
                if (IsFurnitureItem(cand))
                {
                    itemId = cand;
                    if (off >= 2) slot = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(off - 2));
                    if (off + 8 <= body.Length)
                    {
                        int q = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(off + 4));
                        if (q > 0 && q <= 1000) count = q;
                    }
                    break;
                }
            }
        }
        if (count <= 0) count = 1;
        _log.Write(ProtocolLogLevel.Info, "MARRIAGE", $"C2S {CmdFurnitureDelete} delete self={selfId} slot={slot} item={itemId} count={count}", c.ConnectionId);
        MarriageRelation? relation = Married(selfId);
        if (relation is null)
        {
            await SendAsync(c, 1, CmdFurnitureDelete, new byte[] { 0 }, ct);
            return;
        }
        int result = _store.DeleteFurniture(relation.Id, slot, itemId, count);
        await SendAsync(c, 1, CmdFurnitureDelete, new byte[] { result == 0 ? (byte)1 : (byte)0 }, ct);
        if (result == 0)
            await SendCoupleHomeAsync(c, relation.Id, includeStorage: true, includeTree: true, ct);
    }

    private static (int Slot, uint ItemId) ReadSlotItem(byte[] body, Func<uint, int> score)
    {
        int slot = body.Length >= 5 ? BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)) : -1;
        uint item = body.Length >= 7 ? BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(3)) : 0;
        if (score(item) == 0)
        {
            for (int off = 0; off + 4 <= body.Length; off++)
            {
                uint cand = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off));
                if (score(cand) > 0)
                {
                    item = cand;
                    slot = off >= 2 ? BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(off - 2)) : -1;
                    break;
                }
            }
        }
        return (slot, item);
    }

    private static int SeedTreeIndex(uint itemId) => itemId switch { 10002766 => 1, 10002768 => 2, 10002767 => 3, _ => 0 };
    private static int WaterGrowth(uint itemId) => itemId switch { 10002765 => 10, 10002905 => 20, _ => 0 };
    private static string DayKey() => DateTimeOffset.Now.ToString("yyyyMMdd");

    private async Task HandleTreePlantAsync(GameConnectionState c, long selfId, byte[] body, CancellationToken ct)
    {
        (int slot, uint seed) = ReadSlotItem(body, SeedTreeIndex);
        int treeIndex = SeedTreeIndex(seed);
        _log.Write(ProtocolLogLevel.Info, "MARRIAGE", $"C2S {CmdTreePlant} plant self={selfId} slot={slot} seed={seed} tree={treeIndex}", c.ConnectionId);
        MarriageRelation? relation = Married(selfId);
        if (relation is null)
        {
            await SendAsync(c, 1, CmdTreePlant, AckResult(-2), ct);
            return;
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int result = _store.PlantTree(relation.Id, selfId, slot, seed, treeIndex, now, now + TreeExpireSeconds, DayKey());
        await SendAsync(c, 1, CmdTreePlant, AckResult(result), ct);
        if (result == 0)
        {
            await RefreshBagsAsync(c, selfId, ct);
            await SendCoupleHomeAsync(c, relation.Id, includeStorage: false, includeTree: true, ct);
        }
    }

    private async Task HandleTreeWaterAsync(GameConnectionState c, long selfId, byte[] body, CancellationToken ct)
    {
        (int slot, uint can) = ReadSlotItem(body, WaterGrowth);
        int add = WaterGrowth(can);
        _log.Write(ProtocolLogLevel.Info, "MARRIAGE", $"C2S {CmdTreeWater} water self={selfId} slot={slot} can={can} add={add}", c.ConnectionId);
        MarriageRelation? relation = Married(selfId);
        if (relation is null)
        {
            await SendAsync(c, 1, CmdTreeWater, AckResult(-2), ct);
            return;
        }
        int result = _store.WaterTree(relation.Id, selfId, slot, can, add, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), DayKey());
        await SendAsync(c, 1, CmdTreeWater, AckResult(result), ct);
        if (result == 0)
        {
            await RefreshBagsAsync(c, selfId, ct);
            await SendCoupleHomeAsync(c, relation.Id, includeStorage: false, includeTree: true, ct);
        }
    }

    private async Task HandleTreeHarvestAsync(GameConnectionState c, long selfId, byte[] body, CancellationToken ct)
    {
        _log.Write(ProtocolLogLevel.Info, "MARRIAGE", $"C2S {CmdTreeHarvest} harvest self={selfId}", c.ConnectionId);
        MarriageRelation? relation = Married(selfId);
        if (relation is null)
        {
            await SendAsync(c, 1, CmdTreeHarvest, AckResult(-2), ct);
            return;
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        MarriageTreeInfo? tree = _store.Tree(relation.Id, DayKey());
        if (tree is null) { await SendAsync(c, 1, CmdTreeHarvest, AckResult(-4), ct); return; }
        if (now >= tree.ExpiresAt) { await SendAsync(c, 1, CmdTreeHarvest, AckResult(-7), ct); return; }
        if (tree.Growth < TreeMaxGrowth) { await SendAsync(c, 1, CmdTreeHarvest, AckResult(-6), ct); return; }
        CharacterRecord? character = _store.FindCharacter(selfId);
        if (character is null) { await SendAsync(c, 1, CmdTreeHarvest, AckResult(-1), ct); return; }
        (uint rewardItem, uint rewardCount) = RollTreeReward();
        Cn115StackGrantPlanner.Plan? plan = _inventory.PlanStackableReward(character, rewardItem, rewardCount, allowCoupleTicket: true);
        if (plan is null)
        {
            await SendAsync(c, 1, CmdTreeHarvest, AckResult(-1), ct);
            return;
        }
        bool granted = false;
        try
        {
            SqliteCashShopStore cash = new(_database);
            CashShopResult res = cash.Purchase(character.AccountId, character.Id, "WH" + Guid.NewGuid().ToString("N"), rewardItem, 0, plan.NewItems, 0L, plan.Updates,
                commitCondition: (db,tx) => SqliteMarriageStore.HarvestTree(db,tx,relation.Id,selfId,now));
            granted = res.Status == CashShopStatus.Applied;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            _log.Write(ProtocolLogLevel.Warn, "MARRIAGE", $"tree reward grant failed: {ex.Message}", c.ConnectionId);
        }
        await SendAsync(c, 1, CmdTreeHarvest, AckResult(granted ? 0 : -1), ct);
        if (granted)
        {
            byte[] reward = new byte[10];
            BinaryPrimitives.WriteUInt16LittleEndian(reward.AsSpan(0), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(reward.AsSpan(2), rewardItem);
            BinaryPrimitives.WriteUInt32LittleEndian(reward.AsSpan(6), rewardCount);
            await SendAsync(c, 0, NotiCoupleTreeReward, reward, ct);
            await RefreshBagsAsync(c, selfId, ct);
            await SendCoupleHomeAsync(c, relation.Id, includeStorage: false, includeTree: true, ct);
        }
    }

    private static (uint Item, uint Count) RollTreeReward()
    {
        int roll = Random.Shared.Next(100000);
        if (roll < 40000) return (10002609, 2);
        if (roll < 80000) return (10002901, 2);
        if (roll < 90000) return (10002758, 1);
        if (roll < 95000) return (10002609, 3);
        if (roll < 99000) return (10002901, 5);
        return (10002609, 5);
    }

    private async Task HandleTreeRemoveAsync(GameConnectionState c, long selfId, byte[] body, CancellationToken ct)
    {
        _log.Write(ProtocolLogLevel.Info, "MARRIAGE", $"C2S {CmdTreeRemove} remove self={selfId}", c.ConnectionId);
        MarriageRelation? relation = Married(selfId);
        if (relation is null)
        {
            await SendAsync(c, 1, CmdTreeRemove, AckResult(-2), ct);
            return;
        }
        int result = _store.RemoveTree(relation.Id);
        await SendAsync(c, 1, CmdTreeRemove, AckResult(result), ct);
        if (result == 0)
            await SendCoupleHomeAsync(c, relation.Id, includeStorage: false, includeTree: true, ct);
    }

    public (byte State, byte Ring, uint Decoration) ActorState(CharacterRecord character)
    {
        MarriageRelation? relation = _store.FindByCharacter(character.Id);
        if (relation is null)
            return (0, 0, 0);
        byte state = VisibleState(relation);
        byte ring = state == 4 ? checked((byte)Math.Clamp(relation.RingLevel, 0, 5)) : (byte)0;
        uint decoration = state == 4 ? DecorationScore(relation.Id) : 0;
        return (state, ring, decoration);
    }

    private uint DecorationScore(long coupleId)
    {
        ulong sum = 0;
        foreach (MarriageFurnitureItem item in _store.Furniture(coupleId))
        {
            if (item.ItemId <= 0) continue;
            sum += ScoreResolver?.Invoke((uint)item.ItemId) ?? 0;
            if (sum > uint.MaxValue) return uint.MaxValue;
        }
        return checked((uint)sum);
    }

    private byte[] AttributeBody(CharacterRecord character)
    {
        MarriageRelation? relation = _store.FindByCharacter(character.Id);
        bool active = relation is { State: 4 };
        uint partnerId = active
            ? checked((uint)(relation!.FirstId == character.Id ? relation.SecondId : relation.FirstId))
            : 0;
        byte state = active ? relation!.State : (byte)0;
        byte ring = active ? checked((byte)Math.Clamp(relation!.RingLevel, 0, 5)) : (byte)0;
        uint decoration = active ? DecorationScore(relation!.Id) : 0;
        byte[] body = new byte[14];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0), checked((uint)character.Id));
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), partnerId);
        body[8] = state;
        body[9] = ring;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(10), decoration);
        return body;
    }

    private async Task SendAttributesAsync(GameConnectionState c, CancellationToken ct)
    {
        if (c.Session.SelectedCharacterId is not long selected) return;
        CharacterRecord? character = _store.FindCharacter(selected);
        if (character is null) return;
        await SendAsync(c, 0, NotiCoupleAttributes, AttributeBody(character), ct);
    }

    private async Task SendActorRefreshAsync(GameConnectionState c, long characterId, CancellationToken ct)
    {
        if (!_inventory.CanBuildAppearance || c.Cn115KeyMaterial is not { Length: 334 } || c.StreamBroken || c.Disconnected.IsCancellationRequested) return;
        CharacterRecord? character = _store.FindCharacter(characterId);
        if (character is null) return;
        try
        {
            await c.Sink.SendAsync(_inventory.BuildAppearance(c, character), "CN115 marriage actor refresh", ct);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
        {
            _log.Write(ProtocolLogLevel.Warn, "MARRIAGE", $"actor refresh skipped: {ex.Message}", c.ConnectionId);
        }
    }

    private async Task PublishStateAsync(GameConnectionState c, long selfId, MarriageRelation relation, bool inHome, CancellationToken ct)
    {
        long selfLove = _store.LovePoints(relation.Id, selfId);
        await SendAsync(c, 0, NotiWeddingInfo, Info(ContextOf(relation), VisibleState(relation), relation.MarriedAt, selfLove, relation.RingLevel), ct);
        if (relation.State != 4)
            return;
        // 95 参考实现会在 1003 之后立刻用 1037 重建伴侣预览缓存（1003 会清掉缓存）；
        // 115CN 对应为 1029。之前误用 1037 会触发 115 的“移动至伴侣房间”检查并弹“条件限制”公告。
        await TryBuildPartnerCardAsync(c, selfId, relation, ct);
        await SendAsync(c,0,1006,CapsuleBody(_store.ReadCapsule(relation.Id,selfId)),ct);
        await SendAsync(c, 0, NotiCoupleRoom, RoomInfo(relation.Id), ct);
        await SendAsync(c, 0, NotiCoupleTree, TreeBody(relation.Id), ct);
        if (inHome)
            await SendAsync(c, 0, NotiCoupleInven, Storage(relation.Id), ct);
        await SendAttributesAsync(c, ct);
    }

    private async Task SendAsync(GameConnectionState c, byte category, ushort op, byte[] body, CancellationToken ct)
    {
        if (c.Cn115KeyMaterial is not { Length: 334 } keys || c.StreamBroken || c.Disconnected.IsCancellationRequested) return;
        await c.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(keys, op, body, encrypt: true)),
            $"CN115 marriage {op}", ct).ConfigureAwait(false);
    }


    private static long PartnerOf(MarriageRelation r, long selfId) => r.FirstId == selfId ? r.SecondId : r.FirstId;

    private static uint ContextOf(MarriageRelation r) => checked((uint)r.Id);

    private static byte[] Info(long context, byte state, long marriedAt, long lovePoints, int ring)
    {
        byte[] body = new byte[15];
        BinaryPrimitives.WriteUInt32LittleEndian(body, checked((uint)context));
        body[4] = state;
        body[5] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(6), checked((uint)Math.Max(0, marriedAt)));
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(10), checked((uint)Math.Max(0, lovePoints)));
        body[14] = checked((byte)Math.Clamp(ring, 0, 5));
        return body;
    }

    private static byte[] RequestAck(int result, uint target, byte operation, byte extraA, byte extraB)
    {
        byte[] body = new byte[12];
        body[0] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), result);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5), target);
        body[9] = operation;
        body[10] = extraA;
        body[11] = extraB;
        return body;
    }

    private static byte[] ResponseResult(int result, uint target, byte operation, byte response, byte extraA, byte extraB)
    {
        byte[] body = new byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(body, result);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), target);
        body[8] = operation;
        body[9] = extraA;
        body[10] = extraB;
        body[11] = response;
        return body;
    }

    private static byte[] ResponseAck(int result, uint target, byte operation, byte response, byte extraA, byte extraB)
    {
        byte[] raw = ResponseResult(result, target, operation, response, extraA, extraB);
        byte[] body = new byte[13];
        body[0] = 1;
        raw.CopyTo(body, 1);
        return body;
    }

    private static byte[] RingAck(int result, byte level)
    {
        byte[] body = new byte[6];
        body[0] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), result);
        body[5] = level;
        return body;
    }

    private static byte[] OpenCloseAck(int result, bool close)
    {
        byte[] body = new byte[6];
        body[0] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), result);
        body[5] = close ? (byte)1 : (byte)0;
        return body;
    }

    private static byte[] AckResult(int result)
    {
        byte[] body = new byte[5];
        body[0] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), result);
        return body;
    }

    private static byte[] PartnerCheckAck(int result)
    {
        byte[] body = new byte[23];
        body[0] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), result);
        return body;
    }

    private byte[] PartnerCard(GameConnectionState c, long contextId, CharacterRecord partner)
    {
        byte[] raw = new byte[97];
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(4), checked((uint)contextId));
        byte[] name = partner.NameBytes.Length is > 0 and < 30 ? partner.NameBytes : System.Text.Encoding.GetEncoding(936).GetBytes(partner.Name);
        if (name.Length >= 30) name = name.AsSpan(0, 29).ToArray();
        name.CopyTo(raw, 12);
        raw[42] = partner.Level;
        raw[43] = partner.Job;
        raw[44] = AwakeningCn115.PackGrowth(partner.Growth, partner.Awakening);
        for (int i = 0; i < 13; i++)
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(45 + i * 4), -1);
        // 填充伴侣实际穿戴的装扮编号；全 -1 会被客户端当作空预览，导致预览/婚房入口异常。
        try
        {
            foreach (TownSlayerEntityCn115.Equipment item in _inventory.Appearance(partner))
            {
                if (item.Slot < 13 && item.ItemId > 0)
                    BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(45 + item.Slot * 4), (int)item.ItemId);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            _log.Write(ProtocolLogLevel.Warn, "MARRIAGE", $"partner card appearance skipped: {ex.Message}", c.ConnectionId);
        }
        byte[] body = new byte[98];
        body[0] = 1;
        raw.CopyTo(body, 1);
        return body;
    }

    private byte[] RoomInfo(long coupleId)
    {
        IReadOnlyList<MarriageFurnitureItem> furniture = coupleId == 0 ? Array.Empty<MarriageFurnitureItem>() : _store.Furniture(coupleId);
        byte[] body = new byte[4 + furniture.Count * 6 + 13];
        BinaryPrimitives.WriteInt32LittleEndian(body, furniture.Count);
        int offset = 4;
        foreach (MarriageFurnitureItem item in furniture)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset), checked((ushort)item.Position));
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 2), checked((uint)item.ItemId));
            offset += 6;
        }
        MarriageTreeInfo? tree = coupleId == 0 ? null : _store.Tree(coupleId, DayKey());
        if (tree is not null)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset), checked((uint)tree.Tree));
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 4), unchecked((uint)tree.ExpiresAt));
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 8), checked((uint)tree.Growth));
            body[offset + 12] = checked((byte)tree.Waters);
        }
        return body;
    }

    private byte[] TreeBody(long coupleId)
    {
        byte[] body = new byte[13];
        MarriageTreeInfo? tree = coupleId == 0 ? null : _store.Tree(coupleId, DayKey());
        if (tree is null) return body;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0), checked((uint)tree.Tree));
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), unchecked((uint)tree.ExpiresAt));
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), checked((uint)tree.Growth));
        body[12] = checked((byte)tree.Waters);
        return body;
    }

    private byte[] Storage(long coupleId)
    {
        IReadOnlyList<MarriageStorageItem> items = coupleId == 0 ? Array.Empty<MarriageStorageItem>() : _store.Storage(coupleId);
        byte[] body = new byte[4 + items.Count * 10 + 4];
        BinaryPrimitives.WriteInt32LittleEndian(body, items.Count);
        int offset = 4;
        foreach (MarriageStorageItem item in items)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset), checked((ushort)item.Slot));
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 2), checked((uint)item.ItemId));
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 6), checked((uint)item.Count));
            offset += 10;
        }
        return body;
    }
}

public sealed class Cn115MarriageHandler(ushort op, Cn115Marriage marriage) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => op;
    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct) =>
        marriage.HandleAsync(connection, op, frame, ct);
}
