using System.Buffers.Binary;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;
using static Serve100.Game.MonsterMockBattleCN;

namespace Serve100.Tests;

internal static class LocalMockBattleTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("EV2532 calendar extras and native packet lengths",Calendar);
        yield return("Original event switches retain login gates, rental parameter and legacy calendar fields",LegacyCalendar);
        yield return("EV2532 account commands and replay protection",Cards);
        yield return("EV2532 settlement, daily claims and rollbacks",Settlement);
        yield return("EV2532 full catalog, rank, market and deck validation",Catalog);
    }
    private static Task<ActivityFixture> Open(string name)=>ActivityFixture.New(name,(store,inner,time)=>
        new LocalMockBattleExecutor(store,store,new ActivityFixture.Templates(_=>false),inner,time.GetUtcNow));
    internal static byte[] Body(int cmd,int p1=0,int p2=0)
    {
        var bytes=new byte[65];
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(13),cmd);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(17),p1);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(21),p2);
        if(cmd==5)
        {
            for(int i=0;i<5;i++)BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(25+i*4),-1);
            bytes[25]=bytes[26]=0;
            bytes[27]=4;
        }
        return bytes;
    }
    private static Task LegacyCalendar()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var original=NativeFinishedTemplates.AfterSelect.Single(row=>row.Opcode==108);
        var source=NativeFinishedModule.PushBody(original,null,LocalBattlePassSchedule.Permanent);
        static bool Has(byte[] data,ushort id)=>BitConverter.ToUInt16(data)>BitConverter.ToUInt16(NativeEventListTemplate.WithoutEvent(data,id));
        var parameter=new PacketWriter().U16(2484).U32(1).Raw(new byte[44]).Bytes();
        try
        {
            var live=LocalFestivalModule.Calendar(source);
            var encoding=Encoding.GetEncoding(54936);
            var requirement=encoding.GetBytes("100级角色可领取奖励");
            Check.True(live.AsSpan().IndexOf(requirement)>=0);
            Check.True(live.AsSpan().IndexOf(encoding.GetBytes("spec event window/0/0"))>=0);
            LocalFestivalCalendar.Load("""{"ActivityOverrides":[{"EventId":143,"Mode":"on","CustomTitle":"快车道测试"}]}""");
            var renamed=LocalFestivalModule.Calendar(source);
            Check.True(renamed.AsSpan().IndexOf(encoding.GetBytes("快车道测试"))>=0&&renamed.AsSpan().IndexOf(requirement)>=0);
            foreach(ushort id in new ushort[]{322,374,387,2365,2403,2483,2484,2520,2586,2615,4170,4171,2378,414})
                Check.True(Has(live,id));
            Check.True(!Has(live,2531)&&Has(live,115)&&Has(live,228)&&live.AsSpan().IndexOf(parameter)>=0);
            LocalFestivalCalendar.Load("""
                {"ActivityOverrides":[{"EventId":4170,"Mode":"off"},{"EventId":2484,"Mode":"off"},
                {"EventId":387,"Mode":"off"},{"EventId":2520,"Mode":"off"},{"EventId":2347,"Mode":"off"},{"EventId":228,"Mode":"off"},{"EventId":115,"Mode":"off"},
                {"EventId":2531,"Mode":"on"},{"EventId":2586,"Mode":"scheduled","StartUnix":1,"EndUnix":2},
                {"EventId":2615,"Mode":"on","CustomTitle":"周常测试"},{"EventId":143,"Mode":"on","ShowInCalendar":false}]}
                """);
            live=LocalFestivalModule.Calendar(source);
            foreach(ushort id in new ushort[]{322,4170,2483,2484,387,2520,2531,2586})Check.True(!Has(live,id));
            Check.True(live.AsSpan().IndexOf(parameter)<0&&!LocalBattlePassSchedule.Permanent.Active(DateTimeOffset.UtcNow));
            Check.True(!LocalFestivalModule.ShouldSend(1761)&&!LocalFestivalModule.ShouldSend(2047)&&!LocalFestivalModule.ShouldSend(1981));
            Check.True(!Has(live,115)&&!Has(live,228)&&Has(live,143)&&Has(live,4171)&&Has(live,2615)&&Has(live,2378)&&Has(live,414));
            Check.True(live.AsSpan().IndexOf(Encoding.GetEncoding(54936).GetBytes("周常测试"))>=0);
            Check.True(live.AsSpan().IndexOf(Encoding.GetEncoding(54936).GetBytes("裂缝注视者快车道"))<0);
            Check.True(live.AsSpan().IndexOf(requirement)<0);
        }
        finally{LocalFestivalCalendar.Load(null);}
        return Task.CompletedTask;
    }
    private static Task Calendar()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var original=NativeFinishedTemplates.AfterSelect.Single(row=>row.Opcode==108).Body;
        var projected=LocalFestivalModule.Calendar(original);
        var visible=LocalFestivalCalendar.Visible().ToArray();
        Check.Equal(BitConverter.ToUInt16(original)+visible.Length,(int)BitConverter.ToUInt16(projected));
        Check.True(projected.AsSpan().IndexOf(new PacketWriter().U16(2532).U32(0).U32(50).U32(1800).Bytes())>=0);
        Check.True(projected.AsSpan().IndexOf(new PacketWriter().U16(2370).U32(2).U32(8).U32(16).U32(24).U32(32).Bytes())>=0);
        foreach(var row in visible)projected=NativeEventListTemplate.WithoutEvent(projected,row.EventId);
        // EV143 由 LegacyCalendar 验证修订后的等级提示。其他活动保留原文，采矿只改分组。
        Check.True(projected.AsSpan().IndexOf(Encoding.GetEncoding(54936).GetBytes("100级角色可领取奖励"))>=0);
        projected=NativeEventListTemplate.WithoutEvent(projected,143);
        original=NativeEventListTemplate.WithoutEvent(original,143);
        var mining=new PacketWriter().U16(4170).U32(0).Block([]).Block([]).U8(1).U8(2).U8(1).Bytes();
        int start=original.AsSpan().IndexOf(mining);
        Check.True(start>=0&&projected.AsSpan().IndexOf("AioliteMining/0/0"u8)>=0);
        original[start+mining.Length-1]=3;
        Check.Bytes(original,projected);
        var setting=new LocalFestivalCalendar.Setting(2532,"scheduled",200,300);
        Check.True(!LocalFestivalCalendar.Enabled(setting,199)&&LocalFestivalCalendar.Enabled(setting,200)&&!LocalFestivalCalendar.Enabled(setting,300));
        var ai=BuildAiOpponent(18,2026,3,1,"阿拉德测试");
        Check.Equal(255,BuildNoti1814([ai,ai,ai]).Length);
        Check.Equal(85,BuildNoti1815(ai).Length);
        Check.Equal(92,BuildNoti1816(ai,1).Length);
        Check.Equal(12,BuildNoti1817(0,0,0).Length);
        return Task.CompletedTask;
    }
    private static async Task Cards()
    {
        await using var f=await Open("mock-battle-cards");
        await f.Store.ReloadFestivalCalendarAsync(default);
        var handler=LocalMockBattleModule.Routes([]).Single().Value;
        async Task Send(int cmd,int p1=0,int p2=0,bool ok=true)
        {
            f.Frames.Clear();
            var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,1760,7,false,Body(cmd,p1,p2),[]);
            Check.True(BodyProbes.For(1760)!.Accepts(packet));
            Check.True(!BodyProbes.For(1760)!.Accepts(packet with {Body=packet.Body[..64]}));
            var result=await handler.HandleAsync(packet,f.Context,default);
            Check.True((result.Outcome=="LocalMockBattleApplied")==ok,result.Outcome+" "+result.Detail);
            var ack=f.Frames.Single(p=>p.Opcode==1760).Body;
            Check.Equal(19,ack.Length);
            Check.Equal(cmd,BitConverter.ToInt32(ack,5));
            Check.True((BitConverter.ToInt32(ack,1)==0)==ok);
        }
        await Send(14);
        var first=f.Frames.Single(p=>p.Opcode==1812).Body;
        Check.Equal(1897,first.Length);
        Check.Equal(500,BitConverter.ToInt32(first));
        Check.Equal(50,BitConverter.ToInt32(first,4));
        Check.Equal(0,BitConverter.ToInt32(first,8));
        await Send(14);
        Check.Equal(2,BitConverter.ToInt32(f.Frames.Single(p=>p.Opcode==1812).Body,8));
        await Send(0,5);
        Check.Equal(1812,(int)f.Frames[0].Opcode);
        Check.Equal(50,BitConverter.ToInt32(f.Frames[0].Body));
        Check.Bytes([0,1,2,3,4],f.Frames[1].Body[9..14]);
        string? saved=f.Document("monster_mock_battle");
        await Send(0,1,ok:false);
        await Send(1,490018568,ok:false);
        Check.True(saved!=null&&saved==f.Document("monster_mock_battle"));
        await Send(5);
        await Send(4,0,1);
        await Send(2,0,ok:false);
        await Send(6,0,1);
        await Send(7);
        Check.Equal(1814,(int)f.Frames.Last().Opcode);
        await Send(8);
        Check.Equal(1815,(int)f.Frames.Last().Opcode);
        await Send(10,1);
        Check.Equal(1816,(int)f.Frames.Last().Opcode);
        await Send(10,0);
        var restored=await f.Store.ReadMockBattleAsync(f.Account,false,default);
        Check.Equal(200,restored.Book.Cards.Length);
        Check.Equal(5,restored.Book.OwnedCardCount());
        Check.Equal(0,(int)restored.Book.AttackDeck[4].CardSlotIdx);
    }
    private static async Task Settlement()
    {
        await using var f=await Open("mock-battle-settlement");
        async Task<LocalMockBattleOutcome> Send(SessionCommand c,bool ok=true)
        {
            var result=(LocalMockBattleOutcome)(await f.Session.SubmitAsync(c)).Outcome!;
            Check.True(ok==result.Accepted,result.Reason??"");
            return result;
        }
        await Send(new LocalMockBattleCommand(Body(0,1)));
        await Send(new LocalMockBattleCommand(Body(5)));
        await Send(new LocalMockBattleCommand(Body(9,4,1)),false);
        var old=await f.Store.ReadMockBattleAsync(f.Account,false,default);
        var daily=LocalMockBattleRules.IncrementAch(old.Book,4,2,true);
        await f.Store.SaveMockBattleAsync(f.Account,old.Previous,daily,default);
        var claimed=await Send(new LocalMockBattleCommand(Body(9,4,1)));
        var potion=LocalItemRules.All(claimed.Assets!).Single(r=>r.Template.TemplateId==StaminaPotion5);
        await Send(new LocalMockBattleCommand(Body(9,4,1)),false);
        var used=await Send(new LocalMockBattlePotion(potion.Slot,potion.InstanceId));
        Check.Equal(55,used.Book!.ActionPoint);
        await Send(new LocalMockBattlePotion(potion.Slot,potion.InstanceId),false);
        await Send(new LocalMockBattleBuy(490018815,1,NolanShopIds[0],NolanNpc),false);
        await Send(new LocalMockBattleEnter(Worlds[1],0),false);
        var entry=await Send(new LocalMockBattleEnter(Worlds[0],0));
        var run=entry.Run!;
        Check.Equal(19,BuildNoti1813(run.Spawns).Length);
        Check.True(run.ClientResult([1])==null);
        await Send(new LocalMockBattleSettle(run,true),false);
        await Send(new LocalMockBattleCommand(Body(2,0)),false);
        foreach(uint victim in run.EnemyActorIds)run.Down(victim);
        var victory=await Send(new LocalMockBattleSettle(run,true));
        Check.True(victory.Book!.StoryCleared[0]);
        Check.Equal(460,victory.Book.MonsterCoin);
        Check.Equal(55,victory.Book.ActionPoint);
        await Send(new LocalMockBattleSettle(run,true),false);
    }
    private static Task Catalog()
    {
        var rng=new Random(31);
        var book=new MockBattleBook().EnsureReady(1,100,"勇士",rng);
        Check.Equal(75,Worlds.Length);
        Check.Equal(61,MapMonsters.Count);
        Check.Equal(40,MonsterMockBattleCN.Cards.Length);
        LocalMockBattlePlan Apply(byte[] body)=>LocalMockBattleRules.Apply(book,body,"account","勇士",[],rng);
        book.Cards[0]=book.Cards[1]=new(6,1,0,0,0);
        var deck=Body(5);
        deck[29]=deck[30]=0;
        Check.True(Apply(deck).Result!=0);
        book=Apply(Body(3,0,1)).Book;
        Check.True(book.Cards[0].StarGrade==2&&book.Cards[1].IsEmpty&&book.MonsterCoin==400);
        book=book with {OrdealToken=100000,MonsterCoin=90000};
        Check.Equal(0,Apply(Body(11,0)).Result);
        book=Apply(Body(13)).Book;
        book=Apply(Body(12)).Book;
        Check.True(Apply(Body(12)).Result!=0);
        var ready=(book with {ActionPoint=19}).EnsureReady(1,3700,"勇士",rng);
        Check.Equal(21,ready.ActionPoint);
        return Task.CompletedTask;
    }
}
