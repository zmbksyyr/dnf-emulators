using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalSewingCommand(ushort Sequence,byte Action,ushort Source,ushort Thread):SessionCommand;
public sealed record LocalSewingPrize(uint Id,int Weight,bool Broadcast);
public sealed record LocalSewingGroup(bool Avatar,int Weight,ImmutableArray<LocalSewingPrize> Items);
public interface ILocalSewingCatalog
{
    ImmutableArray<LocalSewingGroup> Groups {get;}
    LocalItemTemplate Box(uint id);
    LocalGiftSpecialProduct Avatar(uint id);
}
public sealed record LocalSewingOutcome(string Status,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalItemAsset? Box=null,LocalSpecialAsset? Avatar=null,bool Broadcast=false,string? Reason=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Status=="Opened"?[Account,Assets!]:[];
}

public static class LocalSewingRules
{
    public const uint Machine=490708342,Thread=490708343;
    public static string Key(LocalAccountSnapshot account,LocalSewingCommand request)=>
        $"event:427:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{request.Sequence}";

    // 典藏 1.7 CharStore.OpenSewing，手选时先扣所选线团，再按格号补齐。
    public static (LocalCharacter Character,LocalAssetsSnapshot Assets,LocalSewingPrize Prize,bool Avatar) Plan(
        LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalSewingCommand request,ILocalSewingCatalog catalog,
        DateTimeOffset now,Func<int,int> draw)
    {
        LocalAssetsRules.Validate(before,account);
        LocalEquipmentCraftRules.RequireTown(account);
        var actor=account.Selected!;
        if(!LocalFestivalCalendar.Active(427,now.ToUnixTimeSeconds()))throw LocalUseItemRules.Refuse("奇迹缝纫机尚未开启。");
        if(request.Action is not (0 or 4)||request.Source==request.Thread||(request.Action==4)!=(request.Thread==ushort.MaxValue))
            throw LocalUseItemRules.Refuse("请重新选择线团。");
        bool Available(LocalItemAsset row)=>LocalItemQuickSlots.OpenInventory(row,before)&&LocalItemRules.OrdinaryNew(row)
            &&row.Count>0&&!(row.Attributes.ExpiresAt<=now.ToUnixTimeSeconds());
        var bag=before.Items.Where(r=>r.Location==0).ToArray();
        var machine=bag.SingleOrDefault(r=>r.Slot==request.Source);
        if(machine?.Template.TemplateId!=Machine||!Available(machine)||actor.Level<machine.Template.MinimumLevel)
            throw LocalUseItemRules.Refuse("请检查缝纫机的位置、锁定和使用期限。");
        var threads=bag.Where(r=>r.Template.TemplateId==Thread&&Available(r))
            .OrderByDescending(r=>r.Slot==request.Thread).ThenBy(r=>r.Slot).ToArray();
        if(request.Action==0&&threads.FirstOrDefault()?.Slot!=request.Thread)
            throw LocalUseItemRules.Refuse("选中的奇迹线团不可用。");
        var costs=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        costs.Add(new(machine.InstanceId,1,machine));
        uint remaining=2;
        foreach(var thread in threads)
        {
            uint count=Math.Min(remaining,thread.Count);
            costs.Add(new(thread.InstanceId,count,thread));
            remaining-=count;
            if(remaining==0)break;
        }
        if(remaining!=0)throw LocalUseItemRules.Refuse("需要两个有效且未上锁的奇迹线团。");
        var key=Key(account,request);
        if(before.Receipts.ContainsKey(key))throw LocalUseItemRules.Refuse("这次制作已经处理。");
        // 先检查两个奖品栏位，不能通过塞满某一栏改变实际中奖概率。
        var special=actor.Gameplay.SpecialAssets;
        if(special.Items.Count(x=>x.Location==1)>=120+special.AvatarExpansion)
            throw LocalUseItemRules.Refuse("请在装扮栏预留一个空位。");
        var debits=costs.ToImmutable();
        var occupied=bag.Where(x=>!debits.Any(d=>d.InstanceId==x.InstanceId&&d.Count==x.Count)).Select(x=>x.Slot).ToHashSet();
        var groups=catalog.Groups;
        if(!LocalItemQuickSlots.AcquisitionSlots(catalog.Box(groups.First(g=>!g.Avatar).Items[0].Id),before)
            .Any(slot=>!occupied.Contains((ushort)slot)))throw LocalUseItemRules.Refuse("请在消耗品栏预留一个空位。");
        int tier=draw(groups.Sum(g=>g.Weight));
        var group=groups.First(g=>(tier-=g.Weight)<0);
        int roll=draw(group.Items.Sum(r=>r.Weight));
        var prize=group.Items.First(r=>(roll-=r.Weight)<0);
        var character=LocalTitleItemEvents.Used(actor,Machine,1);
        ImmutableArray<LocalAssetGrant> grants=[];
        if(group.Avatar)
        {
            var product=catalog.Avatar(prize.Id);
            var grant=LocalGiftSpecialRewards.Create(product,LocalGiftSpecialRewards.DefaultAbility(product),now);
            character=character with {Gameplay=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,[grant])};
        }
        else grants=[LocalGiftBoxRules.Grant(catalog.Box(prize.Id),1,now)];
        var receipt=new LocalRewardReceipt(key,$"{request.Action}:{request.Source}:{request.Thread}",prize.Id.ToString());
        var assets=LocalAssetsRules.PlanChange(account,before,debits,grants,new(),receipt,character);
        return (character,assets,prize,group.Avatar);
    }
}

public sealed class LocalSewingExecutor(ILocalAssetsStore store,ILocalSewingCatalog catalog,ICommandExecutor inner,
    Func<int,int>? draw=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalSewingCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Refuse(string reason,string status="Rejected")=>new("LocalSewing",new LocalSewingOutcome(status,account,null,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Refuse("角色已离线。","LeaseLost");
        if(account is not {Selected:not null,Phase:LocalEntryPhase.TownReady}
            ||context.Snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town}
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle} run&&run.Current(account))
            return Refuse("请回到普通城镇或赛丽亚房间。");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);
            if(before.Receipts.ContainsKey(LocalSewingRules.Key(account,request)))return Refuse("本次制作已完成，请查看背包。","Replay");
            var plan=LocalSewingRules.Plan(account,before,request,catalog,DateTimeOffset.UtcNow,draw??RandomNumberGenerator.GetInt32);
            var write=await store.PrepareGameplayChangeAsync(account,before,plan.Character,plan.Assets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,plan.Character,plan.Assets);
                var after=write.ProposedAssets;
                var next=write.ProposedAccount;
                var avatar=plan.Avatar?next.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Location==1&&x.Template.TemplateId==plan.Prize.Id
                    &&!account.Selected.Gameplay.SpecialAssets.Items.Any(old=>old.InstanceId==x.InstanceId)):null;
                var box=plan.Avatar?null:after.Items.Single(x=>x.Location==0&&x.Template.TemplateId==plan.Prize.Id
                    &&x.Count>(before.Items.SingleOrDefault(old=>old.InstanceId==x.InstanceId)?.Count??0));
                var success=new CommandEffect("LocalSewing",new LocalSewingOutcome("Opened",next,after,box,avatar,plan.Prize.Broadcast));
                return new("LocalSewing",Prepared:new LocalDungeonPreparedEffect(write,success,Refuse("保存失败，未扣材料。")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Refuse("角色已离线。","LeaseLost");}
        catch(LocalEntryPersistenceException){return Refuse("保存失败，未扣材料。");}
        catch(InvalidDataException ex){return Refuse(LocalGiftBoxRules.PlayerMessage(ex)??"请检查背包空位和活动道具。");}
    }
}
