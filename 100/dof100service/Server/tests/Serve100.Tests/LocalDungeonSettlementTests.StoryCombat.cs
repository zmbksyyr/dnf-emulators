using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task StoryCombatSettlement()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var quests=new LocalQuestCatalog(resources);quests.Prepare();
        var definitions=new LocalDungeonCatalog(resources,quests).PreparedDefinitions();
        // 台湾版 StoryFullClear 的九条路线，以本地 PVF 读取的目标和迷宫为准。
        var player=(await Seed("story-room-count",new LocalDungeonRoom(0,0,901,[]))).Account.Selected!;
        foreach(ushort id in new ushort[]{3536,3543,3551,3552,3553,3639,3666,3751,3876})
        {
            var q=quests.Get(id)!;
            var d=definitions.First(x=>x.QuestConnections.Contains(id)&&x.Id==q.Data[0]);
            var rooms=LocalDungeonNavigation.OrderedRooms(d);
            var end=rooms.Single(d.IsBossRoom);
            var c=player with {Gameplay=player.Gameplay with {Quests=LocalQuestState.Empty with
                {Active=LocalQuestState.Empty.Active.Add(id,ActiveQuest(q,(uint)Math.Max(1,q.Data[2])))}}};
            var run=LocalDungeonState.Empty with {Gate=4,Definition=d,RunId=Guid.NewGuid()};
            Check.True(!LocalStoryDungeonRules.CanEnterTerminal(run,c,quests,end),$"early final room {id} {q.Kind} {q.Subtype}");
            run=run with {ClearedRooms=rooms.Where(r=>!d.IsBossRoom(r)).Select(r=>(r.X,r.Y)).ToImmutableHashSet()};
            Check.True(LocalStoryDungeonRules.CanEnterTerminal(run,c,quests,end),$"blocked final room {id} {rooms.Length} {q.Data[2]}");
        }
        foreach(var (id,map,kind) in new (ushort,uint,LocalQuestKind)[]{
            (3148,76156,LocalQuestKind.ClearMap),(3571,57813,LocalQuestKind.HuntMonster),
            (3596,76086,LocalQuestKind.HuntEnemy),(3498,91638,LocalQuestKind.ClearMap),
            (12405,100002593,LocalQuestKind.ClearMap)})
        {
            var quest=quests.Get(id)!;
            Check.Equal(kind,quest.Kind);
            var definition=definitions.Single(d=>d.QuestConnections.Contains(id)&&d.Rooms.Any(r=>r.MapId==map&&d.IsBossRoom(r)));
            await CombatBossTcp(definition,quest);
            if(id==3571)await CombatBossTcp(definition,quest,early:true);
            if(id==3596)await CombatBossTcp(definition,quest,resultFirst:true);
        }
    }

    // 从已加载的实际末房开始。3498 先杀首领再杀杂兵，最后一只杂兵不能成为结算对象。
    private static async Task CombatBossTcp(LocalDungeonDefinition? definition,LocalQuestDefinition? quest,
        bool early=false,bool resultFirst=false)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var bootstrap=new SyntheticBootstrapExecutor();
        await using var owner=new GameSession(8,bootstrap);
        string label=$"story-combat-{quest?.Id ?? 0}-{early}-{resultFirst}";
        var quests=quest is null?new LocalGameplayRulesTests.QuestCatalog():new LocalGameplayRulesTests.QuestCatalog(quest);
        var room=definition is null?new LocalDungeonRoom(0,0,901,[new(12,1,3)]):definition.Rooms.Single(definition.IsBossRoom);
        var f=await Seed(label,room,quests:quests,owner:owner.Id,token:deadline.Token,dungeonId:definition?.Id??3);
        if(quest is not null)
        {
            var c=f.Account.Selected!;
            var state=c.Gameplay.Quests with {Cleared=quest.Required.SelectMany(g=>g).Distinct().ToImmutableDictionary(q=>q,_=>(byte)1)};
            var selected=c with {Level=checked((byte)quest.MinimumLevel),Gameplay=c.Gameplay with {Quests=state}};
            using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,selected,f.Assets,deadline.Token);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
            f.Run=f.Run with {Definition=definition,RewardLevel=selected.Level,Visited=[(room.X,room.Y)],InitializedRooms=[(room.X,room.Y)]};
        }
        ushort player=f.Account.Selected!.Id,first=LocalDungeonNavigation.ActorBase(f.Run);
        var actors=room.Monsters.Select((m,i)=>(Monster:m,Actor:checked((ushort)(first+i)))).Where(x=>x.Monster.BlocksRoom).ToArray();
        ushort boss=actors.Single(x=>x.Monster is {Type:3,Dummy:false}).Actor;
        byte[] native=Confirmation(boss,player,93).CompleteBody.ToArray();
        byte[] confirmed=[1,1,(byte)boss,(byte)(boss>>8)];
        if(resultFirst)
        {
            // 模拟击杀提交完毕，但尚未向客户端投影结算。C46 应核实已有死亡回执后接续。
            await Kill(f,boss);
            Check.True(f.Run.DungeonCleared&&!f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(f.Run)),label);
        }
        TcpServer? server=null;
        using var entry=new LocalEntryModule(f.Store,[],()=>server!.GamePort);
        var routes=LocalRevivalModule.Routes(LocalDungeonSettlementModule.Routes(LocalDungeonCombatModule.Routes(entry.Routes(),quests),quests),quests);
        server=new TcpServer(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(routes,false),new MemorySink(),NullLogger.Instance,()=>owner);
        bootstrap.Fixture=f;
        bootstrap.Inner=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,
            new LocalDungeonCombatExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),
                new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()),true)));
        using var client=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var registration=deadline.Token.Register(client.Dispose);
        ushort seq=0;
        async Task<List<WirePacket>> Request(ushort opcode,byte[] body)
        {
            await LocalEntryTests.Send(client,opcode,body,++seq);
            await LocalEntryTests.Send(client,120,[],++seq);
            var replies=new List<WirePacket>();
            while(true)
            {
                var packet=await LocalEntryTests.Read(client);
                if(packet.Class==1&&packet.Opcode==120)return replies;
                replies.Add(packet);
            }
        }
        byte[] One(List<WirePacket> packets,ushort opcode)
        {
            Check.True(packets.Count(p=>p.Class==0&&p.Opcode==opcode)==1,
                $"{label} expected one N{opcode}, got {string.Join(",",packets.Select(p=>p.Opcode))}");
            return packets.Single(p=>p.Class==0&&p.Opcode==opcode).Body;
        }
        try
        {
            await server.StartAsync(deadline.Token);await client.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            await owner.SubmitAsync(new SyntheticBootstrapCommand(),deadline.Token);
            if(early)
            {
                var pending=await Request(117,native);
                Check.Bytes([1,0,(byte)boss,(byte)(boss>>8)],One(pending,115));
                Check.True(pending.All(p=>p.Opcode!=31)&&!owner.Snapshot.Get<LocalDungeonState>()!.DungeonCleared,label);
            }
            if(!resultFirst)
            {
                foreach(var (_,actor) in actors.OrderByDescending(x=>x.Actor==boss))
                {
                    var killed=await Request(39,Death(actor,player).CompleteBody.ToArray());
                    Check.Equal(actor,BinaryPrimitives.ReadUInt16LittleEndian(One(killed,38)));
                    var current=owner.Snapshot.Get<LocalDungeonState>()!;
                    Check.Equal(current.DeadActors.Count==actors.Length,current.DungeonCleared);
                    if(!current.DungeonCleared||quest is null)
                    {
                        Check.True(killed.All(p=>p.Opcode is not (115 or 31)),label);
                        Check.True(!owner.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(current)));
                        continue;
                    }
                    Check.Bytes(confirmed,One(killed,115));Check.Bytes([0],One(killed,31));
                    Check.True(killed.FindIndex(p=>p.Opcode==38)<killed.FindIndex(p=>p.Opcode==115)
                        &&killed.FindIndex(p=>p.Opcode==115)<killed.FindIndex(p=>p.Opcode==31),label);
                }
                if(quest is null)
                {
                    var ordinary=await Request(117,native);
                    Check.Bytes(confirmed,One(ordinary,115));Check.Bytes([0],One(ordinary,31));
                }
                long revision=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision;
                // 3148 从击杀到评分完整跳过 C117，其余覆盖迟到或重复的原生确认。
                if(quest?.Id!=3148)
                {
                    var late=await Request(117,native);
                    Check.Bytes(confirmed,One(late,115));Check.True(late.All(p=>p.Opcode!=31),label);
                }
                var duplicate=await Request(39,Death(boss,player).CompleteBody.ToArray());
                Check.True(duplicate.All(p=>p.Opcode!=31),label);
                Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
            }
            byte[] play=Play().CompleteBody.ToArray();
            var result=await Request(46,play);
            Check.Equal(16,One(result,34).Length);Check.True(One(result,35).Length>0,label);
            Check.True(result.All(p=>p.Opcode!=31),label);
            var run=owner.Snapshot.Get<LocalDungeonState>()!;
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var saved=await f.Store.ReadAssetsAsync(account,deadline.Token);
            Check.True(run.DungeonCleared&&run.DeadActors.Contains(boss),label);
            if(quest is not null)Check.True(account.Selected!.Gameplay.Quests.Active[quest.Id].Remaining is [0],label);
            var proof=LocalDungeonSettlementRules.ReadEntry(account,saved,run);
            Check.Equal(boss,proof.BossActor);
            Check.Equal(Convert.ToBase64String(early||quest is null?native:Confirmation(boss,player).CompleteBody.ToArray()),proof.Body);
            Check.Equal((byte)23,LocalDungeonSettlementRules.ReadResult(saved,run,proof).RankPoint);
            var replay=await Request(46,play);
            Check.True(replay.All(p=>p.Opcode!=31),label);
            Check.Equal(saved.Revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        }
        finally{client.Dispose();await server.DisposeAsync();}
    }
}
