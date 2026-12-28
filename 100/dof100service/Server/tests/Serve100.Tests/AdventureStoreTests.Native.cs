using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class AdventureStoreTests
{
    private static async Task NativeRoutes()
    {
        var setup=await Create("native",5000);
        var store=setup.Fixture.Store;
        await store.ReleaseOwnerAsync(setup.Fixture.Account.OwnerGuid,default);
        Sql(setup,"UPDATE native_adventure_account SET name='Group02',created=20261201,experience=1030000027;");
        await using var session=new GameSession(4,new LocalSupportExecutor(store,store,new SupportItems(),
            new LocalAdventureExecutor(store,Rules,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates()),()=>Start)));
        Check.True(await LocalAdventureModule.ProgressAsync(session,default) is null);
        await session.SubmitAsync(new LocalLoginCommand());
        await session.SubmitAsync(new LocalSelectCommand(0));
        await session.SubmitAsync(new LocalTownSyncCommand());
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            using var module=new LocalEntryModule(store,[],()=>10019);
            var handlers=NativeFinishedModule.Routes(module.Routes().Where(r=>r.Key.Opcode==143)
                .Concat(LocalAdventureModule.Routes(Rules)).Concat(LocalRaidModule.Routes()))
                .ToDictionary(r=>r.Key.Opcode,r=>r.Value);
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(raw,_)=>
            {
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            ushort seq=0;
            WirePacket Select(ushort op,byte[] body)
            {
                var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,++seq,body);
                WirePacket Decode(byte[] data)=>PacketCodec.Decode(data,TransportKind.Game,PacketDirection.ClientToServer);
                var probe=BodyProbes.For(op)!;
                return NativeGameCodec.LengthCandidates(raw).Select(Decode).FirstOrDefault(probe.Accepts)??Decode(raw);
            }
            async Task Send(ushort op,byte[] body,params ushort[] order)
            {
                frames.Clear();
                await handlers[op].HandleAsync(Select(op,body),context,default);
                if(order.Length==0)return;
                Check.True(frames.Select(p=>p.Opcode).SequenceEqual(order));
                Check.True(frames.All(p=>p.Sequence==seq)&&frames.Take(frames.Count-1).All(p=>p.Class==0)&&frames[^1].Class==1);
            }
            Check.Equal(1,Select(650,new byte[8]).Body.Length);
            Check.Equal(2,Select(657,[1,..new byte[7]]).Body.Length);
            Check.Equal(5,Select(1353,[1,1,0,78,..new byte[12]]).Body.Length);
            Check.Equal(18,Select(656,[6,9,0,0,0,.."AlphaTeam"u8.ToArray(),0,0,0,7,..new byte[14]]).Body.Length);
            await Send(143,[0,31,0,0,0,1]);
            Check.Bytes(LocalMercenaryPackets.Counters(0,0,false),frames.Single(p=>p.Opcode==1883).Body);
            var profile=frames.Single(p=>p.Opcode==1331).Body;
            Check.Equal(20261201u,BinaryPrimitives.ReadUInt32LittleEndian(profile.AsSpan(2)));
            Check.Equal(3u,BinaryPrimitives.ReadUInt32LittleEndian(profile.AsSpan(18)));
            Check.Equal(27UL,BinaryPrimitives.ReadUInt64LittleEndian(profile.AsSpan(26)));
            Check.True(profile.AsSpan().IndexOf("Group02"u8)>=0);
            ushort actor=session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
            await Send(1395,[(byte)actor,(byte)(actor>>8),..new byte[14]]);
            Check.True(frames.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,1395),(0,1331)}));
            Check.True(frames.All(p=>p.Sequence==seq));
            Check.Bytes([1,..profile],frames[0].Body);
            Check.Bytes(profile,frames[1].Body);
            // The compact notice must read the committed account again, including a level rollover.
            Sql(setup,"""
                UPDATE native_adventure_account SET experience=1591800042;
                INSERT OR REPLACE INTO native_adventure_growth_capsule(account_id,experience)
                    SELECT account_id,12000001 FROM native_adventure_account;
                """);
            var progress=await LocalAdventureModule.ProgressAsync(session,default)??throw new InvalidDataException("Missing adventure progress");
            Check.Equal(actor,BinaryPrimitives.ReadUInt16LittleEndian(progress));
            Check.Equal(4u,BinaryPrimitives.ReadUInt32LittleEndian(progress.AsSpan(6)));
            Check.Equal(42UL,BinaryPrimitives.ReadUInt64LittleEndian(progress.AsSpan(14)));
            Check.Equal(12000001UL,BinaryPrimitives.ReadUInt64LittleEndian(progress.AsSpan(30)));
            Check.Equal(1000000u,BinaryPrimitives.ReadUInt32LittleEndian(progress.AsSpan(38)));
            await Send(1395,[0,0,..new byte[14]],1395);
            Check.Equal((byte)0,frames.Single().Body[0]);
            await Send(1468,[0,0x21,..new byte[14]],1468);
            Check.Bytes([1,0],frames.Single().Body);
            await Send(1800,new byte[8],13,1880,1882,1879,1883,1969,1970,1878,1881,1800);
            await Send(1805,[],13,1880,1882,1879,1883,1969,1970,1878,1881,1331,1805);
            Check.Equal(100,BinaryPrimitives.ReadInt32LittleEndian(frames[^2].Body.AsSpan(5314)));
            await Send(1406,[3,73,106,157,0,1,..new byte[10]],13,13,1331,1406);
            Check.Equal((ushort)1,BitConverter.ToUInt16(frames[1].Body,1)); // 红宝石一行
            Check.Equal(0,BinaryPrimitives.ReadInt32LittleEndian(frames[2].Body.AsSpan(5314)));
            Check.Equal(10316361,BinaryPrimitives.ReadInt32LittleEndian(frames[2].Body.AsSpan(5330)));
            await Send(1801,new byte[16],13,13,1880,1882,1879,1883,1969,1970,1801);
            Check.Equal((byte)0,frames[0].Body[0]);Check.Equal((byte)44,frames[1].Body[0]);
            Check.Equal(22,frames[^1].Body.Length);
            await Send(1801,new byte[16],1801);
            Check.Bytes([0,1,0],frames.Single().Body);
            await Send(1801,[2,..new byte[14],1],1801);
            Check.Bytes([0,1,0],frames.Single().Body);
            await Send(1801,[2,..new byte[15]],13,13,1880,1882,1879,1883,1969,1970,1801);
            Check.Equal(192,frames[^1].Body.Length);
            Check.Equal(3000L,session.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private sealed class NativeAdventureClient : IAsyncDisposable
    {
        private readonly LocalEntryModule _module;
        public GameSession Session {get;}
        public Dictionary<ushort,IFrameHandler> Handlers {get;}
        public List<WirePacket> Frames {get;}=[];
        public RouteContext Context {get;}
        public ushort Sequence;
        public NativeAdventureClient(LocalGmGameTests.Fixture fixture,LocalMercenaryRules rules,
            ILocalProgressionCatalog? progression=null,ILocalSkillCatalog? skills=null,Func<DateTimeOffset>? now=null)
        {
            Session=new GameSession(4,new LocalSupportExecutor(fixture.Store,fixture.Store,new SupportItems(),
                new LocalAdventureExecutor(fixture.Store,rules,new LocalEntryExecutor(fixture.Store,
                    new LocalEntryTests.SyntheticTemplates()),now??(()=>AdventureStoreTests.Start),progression,skills)));
            _module=new LocalEntryModule(fixture.Store,[],()=>10019);
            Handlers=LocalNativeGapModule.Routes(NativeFinishedModule.Routes(_module.Routes().Where(r=>r.Key.Opcode==143)
                .Concat(LocalAdventureModule.Routes(rules)).Concat(LocalRaidModule.Routes())),fixture.Store)
                .ToDictionary(r=>r.Key.Opcode,r=>r.Value);
            Context=new RouteContext(Session,(raw,_)=>
            {
                Frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
        }
        public Guid Owner=>Session.Snapshot.Get<LocalAccountSnapshot>()!.OwnerGuid;
        public async Task Start()
        {
            await Session.SubmitAsync(new LocalLoginCommand());
            await Session.SubmitAsync(new LocalSelectCommand(0));
            await Session.SubmitAsync(new LocalTownSyncCommand());
            await Session.SubmitAsync(new LocalTownSyncCommand());
        }
        public async Task Send(ushort op,byte[] body,params ushort[] order)
        {
            Frames.Clear();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,++Sequence,body);
            WirePacket Decode(byte[] data)=>PacketCodec.Decode(data,TransportKind.Game,PacketDirection.ClientToServer);
            var probe=BodyProbes.For(op);
            var packet=probe is null?Decode(raw):NativeGameCodec.LengthCandidates(raw).Select(Decode).FirstOrDefault(probe.Accepts)??Decode(raw);
            var result=await Handlers[op].HandleAsync(packet,Context,default);
            if(order.Length==0)return;
            Check.True(Frames.Select(p=>p.Opcode).SequenceEqual(order),
                $"op{op} expected {string.Join(',',order)} actual {string.Join(',',Frames.Select(p=>p.Opcode))} "
                +$"bodies {string.Join(',',Frames.Select(p=>Convert.ToHexString(p.Body)))} result {result.Outcome}/{result.Detail} "
                +$"phase {Session.Snapshot.Get<LocalAccountSnapshot>()?.Phase}");
            Check.True(Frames.All(p=>p.Sequence==Sequence)&&Frames.Take(Frames.Count-1).All(p=>p.Class==0)&&Frames[^1].Class==1,
                $"op{op} sequence/class mismatch: {string.Join(',',Frames.Select(p=>$"{p.Class}/{p.Sequence}"))} expected {Sequence}");
        }
        public async ValueTask DisposeAsync()
        {
            await Session.DisposeAsync();
            _module.Dispose();
        }
    }

    private static async Task NativeGrowthCapsule(Session setup,ILocalProgressionCatalog progression,ILocalSkillCatalog skills,string me)
    {
        var fixture=setup.Fixture;
        await fixture.Store.ReleaseOwnerAsync(fixture.Account.OwnerGuid,default);
        Sql(setup,$"UPDATE native_adventure_growth_capsule SET experience=119643749 WHERE account_id={me}");
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            await using var client=new NativeAdventureClient(fixture,Rules,progression,skills);
            await client.Start();
            var (profile,counters)=await LocalAdventureModule.Bootstrap(client.Context,default);
            Check.True(client.Frames.Count==0);
            Check.Bytes(LocalMercenaryPackets.Counters(0,0,false),counters);
            Check.Equal(116914950UL,BinaryPrimitives.ReadUInt64LittleEndian(profile.AsSpan(7442)));
            Check.Equal(10_000_000u,BinaryPrimitives.ReadUInt32LittleEndian(profile.AsSpan(7450)));
            Check.Equal(119643749L,(long)Sql(setup,$"SELECT experience FROM native_adventure_growth_capsule WHERE account_id={me}")!);
            await client.Send(1491,[],37,1331,1337,1491);
            Check.Bytes([1],client.Frames[^1].Body);
            var progress=client.Frames[2].Body;
            Check.Equal(2728799UL,BinaryPrimitives.ReadUInt64LittleEndian(progress.AsSpan(30)));
            Check.Bytes(client.Frames[1].Body[7442..7454],progress[30..42]);
            Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(progress.AsSpan(38)));
            Check.Equal((long)Sql(setup,$"SELECT experience FROM native_adventure_account WHERE account_id={me}")!,
                (long)BinaryPrimitives.ReadUInt64LittleEndian(client.Frames[1].Body.AsSpan(26)));
            Check.Bytes(client.Frames[1].Body[26..34],progress[14..22]);
            await client.Send(1491,[],1491);
            Check.Bytes([0,1,0],client.Frames.Single().Body);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static async Task NativeTraits()
    {
        await NativeTraitsAtLevel(1600343623,4);
        await NativeTraitsAtLevel(4186881503,7);
        await NativeTraitsAtLevel(0,1);
    }
    private static async Task NativeTraitsAtLevel(long initialExperience,byte level)
    {
        var setup=await Create("native-traits-"+level,5000);
        var store=setup.Fixture.Store;
        await store.ReleaseOwnerAsync(setup.Fixture.Account.OwnerGuid,default);
        Sql(setup,$"UPDATE native_adventure_account SET experience={initialExperience}");
        Sql(setup,"""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,'adventure_arad','{"Traits":[0,0,0,0],"Other":{"Nested":[1,2]},"Season":7}','2026-12-18'
            FROM s9a1_accounts;
            """);
        long experience=(long)Sql(setup,"SELECT experience FROM native_adventure_account LIMIT 1")!;
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            byte[] apply=Convert.FromHexString("00000000010000000000000000000000");
            byte[] initialize=Convert.FromHexString("04000000000000000000000000000000");
            byte[] zero=[level,0,0,0,0,0,0,0,0,0,0,0];
            byte[] one=[(byte)(level-1),0,0,0,1,0,0,0,0,0,0,0];
            byte[] full=[0,0,0,0,1,0,(byte)(level-1),0,0,0,0,0];
            Guid owner;
            await using(var client=new NativeAdventureClient(setup.Fixture,Rules))
            {
                await client.Start();
                owner=client.Owner;
                await client.Send(1800,new byte[8],13,1880,1882,1879,1883,1969,1970,1878,1881,1800);
                Check.Bytes(zero,client.Frames.Single(p=>p.Opcode==1878).Body);
                Check.Bytes([1],client.Frames[^1].Body);
                await client.Send(1805,[],13,1880,1882,1879,1883,1969,1970,1878,1881,1331,1805);
                Check.Bytes(zero,client.Frames.Single(p=>p.Opcode==1878).Body);
                Check.Equal((byte)1,client.Frames[^1].Body[0]);
                await client.Send(1795,apply,1878,1795);
                Check.Bytes(one,client.Frames[0].Body);
                Check.Bytes(Convert.FromHexString("01000000000000000000000000000000"),client.Frames[1].Body);
                Check.Equal(1L,(long)Sql(setup,"SELECT json_extract(payload,'$.Traits[0]') FROM native_account_doc WHERE domain='adventure_arad'")!);
                Check.Equal(7L,(long)Sql(setup,"SELECT json_extract(payload,'$.Season') FROM native_account_doc WHERE domain='adventure_arad'")!);
                await client.Send(1795,apply,1795);
                Check.Bytes(new byte[16],client.Frames.Single().Body);
                if(level>1)
                {
                    // 第二项一次加到剩余点数用完，再多一级就拒绝。
                    byte[] second=[1,0,0,0,(byte)(level-1),..new byte[11]],over=[2,0,0,0,1,..new byte[11]];
                    await client.Send(1795,second,1878,1795);
                    Check.Bytes(full,client.Frames[0].Body);
                    Check.Bytes(Convert.FromHexString("01010000000000000000000000000000"),client.Frames[1].Body);
                    await client.Send(1795,over,1795);
                }
                await client.Send(1795,initialize,1878,1795);
                Check.Bytes(zero,client.Frames[0].Body);
                Check.Bytes(Convert.FromHexString("01040000000000000000000000000000"),client.Frames[1].Body);
                Check.Equal(0L,(long)Sql(setup,"SELECT json_extract(payload,'$.Traits[0]') FROM native_account_doc WHERE domain='adventure_arad'")!);
                await client.Send(1795,apply,1878,1795);
                Check.Bytes(one,client.Frames[0].Body);
            }
            await store.ReleaseOwnerAsync(owner,default);
            await using(var client=new NativeAdventureClient(setup.Fixture,Rules))
            {
                await client.Start();
                await client.Send(1800,new byte[8],13,1880,1882,1879,1883,1969,1970,1878,1881,1800);
                Check.Bytes(one,client.Frames.Single(p=>p.Opcode==1878).Body);
                await client.Send(1805,[],13,1880,1882,1879,1883,1969,1970,1878,1881,1331,1805);
                Check.Bytes(one,client.Frames.Single(p=>p.Opcode==1878).Body);
                await client.Send(1795,initialize,1878,1795);
                Check.Bytes(zero,client.Frames[0].Body);
                Check.Bytes(Convert.FromHexString("01040000000000000000000000000000"),client.Frames[1].Body);
                Check.Equal(0L,(long)Sql(setup,"SELECT json_extract(payload,'$.Traits[0]') FROM native_account_doc WHERE domain='adventure_arad'")!);
            }
            Check.Equal(experience,(long)Sql(setup,"SELECT experience FROM native_adventure_account LIMIT 1")!);
            Check.Equal(7L,(long)Sql(setup,"SELECT json_extract(payload,'$.Season') FROM native_account_doc WHERE domain='adventure_arad'")!);
            Check.Equal(2L,(long)Sql(setup,"SELECT json_extract(payload,'$.Other.Nested[1]') FROM native_account_doc WHERE domain='adventure_arad'")!);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static async Task NativeFirstHero()
    {
        var setup=await Create("first-hero");
        var hero=setup.Fixture.Account.Selected!;
        var store=setup.Fixture.Store;
        uint id=(uint)(long)Sql(setup,"SELECT id FROM character LIMIT 1")!;
        byte[] Feed(uint character,int count)=>[1,..BitConverter.GetBytes(character),0,0,0,0,..BitConverter.GetBytes(count)];
        Sql(setup,"""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,'adventure_arad','{"Capsules":1,"Roles":[]}','x' FROM s9a1_accounts
            """);
        await setup.Send(1802,1,false,payload:Feed(id,1));
        await setup.Fixture.Save(hero with {Level=100,Gameplay=hero.Gameplay with
            {Progression=hero.Gameplay.Progression with {GrowType=0x33}}},setup.Fixture.Assets);
        await store.ReleaseOwnerAsync(setup.Fixture.Account.OwnerGuid,default);
        var rules=Rules with {Pool=[..Rules.Pool,new(12,hero.Job,3)]};
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            await using var client=new NativeAdventureClient(setup.Fixture,rules);
            await client.Start();
            string before=Facts(setup);
            await client.Send(1802,Feed(id+1,1),1802);
            await client.Send(1802,Feed(id,2),1802);
            Check.Equal(before,Facts(setup));
            await client.Send(1802,Feed(id,1),13,1880,1882,1879,1883,1969,1970,1878,1881,1802);
            var member=client.Frames.Single(f=>f.Opcode==1880).Body;
            Check.Equal(id,BitConverter.ToUInt32(member,9));
            Check.Equal(2,BitConverter.ToInt32(member,8+45));
            Check.Equal(33,BitConverter.ToInt32(member,8+49));
            Check.Equal(0,BitConverter.ToInt32(client.Frames.Single(f=>f.Opcode==1883).Body,0));
            Check.Equal(1L,(long)Sql(setup,"""
                SELECT count(*) FROM native_account_doc d JOIN character c ON c.account_id=d.account_id
                WHERE domain='adventure_arad' AND json_array_length(payload,'$.Roles')=1
                  AND json_extract(payload,'$.Roles[0].Character')=c.id
                  AND json_extract(payload,'$.Roles[0].Creation')=c.creation_id
                  AND json_extract(payload,'$.Roles[0].Template')=12
                  AND json_extract(payload,'$.Roles[0].Grade')=4
                """)!);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static async Task NativeMemberProgress()
    {
        var setup=await Create("native-members");
        var grown=setup.Fixture.Account.Selected!;
        await setup.Fixture.Save(grown with {Level=100,Gameplay=grown.Gameplay with
            {Progression=grown.Gameplay.Progression with {GrowType=0x33}}},setup.Fixture.Assets);
        var store=setup.Fixture.Store;
        await store.ReleaseOwnerAsync(setup.Fixture.Account.OwnerGuid,default);
        uint id=(uint)(long)Sql(setup,"SELECT id FROM character LIMIT 1")!;
        Sql(setup,$$$"""
            INSERT INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,'adventure_arad',
              '{"Roles":[{"Id":7,"Character":0,"Template":6,"Job":7,"Branch":4,"Grade":0},
                {"Id":{{{1000000+id}}},"Character":{{{id}}},"Grade":4,"Experience":45000}],
                "Capsules":3,"Normal":{"Tokens":0},"Gabriel":{"Open":true,"Item":10316619,"Price":70}}','x'
            FROM s9a1_accounts
            """);
        var rules=Rules with {Experience=[[..Enumerable.Range(1,25).Select(i=>5000*i)],[22],
            [..Enumerable.Range(1,20).Select(i=>4500*i)],[44]]};
        static int Field(NativeAdventureClient client,ushort opcode,int at)
            =>BinaryPrimitives.ReadInt32LittleEndian(client.Frames.Single(f=>f.Opcode==opcode).Body.AsSpan(at));
        static void Progress(NativeAdventureClient client,ushort opcode,int level,int experience,int claimed)
        {
            Check.Equal(1,Field(client,opcode,4));
            Check.Equal(level,Field(client,opcode,8+45));
            Check.Equal(experience,Field(client,opcode,8+49));
            Check.Equal(claimed,Field(client,opcode,8+61));
        }
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            Guid owner;
            await using(var client=new NativeAdventureClient(setup.Fixture,rules))
            {
                await client.Start();
                owner=client.Owner;
                byte[] feed=[0,255,255,255,255,7,0,0,0,1,0,0,0,0,0,0];
                await client.Send(1802,feed,13,1880,1882,1879,1883,1969,1970,1878,1881,1331,1802);
                Progress(client,1882,11,50000,10);
                Progress(client,1880,11,45000,0);
                Check.Equal(2,Field(client,1883,0));
                Check.Equal(50,Field(client,1331,18+5296));
                client.Sequence--;
                await client.Send(1802,feed,1802);
                Check.Equal((byte)0,client.Frames.Single().Body[0]);
                byte[] claim=[1,..BitConverter.GetBytes(id),..new byte[11]];
                await client.Send(1836,claim,13,1880,1882,1879,1883,1969,1970,1878,1881,1331,1836);
                Progress(client,1880,11,45000,10);
                Check.Equal(250,Field(client,1331,18+5296));
                await client.Send(1836,feed[..9],1836);
                Check.Equal((byte)0,client.Frames.Single().Body[0]);
                await client.Send(1803,BitConverter.GetBytes(10316619),13,13,1880,1882,1879,1883,1969,1970,1878,1881,1331,1803);
                Check.Equal(180,Field(client,1331,18+5296));
            }
            await store.ReleaseOwnerAsync(owner,default);
            await using var again=new NativeAdventureClient(setup.Fixture,rules);
            await again.Start();
            await again.Send(1800,new byte[8],13,1880,1882,1879,1883,1969,1970,1878,1881,1800);
            Progress(again,1880,11,45000,10);
            Progress(again,1882,11,50000,10);
            Check.Equal(2,Field(again,1883,0));
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static async Task NativeSquads()
    {
        var setup=await Create("native-squads",5000);
        var grown=setup.Fixture.Account.Selected!;
        await setup.Fixture.Save(grown with {Level=100,Gameplay=grown.Gameplay with
            {Progression=grown.Gameplay.Progression with {GrowType=0x33}}},setup.Fixture.Assets);
        var store=setup.Fixture.Store;
        await store.ReleaseOwnerAsync(setup.Fixture.Account.OwnerGuid,default);
        uint id=(uint)(long)Sql(setup,"SELECT id FROM character LIMIT 1")!;
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            await using var client=new NativeAdventureClient(setup.Fixture,Rules);
            await client.Start();
            Check.True(await LocalNativeGapModule.SavedSquads(store,client.Context,default) is null);
            var squad=new byte[531];
            squad[0x0D]=2;squad[0x10]=1;squad[0x17]=1;
            squad.AsSpan(0x23,16).Fill(0xFF);
            await client.Send(1718,squad);
            Check.Equal(((byte)0,(ushort)1762),(client.Frames.Single().Class,client.Frames.Single().Opcode));
            Check.Bytes([1,..squad],client.Frames[0].Body);
            var saved=await LocalNativeGapModule.SavedSquads(store,client.Context,default);
            Check.Bytes([1,..squad],saved!);
            // 重登后普通频道补一次 N1762，团本频道用它替换空编成。
            Check.True(LocalRaidPackets.ReadyNotices(19,saved).Select(n=>n.Opcode).SequenceEqual(new ushort[]{1762}));
            Check.Bytes(saved!,LocalRaidPackets.ReadyNotices(78,saved).Single(n=>n.Opcode==1762).Body);
            var broken=(byte[])squad.Clone();broken[0x0D]=4;
            await client.Send(1718,broken);
            Check.Equal((byte)1,client.Frames.Single().Class);

            await client.Send(1801,[1,..new byte[15]],13,13,1880,1882,1879,1883,1969,1970,1801);
            var party=new byte[80];
            party[0]=1;party[25]=7;party[41]=1;
            BinaryPrimitives.WriteUInt32LittleEndian(party.AsSpan(45),id);
            await client.Send(1798,party,1880,1882,1879,1883,1969,1970,1798);
            Check.Bytes(party[..73],client.Frames[2].Body[77..150]);
            Check.Bytes([1],client.Frames[^1].Body);
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            var renameName=System.Text.Encoding.GetEncoding(54936).GetBytes("改名字");
            var rename=new byte[8+renameName.Length];
            BinaryPrimitives.WriteInt32LittleEndian(rename,1);
            BinaryPrimitives.WriteInt32LittleEndian(rename.AsSpan(4),renameName.Length);
            renameName.CopyTo(rename,8);
            await client.Send(1799,rename,1879,1799);
            Check.Bytes([1],client.Frames[^1].Body);
            Check.Bytes(renameName,client.Frames[0].Body[81..(81+renameName.Length)]);
            Check.Bytes(new byte[21-renameName.Length],client.Frames[0].Body[(81+renameName.Length)..102]);
            var battle=new byte[72];
            battle[0]=1;battle[4]=1;battle[20]=1;
            BinaryPrimitives.WriteUInt32LittleEndian(battle.AsSpan(24),id);
            await client.Send(1793,battle,1793);
            await client.Send(1793,battle,1793);
            Check.Equal((byte)0,client.Frames[0].Body[0]);
            await client.Send(1794,[2,..new byte[15]],13,1880,1882,1881,1331,1794);
            Check.Equal(15,client.Frames[^1].Body.Length);
            Check.Bytes(new byte[14],client.Frames[^1].Body[1..]);

            // 收藏簿登记：应答里的名册行与随后的 N1331 相同，熟练度没有时为 0。
            await client.Send(1469,[1,(byte)id,(byte)(id>>8),(byte)(id>>16),(byte)(id>>24),0,0x33]);
            Check.True(client.Frames.Select(f=>(f.Class,f.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,1469),(0,1331)}));
            Check.Bytes([1,3,0,0,0,0,1,0,52,0,0,0],client.Frames[0].Body[..12]);
            Check.Bytes(client.Frames[1].Body[90..142],client.Frames[0].Body[12..]);
            Check.Bytes(new byte[4],client.Frames[0].Body[16..20]);
            await client.Send(1468,[0,0x33,..new byte[14]],1468);
            Check.Bytes([1,1,LocalChannelInformationPackets.ServerGroup,1,0,0,0,0,0,0,0,0,100,0,0,0],client.Frames[0].Body[..16]);
            Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(client.Frames[0].Body.AsSpan(54)));
            await client.Send(1468,[0,0x43,..new byte[14]],1468);
            Check.Bytes([1,0],client.Frames.Single().Body);
            await client.Send(1468,[0,0x23],1468);
            Check.Equal(id,BinaryPrimitives.ReadUInt32LittleEndian(client.Frames.Single().Body.AsSpan(16)));
            byte group=client.Frames.Single().Body[2];
            await client.Send(1469,[group,..BitConverter.GetBytes(id),0,0x23]);
            Check.True(client.Frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{1469,1331}));
            string BookDoc()=>(string)Sql(setup,"SELECT payload FROM native_account_doc WHERE domain='adventure_expedition'")!;
            string registered=BookDoc();
            foreach(byte[] invalid in new byte[][]{[group,..BitConverter.GetBytes(id),1,0x23],
                [group,..BitConverter.GetBytes(id),0,0x22],[group,..BitConverter.GetBytes(id+1u),0,0x23],
                [group,..BitConverter.GetBytes(id),0,0x13],[group,..BitConverter.GetBytes(id),0,0x23,1]})
            {
                await client.Send(1469,invalid,1469);
                Check.Bytes([0,7,0],client.Frames.Single().Body);
                Check.Equal(registered,BookDoc());
            }
            await client.Send(1470,[0,0x13],1470);
            Check.Bytes([0,7,0],client.Frames.Single().Body);
            Check.Equal(registered,BookDoc());
            await store.ReleaseOwnerAsync(client.Owner,default);
            await using var again=new NativeAdventureClient(setup.Fixture,Rules);
            await again.Start();
            var account=again.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            var profile=(await store.ReadAdventureAsync(account,false,default)).Profile;
            Check.Equal(id,profile.Selections[(0,3)]);
            var selected=account.Selected!;
            var other=selected with {Id=(ushort)(selected.Id+1),Name="Other"};
            var pair=account with {Characters=[other,selected with {Level=95}]};
            Check.Equal(selected.Name,LocalAdventureModule.View(pair,profile,null).Members.Single().Name);
            foreach(byte job in new byte[]{9,10})
            {
                var special=selected with {Job=job,Gameplay=selected.Gameplay with
                    {Progression=selected.Gameplay.Progression with {GrowType=0x20}}};
                Check.True(LocalAdventureBook.Matches(special,job,1,2)&&!LocalAdventureBook.Matches(special,job,1,3));
                Check.Equal((byte)1,LocalAdventureModule.View(account with {Characters=[special]},profile,null).Members.Single().Grow);
            }
            await again.Send(1470,[0,0x23]);
            Check.True(again.Frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{1470,1331}));
            Check.Bytes([1],again.Frames[0].Body);
            await store.ReleaseOwnerAsync(again.Owner,default);
            await using var removed=new NativeAdventureClient(setup.Fixture,Rules);
            await removed.Start();
            var cleared=(await store.ReadAdventureAsync(removed.Session.Snapshot.Get<LocalAccountSnapshot>()!,false,default)).Profile;
            Check.True(cleared.Selections.IsEmpty);
            Check.Equal(other.Name,LocalAdventureModule.View(pair,cleared,null).Members.Single().Name);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static async Task ExpeditionCandidates()
    {
        var setup=await Create("expedition",5000);
        // 建角默认 1 级且成长 0；这里把夹具角色改成满级 100、职业 0、GrowType 0x33（分支 3、觉醒 3），
        // 候选行应只取低四位 3，与 3060 的 autofin01 一致。
        var grown=setup.Fixture.Account.Selected!;
        await setup.Fixture.Save(grown with {Level=100,Gameplay=grown.Gameplay with
            {Progression=grown.Gameplay.Progression with {GrowType=0x33}}},setup.Fixture.Assets);
        var store=setup.Fixture.Store;
        await store.ReleaseOwnerAsync(setup.Fixture.Account.OwnerGuid,default);
        await using var session=new GameSession(4,new LocalSupportExecutor(store,store,new SupportItems(),
            new LocalAdventureExecutor(store,Rules,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates()),()=>Start)));
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            using var module=new LocalEntryModule(store,[],()=>10019);
            var handlers=NativeFinishedModule.Routes(module.Routes().Where(r=>r.Key.Opcode==143)
                .Concat(LocalAdventureModule.Routes(Rules)).Concat(LocalRaidModule.Routes()))
                .ToDictionary(r=>r.Key.Opcode,r=>r.Value);
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(raw,_)=>
            {
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            ushort seq=0;
            async Task<byte[]> Info(byte[] body)
            {
                frames.Clear();
                var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,433,++seq,body);
                await handlers[433].HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),context,default);
                Check.Equal(1,frames.Count);
                Check.Equal(((byte)1,(ushort)433,seq),(frames[0].Class,frames[0].Opcode,frames[0].Sequence));
                return frames[0].Body;
            }
            void Candidate(byte[] body)
            {
                // 111 字节内容 + 13 个候选固定字节 + 6 字节 "GmTest"，补齐到 136。
                Check.Equal(136,body.Length);
                Check.Bytes([1,0],body[13..15]);
                Check.Equal((ushort)LocalChannelInformationPackets.ServerGroup,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(15)));
                Check.Equal(6u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(17)));
                Check.Bytes("GmTest"u8.ToArray(),body[21..27]);
                Check.Equal(100u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(27)));
                Check.Bytes([0,3,3],body[31..34]);
                Check.Bytes([1,..new byte[9],1,0xFF],body[34..46]);
            }
            await session.SubmitAsync(new LocalLoginCommand());
            Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected is null);
            // 选角前 C433 读账号名册：100 级 GmTest 是唯一候选，与 3060 022507/00009 选角前即回 136 一致。
            Candidate(await Info([6,1,2,3,4,5,6]));
            // 空/全零请求仍回已证错误 7 的 8 字节拒绝，候选路径不改变拒绝形状。
            Check.Bytes([0,7,0,0,0,0,0,0],await Info([]));
            Check.Bytes([0,7,0,0,0,0,0,0],await Info(new byte[16]));
            await session.SubmitAsync(new LocalSelectCommand(0));
            Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected is not null);
            Candidate(await Info([6,1,2,3,4,5,6,0]));
            // 候选只来自满级角色，每人一行，按名册顺序。
            var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
            var first=account.Characters[0];
            var low=first with {Id=(ushort)(first.Id+1),StorageSlot=1,Name="低级角色",Level=22};
            var second=first with {Id=(ushort)(first.Id+2),StorageSlot=2,Name="满级二号",
                Gameplay=first.Gameplay with {Progression=first.Gameplay.Progression with {GrowType=0x23}}};
            var roster=account with {Characters=[first,low,second],Selected=null};
            var both=LocalAdventureModule.ExpeditionInfo(roster,Start);
            Check.Bytes([2,0],both[13..15]);
            Check.True(both.AsSpan().IndexOf("GmTest"u8)==21);
            Check.Bytes([8,0,0,0],both[36..40]);
            Check.Bytes([100,0,0,0,0,3,3],both[48..55]);
            Check.Bytes(both,LocalAdventureModule.ExpeditionInfo(roster with {Selected=second},Start));
            Check.Bytes(LocalAdventureModule.ExpeditionInfo(null,Start),
                LocalAdventureModule.ExpeditionInfo(account with {Characters=[low],Selected=null},Start));
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}
