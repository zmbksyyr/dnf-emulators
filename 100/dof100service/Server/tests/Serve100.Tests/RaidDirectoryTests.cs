using System.Buffers.Binary;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class RaidDirectoryTests
{
    private sealed class RaidClock:TimeProvider
    {
        private readonly DateTimeOffset start=DateTimeOffset.UtcNow;
        public long Seconds;
        public override DateTimeOffset GetUtcNow()=>start.AddSeconds(Seconds);
        public override long TimestampFrequency=>1;
        public override long GetTimestamp()=>Seconds;
    }
    public static IEnumerable<(string Name,Func<Task> Run)> Cases()
    {
        yield return ("Raid directory per-character daily clear and Thursday weekly reset across ordinary and guide",ClearPeriods);
        yield return ("Raid directory Siroco two accounts, application, admission and reconnect",()=>Recruit(67));
        yield return ("Raid directory Ozma two accounts, application, admission and reconnect",()=>Recruit(76));
    }
    private static Task ClearPeriods()
    {
        var thursday=new DateTimeOffset(2026,12,17,6,0,0,TimeSpan.FromHours(8));
        var friday=thursday.AddDays(1);
        foreach(bool siroco in new[]{true,false})
        {
            string Day(DateTimeOffset at)=>siroco?LocalSirocoRun.DailyKey(at):LocalOzmaRun.DailyKey(at);
            string Week(DateTimeOffset at,int n)=>siroco?LocalSirocoRun.WeeklyKey(at,n):LocalOzmaRun.WeeklyKey(at,n);
            LocalRaidState Team(bool guide)=>siroco
                ?new((guide?68u:67u)<<16|1u,new(6,"Team",guide?(byte)1:(byte)0,0,0,7)){Siroco=new(guide)}
                :new((guide?78u:76u)<<16|1u,new(7,"Team",guide?(byte)1:(byte)0,0,0,7)){Guide=new(){Normal=!guide}};
            var bag=new LocalAssetsSnapshot(Guid.NewGuid(),1,2,0,[]);
            void Remember(string key)=>bag=bag with {Receipts=bag.Receipts.Add(key,new(key,"{}","{}"))};
            bool Allowed(bool guide,DateTimeOffset at)=>LocalRaid.CanClear(Team(guide),bag,at);
            Check.Equal(Day(thursday),Day(thursday.ToUniversalTime()));
            Check.True(Day(friday.AddTicks(-1))!=Day(friday));
            Check.True(Week(thursday.AddTicks(-1),1)!=Week(thursday,1));
            Check.Equal(Week(thursday,1),Week(thursday.AddDays(2),1));
            Remember(Week(thursday,1)+":first");
            Check.True(Allowed(false,thursday)&&Allowed(true,thursday));
            Remember(Day(thursday));Remember(Week(thursday,1));
            Check.True(!Allowed(false,friday.AddTicks(-1))&&!Allowed(true,friday.AddTicks(-1)));
            Check.True(Allowed(true,friday)&&Allowed(false,friday));
            Remember(Day(friday));Remember(Week(friday,2));
            Check.True(!Allowed(false,friday.AddDays(1))&&!Allowed(true,friday.AddDays(1)));
            Check.True(!Allowed(false,thursday.AddDays(7).AddTicks(-1)));
            Check.True(Allowed(true,thursday.AddDays(7))&&Allowed(false,thursday.AddDays(7)));
        }
        return Task.CompletedTask;
    }
    private sealed class Client(GameSession session,int channel):IAsyncDisposable
    {
        public GameSession Session=>session;
        public LocalAccountSnapshot Account=>session.Snapshot.Get<LocalAccountSnapshot>()!;
        public ushort Actor=>Account.Selected!.Id;
        public List<WirePacket> Frames {get;}=[];
        public RouteContext Context=>new(session,(raw,_)=>
        {
            Frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){ChannelId=channel,NativeChannelInformation=true};
        public LocalRaidState Raid=>session.Snapshot.Get<LocalRaidState>()!;
        public byte[] Ack(ushort op)=>Frames.Single(f=>f.Opcode==op&&f.Class==1).Body;
        public ValueTask DisposeAsync()=>session.DisposeAsync();
    }
    private static async Task Recruit(byte channel)
    {
        byte type=channel==67?(byte)6:(byte)7;
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var clock=new RaidClock();
        var guide=new LocalOzmaGuide(new LocalDungeonCatalog(resources,itemTemplates:new LocalPvfItemTemplates(resources)),new([]),clock);
        var store=new SqliteStateStore(Path.Combine(Program.Work,$"raid-directory-{Guid.NewGuid():N}.sqlite"));
        await store.InitializeLocalEntryAsync(default);
        using var entry=new LocalEntryModule(store,[],()=>10019);
        var baseRoutes=LocalRaidModule.Routes().Concat(entry.Routes().Where(r=>r.Key.Opcode==13));
        var routes=LocalRaidModule.Multiplayer(baseRoutes,store,clock).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        uint ticket=channel==67?LocalSirocoRun.NormalTicket:LocalOzmaGuide.Ticket;
        string path=resources.ReadCommerceIndex("stackable").Entries[ticket];
        var item=LocalPvfGiftItemTemplates.Parse(ticket,false,resources.ReadText(path,1048576),resources.Probe(path).Sha256);
        var templates=new LocalEntryTests.SyntheticTemplates();
        async Task Seed(string name)
        {
            using var scope=LocalAccountContext.Use(name);
            LocalAccountSnapshot a;
            using(var w=await store.PrepareLoginAsync(Guid.NewGuid(),default)){w.Commit();a=w.Proposed;}
            using(var w=await store.PrepareSaveAsync(a,a with {Phase=LocalEntryPhase.CharacterList},false,default)){w.Commit();a=w.Proposed;}
            var source=templates.Get(0)!;
            var template=source with {Stats=new(source.Stats.Values.SetItem("inventory_limit",100000)),
                Gameplay=new([new(12,1,0)],new(0,13,0,0,144,156,LocalProgressionRules.DayKey(DateTimeOffset.UtcNow),100,80),LocalQuestState.Empty,true)};
            using(var w=await store.PrepareCreateAsync(a,name,template,1,default)){w.Commit();a=w.Proposed;}
            using(var w=await store.PrepareSaveAsync(a,a with {Phase=LocalEntryPhase.TownReady,Selected=a.Characters[0]},false,default)){w.Commit();a=w.Proposed;}
            var before=await store.ReadAssetsAsync(a,default);
            var granted=LocalAssetsRules.PlanChange(a,before,[],[LocalGiftBoxRules.Grant(item,2,DateTimeOffset.UtcNow)],
                new(Coin:name=="fighter"?0x01020304-before.Coin:0));
            using(var w=await store.PrepareGameplayChangeAsync(a,before,a.Selected! with {Level=100},granted,default))w.Commit();
            await store.ReleaseOwnerAsync(a.OwnerGuid,default);
        }
        async Task<Client> Login(string name)
        {
            var client=new Client(new GameSession(8,new LocalAssetsExecutor(store,
                new LocalEntryExecutor(store,templates,guide:guide))){Account=name},channel);
            await client.Session.SubmitAsync(new LocalLoginCommand(channel==67?LocalChannelKind.Siroco:LocalChannelKind.Ozma));
            await client.Session.SubmitAsync(new LocalSelectCommand(0));
            await client.Session.SubmitAsync(new LocalTownSyncCommand());
            await client.Session.SubmitAsync(new LocalAssetsReadCommand());
            await client.Session.SubmitAsync(new LocalTownSyncCommand());
            Check.Equal(LocalEntryPhase.TownReady,client.Account.Phase);
            await LocalRaidModule.EnterDirectoryAsync(store,client.Context);
            return client;
        }
        async Task<LocalRaidAdmission> Read(Client client)
        {
            using var scope=LocalAccountContext.Use(client.Account.Account);
            return new(client.Account,await store.ReadAssetsAsync(client.Account,default));
        }
        async Task Disconnect(Client client)
        {
            var name=client.Account.Account;
            await LocalRaidModule.ExitDirectoryAsync(store,client.Session,true);
            client.Session.Cancel();
            using(LocalAccountContext.Use(name))await store.ReleaseOwnerAsync(client.Session.Id,default);
        }
        ushort seq=0;
        async Task Send(Client c,ushort op,byte[] body)
        {
            c.Frames.Clear();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,++seq,body);
            await routes[op].HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),c.Context,default);
        }
        await Seed("captain");await Seed("fighter");
        await using var a=await Login("captain");
        await using var b=await Login("fighter");
        Check.True(a.Actor!=b.Actor);
        await Send(b,659,[0,type]);Check.Bytes([1],b.Ack(659));
        await Send(a,656,[type,4,0,0,0,84,101,97,109,0,0,0,7]);
        uint key=BinaryPrimitives.ReadUInt32LittleEndian(a.Ack(656).AsSpan(1));
        Check.Equal(a.Raid.Key,key);
        Check.True(b.Frames.Any(f=>f.Opcode==577)&&b.Frames.Any(f=>f.Opcode==578&&f.Body[4]==2));
        Check.True(!b.Frames.Any(f=>f.Opcode==578&&f.Body[4]==3));
        // C662 普通团改名只允许团长提交，且至少要保留一种招募对象；频道内双方都收到新的 N577 与 N578。
        byte[] rename=[type,7,0,0,0,(byte)'R',(byte)'e',(byte)'n',(byte)'a',(byte)'m',(byte)'e',(byte)'d',3];
        a.Frames.Clear();b.Frames.Clear();
        await Send(b,662,rename);Check.Equal((byte)0,b.Ack(662)[0]);Check.Equal(0,a.Frames.Count);
        b.Frames.Clear();
        await Send(a,662,[..rename[..^1],0]);Check.Equal((byte)0,a.Ack(662)[0]);Check.Equal(0,b.Frames.Count);
        a.Frames.Clear();b.Frames.Clear();
        await Send(a,662,rename);Check.Bytes([1],a.Ack(662));
        foreach(var peer in new[]{a,b})
        {
            var list=peer.Frames.Last(f=>f.Opcode==577).Body;
            int at=list.AsSpan().IndexOf("Renamed"u8);Check.True(at>0);
            Check.Equal((byte)type,list[at+7]);Check.Equal((byte)3,list[at+22]);
            Check.True(peer.Frames.Any(f=>f.Opcode==578&&f.Body[4]==2&&f.Body.AsSpan().IndexOf("Renamed"u8)>0));
        }
        await Send(b,825,[0,0,0,0,0,0,0,0,0,3,0,0,0,4,0,0,0,..Encoding.ASCII.GetBytes("Team")]);
        Check.Equal(0u,BinaryPrimitives.ReadUInt32LittleEndian(b.Frames.Single(f=>f.Opcode==743).Body));
        await Send(b,825,[0,0,0,0,0,0,0,0,0,3,0,0,0,7,0,0,0,..Encoding.ASCII.GetBytes("Renamed")]);
        Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(b.Frames.Single(f=>f.Opcode==743).Body));
        await Send(b,825,[..new byte[9],1,0,0,0,0,0,0,0]);
        Check.Equal(key,BinaryPrimitives.ReadUInt32LittleEndian(b.Frames.Single(f=>f.Opcode==743).Body.AsSpan(12)));
        byte[] request=[1,channel,(byte)key,(byte)(key>>8),0,0,..new byte[7]];
        a.Frames.Clear();await Send(b,814,request);Check.Bytes([1],b.Ack(814));
        Check.True(a.Frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{2,745}));
        byte[] row=a.Frames.Single(f=>f.Opcode==745).Body;
        Check.Equal(78,row.Length);Check.Equal(0x01020304u,BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(6)));
        Check.Equal((byte)0,row[51]);
        var removal=(byte[])row.Clone();removal[51]=1;
        await Send(b,814,request);Check.Equal(1,a.Frames.Count(f=>f.Opcode==745));
        a.Frames.Clear();var withdraw=(byte[])request.Clone();withdraw[^1]=1;
        await Send(b,814,withdraw);Check.Bytes([1],b.Ack(814));
        Check.Bytes(removal,a.Frames.Single(f=>f.Opcode==745).Body);
        await Send(b,814,request);Check.Bytes(row,a.Frames.Last(f=>f.Opcode==745).Body);
        await Send(a,11,new PacketWriter().U16(b.Actor).U8(10).U32(0).Bytes());
        Check.Equal((byte)1,a.Ack(11)[0]);Check.Equal(a.Raid.Instance,b.Raid.Instance);
        Check.Bytes(removal,a.Frames.Single(f=>f.Opcode==745).Body);
        Check.True(b.Frames.Any(f=>f.Opcode==578&&f.Body[4]==3&&f.Body[8]==2));
        foreach(bool kicked in new[]{false,true})
        {
            a.Frames.Clear();b.Frames.Clear();
            await Send(kicked?a:b,657,BitConverter.GetBytes(b.Actor));
            Check.Bytes([1,kicked?(byte)1:(byte)0],b.Ack(657));
            Check.Bytes(LocalRaidPackets.Removed(key),b.Frames.Single(f=>f.Opcode==578&&f.Body[4]==1).Body);
            Check.True(!a.Frames.Any(f=>f.Opcode==578&&f.Body[4]==1));
            Check.Equal((byte)1,a.Frames.Single(f=>f.Opcode==578&&f.Body[4]==3).Body[8]);
            await Send(b,814,request);Check.Bytes([1],b.Ack(814));
            await Send(a,11,new PacketWriter().U16(b.Actor).U8(10).U32(0).Bytes());
            Check.Equal((byte)1,a.Ack(11)[0]);Check.Equal(a.Raid.Instance,b.Raid.Instance);
        }
        await Send(b,661,new PacketWriter().U32(0).U32(a.Actor).U32(2).Bytes());
        Check.Equal((byte)0,b.Ack(661)[0]);
        await Send(a,661,new PacketWriter().U32(0).U32(b.Actor).U32(2).Bytes());
        Check.Bytes([1],a.Ack(661));
        byte[] inspect=new PacketWriter().U8(2).U32(key).Bytes();
        await Send(b,1353,inspect);
        Check.True(b.Frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{2,1353}));
        var before=await Read(a);var second=await Read(b);
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>store.AdmitRaidAsync(a.Raid,
            [before,second with {Account=second.Account with {Epoch=second.Account.Epoch+1}}],default));
        Check.True(LocalItemRules.SameAssets(before.Assets,(await Read(a)).Assets));
        Check.True(LocalItemRules.SameAssets(second.Assets,(await Read(b)).Assets));
        b.Frames.Clear();await Send(a,658,[]);Check.Equal((byte)1,a.Ack(658)[0]);
        Check.True(a.Raid.Timer!=null&&a.Raid.Timer==b.Raid.Timer);
        Check.True(b.Frames.Any(f=>f.Opcode==581)&&b.Frames.Any(f=>f.Opcode==574));
        clock.Seconds=3;
        await LocalRaidModule.PulseAsync(a.Context,a.Raid,default);
        await LocalRaidModule.PulseAsync(b.Context,b.Raid,default);
        Check.True(a.Raid.Timer is {Running:true}&&b.Raid.Timer is {Running:true});
        a.Frames.Clear();await Send(b,1634,new byte[12]);
        Check.True(!a.Frames.Any(f=>f.Opcode==1786)&&!b.Frames.Any(f=>f.Opcode==1786));
        b.Frames.Clear();await Send(a,1634,new byte[12]);
        Check.True(a.Frames.Any(f=>f.Opcode==1786)&&b.Frames.Any(f=>f.Opcode==1786));
        a.Frames.Clear();await Send(b,1353,inspect);
        Check.True(b.Frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{2,1353,1786,578,571,621}));
        Check.Equal(0,a.Frames.Count);
        Check.Bytes([0],b.Frames.Single(f=>f.Opcode==571).Body);
        Check.Bytes([0],b.Frames.Single(f=>f.Opcode==621).Body);
        Check.Equal(1u,LocalRaid.Tickets(a.Raid,(await Read(a)).Assets,DateTimeOffset.UtcNow).Single().Count);
        Check.Equal(1u,LocalRaid.Tickets(b.Raid,(await Read(b)).Assets,DateTimeOffset.UtcNow).Single().Count);
        await Send(a,658,[]);Check.Equal((byte)0,a.Ack(658)[0]);
        await Disconnect(b);
        await using var again=await Login("fighter");
        Check.True(again.Frames.Any(f=>f.Opcode==823)&&again.Frames.Any(f=>f.Opcode==2034));
        await Send(again,660,BitConverter.GetBytes(key+1));Check.Equal((byte)0,again.Ack(660)[0]);
        await Send(again,660,BitConverter.GetBytes(key));Check.Bytes([1],again.Ack(660));
        Check.True(again.Frames.Any(f=>f.Opcode==1786));
        Check.Equal(a.Raid.Instance,again.Raid.Instance);Check.Equal(a.Raid.Timer,again.Raid.Timer);
        Check.Equal(1u,LocalRaid.Tickets(again.Raid,(await Read(again)).Assets,DateTimeOffset.UtcNow).Single().Count);
        var roster=again.Frames.Single(f=>f.Opcode==578&&f.Body[4]==3).Body;
        Check.Equal((byte)2,roster[8]);Check.Equal((byte)2,roster[9+70+"captain".Length+9+"fighter".Length]);
        // 团员先断线，团长再断线。团员先归队后可以查团并下令，原团长归队不夺回权限。
        await Disconnect(again);await Disconnect(a);
        await using var first=await Login("fighter");
        await Send(first,660,BitConverter.GetBytes(key));Check.Bytes([1],first.Ack(660));
        await Send(first,1353,inspect);Check.Equal((byte)1,first.Ack(1353)[0]);
        await Send(first,1634,new byte[12]);Check.True(first.Frames.Any(f=>f.Opcode==1786));
        await using var captain=await Login("captain");
        await Send(captain,660,BitConverter.GetBytes(key));Check.Bytes([1],captain.Ack(660));
        first.Frames.Clear();await Send(captain,1634,new byte[12]);
        Check.True(!first.Frames.Any(f=>f.Opcode==1786)&&!captain.Frames.Any(f=>f.Opcode==1786));
        await Send(first,1634,new byte[12]);
        Check.True(first.Frames.Any(f=>f.Opcode==1786)&&captain.Frames.Any(f=>f.Opcode==1786));
        await Disconnect(first);
        await using var late=await Login("fighter");
        Check.True(late.Frames.Any(f=>f.Opcode==2034));
        clock.Seconds+=300;
        await Send(late,660,BitConverter.GetBytes(key));Check.Equal((byte)0,late.Ack(660)[0]);
        await Send(late,656,[type,3,0,0,0,78,101,119,0,0,0,7]);
        Check.Equal((byte)1,late.Ack(656)[0]);Check.True(late.Raid.Key!=key);
        await Send(late,1353,inspect);
        Check.True(late.Frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{2,1353}));
        uint lastKey=late.Raid.Key;
        await Send(late,657,BitConverter.GetBytes(late.Actor));Check.Bytes([1,0],late.Ack(657));
        Check.Bytes(LocalRaidPackets.Removed(lastKey),late.Frames.Single(f=>f.Opcode==578).Body);
        await Send(late,13,new byte[4]);Check.Bytes([1],late.Ack(13));
        Check.True(late.Frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{13,577,579}));
        await Send(late,13,new byte[4]);Check.Equal(1,late.Frames.Count);
        await Send(late,656,[type,3,0,0,0,78,101,119,0,0,0,7]);
        await Send(late,657,BitConverter.GetBytes(late.Actor));Check.Bytes([1,0],late.Ack(657));
        clock.Seconds+=5;
        await Send(late,13,new byte[4]);Check.Bytes([1],late.Ack(13));Check.Equal(1,late.Frames.Count);
        await LocalRaidModule.ExitDirectoryAsync(store,late.Session,false);
        await LocalRaidModule.ExitDirectoryAsync(store,captain.Session,false);
    }
}
