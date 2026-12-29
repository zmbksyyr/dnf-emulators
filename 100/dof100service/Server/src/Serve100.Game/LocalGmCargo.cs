using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public enum LocalGmCargoAction { Gold, Capacity, Move, Sort }

// The browser's revision belongs to the operated container. Transfers also
// carry the character revision because both sides can change independently.
public sealed record LocalGmCargoCommand(string Account,ushort Character,Guid OperationId,
    LocalGmCargoAction Action,long Revision,byte Space=12,long? CharacterRevision=null,
    uint Amount=0,bool Deposit=false,ushort Capacity=0,LocalAssetMove? Move=null) : SessionCommand,ILocalGmTarget
{
    [JsonIgnore] public LocalAccountCargoDefinition? Definition {get;init;}
    [JsonIgnore] public string Key=>$"gm-cargo:{OperationId:N}";
}

public sealed record LocalGmCargoResult(long CharacterRevision,long AccountRevision,long WalletBefore,long WalletAfter,
    long VaultBefore,long VaultAfter,ushort CapacityBefore,ushort CapacityAfter,uint Limit);

public static class LocalGmCargoRules
{
    private static string Input(LocalGmCargoCommand command)
        =>JsonSerializer.Serialize(new {Version="WebCargo/v1",Intent=command});

    private static ushort Capacity(LocalAssetsSnapshot assets,byte space)
        =>space==2?assets.PersonalCargoCapacity:assets.AccountCargoCapacity;

    private static LocalAssetsSnapshot Expand(LocalAssetsSnapshot before,LocalGmCargoCommand operation)
    {
        ushort value=operation.Capacity;
        if(value<=Capacity(before,operation.Space))throw new InvalidDataException("目标容量须大于当前容量。");
        if(operation.Space==2)
        {
            if(value!=24&&!LocalCashCargoRules.Stages.Any(row=>row.Capacity==value))
                throw new InvalidDataException("个人仓库档位无效。");
            return before with {PersonalCargoCapacity=value};
        }
        var stage=operation.Definition?.Stages.SingleOrDefault(row=>row.Capacity==value);
        if(stage is null||value>256||stage.GoldLimit<before.AccountCargoGold)
            throw new InvalidDataException("账号金库档位无效，或该档金币上限低于现有余额。");
        return before with {AccountCargoCapacity=value};
    }

    private static LocalAssetsSnapshot Move(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetMove move)
    {
        bool inside=move.SourceList==12&&move.DestinationList==12;
        if(before.AccountCargoCapacity==0||move.SourceTemplate==0||move.Sequence!=0||move.DestinationStack!=0
            ||(inside?move.DestinationSlot>=before.AccountCargoCapacity
                :!((move.SourceList is 0 or 2&&move.DestinationList==12)
                    ||(move.SourceList==12&&move.DestinationList is 0 or 2))
                ||move.DestinationSlot!=ushort.MaxValue||move.DestinationTemplate!=0))
            throw new InvalidDataException("仓库移动的来源或目标无效。");
        var source=LocalItemRules.All(before).SingleOrDefault(item=>item.Location==move.SourceList&&item.Slot==move.SourceSlot);
        if(source is null||source.Template.TemplateId!=move.SourceTemplate||LocalSharedMaterialRules.IsShared(source))
            throw new InvalidDataException("原槽位物品已变化，或为账号共享材料。");
        // In the web UI zero denotes the whole stack. For cross-container
        // transfers pass its real count so the normal stack merge rules run.
        if(!inside&&move.Count==0)move=move with {Count=source.Count};
        var next=LocalAssetsRules.PlanContainerMove(account,before,move).Next;
        if(!LocalItemRules.SameQuantities(before,next))throw new InvalidDataException("物品总量校验失败。");
        return next with {LastMove=before.LastMove};
    }

    private static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalGmCargoCommand operation)
    {
        if(operation.Space is not (2 or 12)||operation.OperationId==Guid.Empty||operation.Account!=account.Account
            ||operation.Character!=before.CharacterId||account.Selected is not {Gameplay.Initialized:true})
            throw new InvalidDataException("仓库目标无效。");
        bool both=operation.Action is LocalGmCargoAction.Gold or LocalGmCargoAction.Move;
        if(operation.Revision!=(operation.Space==2?before.Revision:before.AccountRevision)
            ||both&&(operation.Space!=12||operation.CharacterRevision!=before.Revision))
            throw new InvalidDataException("gm_revision_changed");
        var next=operation.Action switch
        {
            LocalGmCargoAction.Gold=>LocalAccountCargoGoldRules.Plan(account,before,new(0,operation.Deposit,operation.Amount),
                operation.Definition??throw new InvalidDataException("账号金库档位资源不可用。")),
            LocalGmCargoAction.Capacity=>Expand(before,operation),
            LocalGmCargoAction.Sort when operation.Space==2=>LocalInventorySortRules.Plan(account,before,new(20,0){List=2}),
            LocalGmCargoAction.Sort=>LocalInventorySortRules.CompactVault(account,before),
            LocalGmCargoAction.Move when operation.Move is {} move=>Move(account,before,move),
            _=>throw new InvalidDataException("仓库操作无效。")
        };
        if(ReferenceEquals(next,before))return before;
        uint limit=operation.Space==12?operation.Definition?.Stages.FirstOrDefault(s=>s.Capacity==next.AccountCargoCapacity)?.GoldLimit??0:0;
        var result=new LocalGmCargoResult(before.Revision,before.AccountRevision,before.Gold,next.Gold,
            before.AccountCargoGold,next.AccountCargoGold,Capacity(before,operation.Space),Capacity(next,operation.Space),limit);
        var receipt=new LocalRewardReceipt(operation.Key,Input(operation),JsonSerializer.Serialize(result));
        return next with {Receipts=before.Receipts.Add(receipt.Key,receipt)};
    }

    // Recompute under the same SQLite writer fence as the inventory and both
    // wallets. A generic gameplay write still cannot grant capacity or vault gold.
    public static void Validate(LocalGmWebTarget? target,LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next,LocalGmCargoCommand operation)
    {
        if(target!=null&&(target.Owner!=account.OwnerGuid||target.Character!=operation.Character)
            ||before.Receipts.ContainsKey(operation.Key))throw new LocalEntryLeaseException();
        var expected=Plan(account,before,operation);
        if(ReferenceEquals(before,expected)||expected.Revision!=next.Revision||expected.LastMove!=next.LastMove
            ||!LocalItemRules.SameAssets(expected,next))throw new InvalidDataException("仓库变动与操作不一致。");
    }

    public static LocalGmCargoResult ReadResult(LocalGmCargoCommand operation,LocalAssetsSnapshot assets)
    {
        if(!assets.Receipts.TryGetValue(operation.Key,out var prior)||prior.Key!=operation.Key||prior.Input!=Input(operation))
            throw new InvalidDataException("vault_request_changed");
        var result=JsonSerializer.Deserialize<LocalGmCargoResult>(prior.Result);
        if(result is null||prior.Revision<=0||prior.Revision>assets.Revision||result.CharacterRevision!=prior.Revision-1
            ||result.AccountRevision<0||result.AccountRevision>assets.AccountRevision||prior.Result!=JsonSerializer.Serialize(result))
            throw new InvalidDataException("仓库操作回执校验失败。");
        return result;
    }

    internal static async ValueTask<CommandEffect> ExecuteAsync(ILocalGmWebValueStore store,LocalGmWebTarget? target,
        LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalGmCargoCommand operation,CancellationToken token)
    {
        CommandEffect Result(LocalGmStatus status,string? reason=null)=>new("LocalGmCargo",
            new LocalGmOutcome(status,account,assets,Reason:reason));
        try
        {
            if(assets.Receipts.ContainsKey(operation.Key))
            {
                _=ReadResult(operation,assets);
                return Result(LocalGmStatus.Replay);
            }
            var next=Plan(account,assets,operation);
            if(ReferenceEquals(next,assets))return Result(LocalGmStatus.Unchanged);
            var write=await store.PrepareWebCargoAsync(target,account,assets,next,operation,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,account.Selected!,next);
                var success=new CommandEffect("LocalGmCargo",new LocalGmOutcome(LocalGmStatus.Granted,
                    write.ProposedAccount,write.ProposedAssets,Apply:target==null));
                return new("LocalGmCargo",Prepared:new LocalDungeonPreparedEffect(write,success,Result(LocalGmStatus.PersistenceFailure)));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException error){return Result(LocalGmStatus.Rejected,error.Message);}
        catch(OverflowException){return Result(LocalGmStatus.Rejected,"数量或余额超出范围。");}
        catch(JsonException){return Result(LocalGmStatus.PersistenceFailure,"仓库记录校验失败。");}
    }
}
