using System.Buffers.Binary;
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
    public uint NextOrdinaryDungeon {get;init;}
    public ushort ExitStoryQuest { get; init; }
    public int ExitGate { get; init; }
    internal LocalWisdomRetry? WisdomRetry {get;init;}
    public bool PaidCardRevealed { get; init; }
    public bool TournamentExit {get;init;}
    public bool SoloLessonExit {get;init;}
    public bool OculusMovieCompleted {get;init;}
    public long? FreeCardOpenedAt {get;init;}
    public bool FreeCardTimeoutBlocked {get;init;}
    public bool Current(LocalAccountSnapshot account,LocalDungeonState run)=>Owner==account.OwnerGuid && Epoch==account.Epoch
        && CharacterId==account.Selected?.Id && RunId==run.RunId && run.Current(account);
    public bool Exited(LocalAccountSnapshot account,LocalDungeonState run)=>Owner==account.OwnerGuid && Epoch==account.Epoch
        && CharacterId==account.Selected?.Id && ExitOption is not null && run.Phase==LocalDungeonPhase.Idle;
    public bool WeiyangTownReturn()=>ResultSent && ExitOption==2 && ExitGate==LocalWeiyangRules.Gate
        && LocalWeiyangRules.IsEntrance(ExitDungeon);
}
public sealed record LocalDungeonBossConfirmationCommand(ushort Actor,ushort ReportedOwnerKey,ImmutableArray<byte> CompleteBody) : SessionCommand;
public sealed record LocalDungeonCinematicClearCommand : SessionCommand;
public sealed record LocalDungeonTryConfirmPendingCommand : SessionCommand;
public sealed record LocalDungeonPendingConfirmation(ushort Actor,ImmutableArray<byte> CompleteBody);
public sealed record LocalDungeonPendingConfirmationState(Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    byte RoomX,byte RoomY,uint MapId,string ResourceHash,uint DeathCycle,ImmutableArray<LocalDungeonPendingConfirmation> Confirmations) : IModuleState
{
    public static LocalDungeonPendingConfirmationState Empty { get; }=new(Guid.Empty,0,0,Guid.Empty,0,0,0,"",0,[]);
    public bool Current(LocalAccountSnapshot account,LocalDungeonState run)=>!Confirmations.IsDefaultOrEmpty
        && Confirmations.Length<=byte.MaxValue && Owner==account.OwnerGuid && Epoch==account.Epoch
        && CharacterId==account.Selected?.Id && RunId==run.RunId && RunId!=Guid.Empty && run.Current(account)
        && run.Phase==LocalDungeonPhase.Ready && run.Death is null && DeathCycle==run.DeathCycle
        && account.Selected is {Gameplay.Initialized:true} selected && selected.Gameplay.Progression.Hp>0
        && run.Definition?.ResourceHash==ResourceHash && (run.Definition is null?null:LocalWisdomStory.Room(run)) is {} room
        && room.X==RoomX && room.Y==RoomY && room.MapId==MapId;
}
public sealed record LocalDungeonPlayResultCommand(byte RankPoint,ImmutableArray<byte> CompleteBody) : SessionCommand;
public sealed record LocalOculusMovieCompletedCommand : SessionCommand;
public sealed record LocalDungeonCardScrollCommand : SessionCommand;
public sealed record LocalDungeonCardLayoutCommand : SessionCommand;
public sealed record LocalDungeonFreeCardCommand(byte Member=0,bool Automatic=false,ImmutableArray<byte> CompleteBody=default) : SessionCommand
{
    // 仅由风暴航路确认退出时设置，客户端 C71 不能指定场次或跳过翻牌面板。
    public Guid? StormExitRun {get;init;}
}
public sealed record LocalDungeonCardTimeoutCommand(Guid RunId,long OpenedAt) : SessionCommand;
public sealed record LocalDungeonPaidCardCommand(byte Member,ImmutableArray<byte> CompleteBody) : SessionCommand;
public sealed record LocalDungeonSettlementExitCommand(byte Action,byte Option,ImmutableArray<byte> CompleteBody) : SessionCommand;
public enum LocalDungeonSettlementStatus { Entered,EntryReplay,Completed,ResultReplay,Scroll,Layout,FreeCard,EmptyPaidCard,ChoicePreview,Exited,ExitReplay,Rejected,LeaseLost,PersistenceFailure,ObjectConfirmed,SirocoExitAcknowledged,PendingConfirmation,ConfirmationSkipped,PaidCard,ExitConfirmed,MovieCompleted,MovieReplay,CardTimeoutSkipped,RetiredWindow,NoResult,CardTimeoutBlocked }
public sealed record LocalDungeonSettlementReceiptInput(string Version,Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    uint Dungeon,byte Maze,uint BossMap,ushort BossActor,string ResourceHash,uint ElapsedMilliseconds,
    ImmutableArray<uint> MonsterExperienceTotals,string Body)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<LocalDungeonNamedExperience>? NamedExperience {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalOculusClearQualification? Oculus { get; init; }
}
public sealed record LocalDungeonSettlementReceiptResult(uint ElapsedMilliseconds,byte RankPoint,ImmutableArray<uint> MonsterExperienceTotals,
    uint ClearExperienceAward=0,[property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]LocalDungeonCardRewardPlan? FreeCardReward=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]LocalDungeonPaidCardRewardPlan? PaidCardReward=null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint RankExperienceAward {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<LocalDungeonNamedExperience>? NamedExperience {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonSpecialRewardPlan? SpecialReward { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalOculusClearRewardPlan? OculusReward { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonCompletionRewardPlan? CompletionReward { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonClearExperienceProof? ClearExperience { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalAbaddonFixedReward? AbaddonReward {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalAbaddonMail? AbaddonMail {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalAbaddonClearTimes? AbaddonTimes {get;init;}
}
public sealed record LocalDungeonFreeCardReceiptInput(string Version,Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    string ResultKey,byte Member,LocalDungeonCardRewardPlan Reward)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonSpecialRewardPlan? SpecialReward { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonCompletionRewardPlan? CompletionReward { get; init; }
}
public sealed record LocalDungeonFreeCardReceiptResult(uint Gold)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonCardLuckClaim? Luck {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalMailDeliveryReceipt? Mail {get;init;}
}
public sealed record LocalDungeonPaidCardReceiptInput(string Version,Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    string ResultKey,byte Member,string Body);
public sealed record LocalDungeonPaidCardReceiptResult(uint Cost,uint Gold,uint ItemCount)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonCardLuckClaim? Luck {get;init;}
}
public sealed record LocalDungeonPaidRewardReceiptInput(string Version,Guid Owner,long Epoch,ushort CharacterId,Guid RunId,
    string ResultKey,byte Member,string Body,LocalDungeonPaidCardRewardPlan Reward);
public sealed record LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus Result,LocalAccountSnapshot Account,
    LocalDungeonState Run,LocalDungeonSettlementState? Settlement,LocalAssetsSnapshot? Assets=null,
    LocalDungeonSettlementReceiptResult? Receipt=null,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public byte NoResultRankPoint {get;init;}
    public bool CardCapacityBlocked {get;init;}
    public bool FreeCardMailed {get;init;}
    /// <summary>牌面布局应答后要告诉客户端“再次挑战”能不能点；空表示不发。</summary>
    public bool? RetryAvailable {get;init;}
    public LocalLostLandEffects? Joann {get;init;}
    public LocalRevivalOutcome? Return { get; init; }
    public ushort ConfirmationActor { get; init; }
    public LocalDungeonPendingConfirmationState? PendingConfirmation { get; init; }
    public LocalOculusState? Oculus { get; init; }
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            if(!Apply)return [];
            ImmutableArray<IModuleState> changes=Settlement is null?[]:Return is {} returned
                ? (Settlement.ExitOption is 0 or 1 || Settlement.WeiyangTownReturn()
                    ? returned.StateChanges.Add(LocalTownRecovery.Empty) : returned.StateChanges).Add(Settlement)
                : Assets is null?[Settlement]:[Account,Assets,Settlement];
            if(PendingConfirmation is {} pending)changes=changes.Add(pending);
            if(Joann is {} potion)changes=changes.Add(potion);
            return Oculus is {} oculus?changes.Add(oculus):changes;
        }
    }
}

public static class LocalDungeonSettlementRules
{
    public const string SpecificPaidPolicy="PVFSpecificPaidCard/v1";
    public const string ChallengePremiumPolicyPrefix="LocalFarmingChallengeResourcePremium/v1";
    // The matched native phase4 displays four seconds (04D32391..04D323C7).
    // The local single-player server owns timeout selection; this clock starts
    // at the first C70, after Oculus movie completion, never at boss death.
    public static readonly TimeSpan FreeCardSelectionTime=TimeSpan.FromSeconds(4);
    public static readonly TimeSpan FreeCardRetryTime=TimeSpan.FromSeconds(5);
    public static bool CardTimeoutDue(LocalDungeonSettlementState? state,LocalDungeonState? run,TimeProvider time)
        =>state is {ResultSent:true,LayoutSent:true,EmptyCardRevealed:false,ExitOption:null,FreeCardOpenedAt:{} opened}
            && run is {DungeonCleared:true,Phase:LocalDungeonPhase.Ready} && state.RunId==run.RunId
            && time.GetElapsedTime(opened,time.GetTimestamp())>=(state.FreeCardTimeoutBlocked?FreeCardRetryTime:FreeCardSelectionTime);
    public const string Version="local100-settlement-v1-no-generated-card-awards";
    public static string EntryKey(LocalDungeonState run)=>$"dungeon-settlement:v1:{run.Owner:N}:{run.Epoch}:{run.CharacterId}:{run.RunId:N}:entry";
    public static string ResultKey(LocalDungeonState run)=>$"dungeon-settlement:v1:{run.Owner:N}:{run.Epoch}:{run.CharacterId}:{run.RunId:N}:result";
    public static string FreeCardKey(LocalDungeonState run)=>$"dungeon-free-card:v1:{run.Owner:N}:{run.Epoch}:{run.CharacterId}:{run.RunId:N}";
    public static string PaidCardKey(LocalDungeonState run)=>$"dungeon-empty-paid-card:v1:{run.Owner:N}:{run.Epoch}:{run.CharacterId}:{run.RunId:N}";
    public static LocalDungeonMonster ConfirmationTarget(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,LocalDungeonBossConfirmationCommand command)
    {
        var body=command.CompleteBody;
        if(body.IsDefault || body.Length is not (39 or 40) || BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan())!=command.ReportedOwnerKey
            || BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[2..])!=command.Actor
            || BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan()[4..])!=0 || body[12]!=0)
            throw new InvalidDataException("Object confirmation differs from its complete native input");
        if(!run.Current(account) || run.RunId==Guid.Empty || run.Phase!=LocalDungeonPhase.Ready || run.Death is not null
            || account.Selected is not {Gameplay.Initialized:true} selected || selected.Gameplay.Progression.Hp==0
            || !assets.Current(account) || run.Definition is not {} definition
            || definition.ResourceHash is not {Length:64} || !definition.ResourceHash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Object confirmation requires a living player in a current loaded run");
        if(LocalWisdomStory.Room(run) is not {} room || room.Monsters.IsDefault
            || !run.InitializedRooms.Contains((room.X,room.Y)) || command.ReportedOwnerKey is 0 or ushort.MaxValue
            || command.ReportedOwnerKey!=selected.Id)
            throw new InvalidDataException("Object confirmation attribution or loaded room is invalid");
        // 剧本/剧情 Boss 房没有可确认的生成物（空房或全非阻塞 spawn，如 3260 黄金矿洞
        // map70107 只有友方 NPC）：权威确认目标是 actor 0，只要求本房没有任何阻塞 spawn。
        if(command.Actor==0)
        {
            if(definition.Id==LocalWeiyangStory.Dungeon||room.Monsters.Any(m=>m.BlocksRoom))
                throw new InvalidDataException("Object confirmation is outside this room's generated spawn");
            return new LocalDungeonMonster(0,1,3,false);
        }
        int index=command.Actor-LocalDungeonNavigation.ActorBase(run with {Room=room});
        if(command.Actor is 0 or ushort.MaxValue || index<0 || index>=room.Monsters.Length || room.Monsters[index].Type>3)
            throw new InvalidDataException("Object confirmation is outside this room's generated spawn");
        if(run.DeadActors.Contains(command.Actor))
        {
            // 剧情电影层与基础房共享 actor 空间，但死亡收据冻结在基础房的 map 上
            // （诺伊佩拉 70168 与电影层 70171）。校验收据必须回到基础房。
            // 战斗剧情层（智慧剧情、未央）的死亡收据记在层自己的地图上，不回退。
            var receiptRoom=run.InCinematicLayer&&!(run.Room is {} layered&&LocalWisdomStory.CombatLayer(definition,layered))
                ?LocalDungeonNavigation.OrderedRooms(definition).FirstOrDefault(r=>r.X==room.X&&r.Y==room.Y)??room
                :room;
            LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,receiptRoom,command.Actor);
        }
        return room.Monsters[index];
    }
    public static void ValidateConfirmationDeaths(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        // 100000xxx 新副本的层内/ACT 收尾死亡收据与普通房 actor 空间重叠，逐条回放会误判；
        // 收据在提交时已校验，这里直接信任，避免结算被误拒。
        if(run.Definition?.Id is >=100000000 and not LocalWeiyangStory.Dungeon&&!LocalStoryDungeonRules.IsStory(run))return;
        var known=new HashSet<ushort>();
        foreach(var room in LocalWisdomStory.CombatRooms(run.Definition!))
        {
            int offset=LocalDungeonNavigation.ActorBase(run with {Room=room});
            for(int i=0;i<room.Monsters.Length;i++)
            {
                ushort actor=checked((ushort)(offset+i));known.Add(actor);
                if(!run.DeadActors.Contains(actor))continue;
                if(room.Monsters[i].Type>3)throw new InvalidDataException("Unknown category in the committed spawn");
                LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
            }
        }
        if(run.DeadActors.Any(actor=>!known.Contains(actor)))
            throw new InvalidDataException("Committed deaths contain an unknown generated actor");
    }
    public static uint RewardWeight(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        uint weight=0;
        foreach(var room in LocalWisdomStory.CombatRooms(run.Definition!))
        {
            int offset=LocalDungeonNavigation.ActorBase(run with {Room=room});
            for(int i=0;i<room.Monsters.Length;i++)
            {
                ushort actor=checked((ushort)(offset+i));
                if(!run.DeadActors.Contains(actor))continue;
                var death=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor);
                if(death.CleanupBossActor!=0||death.ScriptedRemoval||death.UnattributedDeath)continue;
                weight=checked(weight+(room.Monsters[i].Type==3?4U:room.Monsters[i].Type is 1 or 2?2U:1U));
            }
        }
        return weight;
    }
    public static bool CinematicClearSupported(LocalDungeonState run)=>run.Definition is {Id:24,MazeIndex:2} definition
        &&definition.QuestConnections.SetEquals([3204])&&run.Room is {MapId:53486,Monsters.Length:1} room
        &&room.Monsters[0] is {Code:260,Type:3,Dummy:true}
        &&room.CinematicDestroys.Length==1&&room.CinematicDestroys[0] is {Index:0,Movie:227,TriggerIndex:null};
    // 空/全非阻塞 Boss 房的 actor0 确认只要求"本房间没有任何已提交死亡"；整局
    // DeadActors 会累积前面房间的正常击杀（如王的书库195 maze5：打完前八间后进入
    // 空舞台 Boss 房），不能按全局为空判断，否则空房永远不合成结算（I-0125）。
    public static bool ScriptedRoomUndamaged(LocalDungeonState run,LocalDungeonRoom room)
    {
        int first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        int count=room.Monsters.Length+room.Companions.Length;
        for(int index=0;index<count;index++)
            if(run.DeadActors.Contains(checked((ushort)(first+index))))return false;
        return true;
    }
    // 剧本清场 Boss 房：房间里没有任何阻塞 spawn（空房，或只有一个友方 NPC），进入即
    // 已清房通关。客户端不把它当 Boss、也永远不发 C117，服务端必须自己合成一条原生
    // 确认才能进结算（3260 黄金矿洞 map70107 只有友方 NPC 66417）。
    public static bool ScriptedClearSupported(LocalDungeonState run)=>run.DungeonCleared
        &&run.Definition is {} definition&&run.Room is {} room
        &&definition.Id!=LocalWeiyangStory.Dungeon
        &&room.X==definition.BossX&&room.Y==definition.BossY
        &&room.Monsters.All(m=>!m.BlocksRoom)&&ScriptedRoomUndamaged(run,room);
    // 到底该用谁做结算确认目标：
    // 1) 全非阻塞 spawn 的空房 → actor 0；
    // 2) 电影销毁的剧本 Boss 房（格兰迪 104 map76617 唯一阻塞怪是 Type0 61273 + movie2521）
    //    → 那只怪自己（它的电影销毁收据 `DungeonCleared` 就是通关事实）；
    // 3) 通关用假 Boss(75100)独自占据 Boss 房（Type0 占位怪，客户端不把它当 Boss、
    //    击杀后不发 C117，倒悬的瞭望台 190 map70355、疑惑之村 53/maze2 map76387）
    //    → 假 Boss 自己（普通击杀收据就是通关事实）；
    // 4) 剧情终点可用本局已击杀的 Type3，普通副本仍等客户端 C117。
    public static ushort? ScriptedSettlementActor(LocalDungeonState run)
    {
        if(!run.DungeonCleared||run.Definition is not {} definition||run.Room is not {} room)return null;
        // 希望的 (8,1) 仅为占位；终点整房清完后确认真正死亡的首领，不依赖客户端补发 C117。
        if(definition.Hope is not null)
        {
            if(!LocalOperationHope.Won(run))return null;
            int start=LocalDungeonNavigation.ActorBase(run);
            for(int i=0;i<room.Monsters.Length;i++)
                if(room.Monsters[i] is {Type:3,Dummy:false}&&run.DeadActors.Contains(checked((ushort)(start+i))))
                    return (ushort)(start+i);
            return null;
        }
        if(room.X!=definition.BossX||room.Y!=definition.BossY)return null;
        if(definition.Id==LocalWeiyangStory.Dungeon)
        {
            if(!LocalWeiyangStory.Layer(definition,room)||!run.InitializedLayers.Contains((room.X,room.Y)))return null;
            ushort victim=LocalDungeonNavigation.ActorBase(run with {Room=room.CinematicLayer});
            return run.DeadActors.Contains(victim)?victim:null;
        }
        if(room.Monsters.All(m=>!m.BlocksRoom)&&ScriptedRoomUndamaged(run,room))return 0;
        int first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        // 3171 电影 106 结束后，客户端可能不再确认战斗 Boss。使用 59521 的真实死亡，
        // 不把被电影销毁的两个 Boss 标记演员作为结算目标。
        if(definition is {Id:13,MazeIndex:3}&&definition.QuestConnections.Contains(3171)
            &&room is {MapId:57926,Monsters.Length:8}&&room.Monsters[2] is {Code:59521,Type:3,Dummy:false}
            &&LocalDungeonCinematicDestroy.Rule(room,7) is {Movie:106,TriggerIndex:2}
            &&run.DeadActors.Contains(checked((ushort)(first+2))))return (ushort)(first+2);
        if(LocalStoryDungeonRules.DefeatedBoss(run) is {} storyBoss)return storyBoss;
        // 通关占位怪 Boss 房（阻塞生成物全是 [dummy][boss]，模板 Type0/Type3 都可能）：
        // 客户端不把它们当 Boss、击杀后不发 C117；用其中一条已提交的普通击杀收据做确认目标。
        if(LocalDungeonCombatRules.DungeonClearPlaceholderRoom(definition,room))
        {
            for(int i=0;i<room.Monsters.Length;i++)
            {
                if(!room.Monsters[i].BlocksRoom||!room.Monsters[i].Dummy)continue;
                ushort placeholder=checked((ushort)(first+i));
                if(run.DeadActors.Contains(placeholder))return placeholder;
            }
            return null;
        }
        // 全非阻塞占位 Boss 房（[monster team] 0，夜之摩天楼中心 291100374 map292106200）：
        // 任务目标 dummy Type3 死亡/被剧本移除后房间通关，客户端不发 C117（没有可当 Boss
        // 的阻塞 spawn）。用它自己的已提交死亡收据作为确认目标补结算。
        if(room.Monsters.Length>0&&room.Monsters.All(m=>!m.BlocksRoom))
        {
            for(int i=0;i<room.Monsters.Length;i++)
            {
                if(room.Monsters[i] is not {Type:3,Dummy:true})continue;
                ushort actor=checked((ushort)(first+i));
                if(run.DeadActors.Contains(actor))return actor;
            }
        }
        // 没有 Type3 的普通终点全灭后，选取确定的首个阻塞演员作结算确认。
        if(LocalDungeonCombatRules.MarkerRoomClear(definition,room,
            i=>run.DeadActors.Contains(checked((ushort)(first+i)))))
        {
            for(int i=0;i<room.Monsters.Length;i++)
                if(room.Monsters[i].BlocksRoom)return checked((ushort)(first+i));
        }
        for(int i=0;i<room.Monsters.Length;i++)
        {
            if(!room.Monsters[i].BlocksRoom)continue;
            // 有真正的 Type3 Boss 时不能用这条：那是客户端发 C117 的正常房。
            if(room.Monsters[i].Type>=3)return null;
            if(LocalDungeonCinematicDestroy.Rule(room,i) is null)return null;
            ushort actor=checked((ushort)(first+i));
            return run.DeadActors.Contains(actor)?actor:null;
        }
        return null;
    }
    public static ushort CinematicClearActor(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!CinematicClearSupported(run))throw new InvalidDataException("No supported hidden cinematic terminal");
        ushort actor=LocalDungeonNavigation.ActorBase(run);
        var death=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,run.Room!,actor);
        if(!death.ScriptedRemoval||!death.DungeonCleared||death.ExperienceAward!=0)
            throw new InvalidDataException("Cinematic terminal lacks committed zero-credit clear proof");
        return actor;
    }
    public static LocalDungeonSettlementReceiptInput Proof(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalDungeonState run,ushort bossActor,ImmutableArray<byte> body,LocalOculusClearQualification? oculus=null)
    {
        if(!run.Current(account) || run.RunId==Guid.Empty || run.Phase!=LocalDungeonPhase.Ready || run.Death is not null
            || account.Selected is not {Gameplay.Initialized:true} selected || selected.Gameplay.Progression.Hp==0
            || !assets.Current(account) || run.Definition is not {} definition || LocalWisdomStory.Room(run) is not {} room
            || !run.InitializedRooms.Contains((room.X,room.Y)) || !definition.IsBossRoom(room)
            || !run.DungeonCleared || !LocalDungeonCombatRules.RoomCleared(run,room)
            || run.MonsterExperienceTotals.IsDefault || run.MonsterExperienceTotals.Length!=4 || body.IsDefaultOrEmpty || body.Length>4096)
            throw new InvalidDataException("No living loaded player with committed boss-room completion");
        if(definition.Hope is not null&&!LocalHopeAdmission.CanClear(assets,run))
            throw new InvalidDataException("Operation Hope settlement lacks its route or fatigue receipts");
        if(LocalOculusRewardRules.Supported(definition.Id))
            LocalOculusClearRules.Validate(oculus??throw new InvalidDataException("Oculus clear lacks its retained challenge proof"),run);
        else if(oculus is not null)throw new InvalidDataException("Ordinary settlement received an Oculus clear proof");
        // 100000xxx 新副本（奥兹玛/剧情线）的 Boss 房常用假 Boss/剧情收尾，死亡收据里
        // 带 ACT 清场与层内 actor 重叠，逐条回放会误判而卡结算（100000326/100000618 等）。
        // 本地服务端的击杀事实已由 C117 清场确认，这里直接生成结算证明。
        if(oculus is null&&definition.Id is >=100000000 and not LocalWeiyangStory.Dungeon&&!LocalStoryDungeonRules.IsStory(run))
            return new(Version,run.Owner,run.Epoch,run.CharacterId,run.RunId,definition.Id,definition.MazeIndex,room.MapId,
                bossActor,definition.ResourceHash,run.ClearElapsedMilliseconds,run.MonsterExperienceTotals,Convert.ToBase64String(body.AsSpan()));
        // 剧本/剧情 Boss 房没有 Type3 生成物：无阻塞 spawn、进入即清场，权威 boss actor 为 0。
        // 此时跳过 Type3 生成物校验，但仍校验已清房、资源 hash、总数与"没有别的死亡"。
        bool scriptedClear=bossActor==0&&room.Monsters.All(m=>!m.BlocksRoom)&&ScriptedRoomUndamaged(run,room);
        // 遗忘之森(7157)：4 只 Type0 脚本怪全死、其中一只带 DungeonCleared 收据，且在
        // 剧情层里——它没有 Type3 Boss，但确实是一整间脚本场的通关。
        bool forgottenForestClear=LocalDungeonCombatRules.ForgottenForestRoom(definition,room)
            &&run.InCinematicLayer&&run.InitializedLayers.Contains((room.X,room.Y))
            &&LocalDungeonCombatRules.ForgottenForestClearVictim(account,assets,run)==bossActor;
        if(!scriptedClear)
        {
            int first=LocalDungeonNavigation.ActorBase(run with {Room=room});
            int bossIndex=bossActor-first;
            // 通关占位怪（dummy Boss）独自占据 Boss 房时客户端不发 C117，普通击杀收据
            // 就是通关事实（倒悬的瞭望台 190、钢铁之臂 192、能源熔炉 193 等新副本迷宫）。
            bool placeholderClear=bossIndex>=0&&bossIndex<room.Monsters.Length
                &&room.Monsters[bossIndex].BlocksRoom
                &&(room.Monsters[bossIndex].Dummy||room.Monsters[bossIndex].Code==LocalDungeonCombatRules.DungeonClearFakeBossCode)
                &&run.DeadActors.Contains(bossActor)
                &&LocalDungeonCombatRules.DungeonClearPlaceholderRoom(definition,room);
            if(!placeholderClear&&(bossIndex<0 || bossIndex>=room.Monsters.Length || !run.DeadActors.Contains(bossActor)))
                throw new InvalidDataException("Boss confirmation is outside this run's committed spawn");
            // 同战斗提交一样检查 PVF 终点、本房阻塞生成物和已提交的击杀。
            bool markerClear=bossIndex>=0&&bossIndex<room.Monsters.Length
                &&room.Monsters[bossIndex] is {Type:<3,BlocksRoom:true,Dummy:false}
                &&run.DeadActors.Contains(bossActor)
                &&LocalDungeonCombatRules.MarkerRoomClear(definition,room,
                    n=>run.DeadActors.Contains(checked((ushort)(first+n))));
            // 电影销毁的剧本 Boss 房里唯一阻塞怪可能不是 Type3（格兰迪 104 map76617 的
            // Type0 61273 + movie2521）：它的电影销毁收据就是通关事实，允许它作确认目标。
            // 没有电影销毁规则的 Type3 之外生成物仍然拒绝。
            if(!placeholderClear&&!markerClear&&!forgottenForestClear&&room.Monsters[bossIndex].Type!=3&&LocalDungeonCinematicDestroy.Rule(room,bossIndex) is null)
                throw new InvalidDataException("Boss confirmation is outside this run's committed spawn");
        }
        var totals=new ulong[4];bool clearReceipt=false;var known=ImmutableHashSet.CreateBuilder<ushort>();
        var named=new SortedDictionary<uint,ulong>();
        foreach(var candidate in LocalWisdomStory.CombatRooms(definition))
        {
            int offset=LocalDungeonNavigation.ActorBase(run with {Room=candidate});
            for(int i=0;i<candidate.Monsters.Length;i++)
            {
                ushort actor=checked((ushort)(offset+i));known.Add(actor);
                if(!run.DeadActors.Contains(actor))continue;
                LocalDungeonDeathReceiptResult death;
                try{death=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,candidate,actor);}
                catch(InvalidDataException ex){throw new InvalidDataException($"Settlement death proof map={candidate.MapId} actor={actor}: {ex.Message}",ex);}
                byte type=candidate.Monsters[i].Type;
                if(type>3)throw new InvalidDataException("Unknown experience category in committed spawn");
                totals[type]+=death.ExperienceAward;
                if(death.ExperienceAward>0&&LocalDungeonNamedExperienceRules.IsNamed(definition,candidate.Monsters[i]))
                {
                    uint code=candidate.Monsters[i].Code;named[code]=named.GetValueOrDefault(code)+death.ExperienceAward;
                }
                if(death.DungeonCleared)
                {
                    if(death.ClearElapsedMilliseconds!=run.ClearElapsedMilliseconds
                        || !death.Totals.SequenceEqual(run.MonsterExperienceTotals))
                        throw new InvalidDataException("Clear receipt differs from the current committed result");
                    clearReceipt=true;
                }
            }
        }
        // 先击杀首领再完成物件时，末次物件事件才携带通关时间与经验快照。
        if(run.PassiveClearReceiptKey is {} passiveKey)
        {
            if(clearReceipt||room.PassiveObjectCodes.IsDefaultOrEmpty||!room.PassiveObjectCodes.Distinct().Any(code=>
            {
                string prefix=LocalDungeonCombatRules.PassiveKey(run,room,code);
                return (passiveKey==prefix||passiveKey.StartsWith(prefix+":",StringComparison.Ordinal))
                    &&LocalDungeonCombatRules.ReadCommittedPassiveDeath(account,assets,run,room,code,passiveKey)
                        is {DungeonClearCommitted:true};
            }))throw new InvalidDataException("Settlement lacks its final quest object receipt");
            clearReceipt=true;
        }
        if(named.Count>256)throw new InvalidDataException("Named experience exceeds native projection budget");
        if(!scriptedClear&&!clearReceipt || run.DeadActors.Any(actor=>!known.Contains(actor))
            || oculus is null&&!totals.Select(n=>(uint)Math.Min(uint.MaxValue,n)).SequenceEqual(run.MonsterExperienceTotals))
            throw new InvalidDataException("Settlement totals or clear qualification lack matching permanent death receipts");
        return new(oculus is null?Version:LocalOculusClearRules.Policy,run.Owner,run.Epoch,run.CharacterId,run.RunId,definition.Id,definition.MazeIndex,room.MapId,
            bossActor,definition.ResourceHash,run.ClearElapsedMilliseconds,run.MonsterExperienceTotals,Convert.ToBase64String(body.AsSpan()))
            {Oculus=oculus,NamedExperience=named.Count==0?null:named.Select(p=>new LocalDungeonNamedExperience(p.Key,(uint)Math.Min(uint.MaxValue,p.Value))).ToImmutableArray()};
    }
    public static LocalDungeonSettlementReceiptInput ReadEntry(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalOculusClearQualification? oculus=null)
    {
        if(!assets.Receipts.TryGetValue(EntryKey(run),out var entry) || entry.Revision<=0 || entry.Revision>assets.Revision
            || entry.Key!=EntryKey(run) || !entry.Grants.IsEmpty)
            throw new InvalidDataException("Play result has no permanent settlement entry receipt");
        LocalDungeonSettlementReceiptInput input;
        try{input=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptInput>(entry.Input)??throw new InvalidDataException("Missing settlement entry");}
        catch(JsonException ex){throw new InvalidDataException("Invalid settlement entry receipt",ex);}
        ImmutableArray<byte> body;
        try{body=Convert.FromBase64String(input.Body).ToImmutableArray();}catch(FormatException ex){throw new InvalidDataException("Invalid settlement body",ex);}
        var proof=Proof(account,assets,run,input.BossActor,body,oculus);
        if(entry.Input!=JsonSerializer.Serialize(proof) || entry.Result!=JsonSerializer.Serialize(new LocalDungeonSettlementReceiptResult(proof.ElapsedMilliseconds,0,proof.MonsterExperienceTotals)))
            throw new InvalidDataException("Settlement entry differs from its frozen committed proof");
        return input;
    }
    public static LocalDungeonSettlementReceiptResult ReadResult(LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonSettlementReceiptInput entry)
    {
        string key=ResultKey(run);
        if(!assets.Receipts.TryGetValue(key,out var receipt) || receipt.Key!=key || receipt.Revision<=0
            || receipt.Revision>assets.Revision)
            throw new InvalidDataException("Settlement result has no matching permanent receipt");
        try
        {
            var input=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptInput>(receipt.Input)
                ??throw new InvalidDataException("Settlement result input is absent");
            var result=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(receipt.Result)
                ??throw new InvalidDataException("Settlement result is absent");
            if(!receipt.Grants.IsEmpty)
            {
                if(result.FreeCardReward is not null||result.CompletionReward is null||result.SpecialReward is not null)
                    throw new InvalidDataException("Settlement result carries an unexpected immediate grant");
                LocalDungeonCompletionRewardRules.ValidateCombinedGrants(null,result.CompletionReward,receipt.Grants);
            }
            byte[] body=Convert.FromBase64String(input.Body);
            bool compact=body.Length>=42 && (body.Length-42)%7==0;
            bool optional=body.Length>=46 && (body.Length-46)%7==0;
            if(body.Length>46+7*byte.MaxValue || !compact&&!optional&&body.Length!=52
                || input.Body!=Convert.ToBase64String(body)
                || receipt.Input!=JsonSerializer.Serialize(entry with {Body=input.Body})
                || receipt.Result!=JsonSerializer.Serialize(result) || result.RankPoint!=body[10]
                || result.ElapsedMilliseconds!=entry.ElapsedMilliseconds
                || result.MonsterExperienceTotals.IsDefault
                || !result.MonsterExperienceTotals.SequenceEqual(entry.MonsterExperienceTotals)
                || !LocalDungeonNamedExperienceRules.Same(result.NamedExperience,entry.NamedExperience))
                throw new InvalidDataException("Settlement result differs from its complete frozen entry and report");
            if(result.FreeCardReward is {} reward)ValidateFreePlan(reward);
            if(result.PaidCardReward is {} paid)
            {
                ValidatePaidPlan(paid);
                if(paid.Surprise&&(run.Definition is null||!PremiumDungeonMatches(run.Definition.Id,paid)))
                    throw new InvalidDataException("Ghent surprise card belongs to a different dungeon");
            }
            if(result.SpecialReward is {} special)
            {
                LocalDungeonSpecialRewardRules.Validate(special);
                if(run.Definition?.Id!=LocalDungeonSpecialRewardRules.Dungeon(special)||result.FreeCardReward is null)
                    throw new InvalidDataException("Special-card qualification belongs to a different dungeon");
            }
            if(result.CompletionReward is {} completion)
            {
                LocalDungeonCompletionRewardRules.Validate(completion);
                if(run.Definition?.Id!=completion.DungeonId||run.Definition.MazeIndex!=completion.Maze
                    ||result.OculusReward is not null)
                    throw new InvalidDataException("Completion reward belongs to a different settlement");
            }
            if(result.OculusReward is {} oculus)
            {
                LocalOculusRewardEntitlements.Validate(oculus);
                if(entry.Oculus is null||oculus.DungeonId!=run.Definition?.Id||result.FreeCardReward is not null
                    ||result.PaidCardReward is not null||result.SpecialReward is not null||result.CompletionReward is not null)
                    throw new InvalidDataException("Oculus reward does not belong to its qualified clear");
            }
            else if(entry.Oculus is not null)throw new InvalidDataException("Oculus result omitted its frozen reward eligibility");
            if((run.Definition is not {} definition||definition.DisableClearReward||!definition.UsesOrdinaryRewards)
                &&(result.FreeCardReward is not null||result.PaidCardReward is not null||result.SpecialReward is not null
                    ||result.CompletionReward is not null&&run.Definition is not {Id:LocalNormalFiend.Dungeon,DisableClearReward:false}))
                throw new InvalidDataException("Restricted dungeon has a forbidden frozen card reward");
            if(result.AbaddonReward is {} abaddonReward)
            {
                if(run.Definition?.Abaddon!=true)throw new InvalidDataException("Abaddon material belongs to another dungeon");
                LocalAbaddonRules.RequireReward(assets,run,abaddonReward);
            }
            if(result.AbaddonMail is {} mail&&(result.AbaddonReward is null||!mail.DeliveryKey.StartsWith(LocalAbaddonMailRules.FinalKey(run.AbaddonEntry!.Day),StringComparison.Ordinal)
                ||mail.Reward.Floor!=0||JsonSerializer.Serialize(mail.Reward.Reward)!=JsonSerializer.Serialize(result.AbaddonReward)))
                throw new InvalidDataException("Abaddon settlement mail differs from its fixed entitlement");
            if(result.AbaddonTimes is {} times&&(run.Definition?.Abaddon!=true||times.Dungeon!=run.Definition.Id
                ||times.Elapsed!=result.ElapsedMilliseconds||times.Best>times.Elapsed))throw new InvalidDataException("Abaddon result time differs from its committed clear");
            return result;
        }
        catch(Exception error) when(error is JsonException or FormatException)
        {throw new InvalidDataException("Settlement result receipt is malformed",error);}
    }
    public static LocalRewardReceipt FreeCardReceipt(LocalDungeonState run,LocalDungeonCardRewardPlan reward,
        LocalDungeonSpecialRewardPlan? special=null,LocalDungeonCompletionRewardPlan? completion=null,LocalDungeonCardLuckClaim? luck=null,
        LocalMailDeliveryReceipt? mail=null)
    {
        var version=reward.Artifact is not null?"local100-free-artifact-v1":special is not null?LocalDungeonSpecialRewardRules.FreeVersion:
            completion is not null?LocalDungeonCompletionRewardRules.CompletionVersion:
                reward.Items.IsDefaultOrEmpty?"local100-free-gold-v1":"local100-free-card-v2";
        var input=new LocalDungeonFreeCardReceiptInput(version,run.Owner,run.Epoch,run.CharacterId,run.RunId,
            ResultKey(run),0,reward){SpecialReward=special,CompletionReward=completion};
        return new(FreeCardKey(run),JsonSerializer.Serialize(input),JsonSerializer.Serialize(new LocalDungeonFreeCardReceiptResult(reward.Gold){Luck=luck,Mail=mail}));
    }
    public static bool HasFreeCardClaim(LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonSettlementReceiptResult result)
    {
        if(result.OculusReward is {} oculus)return LocalOculusRewardEntitlements.HasClaim(assets,run,oculus);
        if(!assets.Receipts.TryGetValue(FreeCardKey(run),out var previous))return false;
        if(result.FreeCardReward is not {} reward)throw new InvalidDataException("Free-card claim has no frozen reward");
        var claim=JsonSerializer.Deserialize<LocalDungeonFreeCardReceiptResult>(previous.Result)
            ??throw new InvalidDataException("Free-card claim result is absent");
        LocalDungeonCardLuckRules.ValidateClaim(reward.Luck,claim.Luck);
        var expected=FreeCardReceipt(run,reward,result.SpecialReward,result.CompletionReward,claim.Luck,claim.Mail);
        if(previous.Key!=expected.Key || previous.Revision<=0 || previous.Revision>assets.Revision
            || previous.Input!=expected.Input || previous.Result!=expected.Result)
            throw new InvalidDataException("Free-card claim conflicts with its original committed reward");
        ValidateFreeDelivery(run.CharacterId,previous,claim.Mail,reward,result.SpecialReward,result.CompletionReward);
        LocalDungeonCardArtifactRules.ValidateReceipt(reward,previous.SpecialGrants);
        if(result.SpecialReward is {Ordinal:>0} special
            &&(!assets.Receipts.TryGetValue(LocalDungeonSpecialRewardRules.Key(special.Day,special.Ordinal,LocalDungeonSpecialRewardRules.Dungeon(special)),out var counter)
                ||!LocalItemRules.SameReceipt(previous with {Key=counter.Key},counter)))
            throw new InvalidDataException("Free-card special rewards lack their jointly committed daily ordinal");
        return true;
    }
    public const string ZeroGoldFreePolicy="PVFFreeZeroGold/v1";
    public const string RandomPaidStackablePolicy="PVFNormalPaidStackableCard/v1";
    public const string GroupPaidPolicy="PVFNormalPaidGroupCard/v1";

    public static void ValidateFreePlan(LocalDungeonCardRewardPlan reward)
    {
        if(reward is null||reward.Gold==0&&reward.Policy!=ZeroGoldFreePolicy
            ||reward is {Policy:ZeroGoldFreePolicy,Gold:>0}||string.IsNullOrWhiteSpace(reward.Policy)||reward.Policy.Length>512
            ||reward.ResourceHash is not {Length:64}||reward.ResourceHash.Any(c=>!Uri.IsHexDigit(c)))
            throw new InvalidDataException("Frozen free-card reward is invalid");
        LocalDungeonCardLuckRules.Validate(reward.Luck,reward.Items);
        LocalDungeonCardArtifactRules.Validate(reward);
        if(reward.Items.IsDefaultOrEmpty)
        {
            if(reward.Policy=="PVFFreeCard/v2")
                throw new InvalidDataException("Native free-card plan lost its equipment result");
            return;
        }
        if(reward.Items.Length>126)throw new InvalidDataException("Free-card item count exceeds native capacity");
        foreach(var item in reward.Items)
        {
            if(item is null||item.Template is null||!LocalItemRules.ValidTemplate(item.Template)
                ||item.Raw119.IsDefault||item.Raw119.Length!=119||item.Detail.IsDefault||!item.Detail.IsEmpty
                ||item.Attributes.Durability>item.Template.MaximumDurability)
                throw new InvalidDataException("Free-card item qualification is invalid");
            if(item.Template.Kind==LocalItemKind.Stackable)
            {
                if(item.StackCount is not uint count||count==0||count>item.Template.StackLimit
                    ||item.Attributes.QualitySeed!=0||item.Attributes.Durability!=0
                    ||!LocalItemRules.OrdinaryNew(new(Guid.Empty,item.Template,count,0,item.Template.FirstBagSlot,item.Attributes,item.Raw119,item.Detail)))
                    throw new InvalidDataException("Free-card blank item qualification is invalid");
                continue;
            }
            if(item.StackCount is not null||item.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)
                ||item.Attributes.QualitySeed is 0 or >=999999999
                ||!LocalItemRules.OrdinaryNew(new(Guid.Empty,item.Template,1,0,item.Template.FirstBagSlot,item.Attributes,item.Raw119,item.Detail)))
                throw new InvalidDataException("Free-card equipment qualification is invalid");
        }
    }
    internal const string FreeCardMailTitle="地下城免费翻牌奖励";
    internal static ImmutableArray<LocalAssetGrant> FreeGrants(LocalDungeonCardRewardPlan free,LocalDungeonSpecialRewardPlan? special,
        LocalDungeonCompletionRewardPlan? completion)
    {
        var grants=free.Items.IsDefaultOrEmpty?ImmutableArray<LocalAssetGrant>.Empty:free.Items.Select(item=>
            new LocalAssetGrant(item.Template,item.Count,item.Attributes,item.Raw119,item.Detail)).ToImmutableArray();
        return grants.AddRange(LocalDungeonSpecialRewardRules.Grants(special)).AddRange(LocalDungeonCompletionRewardRules.Grants(completion));
    }
    internal static void ValidateFreeDelivery(ushort character,LocalRewardReceipt receipt,LocalMailDeliveryReceipt? mail,
        LocalDungeonCardRewardPlan free,LocalDungeonSpecialRewardPlan? special,LocalDungeonCompletionRewardPlan? completion)
    {
        if(mail is null){ValidateFreeGrants(free,special,completion,receipt.Grants);return;}
        ValidateFreePlan(free);
        var items=FreeGrants(free,special,completion);
        if(!receipt.Grants.IsEmpty||items.IsEmpty||mail!=LocalMailboxRules.SemiRaidDelivery(character,receipt.Key,FreeCardMailTitle,items))
            throw new InvalidDataException("Free-card mail differs from the committed reward");
    }
    internal static void ValidateFreeGrants(LocalDungeonCardRewardPlan free,LocalDungeonSpecialRewardPlan? special,
        LocalDungeonCompletionRewardPlan? completion,ImmutableArray<LocalAssetGrantResult> grants)
    {
        ValidateFreePlan(free);if(grants.IsDefault)throw new InvalidDataException("Free-card actual grants are absent");
        var expected=new Dictionary<uint,long>();var templates=new Dictionary<uint,LocalItemTemplate>();
        if(!free.Items.IsDefaultOrEmpty)
            foreach(var item in free.Items)
            {expected[item.Template.TemplateId]=expected.GetValueOrDefault(item.Template.TemplateId)+item.Count;templates[item.Template.TemplateId]=item.Template;}
        if(special is not null)
        {
            LocalDungeonSpecialRewardRules.Validate(special);
            foreach(var item in special.Items){expected[item.Template.TemplateId]=expected.GetValueOrDefault(item.Template.TemplateId)+item.Count;templates[item.Template.TemplateId]=item.Template;}
        }
        if(completion is not null)
        {
            LocalDungeonCompletionRewardRules.Validate(completion);
            foreach(var item in completion.Items){expected[item.Template.TemplateId]=expected.GetValueOrDefault(item.Template.TemplateId)+item.Count;templates[item.Template.TemplateId]=item.Template;}
        }
        if(expected.Count==0){if(!grants.IsEmpty)throw new InvalidDataException("Free-card acquired an unexpected item");return;}
        if(grants.Any(grant=>grant.InstanceId==Guid.Empty||grant.Granted==0||!expected.ContainsKey(grant.TemplateId)
                ||!LocalDungeonCompletionRewardRules.GrantSlot(templates[grant.TemplateId],grant.Location,grant.Slot))
            ||grants.Select(grant=>grant.InstanceId).Distinct().Count()!=grants.Length
            ||grants.Select(grant=>grant.TemplateId).Distinct().Count()!=expected.Count
            ||grants.GroupBy(grant=>grant.TemplateId).Any(group=>group.Sum(row=>(long)row.Granted)!=expected[group.Key]))
            throw new InvalidDataException("Free-card actual grants differ from its frozen item plan");
    }
    public static uint PremiumDungeon(LocalDungeonPaidCardRewardPlan reward)=>reward.Policy switch
    {
        "LocalGhentResourcePremium/v1"=>LocalDungeonSpecialRewardRules.Ghent,
        "LocalMineOfAbyssResourcePremium/v1"=>LocalDungeonSpecialRewardRules.MineOfAbyss,
        "LocalMemoryLandResourcePremium/v1"=>LocalDungeonSpecialRewardRules.MemoryLand,
        "LocalCryptOfPainResourcePremium/v1"=>LocalDungeonSpecialRewardRules.CryptOfPain,
        "LocalDarkTempleResourcePremium/v1"=>LocalDungeonSpecialRewardRules.DarkTemple,
        _ when reward.Policy.StartsWith(ChallengePremiumPolicyPrefix+"/",StringComparison.Ordinal)
            &&uint.TryParse(reward.Policy[(ChallengePremiumPolicyPrefix.Length+1)..].Split('/')[0],out uint challenge)=>challenge,
        _=>0
    };
    public static bool PremiumDungeonMatches(uint dungeon,LocalDungeonPaidCardRewardPlan reward)
        =>LocalFarmingDungeonRules.Challenge(dungeon)?PremiumDungeon(reward)==dungeon:
            LocalDungeonSpecialRewardRules.CounterDungeon(dungeon)==PremiumDungeon(reward);
    private static bool SpecificPaidSource(string policy)=>OrdinaryPaidSource(policy,SpecificPaidPolicy);
    internal static bool OrdinaryPaidSource(string policy,string expectedInner)
    {
        const string marker=";ordinary=";
        // Preserve the full frozen policy/hash. Only the decorators emitted
        // by our prepared premium owners may retain an inner [item] source.
        // Every iteration shortens the already bounded (512-character) policy.
        while(true)
        {
            int at=policy.IndexOf(marker,StringComparison.Ordinal);
            if(at<0)return policy==expectedInner;
            string outer=policy[..at];
            bool known=outer is "LocalGhentResourcePremium/v1" or "LocalMemoryLandResourcePremium/v1"
                or "LocalMineOfAbyssResourcePremium/v1" or "LocalCryptOfPainResourcePremium/v1" or "LocalDarkTempleResourcePremium/v1";
            if(!known&&outer.StartsWith(ChallengePremiumPolicyPrefix+"/",StringComparison.Ordinal))
            {
                var parts=outer[(ChallengePremiumPolicyPrefix.Length+1)..].Split('/');
                known=parts.Length==2&&uint.TryParse(parts[0],out uint dungeon)&&LocalFarmingDungeonRules.Challenge(dungeon)
                    &&parts[0]==dungeon.ToString(System.Globalization.CultureInfo.InvariantCulture)&&parts[1] is "1" or "2" or "3" or "4" or "5";
            }
            if(!known)return false;
            policy=policy[(at+marker.Length)..];
        }
    }
    public static void ValidatePaidPlan(LocalDungeonPaidCardRewardPlan reward)
    {
        if(string.IsNullOrWhiteSpace(reward.Policy) || reward.Policy.Length>512 || reward.ResourceHash is not {Length:64}
            || reward.ResourceHash.Any(c=>!Uri.IsHexDigit(c)) || reward.Items.IsDefault || reward.Items.Length>126
            || reward.UnavailableReason is {} reason && (string.IsNullOrWhiteSpace(reason) || reason.Length>512
                || reward.Cost!=0 || reward.Gold!=0 || !reward.Items.IsEmpty || reward.Artifact is not null)
            || reward.UnavailableReason is null && (reward.Cost==0 || reward.Gold==0 && reward.Items.IsEmpty&&reward.Artifact is null))
            throw new InvalidDataException("Frozen paid-card reward or no-charge unsupported plan is invalid");
        if(reward.Items.Any(item=>item is null||item.Template is null))
            throw new InvalidDataException("Paid-card item qualification is absent");
        LocalDungeonCardLuckRules.Validate(reward.Luck,reward.Items);
        LocalDungeonCardArtifactRules.Validate(reward);
        bool specific=SpecificPaidSource(reward.Policy);
        bool groupSource=OrdinaryPaidSource(reward.Policy,GroupPaidPolicy);
        if(groupSource&&(reward.Surprise||reward.UnavailableReason is not null||reward.Gold!=0||reward.Items.Length!=1
            ||reward.Items[0].Count is 0 or >1000000||LocalDungeonDropRules.HasLifetime(reward.Items[0].Template)
            ||reward.Items[0].Template.Kind is not (LocalItemKind.Stackable or LocalItemKind.Weapon or LocalItemKind.Equipment)
            ||reward.Items[0].Template.Kind!=LocalItemKind.Stackable&&reward.Items[0].Count!=1))
            throw new InvalidDataException("Paid group card requires one complete static weighted outcome");
        bool stackableSource=OrdinaryPaidSource(reward.Policy,RandomPaidStackablePolicy);
        if(stackableSource&&(reward.Surprise||reward.UnavailableReason is not null||reward.Gold!=0||reward.Items.Length!=1
            ||reward.Items[0].Count!=1||reward.Items[0].Template.Kind!=LocalItemKind.Stackable
            ||LocalDungeonDropRules.HasLifetime(reward.Items[0].Template)))
            throw new InvalidDataException("Random paid stackable card requires one complete static source item");
        if(specific&&(reward.Surprise||reward.UnavailableReason is not null||reward.Gold!=0||reward.Items.Length!=1
            ||reward.Items[0].Count!=1||reward.Items[0].Template.Kind is not (LocalItemKind.Stackable or LocalItemKind.Weapon or LocalItemKind.Equipment)
            ||LocalDungeonDropRules.HasLifetime(reward.Items[0].Template)))
            throw new InvalidDataException("Specific paid card requires one complete dungeon-source item");
        bool challengeSurprise=reward.Policy.StartsWith(LocalDungeonSettlementRules.ChallengePremiumPolicyPrefix+"/",StringComparison.Ordinal);
        if(reward.Surprise&&(PremiumDungeon(reward)==0||reward.UnavailableReason is not null
            ||reward.Gold!=0||reward.Items.Length!=1
            ||!challengeSurprise&&reward.Items[0].Template.Kind!=LocalItemKind.Stackable
            ||challengeSurprise&&reward.Items[0].Template.Kind is not (LocalItemKind.Stackable or LocalItemKind.Equipment)))
            throw new InvalidDataException("Premium surprise card requires one complete reward");
        foreach(var item in reward.Items)
        {
            bool material=item.Template.Kind==LocalItemKind.Stackable;
            bool challengeItem=challengeSurprise&&item.Template.Kind==LocalItemKind.Equipment;
            if(!LocalItemRules.ValidTemplate(item.Template)
                ||!reward.Surprise&&!specific&&!stackableSource&&!groupSource&&material
                ||reward.Surprise&&!challengeSurprise&& !material
                ||challengeItem&&item.StackCount is not null
                ||material&&(reward.Surprise||specific||stackableSource||groupSource)&&(item.StackCount is null||item.Count is 0 or >1000000
                    ||item.Attributes.QualitySeed!=0||item.Attributes.Durability!=0)
                ||!material&&(item.StackCount is not null||item.Attributes.QualitySeed is 0 or >=999999999)
                || item.Raw119.IsDefault || item.Raw119.Length!=119 || item.Detail.IsDefault || !item.Detail.IsEmpty
                || item.Attributes.Durability>item.Template.MaximumDurability
                || !LocalItemRules.OrdinaryNew(new(Guid.Empty,item.Template,item.Count,0,item.Template.FirstBagSlot,item.Attributes,item.Raw119,item.Detail)))
                throw new InvalidDataException("Paid-card plan contains an unsupported ordinary item core or detail");
        }
    }
    public static LocalRewardReceipt PaidCardReceipt(LocalDungeonState run,LocalDungeonSettlementReceiptResult? result=null,LocalDungeonCardLuckClaim? luck=null)
    {
        if(result?.PaidCardReward is {} reward)
        {
            ValidatePaidPlan(reward);
            var paidInput=new LocalDungeonPaidRewardReceiptInput(reward.Artifact is null?"local100-paid-card-v2":"local100-paid-artifact-v1",run.Owner,run.Epoch,run.CharacterId,
                run.RunId,ResultKey(run),0,Convert.ToBase64String(new byte[]{1,0}),reward);
            return new(PaidCardKey(run),JsonSerializer.Serialize(paidInput),JsonSerializer.Serialize(
                new LocalDungeonPaidCardReceiptResult(reward.Cost,reward.Gold,checked((uint)reward.Items.Length+(reward.Artifact is null?0U:1U))){Luck=luck}));
        }
        var input=new LocalDungeonPaidCardReceiptInput("local100-zero-price-empty-paid-v1",run.Owner,run.Epoch,run.CharacterId,
            run.RunId,ResultKey(run),0,Convert.ToBase64String(new byte[]{1,0}));
        return new(PaidCardKey(run),JsonSerializer.Serialize(input),JsonSerializer.Serialize(new LocalDungeonPaidCardReceiptResult(0,0,0)));
    }
    public static bool HasPaidCardClaim(LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonSettlementReceiptResult? result=null)
    {
        if(!assets.Receipts.TryGetValue(PaidCardKey(run),out var previous))return false;
        var claim=JsonSerializer.Deserialize<LocalDungeonPaidCardReceiptResult>(previous.Result)
            ??throw new InvalidDataException("Paid-card claim result is absent");
        LocalDungeonCardLuckRules.ValidateClaim(result?.PaidCardReward?.Luck,claim.Luck);
        var expected=PaidCardReceipt(run,result,claim.Luck);
        if(previous.Key!=expected.Key || previous.Revision<=0 || previous.Revision>assets.Revision
            || previous.Input!=expected.Input || previous.Result!=expected.Result || previous.Grants.IsDefault)
            throw new InvalidDataException("Paid-card claim conflicts with its original frozen entitlement");
        LocalDungeonCardArtifactRules.ValidatePaidReceipt(result?.PaidCardReward,previous.SpecialGrants);
        var items=result?.PaidCardReward?.Items??ImmutableArray<LocalDungeonPaidCardItemReward>.Empty;
        if(result?.PaidCardReward is {} surprise&&(surprise.Surprise||OrdinaryPaidSource(surprise.Policy,GroupPaidPolicy)))
        {
            ValidatePaidPlan(surprise);var item=items.Single();
            if(previous.Grants.IsEmpty||previous.Grants.Any(grant=>grant.InstanceId==Guid.Empty||grant.Location!=0
                    ||grant.TemplateId!=item.Template.TemplateId||grant.Granted==0
                    ||grant.Slot<item.Template.FirstBagSlot||grant.Slot>item.Template.LastBagSlot)
                ||previous.Grants.Select(grant=>grant.InstanceId).Distinct().Count()!=previous.Grants.Length
                ||previous.Grants.Sum(grant=>(long)grant.Granted)!=item.Count)
                throw new InvalidDataException("Paid weighted-card actual grants differ from their frozen quantity");
            return true;
        }
        if(previous.Grants.Length!=items.Length || previous.Grants.Any(g=>g.InstanceId==Guid.Empty || g.Granted!=1 || g.Location!=0)
            || previous.Grants.Select(g=>g.InstanceId).Distinct().Count()!=items.Length)
            throw new InvalidDataException("Paid-card committed grant identities are invalid");
        for(int index=0;index<items.Length;index++)
        {
            var grant=previous.Grants[index];var template=items[index].Template;
            if(grant.TemplateId!=template.TemplateId || grant.Slot<template.FirstBagSlot || grant.Slot>template.LastBagSlot)
                throw new InvalidDataException("Paid-card committed grant differs from its frozen item plan");
        }
        return true;
    }
}

/// <summary>Native117 confirms generated objects; only a completed boss enters
/// settlement. Native46 confirms committed combat receipts. No kill, EXP
/// recalculation or force-clear runs during this handshake. Free gold is frozen
/// in the result receipt and claimed in its own shared asset transaction.</summary>
public sealed class LocalDungeonSettlementExecutor(ILocalEntryStore entryStore,ILocalAssetsStore assetsStore,ICommandExecutor next,
    ILocalDungeonCardRewardCatalog? cardRewards=null,ILocalDungeonPaidCardRewardCatalog? paidCardRewards=null,
    ILocalDungeonSpecialRewardCatalog? specialRewards=null,TimeProvider? timeProvider=null,
    ILocalOculusCatalog? oculus=null,ILocalOculusRewardCatalog? oculusRewards=null,
    ILocalDungeonCompletionRewardCatalog? completionRewards=null,ILocalDungeonLuckPolicy? luck=null,
    ILocalDungeonClearExperienceCatalog? clearExperience=null,ILocalProgressionCatalog? progression=null,
    ILocalSkillCatalog? skills=null) : ICommandExecutor
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    // One plan under this executor's existing serial session owner, no assets
    // or durable entitlement. Known rollback keeps it; committed ResultSent or
    // replacement of the run/owner releases it. The executor dies with session.
    private LocalOculusPendingReward? _pendingReward;
    private sealed record PendingCards(Guid Owner,long Epoch,ushort Character,Guid Run,string Body,uint Weight,byte Rank,
        LocalDungeonCardRewardPlan? Free,LocalDungeonPaidCardRewardPlan? Paid);
    // Bounded to this session's two previews. Known rollback never rerolls
    // them against a later timer tick; no durable assets exist before COMMIT.
    private PendingCards? _pendingCards;
    private async ValueTask<LocalAssetsSnapshot> ReadSettlementAssetsAsync(Guid owner,LocalAccountSnapshot account,CancellationToken token,
        LocalAssetsSnapshot? ledger=null)
    {
        // C69/C70 and the C72 choice preview only inspect committed receipts.
        // The single head query also fences the selected lease and both revisions.
        if(ledger is not null&&await assetsStore.ReceiptsCurrentAsync(account,ledger,token))return ledger;
        // The asset read already loads the durable roster. Only the selected lease is needed here.
        var lease=await entryStore.ReadSelectedLeaseAsync(owner,account.Epoch,token);
        if(account.Selected is not {} selected||lease!=(account.Phase,selected.Id,selected.Revision))
            throw new LocalEntryLeaseException();
        return await assetsStore.ReadAssetsAsync(account,token);
    }

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        var old=context.Snapshot.Get<LocalDungeonSettlementState>();
        var pending=context.Snapshot.Get<LocalDungeonPendingConfirmationState>();
        var party=context.Snapshot.Get<LocalOculusState>();
        if(_pendingReward is {} draft&&(account is null||!run.Current(account)
            ||draft.Qualification.RunId!=run.RunId||party?.Phase!=LocalOculusPhase.Cleared
            ||old?.Current(account,run)==true&&old.ResultSent))_pendingReward=null;
        if(_pendingCards is {} cards&&(account is null||!run.Current(account)||cards.Owner!=account.OwnerGuid
            ||cards.Epoch!=account.Epoch||cards.Character!=account.Selected?.Id||cards.Run!=run.RunId
            ||old?.Current(account,run)==true&&old.ResultSent))_pendingCards=null;
        bool tryPending=command is LocalDungeonTryConfirmPendingCommand;
        if(command is not (LocalDungeonCinematicClearCommand or LocalDungeonBossConfirmationCommand or LocalDungeonTryConfirmPendingCommand or LocalOculusMovieCompletedCommand or LocalDungeonPlayResultCommand or LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand or LocalDungeonFreeCardCommand or LocalDungeonCardTimeoutCommand or LocalDungeonPaidCardCommand or LocalDungeonSettlementExitCommand))
        {
            // The native retry path sends a real15 then16 for the old dungeon.
            // Keep the completed target until a fresh run or explicit ordinary selector replaces it.
            if(account is not null && old is {ExitOption:0} && old.Owner==account.OwnerGuid && old.Epoch==account.Epoch
                && old.CharacterId==account.Selected?.Id && run.Phase is LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting
                && command is LocalDungeonEnterCommand enter && enter.Dungeon!=old.ExitDungeon
                && !(old.NextOrdinaryDungeon!=0&&enter.Dungeon==old.NextOrdinaryDungeon)
                &&!(LocalStormLaneRules.Supported(enter.Dungeon)&&LocalStormLaneRules.Supported(old.ExitDungeon))
                &&!(LocalDarkDimension.Courtyard(enter.Dungeon)&&LocalDarkDimension.Courtyard(old.ExitDungeon))
                &&!(LocalRubyCurse.Supported(enter.Dungeon)&&LocalRubyCurse.Supported(old.ExitDungeon)))
                return new("LocalDungeon",new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account,run,Reason:"Retry must name the dungeon just completed"));
            return await next.ExecuteAsync(command,context,token);
        }
        if(account is null)throw new LocalEntryLeaseException();
        CommandEffect Fail(LocalDungeonSettlementStatus status,string reason)=>new("LocalDungeonSettlement",
            new LocalDungeonSettlementOutcome(status,account,run,old,Reason:reason));
        if(command is LocalDungeonCardTimeoutCommand timeout
            && (old?.Current(account,run)!=true || !LocalEntryRules.Owns(account,context.SessionId)
                || timeout.RunId!=run.RunId || timeout.OpenedAt!=old.FreeCardOpenedAt
                || !LocalDungeonSettlementRules.CardTimeoutDue(old,run,_time)))
            return Fail(LocalDungeonSettlementStatus.CardTimeoutSkipped,"Card timer is not due for this current unclaimed run");
        try
        {
            if(LocalAbaddonMechanicsRules.Failed(run))return Fail(LocalDungeonSettlementStatus.Rejected,"Abaddon failed attempt cannot settle");
            if(LocalSemiRaidDeadline.Expired(context.Snapshot,account,run,_time.GetUtcNow()))
                return Fail(LocalDungeonSettlementStatus.Rejected,"Semi-raid time limit reached");
            if(run.Definition?.Tournament is not null)
                return Fail(LocalDungeonSettlementStatus.Rejected,"Tournament uses its dedicated four-round reward owner");
            if(command is LocalDungeonSettlementExitCommand exit)
                return await ExitAsync(exit,context,account,run,old,token);
            if(run.Definition?.GriefFloor>0)
                return Fail(LocalDungeonSettlementStatus.Rejected,"Grief tower result board and rewards are not verified for this client");
            if(run.Definition?.GraveFloor>0)
                return Fail(LocalDungeonSettlementStatus.Rejected,"Grave tower result board and rewards are not verified for this client");
            bool guide=LocalRaid.IsGate(run.Gate);
            if(guide||LocalWisdomRules.Supported(run.Definition?.Id)||LocalRubyCurse.Supported(run.Definition?.Id??0)
                ||run.Gate==LocalSirocoChallenge.Gate||LocalDarkDimension.Courtyard(run.Definition?.Id??0))
            {
                if(tryPending)return Fail(LocalDungeonSettlementStatus.ConfirmationSkipped,"Special dungeon has no result-board confirmation queue");
                if(command is LocalDungeonBossConfirmationCommand or LocalDungeonPlayResultCommand)
                {
                    if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
                    var currentAssets=await ReadSettlementAssetsAsync(context.SessionId,account,token);
                    if(guide)
                    {
                        if(run.Owner!=context.SessionId||run.Epoch!=account.Epoch||run.CharacterId!=account.Selected?.Id
                            ||context.Snapshot.Get<LocalRaidState>() is not {Timer.Running:true})
                            return Fail(LocalDungeonSettlementStatus.Rejected,"Stale guide run");
                    }
                    else if(LocalRubyCurse.Supported(run.Definition?.Id??0))LocalRubyCurse.RequireEntry(currentAssets,run);
                    else if(LocalDarkDimension.Courtyard(run.Definition?.Id??0))_=LocalDarkDimension.RequireClear(account,currentAssets,run);
                    else if(run.Gate==LocalSirocoChallenge.Gate)LocalSirocoChallenge.RequireEntry(currentAssets,run);
                    else LocalWisdomRules.RequireEntry(currentAssets,run);
                    if(command is LocalDungeonBossConfirmationCommand objectConfirmation)
                    {
                        LocalDungeonSettlementRules.ConfirmationTarget(account,currentAssets,run,objectConfirmation);
                        return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ObjectConfirmed,
                            account,run,old,currentAssets){ConfirmationActor=objectConfirmation.Actor});
                    }
                    var specialResult=(LocalDungeonPlayResultCommand)command;
                    int length=specialResult.CompleteBody.Length;
                    bool sirocoResult=run.Gate==LocalSirocoRun.Gate||LocalRaid.IsClassicGate(run.Gate);
                    // 希洛克 C46 由守门 Boss 倒下后的 N31 触发，长度随评分项变化；只校验评分字节。
                    if(sirocoResult?length<11||length>46+7*byte.MaxValue||specialResult.CompleteBody[10]!=specialResult.RankPoint
                        :length<42||length>46+7*byte.MaxValue||length!=52&&(length-42)%7!=0&&(length-46)%7!=0||specialResult.CompleteBody[10]!=specialResult.RankPoint)
                        return Fail(LocalDungeonSettlementStatus.Rejected,"Wisdom C46 shape is unsupported");
                    if(guide)
                    {
                        if(!run.DungeonCleared||context.Snapshot.Get<LocalRaidState>()?.LastRun!=run.RunId
                            ||!currentAssets.Receipts.ContainsKey(LocalRaid.ClearKey(run)))
                            return Fail(LocalDungeonSettlementStatus.Rejected,"Guide clear receipt missing");
                        if(sirocoResult)
                        {
                            // 成品服：C46 后推 N34/N37 并回到希洛克地图。ResultSent 是回营的唯一闸门。
                            bool first=old?.Current(account,run)!=true||!old.ResultSent;
                            var settled=first?new LocalDungeonSettlementState(run.Owner,run.Epoch,run.CharacterId,run.RunId,1,ResultSent:true):old;
                            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.NoResult,
                                account,run,settled,currentAssets,Apply:first){NoResultRankPoint=specialResult.RankPoint});
                        }
                    }
                    else if(LocalRubyCurse.Supported(run.Definition?.Id??0))_=LocalRubyCurse.RequireClear(account,currentAssets,run);
                    else if(run.Gate==LocalSirocoChallenge.Gate)_=LocalSirocoChallenge.RequireClear(account,currentAssets,run);
                    else
                    {
                        ushort terminal=LocalDarkDimension.Courtyard(run.Definition?.Id??0)?LocalDarkDimension.RequireClear(account,currentAssets,run)
                            :LocalWisdomRules.RequireClear(account,currentAssets,run);
                        // No reward board still requires the native result
                        // progression before exit choices. This state only
                        // fences presentation; permanent clear remains the proof.
                        bool first=old?.Current(account,run)!=true||!old.ResultSent;
                        var finished=first?new LocalDungeonSettlementState(run.Owner,run.Epoch,run.CharacterId,run.RunId,terminal,ResultSent:true):old;
                        return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.NoResult,
                            account,run,finished,currentAssets,Apply:first){NoResultRankPoint=specialResult.RankPoint});
                    }
                    // Ruby keeps its dedicated progression; no ordinary result.
                    return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.NoResult,account,run,old,currentAssets)
                        {NoResultRankPoint=specialResult.RankPoint});
                }
                if(LocalWisdomRules.Supported(run.Definition?.Id)&&old?.Current(account,run)==true&&old.ResultSent
                    &&command is LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand)
                {
                    var currentAssets=await assetsStore.ReadAssetsAsync(account,token);LocalWisdomRules.RequireClear(account,currentAssets,run);
                    return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                        command is LocalDungeonCardScrollCommand?LocalDungeonSettlementStatus.Scroll:LocalDungeonSettlementStatus.Layout,
                        account,run,old,currentAssets)
                        {RetryAvailable=command is LocalDungeonCardLayoutCommand?LocalWisdomRules.CanRetry(account,currentAssets,run.Definition!,_time.GetUtcNow()):null});
                }
                return Fail(LocalDungeonSettlementStatus.Rejected,"Special PVF disables the result board and reward cards");
            }
            if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
            // Native C42 can finish returning before the old result window's
            // empty C69/C70 callbacks arrive. They cannot reopen a retired UI.
            // Still fence the actual durable owner/revisions; no receipt, reward,
            // ACK or state publication belongs to this read-only retirement.
            if(command is LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand
                && account.Phase==LocalEntryPhase.TownReady && run==LocalDungeonState.Empty
                && old is {ResultSent:true} && old.RunId!=Guid.Empty
                && old.Owner==account.OwnerGuid && old.Epoch==account.Epoch && old.CharacterId==account.Selected?.Id)
            {
                var currentAssets=await assetsStore.ReadAssetsAsync(account,token);
                return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.RetiredWindow,
                    account,run,old,currentAssets,Reason:"Late card-window callback after committed town return"));
            }
            if(tryPending && (pending is null || pending.Confirmations.IsDefaultOrEmpty))
                return Fail(LocalDungeonSettlementStatus.ConfirmationSkipped,"NoPending");
            if(!tryPending && !run.Current(account))throw new LocalEntryLeaseException();
            // Read only, including duplicates. The receipt is a database fact rather than an in-memory phase flag.
            var ledger=command is LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand
                ?context.Snapshot.Get<LocalAssetsSnapshot>():null;
            var assets=await ReadSettlementAssetsAsync(context.SessionId,account,token,ledger);token.ThrowIfCancellationRequested();
            if(run.Definition?.Abaddon==true)
            {
                LocalAbaddonRules.RequireEntry(assets,run);
                if(command is LocalDungeonFreeCardCommand or LocalDungeonPaidCardCommand)
                    return Fail(LocalDungeonSettlementStatus.Rejected,"Abaddon PVF disables reward cards");
            }
            LocalDungeonBossConfirmationCommand? confirmation=command as LocalDungeonBossConfirmationCommand;
            if(tryPending)
            {
                if(!pending!.Current(account,run))
                    return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ConfirmationSkipped,
                        account,run,null,assets,Apply:true,Reason:"Pending confirmation identity expired")
                        {PendingConfirmation=LocalDungeonPendingConfirmationState.Empty});
                var pendingRoom=LocalWisdomStory.Room(run);
                if(pending.Confirmations.Length>pendingRoom.Monsters.Count(m=>m.Type==3)
                    || pending.Confirmations.Any(r=>r is null)
                    || pending.Confirmations.Select(r=>r.Actor).Distinct().Count()!=pending.Confirmations.Length)
                    throw new InvalidDataException("Pending confirmations exceed the current generated bosses");
                foreach(var candidate in pending.Confirmations)
                    if(LocalDungeonSettlementRules.ConfirmationTarget(account,assets,run,new(candidate.Actor,pending.CharacterId,candidate.CompleteBody)).Type!=3)
                        throw new InvalidDataException("Pending confirmation no longer names a generated boss");
                if(!run.DungeonCleared)
                {
                    LocalDungeonSettlementRules.ValidateConfirmationDeaths(account,assets,run);
                    return Fail(LocalDungeonSettlementStatus.ConfirmationSkipped,"Awaiting committed boss-room completion");
                }
                var first=pending.Confirmations[0];
                confirmation=new(first.Actor,pending.CharacterId,first.CompleteBody);
            }
            LocalDungeonSettlementReceiptInput input;LocalDungeonSettlementReceiptResult result;string key;bool replay;
            LocalLostLandEffects? joann=null;
            var nextCharacter=account.Selected!;
            LocalDungeonSettlementState state;
            LocalDungeonSettlementStatus status;
            if(command is LocalDungeonCinematicClearCommand)
            {
                ushort actor=LocalDungeonSettlementRules.CinematicClearActor(account,assets,run);
                input=LocalDungeonSettlementRules.Proof(account,assets,run,actor,
                    System.Text.Encoding.UTF8.GetBytes("LocalTemplePeakCinematicClear/v1").ToImmutableArray());
                key=LocalDungeonSettlementRules.EntryKey(run);
                result=new(input.ElapsedMilliseconds,0,input.MonsterExperienceTotals);
                state=old?.Current(account,run)==true?old:new(run.Owner,run.Epoch,run.CharacterId,run.RunId,actor,
                    assets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(run)));
                replay=assets.Receipts.ContainsKey(key);status=replay?LocalDungeonSettlementStatus.EntryReplay:LocalDungeonSettlementStatus.Entered;
            }
            else if(confirmation is {} boss)
            {
                var target=LocalDungeonSettlementRules.ConfirmationTarget(account,assets,run,boss);
                var room=LocalWisdomStory.Room(run);
                bool stormObject=LocalStormLaneRules.Supported(run.Definition!.Id)&&room.StormCleanup is {} cleanup
                    &&boss.Actor==LocalDungeonNavigation.ActorBase(run)+cleanup.Index;
                // 通关用假 Boss(75100) 与遗忘之森(7157) 的脚本怪都是 Type0：它们的确认
                // 是副本通关确认，不是普通对象点击，必须允许进入结算 entry。
                // 无 Type3 的终点完成清场后才把阻塞演员的确认送入结算。
                bool markerConfirmation=run.DungeonCleared&&target is {Type:<3,BlocksRoom:true,Dummy:false}
                    &&run.Definition.IsBossRoom(room)
                    &&room.Monsters.All(m=>m.Type!=3)&&run.DeadActors.Contains(boss.Actor);
                bool dungeonClearConfirmation=target.Code==LocalDungeonCombatRules.DungeonClearFakeBossCode
                    ||target.Dummy||markerConfirmation
                    ||LocalDungeonCombatRules.ForgottenForestClearVictim(account,assets,run)==boss.Actor;
                if(target.Type!=3&&!dungeonClearConfirmation||stormObject||run.Definition.Hope is not null&&!run.Definition.IsBossRoom(room))
                {
                    if(tryPending)LocalDungeonSettlementRules.ValidateConfirmationDeaths(account,assets,run);
                    return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ObjectConfirmed,
                        account,run,old,assets,Apply:false,Reason:"Ordinary generated object confirmation; no death or clear decision")
                        {ConfirmationActor=boss.Actor});
                }
                if(!run.Definition!.IsBossRoom(room))
                    throw new InvalidDataException("Boss confirmation is outside the current boss room");
                // For a completed room Proof below checks every committed death, category and actor again with the totals.
                if(!run.DungeonCleared)LocalDungeonSettlementRules.ValidateConfirmationDeaths(account,assets,run);
                bool currentPending=pending?.Current(account,run)==true;
                var same=currentPending?pending!.Confirmations.SingleOrDefault(r=>r.Actor==boss.Actor):null;
                if(same is not null && !same.CompleteBody.AsSpan().SequenceEqual(boss.CompleteBody.AsSpan()))
                    throw new InvalidDataException("Pending boss confirmation conflicts with its original complete input");
                if(!run.DungeonCleared)
                {
                    if(same is not null)
                        return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.PendingConfirmation,
                            account,run,null,assets,Reason:"Exact pending boss confirmation; no clear decision")
                            {ConfirmationActor=boss.Actor,PendingConfirmation=pending});
                    var saved=currentPending?pending!:new LocalDungeonPendingConfirmationState(run.Owner,run.Epoch,run.CharacterId,
                        run.RunId,room.X,room.Y,room.MapId,run.Definition.ResourceHash,run.DeathCycle,[]);
                    if(saved.Confirmations.Length>=room.Monsters.Count(m=>m.Type==3))
                        throw new InvalidDataException("Pending confirmations exceed the current generated bosses");
                    saved=saved with {Confirmations=saved.Confirmations.Add(new(boss.Actor,boss.CompleteBody))};
                    return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.PendingConfirmation,
                        account,run,null,assets,Apply:true,Reason:"Pending boss confirmation; no death or clear decision")
                        {ConfirmationActor=boss.Actor,PendingConfirmation=saved});
                }
                var confirmationBody=boss.CompleteBody;
                if(LocalDungeonSettlementRules.CinematicClearSupported(run))
                {
                    if(boss.Actor!=LocalDungeonSettlementRules.CinematicClearActor(account,assets,run))
                        throw new InvalidDataException("Cinematic confirmation names another actor");
                    confirmationBody=System.Text.Encoding.UTF8.GetBytes("LocalTemplePeakCinematicClear/v1").ToImmutableArray();
                }
                input=LocalDungeonSettlementRules.Proof(account,assets,run,boss.Actor,confirmationBody,OculusScope(context,account,assets,run));
                key=LocalDungeonSettlementRules.EntryKey(run);
                // 剧情可能由服务端先结算，真实 C117 可能随后才到（或相反）。两份正文不同但确认的是
                // 同一次首领死亡，沿用已入库的那份；两份不同的客户端正文仍按冲突拒绝。
                if((LocalStoryDungeonRules.IsStory(run)||run.Definition.Id==LocalWeiyangStory.Dungeon||run.Definition.Hope is not null
                    ||run.Definition.Id==13&&room.MapId==57926&&boss.Actor==LocalDungeonSettlementRules.ScriptedSettlementActor(run))
                    &&assets.Receipts.ContainsKey(key))
                {
                    string stored=LocalDungeonSettlementRules.ReadEntry(account,assets,run).Body;
                    string server=Convert.ToBase64String(LocalWeiyangStory.Confirmation(account.Selected!.Id,boss.Actor).AsSpan());
                    if(stored==server||input.Body==server)input=input with {Body=stored};
                }
                result=new(input.ElapsedMilliseconds,0,input.MonsterExperienceTotals);
                state=old?.Current(account,run)==true?old:new(run.Owner,run.Epoch,run.CharacterId,run.RunId,boss.Actor,
                    assets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(run)));
                replay=assets.Receipts.ContainsKey(key);status=replay?LocalDungeonSettlementStatus.EntryReplay:LocalDungeonSettlementStatus.Entered;
            }
            else
            {
                var scope=OculusScope(context,account,assets,run);
                var entry=LocalDungeonSettlementRules.ReadEntry(account,assets,run,scope);
                state=old?.Current(account,run)==true?old:new(run.Owner,run.Epoch,run.CharacterId,run.RunId,entry.BossActor);
                key=LocalDungeonSettlementRules.ResultKey(run);
                if(command is LocalOculusMovieCompletedCommand)
                {
                    // C1645/01 is the native kind3 movie-close signal, including
                    // a user skip. It authorizes only this UI handoff, never a
                    // death, clear, reward, or a recovered/new challenge.
                    if(scope is not {Mode:0 or 2 or 6} || old?.Current(account,run)!=true)
                        throw new InvalidDataException("Movie completion requires the current committed Oculus result entry");
                    return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                        state.OculusMovieCompleted?LocalDungeonSettlementStatus.MovieReplay:LocalDungeonSettlementStatus.MovieCompleted,
                        account,run,state with {OculusMovieCompleted=true},Apply:!state.OculusMovieCompleted));
                }
                if(scope is not null&&!state.OculusMovieCompleted)
                    throw new InvalidDataException("Oculus result must follow its native movie-close request");
                if(command is LocalDungeonPlayResultCommand play)
                {
                    if(play.CompleteBody.IsDefaultOrEmpty || play.CompleteBody.Length>4096)throw new InvalidDataException("Missing complete play result body");
                    input=entry with {Body=Convert.ToBase64String(play.CompleteBody.AsSpan())};
                    replay=assets.Receipts.ContainsKey(key);
                    LocalOculusClearRewardPlan? oculusPlan=null;
                    if(!replay&&scope is not null)
                    {
                        string body=input.Body;
                        if(_pendingReward is {} saved)
                        {
                            if(saved.Body!=body||saved.AssetRevision!=assets.Revision||saved.CharacterRevision!=account.Selected!.Revision
                                ||saved.AccountRevision!=assets.AccountRevision
                                ||JsonSerializer.Serialize(saved.Qualification)!=JsonSerializer.Serialize(scope))
                                throw new InvalidDataException("Oculus reward retry changed its original owner, revision or complete result");
                            LocalOculusRewardEntitlements.Validate(saved.Plan);oculusPlan=saved.Plan;
                        }
                        else
                        {
                            oculusPlan=LocalOculusRewardEntitlements.Freeze(account,assets,run,oculus!.Get(scope.Mode)!.Dungeon,
                                oculusRewards??throw new InvalidDataException("Oculus reward catalog is unavailable"),_time.GetUtcNow(),
                                upper=>(uint)Random.Shared.NextInt64(upper));
                            _pendingReward=new(body,scope,assets.Revision,account.Selected!.Revision,assets.AccountRevision,oculusPlan);
                        }
                    }
                    // A replay consumes the original plan, including legacy empty results.
                    // It must not reroll or acquire a reward after a catalog update.
                    uint rewardWeight=replay?0:LocalDungeonSettlementRules.RewardWeight(account,assets,run);
                    if(rewardWeight>0&&run.WeddingTrialRun!=Guid.Empty)
                        nextCharacter=LocalWeddingTrial.Settle(nextCharacter,run);
                    LocalDungeonCardRewardPlan? freeCard=null;LocalDungeonPaidCardRewardPlan? paidCard=null;
                    if(!replay&&!run.Definition!.DisableClearReward&&run.Definition.UsesOrdinaryRewards&&rewardWeight!=0)
                    {
                        if(_pendingCards is {} frozen)
                        {
                            if(frozen.Body!=input.Body||frozen.Weight!=rewardWeight||frozen.Rank!=play.RankPoint)
                                throw new InvalidDataException("Card retry changed its original clear qualification");
                            freeCard=frozen.Free;paidCard=frozen.Paid;
                        }
                        else
                        {
                            freeCard=cardRewards?.Plan(run,rewardWeight,play.RankPoint,account.Selected!,luck,
                                run.Definition.Hope is not null&&account.Premium.Privilege.Active(_time.GetUtcNow()));
                            paidCard=run.Definition.DedicatedDropsOnly||run.Definition.Aeterna is not null?null:paidCardRewards?.Plan(run,rewardWeight,account.Selected!,luck);
                            if(freeCard?.Luck is not null||paidCard?.Luck is not null)
                                _pendingCards=new(account.OwnerGuid,account.Epoch,account.Selected!.Id,run.RunId,input.Body,rewardWeight,play.RankPoint,freeCard,paidCard);
                        }
                    }
                    result=replay ? LocalDungeonSettlementRules.ReadResult(assets,run,entry)
                        : new(entry.ElapsedMilliseconds,play.RankPoint,entry.MonsterExperienceTotals,FreeCardReward:freeCard,PaidCardReward:paidCard)
                        {NamedExperience=entry.NamedExperience,
                         SpecialReward=run.Definition!.DisableClearReward||!run.Definition.UsesOrdinaryRewards||rewardWeight==0?null:
                            specialRewards?.Plan(account,assets,run,_time.GetUtcNow()),
                          CompletionReward=run.Definition.DisableClearReward||!run.Definition.UsesOrdinaryRewards?null:
                            completionRewards?.Plan(run,rewardWeight==0?1:rewardWeight),
                          OculusReward=oculusPlan,
                          AbaddonReward=run.Definition.Abaddon?LocalAbaddonRules.Reward(assets,run):null};
                    if(!replay&&run.Definition is {Id:LocalNormalFiend.Dungeon,DisableClearReward:false}
                        &&nextCharacter.Gameplay.Progression.Hp!=0)
                    {
                        var reward=completionRewards?.Plan(run,1)??throw new InvalidDataException("Normal Fiend reward templates missing");
                        result=result with {CompletionReward=LocalNormalFiend.Limit(reward,assets,
                            await assetsStore.ReadAbaddonHistoryAsync(account,token),_time.GetUtcNow())};
                    }
                    if((run.Definition!.DisableClearReward||!run.Definition.UsesOrdinaryRewards)&&(result.FreeCardReward is not null||result.PaidCardReward is not null
                        ||result.SpecialReward is not null||result.CompletionReward is not null&&run.Definition.Id!=LocalNormalFiend.Dungeon))
                        throw new InvalidDataException("Settlement violates the dungeon clear-reward restriction");
                    if(result.PaidCardReward is {} paidPlan)
                    {
                        LocalDungeonSettlementRules.ValidatePaidPlan(paidPlan);
                        if(paidPlan.Surprise&&!LocalDungeonSettlementRules.PremiumDungeonMatches(run.Definition.Id,paidPlan))
                            throw new InvalidDataException("Surprise-card planning belongs to a different dungeon");
                    }
                    if(result.SpecialReward is {} specialPlan)LocalDungeonSpecialRewardRules.Validate(specialPlan);
                    state=state with {PaidCardRevealed=LocalDungeonSettlementRules.HasPaidCardClaim(assets,run,result)};
                    if(!replay&&scope is null&&LocalDungeonClearExperienceRules.Eligible(run.Definition)&&clearExperience is not null)
                    {
                        var rate=clearExperience.ClearExperience;
                        ulong before=nextCharacter.Gameplay.Progression.Experience;
                        uint basis=LocalDungeonClearExperienceRules.Award(entry.MonsterExperienceTotals,rate,before);
                        var rankRate=clearExperience.RankExperience;
                        uint rank=rankRate is null?0:LocalDungeonClearExperienceRules.RankAward(basis,play.RankPoint,rankRate,before);
                        LocalClearGrowthProof? growth=null;
                        if(nextCharacter.Gameplay.ClearGrowth is {} drug&&drug.ExpiresAt>_time.GetUtcNow().ToUnixTimeMilliseconds()
                            &&!(drug.Bonus is {ExcludeValley:true}&&run.Gate==LocalValleyTowerRules.Gate))
                        {
                            growth=new(drug.Item,clearExperience.EventMultiplier){Bonus=drug.Bonus};
                            basis=LocalDungeonClearExperienceRules.WithGrowth(basis,rank,before,growth);
                        }
                        else if(context.Snapshot.Get<LocalLostLandEffects>() is {} active&&active.Applies(account,run.Definition))
                        {
                            uint boosted=LocalDungeonClearExperienceRules.WithJoann(basis,rank,before);
                            if(boosted>basis){basis=boosted;joann=active.Spend();}
                        }
                        uint award=checked(basis+rank);
                        if(award>0)
                        {
                            var change=LocalProgressionRules.AddExperience(nextCharacter.Job,nextCharacter.Level,nextCharacter.Stats,
                                nextCharacter.Gameplay.Progression,award,progression??throw new InvalidDataException("Clear experience progression is unavailable"));
                            byte previousLevel=nextCharacter.Level;
                            nextCharacter=nextCharacter with {Level=change.Level,Stats=change.Stats,
                                Gameplay=LocalSkillBuilds.ApplyProgression(nextCharacter.Gameplay,change.Progression)};
                            if(change.Level!=previousLevel&&(change.Progression.GrowType&15)!=0&&skills is not null)
                                nextCharacter=nextCharacter with {Gameplay=LocalSkillsRules.Advance(nextCharacter.Job,change.Level,
                                    nextCharacter.Gameplay,change.Progression.GrowType,skills)};
                        }
                        result=result with {ClearExperienceAward=basis,RankExperienceAward=rank,ClearExperience=new(LocalDungeonClearExperienceRules.Policy,rate,
                            before,nextCharacter.Gameplay.Progression.Experience){Rank=rankRate,JoannItem=joann?.Potion??0,Growth=growth}};
                    }
                    LocalDungeonClearExperienceRules.Validate(result,run);
                    if(result.RankPoint!=play.RankPoint
                        || result.ElapsedMilliseconds!=entry.ElapsedMilliseconds
                        || !result.MonsterExperienceTotals.SequenceEqual(entry.MonsterExperienceTotals))
                        throw new InvalidDataException("Play result conflicts with its frozen settlement");
                    status=replay?LocalDungeonSettlementStatus.ResultReplay:LocalDungeonSettlementStatus.Completed;
                    bool immediateCompletion=!replay&&result.FreeCardReward is null&&result.CompletionReward is not null;
                    state=state with {ResultSent=true,EmptyCardRevealed=state.EmptyCardRevealed||run.Definition.Abaddon||LocalWeiyangRules.IsEntrance(run.Definition.Id)||immediateCompletion
                        || (result.OculusReward is null||replay)&&LocalDungeonSettlementRules.HasFreeCardClaim(assets,run,result)};
                }
                else
                {
                    result=LocalDungeonSettlementRules.ReadResult(assets,run,entry);
                    // A no-card N35 still drives the native C69/C70 result UI.
                    // Acknowledge only a durable completed result, without
                    // opening a card window, timer, claim or another write.
                    if(run.Definition!.Abaddon && command is LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand)
                        return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                            command is LocalDungeonCardLayoutCommand?LocalDungeonSettlementStatus.Layout:LocalDungeonSettlementStatus.Scroll,
                            account,run,state,assets,result));
                    state=state with {PaidCardRevealed=LocalDungeonSettlementRules.HasPaidCardClaim(assets,run,result)};
                    state=state with {EmptyCardRevealed=state.EmptyCardRevealed
                        || LocalDungeonSettlementRules.HasFreeCardClaim(assets,run,result)};
                    if(command is LocalDungeonFreeCardCommand or LocalDungeonCardTimeoutCommand)
                    {
                        var card=command as LocalDungeonFreeCardCommand??new(0,true,[0]);
                        try{return await ClaimAsync(card,account,assets,run,state,result,token);}
                        catch(InvalidDataException ex) when(ex.Message==LocalAssetMutations.DestinationFullReason
                            ||ex.Data[nameof(LocalAssetLimitKind)] is LocalAssetLimitKind.Gold or LocalAssetLimitKind.Weight)
                        {
                            if(command is LocalDungeonFreeCardCommand)
                                return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                                    LocalDungeonSettlementStatus.Rejected,account,run,state,Reason:ex.Message){CardCapacityBlocked=true});
                            // Re-arm the same frozen reward. A stale timer still names the previous timestamp.
                            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                                LocalDungeonSettlementStatus.CardTimeoutBlocked,account,run,
                                state with {FreeCardTimeoutBlocked=true,FreeCardOpenedAt=_time.GetTimestamp()},Apply:true,Reason:ex.Message));
                        }
                    }
                    if(command is LocalDungeonPaidCardCommand paid)
                        return await ClaimPaidAsync(paid,account,assets,run,state,result,token);
                    state=state with {ResultSent=true,LayoutSent=state.LayoutSent || command is LocalDungeonCardLayoutCommand,
                        EmptyCardRevealed=state.EmptyCardRevealed,
                        FreeCardOpenedAt=command is LocalDungeonCardLayoutCommand ? state.FreeCardOpenedAt??_time.GetTimestamp():state.FreeCardOpenedAt};
                    return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(command is LocalDungeonCardLayoutCommand?LocalDungeonSettlementStatus.Layout:LocalDungeonSettlementStatus.Scroll,
                        account,run,state,assets,result,true));
                }
            }
            var receipt=new LocalRewardReceipt(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result));
            if(replay)
            {
                var prior=assets.Receipts[key];
                if(prior.Revision<=0 || prior.Input!=receipt.Input || prior.Result!=receipt.Result)
                    throw new InvalidDataException("Settlement duplicate conflicts with the original complete input or result");
                if(!prior.Grants.IsEmpty)
                {
                    if(result.FreeCardReward is not null||result.CompletionReward is null)
                        throw new InvalidDataException("Settlement result carries an unexpected immediate grant");
                    LocalDungeonCompletionRewardRules.ValidateCombinedGrants(null,result.CompletionReward,prior.Grants);
                }
                return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(status,account,run,state,assets,result,true)
                    {ConfirmationActor=confirmation?.Actor??0,Oculus=input.Oculus is not null&&party?.Phase==LocalOculusPhase.Cleared?party:null,
                        PendingConfirmation=confirmation is not null && pending is {Confirmations.IsDefaultOrEmpty:false}?LocalDungeonPendingConfirmationState.Empty:null});
            }
            var resultCharacter=nextCharacter;
            if(result.AbaddonReward is {} fixedMaterial)
            {
                var row=run.Definition!.AbaddonMailRewards.Single(row=>row.Floor==0);
                var delivery=LocalAbaddonMailRules.Deliver(resultCharacter,row,LocalAbaddonMailRules.FinalKey(run.AbaddonEntry!.Day,
                    LocalAbaddonRules.Claims(assets.Receipts,run.AbaddonEntry.Day)),_time.GetUtcNow());
                resultCharacter=delivery.Character;result=result with {AbaddonMail=delivery.Mail};
            }
            if(command is LocalDungeonPlayResultCommand&&run.Definition!.Abaddon)
                result=result with {AbaddonTimes=LocalAbaddonMailRules.Times(await assetsStore.ReadAbaddonHistoryAsync(account,token),run,result.ElapsedMilliseconds)};
            receipt=receipt with {Result=JsonSerializer.Serialize(result)};
            // A clear reward must not depend on the optional free-card gold plan.
            // If the kill weight is zero (for example a fully scripted cleanup),
            // the PVF completion material is committed with the result receipt so
            // it still reaches the bag exactly once and remains replay-fenced.
            var immediateGrants=!replay&&result.FreeCardReward is null&&result.CompletionReward is {} completion
                ?LocalDungeonCompletionRewardRules.Grants(completion):ImmutableArray<LocalAssetGrant>.Empty;
            var planned=LocalAssetMutations.PlanChange(account,assets,[],immediateGrants,new(),receipt,resultCharacter);
            if(result.AbaddonReward is {} awardedMaterial)planned=LocalAbaddonRules.AttachReward(planned,run,key,awardedMaterial,true);
            var write=await assetsStore.PrepareGameplayChangeAsync(account,assets,resultCharacter,planned,token);
            try
            {
                if(result.AbaddonMail is null)LocalPreparedGameplayProof.Validate(write,account,assets,resultCharacter,planned);
                else LocalCommerceExecutor.ValidatePrepared(account,assets,resultCharacter,
                    LocalBattlePassGameplayProgress.Normalize(write,account,assets,resultCharacter,planned),write.ProposedAccount,write.ProposedAssets);
                var success=new CommandEffect("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(status,write.ProposedAccount,run,state,write.ProposedAssets,result,true)
                    {Joann=joann,ConfirmationActor=confirmation?.Actor??0,Oculus=input.Oculus is not null&&party?.Phase==LocalOculusPhase.Cleared?party:null,
                        PendingConfirmation=confirmation is not null && pending is {Confirmations.IsDefaultOrEmpty:false}?LocalDungeonPendingConfirmationState.Empty:null});
                return new("LocalDungeonSettlement",Prepared:new LocalDungeonPreparedEffect(write,success,Fail(LocalDungeonSettlementStatus.PersistenceFailure,"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException ex){return Fail(LocalDungeonSettlementStatus.LeaseLost,"Settlement owner or current revision was retired @"+ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim());}
        catch(LocalEntryPersistenceException ex){return Fail(LocalDungeonSettlementStatus.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Fail(LocalDungeonSettlementStatus.Rejected,ex.Message);}
        catch(JsonException ex){return Fail(LocalDungeonSettlementStatus.Rejected,ex.Message);}
        catch(OverflowException){return Fail(LocalDungeonSettlementStatus.Rejected,"Settlement totals exceed native widths");}
    }
    private LocalOculusClearQualification? OculusScope(CommandContext context,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(run.Definition is not {} definition||!LocalOculusRewardRules.Supported(definition.Id))return null;
        var party=context.Snapshot.Get<LocalOculusState>();
        if(party?.Current(account,context.Snapshot.Get<LocalChannelState>())!=true||(oculus is null?null:LocalOculusLayoutRules.Resolve(oculus,party)) is not {} mode
            ||mode.SourceHash!=party.SourceHash)
            throw new InvalidDataException("Oculus settlement lacks its current retained source owner");
        return LocalOculusClearRules.Qualify(account,assets,party,mode,run);
    }
    private async ValueTask<CommandEffect> ClaimPaidAsync(LocalDungeonPaidCardCommand command,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonSettlementState state,
        LocalDungeonSettlementReceiptResult result,CancellationToken token)
    {
        if(result.OculusReward is not null)throw new InvalidDataException("Oculus source disables paid cards");
        if(command.Member!=0 || command.CompleteBody.IsDefault || command.CompleteBody.Length!=2
            || command.CompleteBody[0]!=1 || command.CompleteBody[1]!=command.Member
            || !state.LayoutSent && !LocalDungeonSettlementRules.HasPaidCardClaim(assets,run,result))
            throw new InvalidDataException("Empty paid card requires the local member, complete native selector and confirmed layout");
        var claimed=state with {ResultSent=true,PaidCardRevealed=true};
        CommandEffect Success(LocalAccountSnapshot owner,LocalAssetsSnapshot committed)=>new("LocalDungeonSettlement",
            new LocalDungeonSettlementOutcome(result.PaidCardReward is null?LocalDungeonSettlementStatus.EmptyPaidCard:LocalDungeonSettlementStatus.PaidCard,
                owner,run,claimed,committed,result,true));
        if(LocalDungeonSettlementRules.HasPaidCardClaim(assets,run,result))return Success(account,assets);
        var reward=result.PaidCardReward;
        if(reward is not null)LocalDungeonSettlementRules.ValidatePaidPlan(reward);
        if(assets.Gold<(reward?.Cost??0))throw new InvalidDataException("Paid-card price exceeds the payment-before-reward wallet");
        ImmutableArray<LocalAssetGrant> grants=reward is null?[]:reward.Items.Select(item=>
            new LocalAssetGrant(item.Template,item.Count,item.Attributes,item.Raw119,item.Detail)).ToImmutableArray();
        var cardLuck=LocalDungeonCardLuckRules.Claim(account.Selected!,reward?.Luck,reward?.Items??[],luck);
        var receipt=LocalDungeonSettlementRules.PaidCardReceipt(run,result,cardLuck.Proof);
        ImmutableArray<LocalSpecialAsset> specialGrants=default;var cardCharacter=cardLuck.Character;
        if(reward is not null)cardCharacter=LocalDungeonCardArtifactRules.Grant(cardCharacter,reward,out specialGrants);
        if(!specialGrants.IsDefault)receipt=receipt with {SpecialGrants=specialGrants};
        var planned=LocalAssetMutations.PlanChange(account,assets,[],grants,new(Gold:(long)(reward?.Gold??0)-(reward?.Cost??0)),receipt);
        var write=await assetsStore.PrepareGameplayChangeAsync(account,assets,cardCharacter,planned,token);
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,assets,cardCharacter,planned);
            if(!LocalDungeonSettlementRules.HasPaidCardClaim(write.ProposedAssets,run,result))
                throw new InvalidDataException("Prepared paid-card transaction omitted its complete committed grant receipt");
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
        // Oculus [result board]0 opens the dedicated state9/10 card input.
        // Its manual local-member C71 is sent without a C70/ACK70 guard. The
        // permanent result and retained committed clear remain authoritative.
        bool oculusManual=result.OculusReward is not null&&state.ResultSent&&!command.Automatic
            &&command.CompleteBody.AsSpan().SequenceEqual(new byte[]{0,0});
        if(command.StormExitRun is {} exiting && (exiting!=run.RunId||run.Gate!=LocalStormLaneRules.Gate
            ||run.Definition is null||!LocalStormLaneRules.Supported(run.Definition.Id)||!run.DungeonCleared
            ||!state.Current(account,run)||!state.ResultSent||state.ExitOption is not null||!command.Automatic))
            throw new InvalidDataException("Storm Lane exit requires the current committed clear");
        if(command.Member!=0 || !oculusManual&&command.StormExitRun is null&&!state.LayoutSent && !LocalDungeonSettlementRules.HasFreeCardClaim(assets,run,result))
            throw new InvalidDataException("Free card requires the current local member and native layout confirmation");
        if(!command.CompleteBody.IsDefault && !(command.Automatic
            ? command.CompleteBody.Length==1 && command.CompleteBody[0]==0
            : command.CompleteBody.Length==2 && command.CompleteBody[0]==0 && command.CompleteBody[1]==0))
            throw new InvalidDataException("Free card differs from its complete native input");
        var claimed=state with {ResultSent=true,EmptyCardRevealed=true,FreeCardTimeoutBlocked=false};
        CommandEffect Success(LocalAccountSnapshot owner,LocalAssetsSnapshot committed,bool mailed=false)=>new("LocalDungeonSettlement",
            new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.FreeCard,owner,run,claimed,committed,result,true){FreeCardMailed=mailed});
        if(result.OculusReward is {} oculusReward)
        {
            if(oculusReward.Ordinal==0||LocalOculusRewardEntitlements.HasClaim(assets,run,oculusReward))return Success(account,assets);
            var oculusPlanned=LocalOculusRewardEntitlements.Claim(account,assets,run,oculusReward);
            var oculusWrite=await assetsStore.PrepareGameplayChangeAsync(account,assets,account.Selected!,oculusPlanned,token);
            try
            {
                LocalPreparedGameplayProof.Validate(oculusWrite,account,assets,account.Selected!,oculusPlanned);
                var failure=new CommandEffect("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                    LocalDungeonSettlementStatus.PersistenceFailure,account,run,state,Reason:"Oculus special-card claim rolled back"));
                return new("LocalDungeonSettlement",Prepared:new LocalDungeonPreparedEffect(oculusWrite,
                    Success(oculusWrite.ProposedAccount,oculusWrite.ProposedAssets),failure));
            }
            catch{oculusWrite.Dispose();throw;}
        }
        // Previously announced empty v1 groups remain empty even after an update.
        if(result.FreeCardReward is not {} reward)return Success(account,assets);
        // Automatic [00] and manual [00,00] name the same member's entitlement.
        // The clicked visual card is retained by the client and is not on the wire.
        if(LocalDungeonSettlementRules.HasFreeCardClaim(assets,run,result))return Success(account,assets);
        var cardLuck=LocalDungeonCardLuckRules.Claim(account.Selected!,reward.Luck,reward.Items,luck);
        var receipt=LocalDungeonSettlementRules.FreeCardReceipt(run,reward,result.SpecialReward,result.CompletionReward,cardLuck.Proof);
        var cardCharacter=LocalDungeonCardArtifactRules.Grant(cardLuck.Character,reward,out var artifactGrants);
        if(!artifactGrants.IsDefault)receipt=receipt with {SpecialGrants=artifactGrants};
        if(result.SpecialReward is {} special)
        {
            LocalDungeonSpecialRewardRules.Validate(special);
            uint dungeon=LocalDungeonSpecialRewardRules.Dungeon(special);
            if(specialRewards is null)
                throw new InvalidDataException("Special-card frozen limit lacks its original or explicit additional allowance");
            var (_,used,limit)=LocalDungeonSpecialRewardCredits.Read(assets,special.Day,specialRewards.DailyLimit(dungeon),dungeon);
            if(special.Limit>limit)
                throw new InvalidDataException("Special-card frozen limit lacks its original or explicit additional allowance");
            if(special.Ordinal==0?used<special.Limit:used!=special.Ordinal-1)
                throw new InvalidDataException("Special-card daily qualification changed since the frozen clear");
        }
        LocalDungeonSettlementRules.ValidateFreePlan(reward);
        var grants=LocalDungeonSettlementRules.FreeGrants(reward,result.SpecialReward,result.CompletionReward);
        LocalAssetsSnapshot planned;
        bool mailed=false;
        try{planned=LocalAssetMutations.PlanChange(account,assets,[],grants,new(Gold:reward.Gold),receipt);}
        catch(InvalidDataException ex) when(ex.Message==LocalAssetMutations.DestinationFullReason
            ||ex.Data[nameof(LocalAssetLimitKind)] is LocalAssetLimitKind.Weight)
        {
            if(!LocalMailboxRules.CanDeliverSemiRaid(cardCharacter.Gameplay.Mailbox,grants.Length))throw;
            (cardCharacter,_)=LocalMailboxRules.DeliverSemiRaid(cardCharacter,receipt.Key,
                LocalDungeonSettlementRules.FreeCardMailTitle,grants,_time.GetUtcNow());
            var mail=cardCharacter.Gameplay.Mailbox.DeliveryReceipts[receipt.Key];
            receipt=receipt with {Result=JsonSerializer.Serialize(new LocalDungeonFreeCardReceiptResult(reward.Gold){Luck=cardLuck.Proof,Mail=mail})};
            planned=LocalAssetMutations.PlanChange(account,assets,[],[],new(Gold:reward.Gold),receipt,cardCharacter);
            mailed=true;
        }
        if(result.SpecialReward is {Ordinal:>0} grantedSpecial)
            planned=LocalAssetMutations.PlanChange(account,planned,[],[],new(),
                receipt with {Key=LocalDungeonSpecialRewardRules.Key(grantedSpecial.Day,grantedSpecial.Ordinal,LocalDungeonSpecialRewardRules.Dungeon(grantedSpecial))});
        var write=await assetsStore.PrepareGameplayChangeAsync(account,assets,cardCharacter,planned,token);
        try
        {
            if(mailed)LocalCommerceExecutor.ValidatePrepared(account,assets,cardCharacter,
                LocalBattlePassGameplayProgress.Normalize(write,account,assets,cardCharacter,planned),write.ProposedAccount,write.ProposedAssets);
            else LocalPreparedGameplayProof.Validate(write,account,assets,cardCharacter,planned);
            if(!LocalDungeonSettlementRules.HasFreeCardClaim(write.ProposedAssets,run,result))
                throw new InvalidDataException("Prepared free-card transaction omitted its frozen entitlement");
            var success=Success(write.ProposedAccount,write.ProposedAssets,mailed);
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
        // 成品服希洛克：门结算后客户端可能再发 C72(2,2,1)/(1,2,1)，服务端只回 S72(1,action,option)，
        // 回图由 C46 或这里触发，不走普通副本的翻牌/离开流程。战斗中的门不接受。
        if(context.Snapshot.Get<LocalRaidState>() is {ValidSiroco:true,Timer.Running:true}
            &&(run.Gate==LocalSirocoRun.Gate&&run.DungeonCleared||run.Phase is LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting))
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.SirocoExitAcknowledged,account,run,old));
        // 漩涡终局 C72 预览/确认可能晚于自动回营。确认复用 C46 的回营路径，不再领普通翻牌。
        if(command.Option==2&&context.Snapshot.Get<LocalRaidState>() is
                {ValidClassic:true,Classic.Prey:false,Finished:true,Timer.Running:true} fiend
            &&context.Snapshot.Get<LocalAssetsSnapshot>()?.Receipts.ContainsKey(LocalClassicRewards.Key(fiend.LastRun))==true
            &&(run is {Gate:LocalClassicRaidRun.FiendGate,DungeonCleared:true}&&run.RunId==fiend.LastRun
                ||run.Phase==LocalDungeonPhase.Idle&&context.Snapshot.Get<LocalChannelState>() is
                    {Kind:LocalChannelKind.Fiendwar,Position.Area:2 or 33}))
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.SirocoExitAcknowledged,account,run,old));
        if(LocalWisdomRules.Supported(run.Definition?.Id)||LocalRubyCurse.Supported(run.Definition?.Id??0)
            ||run.Gate==LocalSirocoChallenge.Gate||LocalDarkDimension.Courtyard(run.Definition?.Id??0))
            return await ExitWisdomAsync(command,context,account,run,old,token);
        if(command.Action==2)
        {
            // Native action2 updates the proposed button choice only. The client
            // sends action1 separately when it actually confirms leaving.
            if(old?.Current(account,run)!=true || !old.ResultSent || old.ExitOption is not null)
                return Reject("Choice preview before the current committed result");
            var currentAssets=await ReadSettlementAssetsAsync(context.SessionId,account,token,context.Snapshot.Get<LocalAssetsSnapshot>());
            var entry=LocalDungeonSettlementRules.ReadEntry(account,currentAssets,run,OculusScope(context,account,currentAssets,run));
            LocalDungeonSettlementRules.ReadResult(currentAssets,run,entry);
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ChoicePreview,account,run,old,currentAssets));
        }
        string body=Convert.ToBase64String(command.CompleteBody.AsSpan());
        if(old?.Exited(account,run)==true)
        {
            // Next-task emits [1,1|2,1] followed by [1,3,1] for one click.
            // ACKing the outer confirmation would overwrite the native window's
            // committed destination with option3 and force a town transition.
            bool confirmation=command.CompleteBody.AsSpan().SequenceEqual(new byte[]{1,3,1})
                && old.ExitOption is 1 or 2
                && old.ExitBody==Convert.ToBase64String(new byte[]{1,old.ExitOption.Value,1});
            if(old.ExitBody!=body && !confirmation)return Reject("Settlement exit conflicts with its original option");
            var assets=await assetsStore.ReadAssetsAsync(account,token);
            if(confirmation)return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
                LocalDungeonSettlementStatus.ExitConfirmed,account,run,old,assets));
            var returned=new LocalRevivalOutcome(LocalRevivalStatus.Returned,account,assets,run);
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.ExitReplay,account,run,old,assets){Return=returned});
        }
        if(old?.Current(account,run)!=true || !old.ResultSent || old.ExitOption is not null)
            return Reject("No current committed settlement result to exit");
        if(command.Option==0&&run.Definition?.Abaddon!=true&&RetryExhausted(account.Selected))
            return Reject("No fatigue available for a retry");
        var before=await ReadSettlementAssetsAsync(context.SessionId,account,token);
        var proof=LocalDungeonSettlementRules.ReadEntry(account,before,run,OculusScope(context,account,before,run));
        LocalDungeonSettlementRules.ReadResult(before,run,proof);
        if(command.Option==1&&!old.LayoutSent&&proof.Oculus is null&&run.Definition?.Abaddon!=true&&!LocalWeiyangRules.IsEntrance(run.Definition?.Id))
            return Reject("Select-other exit before native card layout");
        var state=old with {ExitOption=command.Option,ExitBody=body,ExitDungeon=run.Definition!.Id,ExitGate=run.Gate,
            NextOrdinaryDungeon=run.DungeonCleared&&run.PartyMemberCount<=1?run.Definition.LegacyStage?.NextDungeon??0:0,
            ExitStoryQuest=run.DungeonCleared&&run.Definition.QuestConnections.Count==1
                ?run.Definition.QuestConnections.Single():(ushort)0};
        // Reuse the actual return transaction and town recovery barrier. No
        // reward or second transaction is introduced by the option handshake.
        var inner=await next.ExecuteAsync(new LocalDungeonReturnCommand(),context,token);
        CommandEffect Project(CommandEffect effect)
        {
            if(effect.Outcome is not LocalRevivalOutcome returned || returned.Result!=LocalRevivalStatus.Returned)
                return Reject("The native town return did not commit");
            // Native retry/select options continue with real15/16, without a town35.
            // Keep the same committed return facts but release only this scene barrier.
            // The Weiyang client may send C1782 immediately after the town projection, without C35.
            if(command.Option is 0 or 1 || state.WeiyangTownReturn())returned=returned with {Recovery=null};
            return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Exited,
                returned.Account,returned.Run,state,returned.Assets,Apply:true){Return=returned});
        }
        return inner.Prepared is {} prepared?new("LocalDungeonSettlement",Prepared:new ExitPrepared(prepared,Project)):Project(inner);
    }
    // C72 only authorizes the return. Match the live GM exemption and 06:00
    // refresh used by C16 without spending or persisting the next run's cost.
    private bool RetryExhausted(LocalCharacter character)=>LocalPlayPolicy.Current.Fatigue!=0
        &&LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,_time.GetUtcNow()).Fatigue==0;
    private async ValueTask<CommandEffect> ExitWisdomAsync(LocalDungeonSettlementExitCommand command,CommandContext context,
        LocalAccountSnapshot account,LocalDungeonState run,LocalDungeonSettlementState? old,CancellationToken token)
    {
        CommandEffect Reject(string reason)=>new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Rejected,account,run,old,Reason:reason));
        var before=await ReadSettlementAssetsAsync(context.SessionId,account,token);
        if(run.Gate==LocalSirocoChallenge.Gate&&run.Definition?.Id==LocalSirocoChallenge.Last&&command.Option!=3)
            return Reject("Completed Siroco challenge can only return to town");
        ushort boss=run.Gate==LocalSirocoChallenge.Gate?LocalSirocoChallenge.RequireClear(account,before,run)
            :LocalDarkDimension.Courtyard(run.Definition?.Id??0)?LocalDarkDimension.RequireClear(account,before,run)
            :LocalRubyCurse.Supported(run.Definition?.Id??0)
            ?LocalRubyCurse.RequireClear(account,before,run):LocalWisdomRules.RequireClear(account,before,run);
        if(command.Option==0&&!LocalDarkDimension.Courtyard(run.Definition?.Id??0)&&RetryExhausted(account.Selected!))
            return Reject("No fatigue available for a special dungeon retry");
        if(command.Option==0&&LocalWisdomRules.Supported(run.Definition!.Id)&&!LocalWisdomRules.CanRetry(account,before,run.Definition,_time.GetUtcNow()))
            return Reject("Not enough time guide stones for a Wisdom retry");
        if(command.Action==2)return new("LocalDungeonSettlement",new LocalDungeonSettlementOutcome(
            LocalDungeonSettlementStatus.ChoicePreview,account,run,old,before));
        // This is an exit projection, never a fabricated result/card receipt.
        var state=new LocalDungeonSettlementState(run.Owner,run.Epoch,run.CharacterId,run.RunId,boss)
            {ExitOption=command.Option,ExitBody=Convert.ToBase64String(command.CompleteBody.AsSpan()),ExitDungeon=run.Definition!.Id,ExitGate=run.Gate};
        if(command.Option==0&&run.Gate==LocalWisdomRules.Gate&&LocalWisdomRules.Supported(run.Definition.Id)&&account.Selected is {} actor)
            state=state with {WisdomRetry=new(context.Snapshot.Get<LocalChannelState>()?.SelectionGeneration??0,
                actor.Town,actor.Area,run.Definition.Difficulty,run.Definition.Id)};
        var inner=await next.ExecuteAsync(new LocalDungeonReturnCommand(),context,token);
        CommandEffect Project(CommandEffect effect)
        {
            if(effect.Outcome is not LocalRevivalOutcome returned||returned.Result!=LocalRevivalStatus.Returned)
                return Reject("The special dungeon town return did not commit");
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
