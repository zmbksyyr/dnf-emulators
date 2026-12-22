using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class AdventureStoreTests
{
    private sealed class SupportItems:ILocalItemTemplates
    {
        private readonly Dictionary<uint,LocalItemTemplate> _items=LocalSupportGiftCatalog
            .FromPrepared(SupportGiftResourceTests.Fixture()).ToDictionary(x=>x.TemplateId);
        public LocalItemTemplate? Get(uint id)=>_items.GetValueOrDefault(id);
    }

    private static async Task SupportClaim()
    {
        var s=await Create("support-claim");
        var store=s.Fixture.Store;
        var items=new SupportItems();
        var clock=DateTimeOffset.UtcNow;
        var executor=new LocalSupportExecutor(store,store,items,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates()),()=>clock);
        await store.ReleaseOwnerAsync(s.Fixture.Account.OwnerGuid,default);
        await using var owner=new GameSession(8,executor);
        await owner.SubmitAsync(new LocalLoginCommand());
        await owner.SubmitAsync(new LocalSelectCommand(0));
        await owner.SubmitAsync(new LocalTownSyncCommand());
        await owner.SubmitAsync(new LocalTownSyncCommand());
        Check.Equal(LocalEntryPhase.TownReady,owner.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
        bool native=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var handler=NativeFinishedModule.Routes([]).Single(r=>r.Key.Opcode==1758).Value;
            byte[] source=NativeFinishedTemplates.AfterBootstrap.Single(p=>p.Opcode==1807).Body;
            var initial=await LocalSupportGiftModule.Bootstrap(owner,source,default);
            Check.Equal((byte)1,initial[6]);
            var frames=new List<WirePacket>();
            var context=new RouteContext(owner,(raw,_)=>
            {
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            async Task Claim(int index,params ushort[] expected)
            {
                frames.Clear();
                var body=new byte[21];body[0]=0x99;body[12]=0x12;body[13]=1;body[17]=(byte)index;
                var wire=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1758,823,body);
                var answer=await handler.HandleAsync(PacketCodec.Decode(wire,TransportKind.Game,PacketDirection.ClientToServer),context,default);
                Check.True(frames.Select(x=>x.Opcode).SequenceEqual(expected),answer+" "+string.Join(",",frames.Select(x=>x.Opcode)));
                Check.True(frames[0].Class==1&&frames.Skip(1).All(x=>x.Class==0)&&frames.All(x=>x.Sequence==823));
            }
            await Claim(1,1758);
            Check.Equal((byte)0,frames[0].Body[0]);
            Sql(s,"""
                CREATE TRIGGER stop_gift BEFORE INSERT ON native_account_doc
                WHEN NEW.domain='return_system' BEGIN SELECT RAISE(ABORT,'gift failed'); END;
                """);
            await Claim(0,1758);
            Check.Equal((byte)0,frames[0].Body[0]);
            Check.Equal(0L,(long)Sql(s,"SELECT count(*) FROM native_account_doc WHERE domain='return_system'")!);
            Sql(s,"DROP TRIGGER stop_gift");
            await Claim(0,1758,14,13,13,1807);
            Check.Bytes(LocalSupportGuidePackets.Reply(true),frames[0].Body);
            Check.Bytes([0,2,0],frames[1].Body[..3]);
            Check.Equal(490017645u,BinaryPrimitives.ReadUInt32LittleEndian(frames[1].Body.AsSpan(5)));
            Check.Equal(490017641u,BinaryPrimitives.ReadUInt32LittleEndian(frames[1].Body.AsSpan(158)));
            Check.Equal((byte)45,frames[2].Body[0]);Check.Equal((byte)44,frames[3].Body[0]);
            Check.Equal((byte)2,frames[4].Body[6]);
            Check.Equal((uint)clock.AddDays(28).ToUnixTimeSeconds(),BinaryPrimitives.ReadUInt32LittleEndian(frames[4].Body.AsSpan(12)));
            var final=frames[4].Body;
            await Claim(0,1758,1807);
            Check.Equal((byte)0,frames[0].Body[0]);
            Check.Bytes(final,frames[1].Body);
            Check.Bytes(final,await LocalSupportGiftModule.Bootstrap(owner,source,default));
            // 成品服 012611 #170..#172：动作 0 是引导看完，应答后重推 N1807，第 16 字节变 1，礼包状态不变。
            frames.Clear();
            var guide=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1758,824,Convert.FromHexString("C02331950000000030759500").Concat(new byte[9]).ToArray());
            var done=await handler.HandleAsync(PacketCodec.Decode(guide,TransportKind.Game,PacketDirection.ClientToServer),context,default);
            Check.True(frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{1758,1807})&&frames[0].Body[0]==1,done.ToString()!);
            final=[..final];final[16]=1;
            Check.Bytes(final,frames[1].Body);
            Check.Bytes(final,await LocalSupportGiftModule.Bootstrap(owner,source,default));
            await store.ReleaseOwnerAsync(owner.Id,default);
            var again=await Connect(s.Fixture.Path);
            var state=await again.Fixture.Store.ReadSupportAsync(again.Fixture.Account,clock,default);
            Check.True(state is {Claimed:true,Tutorial:true});
            var gifts=again.Fixture.Assets.Items.Where(r=>r.Template.TemplateId is 490017645 or 490017641).ToArray();
            Check.Equal(2,gifts.Length);
            Check.True(gifts.All(r=>r.InstanceId!=Guid.Empty&&r.Count==1&&r.Attributes.ExpiresAt==clock.AddDays(7).ToUnixTimeSeconds()));
            Check.Equal(0L,(long)Sql(s,"SELECT count(*) FROM s9a1_pending")!);
        }
        finally{NativeGameCodec.Enabled=native;}
    }

    private static async Task SupportExisting()
    {
        var s=await Create("support-existing");
        var f=s.Fixture;
        Sql(s,"""
            INSERT OR REPLACE INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,'return_system','{"UserType":1,"PeriodIndex":1,"StartedAtUtc":1797165096,"ExpiresAtUtc":1799584296,"Extra":{"TutorialCompleted":true,"CoreWelcomeClaimed":false,"GrowthProgress":{"129":1}}}','2026-12-13'
            FROM s9a1_accounts
            """);
        var now=DateTimeOffset.FromUnixTimeSeconds(1797408112);
        var items=new SupportItems();
        var original=await f.Store.ReadSupportAsync(f.Account,now,default);
        Check.True(original!.Tutorial&&original.Eligible(now.ToUnixTimeSeconds())&&!original.Eligible(original.Expires));
        var plan=LocalSupportPlan.Create(f.Account,f.Assets,original,now,items);
        Sql(s,"UPDATE native_account_doc SET payload=json_set(payload,'$.Extra.GrowthProgress.129',2) WHERE domain='return_system'");
        await Check.ThrowsAsync<InvalidDataException>(async ()=>{using var w=await f.Store.PrepareSupportAsync(f.Account,f.Assets,plan,default);});
        var executor=new LocalSupportExecutor(f.Store,f.Store,items,new FoundationExecutor(),()=>now);
        var claim=await executor.ExecuteAsync(new LocalSupportCommand(true),f.Context,default);
        var saved=(LocalSupportOutcome)f.Apply(claim).Outcome!;
        Check.Equal("Claimed",saved.Status);
        Check.Equal(2L,(long)Sql(s,"SELECT json_extract(payload,'$.Extra.GrowthProgress.129') FROM native_account_doc WHERE domain='return_system'")!);
        Check.Equal(1L,(long)Sql(s,"SELECT json_extract(payload,'$.Extra.CoreWelcomeClaimed') FROM native_account_doc WHERE domain='return_system'")!);
        var repeat=await executor.ExecuteAsync(new LocalSupportCommand(true),f.Context,default);
        Check.True(repeat.Prepared is null&&repeat.Outcome is LocalSupportOutcome {Status:"Unavailable"});
    }
}
