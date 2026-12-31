using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public enum LocalRaidItemAction { SealCage,FallenGear,QuestEpic,Inscribe }
public sealed record LocalRaidItemPick(ushort Slot,uint Template);
/// <param name="Group">轮回印笼为套装编号，任务史诗变换为 epicitemexchange.etc 的能力组。</param>
public sealed record LocalRaidItemCommand(LocalRaidItemAction Action,ushort Sequence,ImmutableArray<LocalRaidItemPick> Picks,
    ushort Ticket=0,uint Output=0,uint Group=0,LocalPotionUseCommand? Use=null):SessionCommand;

/// <summary>黑色大地纹样的三项刻印阶段，顺序同 [add ozma dedicated option] 的序号。</summary>
public sealed record LocalOzmaPatterns(byte Ruin=0,byte Despair=0,byte Terror=0)
{
    public const byte Maximum=3;
    public ImmutableArray<byte> Stages=>[Ruin,Despair,Terror];
    public uint SanityBonus=>Ruin switch {1=>30,2=>50,3=>70,_=>0};
    public LocalOzmaPatterns Raise(int kind)=>kind switch
    {
        0=>this with {Ruin=(byte)(Ruin+1)},1=>this with {Despair=(byte)(Despair+1)},2=>this with {Terror=(byte)(Terror+1)},
        _=>throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalOzmaPatterns? OzmaPatterns {get;init;}
}

public sealed record LocalRaidItemWeight(uint Item,int Weight);
/// <summary>一套可选产物。材料取所有套装的并集，权重为 0 的只能当材料。</summary>
public sealed record LocalSealCageSet(uint Choice,ImmutableArray<LocalRaidItemWeight> Items);
public sealed record LocalFallenTable(ImmutableArray<int> Gauge,ImmutableArray<uint> Outputs);
public sealed record LocalQuestEpicRule(ImmutableArray<uint> Choices,ImmutableArray<(uint Item,uint Count)> Cost,uint Gold,
    bool BanTransport,bool DisjointRestricted);
public interface ILocalRaidItemCatalog
{
    /// <summary>印笼对应的套装表；不是印笼时返回空。</summary>
    ImmutableArray<LocalSealCageSet> SealCage(uint ticket);
    LocalFallenTable Fallen {get;}
    bool IsFallen(uint equipment);
    LocalQuestEpicRule? QuestEpic(uint group);
    /// <summary>纹样提升的刻印序号；不是纹样时返回空。</summary>
    int? Pattern(uint item);
    LocalItemTemplate Equipment(uint id);
}

public sealed record LocalRaidItemPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,ushort Slot,uint Item);
public static class LocalRaidItemRules
{
    public static LocalRaidItemPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalRaidItemCommand request,
        ILocalRaidItemCatalog catalog,DateTimeOffset now,Func<int,int> random)
    {
        var hero=account.Selected!;
        var inventory=LocalItemRules.All(before);
        return request.Action switch
        {
            LocalRaidItemAction.SealCage=>Cage(),LocalRaidItemAction.FallenGear=>Fallen(),
            LocalRaidItemAction.QuestEpic=>Quest(),_=>Inscribe()
        };

        LocalRaidItemPlan Cage()
        {
            var ticket=Ticket();
            var sets=catalog.SealCage(ticket.Template.TemplateId);
            var set=sets.IsDefaultOrEmpty?null:sets.SingleOrDefault(s=>s.Choice==request.Group);
            if(set is null)throw LocalUseItemRules.Refuse("请先在印笼窗口选择要变换的套装。");
            if(request.Picks.Length!=3||request.Picks.DistinctBy(p=>p.Slot).Count()!=3)
                throw LocalUseItemRules.Refuse("请放入3件希洛克史诗装备。");
            var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
            foreach(var pick in request.Picks)
            {
                var gear=Gear(pick.Slot,0);
                if(!sets.Any(s=>s.Items.Any(i=>i.Item==gear.Template.TemplateId)))
                    throw LocalUseItemRules.Refuse("只能放入希洛克史诗装备，无形残香不能作为材料。");
                if(gear.Attributes.DisjointRestricted||gear.Attributes.EpicExchangeInstance)
                    throw LocalUseItemRules.Refuse("任务礼盒获得的装备不能作为印笼材料。");
                debits.Add(new(gear.InstanceId,1,gear));
            }
            debits.Add(new(ticket.InstanceId,1,ticket));
            int roll=random(set.Items.Sum(i=>i.Weight));
            uint output=set.Items.First(i=>(roll-=i.Weight)<0).Item;
            return Exchange(debits.ToImmutable(),output,request.Picks[0].Slot,0,Grant(output));
        }

        LocalRaidItemPlan Fallen()
        {
            if(hero.Level<100)throw LocalUseItemRules.Refuse("需要达到 100 级才能变换堕落的遗影。");
            var table=catalog.Fallen;
            if(request.Picks.IsEmpty||request.Picks.DistinctBy(p=>p.Slot).Count()!=request.Picks.Length)
                throw LocalUseItemRules.Refuse("请放入堕落的遗影装备。");
            int gauge=0;
            var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
            foreach(var pick in request.Picks)
            {
                if(gauge>=100)throw LocalUseItemRules.Refuse("堕落之息已经达到100%，请取出多余的装备。");
                var gear=Gear(pick.Slot,pick.Template);
                if(!catalog.IsFallen(gear.Template.TemplateId))throw LocalUseItemRules.Refuse("只能放入堕落的遗影装备。");
                if(gear.Attributes.DisjointRestricted||gear.Attributes.EpicExchangeInstance)
                    throw LocalUseItemRules.Refuse("该装备带有限制，不能作为变换材料。");
                gauge+=table.Gauge[Math.Min(gear.Attributes.Reinforcement,table.Gauge.Length-1)];
                debits.Add(new(gear.InstanceId,1,gear));
            }
            if(gauge<100)throw LocalUseItemRules.Refuse("堕落之息达到100%后才能变换。");
            uint output=table.Outputs[random(table.Outputs.Length)];
            return Exchange(debits.ToImmutable(),output,null,0,Grant(output));
        }

        LocalRaidItemPlan Quest()
        {
            var rule=catalog.QuestEpic(request.Group)??throw LocalUseItemRules.Refuse("暂不支持这种史诗变换。");
            if(request.Picks.Length!=1)throw LocalUseItemRules.Refuse("请放入要变换的装备。");
            var gear=Gear(request.Picks[0].Slot,request.Picks[0].Template);
            // 同一件装备也会正常掉落。只有任务礼盒发放时写入的实例标记能区分来源。
            if(gear.Attributes.DisjointRestricted!=rule.DisjointRestricted||gear.Attributes.BanTransportStone!=rule.BanTransport
                ||!rule.Choices.Contains(gear.Template.TemplateId))
                throw LocalUseItemRules.Refuse("只能变换从对应任务礼盒中选择获得的装备。");
            if(request.Output==gear.Template.TemplateId||!rule.Choices.Contains(request.Output))
                throw LocalUseItemRules.Refuse("请选择同一礼盒中的其他装备。");
            if(before.Gold<rule.Gold)throw LocalUseItemRules.Refuse("金币不足，无法变换。");
            var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
            debits.Add(new(gear.InstanceId,1,gear));
            foreach(var (item,count) in rule.Cost)
            {
                uint left=count;
                foreach(var row in inventory.Where(i=>i.Location==0&&i.Template.TemplateId==item&&i.Template.Kind==LocalItemKind.Stackable
                    &&!i.Attributes.Locked&&!(i.Attributes.ExpiresAt<=now.ToUnixTimeSeconds())).OrderBy(i=>i.Slot))
                {
                    uint take=Math.Min(left,row.Count);
                    debits.Add(new(row.InstanceId,take,row));
                    if((left-=take)==0)break;
                }
                if(left!=0)throw LocalUseItemRules.Refuse("变换材料不足。");
            }
            var grant=Grant(request.Output);
            grant=grant with {Attributes=grant.Attributes with {DisjointRestricted=rule.DisjointRestricted,BanTransportStone=rule.BanTransport}};
            return Exchange(debits.ToImmutable(),request.Output,gear.Slot,rule.Gold,grant);
        }

        LocalRaidItemPlan Inscribe()
        {
            var ticket=Ticket();
            int kind=catalog.Pattern(ticket.Template.TemplateId)??throw LocalUseItemRules.Refuse("该道具不能用于刻印。");
            var stages=hero.Gameplay.OzmaPatterns??new();
            if(stages.Stages[kind]>=LocalOzmaPatterns.Maximum)throw LocalUseItemRules.Refuse("该纹样的刻印阶段已达到上限。");
            var next=hero with {Gameplay=hero.Gameplay with {OzmaPatterns=stages.Raise(kind)}};
            return new(next,LocalAssetMutations.PlanChange(account,before,[new(ticket.InstanceId,1,ticket)],[],new(),nextCharacter:next),
                request.Ticket,ticket.Template.TemplateId);
        }

        LocalItemAsset Ticket()
        {
            // C44 携带模板，必须和提交时格子里的实物一致。C507 只发动作和格子。
            uint template=request.Use?.TemplateId??
                inventory.SingleOrDefault(i=>i.Location==0&&i.Slot==request.Ticket)?.Template.TemplateId??0;
            var item=LocalUseItemRules.Source(before,request.Ticket,template,now.ToUnixTimeMilliseconds());
            LocalUseItemRules.RequireCharacter(hero,item.Template.MinimumLevel,LocalProgressionRules.MaximumLevel,item.Template.UsableJobs);
            return item;
        }
        LocalItemAsset Gear(ushort slot,uint template)
        {
            var gear=inventory.SingleOrDefault(i=>i.Location==0&&i.Slot==slot);
            if(gear is not {Count:1,Template.Kind:not LocalItemKind.Stackable}||template!=0&&gear.Template.TemplateId!=template
                ||!LocalItemQuickSlots.OpenInventory(gear,before))
                throw LocalUseItemRules.Refuse("背包里的装备位置已变化，请重新放入。");
            if(gear.Attributes.Locked)throw LocalUseItemRules.Refuse("装备已锁定，请先解锁。");
            if(gear.Attributes.ExpiresAt is not null||gear.Attributes.InheritedTransportRestriction)
                throw LocalUseItemRules.Refuse("限时装备不能变换。");
            if(gear.Attributes is not {Amalgamation:0,FusionSource:null})throw LocalUseItemRules.Refuse("请先分离已融合的装备。");
            if(gear.Raw119[60]!=0&&gear.Raw119.AsSpan(61,8).IndexOfAnyExcept((byte)0)>=0)
                throw LocalUseItemRules.Refuse("请先取下装备上的徽章。");
            if(hero.Gameplay.BuffRegistration?.Items.Values.Contains(gear.InstanceId)==true)
                throw LocalUseItemRules.Refuse("请先取消该装备的BUFF强化登记。");
            return gear;
        }
        LocalAssetGrant Grant(uint output)=>LocalGiftBoxRules.Grant(catalog.Equipment(output),1,now);
        LocalRaidItemPlan Exchange(ImmutableArray<LocalAssetDebit> debits,uint output,ushort? slot,uint gold,LocalAssetGrant grant)
        {
            var next=LocalAssetsRules.PlanChange(account,before,debits,[grant],new(Gold:-(long)gold),preferQuickSlots:false);
            var created=LocalItemRules.All(next).Single(i=>i.InstanceId==Guid.Empty&&i.Template.TemplateId==output);
            // 指定了原位置的窗口会在应答后立刻按该格子读取新装备。
            if(slot is {} target)
                next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(i=>ReferenceEquals(i,created)?created with {Slot=target}:i));
            return new(hero,next,slot??created.Slot,output);
        }
    }
}

public sealed record LocalRaidItemOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot? Before=null,LocalAssetsSnapshot? Assets=null,
    ushort Slot=0,uint Item=0,string? Reason=null,bool LeaseLost=false):IModuleOutcome
{
    public string Status=>Assets is null?"Rejected":"Applied";
    public LocalPotionReplay? Replay {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Assets is null?[]:Replay is null?[Account,Assets]:[Account,Assets,Replay];
}

public sealed class LocalRaidItemExecutor(ILocalAssetsStore store,ILocalRaidItemCatalog catalog,ICommandExecutor inner,
    Func<int,int>? random=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalRaidItemCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason,bool lost=false)=>new("LocalRaidItem",new LocalRaidItemOutcome(account,Reason:reason,LeaseLost:lost));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject("Lease",true);
        var run=context.Snapshot.Get<LocalDungeonState>();
        if(!LocalAssetsRules.CanMove(account,run,context.Snapshot.Get<LocalTownRecovery>()))
            return Reject("请在城镇中使用。");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(before,account);
            LocalPotionReplay? replay=null;
            if(request.Use is {} use)
            {
                replay=new(LocalPotionRules.Scene(account,run),use,before.Revision,before.AccountRevision);
                if(replay==context.Snapshot.Get<LocalPotionReplay>())return Reject("该纹样已刻印，请勿重复使用。");
            }
            var plan=LocalRaidItemRules.Plan(account,before,request,catalog,DateTimeOffset.UtcNow,random??Random.Shared.Next);
            var write=await store.PrepareGameplayChangeAsync(account,before,plan.Character,plan.Assets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,plan.Character,plan.Assets);
                var saved=write.ProposedAssets;
                var ok=new CommandEffect("LocalRaidItem",new LocalRaidItemOutcome(write.ProposedAccount,before,saved,plan.Slot,plan.Item)
                    {Replay=replay is null?null:replay with {Revision=saved.Revision,AccountRevision=saved.AccountRevision}});
                return new("LocalRaidItem",Prepared:new LocalDungeonPreparedEffect(write,ok,Reject("存档写入失败，物品未变动。")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Lease",true);}
        catch(LocalEntryPersistenceException ex){return Reject(ex.Phase);}
        catch(InvalidDataException ex){return Reject(ex.Message);}
    }
}
