using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalOzmaDraft(uint Result,ImmutableArray<uint> Excluded);
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalOzmaDraft? OzmaCompound {get;init;}
}

public sealed record LocalOzmaCompoundCommand(byte Action,ushort Left,ushort Right,ImmutableArray<uint> Excluded):SessionCommand;
public interface ILocalOzmaCompoundCatalog
{
    LocalItemTemplate Get(uint id);
}

public static class LocalOzmaCompound
{
    // compoundgachasystem.cos 第 0 组的原始装备，按客户端顺序排除。转化后的纹样装备不在此组。
    public static ImmutableArray<uint> Pool {get;}=[
        400170163,400220163,400270167,400300504,400350506,
        400150172,400200172,400250178,400300505,400350507,
        400180178,400230176,400280183,400300506,400350508,
        400190156,400240156,400290162,400300507,400350509,
        400160185,400210186,400260192,400300508,400350510
    ];

    private static bool Valid(ImmutableArray<uint> ids)=>!ids.IsDefault&&ids.Length is 6 or 12 or 18 or 24
        &&ids.Intersect(Pool).Count()==ids.Length;
    public static bool Valid(LocalOzmaDraft draft)=>Pool.Contains(draft.Result)&&Valid(draft.Excluded)&&!draft.Excluded.Contains(draft.Result);

    // 奥兹玛类型 8 的五个属性字节只有第一字节有值。合成产物取最高档。
    public static bool SupportedNew(LocalItemAsset item)=>item.Template.Kind==LocalItemKind.Equipment&&Pool.Contains(item.Template.TemplateId)
        &&item.Raw119.Length==119&&item.Raw119[114]==3&&LocalItemRules.OrdinaryNew(item with {Raw119=item.Raw119.SetItem(114,0)});

    public static LocalAssetGrant Product(LocalItemTemplate template)
    {
        int quality=Random.Shared.Next(101);
        var raw=new byte[119];
        raw[114]=3;
        return new(template,1,new(quality==100?999999998u:999999893u+(uint)quality,template.MaximumDurability),[..raw]);
    }

    public static bool AtAltar(LocalCharacter hero,LocalChannelState? channel)
    {
        if(hero.Level<100)return false;
        if(channel is {Kind:LocalChannelKind.Ozma,Ready:true,Position:{Town:98,Area:2}})return true;
        var quests=hero.Gameplay.Quests.Cleared;
        return (channel is null or {Kind:LocalChannelKind.Town})&&hero is {Town:80,Area:0}
            &&(quests.ContainsKey(12384)||quests.ContainsKey(12394));
    }

    public static (LocalCharacter Hero,LocalAssetsSnapshot Assets,uint Result) Plan(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalOzmaCompoundCommand request,ILocalOzmaCompoundCatalog catalog)
    {
        var hero=account.Selected!;
        var draft=hero.Gameplay.OzmaCompound;
        if(draft!=null&&!Valid(draft))throw new InvalidDataException("Invalid Ozma draft");
        if(request.Action==1)
        {
            if(draft==null||request.Left!=0||request.Right!=0||!request.Excluded.IsEmpty)
                throw new InvalidDataException("No matching Ozma preview to claim");
            var claimed=hero with {Gameplay=hero.Gameplay with {OzmaCompound=null}};
            var product=Product(catalog.Get(draft.Result));
            var granted=LocalAssetMutations.PlanChange(account,before,[],[product],new(),nextCharacter:claimed);
            return(claimed,granted,draft.Result);
        }
        var prior=draft?.Excluded??[];
        if(request.Action!=0||request.Right==0||request.Left==request.Right||(request.Left==0)!=(draft!=null)
            ||!Valid(request.Excluded)||request.Excluded.Length!=prior.Length+6||prior.Except(request.Excluded).Any())
            throw new InvalidDataException("Invalid Ozma inputs or exclusions");
        LocalAssetDebit Material(ushort slot)
        {
            var item=before.Items.SingleOrDefault(x=>x.Location==0&&x.Slot==slot);
            if(item is not {Count:1,Template.Kind:LocalItemKind.Equipment}||!Pool.Contains(item.Template.TemplateId)
                ||!LocalItemQuickSlots.OpenInventory(item,before)||hero.Gameplay.BuffRegistration?.Items.Values.Contains(item.InstanceId)==true
                ||item.Attributes is not {Locked:false,ExpiresAt:null,InheritedTransportRestriction:false,EpicExchangeInstance:false,
                    Amalgamation:0,FusionGrades:0,ChangeAbility:0,PendingChangeAbility:0}
                ||item.Raw119.Length!=119||item.Raw119[114]>3||!LocalItemRules.OrdinaryNew(item with {Raw119=item.Raw119.SetItem(114,0)}))
                throw new InvalidDataException("Ozma material is unavailable or modified");
            return new(item.InstanceId,1,item);
        }
        ImmutableArray<LocalAssetDebit> take=request.Left==0?[Material(request.Right)]:[Material(request.Left),Material(request.Right)];
        var pool=Pool.Except(request.Excluded).ToArray();
        uint result=pool[Random.Shared.Next(pool.Length)];
        // 先确认本版 PVF 有对应产物，避免扣料后出现无法领取的预览。
        catalog.Get(result);
        var changed=hero with {Gameplay=hero.Gameplay with {OzmaCompound=new(result,request.Excluded)}};
        var consumed=LocalAssetMutations.PlanChange(account,before,take,[],new(),nextCharacter:changed);
        return(changed,consumed,result);
    }
}

public sealed class LocalOzmaCompoundExecutor(ILocalAssetsStore store,ILocalOzmaCompoundCatalog catalog,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalOzmaCompoundCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason)=>new("LocalOzmaCompound",new LocalGameplayOutcome(LocalGameplayStatus.Rejected,account,null,Reason:reason));
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{Gameplay.Initialized:true} hero}
            ||!LocalEntryRules.Owns(account,context.SessionId)||!LocalOzmaCompound.AtAltar(hero,context.Snapshot.Get<LocalChannelState>())
            ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||context.Snapshot.Get<LocalRaidState>() is {Key:not 0}||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)
            return Reject("Scene");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);
            var plan=LocalOzmaCompound.Plan(account,before,request,catalog);
            var write=await store.PrepareGameplayChangeAsync(account,before,plan.Hero,plan.Assets,token);
            try{return new("LocalOzmaCompound",Prepared:new LocalGameplayPrepared(write,account,before,plan.Hero,plan.Assets,
                (committed,assets)=>new(LocalGameplayStatus.Accepted,committed,assets,Remaining:plan.Result,Apply:true)));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Lease");}
        catch(LocalEntryPersistenceException){return Reject("Persistence");}
        catch(InvalidDataException e){return Reject(e.Message);}
    }
}
