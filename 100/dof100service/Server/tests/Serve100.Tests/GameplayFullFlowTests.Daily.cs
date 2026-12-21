using System.Net.Sockets;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    private sealed class DailyLimit:ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit=>6;
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
            LocalDungeonState run,DateTimeOffset now)=>throw new InvalidOperationException("Reset must not plan a reward");
    }

    private static async Task DailyResetTcp()
    {
        var before=new DateTimeOffset(2026,12,17,21,59,59,TimeSpan.Zero);
        long time=before.ToUnixTimeSeconds();
        DateTimeOffset Now()=>DateTimeOffset.FromUnixTimeSeconds(Interlocked.Read(ref time));
        var daily=LocalQuestCatalog.Parse(2683,LocalGameplayRulesTests.MeetNpc
            .Replace("normal","daily mission",StringComparison.Ordinal).Replace("meet npc","seeking",StringComparison.Ordinal)
            .Replace("100\n[/int data]","123 2\n[/int data]",StringComparison.Ordinal)
            +"[reward type]\n`[item]`\n[reward int data]\n10165055 1\n[/reward int data]\n");
        Check.True(LocalDailyQuestRules.Supported(daily));
        var catalog=new LocalGameplayRulesTests.QuestCatalog(daily,LocalQuestCatalog.Parse(123,LocalGameplayRulesTests.MeetNpc));
        await using var f=await Fixture.Create(questCatalog:catalog,dayClock:Now);
        using var created=await f.Open();await LocalEntryTests.List(created);
        ushort id=await LocalEntryTests.Create(created,"DAYRESET",2);
        await SelectTown(f,created,id,3);
        created.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        await SeedDay(20261217);
        using var socket=await f.Open();await LocalEntryTests.List(socket);
        await SelectTown(f,socket,id,6,new Dictionary<ushort,byte>{{123,1},{2683,1}});
        long revision=f.Character.Revision;
        await Ping(socket,9);await Barrier(socket,10);
        Check.Equal(revision,f.Character.Revision);Check.Equal((ushort)0,f.Character.Gameplay.Progression.Fatigue);
        Interlocked.Increment(ref time);
        var stale=await f.Owner.SubmitAsync(new LocalGameplayDayCommand(f.Account.Epoch,id,-1));
        Check.True(stale.Outcome is LocalGameplayOutcome {Result:LocalGameplayStatus.Rejected});
        Check.Equal(revision,f.Character.Revision);
        await Ping(socket,11);
        Check.Bytes([0,0,156,0,0,0,0,0,0,0],(await LocalEntryTests.ReadExpected(socket,0,36,11)).Body);
        await LocalEntryTests.ReadExpected(socket,0,561,11);
        Check.Bytes(LocalQuestsPackets.Available(1,[2683]),(await LocalEntryTests.ReadExpected(socket,0,21,11)).Body);
        AssertCleared(await LocalEntryTests.ReadExpected(socket,0,356,0),false,new Dictionary<ushort,byte>{{123,1}});
        Check.Bytes(LocalDungeonSpecialRewardPackets.GhentRemaining(6),(await LocalEntryTests.ReadExpected(socket,0,1734,11)).Body);
        Expect(20261218);Check.Equal(revision+1,f.Character.Revision);
        await Ping(socket,12);await Barrier(socket,13);
        Interlocked.Decrement(ref time);await Ping(socket,14);await Barrier(socket,15);
        Expect(20261218);Check.Equal(revision+1,f.Character.Revision);
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        await SeedDay(20261218);
        Interlocked.Add(ref time,86401);
        using var login=await f.Open();await LocalEntryTests.List(login);
        await SelectTown(f,login,id,16,new Dictionary<ushort,byte>{{123,1}});
        Expect(20261219);
        var durable=await f.Store.ReadLocalEntryAsync(f.Owner.Id,f.Account.Epoch,default);
        Check.Equal(20261219L,durable.Selected!.Gameplay.Quests.DailyDay);
        Check.Equal((ushort)156,durable.Selected.Gameplay.Progression.Fatigue);

        void Expect(long day)
        {
            var profile=f.Character.Gameplay;
            Check.Equal(day,profile.Progression.FatigueDay);Check.Equal((ushort)156,profile.Progression.Fatigue);
            Check.Equal(day,profile.Quests.DailyDay);Check.True(!profile.Quests.Cleared.ContainsKey(2683));
            Check.Equal((byte)1,profile.Quests.Cleared[123]);
        }
        static async Task Ping(Socket client,ushort sequence)
        {
            await LocalEntryTests.Send(client,1715,new byte[17],sequence);
            await LocalEntryTests.ReadExpected(client,1,1715,sequence);
        }
        async Task SeedDay(long day)
        {
            LocalAccountSnapshot account;
            using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
            using(var select=await f.Store.PrepareSaveAsync(account,account with
                {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
            {select.Commit();account=select.Proposed;}
            var assets=await f.Store.ReadAssetsAsync(account,default);
            var actor=account.Selected!;var profile=actor.Gameplay;
            var changed=actor with {Gameplay=profile with
            {
                Progression=profile.Progression with {FatigueDay=day,Fatigue=0},
                Quests=profile.Quests with {DailyDay=day,Cleared=profile.Quests.Cleared.SetItem(123,1).SetItem(2683,1)}
            }};
            using(var write=await f.Store.PrepareGameplayChangeAsync(account,assets,changed,assets,default))write.Commit();
            await f.Store.ReleaseOwnerAsync(account.OwnerGuid,default);
        }
    }
}
