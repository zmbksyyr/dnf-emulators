using System.Collections.Concurrent;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    // 逐个剧情副本，把终点房和带占位怪、过场的房间按“全部由玩家打死”重放一遍。
    // 任何阻塞演员被拒收，或清完后房间、副本不成立，都会让客户端停在原地。
    private static async Task StoryPlayerKillSweep(int shard,int shards)
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var watch=System.Diagnostics.Stopwatch.StartNew();var quests=new LocalQuestCatalog(pvf);quests.Prepare();
        var work=new LocalDungeonCatalog(pvf,quests).PreparedDefinitions()
            .Where(d=>!d.QuestConnections.IsEmpty&&LocalStoryDungeonRules.IsStory(new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,162,[d.Id],d,123)))
            .SelectMany(d=>d.QuestConnections.Order().Select(q=>(Definition:d,Quest:quests.Get(q)))).Where(r=>r.Quest is {UnsupportedReason:null})
            .Where((_,i)=>i%shards==shard).ToArray();
        var lines=new ConcurrentBag<string>();int scenes=0,rescued=0,routes=0;
        await Parallel.ForEachAsync(work,new ParallelOptions{MaxDegreeOfParallelism=6},async (row,_)=>
        {
            var (d,q)=(row.Definition,row.Quest!);
            string tag=$"{q.Id}\t{q.Grade}\t{q.Kind}\t{d.Id}/{d.MazeIndex}";
            try
            {
                Interlocked.Increment(ref routes);
                foreach(var room in d.Rooms.Where(r=>d.IsBossRoom(r)||!r.CinematicDestroys.IsEmpty||r.CinematicLayer is not null||r.Monsters.Any(m=>m.Dummy&&m.BlocksRoom)))
                foreach(var stage in room.CinematicLayer is {IndependentStage:true,Monsters.IsEmpty:false} layer?new[]{room,layer}:new[]{room})
                {
                    if(!stage.Monsters.Any(m=>m.BlocksRoom))continue;
                    var f=await StoryActor(80,3,100,q.Required.Select(g=>g[0]).ToArray());f.Quests=quests;
                    var target=q.Targets.FirstOrDefault();
                    int job=q.Targets.IsEmpty?Math.Max(q.Job,0):target!.Job,grow=q.Targets.IsEmpty?Math.Max(q.Grow,0):Math.Max(target!.Grow,0);
                    Sql(f.Path,$"UPDATE local_entry_characters SET job={job}");
                    f.Account=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
                    var hero=f.Account.Selected!;
                    hero=hero with {Gameplay=hero.Gameplay with {Progression=hero.Gameplay.Progression with {GrowType=(byte)grow}}};
                    bool forced=false;
                    try{hero=LocalQuestsRules.Accept(hero,f.Assets,q,quests);}
                    catch(InvalidDataException e)
                    {
                        // 前置任务未做时直接写入进行中的任务，这里只检查副本能否打完。
                        if(q.Kind!=LocalQuestKind.ClearMap){lines.Add($"SKIP\t{tag}\t{e.Message}");break;}
                        forced=true;lines.Add($"FORCED\t{tag}\t{e.Message}");
                        hero=hero with {Gameplay=hero.Gameplay with {Quests=hero.Gameplay.Quests with {Active=hero.Gameplay.Quests.Active.SetItem(q.Id,new(q.Hash,[1],[]))}}};
                    }
                    using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,hero,f.Assets,default))
                    {save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;}
                    bool inner=stage!=room;
                    f.Run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,hero.Id,LocalDungeonPhase.Ready,162,[d.Id],d,123)
                        {RunId=Guid.NewGuid(),RewardLevel=100,Room=room,Visited=[(room.X,room.Y)],InitializedRooms=[(room.X,room.Y)]};
                    if(inner)f.Run=f.Run with {Room=stage,InitializedLayers=[(room.X,room.Y)]};
                    Interlocked.Increment(ref scenes);
                    int first=LocalDungeonNavigation.ActorBase(f.Run);var bad=new List<string>();bool movie=false,skipped=false;
                    foreach(var (m,i) in stage.Monsters.Select((m,i)=>(m,i)).Where(r=>r.m.BlocksRoom).OrderBy(r=>r.m.Dummy))
                    {
                        var outcome=(LocalDungeonCombatOutcome)f.Apply(await new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                            new FoundationExecutor(),true,enableServerQuestDropRolls:false).ExecuteAsync(Death((uint)(first+i),hero.Id,rows:1),f.Context,default)).Outcome!;
                        if(forced&&outcome.Reason?.Contains("accepted current",StringComparison.Ordinal)==true){skipped=true;break;}
                        if(outcome.Result is not (LocalDungeonCombatStatus.Accepted or LocalDungeonCombatStatus.Replay))bad.Add($"slot{i}:{m.Code}:t{m.Type}{(m.Dummy?"d":"")} {outcome.Result} {outcome.Reason}");
                        movie|=outcome.ProvenanceVersion==LocalDungeonCinematicDestroy.Version;
                        if(f.Run.DungeonCleared)break;
                    }
                    if(skipped){lines.Add($"SKIP\t{tag}\tprerequisite state");continue;}
                    if(movie){Interlocked.Increment(ref rescued);lines.Add($"RESCUED\t{tag}\t{q.Name}\t{stage.MapId}");}
                    // 狩猎物件的任务还要击毁物件；多层结局由各自的用例走完整流程。
                    if(q.Kind==LocalQuestKind.HuntEnemy||q.Id is 3275 or 3449 or 12176 or 12421 or 12424)
                    {if(q.Kind!=LocalQuestKind.HuntEnemy)lines.Add($"SKIP\t{tag}\tdedicated multi-layer ending");else if(bad.Count>0)lines.Add($"STUCK\t{tag}\t{string.Join(" | ",bad)}");continue;}
                    bool end=d.IsBossRoom(room)&&(inner||room.CinematicLayer is not {IndependentStage:true});
                    if(end&&!f.Run.DungeonCleared)bad.Add("dungeon not cleared");
                    // 没有真 Boss 时客户端不发确认，服务端必须自己选得出结算目标并通过回执核对。
                    if(end&&!inner&&f.Run.DungeonCleared)
                    {
                        if(LocalDungeonSettlementRules.ScriptedSettlementActor(f.Run) is {} confirm)
                        {
                            try{LocalDungeonSettlementRules.Proof(f.Account,f.Assets,f.Run,confirm,[1]);}
                            catch(InvalidDataException e){bad.Add($"settlement {e.Message}");}
                        }
                        else if(!stage.Monsters.Any(m=>m is {Type:3,Dummy:false,BlocksRoom:true})&&!LocalDungeonSettlementRules.CinematicClearSupported(f.Run))bad.Add("no settlement actor");
                    }
                    if(f.Run.DungeonCleared&&q.Kind==LocalQuestKind.ClearMap&&q.Data[0]==stage.MapId&&f.Account.Selected!.Gameplay.Quests.Active[q.Id].Remaining.Any(n=>n!=0))bad.Add("quest not advanced");
                    if(bad.Count>0)lines.Add($"STUCK\t{tag}\t{q.Name}\t{stage.MapId}{(inner?" layer":"")}{(d.IsBossRoom(room)?" boss":"")}\t{string.Join(" | ",bad)}");
                }
            }
            catch(Exception e){lines.Add($"ERROR\t{tag}\t{e.GetType().Name} {e.Message}");}
        });
        string report=Environment.GetEnvironmentVariable("STORY_SWEEP_REPORT")??"";
        if(report.Length>0)await File.WriteAllLinesAsync($"{report}.{shard}",lines.Order().Prepend($"routes={routes} scenes={scenes} rescued={rescued}"));
        Check.True(scenes>20,$"Only {scenes} story scenes were replayed");
        var stuck=lines.Where(l=>l.StartsWith("STUCK",StringComparison.Ordinal)||l.StartsWith("ERROR",StringComparison.Ordinal)).Order().ToArray();
        Check.True(stuck.Length==0,$"{stuck.Length} story scenes stay blocked after player kills\n{string.Join('\n',stuck.Take(40))}");
    }
}
