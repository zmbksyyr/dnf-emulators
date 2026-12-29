#nullable enable
using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>Non-authoritative C228 preflight. Construction rechecks all resources under one write lock.</summary>
public static class Cn115GuildBasePreflight
{
    public const ushort OpCode = 228;
    public const ushort InsufficientPoints = 180;
    public const ushort InsufficientTickets = 186;
    public const ushort InsufficientGold = 187;
    public const ushort Unavailable = 1;

    public readonly record struct Resources(long GuildId, uint Gold, long Tickets)
    {
        public int WarPoints { get; init; }
        public int Rank { get; init; }
        public bool Built { get; init; }
    }
    public readonly record struct Decision(ushort Error, string Status);

    public static bool IsEmptyRequest(ReadOnlySpan<byte> body)
        => body.Length is 0 or 16 && body.IndexOfAnyExcept((byte)0) < 0;

    public static Decision Evaluate(Resources? resources, PvfGuildBaseCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (resources is not { GuildId: > 0 } value)
            return new(Unavailable, "membership-unavailable");
        if (value.Built || value.Rank != 1) return new(Unavailable,"already-built-or-not-master");
        if (value.Tickets < catalog.Creation.RequiredWarTickets)
            return new(InsufficientTickets, "insufficient-tickets");
        if (value.Gold < catalog.Creation.Gold)
            return new(InsufficientGold, "insufficient-gold");
        if (value.WarPoints < catalog.Creation.RequiredWarPoints)
            return new(InsufficientPoints, "insufficient-personal-points");
        return new(0,"recheck-in-transaction");
    }
}

// [SERVER_POLICY] The personal war account is not membership contribution, mileage or guild-hall funds.
internal static class Cn115PersonalWar
{
    public const uint Honor=1247;
    private const uint Ticket=PvfGuildBaseCatalog.WarTicketItemId;

    private static bool Current(Cn115Inventory inventory,CharacterRecord role,PvfContentRecord script,InventoryItemRecord item)
    {
        if (!role.TutorialCompleted || item.Item!=script.Id || item.Item is not (Honor or Ticket) ||
            item.Instance<=0 || item.Address.Space!=0 || item.Address.Slot<3 || item.State.Length!=212 ||
            item.Sockets.Length!=0 || item.Auxiliary.Length!=0 || item.Fusion is {Length:>0} || item.AvatarSuffix!=0 ||
            BinaryPrimitives.ReadInt16LittleEndian(item.State)!=item.Address.Slot ||
            BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2))!=item.Item) return false;
        var rule=PvfStackableInventoryRules.Read(script);
        var count=BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
        bool honor=item.Item==Honor;
        return script.Path.Replace('\\','/')==(honor?"stackable/consumption_1247.stk":"stackable/material/coupon_influentialwar.stk")
            && rule.Type==(honor?"[etc]":"[material]") && (!honor || rule.StackLimit==1000)
            && count>0 && (!rule.StackLimit.HasValue || count<=rule.StackLimit.Value)
            && inventory.CanUseBagStack(role,item,script,rule.ExpirationLocal);
    }

    public static InventoryUseResult Use(CharacterRecord role,SqliteInventoryStore store,Cn115Inventory inventory,
        PvfContentRecord script,InventoryItemRecord source,StackableUseCn115.Request request,string key,byte[] identity,
        TimeProvider clock,Action requireTown)
    {
        void Validate()
        {
            requireTown();
            if(request.Item!=Honor || request.Instance!=source.Instance || request.Space!=0 || request.Slot!=source.Address.Slot ||
                !Current(inventory,role,script,source))throw new InvalidDataException("Invalid personal honor source");
        }
        Validate();
        var n=BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
        byte[]? remaining=null;
        if(n>1)
        {
            remaining=(byte[])source.State.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6),n-1);
        }
        return store.UseOnceValidated(Validate,role.AccountId,role.Id,key,identity,source,remaining,Array.Empty<InventoryGrant>(),
            StackableUseCn115.BuildSuccess(request),nowSeconds:clock.GetUtcNow().ToUnixTimeSeconds(),ensureCurrentSelection:Validate,
            commitDomain:(db,tx)=>SqliteWindowActivityStore.CreditHonor(db,tx,role.AccountId,role.Id,1))
            ?? throw new InvalidDataException("Personal war points not committed");
    }

    public static WindowOutcome Build(SqliteWindowActivityStore.Session session,CharacterRecord role,Cn115Inventory inventory,
        long expectedGuild,PvfGuildBaseCatalog catalog,long now)
    {
        var cost=catalog.Creation;
        var ticket=inventory.Stackable(Ticket);
        if(ticket is null || cost.Number!=1)return new(false,"[势力战] 基地规则不可用。",Code:"rules");
        return session.BuildGuildBase(expectedGuild,cost.Gold,cost.RequiredWarPoints,cost.RequiredWarTickets,now,
            item=>Current(inventory,role,ticket,item));
    }

    public static WindowOutcome Window(SqliteWindowActivityStore.Session session,CharacterRecord role,Cn115Inventory inventory,
        string[] args,long now)
    {
        var state=session.PersonalWar();
        if(args.Length==1)return new(true,$"[势力战] 个人战点{state.Points}，累计{state.Used}件，公会{state.Guild}，基地{state.Site}级。");
        if(args is ["!war","use",var count,var expected] && int.TryParse(count,NumberStyles.None,CultureInfo.InvariantCulture,out var n)
            && int.TryParse(expected,NumberStyles.None,CultureInfo.InvariantCulture,out var used) && inventory.Stackable(Honor) is {} script)
            return session.BatchHonor(n,used,item=>Current(inventory,role,script,item));
        if(args is ["!war","build",var id,"2000000","6000","3500"] && long.TryParse(id,NumberStyles.None,CultureInfo.InvariantCulture,out var guild)
            && PvfGameContent.Current is {} content)
            return Build(session,role,inventory,guild,content.GuildBase,now);
        return new(false,"[势力战] !war use 数量 原累计件数；!war build 公会ID 2000000 6000 3500。");
    }
}
