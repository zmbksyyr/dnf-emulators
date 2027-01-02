using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class WeeklyMissionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("WeeklyMission EV2615 goals, points cap, Thursday reset and three-character limit",Rules);
        yield return("WeeklyMission EV2615 clear facts carry one dungeon per run",Facts);
        yield return("EV387 C46 committed bonus, replay, N1761 threshold, weekly reset and signed hold",PeriodPush);
        yield return("EV387 Thursday cutover separates online and dungeon time from cumulative claims",PeriodRollover);
        yield return("Return dungeon real settlement ten clears separate from attendance welcome and tier claim",ReturnDungeon);
        yield return("WeeklyMission EV2615 C1917 length selection leaves fate C1919 untouched",Lengths);
        yield return("WeeklyMission EV2615 N2110 fixed layout",Layout);
        yield return("WeeklyMission EV2615 progress, mailed reward, duplicate claim and next week",Flow);
        yield return("WeeklyMission EV2615 damaged document and full mailbox keep the save unchanged",Failures);
        yield return("WeeklyMission EV2615 refresh follows dungeon exit only when the state changed",Refresh);
        yield return("WeeklyMission EV2615 online Thursday rollover, free card and stale claim",OnlineRefresh);
        yield return("Weekly semi-raid channel counters refresh once at day and week boundaries",EntryRefresh);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("WeeklyMission EV2615 tables and reward mails match the PVF event",Resources);
    }
    private const byte Clear=LocalActivityFacts.DungeonClear;
    private static DateTimeOffset At(int day,int hour=12,int minute=0)=>new(2026,12,day,hour,minute,0,TimeSpan.FromHours(8));
    private static int P(LocalWeeklyMissionState state,int id)=>state.Progress.GetValueOrDefault(id);

    private static async Task Rules()
    {
        await using var f=await ActivityFixture.New("weekly-rules",(_,inner,_)=>inner);
        var actor=f.Account.Selected!;
        LocalCharacter Actor(int id)=>actor with {Id=(ushort)id,Name="角色"+id};
        var state=LocalWeeklyMissionRules.Visit(new(),At(18));
        Check.Equal((20261217L,20261218L,1),(state.Week,state.LoginDay,P(state,8)));
        // 06:00 换日，一天只计一次，三次封顶。
        Check.Equal(1,P(LocalWeeklyMissionRules.Visit(state,At(19,5,59)),8));
        foreach(int day in new[]{19,19,20,21})state=LocalWeeklyMissionRules.Visit(state,At(day,6));
        Check.Equal((3,20),(P(state,8),LocalWeeklyMissionRules.Points(state)));
        Check.Throws<InvalidDataException>(()=>LocalWeeklyMissionPlan.Create(state,Actor(1),1));
        foreach(int bad in new[]{-1,5})Check.Throws<InvalidDataException>(()=>LocalWeeklyMissionPlan.Create(state,Actor(1),bad));

        (LocalActivityFact Fact,int Mission)[] counted=
        [
            (new(7,1,100000179),1),(new(Clear,1,100002663),2),(new(Clear,1,5416),2),(new(20),3),(new(5),4),(new(Clear,1,100000214),5),
            (new(Clear,1,400000187),6),(new(Clear,1,400000839),6),(new(Clear,1,9739),7),(new(Clear,1,100000639),7)
        ];
        foreach(var (fact,mission) in counted)
        {
            Check.True(LocalWeeklyMissionRules.Counts(fact));
            var changed=LocalWeeklyMissionRules.Apply(new(),[fact]).Progress;
            Check.True(changed.Count==1&&changed[mission]==1,fact.ToString());
        }
        foreach(var fact in new LocalActivityFact[]{new(7,1,1),new(Clear,1,100000151),new(Clear,1,9738),new(Clear,1,100000640),new(18,1,100000214),
            new(24),new(0),new(1)})Check.True(!LocalWeeklyMissionRules.Counts(fact),fact.ToString());

        state=LocalWeeklyMissionRules.Apply(state,[new(20,2),new(Clear,99,100000214)]);
        Check.Equal((10,80),(P(state,5),LocalWeeklyMissionRules.Points(state)));
        state=LocalWeeklyMissionRules.Apply(state,[new(Clear,1,9749)]);
        Check.Equal(100,LocalWeeklyMissionRules.Points(state));

        for(int id=1;id<=3;id++)state=LocalWeeklyMissionPlan.Create(state,Actor(id),id).After;
        Check.Throws<InvalidDataException>(()=>LocalWeeklyMissionPlan.Create(state,Actor(4),0));
        Check.Throws<InvalidDataException>(()=>LocalWeeklyMissionPlan.Create(state,Actor(2),2));
        state=LocalWeeklyMissionPlan.Create(state,Actor(2),4).After;
        Check.True(state.Claimers.Select(row=>(int)row.Grades).SequenceEqual([2,20,8]));
        // 周四 06:00 前不清空；清空后第四个角色可以领取。时钟倒退不重置。
        Check.Equal(3,LocalWeeklyMissionRules.Visit(state,At(24,5,59)).Claimers.Length);
        var next=LocalWeeklyMissionRules.Visit(state,At(24,6));
        Check.Equal((20261224L,0,1),(next.Week,next.Claimers.Length,next.Progress.Count));Check.Equal(1,P(next,8));
        Check.Equal(next,LocalWeeklyMissionRules.Visit(next,At(22)));
    }

    private static async Task Facts()
    {
        await using var f=await ActivityFixture.New("weekly-facts",(_,inner,_)=>inner);
        LocalActivityFact[] Collect(params (string Key,object Input,object Result)[] rows)
            =>[..LocalActivityFacts.Collect(f.Account,f.Assets,f.Account.Selected!,With(f.Assets,rows),null,null)
                .Where(fact=>fact.Type is Clear or 7)];
        Check.True(Collect(("dungeon-death:a",new{Dungeon=100000214u},new{DungeonCleared=false}),
            ("dungeon-death:b",new{Dungeon=100000214u},new{DungeonCleared=true}),
            ("dungeon-settlement:v1:a:result",new{Dungeon=100000214u},new{})).SequenceEqual([new(Clear,1,100000214)]));
        // 洞察之眼只认结算，不和终图击杀重复。
        Check.True(Collect(("dungeon-death:a",new{Dungeon=100002669u},new{DungeonCleared=true})).Length==0);
        Check.True(Collect(("dungeon-settlement:v1:a:result",new{Dungeon=100002669u},new{})).SequenceEqual([new(Clear,1,100002669)]));
        Check.True(Collect((LocalDungeonSpecialRewardRules.Key(20261222,2,100000180),new{},new{})).SequenceEqual([new(7,1,100000179)]));
        foreach(uint dungeon in new uint[]{5356,5003,291100339,291100364,291100397})
        {
            var run=new LocalClassicRaidRun(dungeon>10000,true);
            var input=new{Dungeon=dungeon};
            var key=LocalClassicRewards.Key(Guid.NewGuid());
            foreach(bool finished in new[]{false,true})
            {
                var result=new{Finished=finished};
                var after=With(f.Assets,(key,input,result),(LocalClassicRewards.Daily(run,At(22)),input,result),
                    (LocalClassicRewards.Weekly(run,At(22),1),input,result));
                var facts=LocalActivityFacts.Collect(f.Account,f.Assets,f.Account.Selected!,after,null,null);
                Check.Equal(finished?1:0,facts.Count(x=>x.Type==20));
                Check.Equal(finished?1:0,P(LocalWeeklyMissionRules.Apply(new(),facts),3));
                Check.True(LocalActivityFacts.Collect(f.Account,after,f.Account.Selected!,after,null,null).IsEmpty);
            }
        }
    }
    private sealed class RecommendedCatalog:ILocalActivityCatalog
    {
        public bool Recommended(uint dungeon,byte level)=>dungeon==100000151;
        public int? Rarity(uint template)=>null;
    }
    private sealed class NoMileage:ILocalMileageCatalog
    {
        public LocalMileageOffer? Find(uint sku)=>null;
        public uint BagAmount(uint templateId)=>0;
    }
    private sealed class PeriodEcho:IFrameHandler
    {
        public string Status="LocalDungeonSettlementCompleted";
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult(packet.Opcode==1715?"LocalPing":Status));
    }
    private static async Task PeriodPush()
    {
        await using var f=await ActivityFixture.New("period-push",(store,inner,clock)=>
            new LocalPeriodConnectionExecutor(store,store,new ActivityFixture.Templates(_=>false),inner,clock.GetUtcNow));
        f.Store.BindActivityCatalog(new RecommendedCatalog());
        var echo=new PeriodEcho();
        KeyValuePair<RouteKey,IFrameHandler> Inner(ushort opcode)=>new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),echo);
        var routes=LocalPeriodConnectionModule.Routes([Inner(46),Inner(1715)],f.Time).ToDictionary(x=>x.Key.Opcode,x=>x.Value);
        async Task Send(ushort op,int? seconds=null,uint mask=0,string request="8301000001000000")
        {
            f.Frames.Clear();
            await routes[op].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,op,17,false,
                op==680?Convert.FromHexString(request):[],[]),f.Context,default);
            if(seconds==null){Check.Equal(0,f.Frames.Count);return;}
            Check.True(f.Frames.Select(p=>p.Opcode).SequenceEqual(op==680?new ushort[]{680,1761}:new ushort[]{1761}));
            var frame=f.Frames[^1];
            Check.Equal(24,frame.Body.Length);
            Check.Equal(mask,BinaryPrimitives.ReadUInt32LittleEndian(frame.Body));
            Check.Equal(seconds.Value,BinaryPrimitives.ReadInt32LittleEndian(frame.Body.AsSpan(5)));
        }
        await Send(680,0);
        await Play(f,("dungeon-settlement:v1:unrelated:result",new{Dungeon=100u},new{}));
        await Send(46);
        await Play(f,("dungeon-settlement:v1:proper:result",new{Dungeon=100000151u},new{}));
        await Send(46,60);
        await Send(46);
        echo.Status="LocalDungeonSettlementResultReplay";await Send(46);
        echo.Status="LocalDungeonSettlementCompleted";
        f.Time.Now=f.Time.Now.AddSeconds(5339);
        await Send(1715);
        f.Time.Now=f.Time.Now.AddSeconds(1);
        await Send(1715,5400,2);await Send(1715);
        var before=f.Document("period_connection");
        await Play(f,("dungeon-settlement:v1:capped:result",new{Dungeon=100000151u},new{}));
        Check.Equal(before,f.Document("period_connection"));await Send(46);
        f.Time.Now=At(24,6);
        await Send(1715,0);await Send(1715);
        f.Time.Now=f.Time.Now.AddSeconds(5399);
        await Play(f,("dungeon-settlement:v1:last-second:result",new{Dungeon=100000151u},new{}));
        await Send(46,5400,2);
        await Send(680,0,2,"83010000020000000100000000000000");
        before=f.Document("period_connection");
        await Play(f,("dungeon-settlement:v1:signed:result",new{Dungeon=100000151u},new{}));
        Check.Equal(before,f.Document("period_connection"));await Send(46);
        f.Time.Now=At(31,6);
        await Send(1715,0,2);
    }

    private static async Task PeriodRollover()
    {
        await using var f=await ActivityFixture.New("period-rollover",(_,inner,_)=>inner);
        f.Store.BindActivityCatalog(new RecommendedCatalog());
        f.Time.Now=At(24,5,59).AddSeconds(50);
        var doc=JsonNode.Parse(f.Document("period_connection")!)!.AsObject();
        doc["OnlineSeconds"]=5399;
        doc["SignedCount"]=2;
        doc["ReachedMask"]=7;
        doc["ClaimedMask"]=2;
        doc["ObservedAt"]=789;
        doc["S9Online"]!["From"]=f.Time.GetTimestamp();
        f.Write("period_connection",doc.ToJsonString());
        Task<LocalPeriodConnectionState> Read()=>f.Store.ReadPeriodConnectionAsync(f.Account,default);
        Check.Equal(5399L,(await Read()).OnlineSeconds);
        f.Time.Now=f.Time.Now.AddSeconds(20);
        var projected=await Read();
        Check.Equal(10L,projected.OnlineSeconds);
        Check.Equal(3u,projected.ReachedMask);
        Check.True(!LocalPeriodConnectionRules.CanSign(projected));
        await Play(f,("dungeon-settlement:v1:week-cross:result",new{Dungeon=100000151u},new{}));
        var added=await Read();
        Check.Equal(70L,added.OnlineSeconds);
        Check.Equal(2u,added.SignedCount);Check.Equal(2u,added.ClaimedMask);Check.Equal(789L,added.ObservedAt);
        f.Time.Now=f.Time.Now.AddSeconds(2);
        Check.Equal(72L,(await Read()).OnlineSeconds);
        using(var exit=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default))
        {
            exit.Commit();
            f.Time.Now=f.Time.Now.AddMinutes(5);
            using var enter=await f.Store.PrepareSaveAsync(exit.Proposed,exit.Proposed with
                {Selected=exit.Proposed.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default);
            enter.Commit();await f.Reseed(enter.Proposed);
            Check.Equal(72L,(await Read()).OnlineSeconds);
        }
        Check.Equal(72L,JsonNode.Parse(f.Document("period_connection")!)!["OnlineSeconds"]!.GetValue<long>());
    }

    private static async Task ReturnDungeon()
    {
        var rewards=Enumerable.Range(490023294,14).Select(n=>(uint)n).ToImmutableArray();
        await using var f=await ActivityFixture.New("return-dungeon",(store,inner,clock)=>
            new LocalSupportExecutor(store,store,new ActivityFixture.Templates(_=>false),new LocalMileageExecutor(store,new NoMileage(),_=>null,_=>null,inner),clock.GetUtcNow,
                attendance:[490023280],dungeonRewards:rewards));
        f.Store.BindActivityCatalog(new RecommendedCatalog());
        int contribution=80;
        f.Store.BindGuildContribution((_,_)=>contribution);
        var now=f.Time.Now;
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={f.Path};Pooling=False"))
        {
            db.Open();
            using var seed=db.CreateCommand();
            seed.CommandText="INSERT OR REPLACE INTO native_account_doc(account_id,domain,payload,updated_utc) SELECT native_id,'return_system',@doc,'now' FROM s9a1_accounts";
            seed.Parameters.AddWithValue("@doc",JsonSerializer.Serialize(new{UserType=1,StartedAtUtc=now.AddDays(-1).ToUnixTimeSeconds(),
                ExpiresAtUtc=now.AddDays(1).ToUnixTimeSeconds(),Extra=new{EventDungeonPlayClears=9,EventAttendanceDays=1,EventAttendanceDayKey=20261222}}));
            seed.ExecuteNonQuery();
        }
        async Task Click(byte action,bool success)
        {
            byte[] body=new byte[32];body[13]=action;
            f.Frames.Clear();
            await LocalSupportGiftModule.ClaimAttendance(new(TransportKind.Game,PacketDirection.ClientToServer,1,1759,42,false,body,[]),f.Context,default);
            Check.Equal(success?(byte)1:(byte)0,f.Frames[0].Body[0]);
        }
        await Click(4,false);
        await Play(f,("dungeon-settlement:v1:unrelated:result",new{Dungeon=10u},new{}));
        await Click(4,false);
        Check.Equal(0L,(await f.Store.ReadPeriodConnectionAsync(f.Account,default)).OnlineSeconds);
        await Play(f,("dungeon-settlement:v1:recommended:result",new{Dungeon=100000151u},new{}));
        Check.Equal(60L,(await f.Store.ReadPeriodConnectionAsync(f.Account,default)).OnlineSeconds);
        var counters=await f.Store.ReadMileageProgressAsync(f.Account,default);
        Check.Equal(80,counters[7]);
        Check.Equal(1,counters[2]);
        var mileage=LocalNativeGapModule.Routes([],f.Store).Single(p=>p.Key.Opcode==1911).Value;
        var query=new byte[21];query[13]=3;
        f.Frames.Clear();
        await mileage.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1911,1,false,query,[]),f.Context,default);
        Check.True(f.Frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1911,413,2091}));
        Check.Equal(1,BinaryPrimitives.ReadInt32LittleEndian(f.Frames[2].Body.AsSpan(36)));
        Check.True((await f.Store.ReadMileageProgressAsync(f.Account,default)).SequenceEqual(counters));
        contribution=175;await Play(f,("dungeon-settlement:v1:guild:result",new{Dungeon=10u},new{}));
        Check.Equal(175,(await f.Store.ReadMileageProgressAsync(f.Account,default))[7]);
        contribution=600;Check.Equal(500,(await f.Store.ReadMileageProgressAsync(f.Account,default))[7]);
        async Task Claim(int action,int argument,uint result)
        {
            var body=new byte[21];
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13),action);BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(17),argument);
            f.Frames.Clear();
            await mileage.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1911,2,false,body,[]),f.Context,default);
            Check.Equal(13,f.Frames[0].Body.Length);
            Check.Equal(result,BinaryPrimitives.ReadUInt32LittleEndian(f.Frames[0].Body.AsSpan(1)));
        }
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={f.Path};Pooling=False"))
        {
            db.Open();
            using var seed=db.CreateCommand();
            seed.CommandText="UPDATE native_account_doc SET payload=json_set(payload,'$.S9Progress',json('[0,0,0,10800,0,0,5000000,500,0,2]')) WHERE domain='mileage_mission'";
            Check.Equal(1,seed.ExecuteNonQuery());
        }
        long points=f.Assets.Mileage;
        await Claim(1,0,1);
        await Claim(0,1,1);await Claim(0,4,0);await Claim(0,4,1);await Claim(0,10,0);await Claim(0,11,1);
        Check.Equal(points,f.Assets.Mileage);
        await Claim(1,0,0);
        Check.True(f.Frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1911,524,413,2091}));
        Check.Equal(points+50,f.Assets.Mileage);
        var view=f.Frames[3].Body;
        Check.Equal(200,BinaryPrimitives.ReadInt32LittleEndian(view));
        Check.True(view.AsSpan(4,4).SequenceEqual(new byte[]{1,0,0,0}));
        Check.Equal(1,(int)view[16+12*3]);Check.Equal(1,(int)view[16+12*9]);Check.Equal(0,(int)view[16+12*7]);
        await Claim(1,0,1);await Claim(1,1,1);await Claim(1,4,1);
        // 第七项获得 500 万经验，增加 100 任务点。重复点击不得重复加点或改动 M 钱包。
        await Claim(0,7,0);await Claim(0,7,1);
        Check.Equal(300,BinaryPrimitives.ReadInt32LittleEndian(f.Frames[^1].Body));
        Check.Equal(1,BinaryPrimitives.ReadInt32LittleEndian(f.Frames[^1].Body.AsSpan(16+12*6)));
        await Claim(0,8,0);await Claim(2,1,1);
        Check.Equal(points+50,f.Assets.Mileage);
        await Click(4,true);
        await Click(4,false);
        await Click(3,false);
        var snapshot=(await f.Store.ReadSupportAsync(f.Account,now,default))!;
        Check.True(snapshot.Attendance is {DungeonClears:10,DungeonClaimed:1,ClaimedMask:0,WelcomeClaimed:false});
        await Click(1,true);await Click(1,false);await Click(2,true);
        Check.True((await f.Store.ReadSupportAsync(f.Account,now,default))!.Attendance is {DungeonClaimed:1,ClaimedMask:1,WelcomeClaimed:true});
        Check.True(new uint[]{490023252,490023280,490023294}.All(id=>f.Assets.Items.Count(r=>r.Template.TemplateId==id)==1));
        // 06:00 只跨一次游戏日，时钟回拨、再向前和无资格账号均不得补出签到天数。
        async Task<LocalSupportState> Visit(DateTimeOffset at)
        {
            var current=(await f.Store.ReadSupportAsync(f.Account,at,default))!;
            return (await f.Store.TouchAttendanceAsync(f.Account,current,at,default))!;
        }
        Check.True((await Visit(At(23,5,59))).Attendance is {Days:1,DayKey:20261222});
        Check.True((await Visit(At(23,6))).Attendance is {Days:2,DayKey:20261223});
        Check.True((await Visit(At(23,5,59))).Attendance is {Days:2,DayKey:20261223});
        Check.True((await Visit(At(23,6))).Attendance is {Days:2,DayKey:20261223});
        f.Time.Now=now.AddDays(2);
        await Play(f,("dungeon-settlement:v1:expired:result",new{Dungeon=100000151u},new{}));
        Check.Equal(10,(await f.Store.ReadSupportAsync(f.Account,f.Time.Now,default))!.Attendance!.DungeonClears);
        var inactive=JsonNode.Parse(f.Document("return_system")!)!.AsObject();
        inactive["UserType"]=0;
        inactive["Extra"]!["EventAttendanceDayKey"]=20261222;
        f.Write("return_system",inactive.ToJsonString());
        Check.True((await Visit(At(23,6))).Attendance is {Days:2,DayKey:20261222});
    }
    private static LocalAssetsSnapshot With(LocalAssetsSnapshot assets,params (string Key,object Input,object Result)[] rows)
        =>assets with {Receipts=assets.Receipts.AddRange(rows.Select(row=>KeyValuePair.Create(row.Key,
            new LocalRewardReceipt(row.Key,JsonSerializer.Serialize(row.Input),JsonSerializer.Serialize(row.Result)))))};

    private static byte[] Request(int grade,byte noise=0xCD)
    {
        var body=new byte[21];body.AsSpan(0,13).Fill(noise);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(17),grade);return body;
    }
    private static Task Lengths()
    {
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var fateProbe=new ParseBodyProbe(_=>{});BodyProbes.Register(1919,fateProbe);
            var routes=LocalWeeklyMissionModule.Routes([]).ToArray();
            Check.Equal((ushort)1917,routes.Single().Key.Opcode);
            Check.True(ReferenceEquals(fateProbe,BodyProbes.For(1919)));
            var probe=BodyProbes.For(1917)!;
            for(int grade=0;grade<5;grade++)
                foreach(byte noise in new byte[]{0,0xCD,0xFF})
                {
                    var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1917,42,Request(grade,noise));
                    var packet=NativeGameCodec.LengthCandidates(raw).Select(frame=>PacketCodec.Decode(frame,TransportKind.Game,
                        PacketDirection.ClientToServer)).First(probe.Accepts);
                    Check.Equal((21,grade),(packet.Body.Length,LocalWeeklyMissionPackets.ReadClaim(packet.Body)));
                }
            byte[] reserved=Request(0);reserved[13]=1;
            foreach(var bad in new[]{Request(5),Request(-1),reserved,Request(0)[..20],[..Request(0),0],[]})
                Check.Throws<ProtocolException>(()=>LocalWeeklyMissionPackets.ReadClaim(bad));
        }
        finally{NativeGameCodec.Enabled=previous;}
        return Task.CompletedTask;
    }
    private static Task Layout()
    {
        var body=LocalWeeklyMissionPackets.State(100,0b10010,[1,2,3,4,5,6,7,8],[new(7,"测试"),new(9,"B")]);
        Check.Equal(225,body.Length);
        int I32(int at)=>BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(at));
        Check.Equal(100,I32(0));Check.Bytes([0,1,0,0,1],body[4..9]);
        for(int i=0;i<8;i++)Check.Equal((i+1,i+1,0),(I32(9+12*i),I32(13+12*i),I32(17+12*i)));
        Check.Equal((0,7,0,9,0,0),(I32(105),I32(109),I32(145),I32(149),I32(185),I32(189)));
        Check.Bytes([0xB2,0xE2,0xCA,0xD4,0],body[113..118]);Check.Bytes([0x42,0],body[153..155]);
        Check.True(body.AsSpan(185).IndexOfAnyExcept((byte)0)<0);
        LocalWeeklyMissionRow row=new(1,"A");
        Check.Throws<ProtocolException>(()=>LocalWeeklyMissionPackets.State(0,0,new int[8],[row,row,row,row]));
        Check.Throws<ProtocolException>(()=>LocalWeeklyMissionPackets.State(0,0,new int[8],[new(1,new string('A',32))]));
        Check.Bytes([1,..new byte[12]],LocalWeeklyMissionPackets.Claimed(true));Check.Bytes(new byte[13],LocalWeeklyMissionPackets.Claimed(false));
        return Task.CompletedTask;
    }

    private static Task<ActivityFixture> New(string name)=>ActivityFixture.New(name,(store,inner,clock)=>
        new LocalWeeklyMissionExecutor(store,store,new ActivityFixture.Templates(_=>false),inner,clock.GetUtcNow));
    private static WirePacket Packet(int grade)=>new(TransportKind.Game,PacketDirection.ClientToServer,1,1917,42,false,Request(grade),[]);
    private static IFrameHandler Route()=>LocalWeeklyMissionModule.Routes([]).Single().Value;
    private static async Task Play(ActivityFixture f,params (string Key,object Input,object Result)[] rows)
    {
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,With(f.Assets,rows),default))
        {
            write.Commit();await f.Reseed(write.ProposedAccount);
        }
    }
    private static (string,object,object) Challenge(int id)=>("dungeon-death:"+id,new{Dungeon=100000214u},new{DungeonCleared=true});

    private static async Task Flow()
    {
        await using var f=await New("weekly-flow");
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var route=Route();
            int I32(int at)=>BinaryPrimitives.ReadInt32LittleEndian(f.Frames[^1].Body.AsSpan(at));
            async Task Claim(int grade,params ushort[] expected)
            {
                f.Frames.Clear();await route.HandleAsync(Packet(grade),f.Context,default);
                Check.True(f.Frames.Select(p=>p.Opcode).SequenceEqual(expected),string.Join(',',f.Frames.Select(p=>p.Opcode)));
                Check.Equal(expected.Length>2?1:0,f.Frames[0].Body[0]);
            }
            await Claim(0,1917,2110);
            Check.Equal((0,1),(I32(0),I32(13+12*7)));Check.True(f.Account.Selected!.Gameplay.Mailbox.Mails.IsEmpty);

            await Play(f,Enumerable.Range(0,10).Select(Challenge).ToArray());
            await Claim(1,1917,2110);
            await Claim(0,1917,97,99,2110);
            Check.Equal((30,10),(I32(0),I32(13+12*4)));Check.Bytes([1,0,0,0,0],f.Frames[^1].Body[4..9]);
            Check.Equal((int)f.Account.Selected!.Id,I32(109));
            var mail=f.Account.Selected.Gameplay.Mailbox.Mails.Single();
            Check.Equal(("赛丽亚","每周任务",490023457u,1u),(mail.Sender,mail.Title,mail.Attachments.Single().Asset.Template.TemplateId,mail.Attachments[0].Asset.Count));
            Check.True(mail.Attachments[0].Asset.InstanceId!=Guid.Empty);
            var deadline=DateTimeOffset.FromUnixTimeSeconds(mail.Created).AddDays(15);
            Check.Equal(deadline.ToUnixTimeSeconds(),mail.ExpiresAt!.Value);
            var mailbox=f.Account.Selected.Gameplay.Mailbox;
            var claim=mail.Attachments[0].ClaimId;
            Check.Equal(1,LocalMailboxRules.Claim(mailbox,[claim],deadline.AddSeconds(-1)).Grants.Length);
            Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Claim(mailbox,[claim],deadline));
            var expired=LocalMailboxRules.Project(mailbox,deadline);
            Check.True(expired.Mails.IsEmpty&&expired.Unread==0&&expired.ClaimToMail.IsEmpty);
            var archive=mailbox with {Mails=[mail with {ExpiresAt=1}]};
            Check.True(LocalMailboxRules.ActiveCount(archive)==0&&LocalMailboxRules.ActiveRows(archive)==0);
            Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Claim(archive,[claim]));
            // 重复领取被拒，奖励只有一份。重新读库后仍然如此。
            await f.Reseed(f.Account);await Claim(0,1917,2110);
            Check.Equal(1,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);

            var doc=JsonNode.Parse(f.Document("weekly_mission")!)!;
            Check.Equal((20261217L,20261222L,1),(doc["Week"]!.GetValue<long>(),doc["LoginDay"]!.GetValue<long>(),doc["Claimers"]!.AsArray().Count));

            f.Time.Now=At(24);await Claim(0,1917,2110);
            Check.Equal((0,0,0,0),(I32(0),I32(13+12*4),I32(109),I32(13+12*7)));
            await Play(f,Enumerable.Range(10,10).Select(Challenge).ToArray());
            await Claim(0,1917,97,99,2110);
            Check.Equal(2,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private static async Task Failures()
    {
        await using var f=await New("weekly-failures");
        await Play(f,Enumerable.Range(0,10).Select(Challenge).ToArray());
        string saved=f.Document("weekly_mission")!;
        // 文档损坏时玩法照常存档，领取失败且不推送状态。
        f.Write("weekly_mission","{\"Progress\":{\"99\":1}}");
        await Play(f,Challenge(99));
        Check.True(f.Assets.Receipts.ContainsKey("dungeon-death:99"));Check.Equal("{\"Progress\":{\"99\":1}}",f.Document("weekly_mission"));
        await Route().HandleAsync(Packet(0),f.Context,default);
        Check.Equal((1,(byte)0),(f.Frames.Count,f.Frames[0].Body[0]));
        Check.True(!await LocalWeeklyMissionModule.PushAsync(f.Context,1,true,default));

        f.Write("weekly_mission",saved);
        var mailbox=f.Account.Selected!.Gameplay.Mailbox;
        for(int i=0;i<100;i++)mailbox=LocalMailboxRules.Deliver(f.Account.Selected.Id,mailbox,"fill:"+i,new("A","A","A",1,[]),1).Next;
        var full=f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with {Mailbox=mailbox}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,full,With(f.Assets,("fill",new{},new{})),default))
        {write.Commit();await f.Reseed(write.ProposedAccount);}
        f.Frames.Clear();await Route().HandleAsync(Packet(0),f.Context,default);
        Check.True(f.Frames.Select(p=>p.Opcode).SequenceEqual([(ushort)1917,(ushort)2110])&&f.Frames[0].Body[0]==0);
        Check.Equal(saved,f.Document("weekly_mission"));Check.Equal(100,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
    }
    private sealed class Echo:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult(packet.Opcode==1715?"LocalPing":"Echo"));
    }

    private static async Task OnlineRefresh()
    {
        await using var f=await New("weekly-online");
        KeyValuePair<RouteKey,IFrameHandler> Inner(ushort opcode)=>new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Echo());
        var routes=LocalWeeklyMissionModule.Routes([Inner(1715),Inner(71),Inner(42)],f.Time).ToDictionary(row=>row.Key.Opcode,row=>row.Value);
        async Task Send(ushort op,params ushort[] expected)
        {
            f.Frames.Clear();
            var packet=op==1917?Packet(0):new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,op,1,false,[],[]);
            await routes[op].HandleAsync(packet,f.Context,default);
            Check.True(f.Frames.Select(row=>row.Opcode).SequenceEqual(expected));
        }
        int Field(int offset)=>BinaryPrimitives.ReadInt32LittleEndian(f.Frames[^1].Body.AsSpan(offset));
        await Send(1715,2110);
        Check.Equal(1,Field(13+12*7));
        await Play(f,(LocalDungeonSpecialRewardRules.Key(20261222,1,100000180),new{},new{}));
        await Send(71,2110);Check.Equal(1,Field(13));
        await Send(71);await Send(42);
        await Play(f,Enumerable.Range(0,10).Select(Challenge).ToArray());
        await Send(42,2110);await Send(1917,1917,97,99,2110);
        Check.Equal((30,(int)f.Account.Selected!.Id),(Field(0),Field(109)));
        f.Time.Now=At(24,5,59);
        await Send(1715);
        f.Time.Now=At(24,6);
        await Send(1715,2110);
        Check.Equal((0,0,0,0,0),(Field(0),Field(13),Field(13+12*4),Field(13+12*7),Field(109)));
        await Send(1715);
        f.Time.Now=At(23);
        await Send(1715);
        // 下一周已达标，但窗口仍是上一周。第一次点击只更新界面，不能直接领取。
        f.Time.Now=At(31,6);
        await Play(f,Enumerable.Range(10,10).Select(Challenge).ToArray());
        await Send(1917,1917,2110);Check.Equal(30,Field(0));
        Check.Equal(1,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        await Send(1917,1917,97,99,2110);
        await Send(1917,1917,2110);
        Check.Equal(2,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
    }
    private static async Task Refresh()
    {
        await using var f=await New("weekly-refresh");
        KeyValuePair<RouteKey,IFrameHandler> Inner(ushort opcode)=>new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Echo());
        var routes=LocalWeeklyMissionModule.Routes([Inner(46),Inner(72),Inner(45)]).ToDictionary(row=>row.Key.Opcode,row=>row.Value);
        async Task Exit(ushort opcode,int expected)
        {
            f.Frames.Clear();
            Check.Equal("Echo",(await routes[opcode].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,1,false,[],[]),f.Context,default)).Outcome);
            Check.Equal(expected,f.Frames.Count(p=>p.Opcode==2110));
        }
        Check.True(await LocalWeeklyMissionModule.PushAsync(f.Context,1,true,default));
        await Exit(72,0);await Play(f,Challenge(1));await Exit(45,0);await Exit(46,1);await Exit(72,0);
        // 没有接活动存档的宿主只是不推送。
        await using var bare=await ActivityFixture.New("weekly-bare",(_,inner,_)=>inner);
        Check.True(!await LocalWeeklyMissionModule.PushAsync(bare.Context,1,true,default));Check.Equal(0,bare.Frames.Count);
    }

    private sealed class NoSpecial:ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit=>0;
        public LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now)=>null;
    }
    private static async Task EntryRefresh()
    {
        var entry=new LocalExileEntryRule(3600,30,1,2);
        var exile=new LocalExileRules(new LocalExileMode[]{new(0,4,1,100000381,[],entry),new(2,1,1,100000386,[],entry),
            new(6,1,1,100000381,[],entry)}.ToImmutableDictionary(m=>m.Mode));
        var room=new LocalDungeonRoom(0,0,900,[new(11,100,3)]);
        var crow=new LocalBlackCrowRules(new(LocalBlackCrowRules.DungeonId,1,0,0,0,room),2,[],[],0,0,0,[]);
        await using var f=await ActivityFixture.New("weekly-channel",(store,inner,clock)=>
            new LocalDungeonSpecialRewardCountExecutor(store,new NoSpecial(),inner,clock,exile:exile,blackCrow:crow));
        await Play(f,(LocalExileCounts.Key(Guid.NewGuid(),f.Time.Now),new{},new{}),
            (LocalBlackCrowCounts.EntryKey(Guid.NewGuid(),f.Time.Now),new{},new{}),
            ("evildom-entry:20261217:20261222:"+Guid.NewGuid().ToString("N"),new{},new{}));
        async Task Project(int channel,int daily,int weekly,int count)
        {
            f.Frames.Clear();
            await LocalDungeonSpecialRewardsModule.ProjectAsync(f.Context with {ChannelId=channel},7,default,refreshEntries:true);
            var rows=f.Frames.Where(p=>p.Opcode==537).ToArray();
            Check.Equal(count,rows.Select(p=>BinaryPrimitives.ReadUInt32LittleEndian(p.Body)).Distinct().Count());
            Check.Equal(count,rows.Length);
            Check.True(rows.All(p=>p.Body[4]==daily&&p.Body[5]==weekly));
            if(channel==LocalChannelCatalog.ExileId)
                Check.Bytes([(byte)(1-daily),(byte)(2-weekly),0],f.Frames.Single(p=>p.Opcode==1947).Body);
            else Check.True(f.Frames.All(p=>p.Opcode!=1947));
        }
        await Project(LocalChannelCatalog.TownId,0,0,0);
        await Project(LocalChannelCatalog.ExileId,0,1,2);
        await Project(LocalChannelCatalog.BlackCrowId,0,1,4);
        await Project(LocalChannelCatalog.EvildomWarId,0,0,1);
        f.Time.Now=At(24,5,59);
        await Project(LocalChannelCatalog.ExileId,1,1,2);
        await Project(LocalChannelCatalog.BlackCrowId,1,1,4);
        await Project(LocalChannelCatalog.EvildomWarId,1,0,1);
        f.Time.Now=At(24,6);
        await Project(LocalChannelCatalog.ExileId,1,2,2);
        await Project(LocalChannelCatalog.BlackCrowId,1,2,4);
        await Project(LocalChannelCatalog.EvildomWarId,1,1,1);
        f.Frames.Clear();
        await LocalDungeonSpecialRewardsModule.ProjectAsync(f.Context with {ChannelId=LocalChannelCatalog.ExileId},7,default);
        Check.True(f.Frames.All(p=>p.Opcode is not (537 or 1947)));
    }

    private static async Task Resources()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"),stableSource:true);
        string text=pvf.ReadText("live/event/chn/2021/0914_weeklymissionsystemrenewal/chn_weeklymissionrenewal.etc",1024*1024);
        static uint[] Numbers(string value)=>Regex.Matches(value,@"\d+").Select(m=>uint.Parse(m.Value)).ToArray();
        static string Block(string source,string tag)=>Regex.Match(source,@"(?s)\["+tag+@"\](.*?)(?=\[|$)").Groups[1].Value;
        Check.True(Numbers(Block(text,"point reward info")).Chunk(6).Select(row=>((int)row[0],row[1],row[2]))
            .SequenceEqual(LocalWeeklyMissionRules.Rewards.Select(row=>(row.Points,row.Item,1u))));
        var missions=Regex.Matches(text,@"(?s)\[weekly mission info\](.*?)\[/weekly mission info\]").Select(m=>m.Groups[1].Value).ToArray();
        Check.Equal(LocalWeeklyMissionRules.Missions.Length,missions.Length);
        foreach(var (mission,source) in LocalWeeklyMissionRules.Missions.Zip(missions))
        {
            Check.Equal((mission.Id,mission.Goal,mission.Points),((int)Numbers(Block(source,"mission index"))[0],
                (int)Numbers(Block(source,"condition target"))[0],(int)Numbers(Block(source,"reward point"))[0]));
            var dungeons=Numbers(Block(source,"include condition list"));
            if(mission.Id==3)
            {
                Check.True(dungeons.SequenceEqual(new uint[]{2,3,6,7})); // 团本类型
                continue;
            }
            if(mission.Accepts is {} accepts&&dungeons.Length!=0)
                Check.True(dungeons.All(accepts)&&Enumerable.Range(9700,60).Concat(Enumerable.Range(100000620,40)).Count(id=>accepts((uint)id))==dungeons.Length);
            else Check.True(mission.Dungeons.SetEquals(dungeons),mission.Id.ToString());
        }
        var templates=new LocalPvfItemTemplates(pvf);
        foreach(uint id in LocalWeeklyMissionRules.RewardTemplates)templates.PrepareGm(id);
        await using var f=await ActivityFixture.New("weekly-resources",(store,inner,clock)=>new LocalWeeklyMissionExecutor(store,store,templates,inner,clock.GetUtcNow));
        await Play(f,[..Enumerable.Range(0,10).Select(Challenge),("dungeon-death:r",new{Dungeon=9749u},new{DungeonCleared=true}),
            ("siroco:clear:v1:a",new{Dungeon=100000411u},new{Finished=true}),("siroco:clear:v1:b",new{Dungeon=100000411u},new{Finished=true}),
            ("dungeon-death:x",new{Dungeon=100002663u},new{DungeonCleared=true}),("dungeon-death:y",new{Dungeon=5416u},new{DungeonCleared=true})]);
        for(int grade=0;grade<5;grade++)
        {
            f.Frames.Clear();await Route().HandleAsync(Packet(grade),f.Context,default);
            Check.True(f.Frames[0].Body[0]==1,"grade "+grade);
        }
        Check.True(f.Account.Selected!.Gameplay.Mailbox.Mails.Select(mail=>mail.Attachments.Single().Asset.Template.TemplateId)
            .SequenceEqual(LocalWeeklyMissionRules.RewardTemplates));
    }
}
