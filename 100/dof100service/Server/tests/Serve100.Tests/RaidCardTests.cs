using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidPackets;

namespace Serve100.Tests;

internal static class RaidCardTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid C651 and N587/588 match CN100 guide vectors, padding and member boundaries",Packets);
        yield return("Raid CH45 Fiend War result at base, C652 and automatic cards use the committed mail",FiendCards);
        yield return("Raid Siroco committed first mail opens after camp, one skip and completion without grants",()=>Flow(false,false));
        yield return("Raid Ozma shared final mail restores roster, skips no rewards and ignores stale reports",()=>Flow(true,true));
        yield return("Raid Ozma chaos loads lots before cards, delays preview and restores the auction cursor",()=>Flow(true,true,auction:true));
        yield return("Raid guide Siroco final mail uses the second movie and the ordinary card group",()=>Flow(false,false,true));
        yield return("Raid guide Ozma terror mail uses the first movie and the ordinary card group",()=>Flow(true,false,true));
        yield return("Raid CH78 timeout plays failure, keeps the raid and projects only committed refunds",GuideFailure);
        yield return("Raid reward roster shows each committed member's own attachments under the assigned actor",Roster);
    }
    private static Task Packets()
    {
        Check.True(!ReadMovieCompleted([0]));Check.True(ReadMovieCompleted([1,..new byte[15]]));
        foreach(byte[] invalid in new byte[][]{[],[2],[1,0,1],new byte[17]})
            Check.Throws<ProtocolException>(()=>ReadMovieCompleted(invalid));
        Check.Bytes(Convert.FromHexString("00000100000000000000"),RewardMovie(true,false,1));
        Check.Bytes(Convert.FromHexString("00010000000000000000"),RewardMovie(true,true,0));
        Check.Bytes(Convert.FromHexString("00017856341200000001"),RewardMovie(false,true,0x12345678));
        Check.Bytes([3,1],RewardState(false,true));Check.Bytes([4,0],RewardState(true,false));
        var member=new LocalRaidCard(2,"AuthProofTwo",[new(10308807,120,2)]);
        byte[] native=Convert.FromHexString("01010200000C0000004175746850726F6F6654776F000100C74C9D00780000020000000000000000");
        Check.Bytes(native[..39],RewardCards(1,[member]));
        var other=new LocalRaidCard(5,"攻坚",[new(7,1),new(15,22)]);
        var cards=RewardCards(3,[member,other]);Check.Equal(39+9+4+32,cards.Length);
        Check.Bytes([3,2],cards[..2]);Check.Bytes([5,0,0,4,0,0,0],cards[39..46]);
        Check.Throws<ProtocolException>(()=>RewardCards(2,[member]));
        Check.Throws<ProtocolException>(()=>RewardCards(3,[member,member]));
        Check.Throws<ProtocolException>(()=>RewardCards(3,[member with {Actor=0}]));
        Check.Throws<ProtocolException>(()=>RewardCards(3,[member with {Name=new string('字',16)}]));
        Check.Throws<ProtocolException>(()=>RewardCards(3,[member with {Items=[new(99,0)]}]));
        return Task.CompletedTask;
    }

    private sealed record Scene(ImmutableArray<IModuleState> StateChanges):SessionCommand,IModuleOutcome
    {public string Status=>"Ready";}
    private sealed class Fixture:ICommandExecutor
    {
        public int Draws;
        public LocalRaidOutcome? Pulse;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is LocalRaidCommand {Action:LocalRaidAction.Pulse}&&Pulse!=null)
                return ValueTask.FromResult(new CommandEffect("LocalRaid",Pulse));
            if(command is LocalRaidAuctionCommand {Settle:false})
            {
                Draws++;
                return ValueTask.FromResult(new CommandEffect("RaidCardDraw",new LocalRaidAuctionOutcome("Drawn",
                    [new(PotionTests.Template(7),2,100),new(PotionTests.Template(15),1,200)])));
            }
            return ValueTask.FromResult(new CommandEffect("RaidCardScene",(Scene)command));
        }
    }
    private static async Task FiendCards()
    {
        Check.Bytes(Convert.FromHexString("00007B04000000000200"),FiendResultMovie(1147,0));
        Check.Equal((byte)5,FiendResultMovie(1147,10)[8]);
        foreach(byte[] bad in new byte[][]{[],[1],[0,0],[1,4],[1,2,0]})
            Check.Throws<ProtocolException>(()=>ReadFiendCard(bad));
        var routes=LocalRaidCardsModule.Routes().ToDictionary(p=>p.Key.Opcode,p=>p.Value);
        foreach(bool guide in new[]{false,true})
        {
            var fixture=new Fixture();
            await using var session=new GameSession(4,fixture);
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(bytes,_)=>{
                frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){ChannelId=45};
            var run=Guid.NewGuid();
            var raid=new LocalRaidState((45u<<16)|1,new(2,"漩涡",guide?(byte)1:(byte)0,0,0,7))
            {
                Instance=Guid.NewGuid(),Timer=new(1,2,1147),
                Classic=new(false,guide){LastRun=run,Cleared=guide?[5356u]:[291100364u,291100339u]}
            };
            var key=LocalClassicRewards.Key(run);
            var mail=LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,key,new("超时空漩涡","攻坚成功","通关",0,
                [new(PotionTests.Template(10306750),10,new(0,0)),new(PotionTests.Template(10309041),10,new(0,0)),
                 new(PotionTests.Template(10308807) with {StackLimit=999},150,new(0,0))]),1234);
            var c=new LocalCharacter(1,0,"勇士",3,100,1,4,new(ImmutableDictionary<string,long>.Empty),1,0,0,0,0,0,PotionTests.Hash)
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Mailbox=mail.Next}};
            var account=new LocalAccountSnapshot("local",session.Id,3,LocalEntryPhase.TownReady,[c],c);
            var input=JsonSerializer.Serialize(new {RunId=run,Raid=raid.Key,CharacterId=1,Dungeon=raid.Classic.Cleared[^1]});
            var output=JsonSerializer.Serialize(new {Elapsed=1147,mail.MailId,raid.Finished});
            var assets=new LocalAssetsSnapshot(session.Id,3,1,4,[]);
            var proof=assets with {Receipts=assets.Receipts.Add(key,new(key,input,output))};
            var field=new LocalChannelState(LocalChannelKind.Fiendwar,true,new(57,31,500,200,0));
            var camp=field with {Position=new(57,guide?(ushort)33:(ushort)2,560,234,0)};
            await session.SubmitAsync(new Scene([account,assets,raid,field,LocalDungeonState.Empty]));
            await LocalRaidCardsModule.StageAsync(context,1,mail.MailId,default);
            await session.SubmitAsync(new Scene([proof]));
            await LocalRaidCardsModule.StageAsync(context,1,mail.MailId,default);
            await session.SubmitAsync(new Scene([camp,new LocalTownRecovery(session.Id,3,1,run)]));
            Check.True(!await LocalRaidCardsModule.ShowAsync(context,2,default)&&frames.Count==0);
            await session.SubmitAsync(new Scene([LocalTownRecovery.Empty]));
            var frozen=session.Snapshot;
            Check.True(await LocalRaidCardsModule.ShowAsync(context,3,default));
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{588,574,1511}));
            Check.Bytes(FiendResultMovie(1147,0),frames[0].Body);Check.Bytes([3,0],frames[1].Body);Check.Bytes([3,0,1],frames[2].Body);
            frames.Clear();
            async Task Send(ushort op,byte[] body)
                =>await routes[op].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,op,42,false,body,[]),context,default);
            if(!guide)
            {
                await Send(651,[0]);await Send(651,[1]);
                Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{651,586,651}));
                frames.Clear();
                await Send(652,[1,2]);
                Check.Bytes([1],frames[^1].Body);
            }
            else await LocalRaidCardsModule.RevealDueAsync(context,DateTimeOffset.UtcNow.AddSeconds(21),default);
            byte slot=guide?(byte)0:(byte)2;
            Check.Bytes(RewardCards(1,[new(1,c.Name,[new(10306750,10),new(10309041,10),new(10308807,150)],slot,c.Job)]),
                frames.Single(f=>f.Opcode==587).Body);
            Check.Bytes([4,0],frames.Single(f=>f.Opcode==574).Body);
            frames.Clear();
            await LocalRaidCardsModule.RevealDueAsync(context,DateTimeOffset.UtcNow.AddMinutes(1),default);
            await Send(652,[1,slot]);Check.Bytes([1],frames.Single().Body);
            frames.Clear();await Send(652,[1,3]);Check.Bytes(Rejected(18),frames.Single().Body);
            Check.True(ReferenceEquals(frozen,session.Snapshot)&&fixture.Draws==0);
            await session.SubmitAsync(new Scene([LocalRaidState.Empty]));
            frames.Clear();await Send(652,[1,slot]);Check.Bytes(Rejected(18),frames.Single().Body);
        }
    }

    private static async Task GuideFailure()
    {
        var handler=LocalRaidCardsModule.Routes().Single(r=>r.Key.Opcode==MovieReportOpcode).Value;
        foreach(bool paid in new[]{false,true})
        {
            var fixture=new Fixture();
            await using var session=new GameSession(4,new LocalMailboxPresentationExecutor(fixture));
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(bytes,_)=>{
                frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){ChannelId=78};
            var team=new LocalRaidState((78u<<16)|3,new(7,"攻坚",1,0,0,7))
                {Instance=Guid.NewGuid(),Timer=new(1,2,3595),GuideDeaths=3};
            var ended=team with {Timer=new(1,2,3600)};
            var channel=new LocalChannelState(LocalChannelKind.Ozma,true,new(98,2,560,376,0));
            var c=new LocalCharacter(1,0,"勇士",1,100,1,4,new(ImmutableDictionary<string,long>.Empty),1,0,0,0,0,0,PotionTests.Hash)
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true}};
            var account=new LocalAccountSnapshot("local",session.Id,3,LocalEntryPhase.TownReady,[c],c);
            var assets=new LocalAssetsSnapshot(session.Id,3,1,4,[]);
            await session.SubmitAsync(new Scene([account,assets,team,channel,LocalDungeonState.Empty]));
            if(paid)
            {
                var mail=LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"raid:refund",new("攻坚战","退票","超时",0,
                    [new(PotionTests.Template(7),1,new(0,0))]),1234);
                c=c with {Gameplay=c.Gameplay with {Mailbox=mail.Next}};
                account=account with {Characters=[c],Selected=c};
            }
            fixture.Pulse=new("GuideFailed",c,team.Key,ended,channel){Account=paid?account:null,Assets=paid?assets:null};
            await LocalRaidModule.PulseAsync(context,team,default);
            ushort[] order=paid?[588,572,584,574,2066,13,99]:[588,572,584,574,2066];
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(order));
            Check.True(frames.All(f=>f.Class==0));
            Check.Bytes(Convert.FromHexString("0100100E000003000000"),frames[0].Body);
            Check.Bytes(Convert.FromHexString("001051E3F5050052E3F5050053E3F5050054E3F5050256E3F5050257E3F5050258E3F5050259E3F505025BE3F505025CE3F505025DE3F505025EE3F505020F8AD71700108AD71702118AD71702128AD7170000000000"),frames[1].Body);
            Check.Bytes(new byte[5],frames[2].Body);
            Check.Bytes([3,0],frames[3].Body);Check.Bytes(GuideSanity(1),frames[4].Body);
            if(paid){Check.Bytes(LocalAssetsModule.BagPacket(assets),frames[5].Body);Check.Bytes([1,0],frames[6].Body);}
            var before=session.Snapshot;
            async Task Report()
            {
                frames.Clear();
                await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,651,42,false,[1,..new byte[7]],[]),context,default);
            }
            await Report();
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{651,574}));
            Check.Equal((byte)1,frames[0].Class);Check.Bytes([1],frames[0].Body);Check.Bytes([3,0],frames[1].Body);
            await Report();Check.Bytes([1],frames.Single().Body);
            Check.True(ReferenceEquals(before,session.Snapshot)&&session.Snapshot.Get<LocalRaidState>()==ended);
            Check.Equal(0,fixture.Draws);
            await session.SubmitAsync(new Scene([LocalRaidState.Empty]));
            await Report();Check.Bytes([0,19,0],frames.Single().Body);
        }
    }

    private static async Task Flow(bool ozma,bool shared,bool guide=false,bool auction=false)
    {
        var fixture=new Fixture();
        await using var session=new GameSession(4,fixture);
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>{
            frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){ChannelId=ozma?(guide?78:76):(guide?68:67)};
        var handler=LocalRaidCardsModule.Routes().Single(r=>r.Key.Opcode==MovieReportOpcode).Value;
        var run=Guid.NewGuid();uint key=(uint)(context.ChannelId<<16)|3u;
        uint dungeon=ozma?(guide?LocalOzmaRun.Terror:100000610u):(guide?100000411u:100000246u);
        bool final=ozma!=guide;
        var team=new LocalRaidState(key,new(ozma?(byte)7:(byte)6,"攻坚",guide?(byte)1:(byte)0,0,0,7))
        {
            Timer=new(1,2,0),Instance=Guid.NewGuid(),
            Guide=ozma?new(){Normal=!guide,LastRun=run,Cleared=[guide?LocalOzmaRun.Fork:100000601u,dungeon]}:new(),
            Siroco=ozma?null:new(guide){LastRun=run,Cleared=guide?[100000401,dungeon]:
                [100000231,100000232,100000233,100000234,100000238,100000239,100000240,100000245,dungeon]}
        };
        var channel=new LocalChannelState(ozma?LocalChannelKind.Ozma:LocalChannelKind.Siroco,true,
            new(ozma?(ushort)98:(ushort)83,2,550,300,0));
        if(auction)team=team with {Guide=team.Guide with {Cleared=[100000595,100000601,dungeon]}};
        string delivery=ozma?LocalOzmaRun.Key(run):LocalSirocoRun.Key(run);
        var mail=LocalMailboxRules.Deliver(2,LocalMailboxState.Empty,delivery,new("攻坚战","阶段奖励","通关",0,
            [new(PotionTests.Template(7),1,new(0,0)),new(PotionTests.Template(15),22,new(0,0))]),1234);
        var stats=new[]{"hp_max","mp_max","strength","vitality","intelligence","spirit","fire_resistance","water_resistance",
            "dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed",
            "cast_speed","hit_recovery","jump_power","weight"}.ToImmutableDictionary(key=>key,_=>100L);
        var c=new LocalCharacter(2,0,"勇士",1,100,1,4,new(stats),1,0,0,0,0,0,PotionTests.Hash)
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Mailbox=mail.Next}};
        var account=new LocalAccountSnapshot("local",session.Id,3,LocalEntryPhase.TownReady,[c],c);
        var assets=new LocalAssetsSnapshot(session.Id,3,2,4,[]);
        string input=shared
            ?JsonSerializer.Serialize(new {RunId=run,Raid=key,CharacterId=2,Dungeon=dungeon,team.Instance,Winner=3})
            :JsonSerializer.Serialize(new {RunId=run,Raid=key,CharacterId=2,Dungeon=dungeon});
        string result=JsonSerializer.Serialize(new {Elapsed=218,mail.MailId,team.Finished});
        var proof=assets with {Receipts=assets.Receipts.Add(delivery,new(delivery,input,result))};
        async Task Report(byte[] body,params ushort[] expected)
        {
            frames.Clear();
            await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,651,42,false,body,[]),context,default);
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(expected));
            Check.Equal((byte)1,frames[0].Class);Check.True(frames.Skip(1).All(f=>f.Class==0));
            Check.True(frames.All(f=>f.Sequence==42));
        }
        await session.SubmitAsync(new Scene([account,assets,team,channel,LocalDungeonState.Empty]));
        await LocalRaidCardsModule.StageAsync(context,1,mail.MailId,default);
        Check.True(!await LocalRaidCardsModule.ShowAsync(context,1,default));
        await Report([1],651);Check.Bytes([0,19,0],frames[0].Body);
        frames.Clear();
        var wrong=JsonSerializer.Serialize(new {Elapsed=218,MailId=mail.MailId+1,team.Finished});
        await session.SubmitAsync(new Scene([assets with {Receipts=assets.Receipts.Add(delivery,new(delivery,input,wrong))}]));
        await LocalRaidCardsModule.StageAsync(context,1,mail.MailId,default);
        await session.SubmitAsync(new Scene([proof]));
        await LocalRaidCardsModule.StageAsync(context,1,mail.MailId+1,default);
        Check.True(!await LocalRaidCardsModule.ShowAsync(context,1,default));Check.Equal(0,frames.Count);
        var pending=new LocalTownRecovery(session.Id,3,2,run);
        await session.SubmitAsync(new Scene([pending]));
        await LocalRaidCardsModule.StageAsync(context,1,mail.MailId,default);
        Check.True(!await LocalRaidCardsModule.ShowAsync(context,1,default));Check.Equal(0,frames.Count);
        await session.SubmitAsync(new Scene([LocalTownRecovery.Empty]));
        var shown=DateTimeOffset.UtcNow;
        Check.True(await LocalRaidCardsModule.ShowAsync(context,2,default));
        ushort[] order=auction?[577,578,2068,2069,588,587,574]:ozma&&final?[577,578,588,587,574]:[588,587,574];
        Check.True(frames.Select(f=>f.Opcode).SequenceEqual(order));
        if(auction)
        {
            Check.Bytes(AuctionItems([(7,2),(15,1)]),frames[2].Body);
            Check.Bytes(AuctionJoin([(2,true)]),frames[3].Body);
        }
        var before=session.Snapshot;
        Check.Bytes(RewardMovie(ozma,final,218),frames[^3].Body);
        Check.Bytes(RewardCards(3,[new(2,"勇士",[new(7,1),new(15,22)])]),frames[^2].Body);
        Check.Bytes(RewardState(false,final),frames[^1].Body);
        frames.Clear();Check.True(await LocalRaidCardsModule.ShowAsync(context,3,default));Check.Equal(0,frames.Count);
        await Report([2],651);Check.Bytes([0,19,0],frames[0].Body);
        await Report([0],651,586);Check.Bytes([1],frames[0].Body);Check.Bytes([],frames[1].Body);
        await Report([0],651);Check.Bytes([1],frames[0].Body);
        // 第一阶段翻牌完成后进入准备，再次 C658 后恢复战况和场景。
        bool phaseWait=!final&&team.BoardPhase==1;
        if(phaseWait)
        {
            await Report([1,0,0],651,574,584,574);
            Check.Bytes(new PacketWriter(5).U8(1).I32(300).Bytes(),frames[2].Body);Check.Equal((byte)5,frames[3].Body[0]);
        }
        else await Report([1,0,0],651,574);
        Check.Bytes([1],frames[0].Body);Check.Bytes(RewardState(true,final),frames[1].Body);
        await Report([1],651);Check.Bytes([1],frames[0].Body);
        frames.Clear();await LocalRaidCardsModule.StageAsync(context,4,mail.MailId,default);Check.Equal(0,frames.Count);
        Check.True(!await LocalRaidCardsModule.ShowAsync(context,4,default));
        Check.Equal(run,LocalRaidCardsModule.CompletedRun(session));
        frames.Clear();
        await LocalRaidCardsModule.RejoinAsync(context,run,5,default);
        Check.Equal(0,frames.Count);
        Check.True(ReferenceEquals(before,session.Snapshot));
        Check.Equal(auction?1:0,fixture.Draws);
        if(phaseWait)
        {
            await LocalRaidModule.BoardAsync(context,0,default,changed:true);
            Check.Equal(0,frames.Count);
            Check.True(await LocalRaidModule.TryStartPhaseAsync(context,43,default));
            Check.True(frames[0] is {Opcode:658,Class:1,Sequence:43}&&frames[1].Opcode==578);
            Check.True(frames.Any(f=>f.Opcode==572)&&frames[^2].Opcode==23&&frames[^1].Opcode==24);
            Check.True(!await LocalRaidModule.TryStartPhaseAsync(context,44,default));
            Check.True(ReferenceEquals(before,session.Snapshot));
        }
        if(auction)
        {
            await LocalRaidAuctionModule.PulseAsync(context,shown.AddSeconds(20),default);
            Check.Equal(0,frames.Count);
            var preview=DateTimeOffset.UtcNow.AddSeconds(21);
            await LocalRaidAuctionModule.PulseAsync(context,preview,default);
            Check.Equal((ushort)574,frames.Single().Opcode);
            Check.Bytes(AuctionState(AuctionScene.Preview),frames[0].Body);
            frames.Clear();
            await LocalRaidAuctionModule.PulseAsync(context,preview.AddSeconds(29),default);
            Check.Equal(0,frames.Count);
            await LocalRaidAuctionModule.PulseAsync(context,preview.AddSeconds(30),default);
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{574,2067}));
            Check.Bytes(AuctionState(AuctionScene.Bidding),frames[0].Body);
            Check.Bytes(AuctionStart(7,100),frames[1].Body);
            frames.Clear();
            await LocalRaidAuctionModule.PulseAsync(context,preview.AddSeconds(45),default);
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{1901,574}));
            Check.Bytes(AuctionUpdate(0,"",0,0,AuctionStatus.Unsold),frames[0].Body);
            Check.Bytes(AuctionState(AuctionScene.Intermission),frames[1].Body);
            frames.Clear();
            await using var rejoined=new GameSession(4,fixture);
            var fresh=context with {Session=rejoined};
            await rejoined.SubmitAsync(new Scene([account with {OwnerGuid=rejoined.Id},proof with {Owner=rejoined.Id},
                team,channel,LocalDungeonState.Empty]));
            await LocalRaidCardsModule.RejoinAsync(fresh,run,6,default);
            await LocalRaidAuctionModule.PulseAsync(fresh,preview.AddSeconds(46),default);
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{2068,2069,574,574,2067,1901,574}));
            frames.Clear();
            await LocalRaidCardsModule.RejoinAsync(fresh,run,7,default);
            Check.Equal(0,frames.Count);
            await LocalRaidAuctionModule.PulseAsync(fresh,preview.AddSeconds(60),default);
            Check.Bytes(AuctionStart(15,200),frames[1].Body);
            Check.Equal(1,fixture.Draws);
        }
        await session.SubmitAsync(new Scene([LocalRaidState.Empty]));
        await Report([1],651);Check.Bytes([0,19,0],frames[0].Body);
    }

    private static async Task Roster()
    {
        var run=Guid.NewGuid();
        const uint dungeon=100000601;
        var team=new LocalRaidState((76u<<16)|3,new(7,"攻坚",0,0,0,7))
        {
            Instance=Guid.NewGuid(),Timer=new(1,2,0),Guide=new(){Normal=true,LastRun=run,Cleared=[dungeon]}
        };
        string key=LocalOzmaRun.Key(run);
        await using var first=new GameSession(4,new Fixture());
        await using var second=new GameSession(4,new Fixture());
        async Task<RouteContext> Member(GameSession session,ushort id,string name,uint item)
        {
            var mail=LocalMailboxRules.Deliver(id,LocalMailboxState.Empty,key,new("攻坚战","阶段奖励","通关",0,
                [new(PotionTests.Template(item),1,new(0,0))]),1234);
            var c=new LocalCharacter(id,0,name,1,100,1,4,new(ImmutableDictionary<string,long>.Empty),1,0,0,0,0,0,PotionTests.Hash)
                {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Mailbox=mail.Next}};
            var account=new LocalAccountSnapshot(name,session.Id,3,LocalEntryPhase.TownReady,[c],c);
            var assets=new LocalAssetsSnapshot(session.Id,3,id,4,[]);
            string input=JsonSerializer.Serialize(new {RunId=run,Raid=team.Key,CharacterId=id,Dungeon=dungeon,team.Instance});
            string result=JsonSerializer.Serialize(new {Elapsed=38,mail.MailId,team.Finished});
            await session.SubmitAsync(new Scene([account,assets with {Receipts=assets.Receipts.Add(key,new(key,input,result))},team]));
            return new(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask){ChannelId=76};
        }
        var a=await Member(first,2,"甲",7);var b=await Member(second,3,"乙",15);
        var rows=LocalRaidCardsModule.CardRows(team,[(a,12),(b,16)]);
        Check.Bytes(RewardCards(3,[new(12,"甲",[new(7,1)]),new(16,"乙",[new(15,1)])]),RewardCards(3,rows));
        await second.SubmitAsync(new Scene([team with {Instance=Guid.NewGuid()}]));
        rows=LocalRaidCardsModule.CardRows(team,[(a,12),(b,16)]);
        Check.Equal(1,rows.Count);Check.Equal((ushort)12,rows[0].Actor);
    }
}
