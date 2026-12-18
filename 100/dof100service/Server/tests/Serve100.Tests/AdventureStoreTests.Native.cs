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
            await Send(1395,[(byte)actor,(byte)(actor>>8),..new byte[14]],1395);
            Check.Bytes([1,..profile],frames[0].Body);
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
}
