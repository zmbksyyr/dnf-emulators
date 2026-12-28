using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

public sealed record LocalRaidTrophyOffer(uint Sku,uint Price,LocalItemTemplate Item,uint Count);
public sealed record LocalRaidTrophyRow(Guid Run,uint Sku);
public sealed record LocalRaidTrophyCatalog(ImmutableDictionary<uint,LocalRaidTrophyPool> Pools,
    ImmutableDictionary<uint,LocalRaidTrophyOffer> Offers);

// trophy_shop 与 squad_item、bidding_item 是独立的奖励池。负号一占有自己的权重。
public sealed record LocalRaidTrophyPool(uint Ticket,ImmutableArray<uint> Finals,ImmutableArray<(int Weight,int Sku)> Choices)
{
    internal int Pick(int roll)
    {
        foreach(var item in Choices)
        {
            if(roll<item.Weight)return item.Sku;
            roll-=item.Weight;
        }
        throw new InvalidDataException("Invalid raid trophy weight");
    }

    // 只由终局主收据的提交方调用。角色和本次通关一起决定抽取，回滚重算不会重抽。
    public LocalAssetsSnapshot Credit(LocalAssetsSnapshot assets,uint paid,uint dungeon,Guid run,string clear,DateTimeOffset now)
    {
        if(paid!=Ticket||!Finals.Contains(dungeon)||!assets.Receipts.ContainsKey(clear))return assets;
        var bytes=SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"raid-trophy/{assets.CharacterId}/{run:N}/{Ticket}")));
        int sku=Pick((int)(BinaryPrimitives.ReadUInt64LittleEndian(bytes)%(ulong)Choices.Sum(c=>c.Weight)));
        if(sku<0)return assets;
        string key=LocalRaidTrophy.Prefix(LocalOculusEntryRules.Periods(now).Week)+run.ToString("N");
        return LocalReceiptAdditions.Append(assets,new(key,clear,sku.ToString(CultureInfo.InvariantCulture)));
    }
}

public sealed record LocalRaidTrophyView(ushort Actor,long Selection,long Week,ImmutableArray<LocalRaidTrophyRow> Rows);
public sealed record LocalRaidTrophyBuy(LocalRaidTrophyView View,ushort Index,uint Sku,ushort Sequence):SessionCommand;
public sealed record LocalRaidTrophyReceipt(ushort Actor,long Selection,ushort Sequence,ushort Index,uint Sku):IModuleState;
public sealed record LocalRaidTrophyOutcome(string Status,LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,
    LocalRaidTrophyReceipt? Receipt=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Account!=null&&Assets!=null&&Receipt!=null?[Account,Assets,Receipt]:[];
}

public static class LocalRaidTrophy
{
    internal static string Prefix(long week)=>FormattableString.Invariant($"raid-trophy:{week}:");
    private static string Purchase(Guid run)=>$"raid-trophy-buy:{run:N}";

    public static LocalRaidTrophyView View(LocalAssetsSnapshot assets,long selection,DateTimeOffset now)
    {
        long week=LocalOculusEntryRules.Periods(now).Week;
        string prefix=Prefix(week);
        var rows=ImmutableArray.CreateBuilder<LocalRaidTrophyRow>();
        foreach(var row in assets.Receipts.Values.Where(r=>r.Key.StartsWith(prefix,StringComparison.Ordinal))
            .OrderBy(r=>r.Revision).ThenBy(r=>r.Key,StringComparer.Ordinal))
        {
            if(!Guid.TryParseExact(row.Key.AsSpan(prefix.Length),"N",out var run)||assets.Receipts.ContainsKey(Purchase(run))
                ||!assets.Receipts.ContainsKey(row.Input)||!uint.TryParse(row.Result,out uint sku)||sku==0)continue;
            rows.Add(new(run,sku));
            if(rows.Count==256)break;
        }
        return new(assets.CharacterId,selection,week,rows.ToImmutable());
    }

    internal static LocalAssetsSnapshot? Buy(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalRaidTrophyBuy request,LocalRaidTrophyCatalog catalog,long selection,DateTimeOffset now)
    {
        var screen=request.View;
        int index=request.Index;
        if(screen.Actor!=account.Selected?.Id||screen.Selection!=selection||index>=screen.Rows.Length
            ||screen.Rows[index].Sku!=request.Sku||!catalog.Offers.TryGetValue(request.Sku,out var offer))return null;
        var live=View(before,selection,now);
        if(live.Week!=screen.Week||index>=live.Rows.Length||live.Rows[index]!=screen.Rows[index])return null;
        uint remaining=offer.Price;
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        foreach(var row in before.Items.Where(row=>row.Template.TemplateId==LocalNormalFiend.Song
            &&row.Location==LocalItemRules.CommonInventoryLocation&&row.Template.AccountCommonInventory
            &&!row.Attributes.Locked).OrderBy(r=>r.Slot))
        {
            uint taken=Math.Min(remaining,row.Count);
            debits.Add(new(row.InstanceId,taken,row));
            remaining-=taken;
            if(remaining==0)break;
        }
        if(remaining!=0)return null;
        var receipt=new LocalRewardReceipt(Purchase(screen.Rows[index].Run),
            $"{screen.Week}:{offer.Sku}:{offer.Price}",$"{offer.Item.TemplateId}:{offer.Count}");
        return LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),
            [LocalGiftBoxRules.Grant(offer.Item,offer.Count,now)],new(),receipt);
    }
}

public sealed class LocalRaidTrophyExecutor(ILocalAssetsStore inventory,Func<LocalRaidTrophyCatalog> catalog,
    ICommandExecutor inner,TimeProvider? clock=null):ICommandExecutor
{
    private static CommandEffect Reject()=>new("LocalRaidTrophy",new LocalRaidTrophyOutcome("Rejected"));
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalRaidTrophyBuy buy)return await inner.ExecuteAsync(command,context,token);
        var snapshot=context.Snapshot;
        if(snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} actor} account
            ||!LocalEntryRules.Owns(account,context.SessionId)
            ||snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||snapshot.Get<LocalChannelState>()?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel)return Reject();
        var time=clock??TimeProvider.System;
        long selection=snapshot.Get<LocalChannelState>()?.SelectionGeneration??0;
        var receipt=new LocalRaidTrophyReceipt(actor.Id,selection,buy.Sequence,buy.Index,buy.Sku);
        if(snapshot.Get<LocalRaidTrophyReceipt>()==receipt)return Reject();
        try
        {
            var before=await inventory.ReadAssetsAsync(account,token);
            var next=LocalRaidTrophy.Buy(account,before,buy,catalog(),selection,time.GetUtcNow());
            if(next==null)return Reject();
            var write=await inventory.PrepareGameplayChangeAsync(account,before,actor,next,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,actor,next);
                return new("LocalRaidTrophy",Prepared:new Prepared(write,receipt,buy.View.Week,time));
            }
            catch{write.Dispose();throw;}
        }
        catch(Exception e) when(e is InvalidDataException or LocalEntryPersistenceException or LocalEntryLeaseException)
        {return Reject();}
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalRaidTrophyReceipt receipt,long week,TimeProvider clock):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalRaidTrophy",new LocalRaidTrophyOutcome("Bought",write.ProposedAccount,write.ProposedAssets,receipt));
        public CommandEffect? Commit()
        {
            if(LocalOculusEntryRules.Periods(clock.GetUtcNow()).Week!=week)return Reject();
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){return Reject();}
        }
        public void Dispose()=>write.Dispose();
    }
}
