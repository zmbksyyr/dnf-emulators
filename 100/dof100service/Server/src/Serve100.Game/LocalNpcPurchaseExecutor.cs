using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

// Called only after the commerce owner has checked town/run/recovery eligibility.
internal sealed class LocalNpcPurchaseExecutor(ILocalAssetsStore store,ILocalCommerceCatalog catalog,Func<DateTimeOffset>? clock)
{
    public async ValueTask<CommandEffect> ExecuteAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalNpcBuyCommand request,CommandContext context,CancellationToken token,LocalDungeonState? dungeon=null)
    {
        var now=clock?.Invoke()??DateTimeOffset.UtcNow;
        if(request.Shop is 101262 or 400000158 or 400000187 or 400000188 or 400000189||request.Npc==20325)
        {
            if(dungeon!=null)throw LocalUseItemRules.Refuse("活动商店只在赛丽亚旅馆开放。");
            string? state=request.Shop is 400000187 or 400000188&&store is ILocalSideEventsStore events
                ?await events.ReadSideEventsAsync(account,token):null;
            LocalSideEvents.RequireShop(account.Selected!,request,state);
        }
        var source=new LocalNpcPurchaseProof(request,now,0){Dungeon=dungeon};
        var offer=LocalNpcPurchaseRules.Resolve(account,source,catalog);
        var rule=offer.Purchase??throw new InvalidDataException("NPC purchase definition is absent");
        string input=JsonSerializer.Serialize(request);
        string scene=$"npc-purchase:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}:{LocalCashPurchaseLimits.DayStart(now)}:{dungeon?.RunId}:{dungeon?.Room?.X}:{dungeon?.Room?.Y}";
        if(context.Snapshot.Get<LocalCommerceReplay>() is {} replay&&replay.Request==input&&replay.Scene==scene
            &&replay.Revision==before.Revision&&replay.AccountRevision==before.AccountRevision)
            return new("LocalCommerce",replay.Result with {Result=LocalCommerceStatus.Replayed,Account=account,Assets=before,Apply=true,Replay=replay});
        uint quality=rule.Product.Kind==LocalItemKind.Stackable?0:(uint)RandomNumberGenerator.GetInt32(1,999999999);
        var proof=source with {QualitySeed=quality};
        var plan=LocalNpcPurchaseRules.Plan(account,before,proof,catalog);
        var write=await store.PrepareNpcPurchaseAsync(account,before,plan.Character,plan.Assets,proof,catalog,token);
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,before,plan.Character,plan.Assets);
            var grants=LocalAssetMutations.Granted(before,write.ProposedAssets);
            if(grants.IsDefaultOrEmpty||grants.Any(g=>g.TemplateId!=request.Template)||grants.Sum(g=>(long)g.Granted)!=(offer.Equipment?1:request.Count))
                throw new InvalidDataException("NPC purchase materialized a different product or quantity");
            var counts=Counts(catalog,write.ProposedAccount.Selected!,write.ProposedAssets,request.Npc,now,dungeon);
            var result=new LocalCommerceOutcome(LocalCommerceStatus.Bought,write.ProposedAccount,write.ProposedAssets,grants,Apply:true)
                {ExchangeCounts=counts,RefreshCommonInventory=rule.Product.AccountCommonInventory||rule.Payments.Any(p=>p.Template.AccountCommonInventory)};
            var nextReplay=new LocalCommerceReplay(input,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision,result){Scene=scene};
            var success=new CommandEffect("LocalCommerce",result with {Replay=nextReplay});
            var failure=new CommandEffect("LocalCommerce",new LocalCommerceOutcome(LocalCommerceStatus.PersistenceFailure,account,before,
                Reason:"NPC purchase COMMIT failed or crossed its validity boundary",Error:0));
            // Prevent a prepared debit from consuming a source or granting an item after its expiry.
            var plannedRows=LocalItemRules.All(plan.Assets).Where(r=>r.InstanceId!=Guid.Empty).ToDictionary(r=>r.InstanceId);
            long? expiry=LocalItemRules.All(before).Where(r=>!plannedRows.TryGetValue(r.InstanceId,out var retained)||retained.Count<r.Count)
                .Select(r=>r.Attributes.ExpiresAt)
                .Append(LocalGiftBoxRules.Grant(rule.Product,offer.Equipment?1:request.Count,now,quality).Attributes.ExpiresAt)
                .Where(t=>t is not null).Min();
            return new("LocalCommerce",Prepared:new Prepared(write,success,failure,clock,now,LocalNpcPurchaseRules.Limits(rule).Select(l=>l.Period).ToImmutableArray(),expiry));
        }
        catch{write.Dispose();throw;}
    }

    internal static ImmutableArray<LocalFateExchangeCount> Counts(ILocalCommerceCatalog catalog,LocalCharacter buyer,
        LocalAssetsSnapshot assets,uint npc,DateTimeOffset now,LocalDungeonState? dungeon=null)
    {
        var offers=dungeon is null?catalog.NpcPurchaseOffers(buyer,npc):catalog.DungeonPurchaseOffers(buyer,dungeon.Definition!,dungeon.Room!,npc);
        var result=LocalNpcPurchaseRules.Counts(buyer,assets,offers,now);
        if(npc==2&&catalog.SeriaExchange is not null)
        {
            catalog.RequirePurchaseShop(buyer,2,15);
            result=result.Where(r=>r.Product!=LocalSeriaExchangeRules.Product).Append(new(LocalSeriaExchangeRules.Product,
                (int)Math.Min(1u,LocalSeriaExchangeRules.Purchased(assets,now)))).OrderBy(r=>r.Product).ToImmutableArray();
        }
        return result;
    }

    private sealed class Prepared(IPreparedLocalAssetsWrite write,CommandEffect success,CommandEffect failure,
        Func<DateTimeOffset>? clock,DateTimeOffset plannedAt,ImmutableArray<LocalCashPurchasePeriod> periods,long? expiry):IPreparedCommandEffect
    {
        private int _disposed;
        public CommandEffect Success=>success;
        public CommandEffect? Commit()
        {
            var now=clock?.Invoke()??DateTimeOffset.UtcNow;
            if(periods.Any(p=>LocalCashPurchaseLimits.PeriodStart(p,now)!=LocalCashPurchaseLimits.PeriodStart(p,plannedAt))
                ||expiry is {} end&&now.ToUnixTimeSeconds()>=end){Dispose();return failure;}
            try{write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return failure;}
        }
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)write.Dispose();}
    }
}
