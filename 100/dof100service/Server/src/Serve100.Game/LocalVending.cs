using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalVendingPrize(uint Item,uint Count,int Weight,bool Broadcast,LocalItemTemplate? Template);
public sealed record LocalVendingMachine(uint Npc,uint Group,LocalItemTemplate Coin,uint Cost,ImmutableArray<LocalVendingPrize> Prizes)
{
    public int Weight {get;}=Prizes.Sum(x=>x.Weight);
    public LocalVendingPrize Pick(int roll)
    {
        if(roll>=0)
            foreach(var prize in Prizes)
            {
                if(roll<prize.Weight)return prize;
                roll-=prize.Weight;
            }
        throw new InvalidDataException("售货机抽取结果超出奖池。");
    }
}
public sealed record LocalVendingCommand(ushort Sequence,uint Machine,ushort Slot):SessionCommand;
public sealed record LocalVendingReplay(Guid Owner,long Epoch,ushort Character,ImmutableArray<ushort> Recent):IModuleState;
public enum LocalVendingStatus { Granted,Replay,Rejected,PersistenceFailure,LeaseLost }
public sealed record LocalVendingOutcome(LocalVendingStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    string? Reason=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public LocalVendingReplay? Replay {get;init;}
    public LocalVendingPrize? Prize {get;init;}
    public uint Left {get;init;}
    public ImmutableArray<LocalItemAsset> Changed {get;init;}=[];
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalVendingStatus.Granted?[Account,Assets!,Replay!]:[];
}

public static class LocalVendingRules
{
    public static (LocalAssetsSnapshot Assets,LocalVendingPrize Prize,uint Left) Plan(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalVendingCommand request,LocalVendingMachine machine,ILocalTownRoutes towns,
        DateTimeOffset now,Func<int,int> draw)
    {
        LocalAssetsRules.Validate(before,account);
        if(!before.Current(account))throw new LocalEntryLeaseException();
        LocalEquipmentCraftRules.RequireTown(account);
        if(!towns.HasQuestNpc(account.Selected!,machine.Npc))
            throw new InvalidDataException("当前区域没有这台售货机。");
        if(account.Premium.BlackDiamondExpiresAt<=now.ToUnixTimeSeconds())
            throw new InvalidDataException("只有黑钻会员才能使用黑钻售货机。");
        var coin=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.Slot);
        if(coin is null||!LocalItemRules.SameBoxSourceTemplate(coin.Template,machine.Coin)
            ||!LocalItemQuickSlots.OpenInventory(coin,before)||!LocalItemRules.OrdinaryNew(coin)||coin.Attributes.Locked
            ||coin.Attributes.ExpiresAt is {} expiry&&expiry<=now.ToUnixTimeSeconds()||coin.Count<machine.Cost)
            throw new InvalidDataException("请在指定的背包格准备有效且未锁定的对应硬币。");
        var prize=machine.Pick(draw(machine.Weight));
        // 复活币为原生钱包余额。道具按同一次投点生成一次实例及期限，扣币、入包由一次写事务提交。
        var next=LocalAssetMutations.PlanChange(account,before,[new(coin.InstanceId,machine.Cost,coin)],
            prize.Template is {} item?[LocalGiftBoxRules.Grant(item,prize.Count,now)]:[],
            prize.Item==1?new(Coin:prize.Count):new());
        return (next,prize,coin.Count-machine.Cost);
    }
}

public sealed class LocalVendingExecutor(ILocalAssetsStore store,Func<uint,LocalVendingMachine?> find,
    ILocalTownRoutes towns,ICommandExecutor inner,Func<int,int>? draw=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalVendingCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        LocalAssetsSnapshot? before=null;
        CommandEffect Reject(LocalVendingStatus status,string? reason=null)=>new("LocalVending",new LocalVendingOutcome(status,account,before,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalVendingStatus.LeaseLost);
        if(account.Selected is not {} actor||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true
            ||context.Snapshot.Get<LocalDungeonState>() is {} run&&run.Current(account)&&run.Phase is not (LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting)
            ||find(request.Machine) is not {} machine)
            return Reject(LocalVendingStatus.Rejected,"当前无法使用这台售货机。");
        try
        {
            before=await store.ReadAssetsAsync(account,token);
            var history=context.Snapshot.Get<LocalVendingReplay>();
            ImmutableArray<ushort> recent=history?.Owner==account.OwnerGuid&&history.Epoch==account.Epoch
                &&history.Character==actor.Id?history.Recent:[];
            // 同一硬币栈可连续投币。沿用冒险团消费窗口，防止中间又成功投币后才收到的迟到重报。
            if(recent.Contains(request.Sequence))return Reject(LocalVendingStatus.Replay);
            if(recent.Length>=16)recent=recent.RemoveAt(0);
            var plan=LocalVendingRules.Plan(account,before,request,machine,towns,DateTimeOffset.UtcNow,
                draw??System.Security.Cryptography.RandomNumberGenerator.GetInt32);
            var write=await store.PrepareGameplayChangeAsync(account,before,actor,plan.Assets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,actor,plan.Assets);
                var rows=write.ProposedAssets;
                var prior=LocalItemRules.All(before).ToDictionary(x=>x.InstanceId,x=>x.Count);
                var changes=LocalItemRules.All(rows).Where(x=>x.Location==0&&x.Template.TemplateId==plan.Prize.Item
                    &&x.Count>prior.GetValueOrDefault(x.InstanceId)).OrderBy(x=>x.Slot).ToImmutableArray();
                long gained=plan.Prize.Item==1?rows.Coin-before.Coin:changes.Sum(x=>(long)x.Count-prior.GetValueOrDefault(x.InstanceId));
                if(gained!=plan.Prize.Count)throw new InvalidDataException("售货机奖品入包数量不一致。");
                var granted=new LocalVendingOutcome(LocalVendingStatus.Granted,write.ProposedAccount,rows)
                {
                    Replay=new(account.OwnerGuid,account.Epoch,actor.Id,recent.Add(request.Sequence)),Prize=plan.Prize,Left=plan.Left,Changed=changes
                };
                return new("LocalVending",Prepared:new LocalDungeonPreparedEffect(write,new("LocalVending",granted),
                    Reject(LocalVendingStatus.PersistenceFailure,"售货机结算失败，硬币已保留。")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalVendingStatus.LeaseLost);}
        catch(LocalEntryPersistenceException){return Reject(LocalVendingStatus.PersistenceFailure,"售货机保存失败，硬币已保留。");}
        catch(InvalidDataException ex){return Reject(LocalVendingStatus.Rejected,LocalGiftBoxRules.PlayerMessage(ex)??ex.Message);}
    }
}
