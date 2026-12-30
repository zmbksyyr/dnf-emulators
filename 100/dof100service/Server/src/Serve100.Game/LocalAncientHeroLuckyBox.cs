using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAncientHeroLuckyBoxOpenCommand(ushort Sequence,byte Mode,ushort SourceSlot,uint SourceTemplateId,int SelectedBoxIndex):SessionCommand;
public sealed record LocalAncientHeroLuckyBoxResult(byte BoxType,byte ResultGrade,uint TemplateId,uint Count,uint LimitedTemplateId,uint LimitedCount);
public sealed record LocalAncientHeroLuckyBoxPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,LocalAncientHeroLuckyBoxOpenCommand Request,
    LocalAncientHeroLuckyBoxDefinition Definition,ImmutableArray<LocalAncientHeroLuckyBoxResult> Results,ImmutableArray<LocalAssetDebit> Debits,
    DateTimeOffset Now)
{
    public ImmutableArray<uint> NoticeItems {get;init;}=[];
}
public enum LocalAncientHeroLuckyBoxStatus { Opened,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalAncientHeroLuckyBoxReplay(Guid Owner,long Epoch,int Character,LocalAncientHeroLuckyBoxOpenCommand Request,
    long Revision,long AccountRevision):IModuleState;
public sealed record LocalAncientHeroLuckyBoxOutcome(LocalAncientHeroLuckyBoxStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    ImmutableArray<LocalAncientHeroLuckyBoxResult> Results=default,string? Reason=null,LocalAncientHeroLuckyBoxReplay? Replay=null):IModuleOutcome
{
    public LocalAssetsSnapshot? BeforeAssets { get; init; }
    public bool Mailed { get; init; }
    public ImmutableArray<uint> NoticeItems {get;init;}=[];
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalAncientHeroLuckyBoxStatus.Opened&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}

public static class LocalAncientHeroLuckyBoxRules
{
    private const long ProbabilityScale=100000;
    public static LocalAncientHeroLuckyBoxPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAncientHeroLuckyBoxOpenCommand request,
        ILocalAncientHeroLuckyBoxCatalog catalog,ILocalTownRoutes towns,DateTimeOffset now,Func<long,long>? random=null)
    {
        if(!LocalFestivalCalendar.Active(2554))throw new InvalidDataException("圣者遗物箱活动已关闭");
        var definition=catalog.FindLuckyBox(request.SourceTemplateId,account.Selected?.Id??0)??throw new InvalidDataException("Complete lucky-box resources are unavailable");
        var source=RequireSource(account,before,request,definition,towns,now);
        random??=Random.Shared.NextInt64;
        long Draw(long maximum)
        {long value=random(maximum);if(value<0||value>=maximum)throw new InvalidDataException("Lucky-box random result is outside its requested range");return value;}
        (byte Type,byte Grade,LocalLuckyBoxReward Reward) Ordinary()
        {
            byte type=Pick(definition.Types,x=>x.Weight,Draw(ProbabilityScale)).Value;
            byte grade=Pick(definition.Grades[type],x=>x.Weight,Draw(ProbabilityScale)).Value;
            return(type,grade,Pick(definition.Rewards[grade],x=>x.Weight,Draw(ProbabilityScale)));
        }
        int count=request.Mode==0?1:10;
        var normal=Enumerable.Range(0,count).Select(_=>Ordinary()).ToArray();
        if(count==10&&normal.All(x=>x.Grade<2))
        {
            // Implement the user's minimum-grade requirement using the PVF joint distribution
            // on grade A or better, replacing only one uniformly selected ordinary result.
            var eligible=definition.Types.SelectMany(type=>definition.Grades[type.Value]
                .Where(grade=>grade.Value>=2&&grade.Weight>0&&type.Weight>0)
                .Select(grade=>(Type:type.Value,Grade:grade.Value,Weight:checked((long)type.Weight*grade.Weight)))).ToArray();
            long total=eligible.Sum(x=>x.Weight);if(total<=0)throw new InvalidDataException("Lucky-box ten-open guarantee has no PVF candidate");
            int index=checked((int)Draw(10));var choice=Pick(eligible,x=>x.Weight,Draw(total));
            normal[index]=(choice.Type,choice.Grade,Pick(definition.Rewards[choice.Grade],x=>x.Weight,Draw(ProbabilityScale)));
        }
        uint gauge=before.TreasureGauge;var results=ImmutableArray.CreateBuilder<LocalAncientHeroLuckyBoxResult>();
        var notices=ImmutableArray.CreateBuilder<uint>();
        long limitedTotal=definition.LimitedRewards.Sum(x=>(long)x.Weight);
        for(int i=0;i<count;i++)
        {
            var value=normal[i];LocalLuckyBoxReward? limited=null;
            // 成品服抓包 20261217-151024：把能量推到 100% 的那个箱子当场给限定奖励并归零（900 起十连第10个带限定，能量 0）。
            bool fills=(ulong)gauge+definition.TreasureGaugeIncrements[value.Grade]>=definition.TreasureGaugeMaximum;
            long roll=Draw(fills?limitedTotal:ProbabilityScale);
            if(roll<limitedTotal)limited=Pick(definition.LimitedRewards,x=>x.Weight,roll);
            gauge=limited is not null?0:checked((uint)((ulong)gauge+definition.TreasureGaugeIncrements[value.Grade]));
            uint multiplier=request.Mode==1&&request.SelectedBoxIndex==i?definition.MultiOpenMultiplier:1;
            // Carry the flags from the exact rows drawn, including a guaranteed limited result.
            // Repeated templates may have different flags in the same pool.
            if(value.Reward.Flag==1)notices.Add(value.Reward.Template.TemplateId);
            if(limited is {Flag:1})notices.Add(limited.Template.TemplateId);
            results.Add(new(value.Type,value.Grade,value.Reward.Template.TemplateId,checked(value.Reward.Count*multiplier),limited?.Template.TemplateId??0,limited?.Count??0));
        }
        var frozen=results.ToImmutable();var debits=ImmutableArray.Create(new LocalAssetDebit(source.InstanceId,(uint)count,source));
        var next=BuildAssets(account,before,request,definition,frozen,debits,now);
        var plan=new LocalAncientHeroLuckyBoxPlan(next.Character,next.Assets,request,definition,frozen,debits,now)
            {NoticeItems=notices.Distinct().ToImmutableArray()};
        ValidatePlan(account,before,plan,towns);return plan;
    }

    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAncientHeroLuckyBoxPlan plan,ILocalTownRoutes towns)
    {
        var source=RequireSource(account,before,plan.Request,plan.Definition,towns,plan.Now);
        uint count=plan.Request.Mode==0?1u:10u;
        if(plan.Debits.Length!=1||plan.Debits[0].InstanceId!=source.InstanceId
            ||plan.Debits[0].Count!=count||plan.Debits[0].Expected is not {} debitSource||!LocalItemRules.Same(debitSource,source))
            throw new InvalidDataException("Lucky-box plan changed its character or exact source debit");
        var (character,expected)=BuildAssets(account,before,plan.Request,plan.Definition,plan.Results,plan.Debits,plan.Now);
        if(!LocalAssetsRules.SameAccountFacts(account with {Selected=character},account with {Selected=plan.Character})
            ||!LocalItemRules.SameProfile(character.Gameplay,plan.Character.Gameplay))
            throw new InvalidDataException("Lucky-box plan changed its character or exact source debit");
        if(expected.Owner!=plan.Assets.Owner||expected.Epoch!=plan.Assets.Epoch||expected.CharacterId!=plan.Assets.CharacterId
            ||expected.Revision!=plan.Assets.Revision||expected.AccountRevision!=plan.Assets.AccountRevision
            ||expected.LastMove!=plan.Assets.LastMove||expected.TreasureGauge!=plan.Assets.TreasureGauge||!LocalItemRules.SameAssets(expected,plan.Assets))
            throw new InvalidDataException("Lucky-box plan differs from its frozen complete rewards or account gauge");
    }

    private static LocalItemAsset RequireSource(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAncientHeroLuckyBoxOpenCommand request,
        LocalAncientHeroLuckyBoxDefinition definition,ILocalTownRoutes towns,DateTimeOffset now)
    {
        LocalAssetsRules.Validate(before,account);if(!before.Current(account))throw new LocalEntryLeaseException();
        LocalEquipmentCraftRules.RequireTown(account);var character=account.Selected!;
        if(!towns.IsRoom(character.Town,character.Area)||!towns.AllowsPosition(character,LocalTownRules.Point(character)))
            throw new InvalidDataException("Lucky-box opening requires Seria's resource-backed room");
        if(request.Mode>1||request.Mode==0&&request.SelectedBoxIndex!=0||request.Mode==1&&request.SelectedBoxIndex is <0 or >=10
            ||request.SourceTemplateId!=definition.Source.TemplateId||definition.Source.Kind!=LocalItemKind.Stackable
            ||definition.Source.AccountCommonInventory||definition.Source.PetConsumable||definition.Source.FirstBagSlot!=65
            ||now.ToUnixTimeSeconds()<=0)
            throw new InvalidDataException("Lucky-box source, mode or selected index is invalid");
        ValidateDefinition(definition);
        if(before.TreasureGauge>definition.TreasureGaugeMaximum)throw new InvalidDataException("Lucky-box account gauge exceeds the PVF maximum");
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot)
            ??throw new InvalidDataException("Lucky-box source is absent");
        if(!LocalItemRules.SameBoxSourceTemplate(source.Template,definition.Source)||!LocalItemRules.OrdinaryNew(source)
            ||source.Count<(request.Mode==0?1u:10u)||source.Attributes.Locked||!LocalItemRules.Position(source,before)
            ||!LocalItemQuickSlots.OpenInventory(source,before)||source.Attributes.ExpiresAt is {} expires&&expires<=now.ToUnixTimeSeconds()
            ||definition.Source.ResourceExpiration is {} end&&end<=now.ToUnixTimeSeconds()
            ||character.Level<source.Template.MinimumLevel||character.Job>=16||(source.Template.UsableJobs&(1<<character.Job))==0)
            throw new InvalidDataException("Lucky-box source identity, quantity, expiry or qualification is unavailable");
        return source;
    }
    private static void ValidateDefinition(LocalAncientHeroLuckyBoxDefinition definition)
    {
        if(definition.Types.IsDefaultOrEmpty||definition.Grades.Count!=4||definition.Rewards.Count!=4
            ||definition.TreasureGaugeMaximum is 0 or >int.MaxValue||definition.MultiOpenMultiplier is 0 or >int.MaxValue
            ||definition.LimitedRewards.IsDefaultOrEmpty||definition.TreasureGaugeIncrements.Count!=4
            ||definition.Types.Sum(x=>(long)x.Weight)!=ProbabilityScale
            ||!definition.Types.Select(x=>x.Value).Order().SequenceEqual(new byte[]{1,2,3,4}))
            throw new InvalidDataException("Lucky-box probability tables or gauge configuration are incomplete");
        foreach(byte type in new byte[]{1,2,3,4})
        {
            if(!definition.Grades.TryGetValue(type,out var grades)||grades.IsDefaultOrEmpty
                ||!grades.Select(x=>x.Value).Order().SequenceEqual(new byte[]{1,2,3,4})||grades.Sum(x=>(long)x.Weight)!=ProbabilityScale
                ||!definition.Rewards.TryGetValue(type,out var rewards)||rewards.IsDefaultOrEmpty||rewards.Sum(x=>(long)x.Weight)!=ProbabilityScale
                ||!definition.TreasureGaugeIncrements.TryGetValue(type,out uint increment)||increment>definition.TreasureGaugeMaximum)
                throw new InvalidDataException("Lucky-box complete grade tables are invalid");
        }
        var all=definition.Rewards.Values.SelectMany(x=>x).Concat(definition.LimitedRewards);
        if(all.Any(x=>x.Count==0||x.Template.TemplateId==definition.Source.TemplateId||x.Template.Kind!=LocalItemKind.Stackable
            ||!LocalItemRules.ValidTemplate(x.Template)||x.Flag>1)||definition.LimitedRewards.Sum(x=>(long)x.Weight) is <=0 or >ProbabilityScale)
            throw new InvalidDataException("Lucky-box complete reward acquisition or limited probability is invalid");
    }
    private static (LocalCharacter Character,LocalAssetsSnapshot Assets) BuildAssets(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAncientHeroLuckyBoxOpenCommand request,
        LocalAncientHeroLuckyBoxDefinition definition,ImmutableArray<LocalAncientHeroLuckyBoxResult> results,ImmutableArray<LocalAssetDebit> debits,DateTimeOffset now)
    {
        int count=request.Mode==0?1:10;
        if(results.IsDefault||results.Length!=count||count==10&&!results.Any(x=>x.ResultGrade>=2))
            throw new InvalidDataException("Lucky-box result count or ten-open minimum grade is invalid");
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();uint gauge=before.TreasureGauge;
        for(int i=0;i<count;i++)
        {
            var result=results[i];uint multiplier=request.Mode==1&&request.SelectedBoxIndex==i?definition.MultiOpenMultiplier:1;
            if(!definition.Types.Any(x=>x.Value==result.BoxType&&x.Weight>0)||!definition.Grades[result.BoxType].Any(x=>x.Value==result.ResultGrade&&x.Weight>0)
                ||!definition.Rewards.TryGetValue(result.ResultGrade,out var pool))
                throw new InvalidDataException("Lucky-box result is outside the original type/grade distribution");
            var ordinary=pool.FirstOrDefault(x=>x.Weight>0&&x.Template.TemplateId==result.TemplateId&&(ulong)x.Count*multiplier==result.Count)
                ??throw new InvalidDataException("Lucky-box ordinary reward or selected-box multiplier differs from PVF");
            grants.Add(LocalGiftBoxRules.Grant(ordinary.Template,result.Count,now));
            if(result.LimitedTemplateId==0)
            {
                if(result.LimitedCount!=0||(ulong)gauge+definition.TreasureGaugeIncrements[result.ResultGrade]>=definition.TreasureGaugeMaximum
                    ||definition.LimitedRewards.Sum(x=>(long)x.Weight)==ProbabilityScale)
                    throw new InvalidDataException("Lucky-box box that fills the gauge must grant the limited reward");
                gauge=checked((uint)((ulong)gauge+definition.TreasureGaugeIncrements[result.ResultGrade]));
            }
            else
            {
                var limited=definition.LimitedRewards.FirstOrDefault(x=>x.Weight>0&&x.Template.TemplateId==result.LimitedTemplateId&&x.Count==result.LimitedCount)
                    ??throw new InvalidDataException("Lucky-box limited reward must retain its undoubled PVF quantity");
                grants.Add(LocalGiftBoxRules.Grant(limited.Template,result.LimitedCount,now));gauge=0;
            }
        }
        var character=account.Selected!;var rewards=grants.ToImmutable();
        try{return (character,LocalAssetMutations.PlanChange(account,before,debits,rewards,new()) with {TreasureGauge=gauge});}
        catch(InvalidDataException error) when(error.Message==LocalAssetMutations.DestinationFullReason
            ||error.Data[nameof(LocalAssetLimitKind)] is LocalAssetLimitKind.Weight)
        {
            // 背包放不下时整份奖励寄到本角色邮箱，箱子照常扣除，不拆成一半进包一半进信。
            var mail=LocalMailboxRules.DeliverValley(character.Id,character.Gameplay.Mailbox,
                $"lucky-box:{before.Revision}:{before.AccountRevision}:{request.SourceTemplateId}",
                new("冒险家公会","圣者遗物箱","背包空间不足，本次开启获得的奖励已随信寄出。",0,MailStacks(rewards)),now);
            if(!mail.Created)throw new InvalidDataException("Lucky-box reward mail already exists");
            var next=character with {Gameplay=character.Gameplay with {Mailbox=mail.Next}};
            return (next,LocalAssetMutations.PlanChange(account,before,debits,[],new(),nextCharacter:next) with {TreasureGauge=gauge});
        }
    }
    /// <summary>信件附件不能超过单格上限：同一种奖励先合并，再按上限拆成多件，也少占邮箱附件名额。</summary>
    private static ImmutableArray<LocalAssetGrant> MailStacks(ImmutableArray<LocalAssetGrant> rewards)
    {
        var stacks=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        foreach(var group in rewards.GroupBy(x=>x.Template.TemplateId))
        {
            var first=group.First();uint limit=LocalItemRules.StackCapacity(first.Template);
            for(ulong left=group.Aggregate(0UL,(sum,x)=>sum+x.Count);left>0;)
            {uint take=(uint)Math.Min(left,limit);stacks.Add(first with {Count=take});left-=take;}
        }
        return stacks.ToImmutable();
    }
    /// <summary>把 PVF 的「箱子类型随机 × 类型内结果等级随机」换算为 B/A/S/SS 四档奖池的整体概率权重（合计 100000）。</summary>
    public static ImmutableArray<uint> OverallGradeWeights(LocalAncientHeroLuckyBoxDefinition definition)
    {
        long[] numerators = new long[4];
        foreach (var type in definition.Types)
        {
            if (!definition.Grades.TryGetValue(type.Value, out var grades)) continue;
            foreach (var grade in grades)
            {
                if (grade.Value is >= 1 and <= 4 && type.Weight > 0 && grade.Weight > 0)
                    numerators[grade.Value - 1] += (long)type.Weight * grade.Weight;
            }
        }
        long[] weights = new long[4];
        long[] remainders = new long[4];
        long assigned = 0;
        for (int i = 0; i < 4; i++)
        {
            weights[i] = numerators[i] / ProbabilityScale;
            remainders[i] = numerators[i] % ProbabilityScale;
            assigned += weights[i];
        }
        long left = ProbabilityScale - assigned;
        foreach (int i in Enumerable.Range(0, 4).OrderByDescending(i => remainders[i]).ThenBy(i => i))
        {
            if (left <= 0) break;
            weights[i]++;
            left--;
        }
        return weights.Select(static x => (uint)x).ToImmutableArray();
    }

    private static T Pick<T>(IEnumerable<T> values,Func<T,long> weight,long roll)
    {
        foreach(var value in values){long amount=weight(value);if(roll<amount)return value;roll-=amount;}
        throw new InvalidDataException("Lucky-box random weight is outside its complete pool");
    }
}

public sealed class LocalAncientHeroLuckyBoxExecutor(ILocalAssetsStore store,ILocalAncientHeroLuckyBoxCatalog catalog,ILocalTownRoutes towns,
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null,Func<long,long>? random=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAncientHeroLuckyBoxOpenCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalAncientHeroLuckyBoxStatus status,string? reason=null)=>new("LocalAncientHeroLuckyBox",new LocalAncientHeroLuckyBoxOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalAncientHeroLuckyBoxStatus.LeaseLost);
        try
        {
            LocalNativeItemSceneRules.RequireOrdinaryTown(context,account,towns);
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            if(context.Snapshot.Get<LocalAncientHeroLuckyBoxReplay>() is {} old&&old.Owner==account.OwnerGuid&&old.Epoch==account.Epoch
                &&old.Character==account.Selected!.Id&&old.Request==request&&old.Revision==assets.Revision&&old.AccountRevision==assets.AccountRevision)
                return Reject(LocalAncientHeroLuckyBoxStatus.Replay);
            var plan=LocalAncientHeroLuckyBoxRules.Plan(account,assets,request,catalog,towns,(clock??(()=>DateTimeOffset.UtcNow))(),random);
            token.ThrowIfCancellationRequested();
            var write=await store.PrepareAncientHeroLuckyBoxAsync(account,assets,plan,towns,token);
            try
            {
                bool mailed=!ReferenceEquals(plan.Character.Gameplay.Mailbox,account.Selected!.Gameplay.Mailbox);
                // 邮件附件的实例编号由存储层生成，开箱规划里没有。
                if(mailed)LocalCommerceExecutor.ValidatePrepared(account,assets,plan.Character,
                    LocalBattlePassGameplayProgress.Normalize(write,account,assets,plan.Character,plan.Assets),write.ProposedAccount,write.ProposedAssets);
                else LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var rows=write.ProposedAssets;
                var success=new CommandEffect("LocalAncientHeroLuckyBox",new LocalAncientHeroLuckyBoxOutcome(LocalAncientHeroLuckyBoxStatus.Opened,next,rows,plan.Results,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,request,rows.Revision,rows.AccountRevision)){BeforeAssets=assets,NoticeItems=plan.NoticeItems,Mailed=mailed});
                return new("LocalAncientHeroLuckyBox",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalAncientHeroLuckyBoxStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalAncientHeroLuckyBoxStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalAncientHeroLuckyBoxStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalAncientHeroLuckyBoxStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalAncientHeroLuckyBoxStatus.Rejected,"Lucky-box quantity overflow");}
    }
}
