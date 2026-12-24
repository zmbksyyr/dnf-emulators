using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private sealed class GuideCatalog:ILocalDungeonCatalog
    {
        public LocalDungeonDefinition OzmaGuideEntrance {get;}
        public GuideCatalog()
        {
            var start=new LocalDungeonRoom(0,0,400004342,[]);
            var boss=new LocalDungeonRoom(1,0,400004343,[new(123,100,3)]);
            OzmaGuideEntrance=new(LocalOzmaGuide.Entrance,100,0,1,0,start)
            {
                Rooms=[start,boss],ResourceHash=new string('B',64),EntryFatigueCost=0,RoomFatigueCost=0,
                DisableDrops=true,DisableClearReward=true,DisableExperience=true,UsesOrdinaryRewards=false
            };
        }
        public ImmutableArray<uint> Available(int gate,byte level)=>[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>null;
    }
    private static Task OzmaGuideTcp()=>RunOzmaGuideTcp(new GuideCatalog(),false);

    internal static async Task RunOzmaGuideTcp(ILocalDungeonCatalog catalog,bool completed,bool finishGuide=false)
    {
        long elapsed=0;
        await using var f=await Fixture.Create(raidChannels:true,guide:catalog,guideCombat:finishGuide,
            deathClock:()=>Interlocked.Read(ref elapsed));
        using(var seed=await Open(f))
        {
            await List(seed);await Create(seed,"GUIDE",2);
            await Send(seed,3,[1],3);await ReadExpected(seed,1,3,3);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        var profile=LocalTownResourceTests.ConnectionCharacter(100,completed?[(ushort)12422]:[]).Gameplay with
        {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=80}};
        using(var db=Database(f.Database))
        using(var update=db.CreateCommand())
        {
            update.CommandText="UPDATE local_entry_characters SET level=100,gameplay_json=$profile WHERE name='GUIDE'";
            update.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(profile));Check.Equal(1,update.ExecuteNonQuery());
        }
        using var client=await Client(f.Server.GameChannelPort(78));
        async Task Notices(ushort seq,params ushort[] ops)
        {foreach(ushort op in ops)await ReadExpected(client,0,op,seq);}
        await ReadExpected(client,1,1,0);
        await Send(client,4,[0,0],2);await ReadExpected(client,1,4,2);await ReadExpected(client,0,1378,2);
        await Send(client,120,[],3);await ReadExpected(client,1,120,3);
        await Notices(3,376,2,2,124,9,120,22,23,53,24);
        await Send(client,120,[],4);await ReadConfirmation(client,4,equipmentSlotMask:19);
        var owner=f.GameSessions.Last();
        byte[] search=new byte[21];search[5]=5;search[8]=1;search[9]=7;
        await Send(client,825,search,25);Check.Bytes(new byte[12],(await ReadExpected(client,0,743,25)).Body);
        bool alternate=catalog.OzmaGuideDungeon(400001553)!=null;
        uint entrance=alternate?400001553u:400001551u;
        byte[] target=BitConverter.GetBytes(entrance);
        await Send(client,15,target,5);Check.Equal((byte)0,(await ReadExpected(client,1,15,5)).Body[0]);
        await Send(client,656,[7,7,0,0,0,.."GUIDE12"u8.ToArray(),1,0,0,7],6);
        var roster=(await ReadExpected(client,0,578,6)).Body;
        Check.Equal((byte)1,(await ReadExpected(client,1,656,6)).Body[0]);await Notices(6,23,24,1434);
        await Send(client,825,search,26);
        Check.Bytes([1,0,0,0,1,0,0,0,1,0,0,0,..roster[8..^76],1,0,0,0,0,0],(await ReadExpected(client,0,743,26)).Body);
        var snapshot=owner.Snapshot;
        var account=snapshot.Get<LocalAccountSnapshot>()!;
        var channel=snapshot.Get<LocalChannelState>()!;
        var raid=snapshot.Get<LocalRaidState>()!;
        Check.Equal(entrance,raid.Guide.Entrance);
        Check.True(raid.Guide.Available(0).SequenceEqual(new[]{entrance}));
        var allowed=new LocalOzmaGuide(catalog,new LocalGmPolicy(["local"]));
        Check.True(allowed.Ready(account,channel,raid));
        Check.True(!new LocalOzmaGuide(catalog,new LocalGmPolicy([])).Ready(account,channel,raid));
        Check.True(!allowed.Ready(account with {Account="other"},channel,raid));
        var pending=LocalQuestState.Empty with {Active=LocalQuestState.Empty.Active.Add(12422,new("active",[],ImmutableHashSet<string>.Empty))};
        Check.True(!allowed.Ready(account with {Selected=account.Selected! with {Gameplay=profile with {Quests=pending}}},channel,raid));
        Check.True(!allowed.Ready(account,channel,raid with {Options=raid.Options! with {Option2=3}}));
        Check.True(!allowed.Ready(account,channel,raid with {Key=76u<<16|1}));
        await Send(client,650,[0],7);
        Check.Bytes([1,0,0,0,..BitConverter.GetBytes(account.Selected!.Id),1,1,0],(await ReadExpected(client,0,585,7)).Body);
        await Notices(7,1434,1448,1449,1615);await ReadExpected(client,1,650,7);
        await Send(client,658,[],8);Check.Equal((byte)1,(await ReadExpected(client,1,658,8)).Body[0]);
        await Notices(8,581,574);
        var timer=owner.Snapshot.Get<LocalRaidState>()!.Timer!;
        await Send(client,12,[0,0,9,0,0,0,.."Party : 1"u8.ToArray(),4,255,255,255,255,5,0,0,0,0,0,0,7],9);
        await Send(client,658,[],10);Check.Bytes([0,2,0],(await ReadExpected(client,1,658,10)).Body);
        Check.Equal(timer,owner.Snapshot.Get<LocalRaidState>()!.Timer);
        await Send(client,15,target,11);Check.Equal((byte)0,(await ReadExpected(client,1,15,11)).Body[0]);
        await Notices(0,23,24,2,578,583,570,572,584,574,2066,1615,1330);
        Check.True(owner.Snapshot.Get<LocalRaidState>()!.Timer!.Running);
        await Send(client,825,search,27);
        var listing=(await ReadExpected(client,0,743,27)).Body;
        Check.Equal(1u,BitConverter.ToUInt32(listing,0));
        Check.Equal(raid.Key,BitConverter.ToUInt32(listing,12));
        Check.Bytes([7,2,0],listing[27..30]);
        await Send(client,15,BitConverter.GetBytes(400001554u),12);Check.Equal((byte)0,(await ReadExpected(client,1,15,12)).Body[0]);
        await Send(client,15,new byte[4],13);Check.Equal((byte)1,(await ReadExpected(client,1,15,13)).Body[0]);
        Check.Bytes(LocalDungeonPackets.Permissions([entrance]),(await ReadExpected(client,0,5,13)).Body);
        await Notices(13,27);
        await Send(client,15,target,13);Check.Equal((byte)1,(await ReadExpected(client,1,15,13)).Body[0]);
        byte[] enter=new byte[21];target.CopyTo(enter,0);enter[9]=enter[10]=255;
        // 0424：同图难度 2 被拒，不能消耗选择权，难度 0 随后成功。
        enter[4]=2;
        await Send(client,16,enter,41);Check.Bytes([0,4,0,0],(await ReadExpected(client,1,16,41)).Body);
        enter[4]=0;
        await Send(client,16,enter,14);Check.Equal((byte)1,(await ReadExpected(client,1,16,14)).Body[0]);
        await Notices(14,5,2,2,28,29,36,120,571,583,572,584,2066,1330);
        await Send(client,37,new byte[16],15);await ReadExpected(client,1,37,15);
        await Notices(15,37,30,120,36,3,1584,583,572,584,2066,1330);
        await Send(client,45,[1,..new byte[99]],16);Check.Equal((byte)1,(await ReadExpected(client,1,45,16)).Body[0]);
        await Notices(16,29,36,583,572,584,2066);
        var after=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        Check.Equal(alternate?400004356u:400004343u,owner.Snapshot.Get<LocalDungeonState>()!.Room!.MapId);
        Check.Equal(account.Selected.Gameplay.Progression.Fatigue,after.Gameplay.Progression.Fatigue);
        Check.Equal(account.Selected.Town,after.Town);

        Check.Equal(completed,after.Gameplay.Quests.Cleared.ContainsKey(12422));
        await Send(client,37,new byte[16],17);
        await Notices(17,37,30,120,36,3,583,572,584,2066,1330);
        ushort reportSequence=31;
        foreach(byte value in new byte[]{99,97,96})
        {
            await Send(client,1898,[value,..new byte[7]],reportSequence);
            Check.Bytes(LocalRaidPackets.GuideSanity(after.Id,value),(await ReadExpected(client,0,2066,reportSequence++)).Body);
            Check.Equal((uint)value,owner.Snapshot.Get<LocalRaidState>()!.Sanity);
        }
        foreach(byte value in new byte[]{96,99})
            Check.True((await owner.SubmitAsync(new LocalRaidCommand(LocalRaidAction.Sanity,0,78,value))).Outcome
                is LocalRaidOutcome {Status:"Rejected"});
        if(!finishGuide)
        {
            await Send(client,40,new byte[6],18);await Notices(18,32);
            var dead=owner.Snapshot.Get<LocalDungeonState>()!;
            Check.True(dead.Death is not null);
            Check.Equal(96u,owner.Snapshot.Get<LocalRaidState>()!.Sanity);
            Interlocked.Exchange(ref elapsed,48*System.Diagnostics.Stopwatch.Frequency);
            var expiry=await owner.SubmitAsync(new LocalDeathExpiryCommand(dead.RunId,dead.DeathCycle));
            Check.True(expiry.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Ignored});
            Check.True(owner.Snapshot.Get<LocalDungeonState>()!.Death is not null);
        }
        var retreatAt=DateTimeOffset.UtcNow;
        await Send(client,42,[],27);
        Check.Bytes([1,..new byte[15]],(await ReadExpected(client,1,42,27)).Body);
        await Notices(27,2,23,24,2,19,376,14,120,36);
        Check.Bytes([1,..target,0,1,..BitConverter.GetBytes(after.Id)],(await ReadExpected(client,0,571,27)).Body);
        var campRoster=(await ReadExpected(client,0,578,27)).Body;
        await Notices(27,583);
        var campBoard=(await ReadExpected(client,0,572,27)).Body;
        Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(campBoard.AsSpan(^4)));
        await Notices(27,584);
        Check.Bytes(LocalRaidPackets.GuideSanity(after.Id),(await ReadExpected(client,0,2066,27)).Body);
        await Notices(27,1330);
        Check.True(owner.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Idle,Death:null});
        Check.True(owner.Snapshot.Get<LocalChannelState>() is {Position:{Town:98,Area:2}});
        var returned=owner.Snapshot.Get<LocalRaidState>()!;
        Check.Equal(raid.Key,returned.Key);
        Check.Equal(100u,returned.Sanity);
        var retryAfter=returned.Guide.RetryAfter;
        // Both the leader and the sole roster row carry the same UTC retry deadline.
        const int memberSize=70+5; // GUIDE
        Check.Equal((uint)retryAfter.ToUnixTimeSeconds(),BinaryPrimitives.ReadUInt32LittleEndian(campRoster.AsSpan(^34)));
        Check.Equal((uint)retryAfter.ToUnixTimeSeconds(),BinaryPrimitives.ReadUInt32LittleEndian(campRoster.AsSpan(^(34+memberSize+1))));
        Check.True(retryAfter>=retreatAt.AddSeconds(20)&&retryAfter<=DateTimeOffset.UtcNow.AddSeconds(20));
        Check.True(returned.Guide.RetryPending(retryAfter.AddTicks(-1))&&!returned.Guide.RetryPending(retryAfter));
        Check.True(owner.Snapshot.Get<LocalTownRecovery>()?.Current(owner.Snapshot.Get<LocalAccountSnapshot>()!)==true);
        await Send(client,35,Position(557,376),19);
        // A response to C15 must be the next frame. C35 does not repeat the camp or inventory.
        await Send(client,15,new byte[4],28);Check.Equal((byte)0,(await ReadExpected(client,1,15,28)).Body[0]);
        Check.True(owner.Snapshot.Get<LocalTownRecovery>()?.Current(owner.Snapshot.Get<LocalAccountSnapshot>()!)!=true);
        Check.Equal(account.Selected.Town,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Town);
        await Send(client,15,target,29);Check.Equal((byte)0,(await ReadExpected(client,1,15,29)).Body[0]);
        await Send(client,16,enter,30);Check.Equal((byte)0,(await ReadExpected(client,1,16,30)).Body[0]);
        Check.True(owner.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Idle});
        Check.Equal(retryAfter,owner.Snapshot.Get<LocalRaidState>()!.Guide.RetryAfter);
        await Send(client,657,BitConverter.GetBytes((ushort)after.Id),20);
        Check.Bytes([1,0],(await ReadExpected(client,1,657,20)).Body);
        await Notices(20,578,574,23,24,1434);
        Check.True(owner.Snapshot.Get<LocalRaidState>()!.Timer is null);
        await Send(client,15,target,21);Check.Equal((byte)0,(await ReadExpected(client,1,15,21)).Body[0]);

        var log=NullLogger<LocalGmOperatorService>.Instance;
        using var gm=new LocalGmOperatorService(Program.Work,new(["local"]),log,route:f.Server.GameRoute);
        using var disabled=new LocalGmOperatorService(Program.Work,new([]),log,route:f.Server.GameRoute);
        using var wrongChannel=new LocalGmOperatorService(Program.Work,new(["local"]),log,route:s=>f.Server.GameRoute(s)! with {ChannelId=76});
        gm.Register(owner);disabled.Register(owner);wrongChannel.Register(owner);
        Check.Equal("Rejected",(await gm.CreateOzmaGuideAsync((ushort)(after.Id+1),default)).Status);
        Check.Equal("Rejected",(await disabled.CreateOzmaGuideAsync(after.Id,default)).Status);
        Check.Equal("Rejected",(await wrongChannel.CreateOzmaGuideAsync(after.Id,default)).Status);
        Check.Equal(0u,owner.Snapshot.Get<LocalRaidState>()!.Key);
        Check.Equal("Rejected",(await gm.StartOzmaGuideAsync(after.Id,default)).Status);
        foreach(var expected in new[]{"Created","Replayed"})
        {
            var reply=await gm.CreateOzmaGuideAsync(after.Id,default);
            Check.Equal(expected,reply.Status);
            await Notices(0,578);
            var key=owner.Snapshot.Get<LocalRaidState>()!.Key;
            Check.Bytes([1,..BitConverter.GetBytes(key)],(await ReadExpected(client,1,656,0)).Body);
            await Notices(0,23,24,1434);
            Check.True(owner.Snapshot.Get<LocalRaidState>() is {Key:>0,Timer:null,Options.Title:"Guide78"});
            Check.Equal(2,owner.Snapshot.Get<LocalChannelState>()!.Position!.Area);
        }
        Check.Equal("Rejected",(await disabled.StartOzmaGuideAsync(after.Id,default)).Status);
        Check.Equal("Rejected",(await wrongChannel.StartOzmaGuideAsync(after.Id,default)).Status);
        Check.Equal("Rejected",(await gm.StartOzmaGuideAsync((ushort)(after.Id+1),default)).Status);
        var before=owner.Snapshot;
        var targetRole=new LocalGmSelection(owner.Id,account.Account,after.Id,account.Epoch,before.Get<LocalChannelState>()?.SelectionGeneration);
        var stale=new LocalRaidCommand(LocalRaidAction.Start,0,78,before.Get<LocalRaidState>()!.Key+1,OperatorTarget:targetRole);
        Check.True((await owner.SubmitAsync(stale,default)).Outcome is LocalRaidOutcome {Status:"Rejected"});
        Check.True(owner.Snapshot.Get<LocalRaidState>()!.Timer is null);
        Check.Equal("Starting",(await gm.StartOzmaGuideAsync(after.Id,default)).Status);
        await Notices(0,581,574);
        Check.Equal("Rejected",(await gm.StartOzmaGuideAsync(after.Id,default)).Status);
        Check.Equal("Rejected",(await gm.CreateOzmaGuideAsync(after.Id,default)).Status);
        // Returning from the first run has populated the inventory snapshot.
        await Notices(0,23,24,2,13,578,583,570,572,584,574,2066,1615,1330);
        Check.True(owner.Snapshot.Get<LocalRaidState>()!.Timer!.Running);
        Check.True(!owner.Snapshot.Get<LocalRaidState>()!.Guide.RetryPending(DateTimeOffset.UtcNow));
        if(completed&&finishGuide)await OzmaGuideProgressTests.Finish(owner,client,f.Database);
    }
}
