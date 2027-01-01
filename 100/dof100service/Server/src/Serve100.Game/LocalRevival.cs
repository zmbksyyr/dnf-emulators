using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalPlayerDeath(ushort X,ushort Y,ushort RelatedActor,long Started,string Input);
public sealed record LocalPlayerDeathCommand(ushort X,ushort Y,ushort RelatedActor) : SessionCommand;
public sealed record LocalCoinRevivalCommand(ushort Target) : SessionCommand;
public sealed record LocalDungeonReturnCommand(bool Expired=false) : SessionCommand
{
    public Guid? OzmaRun {get;init;}
    public Guid? OzmaStageRun {get;init;}
    public Guid? FiendRun {get;init;}
    internal ILocalItemTemplates? TournamentItems {get;init;}
}
public sealed record LocalDungeonSelectionReturnCommand : SessionCommand;
public sealed record LocalDeathExpiryCommand(Guid Run,uint Cycle) : SessionCommand;
public sealed record LocalTownRecovery(Guid Owner,long Epoch,ushort CharacterId,Guid RunId) : IModuleState
{
    public static LocalTownRecovery Empty { get; }=new(Guid.Empty,0,0,Guid.Empty);
    // Cancelling an authorized selector never left the ready town's asset owner.
    // Its pending projection still blocks another dungeon entry until native C35.
    public bool SelectorOnly { get; init; }
    public uint OzmaRetreatDungeon { get; init; }
    public bool TutorialReturn { get; init; }
    public bool TutorialStageConfirmed { get; init; }
    public bool AtTutorialReturn(LocalAccountSnapshot account)=>TutorialReturn&&!SelectorOnly&&Current(account)
        &&account.Selected is {Gameplay.Tutorial:{Completed:true} opening} actor
        &&LocalTownRules.Point(actor)==opening.ReturnPoint;
    internal bool MatchesOwner(LocalAccountSnapshot account)=>RunId!=Guid.Empty && Owner==account.OwnerGuid
        && Epoch==account.Epoch && CharacterId==account.Selected?.Id;
    public bool Current(LocalAccountSnapshot account)=>MatchesOwner(account) && account.Phase==LocalEntryPhase.TownReady;
}
public enum LocalTownRecoverySignal { Position,OpeningStage31,OpeningTownSync }
public sealed record LocalTownRecoveryConfirmedCommand(LocalTownRecoverySignal Signal=LocalTownRecoverySignal.Position,
    Guid TutorialRun=default) : SessionCommand;
public sealed record LocalTownRecoveryOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,bool Restored) : IModuleOutcome
{
    public LocalTownRecovery? Pending {get;init;}
    public bool TutorialReturn {get;init;}
    public string Status=>Restored?"Restored":Pending is not null?"OpeningStageConfirmed":"Ignored";
    public ImmutableArray<IModuleState> StateChanges=>Restored && Assets is not null?[Assets,LocalTownRecovery.Empty]:
        Pending is {} pending?[pending]:[];
}
public enum LocalRevivalStatus { Dead, Revived, Replay, Returned, Ignored, Rejected }
public sealed record LocalRevivalOutcome(LocalRevivalStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,LocalDungeonState Run,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public LocalTownRecovery? Recovery { get; init; }
    public bool CancelledSelector { get; init; }
    public LocalOculusState? Oculus { get; init; }
    public LocalRaidState? Raid { get; init; }
    public LocalChannelState? RaidChannel {get;init;}
    public LocalBlackCrowState? BlackCrow { get; init; }
    // A failed-run death return publishes the client's weakened condition after
    // the town actor has been rebuilt; 100 would clear it instead of applying
    // weakness. A cleared run returns at full health and never carries it.
    public byte? WeaknessCondition { get; init; }
    public bool DeathReviveNotice { get; init; }
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            if(!Apply || Assets is null)return [];
            ImmutableArray<IModuleState> changes=Recovery is null?[Account,Assets,Run]:[Account,Assets,Run,Recovery];
            if(CancelledSelector)changes=changes.Add(LocalDungeonSettlementState.Empty);
            if(Raid is {} raid)changes=changes.Add(raid);
            if(RaidChannel!=null)changes=changes.Add(RaidChannel);
            if(BlackCrow is {} crow)changes=changes.Add(crow);
            return Oculus is {} party?changes.Add(party):changes;
        }
    }
}
public static class LocalRevivalRules
{
    public static bool Active(LocalAccountSnapshot account,LocalDungeonState run)=>run.Current(account)
        && run.Phase==LocalDungeonPhase.Ready && run.RunId!=Guid.Empty && run.Definition is not null;
    // CH78 keeps a fallen actor in the battle until revival, C42 or the raid deadline.
    public static bool UsesDeathTimer(LocalDungeonState run)=>run.Definition?.SpiritHeaven is null
        &&run is not {Gate:LocalOzmaGuide.Gate,Definition.Id:>=LocalOzmaRun.Fork and <=LocalOzmaRun.Throne};
    public static bool Due(LocalDungeonState run,long now,long frequency)=>run.Death is {} death&&UsesDeathTimer(run)
        && frequency>0 && now>=death.Started && (now-death.Started)/(double)frequency>=(run.Definition?.Abaddon==true?3.5:run.Gate==LocalSirocoRun.Gate?20:10);
    public const byte DeathWeaknessCondition=10;
    public static string Input(LocalDungeonState run,LocalPlayerDeathCommand command)=>JsonSerializer.Serialize(new
    {Version=1,run.RunId,run.CharacterId,Room=run.Room??run.Definition!.Start,run.DeathCycle,command.X,command.Y,command.RelatedActor});
}

// Self-reported player death is an explicit local forfeiture policy. It never
// proves a monster death, completes a task or grants a drop/clear reward.
public sealed class LocalRevivalExecutor(ILocalAssetsStore store,ICommandExecutor inner,
    Func<long>? clock=null,TimeProvider? staminaTime=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is LocalSoloSkillCommand skill)
            return LocalSoloSkills.Record(skill,context,Environment.TickCount64);
        if(command is LocalStaminaCommand stamina)
            return await LocalTownStamina.Execute(store,context,stamina,staminaTime??TimeProvider.System,token);
        if(command is LocalTownRecoveryConfirmedCommand confirmation)
        {
            var current=context.Snapshot.Get<LocalAccountSnapshot>();
            var recovery=context.Snapshot.Get<LocalTownRecovery>();
            var active=context.Snapshot.Get<LocalDungeonState>();
            if(current is null || recovery is null || !recovery.Current(current)
                || !LocalEntryRules.Owns(current,context.SessionId) || active is {Phase:not LocalDungeonPhase.Idle})
                return new("LocalTownRecovery",new LocalTownRecoveryOutcome(current??LocalAccountSnapshot.Empty(context.SessionId),null,false));
            // Native tutorial return already sent the actor and inventory with ACK42. Some
            // clients finish stage 31 and C120 without reporting a new position until they move.
            if(confirmation.Signal!=LocalTownRecoverySignal.Position)
            {
                if(confirmation.TutorialRun!=recovery.RunId||!recovery.AtTutorialReturn(current)
                    ||context.Snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town})
                    return new("LocalTownRecovery",new LocalTownRecoveryOutcome(current,null,false));
                if(confirmation.Signal==LocalTownRecoverySignal.OpeningStage31)
                    return new("LocalTownRecovery",new LocalTownRecoveryOutcome(current,null,false)
                        {Pending=recovery with {TutorialStageConfirmed=true}});
                if(confirmation.Signal!=LocalTownRecoverySignal.OpeningTownSync||!recovery.TutorialStageConfirmed)
                    return new("LocalTownRecovery",new LocalTownRecoveryOutcome(current,null,false));
            }
            var durableAssets=await store.ReadAssetsAsync(current,token);
            LocalAssetsRules.Validate(durableAssets,current);
            return new("LocalTownRecovery",new LocalTownRecoveryOutcome(current,durableAssets,true)
                {TutorialReturn=recovery.TutorialReturn&&current.Selected?.Gameplay.Tutorial?.Completed==true});
        }
        if(command is not (LocalPlayerDeathCommand or LocalCoinRevivalCommand or LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand or LocalDeathExpiryCommand))
            return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalRevivalStatus status,string? reason=null)=>new("LocalRevival",new LocalRevivalOutcome(status,account,assets,run,Reason:reason));
        if(command is LocalDungeonReturnCommand {FiendRun:{} waveRun}
            &&(run.FiendWave?.Visit!=waveRun||run.RunId!=waveRun||run.DungeonCleared||!run.Current(account)))
            return Result(LocalRevivalStatus.Ignored,"Obsolete Fiend War wave return");
        if(command is LocalDungeonReturnCommand {OzmaRun:{} finished}
            &&(finished==Guid.Empty||run.RunId!=finished||!LocalRaid.IsGate(run.Gate)||!run.DungeonCleared
                ||run.Gate!=LocalOzmaGuide.Gate&&context.Snapshot.Get<LocalRaidState>()?.LastRun!=finished
                ||assets?.Receipts.ContainsKey(LocalRaid.ClearKey(run))!=true))
            return Result(LocalRevivalStatus.Ignored,"Obsolete raid return");
        // 阶段结算可以打断另一小队尚在加载的地图，但必须已经记入该成员的阶段回执。
        if(command is LocalDungeonReturnCommand {OzmaStageRun:{} stage}
            &&(run.Gate!=LocalOzmaGuide.Gate||!run.Current(account)||run.RunId!=stage
                ||context.Snapshot.Get<LocalRaidState>() is not {ValidOzma:true,Guide.Phase:1} team
                ||assets?.Receipts.ContainsKey(LocalOzmaRun.Key(team.LastRun))!=true))
            return Result(LocalRevivalStatus.Ignored,"Obsolete Ozma stage return");
        if(command is (LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand) && LocalEntryRules.Owns(account,context.SessionId)
            && run.Phase==LocalDungeonPhase.Idle && context.Snapshot.Get<LocalTownRecovery>() is {} pendingReturn && pendingReturn.Current(account))
        {
            // Native timeout and the server clock can request the same return.
            // Recheck the durable lease and replay only teardown while awaiting C35.
            assets=await store.ReadAssetsAsync(account,token);
            return Result(LocalRevivalStatus.Returned,"Already awaiting native town confirmation");
        }
        if(command is LocalDungeonSelectionReturnCommand)
        {
            // C132 cancels the native selector before entry. It has no run,
            // settlement or fatigue charge and must not apply the loaded-run
            // return's HP/MP recovery policy.
            // The native client also cancels after a rejected C15/C16. No
            // selector permission was published then, but its local scene
            // still needs the same 23/24 teardown and real C35 barrier.
            bool unopened=run==LocalDungeonState.Empty && account.Phase==LocalEntryPhase.TownReady;
            if(!LocalEntryRules.Owns(account,context.SessionId) || !unopened && (!run.Current(account)
                || run.Phase!=LocalDungeonPhase.Selecting || run.Definition is not null || run.RunId!=Guid.Empty))
                return Result(LocalRevivalStatus.Rejected,"No current dungeon selector to cancel");
            assets=await store.ReadAssetsAsync(account,token);
            var selected=account.Selected!;
            var next=selected with {State=0};
            var cancelled=await store.PrepareGameplayChangeAsync(account,assets,next,assets,token);
            // A selector has no run identity. This token identifies only its
            // pending native scene teardown and cannot qualify dungeon events.
            var recovery=new LocalTownRecovery(account.OwnerGuid,account.Epoch,selected.Id,Guid.NewGuid())
                {SelectorOnly=run.Phase==LocalDungeonPhase.Selecting};
            try
            {
                LocalPreparedGameplayProof.Validate(cancelled,account,assets,next,assets);
                return new("LocalRevival",Prepared:new Prepared(cancelled,LocalDungeonState.Empty,LocalRevivalStatus.Returned,
                    recovery,account,assets,run,true));
            }
            catch{cancelled.Dispose();throw;}
        }
        // A Lost Land timeout may arrive between C45 and C37. Permit only
        // village return, without pretending that the unloaded room is ready.
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalRevivalStatus.Rejected,"No current loaded run");
        bool landExpired=run.Definition?.Id==LocalLostLandRun.Dungeon
            &&LocalLostLandSession.Current(context.Snapshot) is {} land&&(land.Ended||land.Run.Time.Expired);
        // C40 is a one-way report. A stale report after N31 must not retire
        // the connection before C46/C42 can complete the return.
        if(landExpired&&command is LocalPlayerDeathCommand)return Result(LocalRevivalStatus.Ignored,"Late death after Lost Land expiry");
        if(landExpired&&command is LocalCoinRevivalCommand)return Result(LocalRevivalStatus.Rejected,"Lost Land has expired");
        bool timedOut=LocalSemiRaidDeadline.Expired(context.Snapshot,account,run,DateTimeOffset.UtcNow);
        if(timedOut&&command is LocalPlayerDeathCommand)return Result(LocalRevivalStatus.Ignored,"Late death after semi-raid expiry");
        if(timedOut&&command is LocalCoinRevivalCommand)return Result(LocalRevivalStatus.Rejected,"Semi-raid has expired");
        bool road=LocalRoad.Is(run.Definition?.Id??0)&&run.Current(account);
        bool loadingReturn=(landExpired||timedOut||road||command is LocalDungeonReturnCommand {OzmaStageRun:not null} or LocalDungeonReturnCommand {FiendRun:not null}||run.MockBattle!=null&&run.Current(account))&&command is LocalDungeonReturnCommand&&run.Phase==LocalDungeonPhase.Loading;
        if(!loadingReturn&&!LocalRevivalRules.Active(account,run))return Result(LocalRevivalStatus.Rejected,"No current loaded run");
        if(LocalAbaddonMechanicsRules.Failed(run)&&command is not (LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand))
            return Result(LocalRevivalStatus.Ignored,"Abaddon failure is awaiting village return");
        if(command is LocalPlayerDeathCommand or LocalCoinRevivalCommand
            && context.Snapshot.Get<LocalDungeonSettlementState>() is {} settlement && settlement.Current(account,run))
        {
            if(command is not LocalPlayerDeathCommand)
                return Result(LocalRevivalStatus.Rejected,"The completed run is already in settlement");
            // Native C40 may arrive after C117/C46 when a remaining attack kills
            // the local player. Preserve the committed clear and card plans;
            // ignoring this report grants no death, revival or reward fact.
            // Re-read even a cached snapshot to fence a replaced durable owner.
            assets=await store.ReadAssetsAsync(account,token);
            try
            {
                var entry=LocalDungeonSettlementRules.ReadEntry(account,assets,run);
                if(settlement.ResultSent)LocalDungeonSettlementRules.ReadResult(assets,run,entry);
            }
            catch(InvalidDataException ex){return Result(LocalRevivalStatus.Rejected,ex.Message);}
            return Result(LocalRevivalStatus.Ignored,"Late player death after committed settlement");
        }
        if((LocalWisdomRules.Supported(run.Definition?.Id)||LocalRubyCurse.Supported(run.Definition?.Id??0)
                ||run.Gate==LocalSirocoChallenge.Gate)
            &&run.DungeonCleared&&command is LocalPlayerDeathCommand)
        {
            assets=await store.ReadAssetsAsync(account,token);
            try
            {
                if(LocalRubyCurse.Supported(run.Definition?.Id??0))_=LocalRubyCurse.RequireClear(account,assets,run);
                else if(run.Gate==LocalSirocoChallenge.Gate)_=LocalSirocoChallenge.RequireClear(account,assets,run);
                else LocalWisdomRules.RequireClear(account,assets,run);
            }
            catch(InvalidDataException ex){return Result(LocalRevivalStatus.Rejected,ex.Message);}
            return Result(LocalRevivalStatus.Ignored,"Late player death after committed special clear");
        }
        if(LocalRaid.IsGate(run.Gate)&&run.DungeonCleared&&command is LocalPlayerDeathCommand
            &&(run.Gate==LocalOzmaGuide.Gate||context.Snapshot.Get<LocalRaidState>()?.LastRun==run.RunId)
            &&assets?.Receipts.ContainsKey(LocalRaid.ClearKey(run))==true)
            return Result(LocalRevivalStatus.Ignored,"Late player death after committed raid clear");
        long now=(clock??Stopwatch.GetTimestamp)();
        if(command is LocalDeathExpiryCommand expiry && (expiry.Run!=run.RunId||expiry.Cycle!=run.DeathCycle||!LocalRevivalRules.Due(run,now,Stopwatch.Frequency)))
            return Result(LocalRevivalStatus.Ignored);
        if(assets is null || !assets.Current(account))assets=await store.ReadAssetsAsync(account,token);
        var character=account.Selected!;
        if(!character.Gameplay.Initialized)return Result(LocalRevivalStatus.Rejected,"Gameplay profile is not initialized");
        var progression=character.Gameplay.Progression;
        LocalRevivalStatus status;LocalDungeonState nextRun;LocalAssetsSnapshot nextAssets=assets;
        switch(command)
        {
            case LocalPlayerDeathCommand death:
                // 客户端 03DB63EC：RelatedActor 按副本属性取值，可以是击杀者或场景里记录的角色编号，普通副本才是 0。
                // 它只随死亡收据保存，不参与判定。
                if(run.Death is not null)return LocalRevivalRules.Input(run,death)==run.Death.Input?Result(LocalRevivalStatus.Replay):Result(LocalRevivalStatus.Rejected,"Conflicting death report");
                nextRun=run with {DeathCycle=checked(run.DeathCycle+1),LastRevived=false};
                string input=LocalRevivalRules.Input(nextRun,death);
                nextRun=nextRun with {Death=new(death.X,death.Y,death.RelatedActor,now,input)};
                nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),new($"death:{run.RunId:N}:{nextRun.DeathCycle}",input,"self-forfeit-hp0"));
                progression=progression with {Hp=0};status=LocalRevivalStatus.Dead;break;
            case LocalCoinRevivalCommand when run.Definition?.GriefFloor>0:
                return Result(LocalRevivalStatus.Rejected,"Grief tower PVF prohibits coin revival");
            case LocalCoinRevivalCommand when run.Definition?.GraveFloor>0:
                return Result(LocalRevivalStatus.Rejected,"Grave tower PVF prohibits coin revival");
            case LocalCoinRevivalCommand revive when run.Definition?.Abaddon!=true:
                if(LocalRubyCurse.Supported(run.Definition!.Id))return Result(LocalRevivalStatus.Rejected,"Ruby PVF prohibits coin revival");
                if(revive.Target!=character.Id)return Result(LocalRevivalStatus.Rejected,"Revival target is not the current player");
                if(run.Death is null)return Result(run.LastRevived?LocalRevivalStatus.Replay:LocalRevivalStatus.Rejected,"Player is not dead");
                if(run.Gate==LocalSirocoRun.Gate&&run.DeathCycle>(run.Definition.Id>=100000343?4:6))
                    return Result(LocalRevivalStatus.Rejected,"Siroco raid revival limit reached");
                if(run.Gate==LocalSirocoChallenge.Gate&&run.DeathCycle>LocalSirocoChallenge.Coins)
                    return Result(LocalRevivalStatus.Rejected,"Siroco challenge revival limit reached");
                if(run.Gate==LocalWeiyangRules.Gate&&run.DeathCycle>LocalWeiyangRules.CoinLimit(run.Definition.WeiyangOptions))
                    return Result(LocalRevivalStatus.Rejected,"Weiyang compass revival limit reached");
                if(LocalRevivalRules.Due(run,now,Stopwatch.Frequency))goto default;
                if(assets.Coin<=0)return Result(LocalRevivalStatus.Rejected,"No revival coin");
                nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(Coin:-1),new($"revive:{run.RunId:N}:{run.DeathCycle}",run.Death.Input,"coin:-1;hp/mp:maximum"));
                progression=progression with {Hp=checked((uint)character.Stats.Get("hp_max")),Mp=checked((uint)character.Stats.Get("mp_max"))};
                nextRun=run with {Death=null,LastRevived=true};status=LocalRevivalStatus.Revived;break;
            case LocalCoinRevivalCommand when run.Definition?.Abaddon==true:
            case LocalDeathExpiryCommand when run.Definition?.Abaddon==true:
                if(command is LocalCoinRevivalCommand automatic)
                {
                    if(automatic.Target!=character.Id)return Result(LocalRevivalStatus.Rejected,"Revival target is not the current player");
                    if(run.Death is null)return Result(run.LastRevived?LocalRevivalStatus.Replay:LocalRevivalStatus.Rejected,"Player is not dead");
                    if(!LocalRevivalRules.Due(run,now,Stopwatch.Frequency))return Result(LocalRevivalStatus.Rejected,"Abaddon automatic revival is not due");
                }
                LocalAbaddonRules.RequireEntry(assets,run);
                nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),new($"abaddon-revive:{run.RunId:N}:{run.DeathCycle}",
                    run.Death!.Input,"automatic;coin:0;hp/mp:maximum"));
                progression=progression with {Hp=checked((uint)character.Stats.Get("hp_max")),Mp=checked((uint)character.Stats.Get("mp_max"))};
                nextRun=run with {Death=null,LastRevived=true};status=LocalRevivalStatus.Revived;break;
            default:
                nextRun=LocalDungeonState.Empty;status=LocalRevivalStatus.Returned;
                progression=progression with {Hp=checked((uint)character.Stats.Get("hp_max")),Mp=checked((uint)character.Stats.Get("mp_max"))};break;
        }
        if(status==LocalRevivalStatus.Returned&&command is LocalDungeonReturnCommand {TournamentItems:{} tournamentItems})
        {
            // Both C42 and C72 return through this transaction. A preview never issues a reward.
            assets=nextAssets=await store.ReadAssetsAsync(account,token);
            try
            {
                if(assets.Receipts.ContainsKey(LocalTournamentRules.ClaimKey(run)))
                    LocalTournamentRules.RequireClaim(account,assets,run);
                else
                    (character,nextAssets)=LocalTournamentRules.PlanClaim(account,assets,run,tournamentItems,0,
                        LocalTournamentRules.Proof(account,assets,run));
            }
            catch(InvalidDataException error){return Result(LocalRevivalStatus.Rejected,error.Message);}
        }
        var nextCharacter=character with {Revision=checked(character.Revision+1),State=status==LocalRevivalStatus.Returned?(byte)0:character.State,
            Gameplay=character.Gameplay with {Progression=progression,
                // Clear only with the committed revival, never a death report,
                // refused/replayed revive, or an unproved town/floor event.
                PotionCooldowns=status==LocalRevivalStatus.Revived
                    ?LocalExperienceItemRules.RevivalCooldowns(character.Gameplay):character.Gameplay.PotionCooldowns}};
        if(status==LocalRevivalStatus.Returned&&run.Death!=null&&!run.DungeonCleared)
            nextCharacter=nextCharacter with {Gameplay=nextCharacter.Gameplay with {Weakness=LocalTownWeakness.Begin()}};
        if(status==LocalRevivalStatus.Returned&&run.Phase==LocalDungeonPhase.Ready&&run.MockBattle==null&&!road)
            nextCharacter=LocalTitleQuestRules.ReturnToTown(nextCharacter);
        if(status==LocalRevivalStatus.Revived&&nextAssets.Coin==assets.Coin-1)
            nextCharacter=LocalTitleQuestRules.DimensionCoins(nextCharacter,run,nextAssets);
        if(status==LocalRevivalStatus.Dead||status==LocalRevivalStatus.Revived&&nextAssets.Coin<assets.Coin)
            nextCharacter=LocalTitleDungeon.RaidFailure(nextCharacter,context.Snapshot.Get<LocalRaidState>(),run,
                spentCoin:status==LocalRevivalStatus.Revived);
        bool sirocoReturn=status==LocalRevivalStatus.Returned&&run.Gate==LocalSirocoChallenge.Gate&&run.DungeonCleared
            &&run.Definition?.Id==LocalSirocoChallenge.Last;
        if(sirocoReturn)nextCharacter=nextCharacter with {Town=40,Area=3,X=925,Y=158};
        var write=sirocoReturn?await store.PrepareSirocoReturnAsync(account,assets,nextCharacter,run,token)
            :await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,nextAssets,token);
        // Mock battle returns to its lobby. The next C15/C16 can arrive without
        // a town movement (C35), so finish recovery in the same return commit.
        var pending=status!=LocalRevivalStatus.Returned?null:run.MockBattle!=null||road?LocalTownRecovery.Empty:
            new LocalTownRecovery(account.OwnerGuid,account.Epoch,character.Id,run.RunId)
        {
            TutorialReturn=command is LocalDungeonReturnCommand {Expired:false} && run.Gate==LocalTutorialRules.Gate
                && character.Gameplay.Tutorial is {Completed:false} opening && run.Definition?.Id==opening.Dungeon
        };
        try
        {
            if(nextCharacter.Gameplay.Mailbox==account.Selected!.Gameplay.Mailbox)
                LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,nextAssets);
            else LocalCommerceExecutor.ValidatePrepared(account,assets,nextCharacter,
                LocalBattlePassGameplayProgress.Normalize(write,account,assets,nextCharacter,nextAssets),write.ProposedAccount,write.ProposedAssets);
            bool deathReturn=status==LocalRevivalStatus.Returned&&run.Death is not null;
            bool failedRun=status==LocalRevivalStatus.Returned&&!run.DungeonCleared;
            // CH78 starts its retry delay at camp return, including voluntary retreats.
            LocalRaidState? camp=null;
            if(status==LocalRevivalStatus.Dead&&run.Gate==LocalOzmaGuide.Gate
                &&context.Snapshot.Get<LocalRaidState>() is {ValidOzma:true,Guide.Normal:false} active)
                camp=active with {GuideDeaths=checked((ushort)(active.GuideDeaths+1))};
            if(status==LocalRevivalStatus.Dead&&run.Gate==LocalClassicRaidRun.FiendGate
                &&context.Snapshot.Get<LocalRaidState>() is {ValidClassic:true,Channel:45,Finished:false} battle)
                camp=battle with {GuideDeaths=checked((ushort)(battle.GuideDeaths+1))};
            // 真人小队由目录在最后一人离图时释放。单人随本次回城事务发布。
            if(failedRun&&run.FiendWave!=null&&context.Snapshot.Get<LocalRaidState>() is
                {ValidClassic:true,Timer:{} timer,Classic:{Prey:false,Single:false} fieldRun} waveRaid)
                camp=run.RaidSquad!=null?waveRaid:waveRaid with {Classic=fieldRun.Retreat(run.RunId,timer.Elapsed(TimeProvider.System))};
            if(failedRun&&command is LocalDungeonReturnCommand {Expired:false}&&run.Gate==LocalOzmaGuide.Gate
                &&context.Snapshot.Get<LocalRaidState>() is {ValidOzma:true,Guide.Normal:false} raid)
            {
                pending=pending! with {OzmaRetreatDungeon=run.Definition!.Id};
                camp=raid with {Guide=raid.Guide with {RetryAfter=DateTimeOffset.UtcNow.AddSeconds(20)},Sanity=Math.Min(raid.SanityLimit,raid.Sanity+10u)};
            }
            // An island return leaves the wing. Staying on it would board the next eligible stop automatically.
            LocalChannelState? returning=null;
            if(status==LocalRevivalStatus.Returned&&run.Gate==LocalClassicRaidRun.PreyGate
                &&context.Snapshot.Get<LocalRaidState>() is {ValidClassic:true,Classic.Prey:true} flight
                &&context.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.Prey} channel)
                returning=channel with {Position=flight.Finished?LocalRaid.Waiting(channel.Kind):new(59,3,1164,176,5),LastTransition=null};
            // 漩涡只在攻坚结束后回基地。仍在战斗的队友也等自己的回城流程再切区。
            if(status==LocalRevivalStatus.Returned&&run.Gate==LocalClassicRaidRun.FiendGate
                &&context.Snapshot.Get<LocalRaidState>() is {ValidClassic:true,Classic:{Prey:false,Finished:true} fiend}
                &&context.Snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.Fiendwar} field)
                returning=field with {Position=LocalRaid.Waiting(field.Kind,fiend.Single),LastTransition=null};
            return new("LocalRevival",Prepared:new Prepared(write,nextRun,status,pending,account,assets,run,false,
                failedRun&&deathReturn?LocalRevivalRules.DeathWeaknessCondition:null,deathReturn,camp,returning));}
        catch{write.Dispose();throw;}
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalDungeonState run,LocalRevivalStatus status,LocalTownRecovery? recovery,
        LocalAccountSnapshot before,LocalAssetsSnapshot assets,LocalDungeonState oldRun,bool cancelledSelector=false,
        byte? weaknessCondition=null,bool deathReviveNotice=false,LocalRaidState? raid=null,LocalChannelState? returning=null) : IPreparedCommandEffect
    {
        public CommandEffect Success { get; }=new("LocalRevival",new LocalRevivalOutcome(status,write.ProposedAccount,write.ProposedAssets,run,true)
            {Recovery=recovery,CancelledSelector=cancelledSelector,WeaknessCondition=weaknessCondition,DeathReviveNotice=deathReviveNotice,Raid=raid,RaidChannel=returning});
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){write.Dispose();return new("LocalRevival",
            new LocalRevivalOutcome(LocalRevivalStatus.Rejected,before,assets,oldRun,Reason:"Commit rolled back"));}}
        public void Dispose()=>write.Dispose();
    }
}
