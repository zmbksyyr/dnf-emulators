#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using DNF115CN.Game.Sessions;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115NativeGuildService
{
    // ==================== LIVE GAMEPLAY PROGRESSION (DUNGEON / RAID / FESTIVAL) ====================

    /// <summary>
    /// Grants guild contribution, guild exp, funds, crystal, mileage, and personal Guild Coins (490011648)
    /// for a settled dungeon, special content, legion, raid, or festival minigame clear.
    /// Idempotent per (characterId, receiptKey); automatically delivers the 1100-contribution weekly box (10153528)
    /// and broadcasts live N70 (with noticeFlag=2 on guild level-up) + N1706.
    /// </summary>
    public async Task<NativeGuildActivityGrantResult> RecordDungeonClearAsync(
        GameConnectionState connection,
        CharacterRecord character,
        string content,
        string receiptKey,
        CancellationToken ct,
        long? expectedGuild = null)
    {
        if (character.Id <= 0 || string.IsNullOrWhiteSpace(receiptKey))
        {
            return new(false, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, false);
        }

        NativeGuildSnapshot? snapBefore = guild.ReadNativeGuildSnapshot(character.Id);
        if (snapBefore == null || (expectedGuild.HasValue && expectedGuild.Value != snapBefore.GuildId))
        {
            return new(false, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, false);
        }

        (int contrib, int exp, int funds, int crystal, int mileage, uint coins) = ResolveContentGrant(content, guildCatalog);

        // Guild party synergy bonus (+50% when clearing alongside >= 1 guild member in party/raid)
        if (HasSameGuildPartyMate(connection, snapBefore.GuildId, character.Id))
        {
            contrib = checked(contrib + contrib / 2);
            exp = checked(exp + exp / 2);
            funds = checked(funds + funds / 2);
            coins = checked(coins + coins / 2);
        }

        int maxFunds = guildCatalog.MaxFundsForStoneLevel(snapBefore.HallRank);
        int maxWeeklyContrib = guildCatalog.MaxWeeklyContribForStoneLevel(snapBefore.HallRank);
        int oldLevel = guildCatalog.ResolveGuildLevel(snapBefore.HallRank, snapBefore.Exp);

        GuildItemDeliveryPlan weeklyRewardPlan = BuildGuildItemDeliveryPlan(
            character,
            guildCatalog.WeeklyContribRewardItemId,
            guildCatalog.WeeklyContribRewardCount,
            "guild-weekly-reward",
            "公会每周贡献");

        NativeGuildActivityGrantResult grant = guild.RecordGuildActivity(
            character.Id,
            receiptKey: receiptKey,
            contribDelta: contrib,
            expDelta: exp,
            fundsDelta: funds,
            crystalDelta: crystal,
            mileageDelta: mileage,
            coinsDelta: coins,
            maxFunds: maxFunds,
            maxCrystal: guildCatalog.MaxCrystal,
            maxWeeklyContrib: maxWeeklyContrib,
            weeklyContribAim: guildCatalog.WeeklyContribAim,
            weeklyResetDayOfWeek: guildCatalog.WeeklyResetDayOfWeek,
            actionCode: 2,
            weeklyRewardDelivery: weeklyRewardPlan,
            coinDelivery: BuildGuildItemDeliveryPlan(character, PvfGuildCatalog.GuildCoinItemId, coins, $"guild-clear-coin:{receiptKey}"),
            coinCap: (uint)guildCatalog.MaxPrivateCoinsForStoneLevel(snapBefore.HallRank),
            expectedGuild: snapBefore.GuildId);

        if (!grant.Applied)
        {
            return grant;
        }

        bool bagChanged = grant.WeeklyRewardDeliveredToBag || grant.CoinsDeliveredToBag;
        if ((grant.WeeklyRewardDeliveredInTx && !grant.WeeklyRewardDeliveredToBag) || grant.CoinsDeliveredToMail)
            connection.MailPollAt = 0;
        uint deliveredCoins = grant.CoinsToDeliver;

        if (grant.WeeklyRewardUnlocked)
        {
            if (!grant.WeeklyRewardDeliveredInTx)
            {
                bool toBag = await DeliverGuildItemAsync(
                    connection,
                    character,
                    guildCatalog.WeeklyContribRewardItemId,
                    guildCatalog.WeeklyContribRewardCount,
                    $"guild-weekly-reward:{guild.CurrentWeekString(guildCatalog.WeeklyResetDayOfWeek)}",
                    ct).ConfigureAwait(false);
                if (toBag) bagChanged = true;
            }
            if (!connection.Disconnected.IsCancellationRequested && connection.Cn115KeyMaterial is { Length: 334 })
            {
                await Cn115ChatHandler.SendLocalChatNoticeAsync(
                    connection,
                    checked((ushort)character.Id),
                    $"[公会] 本周公会贡献度已达成 {guildCatalog.WeeklyContribAim}，已发放每周贡献奖励礼盒！",
                    ct).ConfigureAwait(false);
            }
        }

        int newLevel = guildCatalog.ResolveGuildLevel(grant.StoneLevel, grant.NewExp);
        byte noticeFlag = newLevel > oldLevel ? (byte)2 : (byte)0;

        if (bagChanged && inventory != null &&
            !connection.Disconnected.IsCancellationRequested && connection.Cn115KeyMaterial is { Length: 334 })
        {
            await inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(false);
        }

        await BroadcastGuildInfoToOnlineMembersAsync(grant.GuildId, ct, syncCombat: false, noticeFlag: noticeFlag).ConfigureAwait(false);

        log.Write(
            ProtocolLogLevel.Info,
            "NATIVE-GUILD",
            $"Guild progression char={character.Id} guild=#{grant.GuildId} content={content} contrib=+{contrib} (wk={grant.NewWeeklyContrib}/{guildCatalog.WeeklyContribAim}) exp=+{exp} funds=+{funds} cry=+{crystal} coins=+{deliveredCoins}",
            connection.ConnectionId);
        return grant;
    }

    private static (int Contrib, int Exp, int Funds, int Crystal, int Mileage, uint Coins) ResolveContentGrant(
        string content,
        PvfGuildCatalog catalog)
    {
        string key = (content ?? string.Empty).Trim().ToLowerInvariant();
        if (key == "raid" || key.StartsWith("raid-", StringComparison.Ordinal))
        {
            return (250, 50_000, 35_000, 10, 100, 200u);
        }
        if (key == "legion" || key.StartsWith("legion-", StringComparison.Ordinal))
        {
            return (150, 25_000, 20_000, 5, 50, 120u);
        }
        if (key is "special" or "conquest" or "moon-lake" or "apostate-castle" or "final-trial"
            or "azure-main" or "temple-of-death" or "grand-turtle-library" or "unshackled-nightmare" or "subjugation")
        {
            return (100, 15_000, 12_000, 3, 30, 80u);
        }
        if (key is "abyss" or "wisdom" or "legacy-hell" or "weiyang" or "odyssey")
        {
            return (50, 6_000, 6_000, 2, 20, 40u);
        }
        if (key == "festival-minigame")
        {
            return (20, 1_500, 2_000, 1, 10, 30u);
        }
        int baseContrib = Math.Max(30, catalog.ContribProperDungeonClear * 3);
        int baseMileage = Math.Max(10, catalog.MileagePerDungeonClear);
        return (baseContrib, 3_000, 3_000, 1, baseMileage, 25u);
    }

    private bool HasSameGuildPartyMate(GameConnectionState connection, long guildId, long selfCharacterId)
    {
        if (parties != null)
        {
            Cn115PartyDirectory.Snapshot? party = parties.Find(connection);
            if (party != null)
            {
                foreach (Cn115PartyDirectory.Member m in party.Members)
                {
                    if (m.Current && m.Character > 0 && m.Character != selfCharacterId &&
                        guild.GetGuildIdForCharacter(m.Character) == guildId)
                    {
                        return true;
                    }
                }
            }
        }
        if (Raids != null)
        {
            Cn115RaidDirectory.Snapshot? raid = Raids.Find(connection);
            if (raid != null)
            {
                foreach (Cn115RaidDirectory.Member m in raid.Members)
                {
                    if (m.Current && m.Character > 0 && m.Character != selfCharacterId &&
                        guild.GetGuildIdForCharacter(m.Character) == guildId)
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Delivers a stackable guild item (Guild Coins, Alchemist potions, Weekly Reward Box, Shop Items)
    /// into the character's inventory (using exact PVF slot range when Delivery is wired), falling back to mail if bag is full.
    /// Returns true if delivered directly into inventory (caller should refresh bags).
    /// </summary>
    private GuildItemDeliveryPlan BuildGuildItemDeliveryPlan(
        CharacterRecord character,
        uint itemId,
        uint count,
        string deterministicKey,
        string mailSender = "公会奖励")
    {
        byte space = 0;
        short firstSlot = itemId == PvfGuildCatalog.GuildCoinItemId ? (short)121 : (short)65;
        short lastSlot = itemId == PvfGuildCatalog.GuildCoinItemId ? (short)176 : (short)120;
        uint defaultStackLimit = Delivery?.DefaultStackLimit ?? 1_000_000u;
        uint stackLimit = itemId == PvfGuildCatalog.GuildCoinItemId ? 30000u : defaultStackLimit;

        if (Delivery != null)
        {
            try
            {
                Cn115ShopInventory.SlotRange range = Delivery.Destination(itemId);
                space = range.Space;
                firstSlot = range.First;
                lastSlot = range.Last;
                PvfContentRecord? stackDef = Delivery.Stackable(itemId);
                if (stackDef != null)
                {
                    PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(stackDef);
                    stackLimit = Math.Max(1u, rule.StackLimit ?? Delivery.DefaultStackLimit);
                }
            }
            catch (InvalidDataException)
            {
                // Keep safe fallback slot range when PVF item metadata is absent in minimal test fixtures
            }
        }
        return new GuildItemDeliveryPlan(character.AccountId, itemId, count, space, firstSlot, lastSlot, stackLimit, deterministicKey, mailSender);
    }

    private Task<bool> DeliverGuildItemAsync(
        GameConnectionState connection,
        CharacterRecord character,
        uint itemId,
        uint count,
        string grantPrefix,
        CancellationToken ct)
    {
        if (itemId == 0 || count == 0) return Task.FromResult(false);

        GuildItemDeliveryPlan plan = BuildGuildItemDeliveryPlan(character, itemId, count, grantPrefix);

        if (guild.TryGrantStackableItemToInventory(
            character.Id, itemId, count, plan.Space, plan.FirstSlot, plan.LastSlot, plan.StackLimit, grantPrefix))
        {
            return Task.FromResult(true);
        }

        // Bag full fallback: deliver by mail with a deterministic request ID if mail service is wired
        if (Mail != null)
        {
            try
            {
                Guid mailReq = new Guid(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes($"guild:{grantPrefix}:{character.AccountId}:{character.Id}:{itemId}:{count}")).AsSpan(0, 16));
                Mail.Send(character.AccountId, character.Id, mailReq, [new GmMailItem(itemId, count)]);
                connection.MailPollAt = 0;
                log.Write(ProtocolLogLevel.Info, "NATIVE-GUILD", $"Bag full; mailed guild item {itemId}x{count} to char={character.Id}", connection.ConnectionId);
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
            {
                log.Write(ProtocolLogLevel.Warn, "NATIVE-GUILD", $"Failed mail fallback for guild item {itemId}x{count}: {ex.Message}", connection.ConnectionId);
            }
        }
        return Task.FromResult(false);
    }

    // ==================== NATIVE GUILD WAREHOUSE (C247 / C248 / C249 / C265) ====================

    private async Task HandleGuildCargoPushAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
    {
        // C247 (sub_14330e400): u8 invSpace, u16 invSlot, u32 itemId, u32 count, u16 cargoSlot (13B)
        if (body.Length < 13)
        {
            await SendAsync(connection, CategoryCmd, OpGuildCargoPush, BuildErrorReply(0x24), "GUILD-CARGO-247", ct).ConfigureAwait(false);
            return;
        }
        byte invSpace = body[0];
        ushort invSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1, 2));
        uint itemId = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(3, 4));
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(7, 4));
        ushort cargoSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(11, 2));

        uint ResolveStackLimit(uint id)
        {
            if (EquipmentContent?.FindEquipment(id) != null)
            {
                return 1u;
            }
            if (Delivery?.Stackable(id) is PvfContentRecord rec)
            {
                try { return Math.Max(1u, PvfStackableInventoryRules.Read(rec).StackLimit ?? (Delivery?.DefaultStackLimit ?? 1_000_000u)); }
                catch (InvalidDataException) { }
            }
            return 0u;
        }

        bool CanDeposit(uint id, byte[] state)
        {
            if (EquipmentContent?.FindEquipment(id) is PvfContentRecord eq)
            {
                // Enforce etc/guild.etc [guild cargo unavailable equipment rarity grade] for equipment
                if (eq.Sections.TryGetProperty("[rarity]", out var rarityProp) &&
                    rarityProp.ValueKind == System.Text.Json.JsonValueKind.Array &&
                    rarityProp.GetArrayLength() > 0 &&
                    rarityProp[0].ValueKind == System.Text.Json.JsonValueKind.Array &&
                    rarityProp[0].GetArrayLength() > 0 &&
                    rarityProp[0][0].ValueKind == System.Text.Json.JsonValueKind.Number &&
                    rarityProp[0][0].TryGetInt32(out int rarity) &&
                    guildCatalog.IsEquipmentRarityBlockedInCargo(rarity))
                {
                    return false;
                }
            }
            return true;
        }

        NativeGuildCargoPushResult res = guild.PushGuildCargoItem(
            character.Id, invSpace, invSlot, itemId, count, cargoSlot, ResolveStackLimit, CanDeposit);

        if (!res.Success)
        {
            await SendAsync(connection, CategoryCmd, OpGuildCargoPush, BuildErrorReply(res.ErrorCode), "GUILD-CARGO-247", ct).ConfigureAwait(false);
            return;
        }

        // S247 (sub_144f9ba20): [1, u8 invSpace, u16 invSlot, u32 count, u16 cargoSlot] (10B)
        byte[] s247 = new byte[10];
        s247[0] = 1;
        s247[1] = res.InvSpace;
        BinaryPrimitives.WriteUInt16LittleEndian(s247.AsSpan(2, 2), res.InvSlot);
        BinaryPrimitives.WriteUInt32LittleEndian(s247.AsSpan(4, 4), res.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(s247.AsSpan(8, 2), res.CargoSlot);
        await SendAsync(connection, CategoryCmd, OpGuildCargoPush, s247, "GUILD-CARGO-247", ct).ConfigureAwait(false);
    }

    private async Task HandleGuildCargoPopAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
    {
        // C248 (sub_14330db70): u16 cargoSlot, u32 itemId, u32 count, u8 destInvSpace (11B)
        if (body.Length < 11)
        {
            await SendAsync(connection, CategoryCmd, OpGuildCargoPop, BuildErrorReply(0x24), "GUILD-CARGO-248", ct).ConfigureAwait(false);
            return;
        }
        ushort cargoSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(0, 2));
        uint itemId = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(2, 4));
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(6, 4));
        byte destInvSpace = body[10];

        (short First, short Last, uint StackLimit) ResolvePlacement(uint id)
        {
            if (EquipmentContent?.FindEquipment(id) != null)
            {
                if (Delivery != null)
                {
                    try
                    {
                        Cn115ShopInventory.SlotRange eqRange = Delivery.Destination(id);
                        return (eqRange.First, eqRange.Last, 1u);
                    }
                    catch (InvalidDataException) { }
                }
                return ((short)9, (short)264, 1u);
            }
            if (Delivery != null)
            {
                try
                {
                    Cn115ShopInventory.SlotRange range = Delivery.Destination(id);
                    uint limit = 1u;
                    if (Delivery.Stackable(id) is PvfContentRecord rec)
                    {
                        limit = Math.Max(1u, PvfStackableInventoryRules.Read(rec).StackLimit ?? (Delivery?.DefaultStackLimit ?? 1_000_000u));
                    }
                    return (range.First, range.Last, limit);
                }
                catch (InvalidDataException) { }
            }
            return ((short)9, (short)264, 0u);
        }

        byte safeDestSpace = destInvSpace;
        if (Delivery != null)
        {
            try
            {
                safeDestSpace = Delivery.Destination(itemId).Space;
            }
            catch (InvalidDataException)
            {
                if (safeDestSpace != 0) safeDestSpace = 0;
            }
        }

        NativeGuildCargoPopResult res = guild.PopGuildCargoItem(
            character.Id, cargoSlot, itemId, count, safeDestSpace, ResolvePlacement);

        if (!res.Success)
        {
            await SendAsync(connection, CategoryCmd, OpGuildCargoPop, BuildErrorReply(res.ErrorCode), "GUILD-CARGO-248", ct).ConfigureAwait(false);
            return;
        }

        // S248 (sub_144f9b6c0): [1, u16 cargoSlot, u8 destInvSpace, u16 destInvSlot, u32 count] (10B)
        byte[] s248 = new byte[10];
        s248[0] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(s248.AsSpan(1, 2), res.CargoSlot);
        s248[3] = res.DestInvSpace;
        BinaryPrimitives.WriteUInt16LittleEndian(s248.AsSpan(4, 2), res.DestInvSlot);
        BinaryPrimitives.WriteUInt32LittleEndian(s248.AsSpan(6, 4), res.Count);
        await SendAsync(connection, CategoryCmd, OpGuildCargoPop, s248, "GUILD-CARGO-248", ct).ConfigureAwait(false);
    }

    private async Task HandleGuildCargoMoveAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
    {
        // C249 (sub_14330c8a0): u16 fromSlot, u32 fromItemId, u16 toSlot, u32 toItemId (12B)
        if (body.Length < 12)
        {
            await SendAsync(connection, CategoryCmd, OpGuildCargoMove, BuildErrorReply(0x24), "GUILD-CARGO-249", ct).ConfigureAwait(false);
            return;
        }
        ushort fromSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(0, 2));
        ushort toSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(6, 2));

        NativeGuildCargoMoveResult res = guild.MoveGuildCargoItem(character.Id, fromSlot, toSlot);
        if (!res.Success)
        {
            await SendAsync(connection, CategoryCmd, OpGuildCargoMove, BuildErrorReply(res.ErrorCode), "GUILD-CARGO-249", ct).ConfigureAwait(false);
            return;
        }

        // S249 (sub_144f9b5b0): [1, u16 fromSlot, u16 toSlot] (5B)
        byte[] s249 = new byte[5];
        s249[0] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(s249.AsSpan(1, 2), res.FromSlot);
        BinaryPrimitives.WriteUInt16LittleEndian(s249.AsSpan(3, 2), res.ToSlot);
        await SendAsync(connection, CategoryCmd, OpGuildCargoMove, s249, "GUILD-CARGO-249", ct).ConfigureAwait(false);
    }

    private async Task HandleUpgradeGuildCargoAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        // C265 (sub_145227a00): empty body -> S265 [1] (sub_144fb9150) + refresh cargo & gold/bags
        NativeGuildCargoUpgradeResult res = guild.UpgradeGuildCargo(
            character.Id,
            curSlots =>
            {
                PvfGuildCargoUpgradeTier? t = guildCatalog.FindCargoUpgradeTier(curSlots);
                return t != null ? (t.GoldCost, t.MileageCost, t.ClearCubeCost, t.AddSlots) : null;
            },
            guildCatalog.CargoSizeLimit);

        if (!res.Success)
        {
            await SendAsync(connection, CategoryCmd, OpUpgradeGuildCargo, BuildErrorReply(res.ErrorCode), "GUILD-CARGO-265", ct).ConfigureAwait(false);
            return;
        }

        await SendAsync(connection, CategoryCmd, OpUpgradeGuildCargo, [1], "GUILD-CARGO-265", ct).ConfigureAwait(false);
        var (cap, items) = guild.ReadGuildCargo(res.GuildId);
        await SendAsync(connection, CategoryCmd, OpGuildCargo, BuildS261GuildCargo(cap, items), "GUILD-CARGO-261", ct).ConfigureAwait(false);
        if (res.BagOrGoldChanged && inventory != null)
        {
            await inventory.SendGroundGoldAsync(connection, character, ct).ConfigureAwait(false);
            await inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(false);
        }
        await BroadcastGuildInfoToOnlineMembersAsync(res.GuildId, ct).ConfigureAwait(false);
    }

    // ==================== MISSING ACTIVE NATIVE GUILD PROTOCOLS ====================

    private async Task HandleSetGuildFlagAuraAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
    {
        // C826 (sub_1451d7960): u32 flagId, u32 auraId (8B) -> S826 [1] + broadcast N70
        if (body.Length < 8)
        {
            await SendAsync(connection, CategoryCmd, OpSetGuildFlagAura, BuildErrorReply(0x24), "GUILD-FLAG-826", ct).ConfigureAwait(false);
            return;
        }
        uint flagId = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(0, 4));
        uint auraId = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4, 4));
        NativeGuildOpResult res = guild.SetGuildFlagAura(character.Id, flagId, auraId);
        if (!res.Success)
        {
            await SendAsync(connection, CategoryCmd, OpSetGuildFlagAura, BuildErrorReply(res.ErrorCode), "GUILD-FLAG-826", ct).ConfigureAwait(false);
            return;
        }
        await SendAsync(connection, CategoryCmd, OpSetGuildFlagAura, [1], "GUILD-FLAG-826", ct).ConfigureAwait(false);
        await BroadcastGuildInfoToOnlineMembersAsync(res.GuildId, ct).ConfigureAwait(false);
    }

    private async Task HandleJoinGuildInfoAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        await SendAsync(connection, CategoryCmd, OpJoinGuildInfo, [1], "GUILD-JOININFO-365", ct).ConfigureAwait(false);
        NativeGuildPendingApplication? pending = guild.ReadPendingJoinApplication(character.Id);
        await SendAsync(connection, CategoryNoti, NotiJoinGuildInfo, BuildN308JoinGuildInfo(pending), "GUILD-JOININFO-N308", ct).ConfigureAwait(false);
    }

    private async Task HandleMyCharsGuildInfoAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        List<NativeAccountCharGuildEntry> entries = guild.ReadAccountCharacterGuilds(character.AccountId);
        await SendAsync(connection, CategoryCmd, OpMyCharsGuildInfo, BuildS736MyCharsGuildInfo(entries), "GUILD-MYCHARS-736", ct).ConfigureAwait(false);
    }

    private async Task HandleSearchGuildForJoinAsync(GameConnectionState connection, byte[] body, CancellationToken ct)
    {
        // C737 (sub_1451ada50): GbkStr guildName, u32 guildId
        int off = 0;
        TryReadGbkStringAllowEmpty(body, ref off, maxBytes: 128, out string guildName);
        uint guildId = body.Length >= off + 4 ? BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(off, 4)) : 0u;
        NativeGuildDetailForJoin? detail = guild.ReadGuildDetailForJoin(guildId, guildName);
        if (detail == null)
        {
            await SendAsync(connection, CategoryCmd, OpSearchGuildForJoin, BuildErrorReply(0x22), "GUILD-DETAIL-737", ct).ConfigureAwait(false);
            return;
        }
        await SendAsync(connection, CategoryCmd, OpSearchGuildForJoin, BuildS737GuildDetailForJoin(detail), "GUILD-DETAIL-737", ct).ConfigureAwait(false);
    }

    private async Task HandleGuildMileageHistoryAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        long? guildId = guild.GetGuildIdForCharacter(character.Id);
        if (!guildId.HasValue)
        {
            await SendAsync(connection, CategoryCmd, OpGuildMileageHistory, [1, 0, 0, 0, 0], "GUILD-MILEAGE-739", ct).ConfigureAwait(false);
            return;
        }
        List<NativeGuildMileageLogEntry> logs = guild.ReadGuildMileageHistory(guildId.Value);
        await SendAsync(connection, CategoryCmd, OpGuildMileageHistory, BuildS739MileageHistory(logs), "GUILD-MILEAGE-739", ct).ConfigureAwait(false);
    }

    private async Task HandleRecommendGuildAsync(GameConnectionState connection, CancellationToken ct)
    {
        List<NativeGuildRecommendEntry> entries = guild.ReadRecommendedGuilds(10);
        await SendAsync(connection, CategoryCmd, OpRecommendGuild, BuildS754RecommendGuild(entries), "GUILD-RECOMMEND-754", ct).ConfigureAwait(false);
    }

    private async Task HandleGuildSpecInfoAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        await SendAsync(connection, CategoryCmd, OpGuildSpecInfo, [1], "GUILD-SPEC-1300", ct).ConfigureAwait(false);
        NativeGuildSpecEventState state = guild.ReadGuildSpecEventState(character.Id);
        await SendAsync(connection, CategoryNoti, NotiGuildSpecNewby, BuildN1241GuildSpecNewby(state), "GUILD-SPEC-N1241", ct).ConfigureAwait(false);
        await SendAsync(connection, CategoryNoti, NotiGuildSpecProgress, BuildN1242GuildSpecProgress(state), "GUILD-SPEC-N1242", ct).ConfigureAwait(false);
    }

    private async Task HandleRewardGuildSpecEventAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
    {
        byte stepId = body.Length >= 1 ? body[0] : (byte)0;
        GuildItemDeliveryPlan coinPlan = BuildGuildItemDeliveryPlan(character, PvfGuildCatalog.GuildCoinItemId, 100u, $"guild-spec-{stepId}", "公会活动");
        NativeGuildOpResult res = guild.ClaimGuildSpecEventReward(character.Id, stepId, out uint coinsReward, coinPlan);
        if (!res.Success)
        {
            await SendAsync(connection, CategoryCmd, OpRewardGuildSpecEvent, BuildErrorReply(res.ErrorCode), "GUILD-SPEC-1299", ct).ConfigureAwait(false);
            return;
        }

        bool delivered = res.BagOrGoldChanged;
        if (coinsReward > 0 && !delivered)
        {
            connection.MailPollAt = 0;
        }

        await SendAsync(connection, CategoryCmd, OpRewardGuildSpecEvent, [1], "GUILD-SPEC-1299", ct).ConfigureAwait(false);
        NativeGuildSpecEventState state = guild.ReadGuildSpecEventState(character.Id);
        await SendAsync(connection, CategoryNoti, NotiGuildSpecNewby, BuildN1241GuildSpecNewby(state), "GUILD-SPEC-N1241", ct).ConfigureAwait(false);
        await SendAsync(connection, CategoryNoti, NotiGuildSpecProgress, BuildN1242GuildSpecProgress(state), "GUILD-SPEC-N1242", ct).ConfigureAwait(false);
        if (delivered && inventory != null)
        {
            await inventory.SendBagsAsync(connection, character, ct).ConfigureAwait(false);
        }
    }

    // Each completed round consumes one C1764. A repeated C1765 must not
    // silently advance to the next one of the five daily contribution slots.
    private sealed class FestivalSession
    {
        public LogicalSession.IdentityStamp Owner;
        public long Guild;
        public string Day = "";
        public uint Game;
        public ushort Start;
        public ushort? Finish;
        public uint Score;
        public bool Granted;
        public int DanceStage;
        public bool Started;
    }

    private readonly ConditionalWeakTable<GameConnectionState, FestivalSession> festivals = new();

    private FestivalSession? Festival(GameConnectionState connection, CharacterRecord character)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp) ||
            guild.GetGuildIdForCharacter(character.Id) is not long guildId) return null;
        string day = (time.GetUtcNow().ToOffset(TimeSpan.FromHours(8)) - TimeSpan.FromHours(6))
            .Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var state = festivals.GetOrCreateValue(connection);
        if (state.Owner != stamp || state.Guild != guildId || state.Day != day)
        {
            state = new FestivalSession { Owner = stamp, Guild = guildId, Day = day };
            festivals.AddOrUpdate(connection, state);
        }
        return state;
    }

    private async Task HandleFestivalMinigameStartAsync(GameConnectionState connection, CharacterRecord character, byte[] body, ushort sequence, CancellationToken ct)
    {
        // C1764: pad, gameId. S1764: status, result, gameId, extra.
        var state = Festival(connection, character);
        if (state == null || body.Length < 5)
        {
            await SendAsync(connection, CategoryCmd, OpFestivalMinigameStart, BuildErrorReply(0x12), "GUILD-FEST-1764", ct);
            return;
        }
        uint game = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1));
        lock (state)
        {
            if (!state.Started || state.Start != sequence || state.Game != game)
            {
                state.Started = true;
                state.Start = sequence;
                state.Game = game;
                state.Finish = null;
                state.Granted = false;
            }
        }
        byte[] reply = new byte[13];
        reply[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(5), game);
        await SendAsync(connection, CategoryCmd, OpFestivalMinigameStart, reply, "GUILD-FEST-1764", ct);
    }

    private async Task HandleFestivalMinigameEndAsync(GameConnectionState connection, CharacterRecord character, byte[] body, ushort sequence, CancellationToken ct)
    {
        // C1765: pad, gameId, score. Only a matching, live round can settle.
        var state = Festival(connection, character);
        uint game = body.Length >= 9 ? BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1)) : 0;
        uint score = body.Length >= 9 ? BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5)) : 0;
        bool settle = false, success = false;
        if (state != null && body.Length >= 9)
        {
            lock (state)
            {
                if (state.Started && state.Game == game)
                {
                    if (!state.Finish.HasValue)
                    {
                        state.Finish = sequence;
                        state.Score = score;
                        settle = true;
                    }
                    else success = state.Granted && state.Finish == sequence && state.Score == score;
                }
            }
            if (settle)
            {
                for (int attempt = 1; attempt <= 5; attempt++)
                {
                    if (!connection.Session.Owns(state.Owner)) return;
                    string receipt = $"festival:{state.Day}:{game}:{attempt}";
                    var grant = await RecordDungeonClearAsync(connection, character, "festival-minigame", receipt, ct, state.Guild);
                    if (grant.Applied) { success = true; break; }
                    if (grant.GuildId == 0) break;
                }
                lock (state)
                {
                    if (state.Finish != sequence || state.Game != game) return;
                    state.Granted = success;
                    if (!success) state.Finish = null;
                }
                if (!connection.Session.Owns(state.Owner)) return;
            }
        }
        byte[] reply = success ? new byte[9] : BuildErrorReply(0x12);
        if (success)
        {
            reply[0] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(5), game);
        }
        await SendAsync(connection, CategoryCmd, OpFestivalMinigameEnd, reply, "GUILD-FEST-1765", ct);
    }

    private async Task HandleGuildMiniGameDanceAsync(GameConnectionState connection, CharacterRecord character, byte[] body, CancellationToken ct)
    {
        // C1778 (sub_14514f110): S1778 [1, i32 result=1, i32 stage, i32 score] (13B) + N1911 (11B)
        var state = Festival(connection, character);
        int stage = body.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(body) : 0;
        if (state == null || stage is < 1 or > 5 || stage > state.DanceStage + 1)
        {
            await SendAsync(connection, CategoryCmd, OpGuildMiniGameDance, BuildErrorReply(0x12), "GUILD-DANCE-1778", ct);
            return;
        }
        if (stage == 5 && state.DanceStage != 5)
        {
            var grant = await RecordDungeonClearAsync(connection, character, "festival-minigame", $"dance:{state.Day}", ct, state.Guild);
            if (!connection.Session.Owns(state.Owner)) return;
            if (!grant.Applied && grant.GuildId == 0)
            {
                await SendAsync(connection, CategoryCmd, OpGuildMiniGameDance, BuildErrorReply(0x43), "GUILD-DANCE-1778", ct);
                return;
            }
        }
        state.DanceStage = stage;
        byte[] s1778 = new byte[13];
        s1778[0] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(s1778.AsSpan(1, 4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(s1778.AsSpan(5, 4), stage);
        BinaryPrimitives.WriteInt32LittleEndian(s1778.AsSpan(9, 4), stage * 100);
        await SendAsync(connection, CategoryCmd, OpGuildMiniGameDance, s1778, "GUILD-DANCE-1778", ct).ConfigureAwait(false);

        if (!connection.Session.Owns(state.Owner)) return;
        byte[] n1911 = new byte[11];
        n1911[0] = (byte)stage;
        n1911[1] = 5;
        n1911[2] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(n1911.AsSpan(3, 4), stage >= 5 ? 2 : 1);
        await SendAsync(connection, CategoryNoti, NotiGuildMiniGame, n1911, "GUILD-DANCE-N1911", ct).ConfigureAwait(false);

    }

    // ==================== ADDITIONAL WIRE BUILDERS ====================

    /// <summary>N308 (sub_145030560): u8 hasPending, if 1: u32 guildId, GbkStr guildName, GbkStr applyMsg, u32 memberCount, u32 exp, u8 joinType, GbkStr leaderName.</summary>
    public static byte[] BuildN308JoinGuildInfo(NativeGuildPendingApplication? app)
    {
        if (app == null) return [0];
        using MemoryStream ms = new();
        using BinaryWriter w = new(ms);
        w.Write((byte)1);
        w.Write(checked((uint)app.GuildId));
        WriteGbkString(w, app.GuildName, 0x200);
        WriteGbkString(w, app.ApplyMessage, 0x200);
        w.Write(app.MemberCount);
        w.Write(app.GuildExp);
        w.Write(app.JoinType);
        WriteGbkString(w, app.LeaderName, 0x100);
        return ms.ToArray();
    }

    /// <summary>S736 (sub_144fadfe0): [1, u8 count, (GbkStr charName, GbkStr guildName, u8 isRep)[count]].</summary>
    public static byte[] BuildS736MyCharsGuildInfo(IReadOnlyList<NativeAccountCharGuildEntry> entries)
    {
        using MemoryStream ms = new();
        using BinaryWriter w = new(ms);
        w.Write((byte)1);
        byte count = (byte)Math.Min(entries.Count, byte.MaxValue);
        w.Write(count);
        for (int i = 0; i < count; i++)
        {
            WriteGbkString(w, entries[i].CharacterName, 0x100);
            WriteGbkString(w, entries[i].GuildName, 0x100);
            w.Write(entries[i].IsRepresentative ? (byte)1 : (byte)0);
        }
        return ms.ToArray();
    }

    /// <summary>S737 (sub_144fae6f0): exact guild detail struct for join/search window.</summary>
    public static byte[] BuildS737GuildDetailForJoin(NativeGuildDetailForJoin detail)
    {
        using MemoryStream ms = new();
        using BinaryWriter w = new(ms);
        w.Write((byte)1);
        w.Write(checked((uint)detail.GuildId));
        WriteGbkString(w, detail.GuildName, 0x100);
        w.Write(detail.MemberCount);
        WriteGbkString(w, detail.LeaderName, 0x100);
        w.Write(detail.Exp);

        // Extract active tag indices from bitmask
        var tagIds = new List<byte>();
        for (byte bit = 0; bit < 32; bit++)
        {
            if ((detail.Tags & (1u << bit)) != 0) tagIds.Add(bit);
        }
        w.Write((byte)tagIds.Count);
        foreach (byte t in tagIds) w.Write(t);

        WriteGbkString(w, detail.PromoteMessage, 0x100);
        w.Write(detail.JoinType);
        w.Write(detail.Mark);
        w.Write(0u);
        w.Write(0u);
        w.Write(0u);
        w.Write(0u);
        w.Write(detail.Open ? (byte)1 : (byte)0);
        w.Write((byte)0);
        return ms.ToArray();
    }

    /// <summary>S739 (sub_144fae2c0): [1, u32 count, byte[48][count]].</summary>
    public static byte[] BuildS739MileageHistory(IReadOnlyList<NativeGuildMileageLogEntry> logs)
    {
        using MemoryStream ms = new();
        using BinaryWriter w = new(ms);
        w.Write((byte)1);
        w.Write((uint)logs.Count);
        byte[] entry = new byte[0x30];
        foreach (NativeGuildMileageLogEntry item in logs)
        {
            Array.Clear(entry);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(0x00, 4), checked((uint)Math.Max(0, item.At)));
            WriteFixedGbk(entry.AsSpan(0x04, 0x1E), item.CharName);
            entry[0x22] = item.Action;
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(0x24, 4), item.Delta);
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(0x28, 4), item.Balance);
            w.Write(entry);
        }
        return ms.ToArray();
    }

    /// <summary>S754 (sub_144faeb40): [1, u8 count, (u32 guildId, GbkStr guildName, GbkStr leaderName)[count]].</summary>
    public static byte[] BuildS754RecommendGuild(IReadOnlyList<NativeGuildRecommendEntry> entries)
    {
        using MemoryStream ms = new();
        using BinaryWriter w = new(ms);
        w.Write((byte)1);
        byte count = (byte)Math.Min(entries.Count, byte.MaxValue);
        w.Write(count);
        for (int i = 0; i < count; i++)
        {
            w.Write(checked((uint)entries[i].GuildId));
            WriteGbkString(w, entries[i].GuildName, 0x80);
            WriteGbkString(w, entries[i].LeaderName, 0x80);
        }
        return ms.ToArray();
    }

    /// <summary>N1241 (sub_1451e8fa0): u8 eligible, u8 count, (u8 stepId, u8 claimed)[count].</summary>
    public static byte[] BuildN1241GuildSpecNewby(NativeGuildSpecEventState state)
    {
        using MemoryStream ms = new();
        using BinaryWriter w = new(ms);
        w.Write(state.Eligible ? (byte)1 : (byte)0);
        byte count = (byte)Math.Min(state.Steps.Count, byte.MaxValue);
        w.Write(count);
        for (int i = 0; i < count; i++)
        {
            w.Write(state.Steps[i].StepId);
            w.Write(state.Steps[i].Claimed ? (byte)1 : (byte)0);
        }
        return ms.ToArray();
    }

    /// <summary>N1242 (sub_1451e91a0): u8 count, (u8 stepId, u16 progress)[count].</summary>
    public static byte[] BuildN1242GuildSpecProgress(NativeGuildSpecEventState state)
    {
        using MemoryStream ms = new();
        using BinaryWriter w = new(ms);
        byte count = (byte)Math.Min(state.Steps.Count, byte.MaxValue);
        w.Write(count);
        for (int i = 0; i < count; i++)
        {
            w.Write(state.Steps[i].StepId);
            w.Write(state.Steps[i].Progress);
        }
        return ms.ToArray();
    }
}
