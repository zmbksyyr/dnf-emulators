using System.Buffers.Binary;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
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
        yield return ("Raid directory per-character daily clear and Saturday weekly reset across ordinary and guide",ClearPeriods);
        yield return ("Classic raid CH45 two accounts admission and reconnect",()=>Recruit(45));
        yield return ("Classic raid CH50 two accounts admission and reconnect",()=>Recruit(50));
        yield return ("Raid directory Siroco two accounts, application, admission and reconnect",()=>Recruit(67));
        yield return ("Raid directory Ozma two accounts, application, admission and reconnect",()=>Recruit(76));
    }
    private static Task ClearPeriods()
    {
        var saturday=new DateTimeOffset(2026,12,19,6,0,0,TimeSpan.FromHours(8));
        var sunday=saturday.AddDays(1);
        var thursday=saturday.AddDays(5);
        var next=saturday.AddDays(7);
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
            Check.Equal(Day(saturday),Day(saturday.ToUniversalTime()));
            Check.True(Day(sunday.AddTicks(-1))!=Day(sunday));
            Check.True(Week(saturday.AddTicks(-1),1)!=Week(saturday,1));
            Check.Equal(Week(saturday,1),Week(saturday.ToUniversalTime(),1));
            Check.Equal((siroco?"siroco":"ozma-normal")+":week:20261217:1",Week(saturday,1));
            Check.Equal(Week(saturday,1),Week(thursday,1));
            Remember(Week(saturday,1)+":first");
            Check.True(Allowed(false,saturday)&&Allowed(true,saturday));
            Remember(Day(saturday));Remember(Week(saturday,1));
            Check.True(!Allowed(false,sunday.AddTicks(-1))&&!Allowed(true,sunday.AddTicks(-1)));
            Check.True(Allowed(true,sunday)&&Allowed(false,sunday));
            Remember(Day(sunday));Remember(Week(sunday,2));
            Check.True(!Allowed(false,thursday)&&!Allowed(true,next.AddTicks(-1)));
            Check.True(Allowed(true,next)&&Allowed(false,next));
            string id=siroco?"raid:siroco":"raid:ozma";
            var quota=LocalEntryQuotas.Read(bag,thursday).Single(row=>row.Key==id);
            Check.True(quota.WeeklyUsed==2&&quota.ResetCycle.Contains("周六"));
            Check.True(LocalEntryQuotas.Read(bag,next).Single(row=>row.Key==id).Empty);
            var previous=Week(saturday.AddTicks(-1),2);
            Remember(previous);
            bag=LocalEntryQuotas.Reset(bag,[id],thursday);
            Check.True(Allowed(true,thursday)&&bag.Receipts.ContainsKey(previous));
            Check.True(!bag.Receipts.ContainsKey(Week(saturday,1)+":first"));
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
        byte type=channel switch {45=>2,50=>3,67=>6,_=>(byte)7};
        var kind=channel switch {45=>LocalChannelKind.Fiendwar,50=>LocalChannelKind.Prey,67=>LocalChannelKind.Siroco,_=>LocalChannelKind.Ozma};
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),
            Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var clock=new RaidClock();
        var catalog=new LocalDungeonCatalog(resources,itemTemplates:new LocalPvfItemTemplates(resources));
        var guide=new LocalOzmaGuide(catalog,new([]),clock);
        var store=new SqliteStateStore(Path.Combine(Program.Work,$"raid-directory-{Guid.NewGuid():N}.sqlite"));
        await store.InitializeLocalEntryAsync(default);
        using var entry=new LocalEntryModule(store,[],()=>10019);
        var baseRoutes=LocalRaidModule.Routes().Concat(entry.Routes().Where(r=>r.Key.Opcode==13));
        var routes=LocalRaidModule.Multiplayer(baseRoutes,store,clock).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        uint ticket=channel switch {45=>10306760u,50=>10308560u,67=>LocalSirocoRun.NormalTicket,_=>LocalOzmaGuide.Ticket};
        var templates=new LocalEntryTests.SyntheticTemplates();
        async Task Seed(string name,uint ticketId)
        {
            string path=resources.ReadCommerceIndex("stackable").Entries[ticketId];
            var item=LocalPvfGiftItemTemplates.Parse(ticketId,false,resources.ReadText(path,1048576),resources.Probe(path).Sha256);
            using var scope=LocalAccountContext.Use(name);
            LocalAccountSnapshot a;
            using(var w=await store.PrepareLoginAsync(Guid.NewGuid(),default)){w.Commit();a=w.Proposed;}
            using(var w=await store.PrepareSaveAsync(a,a with {Phase=LocalEntryPhase.CharacterList},false,default)){w.Commit();a=w.Proposed;}
            var source=templates.Get(0)!;
            var template=source with {Stats=new(source.Stats.Values.SetItem("inventory_limit",100000)),
                Gameplay=new([new(12,1,0)],new(0,13,0,0,144,156,LocalProgressionRules.DayKey(DateTimeOffset.UtcNow),100,80),LocalQuestState.Empty,true)};
            if(channel is 45 or 50)template=template with {Gameplay=template.Gameplay with
                {Quests=LocalQuestState.Empty with {Cleared=LocalQuestState.Empty.Cleared.Add(channel==45?(ushort)8672:(ushort)8935,1)}}};
            using(var w=await store.PrepareCreateAsync(a,name,template,1,default)){w.Commit();a=w.Proposed;}
            using(var w=await store.PrepareSaveAsync(a,a with {Phase=LocalEntryPhase.TownReady,Selected=a.Characters[0]},false,default)){w.Commit();a=w.Proposed;}
            var before=await store.ReadAssetsAsync(a,default);
            var granted=LocalAssetsRules.PlanChange(a,before,[],[LocalGiftBoxRules.Grant(item,2,DateTimeOffset.UtcNow)],
                new(Coin:name=="fighter"?0x01020304-before.Coin:0));
            using(var w=await store.PrepareGameplayChangeAsync(a,before,a.Selected! with {Level=100},granted,default))w.Commit();
            await store.ReleaseOwnerAsync(a.OwnerGuid,default);
        }
        async Task<Client> Login(string name,int? destination=null)
        {
            var client=new Client(new GameSession(8,new LocalAssetsExecutor(store,
                new LocalEntryExecutor(store,templates,guide:guide))){Account=name},destination??channel);
            await client.Session.SubmitAsync(new LocalLoginCommand(kind));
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
        await Seed("captain",ticket);await Seed("fighter",ticket);
        await using var a=await Login("captain");
        await using var b=await Login("fighter");
        Check.True(a.Actor!=b.Actor);
        async Task Query(Client client,byte mode,byte[] costs)
        {
            await Send(client,650,[mode]);
            Check.True(client.Frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{585,1434,1448,1449,1615,650}));
            Check.Bytes(costs,client.Frames[0].Body);
            Check.Bytes([1],client.Ack(650));
            await Send(client,650,[]);
            Check.Equal(1,client.Frames.Count);
            Check.Bytes([0,2,0],client.Ack(650));
        }
        foreach(byte mode in new byte[]{0,1})await Query(a,mode,[0,0,0,0]);
        if(channel==67)
        {
            // 0426：在 67 建引导团，未公开招募，团号仍带真实频道。
            await Seed("guide",LocalSirocoRun.GuideTicket);
            await using var solo=await Login("guide");
            a.Frames.Clear();
            await Send(solo,656,[6,5,0,0,0,.."sir03"u8.ToArray(),1,0,0,7]);
            Check.Equal((byte)1,solo.Ack(656)[0]);
            Check.True(solo.Raid is {Channel:67,ValidSiroco:true,Siroco.Single:true});
            await Query(solo,0,LocalRaidPackets.EntryCosts([(solo.Actor,2)]));
            await Send(solo,658,[]);
            Check.Bytes(LocalRaidPackets.StartAccepted(),solo.Ack(658));
            Check.True(solo.Raid.Timer!=null);
            Check.Equal(0,a.Frames.Count);
            await LocalRaidModule.ExitDirectoryAsync(store,solo.Session,false);
        }
        await Send(b,659,[0,type]);Check.Bytes([1],b.Ack(659));
        await Send(a,656,[type,4,0,0,0,84,101,97,109,0,0,0,7]);
        uint key=BinaryPrimitives.ReadUInt32LittleEndian(a.Ack(656).AsSpan(1));
        Check.Equal(a.Raid.Key,key);
        Check.True(b.Frames.Any(f=>f.Opcode==577)&&b.Frames.Any(f=>f.Opcode==578&&f.Body[4]==2));
        Check.True(!b.Frames.Any(f=>f.Opcode==578&&f.Body[4]==3));
        await Query(a,1,LocalRaidPackets.EntryCosts([(a.Actor,2)]));
        await Send(a,656,[type,3,0,0,0,78,101,119,0,0,0,7]);
        Check.Bytes([0,41,0],a.Ack(656));
        Check.Equal(key,a.Raid.Key);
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
        Check.True(b.Frames.Any(f=>f.Opcode==581)&&b.Frames.Any(f=>f.Opcode==(channel==45?1511:574)));
        clock.Seconds=channel==50?15:3;
        await LocalRaidModule.PulseAsync(a.Context,a.Raid,default);
        await LocalRaidModule.PulseAsync(b.Context,b.Raid,default);
        Check.True(a.Raid.Timer is {Running:true}&&b.Raid.Timer is {Running:true});
        await CheckSquadEntry(a,b,store,catalog,channel);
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
        if(channel==45)
        {
            // 普通漩涡单人扣票走独立路径。首战之前就要能从库里读回本团和原票。
            await Seed("walker",ticket);
            await using var walker=await Login("walker");
            await Send(walker,656,[type,4,0,0,0,.."walk"u8.ToArray(),0,0,0,7]);
            await Send(walker,658,[]);
            Check.Bytes(LocalRaidPackets.StartAccepted(),walker.Ack(658));
            clock.Seconds+=3;
            await LocalRaidModule.PulseAsync(walker.Context,walker.Raid,default);
            var saved=(await store.ReadRaidProgressAsync(default)).Single(row=>row.Key==walker.Raid.Key);
            var restored=LocalRaidModule.DeserializeProgress(saved.Document,clock)!.Value;
            Check.Equal(walker.Raid.Instance,restored.State.Instance);
            Check.Equal(walker.Actor,restored.Seats.Single().Actor.Actor);
            Check.True(restored.State is {Timer.Running:true,PaidGuideTicket:{Count:1,Detail.IsDefault:false,Raw119.Length:119}});
            Check.Equal(ticket,restored.State.PaidGuideTicket!.Template.TemplateId);
            await Disconnect(walker);
        }
        if(channel!=76)return;
        // 0325 → 0330 → 0424：营地换线仍是同一个已扣票的引导团，不延长一小时计时。
        await Seed("guide",LocalOzmaGuide.GuideTicket);
        await using var original=await Login("guide",78);
        await Send(original,656,[7,6,0,0,0,.."raid01"u8.ToArray(),1,0,0,7]);
        await Send(original,658,[]);
        clock.Seconds+=3;
        await LocalRaidModule.PulseAsync(original.Context,original.Raid,default);
        var camp=original.Raid;
        Check.True(camp is {ValidOzma:true,Guide.Normal:false,Timer.Running:true,PaidGuideTicket:not null});
        await Disconnect(original);
        clock.Seconds+=305;
        await using var other=await Login("fighter");
        Check.Equal(0u,other.Raid.Key);
        await Disconnect(other);
        await using var resumed=await Login("guide",76);
        Check.Equal(camp.Instance,resumed.Raid.Instance);
        Check.Equal((camp.Key&0xff00ffffu)|(76u<<16),resumed.Raid.Key);
        await Send(resumed,656,[7,6,0,0,0,.."ozma02"u8.ToArray(),1,0,0,7]);
        Check.Bytes([0,41,0],resumed.Ack(656));
        await Send(resumed,650,[0]);
        Check.Bytes(LocalRaidPackets.CurrentGuideBinding(false,"guide"),resumed.Frames.Single(f=>f.Opcode==1615).Body);
        await Send(resumed,658,[]);
        Check.True(resumed.Frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{658,578,583,570,572,584,574,2066}));
        Check.Equal(resumed.Raid.Key,BitConverter.ToUInt32(resumed.Frames[1].Body));
        Check.Equal(3295,BitConverter.ToInt32(resumed.Frames[5].Body,1));
        Check.Equal(camp.Timer!.StartedAt,resumed.Raid.Timer!.StartedAt);
        Check.Equal(1u,LocalRaid.Tickets(resumed.Raid,(await Read(resumed)).Assets,clock.GetUtcNow()).Single().Count);
        await Disconnect(resumed);
        await using var back=await Login("guide",78);
        Check.Equal(camp.Key,back.Raid.Key);
        Check.Equal(camp.Instance,back.Raid.Instance);
        await Disconnect(back);
        clock.Seconds+=LocalRaidTimer.Duration;
        await using var expired=await Login("guide",76);
        Check.Equal(0u,expired.Raid.Key);
        await Disconnect(expired);
    }

    private static async Task CheckSquadEntry(Client leader,Client mate,SqliteStateStore store,LocalDungeonCatalog catalog,byte channel)
    {
        await using var world=new LocalPartyWorld(new(){EnableUdp=false},new(),NullLogger.Instance);
        foreach(var client in new[]{leader,mate})
        {
            var view=LocalEntryModule.View(client.Account.Selected!);
            await world.RegisterAsync(client.Session,(_,_)=>ValueTask.CompletedTask,null,channel,client.Account.Account,client.Actor,default);
            await world.EnterTownAsync(client.Session,view,LocalEntryPackets.Mode0(view),default);
        }
        await world.SyncRaidSquadsAsync(leader.Raid.Key,new Dictionary<byte,IReadOnlyList<GameSession>>{[1]=[leader.Session,mate.Session]},default);
        var entry=await world.DungeonEntryPartyAsync(leader.Session,default);
        var crew=entry.Squad??throw new InvalidDataException("The paid raid squad is not visible in the party world");
        Check.True(entry.Role==PartyDungeonRole.Leader&&entry.Count==2&&crew.Leader==leader.Actor);
        Check.True((await world.DungeonEntryPartyAsync(mate.Session,default)).Squad is null);
        var nav=new LocalDungeonExecutor(store,LocalTownResourceTests.ConnectionRoutes(),catalog,new FoundationExecutor());
        // 目录使用测试时钟，进图执行器读取系统单调时钟。仅替换计时起点，保留双方开战后的真实扣票状态。
        var timer=new LocalRaidTimer(TimeProvider.System.GetTimestamp(),1,0);
        async Task<LocalDungeonState> Step(Client client,SessionCommand command,LocalDungeonStatus expected,LocalDungeonState? run=null)
        {
            using var scope=LocalAccountContext.Use(client.Account.Account);
            var snapshot=client.Session.Snapshot;
            var modules=snapshot.Modules!.SetItem(typeof(LocalRaidState),client.Raid with {Timer=timer});
            if(run is not null)modules=modules.SetItem(typeof(LocalDungeonState),run);
            var context=new CommandContext(client.Session.Id,snapshot with {Modules=modules});
            var outcome=(LocalDungeonOutcome)(await nav.ExecuteAsync(command,context,default)).Outcome!;
            Check.True(outcome.Result==expected,$"CH{channel} {command.GetType().Name} {outcome.Result} {outcome.Reason}");
            return outcome.Run;
        }
        uint id=leader.Raid.Available(0).First();
        var selector=await Step(leader,new LocalDungeonSelectCommand(id),LocalDungeonStatus.SelectorOpened);
        var enter=new LocalDungeonEnterCommand(id,true,0){PartySize=2,Difficulty=channel==67?(byte)2:(byte)0};
        await Step(leader,enter,LocalDungeonStatus.Rejected,selector);
        await Step(leader,enter with {RaidSquad=crew with {Instance=Guid.NewGuid()}},LocalDungeonStatus.Rejected,selector);
        var started=await Step(leader,enter with {RaidSquad=crew},LocalDungeonStatus.EntryStarted,selector);
        var follow=new LocalDungeonFollowCommand(started,2,crew.Members);
        await Step(mate,follow with {PartyActors=crew.Members.Remove(mate.Actor)},LocalDungeonStatus.Rejected);
        var joined=await Step(mate,follow,LocalDungeonStatus.EntryStarted);
        Check.True(joined.CharacterId==mate.Actor&&joined.RunId==started.RunId&&joined.Seed==started.Seed
            &&joined.ActorFirst==started.ActorFirst&&joined.PartyActors.SetEquals(crew.Members));
        if(channel==67)Check.True(started.Definition!.PartyLimit==4&&catalog.SirocoDungeon(id)!.PartyLimit==1);
    }
}
