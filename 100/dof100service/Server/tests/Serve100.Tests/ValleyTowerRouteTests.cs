using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>亡者峡谷四座塔从选图到回城的完整 TCP 收发。</summary>
internal static class ValleyTowerRouteTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Valley tower packet bodies keep the client field order",Packets);
        yield return("Endless altar TCP runs fifteen rounds then settles and three daily entries reset at six",Endless);
        yield return("Ultimate altar TCP waits for the choice each round and settles after seven",Ultimate);
        yield return("Grief tower TCP pays the floor once then shows 1255 and returns by itself",Grief);
        yield return("Grave tower TCP climbs floors in one run and mails the committed coins",Grave);
        yield return("Grave tower TCP reaches the summit and still counts a kill made after the countdown",GraveSummit);
        yield return("Dazzlement TCP keeps its variant clears one floor a day and pays the box once",Dazzlement);
    }

    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>LocalValleyTowerRules.Gate;
    }
    // 悲叹之塔的入场仍走普通目录，其余三种由 LocalValleyTowerExecutor 自己开局。
    private sealed class Dungeons:ILocalDungeonCatalog
    {
        private readonly ILocalDungeonCatalog grief=GriefTests.Catalog();
        public ImmutableArray<uint> Available(int gate,byte level)=>[];
        public ImmutableArray<uint> AvailableForCharacter(int gate,LocalCharacter character)=>gate!=LocalValleyTowerRules.Gate?[]
            :[..grief.AvailableForCharacter(gate,character),..LocalValleyTowerRules.DirectoryIds.Where(id=>LocalValleyTowerRules.Allowed(character,id)),LocalGraveRules.Dungeon];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>grief.Get(gate,id,level);
        public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter character,uint questHint,ImmutableArray<ushort> quests,
            byte difficulty,uint seed,ushort stage)=>grief.GetForCharacter(gate,id,character,questHint,quests,difficulty,seed,stage);
    }
    private sealed class Clock:TimeProvider
    {
        public long At;
        public override DateTimeOffset GetUtcNow()=>DateTimeOffset.UtcNow.AddMilliseconds(Interlocked.Read(ref At));
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>1000+Interlocked.Read(ref At);
        public void Add(TimeSpan time)=>Interlocked.Add(ref At,(long)time.TotalMilliseconds);
    }
    private sealed class Roll:Random
    {
        public override int Next(int maxValue)=>0;
        public override int Next(int minValue,int maxValue)=>minValue;
    }

    /// <summary>第一张是金币，其余各一件票券；同时核对等级、轮数和击杀权重。</summary>
    private sealed class Prizes:ILocalAltarPrizeCatalog
    {
        public const uint Gold=70000,Item=10160999;
        public int Draws;
        public LocalAltarPrizePlan Draw(byte level,int round,int rounds,uint weightedKills,DateTimeOffset now,Random random)
        {
            Draws++;Check.Equal(rounds==15?(byte)60:(byte)70,level);Check.Equal(rounds,round);Check.True(weightedKills>=(uint)rounds);
            return LocalAltarPrizePlan.Create([(Gold,null),(0,LocalGiftBoxRules.Grant(GriefTests.Ticket(Item),2,now))]);
        }
    }

    private sealed class Play(string name,bool full=false,bool nativeNotices=false):IAsyncDisposable
    {
        public readonly Clock Time=new();
        public readonly Prizes Altar=new();
        private readonly MemorySink sink=new();
        private readonly Socket client=new(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        private LocalEntryModule? entry;
        private LocalGmOperatorService? announcements;
        private TcpServer? server;
        private GameSession? owner;
        private ushort seq;
        public readonly List<ushort> Skipped=[];
        public QuestCinematicTests.Fixture Data=null!;
        public SessionSnapshot Now=>owner!.Snapshot;
        public LocalValleySession Run=>LocalValleySession.Of(Now)??throw new InvalidOperationException("No valley run");
        public LocalDungeonState Dungeon=>Now.Get<LocalDungeonState>()!;
        public LocalAssetsSnapshot Assets=>Now.Get<LocalAssetsSnapshot>()!;
        public LocalAccountSnapshot Account=>Now.Get<LocalAccountSnapshot>()!;
        public uint Has(uint item)=>(uint)LocalItemRules.All(Assets).Where(i=>i.Template.TemplateId==item).Sum(i=>i.Count);
        public string Trace=>string.Join(",",sink.Traces.TakeLast(12).Select(row=>row.Outcome+":"+row.Detail));

        public async Task<Play> Start()
        {
            Data=await QuestCinematicTests.Fixture.Create(name);
            await Data.Save(Data.Account.Selected! with {Level=110});await Data.Position(40,0,845,155);
            var ticket=GriefTests.Ticket(1);int first=LocalItemRules.BagFirstSlot(ticket),last=LocalItemRules.BagLastSlot(ticket,Data.Assets);
            int free=last-first+1-LocalItemRules.All(Data.Assets).Count(i=>i.Location==0&&i.Slot>=first&&i.Slot<=last);
            ImmutableArray<LocalAssetGrant> bag=full?[..Enumerable.Range(0,free).Select(i=>LocalGiftBoxRules.Grant(GriefTests.Ticket((uint)(900000+i)),1,DateTimeOffset.UtcNow))]:[];
            var plan=LocalAssetMutations.PlanChange(Data.Account,Data.Assets,[],bag,new(Coin:3));
            using(var write=await Data.Store.PrepareGameplayChangeAsync(Data.Account,Data.Assets,Data.Account.Selected!,plan,default))
            {write.Commit();Data.Account=write.ProposedAccount;}
            await Data.Store.ReleaseOwnerAsync(Data.Account.OwnerGuid,default);
            var towns=new Towns();var quests=Data.Catalog;
            if(nativeNotices)announcements=new(Program.Work,new(["local"]),NullLogger<LocalGmOperatorService>.Instance,
                route:session=>server?.GameRoute(session));
            entry=new(Data.Store,System.Text.Encoding.UTF8.GetBytes("[server]\n0\n19 `#ch.19` 22 `synthetic`\n[/server]\n"),()=>server!.GamePort);
            GameSession NewOwner()
            {
                ICommandExecutor executor=new LocalEntryExecutor(Data.Store,new LocalEntryTests.SyntheticTemplates(),towns);
                executor=new LocalQuestsExecutor(Data.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),GriefTests.Ticket,executor,towns,delegatedCombat:true);
                executor=new LocalDungeonExecutor(Data.Store,towns,new Dungeons(),executor,Data.Store,quests,true);
                executor=new LocalRevivalExecutor(Data.Store,executor);
                executor=new LocalValleyTowerExecutor(Data.Store,quests,GriefTests.Ticket,executor,Time,new Roll(),Altar);
                owner=new(8,new ChannelEntryExecutor(new LocalMailboxPresentationExecutor(executor)));
                announcements?.Register(owner);
                return owner;
            }
            var routes=LocalDungeonSettlementModule.Routes(LocalDungeonDropsModule.Routes(LocalDungeonCombatModule.Routes(
                new LocalQuestsModule(quests,LocalAssetsModule.ProjectGameplayAsync).Routes(entry.Routes())
                    .Concat(LocalCommerceModule.Routes()).Concat(LocalPotionModule.Routes()),quests)));
            routes=LocalRevivalModule.Routes(LocalValleyTowerModule.Routes(routes,quests,announcements:announcements),quests);
            server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),sink,NullLogger.Instance,NewOwner,
                new LocalDeathLifecycle(entry,timeProvider:Time));
            await server.StartAsync();
            await client.ConnectAsync(IPAddress.Loopback,server.GamePort);await LocalEntryTests.ReadLogin(client,server.GamePort);
            await Send(4,[0,0]);await Until(1,4);
            Check.Bytes(LocalValleyTowerPackets.Count(11006,3),await Until(0,537));
            await Send(120,[]);await Until(1,120);await Send(120,[]);await Until(1,120);
            return this;
        }
        public Task Send(ushort opcode,byte[] body)=>LocalEntryTests.Send(client,opcode,body,++seq);
        public async Task<byte[]> Until(byte kind,ushort opcode)
        {
            Skipped.Clear();
            try
            {
                for(int i=0;i<80;i++)
                {
                    var frame=await LocalEntryTests.Read(client);
                    if(kind==frame.Class&&opcode==frame.Opcode&&(frame.Sequence==seq||frame.Sequence==0))return frame.Body;
                    if(frame.Class==0)Skipped.Add(frame.Opcode);
                }
                throw new InvalidOperationException("Frame budget exhausted");
            }
            catch(Exception error){throw new InvalidOperationException($"Expected {kind}/{opcode} after request {seq}, saw {string.Join('/',Skipped)}: {Trace}",error);}
        }
        /// <summary>打开选图界面，返回两座祭坛的剩余次数。</summary>
        public async Task<(byte Endless,byte Ultimate)> Select()
        {
            await Send(15,new byte[4]);
            var endless=await Until(0,537);var ultimate=await Until(0,537);await Until(0,27);
            return (endless[4],ultimate[4]);
        }
        public async Task Enter(uint dungeon,bool admitted=true,byte difficulty=0)
        {
            var body=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(body,dungeon);body[4]=difficulty;body[9]=body[10]=255;
            await Send(16,body);
            byte[] reply=await Until(1,16);
            Check.True(reply[0]==(admitted?1:0),$"Enter {dungeon}: {Trace}");
        }
        public async Task Load()
        {
            await Send(37,new byte[8]);await Until(0,3);
            Check.Equal(LocalDungeonPhase.Ready,Dungeon.Phase);
        }
        public async Task Die(ushort actor)
        {
            var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),Account.Selected!.Id);
            await Send(39,body);await Until(0,38);
        }
        public Task Move(byte x,byte y){var body=new byte[64];body[0]=x;body[1]=y;return Send(45,body);}
        /// <summary>等服务端自己发起的回城，再确认落点。</summary>
        public async Task Returned(TimeSpan after)
        {
            Time.Add(after-TimeSpan.FromMilliseconds(1));await Task.Delay(600);
            Check.True(Dungeon.Definition is not null,"Returned before the result page closed");
            Time.Add(TimeSpan.FromMilliseconds(1));
            await Town();
        }
        /// <summary>排名页先到，奖励页在 8 秒后由服务端补上，且只发一次。</summary>
        public async Task<byte[]> PrizePage()
        {
            await Send(46,new byte[42]);
            Time.Add(TimeSpan.FromMilliseconds(7999));await Task.Delay(600);Check.True(!Run.PrizeShown,"Prize page arrived before the ranking page closed");
            Time.Add(TimeSpan.FromMilliseconds(1));var page=await Until(0,209);
            Check.True(!Skipped.Any(op=>op is 34 or 35 or 209 or 261));Check.Equal(1,Altar.Draws);
            return page;
        }
        public async Task Town()
        {
            await Until(0,24);
            Check.True(LocalValleySession.Of(Now) is null);
            await Send(35,new PacketWriter().U16(845).U16(155).U8(5).U16(100).Bytes());await Until(0,537);
            Check.Equal(LocalEntryPhase.TownReady,Account.Phase);
        }
        public async Task KillWave()
        {
            // 普通倒地走 C39，成组上报走 C255，两种都要能推进轮次。
            var living=Run.Living.Keys.Order().ToArray();
            await Die(living[0]);
            if(living.Length==1)return;
            await Die(living[0]);
            if(living.Length%2==0){foreach(ushort actor in living[1..])await Die(actor);return;}
            foreach(var part in living[1..].Chunk(40))
            {
                var writer=new PacketWriter().U8((byte)part.Length);
                foreach(ushort actor in part)writer.U16(actor);
                await Send(LocalValleyTowerPackets.AltarKill,writer.Bytes());
            }
        }
        /// <summary>不发任何请求，等间歇到时由服务端刷怪；到时前不能提前刷。</summary>
        public async Task<int> TimedWave(uint interval)
        {
            Time.Add(TimeSpan.FromMilliseconds(interval-1));await Task.Delay(600);Check.True(Run.Living.IsEmpty,"Wave spawned before the interval ended");
            Time.Add(TimeSpan.FromMilliseconds(1));return await Wave();
        }
        public async Task<int> Wave()
        {
            var round=await Until(0,214);Check.Equal((byte)(Run.Round+1),round[1]);
            var wave=await Until(0,210);int count=BinaryPrimitives.ReadUInt16LittleEndian(wave);
            Check.Equal(4+17*count,wave.Length);Check.Equal(Run.Living.Count,count);
            // 只有本房间最后一轮才允许客户端开门。
            bool last=Run.Ultimate?Run.Round==6:Run.Round is 4 or 9 or 14;
            Check.Equal(last,BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(wave.Length-2))==0);
            Check.True(count>0&&Run.Living.Keys.All(a=>a>401));
            return count;
        }
        public async ValueTask DisposeAsync()
        {client.Dispose();if(server is not null)await server.DisposeAsync();entry?.Dispose();announcements?.Dispose();}
    }

    private static Task Packets()
    {
        Check.Bytes([0xFE,0x2A,0,0,2,255],LocalValleyTowerPackets.Count(11006,2));
        Check.Bytes([232,3,0,0,50,0,1,3,0,0,0,4,0,0,0],LocalValleyTowerPackets.Grief(1000,50,[(3,4)]));
        Check.Bytes(Convert.FromHexString("0B0D0002000000B0B204000000BCD7D2D234"),LocalEntryPackets.GriefNotice(13,"安","甲乙"));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.GriefNotice(0,"安","甲乙"));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.GriefNotice(1," ","甲乙"));
        Check.Bytes([1,0,9,0,0,0,2,1,3,0,0,0,0,0,0],LocalValleyTowerPackets.Room(1,3,9));
        Check.Bytes([2,136,19,0,0],LocalValleyTowerPackets.Interval(2,5000));
        Check.Bytes([1,0,7,146,1,100,0,0,0,3,60,5,0,10,0,20,0,0,0,0,0],LocalValleyTowerPackets.Wave([new(7,402,100,3,60,5,10,20,0)],true));
        Check.Bytes([15,15,2,0,0,0,0,5,0,0,0,9,0,0,0,1,0,0,0,0,0,0],LocalValleyTowerPackets.Prize(15,15,[(0,5),(9,1)]));
        Check.Throws<ProtocolException>(()=>LocalValleyTowerPackets.Prize(15,15,[]));
        Check.Bytes([1,0],LocalValleyTowerPackets.Wave([new(7,402,100,3,60,5,10,20,0)],false)[^2..]);
        Check.Equal(243,LocalValleyTowerPackets.GraveMembers([("甲",12)],900,0).Length);
        Check.Bytes([0,0],LocalValleyTowerPackets.GraveBinding([]));
        Check.Bytes([1,0,10,0,0,0,5,0,3,0,0,0,0xE7,0x94,0xB2,0,0,0,0],LocalValleyTowerPackets.GraveBinding([(5,"甲")]));
        var cleared=LocalValleyTowerPackets.GraveCleared("甲",10,12,300,[(7,2),(7,0),(8,1)]);
        Check.Equal(60,cleared.Length);Check.Equal((byte)10,cleared[36]);Check.Equal((byte)12,cleared[37]);
        Check.Bytes([7,0,0,0,8,0,0,0],cleared[42..50]);Check.Bytes([2,0,1,0],cleared[54..58]);
        Check.Equal(55,LocalValleyTowerPackets.GraveResult(1,[9,0,0,0,0,0]).Length);
        var window=LocalValleyTowerPackets.DazzlementWindow(3,true,false,false,
            [new(false,true,1,4),new(true,true,2,1),new(false,false,0,0),new(false,false,0,0)],[(2,1,true),(5,6,false)]);
        Check.Equal(12+40+2+16,window.Length);
        Check.Bytes([255,255,255,255,0,0,0,0,5,0,0,0,6,0,0,0],window[^16..]);
        Check.True(LocalValleyTowerPackets.ReadKills([2,146,1,147,1]).SequenceEqual(new ushort[]{402,403}));
        Check.Throws<ProtocolException>(()=>LocalValleyTowerPackets.ReadKills([2,146,1]));
        Check.Throws<ProtocolException>(()=>LocalValleyTowerPackets.ReadChoice([3]));
        Check.Throws<ProtocolException>(()=>LocalValleyTowerPackets.ReadClaim(new byte[33]));
        for(int floor=1;floor<=100;floor++)
        {
            var room=LocalGraveRunRules.Room(floor,5);
            Check.Equal((byte)(floor%10==0?3:floor%10%3==0?2:0),room.Monsters.Single().Type);
            Check.Equal(floor==100?0:10-(floor-1)%10,(int)room.Y);
        }
        // 每张地图每一轮都必须能刷出怪，选择轮的两个选项也一样。
        foreach(var (map,rounds) in LocalAltarWaves.Maps)
        {
            Check.Equal(map==17030?7:5,rounds.Length);
            for(int i=0;i<rounds.Length;i++)
                foreach(byte choice in map==17030&&i is >=1 and <=5?new byte[]{1,2}:[0])
                    Check.True(rounds[i].Any(r=>r.Choice==0||r.Choice==choice),$"Map {map} round {i+1} choice {choice} is empty");
        }
        return Task.CompletedTask;
    }

    private static async Task Endless()
    {
        await using var play=await new Play("valley-endless").Start();
        Check.Equal(((byte)3,(byte)3),await play.Select());
        await play.Enter(11006);long gold=play.Assets.Gold;
        var room=await play.Until(0,211);Check.Equal((byte)0,room[0]);Check.Equal(play.Dungeon.Room!.MapId,BinaryPrimitives.ReadUInt32LittleEndian(room.AsSpan(8)));
        Check.Bytes(LocalValleyTowerPackets.Count(11006,2),await play.Until(0,537));
        Check.Bytes(LocalValleyTowerPackets.Count(11007,3),await play.Until(0,537));
        await play.Load();
        for(int round=1;round<=15;round++)
        {
            var wait=await play.Until(0,215);Check.Equal((byte)round,wait[0]);
            // 客户端只在进房后的第一轮请求开始。
            if(round%5==1){await play.Send(LocalValleyTowerPackets.AltarReady,[]);await play.Wave();}
            else await play.TimedWave(3000);
            if(round==2)
            {
                // 迟到的请求和已经走完的间歇都不能再刷一批怪。
                play.Time.Add(TimeSpan.FromSeconds(10));await Task.Delay(600);
                int living=play.Run.Living.Count;
                await play.Send(LocalValleyTowerPackets.AltarReady,[]);await Task.Delay(100);Check.Equal(living,play.Run.Living.Count);
            }
            if(round==15)play.Time.Add(TimeSpan.FromSeconds(90));
            await play.KillWave();
            if(round%5!=0||round==15)continue;
            await play.Move((byte)(round/5),0);Check.Equal((byte)1,(await play.Until(1,45))[0]);
            Check.Equal((byte)(round/5),(await play.Until(0,211))[0]);
            await play.Load();
        }
        await play.Until(0,31);
        var best=await play.Until(0,208);Check.Equal(24,best.Length);Check.Equal(136000u,BinaryPrimitives.ReadUInt32LittleEndian(best));
        Check.Equal(15u,BinaryPrimitives.ReadUInt32LittleEndian(best.AsSpan(4)));Check.Equal(136000u,BinaryPrimitives.ReadUInt32LittleEndian(best.AsSpan(8)));
        Check.Equal(2u,play.Has(Prizes.Item));Check.Equal((long)Prizes.Gold,play.Assets.Gold-gold);
        Check.Bytes(LocalValleyTowerPackets.Prize(15,15,[(0,Prizes.Gold),(Prizes.Item,2)]),await play.PrizePage());
        await play.Returned(TimeSpan.FromSeconds(14));
        Check.True(!play.Skipped.Contains((ushort)209));Check.Equal(2u,play.Has(Prizes.Item));Check.Equal((long)Prizes.Gold,play.Assets.Gold-gold);
        // 中途放弃也占一次；第四次拒绝并重发 0 次。
        for(byte left=1;left<255;left--)
        {
            Check.Equal((byte)(left+1),(await play.Select()).Endless);
            await play.Enter(11006);await play.Until(0,211);Check.Equal(left,(await play.Until(0,537))[4]);
            await play.Load();await play.Send(42,[]);await play.Town();
            if(left==0)break;
        }
        Check.Equal(((byte)0,(byte)3),await play.Select());
        long revision=play.Assets.Revision;
        await play.Enter(11006,admitted:false);Check.Bytes(LocalValleyTowerPackets.Count(11006,0),await play.Until(0,537));
        Check.Equal(revision,play.Assets.Revision);
        play.Time.Add(TimeSpan.FromDays(1));
        Check.Equal(((byte)3,(byte)3),await play.Select());
        await play.Enter(11006);await play.Until(0,211);Check.Equal((byte)2,(await play.Until(0,537))[4]);
        // 重新连接后次数以存档为准。
        var saved=await play.Data.Store.ReadAssetsAsync(play.Account,default);
        Check.Equal(4,saved.Receipts.Keys.Count(k=>k.StartsWith("valley-altar-entry:",StringComparison.Ordinal)));
    }

    private static async Task Ultimate()
    {
        await using var play=await new Play("valley-ultimate",full:true).Start();
        await play.Select();await play.Enter(11007);long gold=play.Assets.Gold;int mail=play.Account.Selected!.Gameplay.Mailbox.Mails.Length;await play.Until(0,211);await play.Until(0,537);
        Check.Bytes(LocalValleyTowerPackets.Count(11007,2),await play.Until(0,537));
        await play.Load();
        for(int round=1;round<=7;round++)
        {
            var wait=await play.Until(0,215);Check.Equal((byte)round,wait[0]);
            bool choice=round is >=2 and <=6;
            Check.Equal(choice?5000u:3000u,BinaryPrimitives.ReadUInt32LittleEndian(wait.AsSpan(1)));
            byte pick=(byte)(round%2+1);
            if(choice&&round%2==0&&round!=4){await play.Send(LocalValleyTowerPackets.AltarChoice,[pick]);Check.Bytes([1,pick],await play.Until(1,317));}
            // 第 2 轮只选择，第 4 轮什么都不做（默认第一项），其余轮次由客户端请求。
            if(round is 2 or 4)
            {
                await play.TimedWave(5000);Check.Equal(round==2?pick:(byte)1,play.Run.Choice);
                await play.KillWave();continue;
            }
            await play.Send(LocalValleyTowerPackets.AltarReady,[]);
            if(choice&&round%2==1)
            {
                await Task.Delay(100);Check.True(play.Run.Living.IsEmpty);
                await play.Send(LocalValleyTowerPackets.AltarChoice,[pick]);Check.Bytes([1,pick],await play.Until(1,317));
            }
            await play.Wave();await play.KillWave();
        }
        await play.Until(0,31);await play.Until(0,208);
        // 背包已满：金币照常入账，物品整份寄到邮箱，奖励页照常显示。
        Check.Bytes(LocalValleyTowerPackets.Prize(7,7,[(0,Prizes.Gold),(Prizes.Item,2)]),await play.PrizePage());
        Check.Equal(0u,play.Has(Prizes.Item));Check.Equal((long)Prizes.Gold,play.Assets.Gold-gold);
        var mails=play.Account.Selected!.Gameplay.Mailbox.Mails;Check.Equal(mail+1,mails.Length);
        await play.Returned(TimeSpan.FromSeconds(14));
    }

    private static async Task Grief()
    {
        await using var play=await new Play("valley-grief",nativeNotices:true).Start();
        await play.Select();await play.Enter(5115);await play.Load();
        var id=play.Dungeon.RunId;ushort actor=LocalDungeonNavigation.ActorBase(play.Dungeon);
        await play.Die(actor);await play.Until(0,31);
        Check.Bytes([52,1],await play.Until(0,1291));
        Check.Bytes(LocalEntryPackets.GriefNotice(1,"蓝色银光",play.Account.Selected!.Name),await play.Until(0,86));
        Check.True(play.Dungeon.DungeonCleared);
        Check.Equal(8u,play.Has(GriefTests.Piece));
        long revision=play.Assets.Revision;
        await play.Die(actor);Check.Equal(revision,play.Assets.Revision);
        // 通关后才到的角色死亡报告不能把玩家留在死亡界面。
        await play.Send(40,Convert.FromHexString("BB021C010000"));await Task.Delay(100);Check.True(play.Dungeon.Death is null);
        await play.Send(117,new PacketWriter().U16(play.Account.Selected!.Id).U16(actor).Raw(new byte[35]).Bytes());
        await play.Send(46,new byte[42]);
        var page=await play.Until(0,1255);
        Check.True(!play.Skipped.Any(op=>op is 34 or 35 or 261 or 32 or 86));
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(page.AsSpan(4)));Check.Equal((byte)1,page[6]);
        Check.Equal(GriefTests.Piece,BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(7)));Check.Equal(8u,BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(11)));
        Check.Equal(id,play.Dungeon.RunId);
        await play.Returned(TimeSpan.FromSeconds(10));
        // 当天次数用完，选图也要显示下一层。
        await play.Send(15,new byte[4]);Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian((await play.Until(0,27)).AsSpan(43)));
        revision=play.Assets.Revision;await play.Enter(5115,admitted:false);Check.Equal(revision,play.Assets.Revision);
        // 第二天进入第 2 层；客户端没有请求结算时由服务端补发。
        play.Time.Add(TimeSpan.FromDays(1));
        await play.Select();
        var history=(await play.Data.Store.ReadAbaddonHistoryAsync(play.Account,default)).Single();
        Check.Equal(1,LocalGriefRules.Cleared(history));Check.Equal(2,LocalGriefRules.NextFloor(history));
        await play.Enter(5115,difficulty:0);Check.Equal(2,play.Dungeon.Definition!.GriefFloor);
        await play.Load();await play.Die(LocalDungeonNavigation.ActorBase(play.Dungeon));await play.Until(0,1291);
        Check.Bytes(LocalEntryPackets.GriefNotice(2,"蓝色银光",play.Account.Selected!.Name),await play.Until(0,86));
        play.Time.Add(TimeSpan.FromSeconds(5));
        Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian((await play.Until(0,1255)).AsSpan(4)));
        Check.True(!play.Skipped.Contains(86));
        await play.Returned(TimeSpan.FromSeconds(10));
        Check.Equal(16u,play.Has(GriefTests.Piece));
    }

    private static async Task Climb(Play play,int floor)
    {
        await play.Move(0,(byte)(play.Dungeon.Room!.Y-1));await play.Until(0,29);
        Check.Equal(floor,play.Run.Floor);await play.Load();
    }
    private static async Task<byte[]> ClearFloor(Play play)
    {await play.Die(LocalDungeonNavigation.ActorBase(play.Dungeon));return await play.Until(0,2053);}

    private static async Task Grave()
    {
        await using var play=await new Play("valley-grave").Start();
        await play.Select();await play.Enter(LocalGraveRules.Dungeon,difficulty:2);await play.Load();
        Check.Equal(0,play.Run.Floor);Check.True(play.Dungeon.Room!.Monsters.IsEmpty);
        for(int floor=1;floor<=12;floor++)
        {
            await Climb(play,floor);
            if(floor==3)
            {
                // 没清完这一层不能往上走。
                await play.Move(0,(byte)(play.Dungeon.Room!.Y-1));Check.Equal((byte)0,(await play.Until(1,45))[0]);
            }
            var cleared=await ClearFloor(play);
            Check.Equal((byte)floor,cleared[36]);Check.Equal((byte)floor,cleared[37]);
        }
        var roster=LocalGraveRunRules.Roster((await play.Data.Store.ReadAbaddonHistoryAsync(play.Account,default)).ToImmutableArray(),play.Account.Selected!.Id,play.Run.Week);
        Check.True(roster.Total>9);Check.Equal(12,roster.Rows.Single().Best);
        Check.Equal(0u,play.Has(LocalGraveRunRules.Coin));
        await play.Send(LocalValleyTowerPackets.GraveScore,new byte[13]);
        var score=await play.Until(1,1893);Check.Equal(55,score.Length);Check.Equal((byte)0,score[1]);Check.Equal((byte)255,score[10]);
        int mail=play.Account.Selected!.Gameplay.Mailbox.Mails.Length;
        await play.Send(LocalValleyTowerPackets.GraveScore,new byte[13]);await play.Until(1,1893);
        Check.Equal(mail,play.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        await play.Send(LocalValleyTowerPackets.GraveExit,[]);Check.Equal((byte)1,(await play.Until(1,1892))[0]);
        await play.Town();
        // 绑定名单和名册在选图打开之前到达，名字必须一致。
        await play.Send(15,new byte[4]);
        var bound=await play.Until(0,1615);var members=await play.Until(0,2052);await play.Until(0,27);
        Check.Bytes(LocalValleyTowerPackets.GraveBinding([(play.Account.Selected!.Id,play.Account.Selected!.Name)]),bound);
        Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(bound.AsSpan(2)));
        Check.Bytes(bound[12..^4],members[..(bound.Length-16)]);Check.Equal((byte)12,members[37]);
        // 重打旧层没有首通硬币，只剩本局奖励层的 25 枚；直接放弃也照样寄出。
await play.Enter(LocalGraveRules.Dungeon,difficulty:2);await play.Load();
        await Climb(play,1);var again=await ClearFloor(play);
        Check.Equal((byte)12,again[37]);Check.Equal(LocalGraveRunRules.Coin,BinaryPrimitives.ReadUInt32LittleEndian(again.AsSpan(42)));Check.Equal((ushort)25,BinaryPrimitives.ReadUInt16LittleEndian(again.AsSpan(54)));
        await play.Send(LocalValleyTowerPackets.GraveExit,[]);await play.Until(1,1892);await play.Town();
        Check.Equal(mail+1,play.Account.Selected!.Gameplay.Mailbox.Mails.Length);
    }

    private static async Task GraveSummit()
    {
        await using var play=await new Play("valley-grave-top").Start();
        await play.Select();await play.Enter(LocalGraveRules.Dungeon,difficulty:2);await play.Load();
        for(int floor=1;floor<=100;floor++){await Climb(play,floor);await ClearFloor(play);}
        Check.True(play.Run.Finished&&play.Dungeon.DungeonCleared);
        Check.Equal(LocalGraveRunRules.Summit,play.Dungeon.Room!.MapId);
        var history=(await play.Data.Store.ReadAbaddonHistoryAsync(play.Account,default)).ToImmutableArray();
        int total=LocalGraveRunRules.Roster(history,play.Account.Selected!.Id,play.Run.Week).Total;
        Check.True(total is >0 and <=LocalGraveRunRules.WeeklyCoins,"Weekly coins "+total);
        // 没有请求记分就离开：回到城镇后补寄。
        int mail=play.Account.Selected!.Gameplay.Mailbox.Mails.Length;
        await play.Returned(TimeSpan.FromSeconds(30));
        Check.Equal(mail+1,play.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        await play.Select();await play.Enter(LocalGraveRules.Dungeon,difficulty:2);await play.Load();await Climb(play,1);
        play.Time.Add(TimeSpan.FromSeconds(90));
        var late=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(late,LocalDungeonNavigation.ActorBase(play.Dungeon));
        BinaryPrimitives.WriteUInt16LittleEndian(late.AsSpan(4),play.Account.Selected!.Id);
        await play.Send(39,late);Check.Equal((byte)1,(await play.Until(0,2053))[36]);Check.Equal(1,play.Run.Cleared);
    }

    private static async Task Dazzlement()
    {
        await using var play=await new Play("valley-dazzle").Start();
        uint variant=0;
        // 换周之前先凑够一层，下周再领。
        await play.Select();await play.Enter(7601);variant=play.Dungeon.Definition!.Id;await play.Load();
        await play.Send(42,[]);await play.Town();
        await play.Select();await play.Enter(7601);Check.Equal(variant,play.Dungeon.Definition!.Id);await play.Load();
        while(!play.Dungeon.DungeonCleared)
        {
            ushort first=LocalDungeonNavigation.ActorBase(play.Dungeon);int count=play.Dungeon.Room!.Monsters.Length;
            for(int i=0;i<count&&!play.Dungeon.DungeonCleared;i++)await play.Die((ushort)(first+i));
            if(play.Dungeon.DungeonCleared)break;
            await play.Move((byte)(play.Dungeon.Room.X+1),0);await play.Until(0,29);await play.Load();
        }
        await play.Until(0,31);await play.Until(0,1593);await play.Until(0,707);
        await play.Send(46,new byte[42]);var page=await play.Until(0,1595);Check.True(page[8]>=2);
        Check.Equal(LocalDazzlementRules.FixedItem,BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(9)));
        Check.Equal(0u,play.Has(LocalDazzlementRules.FixedItem));
        await play.Returned(TimeSpan.FromSeconds(30));
        await play.Select();await play.Enter(7601,admitted:false);
        var claim=new PacketWriter().U8(4).U32(0).U32(LocalDazzlementRules.FixedItem);
        for(int i=0;i<3;i++)claim.U32(uint.MaxValue).U32(0);
        await play.Send(LocalValleyTowerPackets.DazzlementClaim,claim.Bytes());Check.Equal((byte)0,(await play.Until(1,1584))[0]);
        play.Time.Add(TimeSpan.FromDays(7));
        await play.Send(LocalValleyTowerPackets.DazzlementClaim,claim.Bytes());Check.Equal((byte)1,(await play.Until(1,1584))[0]);
        uint paid=play.Has(LocalDazzlementRules.FixedItem);Check.True(paid is >=4 and <=6);
        await play.Send(LocalValleyTowerPackets.DazzlementClaim,claim.Bytes());Check.Equal((byte)0,(await play.Until(1,1584))[0]);
        Check.Equal(paid,play.Has(LocalDazzlementRules.FixedItem));
        await play.Select();await play.Enter(7601);
    }
}
