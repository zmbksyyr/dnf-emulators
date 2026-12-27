using System.Collections.Immutable;
namespace Serve100.Game;

public sealed record LocalLotteryDefinition(LocalGiftBoxDefinition Gift,uint GoldCost=0)
{
    public bool ForbidScene8 {get;init;}
    public ImmutableDictionary<uint,byte> NoticeLevels {get;init;}=ImmutableDictionary<uint,byte>.Empty;
    public bool Announces(LocalItemAsset reward)=>NoticeLevels.TryGetValue(reward.Template.TemplateId,out var level)
        && reward.Attributes.Reinforcement>=level;
}
public sealed record LocalGoldPotEntry(ulong Weight,uint Gold);
public sealed record LocalGoldPotDefinition(uint TemplateId,string ResourceHash,ImmutableArray<LocalGoldPotEntry> Entries,ulong TotalWeight)
{
    public int NoticeThreshold {get;init;}
    public bool Announces(uint gold)=>NoticeThreshold>0&&gold>=NoticeThreshold;
}
public interface ILocalLotteryCatalog
{
    LocalLotteryDefinition? FindLottery(uint template);
    // Legacy upgradable0 gold pots (for example 7819) are a separate C27
    // result branch: zero item reward plus a wallet amount.
    LocalGoldPotDefinition? FindGoldPot(uint template)=>null;
}
public sealed record LocalLotteryOpenCommand(ushort Sequence,ushort SourceSlot,bool DoubleReward=false):SessionCommand;
public enum LocalLotteryStatus { Opened,Replay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalLotteryReplay(Guid Owner,long Epoch,int Character,LocalLotteryOpenCommand Request,long Revision,long AccountRevision):IModuleState;
public sealed record LocalLotteryOutcome(LocalLotteryStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalItemAsset? Reward=null,string? Reason=null,LocalLotteryReplay? Replay=null):IModuleOutcome
{
    public string Status=>Result.ToString();
    public uint GoldWon {get;init;}
    public uint GoldNoticeSource {get;init;}
    public uint EquipmentNoticeSource {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Result==LocalLotteryStatus.Opened&&Assets is not null&&Replay is not null?[Account,Assets,Replay]:[];
}
public static class LocalLotteryRules
{
    public static LocalGiftBoxPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalLotteryOpenCommand request,
        ILocalLotteryCatalog catalog,DateTimeOffset now,Func<ulong,ulong>? random=null)
    {
        LocalAssetsRules.Validate(before,account);if(!before.Current(account))throw new LocalEntryLeaseException();
        LocalEquipmentCraftRules.RequireTown(account);
        if(request.DoubleReward)throw new InvalidDataException("Double lottery requires its separate service1 owner");
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot)
            ??throw new InvalidDataException("Lottery source is absent");
        var definition=catalog.FindLottery(source.Template.TemplateId)??throw new InvalidDataException("Complete lottery resources are unavailable");
        var gift=definition.Gift;
        if(definition.GoldCost>int.MaxValue||before.Gold<definition.GoldCost)
            throw new InvalidDataException("Lottery use gold is invalid or insufficient");
        if(!gift.RandomUse||gift.RandomPools.IsDefaultOrEmpty||gift.RandomPools.Length!=1||gift.RandomPools[0].DrawCount!=1
            ||gift.Materials.IsDefault||gift.Materials.Length>1||gift.Usage is not null||gift.RandomPools[0].Entries.IsDefaultOrEmpty
            ||gift.RandomPools[0].Entries.Any(x=>x.Reward.Count!=1||x.Reward.Template is not {Kind:LocalItemKind.Weapon or LocalItemKind.Equipment}
                ||x.Reward.SpecialProduct is not null||x.Reward.Wallet is not null
                ||!x.Reward.Upgrades.IsEmpty||x.Reward.UnavailableReason is not null))
            throw new InvalidDataException("Lottery requires one complete ordinary equipment pool; unknown outcomes cannot be filtered");
        var plan=LocalGiftBoxRules.Plan(account,before,request.SourceSlot,[],gift,now,random:random);
        // Fee preflight precedes the draw; source/materials/reward/gold publish in the same prepared transaction.
        if(definition.GoldCost!=0)plan=plan with {Assets=plan.Assets with {Gold=checked(plan.Assets.Gold-definition.GoldCost)}};
        // Gift grants are intentionally pending (no persisted serial yet). The existing
        // prepared writer validates/materializes them before validating saved assets.
        return plan;
    }
    public static uint DrawGold(LocalGoldPotDefinition definition,Func<ulong,ulong>? random=null)
    {
        if(definition.Entries.IsDefaultOrEmpty||definition.TotalWeight==0)
            throw new InvalidDataException("Gold pot has no complete reward pool");
        ulong pick=random?.Invoke(definition.TotalWeight)??RandomBelow(definition.TotalWeight);
        if(pick>=definition.TotalWeight)throw new InvalidDataException("Gold pot random source returned an out-of-range draw");
        foreach(var entry in definition.Entries)
        {
            if(entry.Weight==0)throw new InvalidDataException("Gold pot has a zero-weight reward");
            if(pick<entry.Weight)return entry.Gold;
            pick-=entry.Weight;
        }
        throw new InvalidDataException("Gold pot draw has no result");
    }
    private static ulong RandomBelow(ulong upper)
    {
        ulong threshold=unchecked(0UL-upper)%upper;Span<byte> bytes=stackalloc byte[8];ulong value;
        do{System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
            value=System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes);}while(value<threshold);
        return value%upper;
    }
    public static LocalAssetsSnapshot PlanGold(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalLotteryOpenCommand request,
        LocalGoldPotDefinition definition,DateTimeOffset now,Func<ulong,ulong>? random=null)
    {
        LocalAssetsRules.Validate(before,account);if(!before.Current(account))throw new LocalEntryLeaseException();
        LocalEquipmentCraftRules.RequireTown(account);
        if(request.DoubleReward)throw new InvalidDataException("Double lottery requires its separate service1 owner");
        var character=account.Selected??throw new LocalEntryLeaseException();
        var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot)
            ??throw new InvalidDataException("Gold pot source is absent");
        if(source.Template.TemplateId!=definition.TemplateId)throw new InvalidDataException("Gold pot source identity changed");
        if(source.Count==0||source.Attributes.Locked||source.Attributes.ExpiresAt is {} expiry&&expiry<=now.ToUnixTimeSeconds())
            throw new InvalidDataException("Gold pot source is locked or expired");
        if(character.Level<source.Template.MinimumLevel||character.Job>15||(source.Template.UsableJobs&(1<<character.Job))==0)
            throw new InvalidDataException("Gold pot character qualification changed");
        uint gold=DrawGold(definition,random);
        if(gold==0)throw new InvalidDataException("Gold pot payout must be positive");
        var next=LocalAssetsRules.PlanChange(account,before,[new LocalAssetDebit(source.InstanceId,1,source)],[],new LocalWalletChange(Gold:gold));
        return next;
    }
}
public sealed class LocalLotteryExecutor(ILocalAssetsStore store,ILocalLotteryCatalog catalog,ICommandExecutor inner,
    Func<DateTimeOffset>? clock=null,Func<ulong,ulong>? random=null,ILocalTownRoutes? towns=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalLotteryOpenCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Reject(LocalLotteryStatus status,string? reason=null)=>new("LocalLottery",new LocalLotteryOutcome(status,account,assets,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject(LocalLotteryStatus.LeaseLost);
        if(context.Snapshot.Get<LocalTownRecovery>() is {} recovery&&recovery.Current(account)
            ||context.Snapshot.Get<LocalFateState>() is {} fate&&fate.Current(account)
            ||context.Snapshot.Get<LocalDungeonState>() is {} run&&run.Current(account)&&run.Phase is not (LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting))
            return Reject(LocalLotteryStatus.Rejected,"Lottery currently requires the ordinary town owner");
        try
        {
            assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            var source=LocalItemRules.All(assets).SingleOrDefault(x=>x.Location==0&&x.Slot==request.SourceSlot);
            LocalLotteryDefinition? lottery=null;
            LocalGoldPotDefinition? goldPot=null;
            if(source is not null)
            {
                lottery=catalog.FindLottery(source.Template.TemplateId);
                if(lottery is null)goldPot=catalog.FindGoldPot(source.Template.TemplateId);
            }
            if(lottery is {ForbidScene8:true})
                LocalNativeItemSceneRules.RequireOrdinaryTown(context,account,towns);
            if(context.Snapshot.Get<LocalLotteryReplay>() is {} old&&old.Owner==account.OwnerGuid&&old.Epoch==account.Epoch
                &&old.Character==account.Selected!.Id&&old.Request==request&&old.Revision==assets.Revision&&old.AccountRevision==assets.AccountRevision)
                return Reject(LocalLotteryStatus.Replay);
            if(goldPot is not null)
            {
                var nextAssets=LocalLotteryRules.PlanGold(account,assets,request,goldPot,(clock??(()=>DateTimeOffset.UtcNow))(),random);
                uint gold=checked((uint)(nextAssets.Gold-assets.Gold));
                var goldWrite=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,nextAssets,token);
                try
                {
                    LocalPreparedGameplayProof.Validate(goldWrite,account,assets,account.Selected!,nextAssets);
                    var next=goldWrite.ProposedAccount;var rows=goldWrite.ProposedAssets;
                    var goldSuccess=new CommandEffect("LocalLottery",new LocalLotteryOutcome(LocalLotteryStatus.Opened,next,rows,
                        Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,request,rows.Revision,rows.AccountRevision))
                        {GoldWon=gold,GoldNoticeSource=goldPot.Announces(gold)?goldPot.TemplateId:0});
                    return new("LocalLottery",Prepared:new LocalDungeonPreparedEffect(goldWrite,goldSuccess,Reject(LocalLotteryStatus.PersistenceFailure,"Commit rolled back")));
                }
                catch{goldWrite.Dispose();throw;}
            }
            var plan=LocalLotteryRules.Plan(account,assets,request,catalog,(clock??(()=>DateTimeOffset.UtcNow))(),random);
            var oldIds=LocalItemRules.All(assets).Select(x=>x.InstanceId).ToHashSet();
            var granted=LocalItemRules.All(plan.Assets).Where(x=>!oldIds.Contains(x.InstanceId)).ToArray();
            if(granted.Length!=1||granted[0].Count!=1||granted[0].Template.Kind==LocalItemKind.Stackable)
                throw new InvalidDataException("Lottery must publish its single complete generated equipment instance");
            var write=await store.PrepareGameplayChangeAsync(account,assets,plan.Character,plan.Assets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,plan.Character,plan.Assets);
                var next=write.ProposedAccount;var rows=write.ProposedAssets;
                // The prepared writer assigns the pending grant's UUID/native serial.
                // Its frozen destination and complete template identify this result;
                // an older copy of the same template must never supply the ACK core.
                var expected=granted[0];
                var reward=LocalItemRules.All(rows).Single(x=>x.Location==expected.Location&&x.Slot==expected.Slot
                    &&x.Template==expected.Template&&x.Count==expected.Count);
                var success=new CommandEffect("LocalLottery",new LocalLotteryOutcome(LocalLotteryStatus.Opened,next,rows,reward,
                    Replay:new(next.OwnerGuid,next.Epoch,next.Selected!.Id,request,rows.Revision,rows.AccountRevision))
                    {EquipmentNoticeSource=lottery!.Announces(reward)?lottery.Gift.Template.TemplateId:0});
                return new("LocalLottery",Prepared:new LocalDungeonPreparedEffect(write,success,Reject(LocalLotteryStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject(LocalLotteryStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(LocalLotteryStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Reject(LocalLotteryStatus.Rejected,ex.Message);}
        catch(OverflowException){return Reject(LocalLotteryStatus.Rejected,"Lottery quantity or weight overflow");}
    }
}
