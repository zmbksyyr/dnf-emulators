using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// Frozen inside the existing accepted ClientDelegated combat operation. It is
// not an alternate death endpoint and does not introduce a new trust policy.
public sealed record LocalBattlePassCombatProof(LocalDungeonState BeforeRun,LocalDungeonState NextRun,
    LocalDungeonRoom Room,ushort Actor)
{
    // 3455 等 Boss 房还有活动被动 hunt 目标时，提交与证明都必须暂缓通关。
    public bool PendingPassiveHunt {get;init;}
    internal bool PendingMonsterHunt {get;init;}
    public ImmutableArray<LocalBattlePassMissionEvent> Events(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot next)
    {
        var (input,result)=ValidatePending(account,before,next);
        var events=ImmutableArray.CreateBuilder<LocalBattlePassMissionEvent>();events.Add(new(1));
        if(input.Type==3||LocalWisdomRules.IsWatcherBoss(BeforeRun.Definition,Room.Monsters[Actor-LocalDungeonNavigation.SceneActorBase(BeforeRun)]))
            events.Add(new(2));
        if(result.DungeonCleared)
        {
            string revivePrefix=$"revive:{BeforeRun.RunId:N}:";
            if(!before.Receipts.Keys.Any(key=>key.StartsWith(revivePrefix,StringComparison.Ordinal)))
                events.Add(new(5));
            // Use the admitted dungeon, never the requested route or a room's map ID.
            // Revival only disqualifies the no-coin objective, not a destination clear.
            uint dungeon=BeforeRun.Definition!.Id;
            if(BeforeRun.Gate==LocalStormLaneRules.Gate&&LocalStormLaneRules.Supported(dungeon))
                events.Add(new(8,Parameter:93));
            else if(dungeon is LocalWisdomRules.Dungeon or 100002511 or 100002512)
                events.Add(new(8,Parameter:95));
            else if(dungeon is >=100000176 and <=100000181)
                events.Add(new(52));
        }
        // Type0 requires separately established recommended-dungeon eligibility;
        // type6 requires an authoritative score. Neither follows from this proof.
        return events.ToImmutable();
    }
    public void ValidateMaterialized(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot materialized)
    {
        string key=ValidateRun(account,before);
        if(!materialized.Receipts.TryGetValue(key,out var receipt)||receipt.Revision!=materialized.Revision
            ||materialized.Revision!=checked(before.Revision+1))throw new InvalidDataException("Battle Pass combat proof was not materialized with its death");
        RequirePlayerSource(receipt);
        _=LocalDungeonCombatRules.ReadCommittedDeath(account,materialized,NextRun,Room,Actor,allowScriptTerminal:false);
    }
    private (LocalDungeonDeathReceiptInput Input,LocalDungeonDeathReceiptResult Result) ValidatePending(
        LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        string key=ValidateRun(account,before);
        if(next.Owner!=before.Owner||next.Epoch!=before.Epoch||next.CharacterId!=before.CharacterId
            ||!next.Receipts.TryGetValue(key,out var receipt)||receipt.Key!=key||receipt.Revision!=0)
            throw new InvalidDataException("Battle Pass combat proof requires its new pending death receipt");
        var input=RequirePlayerSource(receipt);
        var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)
            ??throw new InvalidDataException("Battle Pass combat result is absent");
        ushort first=LocalDungeonNavigation.SceneActorBase(BeforeRun);var monster=Room.Monsters[Actor-first];
        var body=Convert.FromBase64String(input.Body).ToImmutableArray();
        var report=new LocalDungeonDeathCommand(Actor,body.Length>=6?BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan()[4..]):(ushort)0,body);
        if(!LocalDungeonCombatRules.BodyMatches(report)||report.ReportedOwnerKey!=account.Selected!.Id
            ||BeforeRun.InCinematicLayer&&BeforeRun.Definition!.Id==LocalWeiyangStory.Dungeon&&!LocalWeiyangStory.PlayerKill(report,account.Selected.Id)
            ||LocalDungeonCombatRules.Input(account,BeforeRun,Room,Actor,monster,report,input.ExperienceHash,input.ExperienceAward)!=receipt.Input
            ||JsonSerializer.Serialize(result)!=receipt.Result||result.Actor!=Actor||result.ExperienceAward>input.ExperienceAward
            ||result.Maps.IsDefault||!result.Maps.SequenceEqual(LocalDungeonCombatRules.RoomMaps(Room))
            ||result.Totals.IsDefault||!result.Totals.SequenceEqual(NextRun.MonsterExperienceTotals)
            ||result.ClearElapsedMilliseconds!=NextRun.ClearElapsedMilliseconds)
            throw new InvalidDataException("Battle Pass combat input differs from its frozen player spawn");
        bool roomClear=LocalDungeonCombatRules.ClearsRoomOnDeath(BeforeRun,NextRun,Room,PendingMonsterHunt);
        bool dungeonClear=LocalDungeonCombatRules.ClearsDungeonOnDeath(BeforeRun,NextRun,Room,roomClear,PendingPassiveHunt,cinematic:false)
            &&(BeforeRun.Definition!.Hope is null||LocalHopeAdmission.CanClear(before,NextRun));
        if(result.RoomCleared!=roomClear||result.DungeonCleared!=dungeonClear||NextRun.DungeonCleared!=(BeforeRun.DungeonCleared||dungeonClear)
            ||!NextRun.ClearedRooms.SetEquals(roomClear?BeforeRun.ClearedRooms.Add((Room.X,Room.Y)):BeforeRun.ClearedRooms))
            throw new InvalidDataException("Battle Pass combat clear fact differs from the accepted run transition");
        return(input,result);
    }
    private string ValidateRun(LocalAccountSnapshot account,LocalAssetsSnapshot before)
    {
        if(!BeforeRun.Current(account)||BeforeRun.Phase!=LocalDungeonPhase.Ready||BeforeRun.RunId==Guid.Empty
            ||BeforeRun.Definition is null||BeforeRun.Scene!=Room
            ||!BeforeRun.InitializedRooms.Contains((Room.X,Room.Y))
            ||BeforeRun.Death is not null||account.Selected!.Gameplay.Progression.Hp==0
            ||before.Owner!=account.OwnerGuid||before.Epoch!=account.Epoch||before.CharacterId!=account.Selected.Id
            ||!NextRun.Current(account)||NextRun.Phase!=BeforeRun.Phase||NextRun.RunId!=BeforeRun.RunId
            ||NextRun.Definition!=BeforeRun.Definition||NextRun.Scene!=Room||NextRun.ActorFirst!=BeforeRun.ActorFirst
            ||BeforeRun.DeadActors.Contains(Actor)||!NextRun.DeadActors.SetEquals(BeforeRun.DeadActors.Add(Actor)))
            throw new InvalidDataException("Battle Pass combat proof lacks a current first player death transition");
        if(BeforeRun.InCinematicLayer)
        {
            if(BeforeRun.Room is not {} stage||stage.CinematicLayer!=Room||!LocalWisdomStory.Loaded(BeforeRun)
                ||NextRun.Room!=stage||!LocalWisdomStory.Loaded(NextRun)||BeforeRun.DungeonCleared)
                throw new InvalidDataException("Battle Pass combat proof requires a loaded story combat layer");
            var quests=account.Selected.Gameplay.Quests.Active;
            if(LocalWisdomStory.StormLayer(BeforeRun.Definition,stage))
            {
                // 13406 仅移除随行友军，五只 1088 是普通敌人，末只清房但不能直接通关。
                if(BeforeRun.Gate!=LocalStormLaneRules.Gate||NextRun.DungeonCleared
                    ||!quests.TryGetValue(12171,out var storm)||storm.Remaining is not [1])
                    throw new InvalidDataException("Battle Pass combat proof is not the active Storm Lane story layer");
            }
            else if(LocalChaosStory.IsRoom(BeforeRun.Definition,stage))
            {
                if(NextRun.DungeonCleared||NextRun.ClearedRooms.Contains((Room.X,Room.Y))
                    ||!quests.TryGetValue(LocalChaosStory.Quest,out var chaos)||chaos.Remaining is not [1]
                    ||!BeforeRun.DeadActors.Contains(LocalDungeonNavigation.ActorBase(BeforeRun)))
                    throw new InvalidDataException("Battle Pass combat proof requires the second Aventus battle");
            }
            else if(!LocalWeiyangStory.Layer(BeforeRun.Definition,stage)||!NextRun.DungeonCleared
                ||!NextRun.ClearedRooms.Contains((Room.X,Room.Y))
                ||!quests.TryGetValue(LocalWeiyangStory.Quest,out var active)
                ||!ResourcePins.Matches(active.ObjectiveHash,LocalWeiyangStory.QuestHash,"quest#8720")||active.Remaining is not [1])
                throw new InvalidDataException("Battle Pass combat proof is not the loaded Weiyang story boss");
        }
        ushort first=LocalDungeonNavigation.SceneActorBase(BeforeRun);int index=Actor-first;
        if(index<0||index>=Room.Monsters.Length||Room.Monsters[index].Dummy||Room.Monsters[index].AiScriptIndex is not null)
            throw new InvalidDataException("Battle Pass combat actor is not an ordinary generated monster");
        string key=LocalDungeonCombatRules.DeathKey(BeforeRun,Room,Actor);
        if(before.Receipts.ContainsKey(key))throw new InvalidDataException("Battle Pass combat death is already committed");
        return key;
    }
    private static LocalDungeonDeathReceiptInput RequirePlayerSource(LocalRewardReceipt receipt)
    {
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)
            ??throw new InvalidDataException("Battle Pass combat source is absent");
        if(input.Source!=LocalDungeonCombatRules.Source||input.Version!=LocalDungeonCombatRules.Version
            ||input.Class!=1||input.Opcode!=39||input.CleanupBossActor!=0||input.CompanionActor!=0
            ||input.ScriptTerminal is not null||input.Dummy||input.AiScriptIndex is not null)
            throw new InvalidDataException("Battle Pass combat source is not the existing ordinary player attribution policy");
        return input;
    }
}
