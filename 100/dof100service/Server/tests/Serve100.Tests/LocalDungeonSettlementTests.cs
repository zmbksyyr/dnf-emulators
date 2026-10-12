using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalDungeonSettlementTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Dungeon settlement independent native39B/53B requests and full261B empty reward consumer",Wire);
        yield return("Dungeon EXP strict native table and inherited local level/type rounding without fallback",Experience);
        yield return("Dungeon settlement actual SQLite kill totals handshake exact duplicate and changed-body rejection",Storage);
        yield return("Dungeon settlement actual SQL rollback CAS unknown commit cold receipt and inactive-run refusal",Failures);
        yield return("Dungeon boss unowned cleanup permanent source zero rewards exact replay and settlement cold proof",BossCleanup);
        yield return("Dungeon boss unowned cleanup source gates and real SQL clear rollback",BossCleanupFailures);
        yield return("Dungeon boss cleanup real TCP settlement option confirmation town return and native35 recovery",BossCleanupTcp);
        yield return("Dungeon settlement72 read-only option confirmation prepared return rollback duplicate35 barrier and stale-run refusal",Exit);
    }
    private static Task Wire()
    {
        var confirmation=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),403);confirmation[38]=77;
        var boss=LocalDungeonSettlementPackets.ReadBossConfirmation(confirmation);Check.Equal((ushort)403,boss.Actor);Check.Bytes(confirmation,boss.CompleteBody.ToArray());
        foreach(int bad in new[]{0,38,40})Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadBossConfirmation(new byte[bad]));
        confirmation[4]=1;Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadBossConfirmation(confirmation));confirmation[4]=0;
        confirmation[12]=1;Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadBossConfirmation(confirmation));
        foreach(int size in new[]{42,46,49,53,60})
        {var body=new byte[size];body[10]=23;var play=LocalDungeonSettlementPackets.ReadPlayResult(body);Check.Equal((byte)23,play.RankPoint);Check.Bytes(body,play.CompleteBody.ToArray());}
        foreach(int size in new[]{0,41,43,44,45,47,48,46+7*256})Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadPlayResult(new byte[size]));
        Check.Bytes([1,1,147,1],LocalDungeonSettlementPackets.BossConfirmed(403));Check.Bytes([0],LocalDungeonSettlementPackets.Entry());
        Check.Bytes(Convert.FromHexString("00443322110017010134124433221100"),LocalDungeonSettlementPackets.PlayResult(0x1234,0x11223344,23));
        var expectedProfile=new byte[87];Convert.FromHexString("0264000000000000000700070003000300").CopyTo(expectedProfile,0);
        Check.Bytes(expectedProfile,LocalDungeonSettlementPackets.CharacterState(2,100,7,3));
        // Independent fixed offsets documented by the native consumer, not another builder.
        var expectedReward=new byte[261];expectedReward[4]=1;expectedReward[139]=1;expectedReward[195]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(expectedReward.AsSpan(143),20);
        BinaryPrimitives.WriteUInt32LittleEndian(expectedReward.AsSpan(147),30);
        BinaryPrimitives.WriteUInt32LittleEndian(expectedReward.AsSpan(151),40);
        BinaryPrimitives.WriteUInt32LittleEndian(expectedReward.AsSpan(197),100);
        var reward=LocalDungeonSettlementPackets.ClearReward(10,20,30,40);Check.Bytes(expectedReward,reward);
        Check.Throws<OverflowException>(()=>LocalDungeonSettlementPackets.ClearReward(uint.MaxValue,1,0,0));
        Check.Bytes(Convert.FromHexString("019000FFFFFFFFFFFFFFFFFFFFFFFFFFFF"),LocalDungeonSettlementPackets.CardLayout(144));
        var card=new byte[33];card[0]=1;for(int i=0;i<8;i++){card[1+i*4]=(byte)(i==0?0:255);card[2+i*4]=255;}
        Check.Bytes(card,LocalDungeonSettlementPackets.EmptyFreeCard());
        LocalDungeonSettlementPackets.ReadEmptyFreeCard([0]);LocalDungeonSettlementPackets.ReadEmptyFreeCard([0,0]);
        foreach(byte[] invalid in new byte[][]{[],[1],[0,1],[1,0],[0,0,0]})Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadEmptyFreeCard(invalid));
        foreach(byte option in new byte[]{0,1,2,3}){var exit=LocalDungeonSettlementPackets.ReadExit([1,option,99]);Check.Equal(option,exit.Option);Check.Bytes([1,1,option],LocalDungeonSettlementPackets.Exit(1,option));}
        // Native menu-option synchronization writes action2, option, fixed01.
        // The independent020201 vector caused the observed post-clear refusal.
        foreach(byte option in new byte[]{0,1,2,3})
        {
            byte[] body=[2,option,1];var confirmed=LocalDungeonSettlementPackets.ReadExit(body);
            Check.Equal((byte)2,confirmed.Action);Check.Equal(option,confirmed.Option);Check.Bytes(body,confirmed.CompleteBody.ToArray());
            Check.Bytes([1,2,option],LocalDungeonSettlementPackets.Exit(2,option));
        }
        foreach(byte[] invalid in new byte[][]{[],[1],[0,0],[1,4],[1,0,0,0],[2],[2,0],[2,0,0],[2,0,2],[2,4,1],[2,0,1,0],[3,2,1]})
            Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadExit(invalid));
        Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadEmpty([0]));return Task.CompletedTask;
    }
    private static Task Experience()
    {
        var levels=LocalDungeonExperienceCatalog.Parse("#PVF_File\n1 229\n2 200\n3 300\n10 1000\n");
        Check.Equal(229U,LocalDungeonExperienceCatalog.Reward(levels,1,1,0,1));
        Check.Equal(458U,LocalDungeonExperienceCatalog.Reward(levels,1,1,1,1));
        Check.Equal(687U,LocalDungeonExperienceCatalog.Reward(levels,1,1,2,1));
        Check.Equal(916U,LocalDungeonExperienceCatalog.Reward(levels,1,1,3,1));
        Check.Equal(336U,LocalDungeonExperienceCatalog.Reward(levels,3,1,0,1));
        Check.Equal(114U,LocalDungeonExperienceCatalog.Reward(levels,1,6,0,1));
        Check.Equal(11U,LocalDungeonExperienceCatalog.Reward(levels,1,8,0,1));
        Check.Equal(50U,LocalDungeonExperienceCatalog.Reward(levels,10,1,0,0.1m));
        Check.Equal(1U,LocalDungeonExperienceCatalog.Reward(levels,1,1,0,0.001m));
        Check.Equal(457U,LocalDungeonExperienceCatalog.Reward(levels,1,1,0,1.999m));
        Check.Equal(64906U,LocalDungeonExperienceCatalog.Parse("255 48846 256 49182 300 64906")[300]);
        foreach(string malformed in new[]{"","1","1 0","1 229 1 230","65536 2","1 -2","1 2.5","[unexpected]\n1 2","0 0"})
            Check.Throws<InvalidDataException>(()=>LocalDungeonExperienceCatalog.Parse(malformed));
        foreach(var input in new (uint Monster,uint Player,uint Type,decimal Rate)[]{(4,1,0,1),(0,1,0,1),(1,0,0,1),(1,1,4,1),(1,1,0,0),(1,1,0,-1)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonExperienceCatalog.Reward(levels,input.Monster,input.Player,input.Type,input.Rate));
        return Task.CompletedTask;
    }
    private sealed class Exp : ILocalDungeonExperienceCatalog
    {public string Hash=>new('B',64);public uint Reward(uint monster,uint player,uint type,decimal multiplier)=>20*(type+1);}
    private sealed class Fixture
    {
        public required string Path;
        public required SqliteStateStore Store;
        public required LocalAccountSnapshot Account;
        public required LocalAssetsSnapshot Assets;
        public required LocalDungeonState Run;
        public ILocalQuestCatalog Quests=new LocalGameplayRulesTests.QuestCatalog();
        public LocalDungeonSettlementState? Settlement;
        public LocalTownRecovery? Recovery;
        public CommandContext Context=>new(Account.OwnerGuid,new(true,0,null,
            ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),Account).Add(typeof(LocalAssetsSnapshot),Assets)
                .Add(typeof(LocalDungeonState),Run).SetItem(typeof(LocalDungeonSettlementState),Settlement??LocalDungeonSettlementState.Empty)
                .SetItem(typeof(LocalTownRecovery),Recovery??LocalTownRecovery.Empty)));
        public CommandEffect Apply(CommandEffect effect)
        {
            using var prepared=effect.Prepared;
            var actual=prepared is null?effect:prepared.Commit()??prepared.Success;
            foreach(var state in actual.Outcome!.StateChanges)
                switch(state){case LocalAccountSnapshot a:Account=a;break;case LocalAssetsSnapshot a:Assets=a;break;case LocalDungeonState r:Run=r;break;case LocalDungeonSettlementState s:Settlement=s;break;case LocalTownRecovery r:Recovery=r;break;}
            return actual;
        }
    }
    private static async Task<Fixture> Seed(string name,LocalDungeonRoom? room=null,uint initialExperience=0,
        ILocalQuestCatalog? quests=null,Guid? owner=null,CancellationToken token=default)
    {
        string path=System.IO.Path.Combine(Program.Work,"settlement-"+name+"-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(token);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(owner??Guid.NewGuid(),token)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,token)){write.Commit();account=write.Proposed;}
        quests??=new LocalGameplayRulesTests.QuestCatalog();
        var template=new CommerceIntegrationTests.Characters().Get(0)! with {Gameplay=LocalGameplayProfile.Empty with
            {Initialized=true,Progression=new(initialExperience,7,3,0,144,156,20261011,100,80),
                Quests=LocalQuestState.Empty with {Active=quests.All.ToImmutableDictionary(q=>q.Id,
                    q=>new LocalActiveQuest(q.Hash,[1],ImmutableHashSet<string>.Empty))}}};
        using(var write=await store.PrepareCreateAsync(account,"结算夹具",template,1,token)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,token)){write.Commit();account=write.Proposed;}
        room??=new LocalDungeonRoom(0,0,901,[new(11,1,0),new(12,1,3)]);
        var definition=new LocalDungeonDefinition(3,1,0,0,0,room){ResourceHash=new('A',64),ExperienceMultiplier=1};
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,2,[3],definition,123)
            {RunId=Guid.NewGuid(),Room=room,RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),Visited=ImmutableHashSet.Create(((byte)0,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        return new(){Path=path,Store=store,Account=account,Assets=await store.ReadAssetsAsync(account,token),Run=run,Quests=quests};
    }
    private static LocalDungeonDeathCommand Death(uint actor,ushort owner,byte opaque=0,byte rows=0)
    {
        var body=new byte[74+14*rows];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);body[30]=rows;body[^1]=opaque;
        return new(actor,owner,body.ToImmutableArray());
    }
    private static ValueTask<CommandEffect> Combat(Fixture f,LocalDungeonDeathCommand command,bool enabled=true,ILocalDungeonDropCatalog? drops=null)
        =>new LocalDungeonCombatExecutor(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
            new FoundationExecutor(),enabled,drops).ExecuteAsync(command,f.Context,default);
    private static async Task Kill(Fixture f,ushort actor)
    {
        var effect=await Combat(f,Death(actor,f.Account.Selected!.Id));
        Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"Expected combat preparation");f.Apply(effect);
    }
    private static LocalDungeonBossConfirmationCommand Boss(byte opaque=0)
    {var body=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),403);body[38]=opaque;return new(403,body.ToImmutableArray());}
    private static LocalDungeonPlayResultCommand Play(byte opaque=0)
    {var body=new byte[53];body[10]=23;body[^1]=opaque;return new(23,body.ToImmutableArray());}
    private static async Task<LocalDungeonSettlementOutcome> Execute(Fixture f,SessionCommand command,ILocalAssetsStore? store=null)
    {
        var executor=new LocalDungeonSettlementExecutor(f.Store,store??f.Store,new LocalRevivalExecutor(f.Store,new FoundationExecutor()));
        var effect=await executor.ExecuteAsync(command,f.Context,default);
        return (LocalDungeonSettlementOutcome)f.Apply(effect).Outcome!;
    }
    private static async Task Storage()
    {
        var f=await Seed("exact");
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Play())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        await Kill(f,403);Check.True(!f.Run.DungeonCleared);Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        await Kill(f,402);Check.True(f.Run.DungeonCleared);Check.Equal(100U,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss())).Result);
        long enteredRevision=f.Account.Selected!.Revision;
        Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,Boss())).Result);Check.Equal(enteredRevision,f.Account.Selected.Revision);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss(1))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        long completedRevision=f.Account.Selected.Revision;
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play())).Result);Check.Equal(completedRevision,f.Account.Selected.Revision);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Play(1))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Scroll,(await Execute(f,new LocalDungeonCardScrollCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,new LocalDungeonEmptyFreeCardCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Layout,(await Execute(f,new LocalDungeonCardLayoutCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.EmptyCard,(await Execute(f,new LocalDungeonEmptyFreeCardCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.EmptyCard,(await Execute(f,new LocalDungeonEmptyFreeCardCommand())).Result);
        Check.Equal(completedRevision,f.Account.Selected.Revision);Check.Equal(100U,f.Account.Selected.Gameplay.Progression.Experience);Check.Equal((byte)2,f.Account.Selected.Level);
        Check.Equal(0L,f.Assets.Gold);Check.Equal(0,LocalItemRules.All(f.Assets).Length);
        var durable=await new SqliteStateStore(f.Path).ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await new SqliteStateStore(f.Path).ReadAssetsAsync(durable,default);
        Check.Equal(4,assets.Receipts.Count);Check.Equal(completedRevision,durable.Selected!.Revision);Check.Equal(100U,durable.Selected.Gameplay.Progression.Experience);
        var entry=assets.Receipts[LocalDungeonSettlementRules.EntryKey(f.Run)];var result=assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)];
        Check.True(entry.Revision>0 && result.Revision>entry.Revision);Check.True(entry.Grants.IsEmpty && result.Grants.IsEmpty);
        Check.Equal(0U,JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(result.Result)!.ClearExperienceAward);
        var original=f.Run;f.Run=f.Run with {Phase=LocalDungeonPhase.Loading};Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        f.Run=original with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty};Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        f.Run=original with {RunId=Guid.NewGuid()};Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        f.Run=original with {MonsterExperienceTotals=[0,0,0,80]};Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
    }
    private static LocalDungeonRoom CleanupRoom()=>new(0,0,901,[new(11,1,0),new(12,1,3),new(13,1,0),new(14,1,0)]);
    private static ILocalQuestCatalog CleanupQuests()
    {
        string text=LocalGameplayRulesTests.MeetNpc;
        return new LocalGameplayRulesTests.QuestCatalog(
            LocalQuestCatalog.Parse(100,text.Replace("meet npc","hunt monster",StringComparison.Ordinal).Replace("100\n[/int data]","3 -1 11 1\n[/int data]",StringComparison.Ordinal)),
            LocalQuestCatalog.Parse(101,text.Replace("meet npc","clear map",StringComparison.Ordinal).Replace("100\n[/int data]","901\n[/int data]",StringComparison.Ordinal)),
            LocalQuestCatalog.Parse(102,text.Replace("meet npc","condition under clear",StringComparison.Ordinal).Replace("[sub type]\n-1","[sub type]\n6",StringComparison.Ordinal)
                .Replace("100\n[/int data]","3 -1\n[/int data]",StringComparison.Ordinal)));
    }
    private sealed class NoCleanupDrops : ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
            =>throw new InvalidDataException("Unowned boss cleanup must not roll any ground reward");
    }
    private static async Task Cleanup(Fixture f,ushort actor)
    {
        var effect=await Combat(f,Death(actor,ushort.MaxValue),drops:new NoCleanupDrops());
        Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"Expected cleanup preparation");
        var outcome=(LocalDungeonCombatOutcome)f.Apply(effect).Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Accepted,outcome.Result);Check.Equal(0U,outcome.ExperienceAward);
        Check.True(outcome.Drops.IsEmpty);Check.True(!outcome.LeveledUp);
    }
    private static void CombatRejected(CommandEffect effect,string boundary)
    {
        using var prepared=effect.Prepared;Check.True(prepared is null,boundary+" unexpectedly prepared a write");
        var outcome=(LocalDungeonCombatOutcome)effect.Outcome!;
        Check.Equal(LocalDungeonCombatStatus.Rejected,outcome.Result);Check.True(outcome.StateChanges.IsEmpty);
    }
    private static void SaveReceipts(Fixture f,ImmutableDictionary<string,LocalRewardReceipt> receipts)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.Path,Pooling=false}.ToString());db.Open();
        using var command=db.CreateCommand();command.CommandText="UPDATE local_entry_characters SET receipts_json=$receipts WHERE id=$id";
        command.Parameters.AddWithValue("$receipts",JsonSerializer.Serialize(receipts));command.Parameters.AddWithValue("$id",f.Account.Selected!.Id);
        Check.Equal(1,command.ExecuteNonQuery());
    }
    private static async Task BossCleanup()
    {
        var f=await Seed("boss-cleanup",CleanupRoom(),20,CleanupQuests());await Kill(f,403);
        var character=f.Account.Selected!;long bossRevision=character.Revision;
        Check.Equal(100U,character.Gameplay.Progression.Experience);Check.Equal((byte)2,character.Level);
        Check.Equal((ushort)11,character.Gameplay.Progression.Sp);
        var bossReceipt=f.Assets.Receipts[LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,403)];
        using(var input=JsonDocument.Parse(bossReceipt.Input))
        {Check.Equal("TrustedLocalClientCombat/v1",input.RootElement.GetProperty("Version").GetString()!);Check.True(!input.RootElement.TryGetProperty("CleanupBossActor",out _));}
        await Cleanup(f,402);await Cleanup(f,404);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Play())).Result);
        Check.True(!f.Run.DungeonCleared);Check.True(!f.Run.ClearedRooms.Contains(((byte)0,(byte)0)));
        Check.True(!f.Run.DeadActors.Contains(405));Check.Equal(1U,f.Account.Selected!.Gameplay.Quests.Active[101].Remaining.Single());
        await Cleanup(f,405);Check.True(f.Run.DungeonCleared);Check.Equal(4,f.Run.DeadActors.Count);
        Check.Equal(bossRevision+3,f.Account.Selected!.Revision);
        Check.Equal(character.Gameplay.Progression,f.Account.Selected.Gameplay.Progression);Check.Equal(character.Stats,f.Account.Selected.Stats);
        Check.Equal(1U,f.Account.Selected.Gameplay.Quests.Active[100].Remaining.Single());
        Check.True(f.Account.Selected.Gameplay.Quests.Active[100].Receipts.IsEmpty);
        Check.Equal(0U,f.Account.Selected.Gameplay.Quests.Active[101].Remaining.Single());
        Check.Equal(0U,f.Account.Selected.Gameplay.Quests.Active[102].Remaining.Single());
        Check.True(f.Run.MonsterExperienceTotals.SequenceEqual(new uint[]{0,0,0,80}));
        Check.True(f.Run.GroundDrops.IsEmpty);Check.Equal(1,f.Run.NextGroundSlot);Check.Equal(0L,f.Assets.Gold);Check.True(LocalItemRules.All(f.Assets).IsEmpty);
        foreach(ushort actor in new ushort[]{402,404,405})
        {
            var receipt=f.Assets.Receipts[LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,actor)];
            using var input=JsonDocument.Parse(receipt.Input);
            Check.Equal("TrustedLocalClientBossCleanup/v1",input.RootElement.GetProperty("Version").GetString()!);
            Check.Equal((ushort)403,input.RootElement.GetProperty("CleanupBossActor").GetUInt16());
            Check.Bytes(Death(actor,ushort.MaxValue).CompleteBody.ToArray(),Convert.FromBase64String(input.RootElement.GetProperty("Body").GetString()!));
            var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)!;
            Check.Equal(0U,result.ExperienceAward);Check.True(result.Drops.IsEmpty);Check.True(receipt.Grants.IsEmpty);
        }
        long clearRevision=f.Account.Selected.Revision;var cleared=f.Run;
        var replay=await Combat(f,Death(405,ushort.MaxValue));Check.True(replay.Prepared is null);
        var replayOutcome=(LocalDungeonCombatOutcome)f.Apply(replay).Outcome!;Check.Equal(LocalDungeonCombatStatus.Replay,replayOutcome.Result);
        Check.Equal(clearRevision,f.Account.Selected.Revision);Check.True(ReferenceEquals(cleared,f.Run));
        CombatRejected(await Combat(f,Death(405,ushort.MaxValue,1)),"Changed complete cleanup tail");
        // A new repository reads actual committed facts. The live run is retained
        // only to verify settlement proof; reconnect itself does not restore it.
        var cold=new SqliteStateStore(f.Path);f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);Check.Equal(4,f.Assets.Receipts.Count);
        var all=f.Assets.Receipts;string finalKey=LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,405);
        SaveReceipts(f,all.Remove(finalKey));Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        Check.Equal(clearRevision,f.Account.Selected!.Revision);Check.True(f.Settlement is null);
        SaveReceipts(f,all);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        long settledRevision=f.Account.Selected.Revision;
        f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        Check.Equal(6,f.Assets.Receipts.Count);Check.Equal(100U,f.Account.Selected!.Gameplay.Progression.Experience);
        var settled=JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(f.Assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)].Result)!;
        Check.True(settled.MonsterExperienceTotals.SequenceEqual(new uint[]{0,0,0,80}));Check.Equal(0U,settled.ClearExperienceAward);
        Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,Boss())).Result);
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play())).Result);Check.Equal(settledRevision,f.Account.Selected.Revision);
        await cold.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        Check.Equal(100U,f.Account.Characters.Single().Gameplay.Progression.Experience);f.Run=LocalDungeonState.Empty;
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,(await Execute(f,Boss())).Result);
    }
    private static async Task BossCleanupFailures()
    {
        var f=await Seed("boss-cleanup-fail",CleanupRoom(),quests:CleanupQuests());var original=f.Run;
        CombatRejected(await Combat(f,Death(402,ushort.MaxValue)),"Boss has not died");
        f.Run=original with {DeadActors=ImmutableHashSet.Create((ushort)403)};
        CombatRejected(await Combat(f,Death(402,ushort.MaxValue)),"Memory boss marker without a permanent receipt");f.Run=original;
        await Kill(f,403);var run=f.Run;var account=f.Account;var selected=account.Selected!;long revision=selected.Revision;
        var dead=selected with {Gameplay=selected.Gameplay with {Progression=selected.Gameplay.Progression with {Hp=0}}};
        foreach(var boundary in new (string Name,LocalDungeonState Run,LocalAccountSnapshot Account,LocalDungeonDeathCommand Report,bool Enabled)[]{
            ("Delegation disabled",run,account,Death(402,ushort.MaxValue),false),
            ("Ordinary room",run with {Definition=run.Definition! with {BossX=1}},account,Death(402,ushort.MaxValue),true),
            ("Loading",run with {Phase=LocalDungeonPhase.Loading},account,Death(402,ushort.MaxValue),true),
            ("Unloaded",run with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},account,Death(402,ushort.MaxValue),true),
            ("Dead player",run,account with {Selected=dead,Characters=[dead]},Death(402,ushort.MaxValue),true),
            ("Wrong owner run",run with {Owner=Guid.NewGuid()},account,Death(402,ushort.MaxValue),true),
            ("Old epoch",run with {Epoch=run.Epoch+1},account,Death(402,ushort.MaxValue),true),
            ("Wrong run",run with {RunId=Guid.NewGuid()},account,Death(402,ushort.MaxValue),true),
            ("Unknown actor",run,account,Death(999,ushort.MaxValue),true),
            ("Wrong owner",run,account,Death(402,checked((ushort)(selected.Id+1))),true),
            ("Absent owner zero",run,account,Death(402,0),true),
            ("Unowned rows",run,account,Death(402,ushort.MaxValue,rows:1),true),
            ("Unowned boss",run,account,Death(403,ushort.MaxValue),true)})
        {
            f.Run=boundary.Run;f.Account=boundary.Account;
            CombatRejected(await Combat(f,boundary.Report,boundary.Enabled),boundary.Name);
            Check.Equal(revision,f.Account.Selected!.Revision);
        }
        f.Run=run;f.Account=account;string bossKey=LocalDungeonCombatRules.DeathKey(run,run.Room!,403);var receipts=f.Assets.Receipts;
        SaveReceipts(f,receipts.Remove(bossKey));CombatRejected(await Combat(f,Death(402,ushort.MaxValue)),"Missing durable boss receipt");
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipts[bossKey].Input)!;
        SaveReceipts(f,receipts.SetItem(bossKey,receipts[bossKey] with {Input=JsonSerializer.Serialize(input with {Version="SyntheticForgedBoss"})}));
        CombatRejected(await Combat(f,Death(402,ushort.MaxValue)),"Forged durable boss source");SaveReceipts(f,receipts);
        await Cleanup(f,402);await Cleanup(f,404);var before=f.Run;var beforeCharacter=f.Account.Selected!;
        Sql(f.Path,"CREATE TRIGGER boss_cleanup_fail BEFORE UPDATE ON local_entry_characters WHEN NEW.receipts_json LIKE '%TrustedLocalClientBossCleanup/v1%' BEGIN SELECT RAISE(ABORT,'synthetic cleanup rollback'); END");
        CombatRejected(await Combat(f,Death(405,ushort.MaxValue)),"Actual SQL clear rollback");
        Check.True(ReferenceEquals(before,f.Run));Check.True(!f.Run.DeadActors.Contains(405));Check.True(!f.Run.DungeonCleared);
        var cold=new SqliteStateStore(f.Path);var saved=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await cold.ReadAssetsAsync(saved,default);Check.Equal(beforeCharacter.Revision,saved.Selected!.Revision);
        Check.True(LocalItemRules.SameProfile(beforeCharacter.Gameplay,saved.Selected.Gameplay));Check.Equal(3,assets.Receipts.Count);
        Check.True(!assets.Receipts.ContainsKey(LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,405)));
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        Sql(f.Path,"DROP TRIGGER boss_cleanup_fail");await Cleanup(f,405);
        // Settlement validates the final cleanup and its boss dependency from
        // the database even when the owner's in-memory clear flag is already set.
        receipts=f.Assets.Receipts;SaveReceipts(f,receipts.Remove(bossKey));
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);Check.True(f.Settlement is null);
        SaveReceipts(f,receipts);Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss())).Result);
        var multiple=await Seed("boss-cleanup-multiple",CleanupRoom() with
            {Monsters=[new(11,1,0),new(12,1,3),new(13,1,0),new(14,1,3)]});
        await Kill(multiple,403);
        CombatRejected(await Combat(multiple,Death(402,ushort.MaxValue)),"Another generated boss is still alive");
        await Kill(multiple,405);multiple.Run=multiple.Run with {NextGroundSlot=ushort.MaxValue+1};
        await Cleanup(multiple,402);await Cleanup(multiple,404);Check.True(multiple.Run.DungeonCleared);
        Check.Equal(ushort.MaxValue+1,multiple.Run.NextGroundSlot);Check.True(multiple.Run.GroundDrops.IsEmpty);
        var unknown=await Seed("boss-cleanup-unknown",CleanupRoom());await Kill(unknown,403);
        await Cleanup(unknown,402);await Cleanup(unknown,404);var uninstalled=unknown.Run;
        var cause=new IOException("Synthetic cleanup post-COMMIT result lost");
        var executor=new LocalDungeonCombatExecutor(new UnknownStore(unknown.Store,cause),unknown.Quests,
            new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),new FoundationExecutor(),true);
        var pending=await executor.ExecuteAsync(Death(405,ushort.MaxValue),unknown.Context,default);Check.True(pending.Prepared is not null);
        using(var prepared=pending.Prepared!)
        {try{prepared.Commit();throw new InvalidDataException("Unknown cleanup COMMIT was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
        Check.True(ReferenceEquals(uninstalled,unknown.Run));Check.True(!unknown.Run.DungeonCleared);
        cold=new SqliteStateStore(unknown.Path);saved=await cold.ReadLocalEntryAsync(unknown.Account.OwnerGuid,unknown.Account.Epoch,default);
        assets=await cold.ReadAssetsAsync(saved,default);Check.Equal(unknown.Account.Selected!.Revision+1,saved.Selected!.Revision);
        Check.Equal(80U,saved.Selected.Gameplay.Progression.Experience);Check.Equal(4,assets.Receipts.Count);
        Check.True(JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(assets.Receipts[LocalDungeonCombatRules.DeathKey(unknown.Run,unknown.Run.Room!,405)].Result)!.DungeonCleared);
        unknown.Account=saved;unknown.Assets=assets;unknown.Run=LocalDungeonState.Empty;
        CombatRejected(await Combat(unknown,Death(405,ushort.MaxValue)),"Committed cleanup cannot restore an inactive run");
    }
    private sealed record SyntheticBootstrapCommand : SessionCommand;
    private sealed record SyntheticBootstrapOutcome(Fixture Fixture) : IModuleOutcome
    {public string Status=>"SyntheticOnly";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,Fixture.Run];}
    private sealed class SyntheticBootstrapExecutor : ICommandExecutor
    {
        public Fixture Fixture=null!;
        public ICommandExecutor Inner=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is SyntheticBootstrapCommand
                ?ValueTask.FromResult(new CommandEffect("SyntheticBossCleanupBootstrap",new SyntheticBootstrapOutcome(Fixture)))
                :Inner.ExecuteAsync(command,context,token);
    }
    private static async Task BossCleanupTcp()
    {
        // Only the loaded-room setup is synthetic. C39/C117/C46/C72/C35 use the real
        // Host routes, owner queue and SQLite writes over a dynamic loopback port.
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var sink=new MemorySink();var bootstrap=new SyntheticBootstrapExecutor();
        await using var owner=new GameSession(8,bootstrap);
        var f=await Seed("boss-cleanup-tcp",CleanupRoom(),20,owner:owner.Id,token:deadline.Token);
        var quests=new LocalGameplayRulesTests.QuestCatalog();
        TcpServer? server=null;
        using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),quests)),quests);
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;
        bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),true)));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var registration=deadline.Token.Register(client.Dispose);
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            await LocalEntryTests.Send(client,39,Death(403,f.Account.Selected!.Id).CompleteBody.ToArray(),1);
            Check.Bytes([147,1,0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,1)).Body);
            var expectedExperience=new byte[87];expectedExperience[0]=2;
            BinaryPrimitives.WriteUInt32LittleEndian(expectedExperience.AsSpan(1),100);
            foreach(int offset in new[]{9,11})BinaryPrimitives.WriteUInt16LittleEndian(expectedExperience.AsSpan(offset),11);
            foreach(int offset in new[]{13,15})BinaryPrimitives.WriteUInt16LittleEndian(expectedExperience.AsSpan(offset),3);
            Check.Bytes(expectedExperience,(await LocalEntryTests.ReadExpected(client,0,37,1)).Body);
            ushort sequence=2;
            foreach(ushort actor in new ushort[]{402,404,405})
            {
                await LocalEntryTests.Send(client,39,Death(actor,ushort.MaxValue).CompleteBody.ToArray(),sequence);
                Check.Bytes([(byte)actor,(byte)(actor>>8),0,0,0,0,255,0],(await LocalEntryTests.ReadExpected(client,0,38,sequence)).Body);
                sequence++;
            }
            // The next expected reply is a positive barrier after every cleanup;
            // any extra NOTI37 would break this sequence without a quiet timeout.
            await LocalEntryTests.Send(client,117,Boss().CompleteBody.ToArray(),sequence);
            Check.Bytes([1,1,147,1],(await LocalEntryTests.ReadExpected(client,0,115,sequence)).Body);
            Check.Bytes([0],(await LocalEntryTests.ReadExpected(client,0,31,sequence)).Body);sequence++;
            await LocalEntryTests.Send(client,46,Play().CompleteBody.ToArray(),sequence);
            var expectedResult=new byte[16];expectedResult[6]=23;expectedResult[7]=1;expectedResult[8]=1;
            uint elapsed=owner.Snapshot.Get<LocalDungeonState>()!.ClearElapsedMilliseconds;
            BinaryPrimitives.WriteUInt32LittleEndian(expectedResult.AsSpan(1),elapsed);
            BinaryPrimitives.WriteUInt16LittleEndian(expectedResult.AsSpan(9),f.Account.Selected!.Id);
            BinaryPrimitives.WriteUInt32LittleEndian(expectedResult.AsSpan(11),elapsed);
            Check.Bytes(expectedResult,(await LocalEntryTests.ReadExpected(client,0,34,sequence)).Body);
            Check.Bytes(expectedExperience,(await LocalEntryTests.ReadExpected(client,0,37,sequence)).Body);
            var expectedReward=new byte[261];expectedReward[4]=1;expectedReward[139]=1;expectedReward[195]=1;
            BinaryPrimitives.WriteUInt32LittleEndian(expectedReward.AsSpan(151),80);
            BinaryPrimitives.WriteUInt32LittleEndian(expectedReward.AsSpan(197),80);
            Check.Bytes(expectedReward,(await LocalEntryTests.ReadExpected(client,0,35,sequence)).Body);
            await LocalEntryTests.ReadExpected(client,0,36,sequence);sequence++;
            await LocalEntryTests.Send(client,69,[],sequence);
            Check.Bytes([1],(await LocalEntryTests.ReadExpected(client,1,69,sequence)).Body);sequence++;
            await LocalEntryTests.Send(client,70,[],sequence);
            Check.Bytes(Convert.FromHexString("019000FFFFFFFFFFFFFFFFFFFFFFFFFFFF"),(await LocalEntryTests.ReadExpected(client,1,70,sequence)).Body);sequence++;
            var beforeOption=owner.Snapshot;var beforeAccount=beforeOption.Get<LocalAccountSnapshot>()!;
            var beforeAssets=beforeOption.Get<LocalAssetsSnapshot>()!;var beforeSettlement=beforeOption.Get<LocalDungeonSettlementState>()!;
            Check.True(beforeSettlement.LayoutSent);Check.True(!beforeSettlement.EmptyCardRevealed);
            Sql(f.Path,"CREATE TRIGGER tcp_option_must_not_save BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'native option confirmation must be read-only'); END");
            // Independent native menu synchronization vector: this does not exit
            // or emit scene teardown, and the observed path has no C71 request.
            await LocalEntryTests.Send(client,72,[2,2,1],sequence);
            Check.Bytes([1,2,2],(await LocalEntryTests.ReadExpected(client,1,72,sequence)).Body);sequence++;
            await LocalEntryTests.Send(client,120,[],sequence);
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence)).Body);sequence++;
            Check.True(ReferenceEquals(beforeAccount,owner.Snapshot.Get<LocalAccountSnapshot>()));
            Check.True(ReferenceEquals(beforeAssets,owner.Snapshot.Get<LocalAssetsSnapshot>()));
            Check.True(ReferenceEquals(beforeOption.Get<LocalDungeonState>(),owner.Snapshot.Get<LocalDungeonState>()));
            Check.True(ReferenceEquals(beforeSettlement,owner.Snapshot.Get<LocalDungeonSettlementState>()));
            Check.True(ReferenceEquals(beforeOption.Get<LocalTownRecovery>(),owner.Snapshot.Get<LocalTownRecovery>()));
            Sql(f.Path,"DROP TRIGGER tcp_option_must_not_save");
            await LocalEntryTests.Send(client,72,[1,2,1],sequence);
            Check.Bytes([1,1,2],(await LocalEntryTests.ReadExpected(client,1,72,sequence)).Body);
            var area=new byte[13];BinaryPrimitives.WriteUInt16LittleEndian(area,beforeAccount.Selected!.Id);
            BinaryPrimitives.WriteUInt32LittleEndian(area.AsSpan(2),38);area[6]=1;
            BinaryPrimitives.WriteUInt16LittleEndian(area.AsSpan(7),450);BinaryPrimitives.WriteUInt16LittleEndian(area.AsSpan(9),234);area[11]=5;
            Check.Bytes(area,(await LocalEntryTests.ReadExpected(client,0,23,sequence)).Body);
            var town=Convert.FromHexString("260101000000C201EA000500");
            BinaryPrimitives.WriteUInt16LittleEndian(town.AsSpan(4),beforeAccount.Selected.Id);
            Check.Bytes(town,(await LocalEntryTests.ReadExpected(client,0,24,sequence)).Body);sequence++;
            var returnedAccount=owner.Snapshot.Get<LocalAccountSnapshot>()!;var returnedAssets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(LocalDungeonPhase.Idle,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.True(owner.Snapshot.Get<LocalTownRecovery>()!.Current(returnedAccount));
            Check.Equal(beforeAccount.Selected.Revision+1,returnedAccount.Selected!.Revision);
            Check.Equal(beforeAccount.Selected.Gameplay.Progression.Experience,returnedAccount.Selected.Gameplay.Progression.Experience);
            Check.Equal(beforeAccount.Selected.Gameplay.Progression.Sp,returnedAccount.Selected.Gameplay.Progression.Sp);
            Check.Equal(beforeAccount.Selected.Gameplay.Progression.Tp,returnedAccount.Selected.Gameplay.Progression.Tp);
            Check.Equal(beforeAccount.Selected.Gameplay.Progression.Fatigue,returnedAccount.Selected.Gameplay.Progression.Fatigue);
            Check.Equal(beforeAssets.Gold,returnedAssets.Gold);Check.Equal(beforeAssets.Coin,returnedAssets.Coin);Check.Equal(beforeAssets.Cera,returnedAssets.Cera);
            // A real C35 is the only restoration barrier. Verify the complete
            // expected packet order, then use C120 to prove recovery is drained.
            await LocalEntryTests.Send(client,35,LocalEntryTests.Position(699,284),sequence);
            var restoredActor=LocalEntryTests.WalkActor((await LocalEntryTests.ReadExpected(client,0,2,sequence)).Body,0);
            Check.Equal((byte)2,restoredActor.Level);Check.Equal(beforeAccount.Selected.Id,restoredActor.Id);
            await LocalEntryTests.ReadExpected(client,0,2,sequence);
            var bag=(await LocalEntryTests.ReadExpected(client,0,13,sequence)).Body;
            Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(11)));Check.Equal(0U,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(130)));
            foreach(ushort opcode in new ushort[]{14,53,13})await LocalEntryTests.ReadExpected(client,0,opcode,sequence);
            var restoredPlayer=LocalEntryTests.WalkActor((await LocalEntryTests.ReadExpected(client,0,2,sequence)).Body,1);
            Check.Equal(beforeAccount.Selected.Id,restoredPlayer.Id);Check.Equal(100U,restoredPlayer.Experience);
            foreach(ushort opcode in new ushort[]{13,13,105,14,14,97,99})await LocalEntryTests.ReadExpected(client,0,opcode,sequence);
            Check.Bytes(Convert.FromHexString("0E00000008131204080B10031204080B1003"),(await LocalEntryTests.ReadExpected(client,0,19,sequence)).Body);
            Check.Bytes([0,0,0,0],(await LocalEntryTests.ReadExpected(client,0,561,sequence)).Body);
            Check.Bytes(Convert.FromHexString("0400000008151002"),(await LocalEntryTests.ReadExpected(client,0,21,sequence)).Body);
            var cleared=await LocalEntryTests.ReadExpected(client,0,356,0);Check.True(cleared.Compressed);
            var expectedFlags=new byte[30004];BinaryPrimitives.WriteUInt32LittleEndian(expectedFlags,30000);
            Check.Bytes(expectedFlags,Compression.Expand(cleared.Body));
            Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,0,120,sequence)).Body);sequence++;
            Check.True(!owner.Snapshot.Get<LocalTownRecovery>()!.Current(owner.Snapshot.Get<LocalAccountSnapshot>()!));
            await LocalEntryTests.Send(client,120,[],sequence);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,120,sequence)).Body);
            Check.True(owner.Snapshot.Active);Check.Equal(1,server.ActiveConnections);
            var cold=new SqliteStateStore(f.Path);var durable=await cold.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,deadline.Token);
            var assets=await cold.ReadAssetsAsync(durable,deadline.Token);
            Check.Equal(100U,durable.Selected!.Gameplay.Progression.Experience);Check.Equal((byte)2,durable.Selected.Level);
            Check.Equal(6,assets.Receipts.Count);Check.Equal(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision,durable.Selected.Revision);
        }
        finally
        {
            int channel=server.ChannelPort,game=server.GamePort;client.Dispose();await server.DisposeAsync();
            await owner.DisposeAsync();Check.Equal(0,server.ActiveConnections);Check.True(owner.Completion.IsCompleted);
            foreach(int port in new[]{channel,game}.Where(port=>port>0))
            {using var released=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);released.Bind(new IPEndPoint(IPAddress.Loopback,port));}
            using var file=new FileStream(f.Path,FileMode.Open,FileAccess.Read,FileShare.None);Check.True(file.Length>0);
        }
    }
    private static void Sql(string path,string sql)
    {using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());db.Open();using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();}
    private sealed class UnknownStore(ILocalAssetsStore inner,IOException cause) : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>inner.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
            =>new UnknownWrite(await inner.PrepareGameplayChangeAsync(expected,before,nextCharacter,next,token),cause);
        private sealed class UnknownWrite(IPreparedLocalAssetsWrite inner,IOException cause) : IPreparedLocalAssetsWrite
        {public LocalAccountSnapshot ProposedAccount=>inner.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>inner.ProposedAssets;public void Commit(){inner.Commit();throw cause;}public void Dispose()=>inner.Dispose();}
    }
    private static async Task Failures()
    {
        var f=await Seed("failure");await Kill(f,402);await Kill(f,403);long revision=f.Account.Selected!.Revision;
        Sql(f.Path,"CREATE TRIGGER settlement_fail BEFORE UPDATE ON local_entry_characters WHEN NEW.receipts_json LIKE '%dungeon-settlement%' BEGIN SELECT RAISE(ABORT,'settlement rollback'); END");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Boss())).Result);Check.Equal(revision,f.Account.Selected.Revision);
        var failed=await f.Store.ReadAssetsAsync(f.Account,default);Check.True(!failed.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(f.Run)));Check.True(!failed.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(f.Run)));
        Sql(f.Path,"DROP TRIGGER settlement_fail");Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss())).Result);
        var stale=f.Context;var account=f.Account;
        var changed=account.Selected! with {X=123,Revision=account.Selected!.Revision+1};
        using(var writer=await f.Store.PrepareSaveAsync(account,account with {Selected=changed,Characters=[changed]},false,default)){writer.Commit();f.Account=writer.Proposed;f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);}
        var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor());
        var conflict=await executor.ExecuteAsync(Play(),stale,default);Check.True(conflict.Prepared is null);Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)conflict.Outcome!).Result);
        var exception=new IOException("Synthetic post-COMMIT result lost");
        executor=new(f.Store,new UnknownStore(f.Store,exception),new FoundationExecutor());
        var effect=await executor.ExecuteAsync(Play(),f.Context,default);Check.True(effect.Prepared is not null);
        using(var prepared=effect.Prepared!)
        {try{prepared.Commit();throw new InvalidDataException("Unknown commit was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(exception,actual));}}
        // A new store has no online state. It reads the actual receipt after unknown COMMIT.
        var coldStore=new SqliteStateStore(f.Path);var recovered=await coldStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var coldAssets=await coldStore.ReadAssetsAsync(recovered,default);Check.True(coldAssets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(f.Run)));
        Check.Equal(100U,recovered.Selected!.Gameplay.Progression.Experience);Check.Equal(f.Account.Selected!.Revision+1,recovered.Selected.Revision);
        f.Account=recovered;f.Assets=coldAssets;f.Run=LocalDungeonState.Empty;
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,(await Execute(f,Play())).Result);
        await coldStore.ReleaseOwnerAsync(recovered.OwnerGuid,default);
        using(var login=await coldStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        Check.Equal(100U,f.Account.Characters[0].Gameplay.Progression.Experience);
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,(await Execute(f,Boss())).Result);
    }
    private static LocalDungeonSettlementExitCommand ExitCommand(byte option,byte trailer=0,byte action=1)=>new(action,option,ImmutableArray.Create(action,option,trailer));
    private static async Task Exit()
    {
        var f=await Seed("exit");
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(2,1,2))).Result);
        await Kill(f,402);await Kill(f,403);await Execute(f,Boss());
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(2,1,2))).Result);await Execute(f,Play());
        var run=f.Run;var account=f.Account;var assets=f.Assets;var settlement=f.Settlement;
        var optionExecutor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,new FoundationExecutor()));
        Sql(f.Path,"CREATE TRIGGER settlement_option_must_not_save BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'option confirmation must be read-only'); END");
        foreach(byte option in new byte[]{2,2,0,1,3})
        {
            var effect=await optionExecutor.ExecuteAsync(ExitCommand(option,1,2),f.Context,default);Check.True(effect.Prepared is null);
            var confirmation=(LocalDungeonSettlementOutcome)f.Apply(effect).Outcome!;
            Check.Equal(LocalDungeonSettlementStatus.ExitOptionConfirmed,confirmation.Result);Check.True(confirmation.StateChanges.IsEmpty);
            Check.True(ReferenceEquals(run,f.Run));Check.True(ReferenceEquals(account,f.Account));Check.True(ReferenceEquals(assets,f.Assets));
            Check.True(ReferenceEquals(settlement,f.Settlement));Check.True(f.Recovery is null);
        }
        Sql(f.Path,"DROP TRIGGER settlement_option_must_not_save");
        SaveReceipts(f,assets.Receipts.Remove(LocalDungeonSettlementRules.ResultKey(run)));
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(2,1,2))).Result);SaveReceipts(f,assets.Receipts);
        var foreignOwner=await optionExecutor.ExecuteAsync(ExitCommand(2,1,2),f.Context with {SessionId=Guid.NewGuid()},default);
        Check.True(foreignOwner.Prepared is null);Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)foreignOwner.Outcome!).Result);
        foreach(var changed in new[]{ExitCommand(2,1,2) with {Action=1},ExitCommand(2,1,2) with {Option=1},ExitCommand(2,0,2)})
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,changed)).Result);
        var stale=f.Context;var moved=f.Account.Selected! with {X=123,Revision=f.Account.Selected!.Revision+1};
        using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=moved,Characters=[moved]},false,default))
        {write.Commit();f.Account=write.Proposed;f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);}
        var conflict=await optionExecutor.ExecuteAsync(ExitCommand(2,1,2),stale,default);
        Check.True(conflict.Prepared is null);Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)conflict.Outcome!).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(1))).Result);
        await Execute(f,new LocalDungeonCardLayoutCommand());await Execute(f,new LocalDungeonEmptyFreeCardCommand());
        long revision=f.Account.Selected!.Revision;
        Sql(f.Path,"CREATE TRIGGER settlement_return_fail BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'settlement return rollback'); END");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,ExitCommand(2))).Result);
        Check.Equal(revision,f.Account.Selected.Revision);Check.True(f.Settlement!.Current(f.Account,f.Run));Check.True(f.Recovery is null);
        Sql(f.Path,"DROP TRIGGER settlement_return_fail");
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(2))).Result);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);Check.True(f.Recovery!.Current(f.Account));Check.Equal((byte?)2,f.Settlement!.ExitOption);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(2,1,2))).Result);
        Check.Equal(account.Selected!.Gameplay.Progression.Experience,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(account.Selected.Gameplay.Progression.Sp,f.Account.Selected.Gameplay.Progression.Sp);
        Check.Equal(account.Selected.Gameplay.Progression.Tp,f.Account.Selected.Gameplay.Progression.Tp);
        Check.Equal(account.Selected.Gameplay.Progression.Fatigue,f.Account.Selected.Gameplay.Progression.Fatigue);
        Check.Equal(account.Selected.Gameplay.Progression.FatigueDay,f.Account.Selected.Gameplay.Progression.FatigueDay);
        Check.Equal(assets.Gold,f.Assets.Gold);Check.Equal(assets.Coin,f.Assets.Coin);Check.Equal(assets.Cera,f.Assets.Cera);
        long returnedRevision=f.Account.Selected.Revision;uint experience=f.Account.Selected.Gameplay.Progression.Experience;
        Check.Equal(LocalDungeonSettlementStatus.ExitReplay,(await Execute(f,ExitCommand(2))).Result);
        Check.Equal(LocalDungeonSettlementStatus.ExitReplay,(await Execute(f,ExitCommand(3))).Result);
        Check.Equal(returnedRevision,f.Account.Selected.Revision);Check.Equal(experience,f.Account.Selected.Gameplay.Progression.Experience);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(0))).Result);
        // Real35's confirmation command is the only recovery release. No72 synthesizes it.
        var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,new FoundationExecutor()));
        var confirmed=f.Apply(await executor.ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),f.Context,default));
        Check.True(confirmed.Outcome is LocalTownRecoveryOutcome {Restored:true});Check.True(!f.Recovery!.Current(f.Account));
        Check.Equal(returnedRevision,f.Account.Selected.Revision);
        var later=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected.Id,LocalDungeonPhase.Loading,2,[3],f.Run.Definition)
            {RunId=Guid.NewGuid()};f.Run=later;
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(3))).Result);
        Check.Equal(later.RunId,f.Run.RunId);Check.Equal(returnedRevision,f.Account.Selected.Revision);
        // Native0/1 issue real15/16 immediately; no town35 precedes selection.
        foreach(byte option in new byte[]{0,1})
        {
            var other=await Seed("exit-option"+option);await Kill(other,402);await Kill(other,403);await Execute(other,Boss());await Execute(other,Play());
            var definition=other.Run.Definition!;var completedRun=other.Run.RunId;
            await Execute(other,new LocalDungeonCardLayoutCommand());
            var exit=await Execute(other,ExitCommand(option));
            Check.Equal(LocalDungeonSettlementStatus.Exited,exit.Result);
            Check.True(exit.Return!.Recovery is null);Check.Equal(LocalTownRecovery.Empty,other.Recovery!);
            Check.True(!other.Recovery!.Current(other.Account));Check.Equal(LocalDungeonPhase.Idle,other.Run.Phase);
            Check.Equal((byte?)option,other.Settlement!.ExitOption);Check.Equal(3U,other.Settlement.ExitDungeon);
            long exitRevision=other.Account.Selected!.Revision;
            Check.Equal(LocalDungeonSettlementStatus.ExitReplay,(await Execute(other,ExitCommand(option))).Result);
            Check.Equal(exitRevision,other.Account.Selected.Revision);Check.Equal(LocalTownRecovery.Empty,other.Recovery!);
            var quests=new LocalGameplayRulesTests.QuestCatalog();
            var next=new LocalDungeonSettlementExecutor(other.Store,other.Store,new LocalRevivalExecutor(other.Store,
                new LocalDungeonExecutor(other.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),other.Store,quests,true)));
            if(option==0)
            {
                var refused=await next.ExecuteAsync(new LocalDungeonEnterCommand(99,true,0),other.Context,default);
                Check.True(refused.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected});
            }
            var selector=other.Apply(await next.ExecuteAsync(new LocalDungeonSelectCommand(0),other.Context,default));
            Check.True(selector.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.SelectorOpened});
            var previousSettlement=other.Settlement;long beforeEntryRevision=other.Account.Selected.Revision;
            var rollbackNext=new LocalDungeonSettlementExecutor(other.Store,other.Store,new LocalRevivalExecutor(other.Store,
                new LocalDungeonExecutor(other.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),new RollbackStore(other.Store),quests,true)));
            var rollbackEntry=await rollbackNext.ExecuteAsync(new LocalDungeonEnterCommand(3,true,0),other.Context,default);
            Check.True(rollbackEntry.Prepared is not null);Check.Equal(previousSettlement!,other.Settlement!);
            var rolledBack=other.Apply(rollbackEntry);
            Check.True(rolledBack.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected});
            Check.Equal(previousSettlement!,other.Settlement!);Check.Equal(LocalDungeonPhase.Selecting,other.Run.Phase);
            Check.Equal(beforeEntryRevision,other.Account.Selected.Revision);
            Check.Equal(beforeEntryRevision,(await other.Store.ReadLocalEntryAsync(other.Account.OwnerGuid,other.Account.Epoch,default)).Selected!.Revision);
            var entering=await next.ExecuteAsync(new LocalDungeonEnterCommand(3,true,0),other.Context,default);
            Check.True(entering.Prepared is not null);Check.Equal(previousSettlement!,other.Settlement!);
            var entered=other.Apply(entering);
            Check.True(entered.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted});
            Check.True(other.Run.RunId!=completedRun);Check.Equal(LocalDungeonSettlementState.Empty,other.Settlement!);
            var replay=other.Apply(await next.ExecuteAsync(new LocalDungeonEnterCommand(3,true,0),other.Context,default));
            Check.True(replay.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryReplay});
            Check.True(replay.Outcome!.StateChanges.IsEmpty);Check.Equal(LocalDungeonSettlementState.Empty,other.Settlement!);
            other.Apply(await next.ExecuteAsync(new LocalDungeonLoadedCommand(),other.Context,default));
            other.Apply(await next.ExecuteAsync(new LocalDungeonReturnCommand(),other.Context,default));
            Check.True(other.Recovery!.Current(other.Account));
            other.Apply(await next.ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),other.Context,default));
            other.Apply(await next.ExecuteAsync(new LocalDungeonSelectCommand(0),other.Context,default));
            var different=other.Apply(await next.ExecuteAsync(new LocalDungeonEnterCommand(99,true,0),other.Context,default));
            Check.True(different.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted});
            Check.Equal(99U,other.Run.Definition!.Id);

            // The same native branch must preserve an unknown return COMMIT:
            // no callback publishes the transient exit or revives the old run.
            var unknown=await Seed("exit-unknown"+option);await Kill(unknown,402);await Kill(unknown,403);await Execute(unknown,Boss());await Execute(unknown,Play());
            await Execute(unknown,new LocalDungeonCardLayoutCommand());
            var cause=new IOException("Synthetic native option return COMMIT result lost");
            var store=new UnknownStore(unknown.Store,cause);
            var faulting=new LocalDungeonSettlementExecutor(unknown.Store,unknown.Store,new LocalRevivalExecutor(store,new FoundationExecutor()));
            var pending=await faulting.ExecuteAsync(ExitCommand(option),unknown.Context,default);
            Check.True(pending.Prepared is not null);Check.True(unknown.Settlement!.ExitOption is null);
            using(var prepared=pending.Prepared!)
            {try{prepared.Commit();throw new InvalidDataException("Unknown exit COMMIT was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
            Check.True(unknown.Settlement!.ExitOption is null);Check.True(unknown.Recovery is null);
            var cold=new SqliteStateStore(unknown.Path);var saved=await cold.ReadLocalEntryAsync(unknown.Account.OwnerGuid,unknown.Account.Epoch,default);
            var savedAssets=await cold.ReadAssetsAsync(saved,default);
            Check.Equal(100U,saved.Selected!.Gameplay.Progression.Experience);Check.Equal(unknown.Account.Selected!.Revision+1,saved.Selected.Revision);
            Check.Equal(unknown.Assets.Receipts.Count,savedAssets.Receipts.Count);
            unknown.Account=saved;unknown.Assets=savedAssets;unknown.Run=LocalDungeonState.Empty;unknown.Settlement=null;
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(unknown,ExitCommand(option))).Result);
            Check.Equal(100U,unknown.Account.Selected.Gameplay.Progression.Experience);
        }
    }
    private sealed class ExitCatalog(LocalDungeonDefinition definition) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==2?[3,99]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==2&&id is 3 or 99?definition with {Id=id}:null;
    }
    private sealed class ExitTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>2;
    }
    private sealed class RollbackStore(ILocalAssetsStore inner) : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>inner.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
            =>new RollbackWrite(await inner.PrepareGameplayChangeAsync(expected,before,nextCharacter,next,token));
        private sealed class RollbackWrite(IPreparedLocalAssetsWrite inner) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>inner.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>inner.ProposedAssets;
            public void Commit(){inner.Dispose();throw new LocalEntryPersistenceException("SyntheticEntryCommitRolledBack",new IOException("The actual SQLite entry transaction was disposed before commit"));}
            public void Dispose()=>inner.Dispose();
        }
    }
}
