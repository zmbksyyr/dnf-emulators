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
            await Send(1406,[3,73,106,157,0,1,..new byte[10]],13,1331,1406);
            Check.Equal(0,BinaryPrimitives.ReadInt32LittleEndian(frames[1].Body.AsSpan(5314)));
            Check.Equal(10316361,BinaryPrimitives.ReadInt32LittleEndian(frames[1].Body.AsSpan(5330)));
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
        public NativeAdventureClient(LocalGmGameTests.Fixture fixture,LocalMercenaryRules rules)
        {
            Session=new GameSession(4,new LocalSupportExecutor(fixture.Store,fixture.Store,new SupportItems(),
                new LocalAdventureExecutor(fixture.Store,rules,new LocalEntryExecutor(fixture.Store,
                    new LocalEntryTests.SyntheticTemplates()),()=>AdventureStoreTests.Start)));
            _module=new LocalEntryModule(fixture.Store,[],()=>10019);
            Handlers=NativeFinishedModule.Routes(_module.Routes().Where(r=>r.Key.Opcode==143)
                .Concat(LocalAdventureModule.Routes(rules)).Concat(LocalRaidModule.Routes()))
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
            var probe=BodyProbes.For(op)!;
            var packet=NativeGameCodec.LengthCandidates(raw).Select(Decode).FirstOrDefault(probe.Accepts)??Decode(raw);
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
            void Candidate(byte[] body,ushort selector)
            {
                var template=Convert.FromHexString(NativeFinishedTemplates.FixedReplies[433]);
                // 112 基线 + 13 个候选固定字节 + 6 字节 "GmTest" + 2 个尾部零；9 字节名字时即为 136。
                Check.Equal(133,body.Length);
                Check.Bytes([1,0],body[13..15]);
                Check.Equal(selector,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(15)));
                Check.Equal(6u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(17)));
                Check.Bytes("GmTest"u8.ToArray(),body[21..27]);
                Check.Equal(100u,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(27)));
                Check.Bytes([0,3,3],body[31..34]);
                Check.Bytes(template[15..112],body[34..131]);
                Check.Bytes([0,0,0],body[130..133]);
            }
            await session.SubmitAsync(new LocalLoginCommand());
            Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected is null);
            // 选角前 C433 读账号名册：100 级 GmTest 是唯一候选，与 3060 022507/00009 选角前即回 136 一致。
            Candidate(await Info([6,1,2,3,4,5,6]),0);
            // 空/全零请求仍回已证错误 7 的 8 字节拒绝，候选路径不改变拒绝形状。
            Check.Bytes([0,7,0,0,0,0,0,0],await Info([]));
            Check.Bytes([0,7,0,0,0,0,0,0],await Info(new byte[16]));
            await session.SubmitAsync(new LocalSelectCommand(0));
            Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected is not null);
            Candidate(await Info([6,1,2,3,4,5,6,0]),0);
            // 候选只来自满级角色；有当前选角时优先选角，否则按名册顺序取第一名满级角色。
            var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
            var first=account.Characters[0];
            var low=first with {Id=(ushort)(first.Id+1),StorageSlot=1,Name="低级角色",Level=22};
            var second=first with {Id=(ushort)(first.Id+2),StorageSlot=2,Name="满级二号",
                Gameplay=first.Gameplay with {Progression=first.Gameplay.Progression with {GrowType=0x23}}};
            var roster=account with {Characters=[first,low,second],Selected=null};
            var plain=NativeFinishedModule.ExpeditionCandidate(roster);
            Check.True(plain is not null);
            Check.Equal(((ushort)0,"GmTest"),(plain!.Selector,plain.Name));
            var chosen=NativeFinishedModule.ExpeditionCandidate(roster with {Selected=second});
            Check.True(chosen is not null);
            Check.Equal(((ushort)2,"满级二号",(byte)3),(chosen!.Selector,chosen.Name,chosen.Grow));
            Check.True(NativeFinishedModule.ExpeditionCandidate(account with {Characters=[low],Selected=null}) is null);
            Check.True(NativeFinishedModule.ExpeditionCandidate(null) is null);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}
