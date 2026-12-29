using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalDungeonSaveStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonStepAsync(LocalDungeonSaveWindow window,LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalBattlePassCombatProof? combat,
        (LocalDungeonState Run,LocalDungeonRoom Room,ushort Actor)? partyKill,CancellationToken token);
    Task SaveDungeonWindowAsync(LocalDungeonSaveWindow window);
}

// FreshRoot/CharStore.cs SaveFile / ScheduleSaveLocked(120) / FlushPendingSave.
// 只有会话单读队列能操作这个窗口。首次发布开始计时，不因连杀延长；期间不保留连接或写锁。
// 先发布再落库，硬崩溃可能回滚最后一批。每笔独立版本、回执和进度与最终角色状态同事务提交。
public sealed class LocalDungeonSaveWindow
{
    public const int DelayMilliseconds=120;
    private readonly Action<LocalDungeonSaveWindow> _schedule;
    private ILocalDungeonSaveStore? _store;
    private long _due;
    internal LocalDungeonSaveWindow(Action<LocalDungeonSaveWindow> schedule)=>_schedule=schedule;
    public LocalAccountSnapshot? Original {get;private set;}
    public LocalAssetsSnapshot? Before {get;private set;}
    public LocalAccountSnapshot? Latest {get;private set;}
    public LocalAssetsSnapshot? Assets {get;private set;}
    private readonly List<string> _keys=[];
    private readonly List<LocalActivityFact> _facts=[];
    private Action? _saved;
    public void AfterSave(Action record)
    {
        if(Pending)_saved+=record;
        else record();
    }
    public ImmutableArray<string> Keys=>[.._keys];
    public ImmutableArray<LocalActivityFact> Facts=>[.._facts];
    internal bool Due=>Environment.TickCount64>=_due;
    internal bool Pending=>_store!=null;

    public void Append(ILocalDungeonSaveStore store,LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAccountSnapshot latest,LocalAssetsSnapshot assets,ImmutableArray<string> keys,ImmutableArray<LocalActivityFact> facts)
    {
        if(_store==null)
        {
            Original=account;Before=before;_store=store;
            _due=Environment.TickCount64+DelayMilliseconds;
            _schedule(this);
        }
        else if(_store!=store||!ReferenceEquals(Latest,account)||!ReferenceEquals(Assets,before))throw new LocalEntryLeaseException();
        Latest=latest;Assets=assets;
        _keys.AddRange(keys);_facts.AddRange(facts);
    }
    public async Task FlushAsync()
    {
        if(_store==null)return;
        var store=_store;
        _store=null;
        try{await store.SaveDungeonWindowAsync(this);}
        catch(Exception ex){throw new DungeonSaveException(ex);}
        var saved=_saved;
        Original=Latest=null;Before=Assets=null;_saved=null;
        _keys.Clear();_facts.Clear();
        saved?.Invoke();
    }

    internal static bool Ordinary(SessionCommand command,SessionSnapshot snapshot)
    {
        if(snapshot.Get<LocalDungeonState>() is not {Phase:LocalDungeonPhase.Ready,DungeonCleared:false,
                Death:null,SoloLesson:null,InCinematicLayer:false,InCinematicPrelude:false,
                Scene:{} room,Definition:{Tournament:null}} run
            ||snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.Oculus}
            ||snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} actor} account
            ||!run.Current(account)||snapshot.Get<LocalAssetsSnapshot>() is not {} assets||!assets.Current(account)
            ||!run.PendingBossCleanup.IsEmpty||LocalDungeonStoryScene.IsEnding(run))return false;
        if(command is LocalDungeonPickupCommand pickup)
            return run.GroundDrops.TryGetValue(pickup.ObjectKey,out var drop)&&drop.Reward is {GoldenSand:false,Artifact:null,Weiyang:null}
                &&drop.RoomX==room.X&&drop.RoomY==room.Y;
        if(command is not LocalDungeonDeathCommand {GmAuthorized:false,ActorKey:>0 and <ushort.MaxValue} death
            ||death.ReportedOwnerKey!=actor.Id&&!run.PartyActors.Contains(death.ReportedOwnerKey)||!LocalDungeonCombatRules.BodyMatches(death))return false;
        ushort id=(ushort)death.ActorKey;
        int index=id-LocalDungeonNavigation.SceneActorBase(run);
        if(index<0||index>=room.Monsters.Length||room.PassiveObjectCodes.Contains(id)
            ||room.SpecialMaterials.Any(s=>s.Code==id)||run.GmApcs.Any(a=>a.Actor==id))return false;
        var monster=room.Monsters[index];
        if(monster is not {BlocksRoom:true,Dummy:false,AiScriptIndex:null,ElevatorController:false,JoustAnchor:null,StoryFriend:false}
            ||LocalDungeonCombatRules.IsBossCleanupReport(death,monster)
            ||LocalDungeonCinematicDestroy.SceneActor(room,monster)&&LocalDungeonCinematicDestroy.Rule(room,index) is not null)return false;
        // 清房可以留在窗口，通关是关键点，必须先落盘再结算。
        var next=run with {DeadActors=run.DeadActors.Add(id)};
        return !(LocalDungeonCombatRules.ClearsRoomOnDeath(run,next,room,false)&&LocalDungeonCombatRules.DungeonClearEvidence(next,room,false))
            &&!run.DeadActors.Contains(id)&&!assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(run,room,id));
    }
}

internal sealed class DungeonSaveException(Exception cause):Exception("Dungeon save failed. Retire the stale owner.",cause);
