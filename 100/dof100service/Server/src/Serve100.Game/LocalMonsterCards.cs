using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalMonsterCard(byte Rarity,byte MaxStage,bool Guaranteed,bool CanBind,bool AllowsLower);
public interface ILocalMonsterCardCatalog
{
    LocalMonsterCard? Card(uint id);
    int UpgradeChance(byte rarity,int count);
}

public sealed record LocalMonsterCardCommand(ushort Sequence,ushort Source,ImmutableArray<ushort> Picks):SessionCommand
{
    public bool Bind {get;init;}
}
public sealed record LocalMonsterCardReplay(Guid Owner,long Epoch,ushort Character,ImmutableArray<uint> Recent):IModuleState;
public sealed record LocalMonsterCardPlan(LocalAssetsSnapshot Assets,bool Success,uint Card,byte Stage,ushort Slot);
public enum LocalMonsterCardStatus { Applied,Rejected,Replay,PersistenceFailure,LeaseLost }
public sealed record LocalMonsterCardOutcome(LocalMonsterCardStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,string? Reason=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public LocalMonsterCardPlan? Plan {get;init;}
    public LocalMonsterCardReplay? Replay {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Plan==null?[]:[Account,Assets!,Replay!];
}

public static partial class LocalMonsterCardRules
{
    public const string MaxStageReason="目标卡片无法继续升级。";
    // 附魔等级沿用原生 native_item_growth 和物品核心 18；分离后每格一张，不能再与同级卡合并。
    public static bool RankedNew(LocalItemAsset row)=>row.Template is {Kind:LocalItemKind.Stackable,StackLimit:1,EnchantStageLimit:>0}
        &&row.Count==1&&row.Attributes.EnchantUpgradeCount is >0 and var stage&&stage<=row.Template.EnchantStageLimit
        &&row.Raw119.Length==119&&row.Raw119[18]==stage&&Plain(row);
    private static bool Plain(LocalItemAsset row)=>LocalItemRules.PlainCore(row with
        {Attributes=row.Attributes with {EnchantUpgradeCount=0},Raw119=row.Raw119.SetItem(18,0)});
    internal static LocalAssetGrant RankedGrant(LocalAssetGrant grant,byte stage,byte limit)
    {
        if(stage==0||stage>limit||grant.Count!=1||grant.Template.Kind!=LocalItemKind.Stackable)
            throw new InvalidDataException("卡片或宝珠等级无效。");
        return grant with {Template=grant.Template with {StackLimit=1,EnchantStageLimit=limit},
            Attributes=grant.Attributes with {EnchantUpgradeCount=stage},Raw119=grant.Raw119.SetItem(18,stage)};
    }
    public static LocalMonsterCardPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalMonsterCardCommand request,ILocalMonsterCardCatalog catalog,Func<int,int> draw)
    {
        LocalAssetsRules.Validate(before,account);
        if(!before.Current(account))throw new LocalEntryLeaseException();
        LocalEquipmentCraftRules.RequireTown(account);
        if(request.Picks.IsDefaultOrEmpty||(request.Bind?request.Picks.Length is <2 or >5:request.Picks.Length>3))
            throw new InvalidDataException("卡片材料数量不符。");
        var bag=before.Items.Where(x=>x.Location==0).ToDictionary(x=>x.Slot);
        (LocalItemAsset,LocalMonsterCard) Read(ushort slot)
        {
            if(!bag.TryGetValue(slot,out var row)||row.Template.Kind!=LocalItemKind.Stackable
                ||!LocalItemQuickSlots.OpenInventory(row,before)||!LocalEquipmentCraftRules.Available(row)
                ||catalog.Card(row.Template.TemplateId) is not {} rule||row.Raw119[18]!=row.Attributes.EnchantUpgradeCount
                ||row.Raw119[18]>rule.MaxStage||row.Raw119[18]>0&&row.Count!=1||!Plain(row))
                throw new InvalidDataException("请使用背包内有效且未锁定的怪物卡片。");
            return (row,rule);
        }
        if(request.Bind)return Bind(account,before,request,catalog,draw,bag.GetValueOrDefault(request.Source),Read);
        var (source,target)=Read(request.Source);
        byte previous=source.Attributes.EnchantUpgradeCount;
        if(previous>=target.MaxStage||target.Guaranteed)throw new InvalidDataException(MaxStageReason);
        var debits=new List<LocalAssetDebit>();
        bool guaranteed=false;
        // 同格连选有效，升级目标另留一张，扣除时按实例合并。
        foreach(var group in request.Picks.GroupBy(x=>x))
        {
            var (row,material)=Read(group.Key);
            uint quantity=(uint)group.Count();
            bool suitable=material.Rarity==target.Rarity||material.Guaranteed&&material.AllowsLower&&material.Rarity>target.Rarity;
            if(row.Count<quantity+(row==source?1u:0u)||!suitable||material.Guaranteed&&request.Picks.Length!=1)
                throw new InvalidDataException("请检查同品级材料张数，升级专用卡需单独使用。");
            guaranteed|=material.Guaranteed;
            debits.Add(new(row.InstanceId,quantity,row));
        }
        int chance=guaranteed?100:catalog.UpgradeChance(target.Rarity,request.Picks.Length);
        if(chance is <1 or >100)throw new InvalidDataException("当前品级不支持该材料数量。");
        var failure=LocalAssetMutations.PlanChange(account,before,debits.ToImmutableArray(),[],new());
        int sourceIndex=debits.FindIndex(d=>d.InstanceId==source.InstanceId);
        if(sourceIndex<0)debits.Add(new(source.InstanceId,1,source));
        else debits[sourceIndex]=debits[sourceIndex] with {Count=debits[sourceIndex].Count+1};
        byte stage=(byte)(previous+1);
        var grant=RankedGrant(new(source.Template,1,source.Attributes,source.Raw119,source.Detail),stage,target.MaxStage);
        // 先验证成功路径也能容纳分离出来的单张卡片，避免满包只扣失败投料。
        LocalAssetsSnapshot success;
        var remaining=failure.Items.Single(x=>x.InstanceId==source.InstanceId);
        if(remaining.Count==1)
        {
            // 目标原格可直接承接。目标在快捷栏时也不需要额外腾出副职业栏位置。
            var moved=remaining with {InstanceId=Guid.Empty,Template=grant.Template,Attributes=grant.Attributes,Raw119=grant.Raw119};
            LocalItemRules.Validate(moved,before,pending:true);
            if(!LocalItemRules.SupportedNew(moved))throw new InvalidDataException("升级卡片属性无效。");
            success=failure with {Items=failure.Items.Replace(remaining,moved)};
            LocalAssetCarryingRules.ValidateTransition(account,before,success);
        }
        else success=LocalAssetMutations.PlanChange(account,before,debits.ToImmutableArray(),[grant],new());
        var result=success.Items.Single(x=>x.InstanceId==Guid.Empty);
        bool won=chance==100||draw(100)<chance;
        return new(won?success:failure,won,source.Template.TemplateId,won?stage:previous,won?result.Slot:source.Slot);
    }
}

public sealed class LocalMonsterCardExecutor(ILocalAssetsStore store,ILocalMonsterCardCatalog catalog,ICommandExecutor inner,
    Func<int,int>? draw=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalMonsterCardCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        LocalAssetsSnapshot? before=null;
        CommandEffect Reject(LocalMonsterCardStatus status,string? reason=null)=>new("LocalMonsterCard",
            new LocalMonsterCardOutcome(status,account,before,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalMonsterCardStatus.LeaseLost);
        if(account.Selected is not {} actor||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||context.Snapshot.Get<LocalDungeonState>() is {} run&&run.Current(account)&&run.Phase is not (LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting))
            return Reject(LocalMonsterCardStatus.Rejected);
        try
        {
            before=await store.ReadAssetsAsync(account,token);
            var history=context.Snapshot.Get<LocalMonsterCardReplay>();
            ImmutableArray<uint> recent=history?.Owner==account.OwnerGuid&&history.Epoch==account.Epoch&&history.Character==actor.Id?history.Recent:[];
            uint key=request.Sequence|(request.Bind?0x10000u:0u);
            if(recent.Contains(key))return Reject(LocalMonsterCardStatus.Replay);
            if(recent.Length>=16)recent=recent.RemoveAt(0);
            var plan=LocalMonsterCardRules.Plan(account,before,request,catalog,draw??System.Security.Cryptography.RandomNumberGenerator.GetInt32);
            var write=await store.PrepareGameplayChangeAsync(account,before,actor,plan.Assets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,actor,plan.Assets);
                var result=new LocalMonsterCardOutcome(LocalMonsterCardStatus.Applied,write.ProposedAccount,write.ProposedAssets)
                {
                    Plan=plan with {Assets=write.ProposedAssets},
                    Replay=new(account.OwnerGuid,account.Epoch,actor.Id,recent.Add(key))
                };
                return new("LocalMonsterCard",Prepared:new LocalDungeonPreparedEffect(write,new("LocalMonsterCard",result),
                    Reject(LocalMonsterCardStatus.PersistenceFailure)));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalMonsterCardStatus.LeaseLost);}
        catch(LocalEntryPersistenceException){return Reject(LocalMonsterCardStatus.PersistenceFailure);}
        catch(InvalidDataException ex){return Reject(LocalMonsterCardStatus.Rejected,LocalGiftBoxRules.PlayerMessage(ex)??ex.Message);}
    }
}
