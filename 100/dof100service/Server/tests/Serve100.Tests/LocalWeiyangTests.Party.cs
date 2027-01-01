using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class LocalWeiyangTests
{
    private sealed class PartyPlayer(RouteContext original,SqliteStateStore store)
    {
        public GameSession Session=>original.Session;
        public LocalAccountSnapshot Account=>Session.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalAssetsSnapshot Assets=>Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        public LocalDungeonState Run=>Session.Snapshot.Get<LocalDungeonState>()!;
        public ushort Id=>Account.Selected!.Id;
        public SqliteStateStore Store=>store;
        public ConcurrentQueue<WirePacket> Frames {get;}=new();
        public RouteContext Target=>original with {SendAsync=Send,NativePartyNotices=true};
        public ValueTask Send(byte[] bytes,CancellationToken token)
        {
            Frames.Enqueue(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }
    }

    private static async Task PartyPair()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var rules=LocalWeiyangCatalog.Load(resources)??throw new InvalidDataException("Weiyang resources missing");
        var towns=new LocalTownRoutes(resources);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            await Enter(resources,rules,towns,490015178,0,0,0,pair:leader=>
                Enter(resources,rules,towns,490015175,0,0,0,pair:mate=>RunPair(leader,mate),guest:true));
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static async Task RunPair(PartyPlayer leader,PartyPlayer mate)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct=timeout.Token;
        await using var world=new LocalPartyWorld(new(){EnableUdp=false},new(){Address="127.0.0.1",AdvertisedAddress="127.0.0.1"},NullLogger.Instance);
        PartyPlayer[] players=[leader,mate];
        foreach(var p in players)
        {
            var view=LocalEntryModule.View(p.Account.Selected!);
            await world.RegisterAsync(p.Session,p.Send,new IPEndPoint(IPAddress.Loopback,40000+p.Id),LocalChannelCatalog.WeiyangId,
                view.Name,p.Id,ct,p.Target);
            await world.EnterTownAsync(p.Session,view,LocalActorProjection.Mode0(p.Target,view),ct);
        }
        await world.InviteAsync(leader.Session,new(mate.Id,0,0,0,0),1,ct);
        await world.AnswerAsync(mate.Session,new(leader.Id,0,false),2,ct);
        Check.Equal(PartyDungeonRole.Member,(await world.DungeonRoleAsync(mate.Session,ct)).Role);
        using var module=new LocalEntryModule(leader.Store,[],()=>0,world:world);
        var combat=LocalDungeonCombatModule.Routes(module.Routes(),new LocalGameplayRulesTests.QuestCatalog());
        var routes=LocalPartyDungeonModule.Routes(LocalWeiyangModule.Routes(LocalDungeonSettlementModule.Routes(combat),world),world)
            .Where(p=>p.Key.Opcode is 1782 or 37 or 39 or 117 or 46 or 72).ToDictionary(p=>p.Key.Opcode,p=>p.Value);
        async Task Send(PartyPlayer p,ushort opcode,byte[] body,string expected)
        {
            var result=await routes[opcode].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,3,false,body,[]),p.Target,ct);
            Check.True(result.Outcome==expected,$"C{opcode}: {result.Outcome} {result.Detail}");
        }
        async Task Drain()
        {
            foreach(var p in players)
            {
                var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                await world.PostAsync(p.Session,(_,_)=>{done.TrySetResult();return ValueTask.CompletedTask;},ct);
                await done.Task.WaitAsync(ct);
            }
        }
        await Send(mate,1782,new byte[32],"LocalWeiyangRejected");
        await Send(leader,1782,new byte[32],"LocalWeiyangSelected");
        var revisions=players.Select(p=>p.Assets.Revision).ToArray();
        await mate.Session.SubmitAsync(new Seed(mate.Account,mate.Assets,LocalDungeonState.Empty with {Phase=LocalDungeonPhase.Loading}),ct);
        await Send(leader,1782,Confirm(),"LocalWeiyangRejected");
        Check.True(revisions.SequenceEqual(players.Select(p=>p.Assets.Revision)));
        Check.Equal(1,(await leader.Store.ReadWeiyangAsync(leader.Account,true,ct)).Tickets.Length);
        await mate.Session.SubmitAsync(new Seed(mate.Account,mate.Assets),ct);
        var fatigue=players.ToDictionary(p=>p.Id,p=>p.Account.Selected!.Gameplay.Progression);
        foreach(var p in players)p.Frames.Clear();
        await Send(leader,1782,Confirm(),"LocalWeiyangEntered");
        await Drain();
        foreach(var p in players)
        {
            var frames=p.Frames.ToList();
            int info=frames.FindIndex(f=>f.Opcode==28);
            Check.True(info>=0&&frames.FindIndex(f=>f.Opcode==29)==info+3);
            Check.True(frames[info+1].Opcode==2&&frames[info+2].Opcode==2);
            Check.Equal(p==leader?mate.Id:leader.Id,BinaryPrimitives.ReadUInt16LittleEndian(frames[info+1].Body.AsSpan(145)));
            Check.Equal(p==leader?1:0,frames.Count(f=>f.Class==1&&f.Opcode==1782));
            Check.True(p.Run.RunId==leader.Run.RunId&&p.Run.PartyMemberCount==2&&p.Run.PartyActors.SetEquals([leader.Id,mate.Id]));
            Check.True(p.Run.Seed==leader.Run.Seed&&p.Run.ActorFirst==leader.Run.ActorFirst);
            Check.Equal(LocalProgressionRules.ChargeFatigue(fatigue[p.Id],DateTimeOffset.UtcNow,true,cost:p.Run.Definition!.EntryFatigueCost).Fatigue,
                p.Account.Selected!.Gameplay.Progression.Fatigue);
            var cold=await p.Store.ReadWeiyangAsync(p.Account,true,ct);
            Check.Equal(p==leader?0:1,cold.Tickets.Length);
            Check.True(LocalWeiyangReturn.Open(cold.Assets!,p.Id,Guid.Empty).Single().Follower==(p==mate));
            await Send(p,37,new byte[8],"LocalPartyDungeonLoadHeld");
        }
        await Drain();
        // 只固定已加载的首领房和生成物起点。双方各自按本局凭证走真实掉落、拾取和结算。
        var map=leader.Run.Definition!;
        var boss=map.Rooms.Single(r=>r.X==map.BossX&&r.Y==map.BossY);
        LocalDungeonState Boss(PartyPlayer p,ushort first)=>p.Run with {Room=boss,ActorFirst=first,
            Visited=p.Run.Visited.Add((boss.X,boss.Y)),InitializedRooms=p.Run.InitializedRooms.Add((boss.X,boss.Y))};
        Check.True(players.All(p=>p.Run.Phase==LocalDungeonPhase.Ready));
        LocalWeiyangGround? Roll(PartyPlayer p,ushort i)
        {
            var run=Boss(p,i);
            return map.WeiyangDrops!.Roll(run,boss,LocalDungeonNavigation.ActorBase(run),boss.Monsters.Single(),p.Assets)
                is [{Weiyang:{List:47} item}]?item:null;
        }
        var first=Enumerable.Range(402,4096).Select(i=>(ushort)i).First(i=>
            Roll(leader,i) is {} own&&Roll(mate,i) is {} other&&own!=other);
        foreach(var p in players)await p.Session.SubmitAsync(new Seed(p.Account,p.Assets,Boss(p,first)),ct);
        ushort actor=LocalDungeonNavigation.ActorBase(leader.Run);
        var death=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(death,actor);
        BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4),mate.Id);
        await Send(mate,39,death,"LocalDungeonCombatAccepted");
        await Drain();
        var pickup=LocalDungeonDropsModule.Routes([]).Single().Value;
        foreach(var p in players)
        {
            Check.True(p.Run.DungeonCleared);
            var drop=p.Run.GroundDrops.Single().Value;
            Check.True(drop.Reward.Weiyang==Roll(p,first));
            var body=Convert.FromHexString("00000400000294037C016B427D037101005BE900");
            BinaryPrimitives.WriteUInt32LittleEndian(body,drop.ObjectKey);
            await pickup.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,43,4,false,body,[]),p.Target,ct);
            Check.True(p.Run.GroundDrops.IsEmpty);
            var saved=await p.Store.ReadWeiyangRowsAsync(p.Account,true,ct);
            Check.Equal(drop.Reward.Weiyang!.Template,saved.Rows.Single(row=>row.List==47).Template);
        }
        var report=new byte[40];BinaryPrimitives.WriteUInt16LittleEndian(report,mate.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(2),actor);
        await Send(mate,117,report,"LocalDungeonSettlementEntered");
        await Drain();
        var play=new byte[52];play[10]=50;
        await Send(leader,46,play,"LocalDungeonSettlementCompleted");
        await Drain();
        foreach(var p in players)
        {
            var settlement=p.Session.Snapshot.Get<LocalDungeonSettlementState>()!;
            Check.True(settlement.ResultSent&&settlement.CharacterId==p.Id);
            await Send(p,72,[1,2,1,0,0,0,0,0],"LocalDungeonSettlementExited");
            Check.True(p.Run.Phase==LocalDungeonPhase.Idle&&p.Session.Snapshot.Get<LocalWeiyangSettled>()?.RunId==settlement.RunId);
            Check.True(p.Assets.Receipts[LocalWeiyangReturn.Key(settlement.RunId)].Grants is [{TemplateId:490017334,Granted:>0}]);
            var revision=p.Assets.Revision;
            await p.Session.SubmitAsync(new LocalWeiyangReturnCommand(),ct);
            var cold=await p.Store.ReadWeiyangAsync(p.Account,true,ct);
            Check.True(cold.Assets!.Revision==revision&&cold.Assets.Receipts.ContainsKey(LocalWeiyangReturn.Key(settlement.RunId)));
            Check.Equal(p==leader?0:1,cold.Tickets.Length);
        }
    }
}
