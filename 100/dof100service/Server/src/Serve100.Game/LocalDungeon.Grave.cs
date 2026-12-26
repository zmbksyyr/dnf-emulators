using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;

namespace Serve100.Game;

public enum LocalGraveAction { View,Recover,End,Score }
public sealed record LocalGraveCommand(LocalGraveAction Action):SessionCommand;
public sealed record LocalGraveOutcome(bool Accepted,LocalGraveBoard? Board=null,LocalDungeonState? Run=null,
    LocalAccountSnapshot? Account=null,LocalAssetsSnapshot? Assets=null,long Mail=0):IModuleOutcome
{
    public string Status=>Accepted?"Accepted":"Rejected";
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            ImmutableArray<IModuleState> states=Run is null?[]:[Run];
            return Account is not null&&Assets is not null?states.Add(Account).Add(Assets):states;
        }
    }
}

public sealed partial class LocalDungeonExecutor
{
    private async ValueTask<CommandEffect> GraveMoveAsync(CommandContext context,LocalAccountSnapshot account,
        LocalDungeonState run,LocalDungeonMoveCommand move,CancellationToken token)
    {
        CommandEffect Reject(string reason)=>new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account,run,Reason:reason));
        var visit=run.GraveVisit!;
        var room=run.Room!;
        var now=DateTimeOffset.UtcNow;
        if(run.Phase!=LocalDungeonPhase.Ready||visit.Ended||move.X!=0||move.Y!=room.Y-1
            ||run.GraveEntry!.Period!=LocalOculusEntryRules.Periods(now).Week||assetsStore is null)
            return Reject("冥灵之塔当前不能上楼");
        if(room.Y==11)
        {
            var first=run.Definition!.Start;
            return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.RoomStarted,account,
                run with {Room=first,Visited=run.Visited.Add((first.X,first.Y)),Phase=LocalDungeonPhase.Loading,
                    GraveVisit=visit with {Loaded=0}},true));
        }
        if(!run.DungeonCleared||visit.Prize?.Run!=run.RunId||
            catalog.GraveFloor(run.GraveEntry.Floor+1) is not {} floor)return Reject("当前层尚未清场");
        var assets=await assetsStore.ReadAssetsAsync(account,token);
        var history=new LocalAbaddonHistory(run.CharacterId,account.Selected!.Name,assets.Receipts);
        var clear=LocalGraveRules.ReadClear(history,assets.Receipts[LocalGraveRules.ClearKey(run.RunId)]);
        if(clear.Floor+1!=floor.GraveFloor)return Reject("冥灵之塔层数与收据不一致");
        (floor,visit)=LocalGraveRules.Encounter(floor,visit);
        var space=context.Snapshot.Get<LocalDungeonActorSpace>()!;
        var allocation=space.ReserveContinuation(context.SessionId,floor);
        var plan=LocalGraveRules.Plan(assets,[history],history,account.Selected,Guid.NewGuid(),LocalGraveRules.Dungeon,run.Seed,floor,now);
        var next=run with {GraveVisit=visit,GraveEntry=plan.Entry,Definition=floor,RunId=plan.Entry.Run,Room=floor.Start,
            Phase=LocalDungeonPhase.Loading,ActorFirst=allocation.First,DeadActors=[],ClearedRooms=[],DeadPassiveObjects=[],
            InitializedRooms=[],Visited=[(floor.Start.X,floor.Start.Y)],DungeonCleared=false,ClearElapsedMilliseconds=0,
            StartedAtTimestamp=Stopwatch.GetTimestamp(),TitleGmKill=false,PendingBossCleanup=ImmutableDictionary<ushort,LocalDungeonPendingCleanup>.Empty};
        var charged=LocalAssetMutations.PlanChange(account,assets,[],[],new(),
            new(LocalGraveRules.EntryKey(next.RunId),JsonSerializer.Serialize(plan.Entry),"admitted"));
        charged=LocalGraveRules.RecordBonus(charged,next);
        var write=await assetsStore.PrepareGameplayChangeAsync(account,assets,account.Selected,charged,token);
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,assets,account.Selected,charged);
            return new("LocalDungeon",Prepared:new EntryPrepared(write,next,LocalDungeonStatus.RoomStarted,account,assets,run,allocation.Next));
        }
        catch{write.Dispose();throw;}
    }

    private async ValueTask<CommandEffect> GraveCommandAsync(LocalGraveCommand command,CommandContext context,
        LocalAccountSnapshot? account,LocalDungeonState run,CancellationToken token)
    {
        CommandEffect Reject()=>new("LocalGrave",new LocalGraveOutcome(false));
        if(assetsStore is null||account?.Selected is not {} character||!LocalEntryRules.Owns(account,context.SessionId)
            ||!LocalGraveRules.Allowed(character))return Reject();
        LocalDungeonState? ended=null;
        if(command.Action is LocalGraveAction.End or LocalGraveAction.Score)
        {
            if(!run.Current(account)||run.GraveVisit is not {} visit||run.GraveEntry is null||run.Phase!=LocalDungeonPhase.Ready)
                return Reject();
            ended=run with {GraveVisit=visit with {Ended=true}};
            if(command.Action==LocalGraveAction.End)return new("LocalGrave",new LocalGraveOutcome(true,Run:ended));
        }
        else if(command.Action==LocalGraveAction.Recover&&run.Current(account)&&run.GraveEntry is not null)return Reject();
        var now=DateTimeOffset.UtcNow;
        var all=await assetsStore.ReadAbaddonHistoryAsync(account,token);
        var board=LocalGraveRules.Board(all,character.Id,now);
        CommandEffect View()=>new("LocalGrave",new LocalGraveOutcome(true,board,ended));
        if(command.Action==LocalGraveAction.View||!all.Any(h=>h.Character==character.Id&&h.Receipts.Keys.Any(k=>k.StartsWith("grave-prize:",StringComparison.Ordinal))))return View();
        var assets=await assetsStore.ReadAssetsAsync(account,token);
        if(catalog.GraveFloor(1)?.GraveRewards is not {} table)return Reject();
        try
        {
            var mail=LocalGraveRules.Deliver(character,assets,table,now);
            if(mail.Mail==0)return View();
            var write=await assetsStore.PrepareGameplayChangeAsync(account,assets,mail.Character,mail.Assets,token);
            try
            {
                LocalCommerceExecutor.ValidatePrepared(account,assets,mail.Character,
                    LocalBattlePassGameplayProgress.Normalize(write,account,assets,mail.Character,mail.Assets),write.ProposedAccount,write.ProposedAssets);
                var done=new CommandEffect("LocalGrave",new LocalGraveOutcome(true,board,ended,write.ProposedAccount,write.ProposedAssets,mail.Mail));
                return new("LocalGrave",Prepared:new LocalDungeonPreparedEffect(write,done,Reject()));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException){return Reject();}
        catch(LocalEntryPersistenceException){return Reject();}
    }
}
