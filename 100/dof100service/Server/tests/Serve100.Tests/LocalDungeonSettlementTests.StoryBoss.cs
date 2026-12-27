using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task StoryBossDeaths()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var definitions=new LocalDungeonCatalog(resources,quests).PreparedDefinitions();
        foreach(ushort id in new ushort[]{3465,3468,3508,3581,3851,3864,3984})
        {
            var quest=quests.Get(id)!;
            var dungeon=definitions.SingleOrDefault(d=>d.QuestConnections.Contains(id)&&d.Rooms.Any(r=>LocalStoryBossLayer.SharedLayer(d,r)))
                ??throw new InvalidDataException($"Missing shared story boss for {id}");
            var room=dungeon.Rooms.Single(dungeon.IsBossRoom);
            var rule=LocalStoryBossLayer.Binding(dungeon,room)!;
            Check.Equal(id,rule.Quest);
            Check.True(quest.DestinationDungeons.Contains((int)dungeon.Id));
            if(id is not (3508 or 3984))Check.Equal(rule.Movie,LocalDungeonCinematicDestroy.Rule(room,rule.Slot)!.Movie);
            foreach(bool killedBeforeMovie in new[]{false,true})
            {
                string label=$"story-boss-{id}-{killedBeforeMovie}";
                var required=quest.Required.SelectMany(g=>g).Distinct().ToArray();
                var fixtureQuests=new LocalGameplayRulesTests.QuestCatalog(required.Concat(quest.Children).Append(id).Distinct().Select(q=>quests.Get(q)!).ToArray());
                var f=await Seed(label,room,quests:fixtureQuests,dungeonId:dungeon.Id);
                var c=f.Account.Selected!;
                var state=c.Gameplay.Quests with {Cleared=required.ToImmutableDictionary(q=>q,_=>(byte)1),
                    Active=c.Gameplay.Quests.Active.Where(p=>p.Key==id||id==3851&&p.Key==3852).ToImmutableDictionary()};
                byte level=checked((byte)quest.MinimumLevel);
                using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,
                    c with {Level=level,Gameplay=c.Gameplay with {Quests=state}},f.Assets,default))
                {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
                f.Run=f.Run with {Definition=dungeon,Room=room,RewardLevel=level,ActorFirst=501,
                    InitializedRooms=[(room.X,room.Y)],Visited=[(room.X,room.Y)]};
                var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(dungeon),new FoundationExecutor());
                async Task Navigate(SessionCommand command,LocalDungeonStatus status)
                {
                    var change=(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
                    Check.True(change.Result==status,$"{label} {command} {change.Result} {change.Reason}");
                }
                ushort first=LocalDungeonNavigation.ActorBase(f.Run),boss=checked((ushort)(first+rule.Slot));
                for(int i=0;i<room.Monsters.Length;i++)
                    if(i!=rule.Slot&&room.Monsters[i].BlocksRoom)await Kill(f,checked((ushort)(first+i)));
                if(killedBeforeMovie)
                {
                    await Kill(f,boss);
                    Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(boss,c.Id))).Result);
                }
                var progress=f.Account.Selected!.Gameplay.Progression;
                var assets=f.Assets;
                ushort seq=0;
                async Task Flip(uint map)
                {
                    await Navigate(new LocalDungeonMoveCommand(room.X,room.Y){Layer=true,Sequence=++seq},LocalDungeonStatus.RoomStarted);
                    Check.Equal(map,f.Run.Scene!.MapId);
                    await Navigate(new LocalDungeonLoadedCommand(),LocalDungeonStatus.Loaded);
                }
                if(rule.Prelude!=0){await Flip(rule.Prelude);Check.True(!LocalStoryBossLayer.Loaded(f.Run));}
                await Flip(rule.FinalMap);
                Check.True(LocalStoryBossLayer.Loaded(f.Run));
                Check.Equal(boss,LocalDungeonNavigation.SceneActorBase(f.Run));
                var removal=Report(boss,ushort.MaxValue,7);
                var result=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,removal)).Outcome!;
                Check.True(result.Result==(killedBeforeMovie?LocalDungeonCombatStatus.Replay:LocalDungeonCombatStatus.Accepted),
                    $"{label} {result.Result} {result.Reason}");
                Check.True(result.Drops.IsEmpty);Check.Equal(0u,result.ExperienceAward);
                Check.True(f.Run.DungeonCleared,label);
                if(killedBeforeMovie)Check.Equal(assets,f.Assets);
                Check.Equal(progress,f.Account.Selected!.Gameplay.Progression);
                Check.Equal(boss,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,room,boss).Actor);
                if(id!=3984)Check.True(f.Account.Selected.Gameplay.Quests.Active[id==3851?(ushort)3852:id].Remaining is [0],label);
                var confirmation=await Execute(f,Confirmation(boss,c.Id));
                Check.True(confirmation.Result==(killedBeforeMovie?LocalDungeonSettlementStatus.EntryReplay:LocalDungeonSettlementStatus.Entered),
                    $"{label} {confirmation.Result} {confirmation.Reason}");
                var revision=f.Assets.Revision;
                Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,removal)).Outcome!).Result);
                Check.Equal(revision,f.Assets.Revision);
            }
        }
    }
}
