using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public enum LocalGmItemAction { Upgrade, Delete, Clear, Options, Manage }
public sealed record LocalGmItemTarget(byte List,ushort Slot,uint Template,Guid InstanceId);
public sealed record LocalGmEquipmentOptions(byte Option,uint Material,ushort Grades,ImmutableArray<uint> KnownMaterials);
public sealed record LocalGmItemCommand(string Account,ushort Character,Guid OperationId,long Revision,
    LocalGmItemAction Action,ImmutableArray<LocalGmItemTarget> Items,byte Upgrade=0,byte Forge=0,
    LocalGmEquipmentOptions? Options=null) : SessionCommand,ILocalGmTarget
{
    [JsonIgnore] public string Key=>$"gm-items:{OperationId:N}";
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public LocalGmInventoryEdit? Edit {get;init;}
    [JsonIgnore] public Action<System.Data.Common.DbConnection,System.Data.Common.DbTransaction>? SavePrevious {get;init;}
}

public static class LocalGmItemRules
{
    private static string Input(LocalGmItemCommand op)=>JsonSerializer.Serialize(new {Version="WebItems/v1",Intent=op});

    private static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalGmItemCommand op,
        out LocalCharacter character)
    {
        if(!before.Current(account)||op.Account!=account.Account||op.Character!=before.CharacterId
            ||account.Selected is not {Gameplay.Initialized:true})throw new LocalEntryLeaseException();
        if(op.Revision!=before.Revision)throw new InvalidDataException("gm_revision_changed");
        character=account.Selected;
        if(op.Action==LocalGmItemAction.Manage)
        {
            var managed=LocalGmInventory.Plan(account,before,op,out character);
            if(ReferenceEquals(managed,before))return before;
            var stamp=new LocalRewardReceipt(op.Key,Input(op),op.Action.ToString());
            return managed with {Receipts=before.Receipts.Add(op.Key,stamp)};
        }
        if(op.OperationId==Guid.Empty||op.Items.IsDefaultOrEmpty||op.Items.Length>500
            ||op.Action!=LocalGmItemAction.Clear&&op.Items.Length!=1||!Enum.IsDefined(op.Action)
            ||op.Action!=LocalGmItemAction.Upgrade&&(op.Upgrade!=0||op.Forge!=0)
            ||(op.Action==LocalGmItemAction.Options)!=(op.Options!=null))
            throw new InvalidDataException("请重新选择要操作的物品，单次最多 500 格。");
        var rows=LocalItemRules.All(before).ToDictionary(r=>r.InstanceId);
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        var seen=new HashSet<Guid>();
        foreach(var item in op.Items)
        {
            if(item.InstanceId==Guid.Empty||!seen.Add(item.InstanceId)||!rows.TryGetValue(item.InstanceId,out var row)
                ||row.Location!=item.List||row.Slot!=item.Slot||row.Template.TemplateId!=item.Template
                ||item.Template==0||item.List==0&&item.Slot==0||LocalSharedMaterialRules.IsShared(row))
                throw new InvalidDataException("物品已移动、重复选择或属于共享栏，请刷新背包。");
            var a=row.Attributes;
            if(a.Locked||a.ExpiresAt is {} end&&end<=DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                throw new InvalidDataException("物品已锁定或已过期。");
            if(op.Action is LocalGmItemAction.Delete or LocalGmItemAction.Clear)
            {
                if(item.List!=0)throw new InvalidDataException("只能清理普通背包中的物品。");
                debits.Add(new(row.InstanceId,row.Count,row));
                continue;
            }
            if(item.List is not (0 or 3)||row.Template.Kind==LocalItemKind.Stackable||row.Count!=1)
                throw new InvalidDataException("请选择背包中或穿戴中的普通装备。");
            if(op.Options is {} opt)
            {
                if(opt.KnownMaterials.IsDefault||(opt.Material==0?opt.Grades!=0:!opt.KnownMaterials.Contains(opt.Material)))
                    throw new InvalidDataException("残香材料与词条不匹配。");
                if(a.PendingChangeAbility!=0)throw new InvalidDataException("装备有待确认的遴选。");
                if(a.FusionGrades>ushort.MaxValue||a.Amalgamation!=0&&!opt.KnownMaterials.Contains(a.Amalgamation))
                    throw new InvalidDataException("现有残香或词条无法无损修改。");
                rows[item.InstanceId]=row with {Attributes=a with
                    {ChangeAbility=opt.Option,Amalgamation=opt.Material,FusionGrades=opt.Grades,
                     FusionSource=opt.Material==a.Amalgamation?a.FusionSource:null}};
                continue;
            }
            if(op.Upgrade>31||op.Forge>8||row.Template.Kind!=LocalItemKind.Weapon&&op.Forge!=0
                ||a.AmplificationType!=0||a.AmplificationValue!=0||a.InitialAmplification||row.Raw119.Length!=119
                ||row.Raw119[10]!=a.Reinforcement||row.Raw119[0x57]!=a.Forge||row.Raw119[19]!=0)
                throw new InvalidDataException("强化范围为 0–31，武器锻造范围为 0–8，增幅或属性异常的装备不能直接修改。");
            if(op.Upgrade==a.Reinforcement&&op.Forge==a.Forge)return before;
            rows[item.InstanceId]=row with {Attributes=a with {Reinforcement=op.Upgrade,Forge=op.Forge},
                Raw119=row.Raw119.SetItem(10,op.Upgrade).SetItem(0x57,op.Forge)};
        }
        var next=debits.Count!=0?LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new())
            :LocalItemRules.WithItems(before,rows.Values);
        var receipt=new LocalRewardReceipt(op.Key,Input(op),op.Action.ToString());
        return next with {Receipts=before.Receipts.Add(op.Key,receipt)};
    }

    public static void Validate(LocalGmWebTarget? target,LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalGmItemCommand op,LocalCharacter proposed)
    {
        if(target!=null&&(target.Owner!=account.OwnerGuid||target.Character!=op.Character)
            ||before.Receipts.ContainsKey(op.Key))throw new LocalEntryLeaseException();
        var expected=Plan(account,before,op,out var character);
        if(!LocalSpecialAssetsRules.SameState(character.Gameplay.SpecialAssets,proposed.Gameplay.SpecialAssets))
            throw new InvalidDataException("时装或宠物变动与请求不一致。");
        if(ReferenceEquals(expected,before)||expected.Revision!=next.Revision||expected.LastMove!=next.LastMove
            ||!LocalItemRules.SameAssets(expected,next))throw new InvalidDataException("物品变动与请求不一致。");
    }

    internal static ValueTask<CommandEffect> OnlineAsync(ILocalAssetsStore store,LocalGmPolicy policy,
        LocalGmItemCommand op,CommandContext context,CancellationToken token)
        =>OnlineAsync(store,policy,op.Account,op.Character,context,
            (storage,account,assets)=>ExecuteAsync(storage,null,account,assets,op,token),token);

    // 在角色自己的会话里按最新资产执行，场景不决定物品归属。
    internal static async ValueTask<CommandEffect> OnlineAsync(ILocalAssetsStore store,LocalGmPolicy policy,string name,ushort character,
        CommandContext context,Func<ILocalGmWebValueStore,LocalAccountSnapshot,LocalAssetsSnapshot,ValueTask<CommandEffect>> run,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(LocalGmStatus status,string reason)=>new("LocalGmItems",new LocalGmOutcome(status,account,null,Reason:reason));
        if(!policy.CanUse(LocalAccountSnapshot.LocalAccount))return Reject(LocalGmStatus.Forbidden,"当前账号未获 GM 权限。");
        if(!LocalEntryRules.Owns(account,context.SessionId,name)||account.Selected?.Id!=character)
            return Reject(LocalGmStatus.LeaseLost,"角色已切换，请刷新后重试。");
        if(!LocalGmLiveAccess.Ready(context.Snapshot,account)||store is not ILocalGmWebValueStore storage)
            return Reject(LocalGmStatus.Rejected,"角色尚未完成初始化，请稍后刷新。");
        try
        {
            var assets=await store.ReadAssetsAsync(account,token);
            return await run(storage,account,assets);
        }
        catch(LocalEntryLeaseException){return Reject(LocalGmStatus.LeaseLost,"角色状态已变化，请刷新后重试。");}
        catch(LocalEntryPersistenceException ex){return Reject(LocalGmStatus.PersistenceFailure,ex.Phase);}
    }

    internal static async ValueTask<CommandEffect> ExecuteAsync(ILocalGmWebValueStore store,LocalGmWebTarget? target,
        LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalGmItemCommand op,CancellationToken token)
    {
        CommandEffect Result(LocalGmStatus status,string? reason=null)=>new("LocalGmItems",new LocalGmOutcome(status,account,assets,Reason:reason));
        try
        {
            LocalAssetsRules.Validate(assets,account);
            if(assets.Receipts.TryGetValue(op.Key,out var prior))
            {
                if(prior.Key!=op.Key||prior.Input!=Input(op)||prior.Result!=op.Action.ToString()
                    ||prior.Revision!=op.Revision+1||prior.Revision>assets.Revision)
                    return Result(LocalGmStatus.Rejected,"同一个请求编号不能用于其他物品操作。");
                return Result(LocalGmStatus.Replay);
            }
            var next=Plan(account,assets,op,out var character);
            if(ReferenceEquals(next,assets))return Result(LocalGmStatus.Unchanged);
            var write=await store.PrepareWebItemsAsync(target,account,assets,character,next,op,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,character,next);
                var success=new CommandEffect("LocalGmItems",new LocalGmOutcome(LocalGmStatus.Granted,
                    write.ProposedAccount,write.ProposedAssets,Apply:target==null));
                return new("LocalGmItems",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalGmStatus.PersistenceFailure)));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException error){return Result(LocalGmStatus.Rejected,error.Message);}
    }
}
