using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LostLandRouteTests
{
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private sealed class Dungeons:ILocalDungeonCatalog
    {
        // No ordinary dungeon can accept 4000 in this fixture.
        public ImmutableArray<uint> Available(int gate,byte level)=>[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>null;
    }
    private sealed class Clock:TimeProvider
    {
        public long At;
        public override DateTimeOffset GetUtcNow()=>new(2026,10,19,12,0,0,TimeSpan.FromHours(8));
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>Interlocked.Read(ref At);
    }
    private sealed class Roll:Random
    {
        public override int Next(int maxValue)=>0;
        public override int Next(int minValue,int maxValue)=>minValue;
    }
    private static LocalItemTemplate Template(uint id)=>LostLandShopTests.Template(id);

    public static Task Tcp()=>Run();
    public static Task LoadingTimeout()=>Run(loadingTimeout:true);
    public static Task Disconnect()=>Run(disconnect:true);
    private static async Task Run(bool loadingTimeout=false,bool disconnect=false)
    {
        var f=await QuestCinematicTests.Fixture.Create("land-tcp");
        await f.Save(f.Account.Selected! with {Level=35});await f.Position(40,0,845,155);
        LocalAssetGrant Item(uint id,uint count)=>new(Template(id),count,new(0,0));
        bool handIn=!loadingTimeout&&!disconnect;
        var plan=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [Item(10001802,3),Item(10093343,2),Item(10093452,1),Item(10092886,2)],new(Coin:2));
        if(handIn)plan=LocalAssetMutations.PlanGrant(f.Account,plan,Item(10092844,29),
            Item(10092849,100),Item(10092863,1),Item(10092864,1),Item(10092865,1));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;}
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        var clock=new Clock();var towns=new Towns();var quests=LostLandQuestTests.Catalog();
        var sink=new MemorySink();GameSession? owner=null;TcpServer? server=null;
        using var entry=new LocalEntryModule(f.Store,System.Text.Encoding.UTF8.GetBytes("[server]\n0\n19 `#ch.19` 22 `synthetic`\n[/server]\n"),()=>server!.GamePort);
        GameSession NewOwner()
        {
            ICommandExecutor executor=new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates(),towns);
            executor=new LocalQuestsExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),Template,executor,towns,delegatedCombat:true);
            executor=new LocalDungeonExecutor(f.Store,towns,new Dungeons(),executor,f.Store,quests,true);
            executor=new LocalRevivalExecutor(f.Store,executor);
            executor=new LocalLostLandExecutor(f.Store,quests,Template,LostLandChestTests.Table,executor,clock,new Roll(),LostLandShopTests.Jewelry);
            return owner=new(8,new ChannelEntryExecutor(executor));
        }
        var baseRoutes=new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync).Routes(entry.Routes())
            .Concat(LocalCommerceModule.Routes()).Concat(LocalPotionModule.Routes());
        var combat=LocalDungeonSettlementModule.Routes(LocalDungeonDropsModule.Routes(LocalDungeonCombatModule.Routes(baseRoutes,quests)));
        var routes=LocalRevivalModule.Routes(LocalLostLandModule.Routes(combat,quests),quests);
        await using var host=server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,
            NullLogger.Instance,NewOwner,new LocalDeathLifecycle(entry));
        await server.StartAsync();
        using var firstClient=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        var client=firstClient;
        await client.ConnectAsync(IPAddress.Loopback,server.GamePort);await LocalEntryTests.ReadLogin(client,server.GamePort);
        var session=owner!;ushort seq=0;
        LocalLostLandSession Island()=>LocalLostLandSession.Current(session.Snapshot)!;
        LocalAssetsSnapshot Assets()=>session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Task Send(ushort opcode,byte[] body)=>LocalEntryTests.Send(client,opcode,body,++seq);
        async Task<byte[]> Until(byte kind,ushort opcode)
        {
            try
            {
                for(int i=0;i<60;i++)
                {
                    var frame=await LocalEntryTests.Read(client);
                    if(kind==frame.Class&&opcode==frame.Opcode&&(frame.Sequence==seq||frame.Sequence==0))return frame.Body;
                }
                throw new InvalidOperationException("Frame budget exhausted");
            }
            catch(Exception error){throw new InvalidOperationException($"Expected {kind}/{opcode} after request {seq}: "+
                string.Join(",",sink.Traces.TakeLast(12).Select(row=>row.Outcome+":"+row.Detail)),error);}
        }
        async Task Load()
        {
            await Send(37,new byte[8]);await Until(0,3);
            Check.True(Island().Run.Loaded);
        }
        async Task Move(uint target,bool load=true)
        {
            var room=Island().Run.Rooms.Single(r=>r.MapId==target);
            byte[] body=new byte[64];body[0]=room.X;body[1]=room.Y;
            await Send(45,body);Check.Equal((byte)1,(await Until(1,45))[0]);
            var map=await Until(0,29);Check.Equal(target,BinaryPrimitives.ReadUInt32LittleEndian(map.AsSpan(14)));
            if(target==11200)
            {
                Check.Equal((byte)2,map[18]);Check.Equal((ushort)805,BinaryPrimitives.ReadUInt16LittleEndian(map.AsSpan(25)));
                Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(map.AsSpan(21)));
            }
            if(load)await Load();
        }
        async Task Use(uint item)
        {
            var slot=Assets().Items.Single(i=>i.Template.TemplateId==item).Slot;
            await Send(44,new PacketWriter().U16(slot).U8(0).U32(111).U32(item).U32(0).Bytes());
            Check.True((await Until(1,44))[0]==1,"C44: "+string.Join(",",sink.Traces.TakeLast(5).Select(row=>row.Outcome+":"+row.Detail)));
        }
        async Task Accept(ushort id)
        {
            await Send(31,new PacketWriter().U16(31).U16(id).Bytes());Check.Equal((byte)1,(await Until(1,31))[0]);
        }
        async Task Claim(ushort id,bool success)
        {
            await Send(34,new PacketWriter().U16(34).U16(id).U16(65535).U16(1).U16(65535).Bytes());
            Check.True((await Until(1,34))[0]==(success?1:0),string.Join(",",sink.Traces.TakeLast(6).Select(row=>row.Outcome+":"+row.Detail)));
        }
        await Send(4,[0,0]);await Until(1,4);Check.Bytes([160,15,0,0,1,255],await Until(0,537));
        await Send(120,[]);await Until(1,120);
        await Send(120,[]);await Until(1,120);await Until(0,537);
        if(handIn)
        {
            await Accept(13601);
            await Send(33,new PacketWriter().U16(33).U16(13601).U16(0).Bytes());
            Check.Bytes(LocalQuestsPackets.Triggered(13601,0),await Until(1,33));
            await Claim(13601,true);await Accept(13613);await Claim(13613,false);
            await Send(21,new PacketWriter().U32(10092905).U32(1).U32(71).U32(146).U8(0).Bytes());
            Check.Equal((byte)1,(await Until(1,21))[0]);
            Check.True(Assets().Items.All(i=>i.Template.TemplateId!=10092849));
            var diagram=Assets().Items.Single(i=>i.Template.TemplateId==10092905);
            byte[] assembly=new PacketWriter().U32(diagram.Slot).U8(0).U16(1).U8(0).U8(1).Bytes();
            await Send(25,assembly);var product=await Until(1,25);
            Check.Equal(186,product.Length);Check.Equal((byte)4,product[1]);
            Check.Equal(100321882u,BinaryPrimitives.ReadUInt32LittleEndian(product.AsSpan(35)));
            Check.True(!Assets().Items.Any(i=>i.Template.TemplateId is 10092905 or >=10092863 and <=10092865));
            long crafted=Assets().Revision;
            await Send(25,assembly);Check.Equal((byte)0,(await Until(1,25))[0]);Check.Equal(crafted,Assets().Revision);
        }
        await Use(10093452);Check.Bytes([160,15,0,0,2,255],await Until(0,537));
        await Use(10092886);Check.Equal(5,session.Snapshot.Get<LocalLostLandEffects>()!.Remaining);
        Check.Equal(1u,Assets().Items.Single(i=>i.Template.TemplateId==10092886).Count);
        await Send(15,new byte[4]);await Until(0,27);
        var entryBody=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(entryBody,4000);entryBody[9]=entryBody[10]=255;
        await Send(16,entryBody);Check.Bytes([160,15,0,0,1,255],await Until(0,537));
        var info=await Until(0,28);Check.Equal(4000u,BinaryPrimitives.ReadUInt32LittleEndian(info));Check.Equal((byte)9,info[8]);
        var first=await Until(0,29);Check.Equal(11200u,BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(14)));
        long revision=Assets().Revision;var visit=Island().Run.Visit;
        await Send(16,entryBody);await Until(1,16);Check.Equal(revision,Assets().Revision);Check.Equal(visit,Island().Run.Visit);
        await Load();
        await Send(21,new PacketWriter().U32(10003660).U32(1).U32(71).U32(1053).U8(0).Bytes());
        Check.Equal((byte)1,(await Until(1,21))[0]);Check.True(Assets().Items.Any(i=>i.Template.TemplateId==10003660));
        var death=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(death,804);death[4]=1;
        await Send(39,death);var ground=await Until(0,38);
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(ground.AsSpan(2)));
        uint key=BinaryPrimitives.ReadUInt32LittleEndian(ground.AsSpan(4));Check.True(Island().Ground.ContainsKey(key));
        var pick=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(pick,key);
        await Send(43,pick);await Until(0,39);
        Check.Equal(handIn?30U:1U,Assets().Items.Single(i=>i.Template.TemplateId==10092844).Count);
        if(handIn)Check.Bytes(LocalQuestsPackets.Active([new(13613,0)]),await Until(0,561));
        revision=Assets().Revision;
        await Send(43,pick);Check.Equal((byte)0,(await Until(1,43))[0]);Check.Equal(revision,Assets().Revision);
        await Move(11214);
        var chest=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(chest,37224);
        chest[4]=chest[5]=255;chest[37]=1;chest[39]=28;
        await Send(39,chest);await Until(0,13);revision=Assets().Revision;
        // The run's chest draws can add both the travel capsule and the
        // quest crystal. Compare actual debits, not the original seed stack.
        uint crystals=Assets().Items.Single(i=>i.Template.TemplateId==10092844).Count;
        uint capsules=Assets().Items.Single(i=>i.Template.TemplateId==10093343).Count;
        await Send(39,chest);await Move(11200);Check.Equal(revision,Assets().Revision);
        if(disconnect)
        {
            var oldOwner=session.Id;
            client.Dispose();
            using var reconnect=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            client=reconnect;await client.ConnectAsync(IPAddress.Loopback,server.GamePort);
            await LocalEntryTests.ReadLogin(client,server.GamePort);session=owner!;
            Check.True(oldOwner!=session.Id);
            await Send(4,[0,0]);await Until(1,4);Check.Bytes([160,15,0,0,1,255],await Until(0,537));
            await Send(120,[]);await Until(1,120);await Send(120,[]);await Until(1,120);await Until(0,537);
            Check.True(LocalLostLandSession.Current(session.Snapshot) is null);
            Check.True(session.Snapshot.Get<LocalLostLandEffects>() is null or {Remaining:0});
            var saved=await f.Store.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default);
            Check.Equal(1,saved.Receipts.Keys.Count(k=>k.StartsWith("lost-land-chest:v1:",StringComparison.Ordinal)));
            Check.Equal(crystals,saved.Items.Single(i=>i.Template.TemplateId==10092844).Count);
            await Send(15,new byte[4]);await Until(0,27);
            await Send(16,entryBody);Check.Bytes([160,15,0,0,0,255],await Until(0,537));
            await Until(0,29);await Load();
            Check.True(Island().Run.Visit.RunId!=visit.RunId&&Island().Run.Living.ContainsKey(804));
            Check.True(Island().Ground.IsEmpty);
            return;
        }
        if(loadingTimeout)
        {
            long coins=Assets().Coin;
            await Send(40,Convert.FromHexString("BB021C010000"));Check.Bytes([1,0,0,0],await Until(0,32));
            await Send(41,[1,0]);Check.Bytes([1,1,0,0],await Until(1,41));await Until(0,14);
            Check.Equal(coins-1,Assets().Coin);Check.True(!Island().Run.Living.ContainsKey(804));
            await Send(41,[1,0]);Check.Bytes([0,0,0],await Until(1,41));Check.Equal(coins-1,Assets().Coin);
            revision=Assets().Revision;
        }
        Interlocked.Exchange(ref clock.At,120000);
        await Send(520,new PacketWriter().U16(0).U32(59822).U32(91).U32(37246).U32(0).U8(1).Bytes());
        Check.Equal((byte)1,(await Until(1,520))[0]);Check.True(Island().Run.ActiveHunter.HasValue);
        await Use(10093343);Check.Equal(revision,Assets().Revision);
        await Move(38039,!loadingTimeout);Check.Equal(capsules-1,Assets().Items.Single(i=>i.Template.TemplateId==10093343).Count);
        Check.True(Island().Run.ActiveHunter is null);Check.True(Island().Warp is null);
        Interlocked.Exchange(ref clock.At,1800000);
        Check.Bytes([0],await Until(0,31));
        revision=Assets().Revision;
        await Send(40,Convert.FromHexString("BB021C010000"));await Send(41,[1,0]);
        Check.Bytes([0,0,0],await Until(1,41));Check.Equal(revision,Assets().Revision);
        if(loadingTimeout)
        {
            await Send(37,new byte[8]);Check.Equal((byte)0,(await Until(1,37))[0]);
            Check.True(!Island().Run.Loaded);
        }
        await Send(46,new byte[42]);await Until(0,34);await Until(0,261);
        Check.True(Island().Reported);
        await Send(42,[]);await Until(0,24);
        Check.True(LocalLostLandSession.Current(session.Snapshot) is null);
        if(handIn)
        {
            await Send(35,new PacketWriter().U16(845).U16(155).U8(5).U16(100).Bytes());await Until(0,120);
            await Claim(13613,true);Check.Equal(crystals-30,Assets().Items.SingleOrDefault(i=>i.Template.TemplateId==10092844)?.Count??0);
            Check.Equal(1,Assets().Items.Count(i=>i.Template.TemplateId==100321882));
            await Accept(13602);
        }
        var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var stored=await f.Store.ReadAssetsAsync(account,default);
        Check.Equal((byte)1,LocalLostLandAdmission.Read(stored,clock.GetUtcNow()).Remaining);
        Check.Equal(1,stored.Receipts.Count(k=>k.Key.StartsWith("lost-land-chest:v1:",StringComparison.Ordinal)));
        Check.Equal(1,stored.Receipts.Count(k=>k.Key.StartsWith("lost-land-pickup:v1:",StringComparison.Ordinal)));
        Check.True(stored.Receipts.Keys.All(k=>!k.StartsWith("dungeon-settlement:",StringComparison.Ordinal)));
    }
}
