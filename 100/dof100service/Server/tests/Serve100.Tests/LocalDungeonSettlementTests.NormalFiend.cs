using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private sealed class NormalFiendRewards : ILocalDungeonCompletionRewardCatalog
    {
        public string Hash=>new('A',64);
        public LocalDungeonCompletionRewardPlan Plan(LocalDungeonState run,uint rewardWeight)
            =>LocalNormalFiend.Reward(run.Definition!,SpecialMaterial(LocalNormalFiend.Particle),
                SpecialMaterial(LocalNormalFiend.Song),5);
    }

    internal static async Task NormalFiendClear()
    {
        var f=await Seed("normal-fiend",dungeonId:LocalNormalFiend.Dungeon);
        f.Run=f.Run with {Definition=f.Run.Definition! with {UsesOrdinaryRewards=false,DisableExperience=true}};
        await Kill(f,402);await Kill(f,403);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss())).Result);
        var rewards=new NormalFiendRewards();
        Sql(f.Path,"CREATE TRIGGER abort_normal_fiend BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'rollback'); END");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Play(),completionRewards:rewards)).Result);
        Sql(f.Path,"DROP TRIGGER abort_normal_fiend");
        Check.True(LocalItemRules.All(await f.Store.ReadAssetsAsync(f.Account,default)).IsEmpty);
        await VerifyNormalFiendReward(f,rewards);
        var row=f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)];
        var receipts=Enumerable.Range(1,13).ToImmutableDictionary(i=>$"run-{i}:result",i=>row with {Key=$"run-{i}:result"});
        var hero=new LocalAbaddonHistory(f.Assets.CharacterId,"hero",receipts);
        var now=DateTimeOffset.UtcNow;
        var raw=rewards.Plan(f.Run,1);
        Check.Equal(1,LocalNormalFiend.Limit(raw,f.Assets,[hero],now).Items.Length);
        Check.Equal(2,LocalNormalFiend.Limit(raw,f.Assets,[hero],now.AddDays(7)).Items.Length);
        var others=Enumerable.Range(2,7).Select(id=>hero with {Character=(ushort)id}).ToImmutableArray();
        Check.Equal(1,LocalNormalFiend.Limit(raw,f.Assets,others,now).Items.Length);
    }

    private static async Task VerifyNormalFiendReward(Fixture f,ILocalDungeonCompletionRewardCatalog rewards)
    {
        var result=await Execute(f,Play(),completionRewards:rewards);
        Check.True(result.Result==LocalDungeonSettlementStatus.Completed,result.Reason??"Normal Fiend clear failed");
        Check.True(result.Receipt is {FreeCardReward:null,PaidCardReward:null,SpecialReward:null,
            CompletionReward.Items:[{Template.TemplateId:LocalNormalFiend.Particle,Count:>=4 and <=6},
                {Template.TemplateId:LocalNormalFiend.Song,Count:50}]});
        var cold=new SqliteStateStore(f.Path);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        var revision=f.Assets.Revision;
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play())).Result);
        Check.Equal(revision,f.Assets.Revision);
        foreach(var item in result.Receipt!.CompletionReward!.Items)
            Check.Equal(item.Count,LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==item.Template.TemplateId).Count);
    }

    internal static async Task NormalFiendRoute(LocalDungeonCatalog catalog,LocalTownRoutes towns,PvfResourceProvider resources)
    {
        var f=await StormFixture("normal-fiend-route");
        var actor=f.Account.Selected! with {Town=115,Area=1,X=250,Y=210,Revision=f.Account.Selected!.Revision+1};
        using(var position=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=actor,Characters=[actor]},false,default))
        {
            position.Commit();f.Account=position.Proposed;f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        }
        f.Run=LocalDungeonState.Empty;
        var executor=new LocalDungeonExecutor(f.Store,towns,catalog,new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Dungeon(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
        Check.Equal(201,towns.DungeonGate(115,1)!.Value);
        Check.Equal(LocalDungeonStatus.SelectorOpened,(await Dungeon(new LocalDungeonSelectCommand(0))).Result);
        var enter=new LocalDungeonEnterCommand(LocalNormalFiend.Dungeon,true,0);
        Check.Equal(LocalDungeonRejection.MaterialUnavailable,(await Dungeon(enter)).Rejection);
        Check.Equal((ushort)156,f.Account.Selected!.Gameplay.Progression.Fatigue);
        var items=new LocalPvfItemTemplates(resources);
        foreach(uint id in new[]{LocalNormalFiend.Ticket,LocalNormalFiend.Particle,LocalNormalFiend.Song})items.PrepareGm(id);
        await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [LocalGiftBoxRules.Grant(items.GetGm(LocalNormalFiend.Ticket)!,1,DateTimeOffset.UtcNow)],new()));
        var started=await Dungeon(enter);
        Check.True(started.Result==LocalDungeonStatus.EntryStarted,started.Reason??"Normal Fiend refused admission");
        Check.Equal(LocalDungeonStatus.EntryReplay,(await Dungeon(enter)).Result);
        Check.Equal((ushort)126,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.True(LocalItemRules.All(f.Assets).IsEmpty);
        var definition=f.Run.Definition!;
        Check.True(definition is {Rooms.Length:7,Difficulty:2,DisableExperience:true,DisableClearReward:false});
        Check.Equal(LocalDungeonStatus.Loaded,(await Dungeon(new LocalDungeonLoadedCommand())).Result);
        foreach(var room in definition.Rooms.OrderBy(r=>r.X))
        {
            if(room!=definition.Start)
            {
                Check.Equal(LocalDungeonStatus.RoomStarted,(await Dungeon(new LocalDungeonMoveCommand(room.X,room.Y))).Result);
                Check.Equal(LocalDungeonStatus.Loaded,(await Dungeon(new LocalDungeonLoadedCommand())).Result);
            }
            await RubyRoomKills(f);
        }
        Check.True(f.Run.DungeonCleared);
        var monsters=f.Run.Room!.Monsters;
        ushort boss=checked((ushort)(LocalDungeonNavigation.ActorBase(f.Run)+monsters.IndexOf(monsters.Single(m=>m.Type==3))));
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Confirmation(boss,actor.Id))).Result);
        await VerifyNormalFiendReward(f,new LocalDungeonDropCatalog(resources,items));
        Check.Equal((ushort)126,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,new LocalDungeonSettlementExitCommand(1,2,[1,2]))).Result);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);
    }
}
