using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>网吧租赁表里的一把武器：强化和锻造都由资源表给出。</summary>
public sealed record LocalRentalPiece(uint Item,byte Upgrade,byte Forge);
public interface ILocalRentalCatalog
{
    /// <summary>pcbangrentalservice.etc：本职业可选的网吧武器。</summary>
    ImmutableArray<LocalRentalPiece> Weapons(byte job);
}
public interface ILocalRentalStore:ILocalTagItemStore
{
    /// <summary>活动中心设置的网吧档位：0 关闭，1 史诗，2 传说，3 普通。</summary>
    Task<int> ReadPcRoomTierAsync(CancellationToken token);
}

public sealed record LocalRentalCommand(byte Choice):SessionCommand;
public sealed record LocalRentalOutcome(string? Reason=null,LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null):IModuleOutcome
{
    public string Status=>Assets is null?"Rejected":"Saved";
    public ImmutableArray<IModuleState> StateChanges=>Account is not null&&Assets is not null?[Account,Assets]:[];
}

/// <summary>租赁武器每天 6 点到期，不能分解。换租时收回背包里的原租赁武器。</summary>
public static class LocalRentalRules
{
    public static long Deadline(DateTimeOffset now)
    {
        var local=now.ToOffset(TimeSpan.FromHours(8));
        var reset=new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,local.Offset);
        return (reset<=local?reset.AddDays(1):reset).ToUnixTimeSeconds();
    }
    public static LocalAssetsSnapshot Rent(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalRentalPiece piece,
        IEnumerable<LocalRentalPiece> previous,ILocalItemTemplates templates,DateTimeOffset now)
    {
        long end=Deadline(now);
        var returned=previous.Select(p=>p.Item).ToHashSet();
        bool Mine(LocalItemAsset row)=>returned.Contains(row.Template.TemplateId)&&row.Attributes.DisjointRestricted&&row.Attributes.ExpiresAt==end;
        if(assets.Worn.Any(Mine))throw LocalUseItemRules.Refuse("请先脱下正在穿戴的租赁武器，再更换租赁。");
        var template=templates.Get(piece.Item)??throw new InvalidDataException("租赁武器资源缺失。");
        var grant=LocalGiftBoxRules.Grant(template with {PvfGiftItem=true,DailyDeletion=true},1,now);
        var raw=grant.Raw119.ToArray();
        raw[10]=piece.Upgrade;raw[0x57]=piece.Forge;
        return LocalAssetMutations.PlanChange(account,assets,
            [..LocalItemRules.All(assets).Where(r=>r.Location==0&&Mine(r)).Select(r=>new LocalAssetDebit(r.InstanceId,1,r))],
            [grant with {Raw119=[..raw],Attributes=grant.Attributes with {Reinforcement=piece.Upgrade,Forge=piece.Forge,DisjointRestricted=true}}],new());
    }
}

public sealed class LocalRentalExecutor(ILocalRentalStore store,ILocalRentalCatalog catalog,ILocalItemTemplates templates,
    ICommandExecutor inner,TimeProvider? time=null):ICommandExecutor
{
    private readonly TimeProvider _time=time??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalRentalCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account?.Selected is not {} character||!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        static CommandEffect Fail(string? reason)=>new("LocalRental",new LocalRentalOutcome(reason));
        try
        {
            if(await store.ReadPcRoomTierAsync(token) is not (1 or 2))return Fail("需要史诗或传说网吧特权。");
            if(!LocalFatigueItemRules.CanUse(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
                return Fail("请回到城镇后再领取。");
            var weapons=catalog.Weapons(character.Job);
            if(request.Choice>=weapons.Length)return Fail("请选择本职业的一把武器。");
            var assets=await store.ReadAssetsAsync(account,token);
            var planned=LocalRentalRules.Rent(account,assets,weapons[request.Choice],weapons,templates,_time.GetUtcNow());
            var next=character with {Revision=checked(character.Revision+1)};
            var write=await store.PrepareTagItemAsync(account,assets,new(next,planned,[]),token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,next,planned);
                return new("LocalRental",Prepared:new LocalDungeonPreparedEffect(write,
                    new("LocalRental",new LocalRentalOutcome(Account:write.ProposedAccount,Assets:write.ProposedAssets)),Fail(null)));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException ex){return Fail(ex.Message);}
        catch(LocalEntryPersistenceException ex){return Fail(ex.Phase);}
    }
}
