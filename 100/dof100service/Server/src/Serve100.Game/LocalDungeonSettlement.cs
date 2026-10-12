using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalDungeonSettlementState(Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    ushort BossActor,bool ResultSent=false,bool LayoutSent=false,bool EmptyCardRevealed=false) : IModuleState
{
    public static LocalDungeonSettlementState Empty { get; }=new(Guid.Empty,0,0,Guid.Empty,0);
    public byte? ExitOption { get; init; }
    public string? ExitBody { get; init; }
    public uint ExitDungeon { get; init; }
    public int ExitGate { get; init; }
    public bool PaidCardRevealed { get; init; }
    public bool Current(LocalAccountSnapshot account,LocalDungeonState run)=>Owner==account.OwnerGuid && Epoch==account.Epoch
        && CharacterId==account.Selected?.Id && RunId==run.RunId && run.Current(account);
    public bool Exited(LocalAccountSnapshot account,LocalDungeonState run)=>Owner==account.OwnerGuid && Epoch==account.Epoch
        && CharacterId==account.Selected?.Id && ExitOption is not null && run.Phase==LocalDungeonPhase.Idle;
}
public sealed record LocalDungeonBossConfirmationCommand(ushort Actor,ImmutableArray<byte> CompleteBody) : SessionCommand;
public sealed record LocalDungeonPlayResultCommand(byte RankPoint,ImmutableArray<byte> CompleteBody) : SessionCommand;
public sealed record LocalDungeonCardScrollCommand : SessionCommand;
public sealed record LocalDungeonCardLayoutCommand : SessionCommand;
public sealed record LocalDungeonFreeCardCommand(byte Member=0,bool Automatic=false,ImmutableArray<byte> CompleteBody=default) : SessionCommand;
public sealed record LocalDungeonPaidCardCommand(byte Member,ImmutableArray<byte> CompleteBody) : SessionCommand;
public sealed record LocalDungeonSettlementExitCommand(byte Action,byte Option,ImmutableArray<byte> CompleteBody) : SessionCommand;
public enum LocalDungeonSettlementStatus { Entered,EntryReplay,Completed,ResultReplay,Scroll,Layout,FreeCard,EmptyPaidCard,ChoicePreview,Exited,ExitReplay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalDungeonSettlementReceiptInput(string Version,Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    uint Dungeon,byte Maze,uint BossMap,ushort BossActor,string ResourceHash,uint ElapsedMilliseconds,
    ImmutableArray<uint> MonsterExperienceTotals,string Body);
public sealed record LocalDungeonSettlementReceiptResult(uint ElapsedMilliseconds,byte RankPoint,ImmutableArray<uint> MonsterExperienceTotals,
    uint ClearExperienceAward=0,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]LocalDungeonCardRewardPlan? FreeCardReward=null);
public sealed record LocalDungeonFreeCardReceiptInput(string Version,Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    string ResultKey,byte Member,LocalDungeonCardRewardPlan Reward);
public sealed record LocalDungeonFreeCardReceiptResult(uint Gold);
public sealed record LocalDungeonPaidCardReceiptInput(string Version,Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    string ResultKey,byte Member,string Body);
public sealed record LocalDungeonPaidCardReceiptResult(uint Cost,uint Gold,uint ItemCount);
public sealed record LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus Result,LocalAccountSnapshot Account,
    LocalDungeonState Run,LocalDungeonSettlementState? Settlement,LocalAssetsSnapshot? Assets=null,
    LocalDungeonSettlementReceiptResult? Receipt=null,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public LocalRevivalOutcome? Return { get; init; }
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>!Apply || Settlement is null ? [] : Return is {} returned
        ? (Settlement.ExitOption is 0 or 1 ? returned.StateChanges.Add(LocalTownRecovery.Empty) : returned.StateChanges).Add(Settlement)
        : Assets is null ? [Settlement] : [Account,Assets,Settlement];
}

public static class LocalDungeonSettlementRules
{
    public const string Version="local100-settlement-v1-no-generated-card-awards";
    public static string EntryKey(LocalDungeonState run)=>$"dungeon-settlement:v1:{run.Owner:N}:{run.Epoch}:{run.CharacterId}:{run.RunId:N}:entry";
    public static string ResultKey(LocalDungeonState run)=>$"dungeon-settlement:v1:{run.Owner:N}:{run.Epoch}:{run.CharacterId}:{run.RunId:N}:result";
    public static string FreeCardKey(LocalDungeonState run)=>$"dungeon-free-card:v1:{run.Owner:N}:{run.Epoch}:{run.CharacterId}:{run.RunId:N}";
    public static string PaidCardKey(LocalDungeonState run)=>$"dungeon-empty-paid-card:v1:{run.Owner:N}:{run.Epoch}:{run.CharacterId}:{run.RunId:N}";
    public static uint RewardWeight(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        uint weight=0;int offset=run.ActorFirst;
        foreach(var room in LocalDungeonNavigation.OrderedRooms(run.Definition!))
        {
            for(int i=0;i<room.Monsters.Length;i++)
            {
                ushort actor=checked((ushort)(offset+i));
                if(!run.DeadActors.Contains(actor))continue;
                var death=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
                if(death.CleanupBossActor!=0)continue;
                weight=checked(weight+(room.Monsters[i].Type==3?4U:room.Monsters[i].Type is 1 or 2?2U:1U));
            }
            offset=checked(offset+room.Monsters.Length);
        }
        return weight;
    }
    public static LocalDungeonSettlementReceiptInput Proof(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,ushort bossActor,ImmutableArray<byte> body)
    {
        if(!run.Current(account) || run.RunId==Guid.Empty || run.Phase!=LocalDungeonPhase.Ready || run.Death is not null
            || account.Selected is not {Gameplay.Initialized:true} selected || selected.Gameplay.Progression.Hp==0
            || !assets.Current(account) || run.Definition is not {} definition || run.Room is not {} room
            || !run.InitializedRooms.Contains((room.X,room.Y)) || room.X!=definition.BossX || room.Y!=definition.BossY
            || !run.DungeonCleared || !LocalDungeonCombatRules.RoomCleared(run,room)
            || run.MonsterExperienceTotals.IsDefault || run.MonsterExperienceTotals.Length!=4 || body.IsDefaultOrEmpty || body.Length>4096)
            throw new InvalidDataException("No living loaded player with committed boss-room completion");
        int bossIndex=bossActor-LocalDungeonNavigation.ActorBase(run);
        if(bossIndex<0 || bossIndex>=room.Monsters.Length || room.Monsters[bossIndex].Type!=3
            || !run.DeadActors.Contains(bossActor))throw new InvalidDataException("Boss confirmation is outside this run's committed spawn");
        var totals=new ulong[4];bool clearReceipt=false;var known=ImmutableHashSet.CreateBuilder<ushort>();
        int offset=run.ActorFirst;
        foreach(var candidate in LocalDungeonNavigation.OrderedRooms(definition))
        {
            for(int i=0;i<candidate.Monsters.Length;i++)
            {
                ushort actor=checked((ushort)(offset+i));known.Add(actor);
                if(!run.DeadActors.Contains(actor))continue;
                var death=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,candidate,actor);
                byte type=candidate.Monsters[i].Type;
                if(type>3)throw new InvalidDataException("Unknown experience category in committed spawn");
                totals[type]+=death.ExperienceAward;
                if(death.DungeonCleared)
                {
                    if(death.ClearElapsedMilliseconds!=run.ClearElapsedMilliseconds
                        || !death.Totals.SequenceEqual(run.MonsterExperienceTotals))
                        throw new InvalidDataException("Clear receipt differs from the current committed result");
                    clearReceipt=true;
                }
            }
            offset=checked(offset+candidate.Monsters.Length);
        }
        if(!clearReceipt || run.DeadActors.Any(actor=>!known.Contains(actor))
            || totals.Sum(n=>(decimal)n)>uint.MaxValue || !totals.Select(n=>checked((uint)n)).SequenceEqual(run.MonsterExperienceTotals))
            throw new InvalidDataException("Settlement totals or clear qualification lack matching permanent death receipts");
        return new(Version,run.Owner,run.Epoch,run.CharacterId,run.RunId,definition.Id,definition.MazeIndex,room.MapId,
            bossActor,definition.ResourceHash,run.ClearElapsedMilliseconds,run.MonsterExperienceTotals,Convert.ToBase64String(body.AsSpan()));
    }
    public static LocalDungeonSettlementReceiptInput ReadEntry(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!assets.Receipts.TryGetValue(EntryKey(run),out var entry) || entry.Revision<=0 || entry.Revision>assets.Revision
            || entry.Key!=EntryKey(run) || !entry.Grants.IsEmpty)
            throw new InvalidDataException("Play result has no permanent settlement entry receipt");
        LocalDungeonSettlementReceiptInput input;
        try{input=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptInput>(entry.Input)??throw new InvalidDataException("Missing settlement entry");}
        catch(JsonException ex){throw new InvalidDataException("Invalid settlement entry receipt",ex);}
        ImmutableArray<byte> body;
        try{body=Convert.FromBase64String(input.Body).ToImmutableArray();}catch(FormatException ex){throw new InvalidDataException("Invalid settlement body",ex);}
        var proof=Proof(account,assets,run,input.BossActor,body);
        if(entry.Input!=JsonSerializer.Serialize(proof) || entry.Result!=JsonSerializer.Serialize(new LocalDungeonSettlementReceiptResult(proof.ElapsedMilliseconds,0,proof.MonsterExperienceTotals)))
            throw new InvalidDataException("Settlement entry differs from its frozen committed proof");
        return input;
    }
    public static LocalDungeonSettlementReceiptResult ReadResult(LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonSettlementReceiptInput entry)
    {
        string key=ResultKey(run);
        if(!assets.Receipts.TryGetValue(key,out var receipt) || receipt.Key!=key || receipt.Revision<=0
            || receipt.Revision>assets.Revision || !receipt.Grants.IsEmpty)
            throw new InvalidDataException("Settlement result has no matching permanent receipt");
        try
        {
            var input=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptInput>(receipt.Input)
                ??throw new InvalidDataException("Settlement result input is absent");
            var result=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(receipt.Result)
                ??throw new InvalidDataException("Settlement result is absent");
            byte[] body=Convert.FromBase64String(input.Body);
            bool compact=body.Length>=42 && (body.Length-42)%7==0;
            bool optional=body.Length>=46 && (body.Length-46)%7==0;
            if(body.Length>46+7*byte.MaxValue || !compact&&!optional
                || input.Body!=Convert.ToBase64String(body)
                || receipt.Input!=JsonSerializer.Serialize(entry with {Body=input.Body})
                || receipt.Result!=JsonSerializer.Serialize(result) || result.RankPoint!=body[10]
                || result.ClearExperienceAward!=0 || result.ElapsedMilliseconds!=entry.ElapsedMilliseconds
                || result.MonsterExperienceTotals.IsDefault
                || !result.MonsterExperienceTotals.SequenceEqual(entry.MonsterExperienceTotals))
                throw new InvalidDataException("Settlement result differs from its complete frozen entry and report");
            if(result.FreeCardReward is {} reward && (reward.Gold==0 || string.IsNullOrWhiteSpace(reward.Policy)
                || reward.Policy.Length>512 || reward.ResourceHash is not {Length:64} || reward.ResourceHash.Any(c=>!Uri.IsHexDigit(c))))
                throw new InvalidDataException("Frozen free-card reward is invalid");
            return result;
        }
        catch(Exception error) when(error is JsonException or FormatException)
        {throw new InvalidDataException("Settlement result receipt is malformed",error);}
    }
    public static LocalRewardReceipt FreeCardReceipt(LocalDungeonState run,LocalDungeonCardRewardPlan reward)
    {
        var input=new LocalDungeonFreeCardReceiptInput("local100-free-gold-v1",run.Owner,run.Epoch,run.CharacterId,run.RunId,
            ResultKey(run),0,reward);
        return new(FreeCardKey(run),JsonSerializer.Serialize(input),JsonSerializer.Serialize(new LocalDungeonFreeCardReceiptResult(reward.Gold)));
    }
    public static bool HasFreeCardClaim(LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonSettlementReceiptResult result)
    {
        if(!assets.Receipts.TryGetValue(FreeCardKey(run),out var previous))return false;
        if(result.FreeCardReward is not {} reward)throw new InvalidDataException("Free-card claim has no frozen reward");
        var expected=FreeCardReceipt(run,reward);
        if(previous.Key!=expected.Key || previous.Revision<=0 || previous.Revision>assets.Revision
            || previous.Input!=expected.Input || previous.Result!=expected.Result || !previous.Grants.IsEmpty)
            throw new InvalidDataException("Free-card claim conflicts with its original committed reward");
        return true;
    }
    // The current result schema and NOTI35 builder announce paid price0 and no
    // paid reward plan. This receipt confirms that exact empty entitlement;
    // it cannot be reused for a future priced or nonempty paid reward schema.
    public static LocalRewardReceipt PaidCardReceipt(LocalDungeonState run)
    {
        var input=new LocalDungeonPaidCardReceiptInput("local100-zero-price-empty-paid-v1",run.Owner,run.Epoch,run.CharacterId,
            run.RunId,ResultKey(run),0,Convert.ToBase64String(new byte[]{1,0}));
        return new(PaidCardKey(run),JsonSerializer.Serialize(input),JsonSerializer.Serialize(new LocalDungeonPaidCardReceiptResult(0,0,0)));
    }
    public static bool HasPaidCardClaim(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!assets.Receipts.TryGetValue(PaidCardKey(run),out var previous))return false;
        var expected=PaidCardReceipt(run);
        if(previous.Key!=expected.Key || previous.Revision<=0 || previous.Revision>assets.Revision
            || previous.Input!=expected.Input || previous.Result!=expected.Result || !previous.Grants.IsEmpty)
            throw new InvalidDataException("Empty paid-card claim conflicts with its original zero-price entitlement");
        return true;
    }
}

/// <summary>Native117/46 confirm committed local combat receipts. No kill, EXP
/// recalculation or force-clear runs during this handshake. Free gold is frozen
/// in the result receipt and claimed in its own shared asset transaction.</summary>
public sealed class LocalDungeonSettlementExecutor(ILocalEntryStore entryStore,ILocalAssetsStore assetsStore,ICommandExecutor next,
    ILocalDungeonCardRewardCatalog? cardRewards=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var old=context.Snapshot.Get<LocalDungeonSettlementState>();
        if(command is not (LocalDungeonBossConfirmationCommand or LocalDungeonPlayResultCommand or LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand or LocalDungeonFreeCardCommand or LocalDungeonPaidCardCommand or LocalDungeonSettlementExitCommand))
        {
            // The native retry path sends a real15 then16 for the old dungeon.
            // Keep the completed target until a fresh run or explicit ordinary selector replaces it.
            if(account is not null && old is {ExitOption:0} && old.Owner==account.OwnerGuid && old.Epoch==account.Epoch
                && old.CharacterId==account.Selected?.Id && run.Phase is LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting
                && command is LocalDungeonEnterCommand enter && enter.Dungeon!=old.ExitDungeon)
                return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account,run,Reason:"Retry must name the dungeon just completed"));
            return await next.ExecuteAsync(command,context,token);
        }
        if(account is null)throw new LocalEntryLeaseException();
        CommandEffect Fail(LocalDungeonSettlementStatus status,string reason)=>new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(status,account,run,old,Reason:reason));
        try
        {
            if(command is LocalDungeonSettlementExitCommand exit)
                return await ExitAsync(exit,context,account,run,old,token);
            if(!LocalEntryRules.Owns(account,context.SessionId) || !run.Current(account))throw new LocalEntryLeaseException();
            var durable=await entryStore.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);
            if(durable.Selected?.Id!=account.Selected?.Id || durable.Selected?.Revision!=account.Selected?.Revision)throw new LocalEntryLeaseException();
            // Read only, including duplicates. The receipt is a database fact rather than an in-memory phase flag.
            var assets=await assetsStore.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
            LocalDungeonSettlementReceiptInput input;LocalDungeonSettlementReceiptResult result;string key;bool replay;
            LocalDungeonSettlementState state;
            LocalDungeonSettlementStatus status;
            if(command is LocalDungeonBossConfirmationCommand boss)
            {
                input=LocalDungeonSettlementRules.Proof(account,assets,run,boss.Actor,boss.CompleteBody);
                key=LocalDungeonSettlementRules.EntryKey(run);
                result=new(input.ElapsedMilliseconds,0,input.MonsterExperienceTotals);
                state=old?.Current(account,run)==true?old:new(run.Owner,run.Epoch,run.CharacterId,run.RunId,boss.Actor,
                    assets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(run)));
                replay=assets.Receipts.ContainsKey(key);status=replay?LocalDungeonSettlementStatus.EntryReplay:LocalDungeonSettlementStatus.Entered;
            }
            else
            {
                var entry=LocalDungeonSettlementRules.ReadEntry(account,assets,run);
                state=old?.Current(account,run)==true?old:new(run.Owner,run.Epoch,run.CharacterId,run.RunId,entry.BossActor);
                state=state with {PaidCardRevealed=LocalDungeonSettlementRules.HasPaidCardClaim(assets,run)};
                key=LocalDungeonSettlementRules.ResultKey(run);
                if(command is LocalDungeonPlayResultCommand play)
                {
                    if(play.CompleteBody.IsDefaultOrEmpty || play.CompleteBody.Length>4096)throw new InvalidDataException("Missing complete play result body");
                    input=entry with {Body=Convert.ToBase64String(play.CompleteBody.AsSpan())};
                    replay=assets.Receipts.ContainsKey(key);
                    // A replay consumes the original plan, including legacy empty results.
                    // It must not reroll or acquire a reward after a catalog update.
                    result=replay ? LocalDungeonSettlementRules.ReadResult(assets,run,entry)
                        : new(entry.ElapsedMilliseconds,play.RankPoint,entry.MonsterExperienceTotals,FreeCardReward:
                            cardRewards?.Plan(run,LocalDungeonSettlementRules.RewardWeight(account,assets,run)));
                    if(result.RankPoint!=play.RankPoint || result.ClearExperienceAward!=0
                        || result.ElapsedMilliseconds!=entry.ElapsedMilliseconds
                        || !result.MonsterExperienceTotals.SequenceEqual(entry.MonsterExperienceTotals))
                        throw new InvalidDataException("Play result conflicts with its frozen settlement");
                    status=replay?LocalDungeonSettlementStatus.ResultReplay:LocalDungeonSettlementStatus.Completed;
                    state=state with {ResultSent=true,EmptyCardRevealed=state.EmptyCardRevealed
                        || LocalDungeonSettlementRules.HasFreeCardClaim(assets,run,result)};
                }
                else
                {
                    result=LocalDungeonSettlementRules.ReadResult(assets,run,entry);
                    state=state with {EmptyCardRevealed=state.EmptyCardRevealed
                        || LocalDungeonSettlementRules.HasFreeCardClaim(assets,run,result)};
                    if(command is LocalDungeonFreeCardCommand card)
                        return await ClaimAsync(card,account,assets,run,state,result,token);
                    if(command is LocalDungeonPaidCardCommand paid)
                        return await ClaimPaidAsync(paid,account,assets,run,state,result,token);
                    state=state with {ResultSent=true,LayoutSent=state.LayoutSent || command is LocalDungeonCardLayoutCommand,
                        EmptyCardRevealed=state.EmptyCardRevealed};
                    return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(command is LocalDungeonCardLayoutCommand?LocalDungeonSettlementStatus.Layout:LocalDungeonSettlementStatus.Scroll,
                        account,run,state,assets,result,true));
                }
            }
            var receipt=new LocalRewardReceipt(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result));
            if(replay)
            {
                var prior=assets.Receipts[key];
                if(prior.Revision<=0 || prior.Input!=receipt.Input || prior.Result!=receipt.Result || !prior.Grants.IsEmpty)
                    throw new InvalidDataException("Settlement duplicate conflicts with the original complete input or result");
                return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(status,account,run,state,assets,result,true));
            }
            var planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(),receipt);
            var write=await assetsStore.PrepareGameplayChangeAsync(account,assets,account.Selected!,planned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,account.Selected!,planned);
                var success=new CommandEffect("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(status,write.ProposedAccount,run,state,write.ProposedAssets,result,true));
                return new("LocalDungeonSettlement",Prepared:new LocalDungeonPreparedEffect(write,success,Fail(LocalDungeonSettlementStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Fail(LocalDungeonSettlementStatus.LeaseLost,"Settlement owner or current revision was retired");}
        catch(LocalEntryPersistenceException ex){return Fail(LocalDungeonSettlementStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Fail(LocalDungeonSettlementStatus.Rejected,ex.Message);}
        catch(JsonException ex){return Fail(LocalDungeonSettlementStatus.Rejected,ex.Message);}
        catch(OverflowException){return Fail(LocalDungeonSettlementStatus.Rejected,"Settlement totals exceed native widths");}
    }
    private async ValueTask<CommandEffect> ClaimPaidAsync(LocalDungeonPaidCardCommand command,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonSettlementState state,
        LocalDungeonSettlementReceiptResult result,CancellationToken token)
    {
        if(command.Member!=0 || command.CompleteBody.IsDefault || command.CompleteBody.Length!=2
            || command.CompleteBody[0]!=1 || command.CompleteBody[1]!=command.Member
            || !state.LayoutSent && !LocalDungeonSettlementRules.HasPaidCardClaim(assets,run))
            throw new InvalidDataException("Empty paid card requires the local member, complete native selector and confirmed layout");
        var claimed=state with {ResultSent=true,PaidCardRevealed=true};
        CommandEffect Success(LocalAccountSnapshot owner,LocalAssetsSnapshot committed)=>new("LocalDungeonSettlement",
            new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.EmptyPaidCard,owner,run,claimed,committed,result,true));
        if(LocalDungeonSettlementRules.HasPaidCardClaim(assets,run))return Success(account,assets);
        var planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(),LocalDungeonSettlementRules.PaidCardReceipt(run));
        var write=await assetsStore.PrepareGameplayChangeAsync(account,assets,account.Selected!,planned,token);
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,assets,account.Selected!,planned);
            var success=Success(write.ProposedAccount,write.ProposedAssets);
            var failure=new CommandEffect("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                LocalDungeonSettlementStatus.PersistenceFailure,account,run,state,Reason:"Empty paid-card claim rolled back"));
            return new("LocalDungeonSettlement",Prepared:new LocalDungeonPreparedEffect(write,success,failure));
        }
        catch{write.Dispose();throw;}
    }
    private async ValueTask<CommandEffect> ClaimAsync(LocalDungeonFreeCardCommand command,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonSettlementState state,
        LocalDungeonSettlementReceiptResult result,CancellationToken token)
    {
        if(command.Member!=0 || !state.LayoutSent && !LocalDungeonSettlementRules.HasFreeCardClaim(assets,run,result))
            throw new InvalidDataException("Free card requires the current local member and native layout confirmation");
        if(!command.CompleteBody.IsDefault && !(command.Automatic
            ? command.CompleteBody.Length==1 && command.CompleteBody[0]==0
            : command.CompleteBody.Length==2 && command.CompleteBody[0]==0 && command.CompleteBody[1]==0))
            throw new InvalidDataException("Free card differs from its complete native input");
        var claimed=state with {ResultSent=true,EmptyCardRevealed=true};
        CommandEffect Success(LocalAccountSnapshot owner,LocalAssetsSnapshot committed)=>new("LocalDungeonSettlement",
            new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.FreeCard,owner,run,claimed,committed,result,true));
        // Previously announced empty v1 groups remain empty even after an update.
        if(result.FreeCardReward is not {} reward)return Success(account,assets);
        // Automatic [00] and manual [00,00] name the same member's entitlement.
        // The clicked visual card is retained by the client and is not on the wire.
        var receipt=LocalDungeonSettlementRules.FreeCardReceipt(run,reward);
        if(LocalDungeonSettlementRules.HasFreeCardClaim(assets,run,result))return Success(account,assets);
        var planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(Gold:reward.Gold),receipt);
        var write=await assetsStore.PrepareGameplayChangeAsync(account,assets,account.Selected!,planned,token);
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,assets,account.Selected!,planned);
            var success=Success(write.ProposedAccount,write.ProposedAssets);
            var failure=new CommandEffect("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                LocalDungeonSettlementStatus.PersistenceFailure,account,run,state,Reason:"Free-card claim rolled back"));
            return new("LocalDungeonSettlement",Prepared:new LocalDungeonPreparedEffect(write,success,failure));
        }
        catch{write.Dispose();throw;}
    }
    private async ValueTask<CommandEffect> ExitAsync(LocalDungeonSettlementExitCommand command,CommandContext context,
        LocalAccountSnapshot account,LocalDungeonState run,LocalDungeonSettlementState? old,CancellationToken token)
    {
        CommandEffect Reject(string reason)=>new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Rejected,account,run,old,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId) || account.Selected is null)throw new LocalEntryLeaseException();
        if(command.Action is not (1 or 2) || command.Option>3 || command.CompleteBody.IsDefaultOrEmpty
            || command.CompleteBody.Length is not (2 or 3)
            || command.CompleteBody[0]!=command.Action || command.CompleteBody[1]!=command.Option
            || command.Action==2 && (command.CompleteBody.Length!=3 || command.CompleteBody[2]!=1))
            return Reject("Unsupported native settlement exit");
        if(command.Action==2)
        {
            // Native action2 updates the proposed button choice only. The client
            // sends action1 separately when it actually confirms leaving.
            if(old?.Current(account,run)!=true || !old.ResultSent || old.ExitOption is not null)
                return Reject("Choice preview before the current committed result");
            var current=await entryStore.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);
            if(current.Selected?.Id!=account.Selected.Id || current.Selected.Revision!=account.Selected.Revision)
                throw new LocalEntryLeaseException();
            var currentAssets=await assetsStore.ReadAssetsAsync(account,token);
            var entry=LocalDungeonSettlementRules.ReadEntry(account,currentAssets,run);
            LocalDungeonSettlementRules.ReadResult(currentAssets,run,entry);
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ChoicePreview,account,run,old,currentAssets));
        }
        string body=Convert.ToBase64String(command.CompleteBody.AsSpan());
        if(old?.Exited(account,run)==true)
        {
            // Native outer option3 can confirm an already accepted exit. It must
            // leave town in place and cannot re-enter or override a new active run.
            if(old.ExitBody!=body && command.Option!=3)return Reject("Settlement exit conflicts with its original option");
            var assets=await assetsStore.ReadAssetsAsync(account,token);
            var returned=new LocalRevivalOutcome(LocalRevivalStatus.Returned,account,assets,run);
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ExitReplay,account,run,old,assets){Return=returned});
        }
        if(old?.Current(account,run)!=true || !old.ResultSent || old.ExitOption is not null)
            return Reject("No current committed settlement result to exit");
        if(command.Option==1 && !old.LayoutSent)return Reject("Select-other exit before native card layout");
        if(command.Option==0 && account.Selected.Gameplay.Progression.Fatigue==0)return Reject("No fatigue available for a retry");
        var durable=await entryStore.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);
        if(durable.Selected?.Id!=account.Selected.Id || durable.Selected.Revision!=account.Selected.Revision)throw new LocalEntryLeaseException();
        var before=await assetsStore.ReadAssetsAsync(account,token);
        var proof=LocalDungeonSettlementRules.ReadEntry(account,before,run);
        LocalDungeonSettlementRules.ReadResult(before,run,proof);
        var state=old with {ExitOption=command.Option,ExitBody=body,ExitDungeon=run.Definition!.Id,ExitGate=run.Gate};
        // Reuse the actual return transaction and town recovery barrier. No
        // reward or second transaction is introduced by the option handshake.
        var inner=await next.ExecuteAsync(new LocalDungeonReturnCommand(),context,token);
        CommandEffect Project(CommandEffect effect)
        {
            if(effect.Outcome is not LocalRevivalOutcome returned || returned.Result!=LocalRevivalStatus.Returned)
                return Reject("The native town return did not commit");
            // Native retry/select options continue with real15/16, without a town35.
            // Keep the same committed return facts but release only this scene barrier.
            if(command.Option is 0 or 1)returned=returned with {Recovery=null};
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Exited,
                returned.Account,returned.Run,state,returned.Assets,Apply:true){Return=returned});
        }
        return inner.Prepared is {} prepared?new("LocalDungeonSettlement",Prepared:new ExitPrepared(prepared,Project)):Project(inner);
    }
    private sealed class ExitPrepared(IPreparedCommandEffect inner,Func<CommandEffect,CommandEffect> project) : IPreparedCommandEffect
    {
        public CommandEffect Success { get; }=project(inner.Success);
        public CommandEffect? Commit(){var failure=inner.Commit();return failure is null?null:project(failure);}
        public void Dispose()=>inner.Dispose();
    }
}
