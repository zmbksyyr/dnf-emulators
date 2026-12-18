using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class MileageBagProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Mileage bag507 sends only source delta before wallet and rejects duplicate or empty use",Bag);
        yield return("Mileage cart64 free and paid stacks select balance or change before the single inventory delta",Buy);
    }

    private const uint Template=490710123;
    private sealed class Catalog:ILocalMileageCatalog
    {
        public LocalMileageOffer? Find(uint sku)=>sku switch
        {
            501=>new(sku,Template,1,0),
            502=>new(sku,Template,1,20),
            _=>null
        };
        public uint BagAmount(uint id)=>id==Template?20u:0u;
    }
    private sealed class Seed(QuestCinematicTests.Fixture f):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("Seed",new LocalAssetsOutcome(LocalAssetsStatus.Projected,
                f.Account,f.Assets,Apply:true,ApplyAccount:true)));
    }
    private sealed class Unexpected:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>throw new InvalidOperationException("Mileage bag escaped to another action");
    }

    private static async Task Buy()
    {
        var f=await QuestCinematicTests.Fixture.Create("mileage-buy");
        var template=LocalAncientHeroLuckyBoxTests.Template(Template);
        await using var owner=new GameSession(8,new LocalMileageExecutor(f.Store,new Catalog(),id=>id==Template?template:null,_=>null,new Seed(f)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new LocalAssetsReadCommand());
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(bytes,_)=>
        {
            frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        async Task Purchase(uint sku,ushort seq,ushort notice,uint amount,bool reject=false,bool coupon=false)
        {
            frames.Clear();
            var before=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            var body=new PacketWriter().U8(1).U8(0).U8(1).U8(coupon?(byte)1:(byte)0).U8(0).U16(ushort.MaxValue).U32(sku)
                .U16(0).U32(coupon?123u:0u).U16(coupon?(ushort)65:(ushort)0).Bytes();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,64,seq,body);
            await LocalMileageModule.BuyAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),context,default);
            if(reject)
            {
                var ack=frames.Single();
                Check.Equal(((byte)1,(ushort)64,seq,(byte)0),(ack.Class,ack.Opcode,ack.Sequence,ack.Body[0]));
                var current=await f.Store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
                Check.Equal(before.Revision,current.Revision);
                Check.Equal(before.Receipts.Count,current.Receipts.Count);
                Check.Equal(before.Mileage,current.Mileage);
                Check.Equal(amount,current.Items.SingleOrDefault(r=>r.Template.TemplateId==Template)?.Count??0);
                return;
            }
            Check.True(frames.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,64),(0,notice),(0,14)}));
            Check.True(frames.All(p=>p.Sequence==seq));
            Check.Bytes(LocalCommercePackets.CashBought(sku),frames[0].Body);
            var wallet=new byte[notice==413?16:24];
            if(notice==524)wallet[1]=20;
            Check.Bytes(wallet,frames[1].Body);
            var saved=await f.Store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
            var row=saved.Items.Single(r=>r.Template.TemplateId==Template);
            Check.Equal(amount,row.Count);Check.Equal(0L,saved.Mileage);
            var expected=new byte[156];expected[1]=1;
            BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(3),row.Slot);
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(5),Template);
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(9),amount);
            Check.Bytes(expected,frames[2].Body);
        }
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            await Purchase(501,99,0,0,reject:true,coupon:true);
            await Purchase(501,100,413,1);
            await Purchase(501,100,0,1,reject:true);
            await Purchase(501,101,413,2);
            var slot=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(r=>r.Template.TemplateId==Template).Slot;
            await owner.SubmitAsync(new LocalMileageBagCommand(102,slot,Guid.NewGuid().ToString("N")));
            Check.Equal(20L,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Mileage);
            await Purchase(502,103,524,2);
            await Purchase(501,100,0,2,reject:true);
            await Purchase(502,103,0,2,reject:true);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static async Task Bag()
    {
        var f=await QuestCinematicTests.Fixture.Create("mileage-bag");
        await using var owner=new GameSession(8,new LocalMileageExecutor(f.Store,new Catalog(),_=>null,_=>null,new Seed(f)));
        await f.Reconnect(owner.Id);
        var grant=LocalGiftBoxRules.Grant(LocalAncientHeroLuckyBoxTests.Template(Template),2,DateTimeOffset.UtcNow);
        var initial=LocalAssetMutations.PlanGrant(f.Account,f.Assets,grant);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,initial,default))
        {
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        await owner.SubmitAsync(new LocalAssetsReadCommand());
        var source=f.Assets.Items.Single(row=>row.Template.TemplateId==Template);
        var handler=LocalMileageModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),new Unexpected())]).Single().Value;
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(bytes,_)=>
        {
            frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var body=new byte[19];
        BinaryPrimitives.WriteUInt16LittleEndian(body,source.Slot);body[7]=72;
        async Task Use(ushort sequence,uint left,bool success)
        {
            frames.Clear();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,507,sequence,body);
            var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(packet,context,default);
            Check.True(frames.All(p=>p.Sequence==sequence));
            uint earned=(2-left)*20;
            if(success)
            {
                Check.True(frames.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,14),(0,524)}));
                var delta=new byte[3+153];delta[1]=1;
                BinaryPrimitives.WriteUInt16LittleEndian(delta.AsSpan(3),source.Slot);
                BinaryPrimitives.WriteUInt32LittleEndian(delta.AsSpan(5),left==0?uint.MaxValue:Template);
                BinaryPrimitives.WriteUInt32LittleEndian(delta.AsSpan(9),left);
                Check.Bytes(delta,frames[0].Body);
                var wallet=new byte[24];
                BinaryPrimitives.WriteUInt32LittleEndian(wallet.AsSpan(1),earned-20);
                BinaryPrimitives.WriteUInt32LittleEndian(wallet.AsSpan(5),earned);
                BinaryPrimitives.WriteUInt32LittleEndian(wallet.AsSpan(9),earned);
                Check.Bytes(wallet,frames[1].Body);
            }
            else
            {
                var reply=frames.Single();Check.Equal(((byte)1,(ushort)507),(reply.Class,reply.Opcode));
                Check.Bytes([0,0,0,body[0],body[1],body[2],72,0,0,0],reply.Body);
            }
            var saved=await f.Store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
            Check.Equal((long)earned,saved.Mileage);Check.Equal(f.Assets.Gold,saved.Gold);Check.Equal(f.Assets.Cera,saved.Cera);
            Check.Equal(left,saved.Items.SingleOrDefault(row=>row.InstanceId==source.InstanceId)?.Count??0u);
            Check.Equal(2-(int)left,saved.Receipts.Keys.Count(k=>k.StartsWith(LocalMileageRules.ReceiptPrefix,StringComparison.Ordinal)));
        }
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            foreach(int at in new[]{2,3,11,15})
            {
                body[at]=1;
                await Use(9,2,false);
                body[at]=0;
            }
            await Use(10,1,true);
            await Use(10,1,false);
            await Use(11,0,true);
            await Use(12,0,false);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}
