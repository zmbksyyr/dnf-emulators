using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    // 路线表里同格三层以上的房间都要能逐层走到底，不能只认前两层。
    internal static Task StoryChainModels()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var definitions=new LocalDungeonCatalog(resources,quests).PreparedDefinitions();
        var broken=new List<string>();
        foreach(var maps in new uint[][]
        {
            [70138,70172,70173,70174],[655636,655637,655638],[655976,655977,655978,655979],
            [292106756,100000506,100000507],[100000489,100000446,292106782],[70193,70202,70351],[655674,655675,655676]
        })
        {
            var rooms=definitions.SelectMany(d=>d.Rooms.Select(r=>(d,r))).Where(x=>x.r.MapId==maps[0]&&!x.d.QuestConnections.IsEmpty).ToArray();
            if(rooms.Length==0)broken.Add($"{maps[0]}: missing");
            foreach(var (d,r) in rooms)
            {
                var actual=LocalDungeonNavigation.Stages(r).Select(s=>s.MapId).ToArray();
                if(!actual.SequenceEqual(maps))broken.Add($"dgn{d.Id}/{d.MazeIndex} boss={d.IsBossRoom(r)} q={string.Join(',',d.QuestConnections)} {string.Join('>',actual)} alias={string.Join(',',r.MapAliases)}");
            }
        }
        Check.True(broken.Count==0,string.Join("\n",broken));
        return Task.CompletedTask;
    }
    // 同一格连续换三、四层的剧情房。对照台湾版 f1a95c5e 的 SirocoQuestChain.NextLayer。
    internal static async Task StoryChains()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var definitions=new LocalDungeonCatalog(resources,quests).PreparedDefinitions();
        foreach(var (id,maps,dummy) in new (ushort,uint[],bool)[]
        {
            (3265,[70138,70172,70173,70174],true),(7911,[655636,655637,655638],true),
            (7962,[655674,655675,655676],true),(7979,[655976,655977,655978,655979],false)
        })
        {
            var quest=quests.Get(id)!;
            var definition=definitions.Single(d=>d.QuestConnections.Contains(id)&&d.Rooms.Any(r=>r.MapId==maps[0]));
            var room=definition.Rooms.Single(r=>r.MapId==maps[0]);
            var f=await Seed("story-chain-"+id,room,quests:new LocalGameplayRulesTests.QuestCatalog([quest,..quest.Required.SelectMany(g=>g).Distinct().Select(q=>quests.Get(q)!)]));
            var character=f.Account.Selected! with {Level=100};
            character=character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with
                {Active=ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(id,new(quest.Hash,[1],ImmutableHashSet<string>.Empty)),
                    Cleared=quest.Required.SelectMany(group=>group).Distinct().ToImmutableDictionary(q=>q,_=>(byte)1)}}};
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var none=ImmutableHashSet<(byte,byte)>.Empty;
            f.Run=f.Run with {Definition=definition,Room=room,RewardLevel=100,Phase=LocalDungeonPhase.Loading,
                Visited=ImmutableHashSet.Create((room.X,room.Y)),InitializedRooms=none,InitializedLayers=none};
            var navigation=new LocalDungeonExecutor(f.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),f.Store,f.Quests,true);
            async Task<LocalDungeonOutcome> Navigate(SessionCommand command)
                =>(LocalDungeonOutcome)f.Apply(await navigation.ExecuteAsync(command,f.Context,default)).Outcome!;
            uint Remaining()=>f.Account.Selected!.Gameplay.Quests.Active[id].Remaining[0];
            ushort sequence=20;
            async Task Next(uint map)
            {
                var moved=await Navigate(new LocalDungeonMoveCommand(room.X,room.Y){Layer=true,Sequence=++sequence});
                Check.True(moved.Result==LocalDungeonStatus.RoomStarted,$"{id}/{map}: {moved.Reason??moved.Status}");
                Check.Equal(map,f.Run.Scene!.MapId);
                Check.Equal((byte)1,f.Run.TransitionMode);Check.True(f.Run.CreateCurrentRoom);
                Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
                Check.Equal(map,f.Run.Scene!.MapId);
            }
            Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
            // 进房不等于看完剧情：最后一层之前不能算完成。
            Check.True(!f.Run.DungeonCleared);Check.Equal(1U,Remaining());
            var actors=new HashSet<ushort>();
            void Distinct()
            {
                ushort first=LocalDungeonNavigation.SceneActorBase(f.Run);
                for(int i=0;i<f.Run.Scene!.Monsters.Length;i++)Check.True(actors.Add(checked((ushort)(first+i))));
            }
            Distinct();
            await Next(maps[1]);Distinct();
            Check.True(!f.Run.DungeonCleared);Check.Equal(1U,Remaining());
            var entrance=definition.Rooms.FirstOrDefault(r=>Math.Abs(r.X-room.X)+Math.Abs(r.Y-room.Y)==1);
            if(definition.IsBossRoom(room))
            {
                // 中途走回上一间再进来，开场电影已不会自动续播，整格必须重新创建并从头播放。
                Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(entrance!.X,entrance.Y))).Result);
                f.Run=f.Run with {ClearedRooms=f.Run.ClearedRooms.Add((entrance.X,entrance.Y))};
                Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
                Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(room.X,room.Y))).Result);
                Check.Equal(maps[0],f.Run.Scene!.MapId);Check.True(f.Run.CreateCurrentRoom);
                Check.Equal(LocalDungeonStatus.Loaded,(await Navigate(new LocalDungeonLoadedCommand())).Result);
                await Next(maps[1]);
            }
            foreach(uint map in maps.Skip(2)){await Next(map);Distinct();}
            if(dummy)
            {
                Check.True(!f.Run.DungeonCleared);Check.Equal(1U,Remaining());
                int slot=f.Run.Scene!.Monsters.IndexOf(f.Run.Scene.Monsters.Single(m=>m.BlocksRoom));
                var removal=Death(checked((ushort)(LocalDungeonNavigation.SceneActorBase(f.Run)+slot)),ushort.MaxValue,7);
                removal=removal with {CompleteBody=removal.CompleteBody.SetItem(73,0).SetItem(68,7)};
                var ended=(LocalDungeonCombatOutcome)f.Apply(await Combat(f,removal)).Outcome!;
                Check.True(ended.Result==LocalDungeonCombatStatus.Accepted,$"{id}: {ended.Reason}");
                Check.True(f.Run.DungeonCleared);Check.Equal(0U,Remaining());
            }
            else
            {
                Check.True(!f.Run.DungeonCleared);
                Check.Equal(LocalDungeonStatus.Rejected,(await Navigate(new LocalDungeonMoveCommand(room.X,room.Y){Layer=true,Sequence=++sequence})).Result);
                Check.Equal(LocalDungeonStatus.RoomStarted,(await Navigate(new LocalDungeonMoveCommand(entrance!.X,entrance.Y))).Result);
            }
        }
    }
}
