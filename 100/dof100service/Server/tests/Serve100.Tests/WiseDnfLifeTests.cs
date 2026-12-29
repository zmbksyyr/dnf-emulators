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

internal static class WiseDnfLifeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("WiseDnfLife captured claim sequence reproduces every level, experience and final 2035 body",Captured);
        yield return("WiseDnfLife native 1873 preserves full request, empty refusal and short body boundary",NativeLengths);
        yield return("WiseDnfLife periods, login, online seconds and refused claims",Periods);
        yield return("WiseDnfLife committed receipts become mission progress",Facts);
        yield return("WiseDnfLife spends buffs only on the matching Wisdom or Watcher epic drop",EpicDrops);
        yield return("WiseDnfLife players storage claims, rewards, progress and damaged document",Storage);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("WiseDnfLife tables and reward templates match the PVF event",Resources);
    }
    // 2026-12-22 活动日抓包的最后一帧 N2035，只有服务器时间与在线秒数随时刻变化。
    private const string FinalHex="0A1E00000001010101010100010101000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000E461296B8601000001000000010000000200000001000000B0040000010000000000000000000000030000000000000003000000010000000400000000000000201C0000010000000000000000000000020000000100000001000000000000000600000004000000040000000000000033000000000000005DA000000400000000000000000000007E0000000000000000000000000000000000000000000000000000000000000000000000000000000300000002000000140000000100000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000009000000000101010101000000000000000000";
    private static readonly string[] Requests=
    [
        "0700000000000000E1C774612A03000000030000000000000000000000000000",
        "801FF80F00000000EB5A4C400102000000000000000000000000000000000000",
        "0000D52000000000EB5A4C400101000000010000000000000000000000000000",
        "A0D89304000000001E8CD9440103000000000000000000000000000000000000",
        "AC00000000000000D5EC45400104000000000000000000000000000000000000"
    ];
    private static LocalWiseDnfLifeState Start()
    {
        var progress=new Dictionary<int,int>{[0]=1,[1]=2,[2]=1200,[4]=3,[5]=3,[6]=4,[7]=7200,[9]=2,[10]=1,[11]=6,[12]=4,[13]=51,[14]=41053,
            [16]=126,[21]=3,[22]=20};
        return new(){Missions=progress.ToImmutableSortedDictionary(row=>row.Key,row=>new LocalWiseDnfLifeMission(row.Value,0))};
    }
    private static Task Captured()
    {
        // 动作、参数、参数，以及成品服应答后的等级、经验、本周经验。
        (int Action,int A,int B,int Level,int Experience,int Week)[] steps=
        [
            (3,3,0,1,0,0),(2,0,0,1,10,10),(2,1,0,2,0,20),(2,2,0,2,10,30),(1,1,0,2,10,30),(3,0,0,2,10,30),(1,2,0,2,10,30),(2,11,0,2,15,35),
            (2,14,0,2,20,40),(2,11,1,3,0,50),(2,14,1,3,10,60),(2,11,2,4,0,80),(1,4,0,4,0,80),(1,3,0,4,0,80),(2,11,3,5,0,110),(2,14,2,5,20,130),
            (2,14,3,6,0,160),(1,5,0,6,0,160),(1,6,0,6,0,160),(2,22,0,6,5,165),(2,21,0,6,10,170),(2,21,1,6,20,180),(2,7,0,7,40,250),
            (2,9,0,9,10,320),(2,5,0,10,30,390),(1,10,0,10,30,390),(1,9,0,10,30,390),(1,8,0,10,30,390)
        ];
        var state=Start();
        var rewards=new Dictionary<uint,uint>();
        foreach(var step in steps)
        {
            var plan=LocalWiseDnfLifePlan.Create(state,new((LocalWiseDnfLifeAction)step.Action,step.A,step.B));
            state=plan.After;
            Check.Equal((step.Level,step.Experience,step.Week),(state.Level,state.Experience,state.WeeklyExperience));
            if(plan.RewardTemplate!=0)rewards[plan.RewardTemplate]=rewards.GetValueOrDefault(plan.RewardTemplate)+plan.RewardCount;
        }
        var expected=Convert.FromHexString(FinalHex);
        Check.Bytes(expected,LocalWiseDnfLifeModule.State(state,BinaryPrimitives.ReadUInt32LittleEndian(expected.AsSpan(105))));
        Check.Equal(5u+2+2+10+10+20,rewards[LocalWiseDnfLifeRules.Coin]);
        Check.True(new uint[]{490023595,490023481,490023483,490023600}.All(id=>rewards[id]==1));
        return Task.CompletedTask;
    }
    private static WirePacket? Candidate(byte[] body)
    {
        var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1873,42,body);
        var probe=BodyProbes.For(1873);
        Check.True(probe is not null);
        return NativeGameCodec.LengthCandidates(raw).Select(frame=>PacketCodec.Decode(frame,TransportKind.Game,
            PacketDirection.ClientToServer)).FirstOrDefault(packet=>probe!.Accepts(packet));
    }
    private static Task NativeLengths()
    {
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            _=NativeFinishedModule.Routes([]).Single(r=>r.Key.Opcode==1873);
            foreach(var hex in Requests)
            {
                var body=Convert.FromHexString(hex);
                Check.Bytes(body,Candidate(body)!.Body);
                Check.True(Candidate(body[..25]) is null&&Candidate(body[..31]) is null);
            }
            Check.Equal(0,Candidate([])!.Body.Length);
            var read=Requests.Select(hex=>LocalWiseDnfLifeModule.Read(Convert.FromHexString(hex))).ToArray();
            Check.Equal(new LocalWiseDnfLifeRequest(LocalWiseDnfLifeAction.Guide,3,0),read[0]);
            Check.Equal(new LocalWiseDnfLifeRequest(LocalWiseDnfLifeAction.Mission,0,0),read[1]);
            Check.Equal(new LocalWiseDnfLifeRequest(LocalWiseDnfLifeAction.LevelGift,1,0),read[2]);
            Check.Equal(LocalWiseDnfLifeAction.Refresh,read[4].Action);
            return Task.CompletedTask;
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private static Task Periods()
    {
        DateTimeOffset At(int day,int hour,int minute=0)=>new(2026,12,day,hour,minute,0,TimeSpan.FromHours(8));
        var state=LocalWiseDnfLifeRules.Visit(new(),At(23,12),100);
        Check.Equal((20261223L,20261217L,20261223L),(state.Day,state.Week,state.LastLoginDay));
        Check.Equal((1,1,1),(state.Mission(0).Progress,state.Mission(5).Progress,state.Mission(11).Progress));
        Check.Equal((100,100,100),(state.Mission(2).Progress,state.Mission(7).Progress,state.Mission(14).Progress));
        Check.Equal(1,state.Mission(4).Progress);
        state=LocalWiseDnfLifePlan.Create(state,new(LocalWiseDnfLifeAction.Mission,0,0)).After;
        // 同一天不重复计登录；重复领取、越级和未完成都拒绝。
        Check.Equal(1,LocalWiseDnfLifeRules.Visit(state,At(24,5,59),0).Mission(5).Progress);
        foreach(var bad in new LocalWiseDnfLifeRequest[]{new(LocalWiseDnfLifeAction.Mission,0,0),new(LocalWiseDnfLifeAction.Mission,1,0),
            new(LocalWiseDnfLifeAction.Mission,11,1),new(LocalWiseDnfLifeAction.Mission,23,0),new(LocalWiseDnfLifeAction.Mission,0,-1),
            new(LocalWiseDnfLifeAction.LevelGift,2,0),new(LocalWiseDnfLifeAction.LevelGift,0,0),new(LocalWiseDnfLifeAction.SelectBuff,1,0),
            new(LocalWiseDnfLifeAction.SelectSet,1,0),new(LocalWiseDnfLifeAction.SelectSet,30,0),new(LocalWiseDnfLifeAction.SelectSet,63,0),
            new(LocalWiseDnfLifeAction.SelectSet,14009,0)})
            Check.Throws<InvalidDataException>(()=>LocalWiseDnfLifePlan.Create(state,bad));
        // 客户端按编号 31–62 选套装；增益有次数时才生效，用一次扣一次，扣完自动取消。
        Check.Equal((14009,14606,14616),(LocalWiseDnfLifeRules.SetCode(31),LocalWiseDnfLifeRules.SetCode(37),LocalWiseDnfLifeRules.SetCode(62)));
        var chosen=LocalWiseDnfLifePlan.Create(state,new(LocalWiseDnfLifeAction.SelectSet,38,0)).After;
        Check.Equal((38,default(LocalWisdomBuff)),(chosen.SelectedSet,LocalWiseDnfLifeRules.EntryBuff(chosen,0)));
        chosen=LocalWiseDnfLifePlan.Create(chosen with {BuffCounts=[0,0,0,0,0,1,0]},new(LocalWiseDnfLifeAction.SelectBuff,5,0)).After;
        Check.Equal(new LocalWisdomBuff(5,38),LocalWiseDnfLifeRules.EntryBuff(chosen,0));
        chosen=LocalWiseDnfLifeRules.Apply(chosen,[new(LocalActivityFacts.ExplorationBuffUsed,5)]);
        Check.Equal((0,0,38,default(LocalWisdomBuff)),((int)chosen.BuffCounts[5],(int)chosen.ActiveBuff,chosen.SelectedSet,LocalWiseDnfLifeRules.EntryBuff(chosen,0)));
        // 其余增益：武器记职业，神话记持有次数；每种只扣自己，还有剩余就保持选中。
        var stocked=state with {BuffCounts=[0,2,1,1,1,0,3]};
        foreach(var (kind,value) in new (byte,int)[]{(1,0),(2,0),(3,7),(4,0),(6,3)})
        {
            var active=LocalWiseDnfLifePlan.Create(stocked,new(LocalWiseDnfLifeAction.SelectBuff,kind,0)).After;
            var buff=LocalWiseDnfLifeRules.EntryBuff(active,7);
            Check.Equal(new LocalWisdomBuff(kind,value),buff);Check.Equal(kind!=6,buff.Consumable);
            var used=LocalWiseDnfLifeRules.Apply(active,[new(LocalActivityFacts.ExplorationBuffUsed,kind)]);
            if(kind==LocalWisdomBuff.Mythic){Check.Equal(active,used);continue;}
            Check.Equal(stocked.BuffCounts[kind]-1,(int)used.BuffCounts[kind]);
            Check.Equal(stocked.BuffCounts[kind]>1?kind:(byte)0,used.ActiveBuff);
            Check.Equal(stocked.BuffCounts.Sum(count=>count)-1,used.BuffCounts.Sum(count=>count));
        }
        Check.True(LocalWiseDnfLifeRules.BuffLevels(5).SequenceEqual([6,16,27,35,45]));
        // 周四 06:00 同时换日换周；跨点在线只有之后的 60 秒计入新一期，赛季任务全部计入。
        var next=LocalWiseDnfLifeRules.Visit(state,At(24,6,1),3600);
        Check.Equal((20261224L,20261224L,0),(next.Day,next.Week,next.WeeklyExperience));
        Check.Equal(new LocalWiseDnfLifeMission(1,0),next.Mission(0));
        Check.Equal((60,60,3700,2),(next.Mission(2).Progress,next.Mission(7).Progress,next.Mission(14).Progress,next.Mission(11).Progress));
        Check.Equal(state.Experience,next.Experience);
        // 系统时间倒退不重置也不重复计登录。
        var back=LocalWiseDnfLifeRules.Visit(next,At(22,12),0);
        Check.Equal(next.Missions.Count,back.Missions.Count);Check.Equal(next.Day,back.Day);
        var done=LocalWiseDnfLifeRules.Apply(next,[new(5,3),new(18,5,100000151),new(18,1,999)]);
        Check.Equal((2,5,5,2),(done.Mission(1).Progress,done.Mission(3).Progress,done.Mission(20).Progress,done.Mission(4).Progress-1));
        return Task.CompletedTask;
    }
    private sealed class Catalog:ILocalActivityCatalog
    {
        public bool Recommended(uint dungeon,byte level)=>dungeon==100000151;
        public int? Rarity(uint template)=>template==1?4:3;
    }
    private static async Task Facts()
    {
        await using var f=await ActivityFixture.New("activity-facts",(_,inner,_)=>inner);
        var before=f.Assets;
        LocalAssetsSnapshot With(params (string Key,object Input,object Result)[] rows)=>before with {Receipts=before.Receipts.AddRange(
            rows.Select(row=>KeyValuePair.Create(row.Key,new LocalRewardReceipt(row.Key,JsonSerializer.Serialize(row.Input),JsonSerializer.Serialize(row.Result)))))};
        LocalActivityFact[] Collect(LocalAssetsSnapshot after)
            =>[..LocalActivityFacts.Collect(f.Account,before,f.Account.Selected!,after,null,new Catalog())];
        Check.Equal(0,Collect(before).Length);
        Check.True(Collect(With(("dungeon-settlement:v1:a:result",new{Dungeon=100000151u},new{}))).SequenceEqual([new(18,1,100000151),new(5)]));
        Check.True(Collect(With(("dungeon-settlement:v1:a:entry",new{Dungeon=100000151u},new{}))).Length==0);
        Check.True(Collect(With(("dungeon-death:a",new{Dungeon=100000151u},new{DungeonCleared=false}))).SequenceEqual([new(8)]));
        Check.True(Collect(With(("dungeon-death:a",new{Dungeon=100002663u},new{DungeonCleared=true}))).SequenceEqual([new(24),new(LocalActivityFacts.DungeonClear,1,100002663)]));
        Check.True(Collect(With(("dungeon-death:a",new{Dungeon=100002663u},new{DungeonCleared=false}))).Length==0);
        Check.True(Collect(With(("siroco:clear:v1:a",new{Dungeon=100000411u},new{Finished=true}))).SequenceEqual([new(20),new(21,17)]));
        Check.True(Collect(With(("siroco:clear:v1:a",new{Dungeon=100000410u},new{Finished=false}))).Length==0);
        Check.True(Collect(With(("ozma-guide:clear:v1:a",new{Dungeon=1u},new{Finished=true}))).SequenceEqual([new(20),new(21,25)]));
        Check.Equal(0,Collect(With(("wisdom-entry:a",new{Reward=new{EpicSet=38}},new{}))).Length);
        Check.Equal(0,Collect(With(("wisdom-entry:a",new{Reward=new{BuffKind=3,BuffValue=7}},new{}))).Length);
        Check.Equal(0,Collect(With(("wisdom-entry:a",new{Reward=new{BuffKind=6,BuffValue=2}},new{}))).Length);
        Check.Equal(0,Collect(With(("wisdom-entry:a",new{Reward=new{Pool=0}},new{}))).Length);
        Check.True(Collect(With(("dungeon-special:a",new{},new{}))).SequenceEqual([new(7)]));
        // 解析不了的收据只是不计进度。
        Check.Equal(0,Collect(before with {Receipts=before.Receipts.Add("dungeon-death:x",new("dungeon-death:x","not json","{"))}).Length);
    }
    private static async Task EpicDrops()
    {
        await using var f=await ActivityFixture.New("wise-epic",(_,inner,_)=>inner);
        var run=Guid.NewGuid();
        const uint watcherBoss=109013263;
        LocalDungeonDropReward epic=new(0,new(123,LocalItemKind.Equipment,0,23,13,1,10,100,1,new string('A',64)),17,10);
        var other=epic with {QualitySeed=18};
        int Used(uint dungeon,uint code,byte kind,byte pool,params LocalDungeonDropReward[] loot)
        {
            string entry=$"wisdom-entry:{run:N}",key="dungeon-death:drop";
            var plan=new LocalWisdomReward(LocalWisdomRules.Policy,new string('B',64),700,pool,pool==0?null:epic)
                {BuffKind=kind==5?(byte)0:kind,EpicSet=kind==5?38:0,ExtraEpic=kind==4?epic:null};
            var admitted=f.Assets with {Receipts=f.Assets.Receipts.Add(entry,new(entry,
                JsonSerializer.Serialize(new{Dungeon=dungeon,Run=run,Reward=plan}),"admitted"))};
            var drops=loot.Select((item,i)=>new LocalDungeonGroundDrop((uint)i+1,0,0,1,1,key,item)).ToImmutableArray();
            var after=admitted with {Receipts=admitted.Receipts.Add(key,new(key,
                JsonSerializer.Serialize(new{RunId=run,Dungeon=dungeon,Code=code}),
                JsonSerializer.Serialize(new{Drops=drops,DungeonCleared=dungeon==LocalWisdomRules.Watcher})))};
            int Count(LocalAssetsSnapshot from,LocalAssetsSnapshot to)=>LocalActivityFacts.Collect(f.Account,from,f.Account.Selected!,to,null,null)
                .Where(row=>row.Type==LocalActivityFacts.ExplorationBuffUsed).Select(row=>row.Amount).SingleOrDefault();
            Check.Equal(0,Count(f.Assets,admitted));
            Check.Equal(0,Count(after,after));
            return Count(admitted,after);
        }
        foreach(var (dungeon,source) in new[]{(LocalWisdomRules.Dungeon,LocalWisdomRules.PillarMarker),(LocalWisdomRules.Watcher,watcherBoss)})
        {
            foreach(byte kind in new byte[]{1,2,3,4,5})
            {
                Check.Equal(0,Used(dungeon,source,kind,0));
                Check.Equal(0,Used(dungeon,source,kind,1,epic));
                Check.Equal(0,Used(dungeon,source,kind,3,epic));
                Check.Equal(0,Used(dungeon,source,kind,2,other));
                Check.Equal(kind==4?0:(int)kind,Used(dungeon,source,kind,2,epic));
            }
            Check.Equal(4,Used(dungeon,source,4,2,epic,epic));
            Check.Equal(0,Used(dungeon,source,6,2,epic));
            Check.Equal(0,Used(dungeon,1,1,2,epic));
        }
        Check.Equal(0,Used(LocalWisdomRules.EndGuide,109013262,1,2,epic));
    }
    private static async Task Storage()
    {
        await using var f=await ActivityFixture.New("wise-storage",(store,inner,clock)=>
            new LocalWiseDnfLifeExecutor(store,store,new ActivityFixture.Templates(id=>id==LocalWiseDnfLifeRules.Coin),inner,clock.GetUtcNow));
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var handler=NativeFinishedModule.Routes([]).Single(r=>r.Key.Opcode==1873).Value;
            async Task Send(int action,int a,int b,params ushort[] expected)
            {
                var body=new byte[32];
                BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13),action);
                BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(17),a);BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(21),b);
                f.Frames.Clear();
                await handler.HandleAsync(Candidate(body)!,f.Context,default);
                Check.True(f.Frames.Select(p=>p.Opcode).SequenceEqual(expected),string.Join(',',f.Frames.Select(p=>p.Opcode)));
            }
            int Last(int at)=>BinaryPrimitives.ReadInt32LittleEndian(f.Frames[^1].Body.AsSpan(at));
            var original=NativeFinishedTemplates.AfterBootstrap.Single(p=>p.Opcode==2035).Body;
            Check.Equal(1,(await LocalWiseDnfLifeModule.Bootstrap(f.Session,original,7,default))[113]);
            await Send(3,3,0,1873,2035);Check.Equal(8,Last(357));
            await Send(2,0,0,1873,13,2035);Check.Equal((10,1),(Last(1),Last(117)));
            Check.Equal((5u,LocalItemRules.CommonInventoryLocation),LocalItemRules.All(f.Assets).Where(i=>i.Template.TemplateId==LocalWiseDnfLifeRules.Coin)
                .Select(i=>(i.Count,i.Location)).Single());
            // 重复领取：失败应答加当前状态，不再发物品。
            await Send(2,0,0,1873,2035);Check.Equal((byte)0,f.Frames[0].Body[0]);Check.Equal(10,Last(1));
            await Send(1,1,0,1873,2035);Check.Equal((byte)1,f.Frames[^1].Body[362]);
            await Send(5,1,0,1873,2035);Check.Equal((byte)1,f.Frames[^1].Body[368]);
            await Send(6,38,0,1873,2035);Check.Equal((1,38),((int)f.Frames[0].Body[0],Last(369)));
            await Send(5,5,0,1873,LocalServerNoticePackets.Opcode,2035);Check.Equal((byte)1,f.Frames[^1].Body[368]);
            f.Time.Now=f.Time.Now.AddSeconds(1200);
            await Send(4,0,0,1873,2035);Check.Equal(1200,Last(129));
            await Send(2,2,0,1873,13,2035);Check.Equal((2,0),((int)f.Frames[^1].Body[0],Last(1)));
            // 领取后在线秒数不重复累加。
            await Send(4,0,0,1873,2035);Check.Equal(1200,Last(225));

            // 普通玩法存档同一事务累加进度，未知字段保留。
            var doc=JsonNode.Parse(f.Document("wise_dnf_life")!)!.AsObject();doc["Unknown"]=9;f.Write("wise_dnf_life",doc.ToJsonString());
            async Task Spend()
            {
                var character=f.Account.Selected!;
                var spent=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with
                    {Fatigue=(ushort)(character.Gameplay.Progression.Fatigue-8)}}};
                using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,spent,f.Assets,default);
                write.Commit();await f.Reseed(write.ProposedAccount);
            }
            await Spend();
            await Send(4,0,0,1873,2035);Check.Equal(8,Last(113+13*8));
            Check.Equal(9,JsonNode.Parse(f.Document("wise_dnf_life")!)!["Unknown"]!.GetValue<int>());

            // 返回选角结算在线时间，离线期间不计。
            f.Time.Now=f.Time.Now.AddSeconds(100);
            using(var leave=await f.Store.PrepareSaveAsync(f.Account,f.Account with{Selected=null,Phase=LocalEntryPhase.CharacterList},false,default))
            {
                leave.Commit();f.Time.Now=f.Time.Now.AddSeconds(5000);
                using var enter=await f.Store.PrepareSaveAsync(leave.Proposed,leave.Proposed with
                    {Selected=leave.Proposed.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default);
                enter.Commit();await f.Reseed(enter.Proposed);
            }
            await Send(4,0,0,1873,2035);Check.Equal(1300,Last(225));

            // 文档损坏：活动拒绝且不发空状态，玩法存档照常。
            f.Write("wise_dnf_life","{\"Level\":99}");
            await Send(4,0,0,1873);
            await Spend();
            Check.Equal("{\"Level\":99}",f.Document("wise_dnf_life")!);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private static Task Resources()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"),stableSource:true);
        string text=pvf.ReadText("event/chn_event/chn_epictheoryintroduction.evt",1024*1024);
        var numbers=Regex.Matches(text,@"(?s)\[level info\](.*?)\[/level info\]").SelectMany(m=>Regex.Matches(m.Groups[1].Value,@"\d+").Select(v=>v.Value)).ToHashSet();
        Check.True(numbers.Count!=0);
        foreach(uint id in LocalWiseDnfLifeRules.RewardTemplates.Where(id=>id!=LocalWiseDnfLifeRules.Coin))Check.True(numbers.Contains(id.ToString()),id.ToString());
        var templates=new LocalPvfItemTemplates(pvf);
        foreach(uint id in LocalWiseDnfLifeRules.RewardTemplates.Concat(LocalFissureWatcherRules.RewardTemplates))
        {
            templates.PrepareGm(id);
            Check.True(templates.Get(id) is {Kind:LocalItemKind.Stackable},id.ToString());
        }
        var catalog=new LocalActivityCatalog(pvf,null);
        Check.True(catalog.Recommended(100000151,96)&&!catalog.Recommended(100000151,95)&&catalog.Recommended(100002511,100)
            &&!catalog.Recommended(uint.MaxValue,100));
        return Task.CompletedTask;
    }
}
