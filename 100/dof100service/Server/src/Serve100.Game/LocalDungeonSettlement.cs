using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalDungeonSettlementState(Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    ushort BossActor,bool ResultSent=false,bool LayoutSent=false,bool EmptyCardRevealed=false) : IModuleState
{
    public static LocalDungeonSettlementState Empty { get; }=new(Guid.Empty,0,0,Guid.Empty,0);
    public byte? ExitOption { get; init; }
    public string? ExitBody { get; init; }
    public uint ExitDungeon { get; init; }
    public int ExitGate { get; init; }
    public bool Current(LocalAccountSnapshot account,LocalDungeonState run)=>Owner==account.OwnerGuid && Epoch==account.Epoch
        && CharacterId==account.Selected?.Id && RunId==run.RunId && run.Current(account);
    public bool Exited(LocalAccountSnapshot account,LocalDungeonState run)=>Owner==account.OwnerGuid && Epoch==account.Epoch
        && CharacterId==account.Selected?.Id && ExitOption is not null && run.Phase==LocalDungeonPhase.Idle;
}
public sealed record LocalDungeonBossConfirmationCommand(ushort Actor,ImmutableArray<byte> CompleteBody) : SessionCommand;
public sealed record LocalDungeonPlayResultCommand(byte RankPoint,ImmutableArray<byte> CompleteBody) : SessionCommand;
public sealed record LocalDungeonCardScrollCommand : SessionCommand;
public sealed record LocalDungeonCardLayoutCommand : SessionCommand;
public sealed record LocalDungeonEmptyFreeCardCommand : SessionCommand;
public sealed record LocalDungeonSettlementExitCommand(byte Action,byte Option,ImmutableArray<byte> CompleteBody) : SessionCommand;
public enum LocalDungeonSettlementStatus { Entered,EntryReplay,Completed,ResultReplay,Scroll,Layout,EmptyCard,ExitOptionConfirmed,Exited,ExitReplay,Rejected,LeaseLost,PersistenceFailure }
public sealed record LocalDungeonSettlementReceiptInput(string Version,Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    uint Dungeon,byte Maze,uint BossMap,ushort BossActor,string ResourceHash,uint ElapsedMilliseconds,
    ImmutableArray<uint> MonsterExperienceTotals,string Body);
public sealed record LocalDungeonSettlementReceiptResult(uint ElapsedMilliseconds,byte RankPoint,ImmutableArray<uint> MonsterExperienceTotals,
    uint ClearExperienceAward=0);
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
}

/// <summary>Native117/46 confirm committed local combat receipts. No kill, EXP
/// recalculation, random drop, card grant or force-clear runs during this handshake.</summary>
public sealed class LocalDungeonSettlementExecutor(ILocalEntryStore entryStore,ILocalAssetsStore assetsStore,ICommandExecutor next) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var old=context.Snapshot.Get<LocalDungeonSettlementState>();
        if(command is not (LocalDungeonBossConfirmationCommand or LocalDungeonPlayResultCommand or LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand or LocalDungeonEmptyFreeCardCommand or LocalDungeonSettlementExitCommand))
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
                key=LocalDungeonSettlementRules.ResultKey(run);
                if(command is LocalDungeonPlayResultCommand play)
                {
                    if(play.CompleteBody.IsDefaultOrEmpty || play.CompleteBody.Length>4096)throw new InvalidDataException("Missing complete play result body");
                    input=entry with {Body=Convert.ToBase64String(play.CompleteBody.AsSpan())};
                    result=new(entry.ElapsedMilliseconds,play.RankPoint,entry.MonsterExperienceTotals);
                    replay=assets.Receipts.ContainsKey(key);status=replay?LocalDungeonSettlementStatus.ResultReplay:LocalDungeonSettlementStatus.Completed;
                    state=state with {ResultSent=true};
                }
                else
                {
                    if(!assets.Receipts.TryGetValue(key,out var finished) || finished.Revision<=0)
                        throw new InvalidDataException("Card view before committed play result");
                    result=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(finished.Result)??throw new InvalidDataException("Missing committed settlement result");
                    if(result.ClearExperienceAward!=0 || !result.MonsterExperienceTotals.SequenceEqual(entry.MonsterExperienceTotals)
                        || result.ElapsedMilliseconds!=entry.ElapsedMilliseconds)throw new InvalidDataException("Settlement result differs from permanent clear proof");
                    if(command is LocalDungeonEmptyFreeCardCommand && !state.LayoutSent)
                        throw new InvalidDataException("Empty free card before native layout confirmation");
                    state=state with {ResultSent=true,LayoutSent=state.LayoutSent || command is LocalDungeonCardLayoutCommand,
                        EmptyCardRevealed=state.EmptyCardRevealed || command is LocalDungeonEmptyFreeCardCommand};
                    return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(command is LocalDungeonEmptyFreeCardCommand?LocalDungeonSettlementStatus.EmptyCard:
                        command is LocalDungeonCardLayoutCommand?LocalDungeonSettlementStatus.Layout:LocalDungeonSettlementStatus.Scroll,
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
    private async ValueTask<CommandEffect> ExitAsync(LocalDungeonSettlementExitCommand command,CommandContext context,
        LocalAccountSnapshot account,LocalDungeonState run,LocalDungeonSettlementState? old,CancellationToken token)
    {
        CommandEffect Reject(string reason)=>new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Rejected,account,run,old,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId) || account.Selected is null)throw new LocalEntryLeaseException();
        var bytes=command.CompleteBody;
        if(bytes.IsDefaultOrEmpty || bytes.Length is not (2 or 3) || command.Option>3
            || bytes[0]!=command.Action || bytes[1]!=command.Option
            || !(command.Action==1 || command.Action==2 && bytes.Length==3 && bytes[2]==1))
            return Reject("Unsupported native settlement exit");
        string body=Convert.ToBase64String(command.CompleteBody.AsSpan());
        if(command.Action==1 && old?.Exited(account,run)==true)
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
        if(command.Action==1 && command.Option==1 && !old.LayoutSent)return Reject("Select-other exit before native card layout");
        if(command.Action==1 && command.Option==0 && account.Selected.Gameplay.Progression.Fatigue==0)return Reject("No fatigue available for a retry");
        var durable=await entryStore.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);
        if(durable.Selected?.Id!=account.Selected.Id || durable.Selected.Revision!=account.Selected.Revision)throw new LocalEntryLeaseException();
        var before=await assetsStore.ReadAssetsAsync(account,token);
        LocalDungeonSettlementRules.ReadEntry(account,before,run);
        if(!before.Receipts.TryGetValue(LocalDungeonSettlementRules.ResultKey(run),out var result) || result.Revision<=0)
            return Reject("Settlement result lacks a permanent receipt");
        // Native action2 synchronizes the selected window option. Only action1
        // performs the exit; this read-only acknowledgement cannot publish a
        // return, consume fatigue or prevent a later selection/actual exit.
        if(command.Action==2)
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ExitOptionConfirmed,account,run,old,before));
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
