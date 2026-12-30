using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalMiningState
{
    // event/universal/aiolitemining.evt, in the order consumed by N1983.
    public const uint Coin=490023733;
    public static readonly int[] Targets=[1,1,3,3,1,3,5,7,9,18,42,72,108,150,198,252,312,378,450,1,4,9,16,25,36,49,64,81,100];
    public int Version {get;set;}
    public int TotalOre {get;set;}=2000;
    public int FurnaceCount {get;set;}
    public int[] FactoryLevels {get;set;}=new int[10];
    public byte[][] UnitLevels {get;set;}=Enumerable.Range(0,10).Select(_=>new byte[35]).ToArray();
    public int[] Progress {get;set;}=new int[Targets.Length];
    public bool[] Claimed {get;set;}=new bool[Targets.Length];
    public int Day {get;set;}
    public long LastSettled {get;set;}
    public double Stored {get;set;}
    public void Settle(DateTimeOffset now)
    {
        // 已结算过的时间段不能再次产矿，也不能因跨 06:00 回拨重开每日任务与熔炉额度。
        long seconds=now.ToUnixTimeSeconds();
        if(seconds<LastSettled)return;
        int day=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).Date).DayNumber;
        bool newDay=day>Day;
        if(newDay)
        {
            Day=day;FurnaceCount=0;
            Array.Clear(Progress,0,4);Array.Clear(Claimed,0,4);
        }
        // The login snapshot starts the first mine even when opening the tray
        // sends no action 1. Its daily start mission is already complete.
        Progress[0]=1;
        SettleAreas(seconds,newDay);
        LastSettled=seconds;
    }
    public (uint Template,uint Count)[] Apply(LocalMiningCommand command)
    {
        int index=command.Area;
        switch(command.Kind)
        {
            case 1:
                Progress[0]=1;break;
            case 2:
                TotalOre=checked(TotalOre+CollectOre(index));
                Progress[2]=Math.Min(Targets[2],Progress[2]+1);
                break;
            case 3 or 4:
                if(!LocalMiningUpgrades.TryUpgrade(this,command.Kind,index,command.Value))
                    throw new InvalidDataException("矿石不足或已达到当前矿区升级上限");
                int first=command.Kind==3?19:9;
                for(int i=first;i<first+10;i++)Progress[i]=Math.Min(Targets[i],Progress[i]+1);
                break;
            case 5:
                UnlockArea(index);
                for(int i=4;i<9;i++)Progress[i]=Math.Min(Targets[i],UnlockedAreas-1);
                break;
            case 6:
                BuyBuff(index,command.Value);
                Progress[1]=1;
                break;
            case 8:
                // Settle already advanced each mine using server time.
                break;
            case 9:
                var reward=ClaimSpecial(index);
                Progress[3]=Math.Min(Targets[3],Progress[3]+1);
                return [reward];
            case 10:
                return CollectAll();
            case 11:
                uint item=LocalMiningFurnace.Draw(this);
                if(item==0)throw new InvalidDataException("熔炉矿石不足或已达到今日次数上限");
                return [(item,1)];
            // The task panel sends action 7 with the PVF mission index, even
            // when it sorts completed missions first.
            case 7 when (uint)index<Targets.Length:
                if(Claimed[index]||Progress[index]<Targets[index])
                    throw new InvalidDataException("矿区任务尚未完成或奖励已经领取");
                Claimed[index]=true;
                return [(Coin,index switch {0 or 1 or 2=>10u,3=>20u,_=>50u})];
            default:throw new InvalidDataException("不支持的矿区操作");
        }
        return [];
    }
}

public sealed record LocalMiningCommand(uint Kind,int Area=0,int Value=0):SessionCommand;
public sealed record LocalEventItemAction(uint Event,uint Kind,uint Value,string ResourceHash,bool TownUse)
{
    public int MiningAmount=>this is {Event:4170,Kind:1,Value:>0 and <=int.MaxValue,TownUse:true}?(int)Value:0;
}
public interface ILocalEventItemCatalog
{
    LocalEventItemAction? EventAction(uint template);
}
public sealed record LocalMiningCarbonCommand(ushort Sequence,ushort Slot,Guid InstanceId,uint Template):SessionCommand;
public sealed record LocalMiningCarbonReplay(Guid Owner,long Epoch,int Character,LocalMiningCarbonCommand Request,
    long Revision,long AccountRevision):IModuleState;
public sealed record LocalMiningOutcome(bool Accepted,LocalMiningState State,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets=null,uint Reward=0,uint Quantity=0,string? Reason=null):IModuleOutcome
{
    public string Status=>Accepted?"MiningUpdated":"MiningRejected";
    public LocalMiningCarbonReplay? CarbonReplay {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>!Accepted||Assets is null?[]:
        CarbonReplay is null?[Account,Assets]:[Account,Assets,CarbonReplay];
}
public interface ILocalMiningStore
{
    Task<LocalMiningState> ReadMiningAsync(LocalAccountSnapshot account,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareMiningAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot after,LocalMiningState state,CancellationToken token);
}
public sealed class LocalMiningExecutor(ILocalMiningStore store,ILocalAssetsStore inventory,ILocalItemTemplates items,
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var carbon=command as LocalMiningCarbonCommand;
        var request=command as LocalMiningCommand;
        if(request is null&&carbon is null)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason)=>new("LocalMining",new LocalMiningOutcome(false,new(),account,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is not {} actor)return Reject("未选择角色");
        try
        {
            var state=await store.ReadMiningAsync(account,token);
            var now=clock?.Invoke()??DateTimeOffset.UtcNow;
            state.Settle(now);
            if(request?.Kind==0)return new("LocalMining",new LocalMiningOutcome(true,state,account));
            if(account.Phase!=LocalEntryPhase.TownReady)return Reject("请在城镇操作");
            (uint Template,uint Count)[] rewards=request is null?[]:state.Apply(request);
            var (reward,quantity)=rewards.FirstOrDefault();
            var before=await inventory.ReadAssetsAsync(account,token);
            var after=before;
            if(carbon is not null)
            {
                if(context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
                    ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true)
                    return Reject("请在城镇使用兰迪晶炭");
                if(context.Snapshot.Get<LocalMiningCarbonReplay>() is {} last
                    &&last.Owner==account.OwnerGuid&&last.Epoch==account.Epoch&&last.Character==actor.Id
                    &&last.Request==carbon&&last.Revision==before.Revision&&last.AccountRevision==before.AccountRevision)
                    return Reject("兰迪晶炭已使用");
                var source=LocalItemRules.All(before).SingleOrDefault(i=>i.Location==0&&i.Slot==carbon.Slot);
                var action=(items as ILocalEventItemCatalog)?.EventAction(carbon.Template);
                int amount=action?.MiningAmount??0;
                if(source is null||source.InstanceId!=carbon.InstanceId||source.Template.TemplateId!=carbon.Template
                    ||amount==0||source.Template.ResourceHash!=action!.ResourceHash
                    ||source.Template.Kind!=LocalItemKind.Stackable||source.Attributes.Locked||source.Count==0
                    ||!LocalItemQuickSlots.OpenInventory(source,before)||actor.Level<source.Template.MinimumLevel
                    ||actor.Job>=16||(source.Template.UsableJobs&(1<<actor.Job))==0
                    ||source.Attributes.ExpiresAt is {} expiry&&expiry<=now.ToUnixTimeSeconds()
                    ||source.Template.ResourceExpiration is {} deadline&&deadline<=now.ToUnixTimeSeconds())
                    return Reject("兰迪晶炭不存在、已锁定、已过期或无法使用");
                if(state.TotalOre>int.MaxValue-amount)return Reject("晶炭余额超出上限");
                after=LocalAssetsRules.Consume(account,before,new LocalAssetDebit(source.InstanceId,1,source));
                state.TotalOre+=amount;
            }
            else if(rewards.Length!=0)
                after=LocalAssetsRules.PlanGrant(account,before,rewards.Select(row=>LocalGiftBoxRules.Grant(
                    items.Get(row.Template)??throw new InvalidDataException($"未加载矿区奖励 {row.Template}"),row.Count,now)).ToArray());
            var write=await store.PrepareMiningAsync(account,before,after,state,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,actor,after);
                var success=new CommandEffect("LocalMining",new LocalMiningOutcome(true,state,write.ProposedAccount,write.ProposedAssets,reward,quantity)
                {
                    CarbonReplay=carbon is null?null:new(account.OwnerGuid,account.Epoch,actor.Id,carbon,
                        write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision)
                });
                return new("LocalMining",Prepared:new LocalDungeonPreparedEffect(write,success,Reject("采矿操作保存失败")));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException ex){return Reject(ex.Message);}
        catch(LocalEntryPersistenceException ex){return Reject(ex.Phase);}
        catch(LocalEntryLeaseException){return Reject("角色已切换");}
    }
}
