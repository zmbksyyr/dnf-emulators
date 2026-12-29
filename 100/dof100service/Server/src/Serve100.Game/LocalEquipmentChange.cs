using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalEquipmentChangeWeight(uint Item,int Weight);
public sealed record LocalEquipmentChangeGroup(ImmutableArray<uint> Inputs,ImmutableArray<LocalEquipmentChangeWeight> Outputs);
public sealed record LocalEquipmentChangeRule(ImmutableArray<LocalEquipmentChangeGroup> Groups,bool ExcludeInput,bool ResetWork);
public interface ILocalEquipmentChangeCatalog
{
    LocalEquipmentChangeRule? Rule(uint id);
    LocalItemTemplate Output(uint id);
}
public sealed record LocalEquipmentChangeCommand(ushort Sequence,ushort Slot,uint Template,ushort Ticket):SessionCommand;
public sealed record LocalEquipmentChangeReplay(Guid Owner,long Epoch,int Character,long Generation,
    ImmutableArray<LocalEquipmentChangeCommand> Recent):IModuleState;
public sealed record LocalEquipmentChangeOutcome(LocalPetChangeStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null,LocalEquipmentChangeReplay? Replay=null):IModuleOutcome
{
    /// <summary>产物所在的背包格。可堆叠道具可能并入其他格子。</summary>
    public ushort ResultSlot {get;init;}
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Replay is not null&&Assets is not null?[Account,Assets,Replay]:[];
}
public static class LocalEquipmentChangeRules
{
    public static uint Draw(LocalEquipmentChangeRule rule,uint input,Func<int,int> random)
    {
        var group=rule.Groups.SingleOrDefault(g=>g.Inputs.Contains(input))??throw new InvalidDataException("该装备不在转换范围内。");
        var pool=group.Outputs.Where(x=>!rule.ExcludeInput||x.Item!=input).ToArray();
        int total=pool.Sum(x=>x.Weight);
        if(total<=0)throw new InvalidDataException("装备转换没有可用结果。");
        int roll=random(total);
        foreach(var value in pool)if((roll-=value.Weight)<0)return value.Item;
        throw new InvalidDataException("Invalid transformation weight");
    }

    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEquipmentChangeCommand request,
        ILocalEquipmentChangeCatalog catalog,DateTimeOffset now,Func<int,int> random)
    {
        var hero=account.Selected!;
        var source=before.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==request.Slot);
        var tool=before.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==request.Ticket);
        if(request.Slot==request.Ticket||tool==null||source is not {Count:>0}
            ||source.Template.TemplateId!=request.Template||!LocalItemQuickSlots.OpenInventory(source,before)
            ||hero.Gameplay.BuffRegistration?.Items.Values.Contains(source.InstanceId)==true
            ||source.Attributes is not {Locked:false,InheritedTransportRestriction:false,EpicExchangeInstance:false,
                FusionSource:null,Amalgamation:0,FusionGrades:0,ChangeAbility:0,PendingChangeAbility:0,Mythology:null,MagicSeal:null}
            // 限时道具只有自身就是限时模板时才能变换，租借的普通装备不能借此变成永久。
            ||source.Attributes.ExpiresAt is {} end&&(end<=now.ToUnixTimeSeconds()
                ||source.Template.RelativeLifetimeSeconds==0&&source.Template.ResourceExpiration is null))
            throw new InvalidDataException("请选择背包中可转换的道具，解除锁定、融合和换装登记后重试。");
        var ticket=LocalUseItemRules.Source(before,request.Ticket,tool.Template.TemplateId,now.ToUnixTimeMilliseconds());
        var rule=catalog.Rule(ticket.Template.TemplateId)??throw new InvalidDataException("装备与转换券不匹配。");
        LocalUseItemRules.RequireCharacter(hero,ticket.Template.MinimumLevel,LocalProgressionRules.MaximumLevel,ticket.Template.UsableJobs);
        bool gear=source.Template.Kind!=LocalItemKind.Stackable;
        if(gear&&!rule.ResetWork&&!LocalItemRules.OrdinaryNew(source))
            throw new InvalidDataException("该转换券无法处理已有打造的装备。");
        uint id=Draw(rule,request.Template,random);
        var output=catalog.Output(id);
        if(output.TemplateId!=id)
            throw new InvalidDataException("装备转换产物缺少可用资源。");
        var grant=LocalGiftBoxRules.Grant(output,1,now);
        if(gear&&output.Kind!=LocalItemKind.Stackable)grant=grant with {Attributes=grant.Attributes with {DisjointRestricted=source.Attributes.DisjointRestricted,
            BanTransportStone=source.Attributes.BanTransportStone}};
        var next=LocalAssetsRules.PlanChange(account,before,[new(source.InstanceId,1,source),new(ticket.InstanceId,1,ticket)],
            [grant],new(),preferQuickSlots:false);
        // 可堆叠道具按常规入包，可能并入已有的一组。装备换到原格子。
        if(!gear||output.Kind==LocalItemKind.Stackable)return next;
        var created=next.Items.Single(x=>x.InstanceId==Guid.Empty&&x.Template.TemplateId==id);
        return next with {Items=next.Items.Replace(created,created with {Slot=source.Slot})};
    }
}

public static class LocalEquipmentChangeResult
{
    public static ushort Slot(LocalAssetsSnapshot before,LocalAssetsSnapshot after,LocalEquipmentChangeCommand request)
        =>after.Items.Where(x=>x.Location==0&&x.Slot!=request.Ticket).FirstOrDefault(x=>
            before.Items.SingleOrDefault(o=>o.Location==0&&o.Slot==x.Slot) is not {} old
            ||old.Template.TemplateId!=x.Template.TemplateId||old.Count<x.Count)?.Slot??request.Slot;
}

public sealed class LocalEquipmentChangeExecutor(ILocalAssetsStore store,ILocalEquipmentChangeCatalog catalog,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalEquipmentChangeCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var before=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Fail(LocalPetChangeStatus status,string? reason=null)=>new("LocalEquipmentChange",
            new LocalEquipmentChangeOutcome(status,account,before,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Fail(LocalPetChangeStatus.LeaseLost);
        var channel=context.Snapshot.Get<LocalChannelState>();
        if(channel is {Kind:not LocalChannelKind.Town}||context.Snapshot.Get<LocalRaidState>() is {Key:not 0}
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Fail(LocalPetChangeStatus.Rejected,"请在普通频道城镇使用转换器。");
        try
        {
            before=await store.ReadAssetsAsync(account,token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(before,account);
            var history=context.Snapshot.Get<LocalEquipmentChangeReplay>();
            long generation=channel?.SelectionGeneration??0;
            int hero=account.Selected!.Id;
            ImmutableArray<LocalEquipmentChangeCommand> recent=history?.Owner==account.OwnerGuid&&history.Epoch==account.Epoch
                &&history.Character==hero&&history.Generation==generation?history.Recent:[];
            if(recent.Contains(request))return Fail(LocalPetChangeStatus.Replay);
            var plan=LocalEquipmentChangeRules.Plan(account,before,request,catalog,DateTimeOffset.UtcNow,Random.Shared.Next);
            var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,account.Selected!,plan);
                if(recent.Length>=16)recent=recent.RemoveAt(0);
                var replay=new LocalEquipmentChangeReplay(account.OwnerGuid,account.Epoch,hero,generation,recent.Add(request));
                var ok=new CommandEffect("LocalEquipmentChange",new LocalEquipmentChangeOutcome(LocalPetChangeStatus.Used,
                    write.ProposedAccount,write.ProposedAssets,Replay:replay)
                    {ResultSlot=LocalEquipmentChangeResult.Slot(before,write.ProposedAssets,request)});
                return new("LocalEquipmentChange",Prepared:new LocalDungeonPreparedEffect(write,ok,Fail(LocalPetChangeStatus.PersistenceFailure)));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Fail(LocalPetChangeStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Fail(LocalPetChangeStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Fail(LocalPetChangeStatus.Rejected,ex.Message);}
    }
}
