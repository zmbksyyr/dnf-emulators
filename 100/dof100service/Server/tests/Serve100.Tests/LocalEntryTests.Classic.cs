using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static async Task ClassicGuideTcp(byte channel)
    {
        bool prey=channel==50;
        var mode=new LocalClassicRaidRun(prey,true);
        uint dungeon=prey?291100391u:5350u;
        uint firstMap=prey?292106325u:292105625u;
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalDungeonCatalog(resources,itemTemplates:new LocalPvfItemTemplates(resources));
        var maze=catalog.ClassicRaidDungeon(dungeon)!;
        Check.Equal(firstMap,maze.Start.MapId);
        string path=resources.ReadCommerceIndex("stackable").Entries[mode.Ticket];
        var ticket=LocalPvfGiftItemTemplates.Parse(mode.Ticket,false,resources.ReadText(path,1048576),resources.Probe(path).Sha256);
        await using var f=await Fixture.Create(classicChannels:true,guide:catalog);
        // 与 RaidDirectoryTests 一样先在独立租约内创建角色、写入门票。测试连接只走实际团本频道。
        LocalAccountSnapshot account;
        using(var w=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){w.Commit();account=w.Proposed;}
        using(var w=await f.Store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default))
        {w.Commit();account=w.Proposed;}
        var profile=LocalTownResourceTests.ConnectionCharacter(100,[]).Gameplay with
            {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=80}};
        var quests=profile.Quests;
        profile=profile with {Quests=quests with {Cleared=quests.Cleared.SetItem(prey?(ushort)8935:(ushort)8672,1)}};
        var source=new SyntheticTemplates().Get(0)!;
        var template=source with {Stats=new(source.Stats.Values.SetItem("inventory_limit",100000)),Gameplay=profile};
        using(var w=await f.Store.PrepareCreateAsync(account,"CLASSIC",template,1,default)){w.Commit();account=w.Proposed;}
        using(var w=await f.Store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default))
        {w.Commit();account=w.Proposed;}
        var assets=await f.Store.ReadAssetsAsync(account,default);
        var grant=LocalAssetsRules.PlanGrant(account,assets,LocalGiftBoxRules.Grant(ticket,2,DateTimeOffset.UtcNow));
        using(var w=await f.Store.PrepareGameplayChangeAsync(account,assets,account.Selected! with {Level=100},grant,default))w.Commit();
        await f.Store.ReleaseOwnerAsync(account.OwnerGuid,default);
        using var client=await Client(f.Server.GameChannelPort(channel));
        async Task<byte[]> Until(byte cls,ushort op,ushort seq)
        {
            for(int i=0;i<48;i++)
            {
                var packet=await Read(client);
                if(packet.Class==cls&&packet.Opcode==op&&packet.Sequence==seq)return packet.Body;
                Check.True(packet.Class==0,$"CH{channel} expected {cls}/{op}/{seq}, received {packet.Class}/{packet.Opcode}/{packet.Sequence}: {Convert.ToHexString(packet.Body)}");
            }
            throw new InvalidDataException($"CH{channel} missing {cls}/{op}/{seq}");
        }
        Check.Equal(channel,(await ReadExpected(client,1,1,0)).Body[3]);
        await Send(client,4,[0,0],2);
        Check.Equal((byte)1,(await Until(1,4,2))[0]);
        await Send(client,120,[],3);
        await Until(1,120,3);await Until(0,24,3);
        await Send(client,120,[],4);await ReadConfirmation(client,4,equipmentSlotMask:19);
        var owner=f.GameSessions.Last();
        await Send(client,656,[prey?(byte)3:(byte)2,5,0,0,0,.."GUIDE"u8.ToArray(),1,0,0,7],5);
        var created=await Until(1,656,5);
        Check.Equal((byte)1,created[0]);Check.Equal(channel,created[3]);
        await Until(0,1434,5);
        Check.True(owner.Snapshot.Get<LocalRaidState>() is {ValidClassic:true,Classic.Single:true,Timer:null});
        await Send(client,658,[],6);Check.Equal((byte)1,(await Until(1,658,6))[0]);
        await Until(0,581,6);await Until(0,prey?(ushort)574:(ushort)1511,6);
        var town=prey?59u:57u;
        async Task Move(byte from,byte to,ushort x,ushort y,ushort seq)
        {
            await Send(client,36,new PacketWriter().U32(town).U8(to).U16(x).U16(y).U8(5)
                .U32(town).U8(from).Raw(new byte[6]).Bytes(),seq);
            var area=await Until(0,23,seq);
            Check.Bytes(new PacketWriter().U32(town).U8(to).U16(x).U16(y).Bytes(),area[2..11]);
            var roster=await Until(0,24,seq);
            Check.Equal(to,roster[1]);
            Check.Equal(x,BinaryPrimitives.ReadUInt16LittleEndian(roster.AsSpan(6)));
            Check.Equal(y,BinaryPrimitives.ReadUInt16LittleEndian(roster.AsSpan(8)));
        }
        if(prey)
        {
            // 59/2 没有步行去甲板的出口，付票后的 15 秒准备期就会收到登船请求。
            await Move(2,3,1164,176,7);
            Check.True(owner.Snapshot.Get<LocalRaidState>()?.Timer is {Running:false});
        }
        // 普雷准备时间超过通用 ReadExact 的单帧超时。
        using(var wait=new CancellationTokenSource(TimeSpan.FromSeconds(22)))
            while(owner.Snapshot.Get<LocalRaidState>()?.Timer?.Running!=true)await Task.Delay(50,wait.Token);
        await Until(0,1330,0);
        if(prey)
        {
            await Send(client,35,Position(793,180),8);
            await Move(3,4,1122,180,9);
        }
        else
        {
            await Move(33,34,421,546,7);
            await Send(client,35,Position(2598,157),8);
            await Move(34,35,214,465,9);
        }
        // 自动入场不发送 C15、C16，也不能收到伪造的 S16。
        await Until(0,27,0);
        Check.Bytes(LocalDungeonPackets.Permissions([dungeon]),await Until(0,5,0));
        var info=await Until(0,28,0);
        Check.Equal(dungeon,BinaryPrimitives.ReadUInt32LittleEndian(info));
        Check.Bytes([0,0,0,maze.MazeIndex,maze.BossX,maze.BossY],info[4..10]);
        var start=await Until(0,29,0);
        Check.Bytes([maze.Start.X,maze.Start.Y,0],start[..3]);
        Check.Equal((byte)1,start[13]);Check.Equal(firstMap,BinaryPrimitives.ReadUInt32LittleEndian(start.AsSpan(14)));
        Check.Equal(maze.Start.Monsters.Length,(int)start[18]);
        var loading=owner.Snapshot.Get<LocalDungeonState>()!;
        Check.True(loading is {Phase:LocalDungeonPhase.Loading}&&loading.Gate==mode.Gate);
        Check.Equal(loading.Seed,BinaryPrimitives.ReadUInt32LittleEndian(start.AsSpan(3)));
        await Send(client,37,new byte[16],10);
        Check.Bytes(LocalEntryPackets.Ack(),await Until(1,37,10));
        var experience=await Until(0,37,10);
        var selected=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        Check.Bytes(LocalDungeonPackets.Loaded(100,selected.ExperienceBalance.Character,
            selected.Gameplay.Progression.Sp,selected.Gameplay.Progression.Tp),experience);
        var active=owner.Snapshot.Get<LocalDungeonState>()!;
        Check.True(active.Phase==LocalDungeonPhase.Ready&&active.RunId==loading.RunId&&active.Room!.MapId==firstMap
            &&active.Definition!.Id==dungeon&&active.InitializedRooms.Contains((maze.Start.X,maze.Start.Y)));
        var durable=await f.Store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.Equal(1u,LocalItemRules.All(durable).Single(item=>item.Template.TemplateId==mode.Ticket).Count);
    }
}
