using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    internal static async Task SirocoStages(LocalDungeonCatalog catalog,LocalTownRoutes towns)
    {
        var f=await StormFixture("siroco-nine");
        var actor=f.Account.Selected! with {Town=40,Area=8,X=78,Y=225,Revision=f.Account.Selected!.Revision+1};
        async Task Save(LocalCharacter character)
        {
            using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        using(var position=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=actor,Characters=[actor]},false,default))
        {
            position.Commit();f.Account=position.Proposed;f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        }
        f.Run=LocalDungeonState.Empty;
        var executor=new LocalDungeonExecutor(f.Store,towns,catalog,new FoundationExecutor(),f.Store,f.Quests,true);
        async Task<LocalDungeonOutcome> Dungeon(SessionCommand command)
            =>(LocalDungeonOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
        Check.Equal(194,towns.DungeonGate(40,8)!.Value);
        Check.True(catalog.AvailableForCharacter(194,actor with {Level=99}).IsEmpty);
        Check.Equal(LocalDungeonStatus.SelectorOpened,(await Dungeon(new LocalDungeonSelectCommand(0))).Result);
        Check.True(f.Run.Permissions.Order().SequenceEqual(LocalSirocoChallenge.Ids));
        var enter=new LocalDungeonEnterCommand(LocalSirocoChallenge.First,true,0){Difficulty=2};
        Check.Equal(LocalDungeonRejection.ChallengeFameUnavailable,(await Dungeon(enter)).Rejection);
        await Save(f.Account.Selected! with {Stats=new(actor.Stats.Values.SetItem("fame",13284))});
        Check.Equal(LocalDungeonStatus.Rejected,(await Dungeon(enter with {Dungeon=LocalSirocoChallenge.Last})).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await Dungeon(enter with {PartySize=2})).Result);
        Check.Equal(LocalDungeonStatus.Rejected,(await Dungeon(enter with {Difficulty=4})).Result);
        Check.Equal((ushort)156,f.Account.Selected!.Gameplay.Progression.Fatigue);
        int rooms=0;
        foreach(uint id in LocalSirocoChallenge.Ids)
        {
            var request=enter with {Dungeon=id};
            if(id!=LocalSirocoChallenge.First)
                Check.Equal(LocalDungeonStatus.SelectorAcknowledged,(await Dungeon(new LocalDungeonSelectCommand(id))).Result);
            var started=await Dungeon(request);
            Check.True(started.Result==LocalDungeonStatus.EntryStarted,started.Reason??"Siroco stage did not load");
            Check.Equal(LocalDungeonStatus.EntryReplay,(await Dungeon(request)).Result);
            Check.Equal((ushort)126,f.Account.Selected!.Gameplay.Progression.Fatigue);
            var definition=f.Run.Definition!;
            Check.True(definition is {Difficulty:2,MinimumLevel:100,PartyLimit:1,DisableClearReward:true,RoomFatigueCost:0});
            Check.Equal(LocalDungeonStatus.Loaded,(await Dungeon(new LocalDungeonLoadedCommand())).Result);
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Play())).Result);
            foreach(var room in definition.Rooms.OrderBy(r=>r.X))
            {
                if(room!=definition.Start)
                {
                    Check.Equal(LocalDungeonStatus.RoomStarted,(await Dungeon(new LocalDungeonMoveCommand(room.X,room.Y))).Result);
                    Check.Equal(LocalDungeonStatus.Loaded,(await Dungeon(new LocalDungeonLoadedCommand())).Result);
                }
                rooms++;
                if(id==LocalSirocoChallenge.First&&room.X==definition.BossX)
                {
                    var original=f.Run;
                    f.Run=original with {StartedAtTimestamp=System.Diagnostics.Stopwatch.GetTimestamp()-301*System.Diagnostics.Stopwatch.Frequency};
                    ushort key=LocalDungeonNavigation.ActorBase(f.Run);
                    Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(key,actor.Id))).Outcome!).Result);
                    f.Run=original;
                    Sql(f.Path,"CREATE TRIGGER abort_siroco_clear BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'siroco rollback'); END");
                    Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(key,actor.Id))).Outcome!).Result);
                    Check.True(!f.Assets.Receipts.ContainsKey(f.Run.SirocoAttempt!.ClearKey(id)));
                    Sql(f.Path,"DROP TRIGGER abort_siroco_clear");
                }
                await RubyRoomKills(f);
            }
            Check.True(f.Run.DungeonCleared);
            ushort boss=LocalSirocoChallenge.RequireClear(f.Account,f.Assets,f.Run);
            Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)f.Apply(await Combat(f,Death(boss,actor.Id))).Outcome!).Result);
            Check.Equal(LocalDungeonSettlementStatus.ObjectConfirmed,(await Execute(f,Confirmation(boss,actor.Id))).Result);
            Check.Equal(LocalDungeonSettlementStatus.NoResult,(await Execute(f,Play())).Result);
            Check.Equal(LocalDungeonStatus.Rejected,(await Dungeon(request)).Result);
        }
        Check.Equal(30,rooms);
        var cold=new SqliteStateStore(f.Path);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal(9,f.Assets.Receipts.Keys.Count(k=>k.StartsWith("siroco-clear:",StringComparison.Ordinal)));
        string keyFinal=f.Run.SirocoAttempt!.ClearKey(LocalSirocoChallenge.Last);
        var reward=f.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.DeliveryKey==keyFinal);
        Check.True(reward.Attachments.Length is 1 or 2&&reward.Attachments[0].Asset.Template.TemplateId==10319559
            &&reward.Attachments[0].Asset.Count is >=21 and <=30);
        var pool=f.Run.Definition!.SirocoRewards!;
        Check.Equal(5,pool.Boxes.Length);
        var clearedAt=new DateTimeOffset(2026,12,24,5,59,59,TimeSpan.FromHours(8));
        var beforeFinal=f.Assets with {Receipts=f.Assets.Receipts.Remove(keyFinal)};
        var noMail=actor with {Gameplay=actor.Gameplay with {Mailbox=LocalMailboxState.Empty}};
        foreach(var box in pool.Boxes)
        {
            var fixedPool=new LocalRaidRewards(pool.Dungeon,pool.ResourceHash,[box]);
            var final=f.Run with {Definition=f.Run.Definition with {SirocoRewards=fixedPool}};
            var delivered=LocalSirocoChallenge.Complete(noMail,beforeFinal,final,f.Assets.Receipts[keyFinal].Result,clearedAt);
            var mail=delivered.Character.Gameplay.Mailbox.Mails.Single();
            Check.Equal(box.Groups.Length,mail.Attachments.Length);
            var last=mail.Attachments[^1].Asset;
            if(box.Id is 10319569 or 10319570)
            {
                Check.True(last.Attributes.ExpiresAt==clearedAt.AddSeconds(1).ToUnixTimeSeconds());
                Check.True(fixedPool.Plan(f.Run.RunId,clearedAt.AddSeconds(1)).Attachments[^1].Attributes.ExpiresAt
                    ==clearedAt.AddDays(7).AddSeconds(1).ToUnixTimeSeconds());
            }
            if(box.Id==10319571)Check.True(last.Template.InitialSealed&&last.Attributes.Binding==1);
        }
        Check.Throws<InvalidDataException>(()=>LocalSirocoChallenge.Plan(f.Assets,[],enter.Dungeon,Guid.NewGuid(),DateTimeOffset.UtcNow));
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,new LocalDungeonSettlementExitCommand(1,3,[1,3,1]))).Result);
        Check.True(f.Run.Phase==LocalDungeonPhase.Idle&&f.Account.Selected is {Town:40,Area:3,X:925,Y:158});
        Check.True((await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected is {Town:40,Area:3,X:925,Y:158});
    }
}
