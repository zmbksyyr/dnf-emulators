using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    public static IEnumerable<(string Name,Func<Task> Run)> SirocoCases()
    {
        yield return("Revelation night CH72 TCP type74 admits town and keeps PVF gate qualifications",RevelationChannelTcp);
        yield return("Classic raid TCP CH45 normal walks from base to a moving enemy without a selector",()=>ClassicRaidTcp(45,false));
        foreach(byte channel in new byte[]{45,50})
            yield return($"Classic raid TCP CH{channel} creates, starts and loads the first guide dungeon",()=>ClassicRaidTcp(channel,true));
        foreach(byte channel in new byte[]{67,68})
            yield return($"Siroco CH{channel} TCP guide enters the real Gate of Destruction and returns after 20 seconds dead",()=>SirocoGuideTcp(channel));
    }

    private static async Task SirocoGuideTcp(byte channel)
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalDungeonCatalog(resources,itemTemplates:new LocalPvfItemTemplates(resources));
        const uint gate=100000387;
        Check.True(catalog.SirocoDungeon(gate) is {Difficulty:2,Start:{MapId:100001530,X:0,Y:1},EntryFatigueCost:0});
        long elapsed=0;
        await using var f=await Fixture.Create(raidChannels:true,guide:catalog,deathClock:()=>Interlocked.Read(ref elapsed));
        using(var seed=await Open(f))
        {
            await List(seed);
            await Create(seed,"SIROCO",2);
            await Send(seed,3,[1],3);
            await ReadExpected(seed,1,3,3);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        var profile=LocalTownResourceTests.ConnectionCharacter(100,[]).Gameplay with
            {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=80}};
        using(var db=Database(f.Database))
        using(var update=db.CreateCommand())
        {
            update.CommandText="UPDATE local_entry_characters SET level=100,gameplay_json=$profile WHERE name='SIROCO'";
            update.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(profile));
            Check.Equal(1,update.ExecuteNonQuery());
        }
        using var client=await Client(f.Server.GameChannelPort(channel));
        async Task Notices(ushort seq,params ushort[] ops)
        {
            foreach(ushort op in ops)await ReadExpected(client,0,op,seq);
        }
        await ReadExpected(client,1,1,0);
        await Send(client,4,[0,0],2);await ReadExpected(client,1,4,2);await Notices(2,1378);
        await Send(client,120,[],3);await ReadExpected(client,1,120,3);
        await Notices(3,376,2,2,124,9,120,22,23,53,24);
        await Send(client,120,[],4);await ReadConfirmation(client,4,equipmentSlotMask:19);
        var owner=f.GameSessions.Last();
        var original=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        byte[] target=BitConverter.GetBytes(gate);
        await Send(client,15,target,5);Check.Equal((byte)0,(await ReadExpected(client,1,15,5)).Body[0]);
        await Send(client,656,[6,5,0,0,0,.."SIR01"u8.ToArray(),1,0,0,7],6);
        await Notices(6,578);
        var created=(await ReadExpected(client,1,656,6)).Body;
        Check.Equal((byte)1,created[0]);
        Check.Equal(channel,created[3]);
        await Notices(6,23,24,1434);
        var raid=owner.Snapshot.Get<LocalRaidState>()!;
        Check.True(raid is {ValidSiroco:true,Siroco.Single:true,Timer:null});
        Check.True(owner.Snapshot.Get<LocalChannelState>() is {Position:{Town:83,Area:2}});
        await Send(client,1353,[1,..BitConverter.GetBytes(raid.Key)],7);
        Check.Equal((byte)1,(await ReadExpected(client,1,1353,7)).Body[0]);
        foreach(byte mode in new byte[]{0,1})
        {
            ushort seq=(ushort)(8+mode);
            await Send(client,650,[mode],seq);
            Check.Bytes([1,0,0,0,..BitConverter.GetBytes(original.Id),1,1,0],(await ReadExpected(client,0,585,seq)).Body);
            await Notices(seq,1434,1448,1449);
            Check.Bytes([0,0],(await ReadExpected(client,0,1615,seq)).Body);
            await ReadExpected(client,1,650,seq);
        }
        await Send(client,658,[],10);Check.Equal((byte)1,(await ReadExpected(client,1,658,10)).Body[0]);
        await Notices(10,581,574);
        await Send(client,658,[],11);Check.Bytes([0,2,0],(await ReadExpected(client,1,658,11)).Body);
        await Notices(0,23,24,2,578,570,572,584,574);
        byte[] bound=[1,0,6,0,0,0,1,0,6,0,0,0,.."SIROCO"u8.ToArray(),0,0,0,0];
        Check.Bytes(bound,(await ReadExpected(client,0,1615,0)).Body);
        await Notices(0,1330);
        Check.True(owner.Snapshot.Get<LocalRaidState>()!.Timer!.Running);
        await Send(client,650,[1],31);
        await Notices(31,585,1434,1448,1449);
        Check.Bytes(bound,(await ReadExpected(client,0,1615,31)).Body);
        await ReadExpected(client,1,650,31);

        // 引导首层只允许中央破坏之门，旁边三个已清标记不授予进入权限。
        await Send(client,15,BitConverter.GetBytes(gate+1),12);Check.Equal((byte)0,(await ReadExpected(client,1,15,12)).Body[0]);
        await Send(client,15,target,13);Check.Equal((byte)1,(await ReadExpected(client,1,15,13)).Body[0]);
        Check.Bytes(LocalDungeonPackets.Permissions([gate]),(await ReadExpected(client,0,5,13)).Body);
        await Notices(13,27);
        await Send(client,16,[..target,2,0,0,0,0,255,255,..new byte[10]],14);
        Check.Equal((byte)1,(await ReadExpected(client,1,16,14)).Body[0]);
        await Notices(14,5,2,2,28,29,120,571,572,584,1330);
        await Loaded(15,100001530);
        await Send(client,45,[1,1,..new byte[98]],16);Check.Equal((byte)1,(await ReadExpected(client,1,45,16)).Body[0]);
        await Notices(16,29,572,584);
        await Loaded(17,100001531);
        var current=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        Check.Equal(original.Gameplay.Progression.Fatigue,current.Gameplay.Progression.Fatigue);
        Check.True(!current.Gameplay.Quests.Cleared.ContainsKey(12312));

        await Send(client,40,new byte[6],18);await Notices(18,32);
        var dead=owner.Snapshot.Get<LocalDungeonState>()!;
        Check.True(dead.Death is not null);
        Check.True(!LocalRevivalRules.Due(dead,20*Stopwatch.Frequency-1,Stopwatch.Frequency));
        Interlocked.Exchange(ref elapsed,20*Stopwatch.Frequency);
        await Notices(0,23,24,32,33,572,584);
        Check.True(owner.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Idle,Death:null});
        Check.True(owner.Snapshot.Get<LocalChannelState>() is {Position:{Town:83,Area:2}});
        var returned=owner.Snapshot.Get<LocalRaidState>()!;
        Check.Equal(raid.Key,returned.Key);
        Check.True(returned.Siroco!.Cleared.IsEmpty);
        await Send(client,35,Position(560,243),19);await Notices(19,2,2);
        for(int count=0;;count++)
        {
            Check.True(count<100);
            if((await Read(client)).Opcode==120)break;
        }
        Check.Equal(original.Town,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Town);
        await Send(client,657,BitConverter.GetBytes(original.Id),20);
        Check.Bytes([1,0],(await ReadExpected(client,1,657,20)).Body);
        await Notices(20,578,574,23,24,1434);
        Check.True(owner.Snapshot.Get<LocalRaidState>() is {Key:0,Timer:null,Siroco:null});
        await Send(client,15,target,21);Check.Equal((byte)0,(await ReadExpected(client,1,15,21)).Body[0]);

        async Task Loaded(ushort sequence,uint map)
        {
            await Send(client,37,new byte[16],sequence);
            await ReadExpected(client,1,37,sequence);
            await Notices(sequence,37,30,120,3,1584,572,584,1330);
            var active=owner.Snapshot.Get<LocalDungeonState>()!;
            Check.True(active is {Gate:190,Phase:LocalDungeonPhase.Ready,Definition.Id:gate});
            Check.Equal(map,active.Room!.MapId);
        }
    }
}
