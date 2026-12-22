using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task WeiyangStory()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var towns=new LocalTownRoutes(resources);var catalog=new LocalDungeonCatalog(resources,quests);
        await WeiyangBoss(quests,towns,catalog,native:false);
        await WeiyangBoss(quests,towns,catalog,native:true);
    }

    private static async Task WeiyangBoss(LocalQuestCatalog quests,LocalTownRoutes towns,LocalDungeonCatalog catalog,bool native)
    {
        var quest=quests.Get(8720)!;
        const uint dungeon=400000186;
        Check.True(towns.DungeonGate(125,1)==246);
        var f=await Seed("weiyang",quests:new LocalGameplayRulesTests.QuestCatalog(quest,quests.Get(8719)!));
        var selected=f.Account.Selected! with {Town=125,Area=1,X=505,Y=224,Revision=f.Account.Selected!.Revision+1};
        using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=selected,Characters=[selected]},false,default))
        {write.Commit();f.Account=write.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(f.Account.Selected is {Town:125,Area:1});
        selected=f.Account.Selected! with {Level=100,Gameplay=f.Account.Selected!.Gameplay with
            {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(8717,1).Add(8718,1).Add(8719,1)}}};
        Check.True(!catalog.AvailableForCharacter(246,selected).Contains(dungeon));
        selected=LocalQuestsRules.Accept(selected,f.Assets,quest,quests);
        var state=selected.Gameplay.Quests;
        LocalCharacter WithState(LocalQuestState next)=>selected with {Gameplay=selected.Gameplay with {Quests=next}};
        Check.True(!catalog.AvailableForCharacter(246,WithState(state with {Cleared=state.Cleared.Remove(8719)})).Contains(dungeon));
        Check.True(!catalog.AvailableForCharacter(246,WithState(state with {Active=state.Active.SetItem(8720,
            state.Active[8720] with {ObjectiveHash=new('D',64)})})).Contains(dungeon));
        Check.True(!catalog.AvailableForCharacter(246,selected with {Level=99}).Contains(dungeon));
        Check.True(!catalog.AvailableForCharacter(245,selected).Contains(dungeon));
        Check.True(catalog.AvailableForCharacter(246,selected).Contains(dungeon),
            string.Join(" | ",catalog.UnavailableMainlineMazes.Where(issue=>issue.Dungeon==dungeon)));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,selected,f.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Run=LocalDungeonState.Empty;
        var navigation=new LocalDungeonExecutor(f.Store,towns,catalog,new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
        // The observed C16 trace retained the first 20 bytes. Supply the standard final zero flag.
        var request=RequestParser.Enter(Convert.FromHexString("BA84D7170100000000FFFF00000000001022000000"));
        Check.True(LocalDungeonPackets.SupportedOptions(request)&&request.Difficulty==1&&request.QuestHint==8720);
        var enter=new LocalDungeonEnterCommand(request.Dungeon,LocalDungeonPackets.SupportedOptions(request),request.QuestHint)
            {Difficulty=request.Difficulty,ChallengeStage=request.Field5};
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(enter)).Result);
        var selector=await Navigate(new LocalDungeonSelectCommand(LocalDungeonPackets.ReadSelector(Convert.FromHexString("BA84D717"))));
        Check.True(selector.Result==LocalDungeonStatus.SelectorOpened,selector.Reason??selector.Status);
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(enter with {Difficulty=0})).Result);
        var started=await Navigate(enter);
        Check.True(started.Result==LocalDungeonStatus.EntryStarted,started.Reason??started.Status);
        var definition=f.Run.Definition!;
        Check.True(definition.Id==dungeon&&definition.Difficulty==1&&definition.QuestConnections.SetEquals([8720]));
        Check.Equal(400000710U,definition.Start.MapId);
        foreach(uint map in new uint[]{400000710,400000713,400000712,400000711,400000714,400000715,400000716,400000717,400000709})
        {
            var room=definition.Rooms.Single(r=>r.MapId==map);
            if(room.MapId!=definition.Start.MapId)
            {
                var moved=await Navigate(new LocalDungeonMoveCommand(room.X,room.Y));
                Check.True(moved.Result==LocalDungeonStatus.RoomStarted,moved.Reason??moved.Status);
            }
            Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
            ushort first=LocalDungeonNavigation.ActorBase(f.Run);
            for(int i=0;i<room.Monsters.Length;i++)await Kill(f,checked((ushort)(first+i)));
        }
        Check.True(!f.Run.DungeonCleared&&!f.Run.ClearedRooms.Contains((6,1)));
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[8720].Remaining[0]);
        Check.True(LocalWeiyangStory.Layer(definition,f.Run.Room!));
        var layer=new LocalDungeonMoveCommand(6,1){Layer=true,Sequence=21};
        Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(layer)).Result);
        Check.Equal(400000708U,f.Run.Scene!.MapId);
        ushort terminal=LocalDungeonNavigation.SceneActorBase(f.Run);
        var removal=Death(terminal,ushort.MaxValue);
        removal=removal with {CompleteBody=removal.CompleteBody.SetItem(68,7)};
        // 233256:957–958; remap only the run's actor and player keys.
        var hit=Convert.FromHexString("BA01000001000000000000000000000000007D1E470000000000B03C000001110101000016470000000000010004045101000000015E3E016400000000581C0100000000E6056D01000000000000000000000000F574BC4D");
        BinaryPrimitives.WriteUInt32LittleEndian(hit,terminal);
        BinaryPrimitives.WriteUInt16LittleEndian(hit.AsSpan(4),selected.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(hit.AsSpan(33),selected.Id);
        var report=LocalDungeonPackets.ReadDeathReport(hit);
        var kill=new LocalDungeonDeathCommand(report.ActorKey,report.ReportedOwnerKey,report.CompleteBody);
        var confirmation=Convert.FromHexString("0100BA010000000011000000006400000000581C0100000000E6056D010000000000000000000000");
        BinaryPrimitives.WriteUInt16LittleEndian(confirmation,selected.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),terminal);
        var confirm=native?new LocalDungeonBossConfirmationCommand(terminal,selected.Id,confirmation.ToImmutableArray())
            :Confirmation(terminal,selected.Id);
        var death=native?kill:removal;
        async Task<LocalDungeonCombatOutcome> Report(LocalDungeonDeathCommand command)
            =>(LocalDungeonCombatOutcome)f.Apply(await Combat(f,command)).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(death)).Result);
        Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(Death(terminal,selected.Id))).Result);
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(kill with {CompleteBody=kill.CompleteBody.SetItem(31,0)})).Result);
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(kill with {CompleteBody=kill.CompleteBody.SetItem(43,0)})).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(5,1))).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(layer with {Sequence=22})).Result);
        Sql(f.Path,"CREATE TRIGGER weiyang_abort BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'rollback'); END");
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(death)).Result);
        Sql(f.Path,"DROP TRIGGER weiyang_abort");
        Check.True(!f.Run.DungeonCleared&&!f.Run.DeadActors.Contains(terminal));
        Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[8720].Remaining[0]);
        var completed=await Report(death);
        Check.True(completed.Result==LocalDungeonCombatStatus.Accepted,completed.Reason??completed.Status);
        Check.True(f.Run.DungeonCleared);
        Check.Equal(native?LocalDungeonCombatRules.Version:LocalDungeonCinematicDestroy.Version,completed.ProvenanceVersion);
        if(!native)Check.True(completed.ExperienceAward==0&&completed.Drops.IsEmpty);
        Check.Equal(0U,f.Account.Selected!.Gameplay.Quests.Active[8720].Remaining[0]);
        Check.True(!catalog.AvailableForCharacter(246,f.Account.Selected!).Contains(dungeon));
        long revision=f.Assets.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,(await Report(death)).Result);
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(native?removal:kill)).Result);
        Check.Equal(LocalDungeonCombatStatus.Rejected,(await Report(death with {CompleteBody=death.CompleteBody.SetItem(18,42)})).Result);
        Check.Equal(revision,f.Assets.Revision);
        var cold=await new SqliteStateStore(f.Path).ReadAssetsAsync(f.Account,default);
        LocalQuestsRules.RequireCompletedDungeonObjective(f.Account.Selected!,cold,quest,f.Quests,f.Run,f.Account);
        Check.True(LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run)==terminal);
        Check.Equal(!native,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,cold,f.Run,f.Run.Scene!,terminal).ScriptedRemoval);
        var settled=await Execute(f,confirm);
        Check.True(settled.Result==LocalDungeonSettlementStatus.Entered,settled.Reason??settled.Status);
        Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,confirm)).Result);
        Check.Equal(Convert.ToBase64String(confirm.CompleteBody.AsSpan()),LocalDungeonSettlementRules.ReadEntry(f.Account,f.Assets,f.Run).Body);
        var result=LocalDungeonSettlementPackets.ReadPlayResult(Convert.FromHexString("000000010100000000006363040000000000000000000000ECB40000537F00007BD10000AD840000090000000000000000DE3EF6A5"),true);
        var play=native?new LocalDungeonPlayResultCommand(result.RankPoint,result.CompleteBody):Play();
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,play)).Result);
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,play)).Result);
    }
}
