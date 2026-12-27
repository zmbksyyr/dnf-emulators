using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class GameplayFullFlowTests
{
    // Keep both actors below their first level-up so no round has extra level-up work.
    private sealed class PartyProgress : ILocalProgressionCatalog
    {
        private readonly LocalGameplayRulesTests.ProgressionCatalog _normal=new();
        public long ThresholdForNext(byte level)=>level*1000;
        public ushort SkillPointsAtLevel(byte level)=>_normal.SkillPointsAtLevel(level);
        public LocalCharacterStats Growth(byte job,byte level,byte grow,LocalCharacterStats saved)=>_normal.Growth(job,level,grow,saved);
    }

    // Alternate the old full read-back and the normal dungeon path on the same two sockets.
    private sealed class PartyWrites(ILocalAssetsStore store,Func<bool> full) : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)
            =>store.ReadAssetsAsync(account,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,CancellationToken token)=>store.PrepareAssetsAsync(account,before,next,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
            =>store.PrepareGameplayChangeAsync(account,before,character,next,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonTransitionAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
            =>full()?store.PrepareGameplayChangeAsync(account,before,character,next,token)
                :store.PrepareDungeonTransitionAsync(account,before,character,next,token);
    }

    // Two independent TCP clients. Only the leader sends C15/C16, kills,
    // door changes and result commands. Both have to load and return to town.
    private static async Task PartyRuns(bool specialMaterials=false)
    {
        await using var world=new LocalPartyWorld(new(){Enabled=true,EnableUdp=false},new(),NullLogger.Instance);
        string[] accounts=["party_a","party_b"];
        bool full=false;
        await using var f=await Fixture.Create(nativePlayers:true,testAccounts:accounts,world:world,
            progressionCatalog:new PartyProgress(),dungeonStore:store=>new PartyWrites(store,()=>full),specialMaterials:specialMaterials);
        var clients=new List<Farmer>();
        foreach(var name in accounts)
        {
            using var scope=LocalAccountContext.Use(name);
            var socket=await f.Open();
            await LocalEntryTests.List(socket);
            ushort id=await LocalEntryTests.Create(socket,clients.Count==0?"PARTYA":"PARTYB",2);
            var history=specialMaterials?default:SeedHistory(f,id,true);
            clients.Add(new(name,id,socket,history.Count,history.Bytes));
            await Request(socket,4,[0,0],3,0,1378);
            await Request(socket,120,[],4,0,1141);
            await Request(socket,120,[],5,0,2);
            Check.Equal(LocalEntryPhase.TownReady,f.Account.Phase);
            var town=await Request(socket,1418,[],6,0,24);
            if(town.Body[1]==0)
                await Request(socket,36,new PacketWriter(21).U32(38).U8(2).U16(1085).U16(249).U8(5).U32(38).U8(0).Raw(new byte[6]).Bytes(),7,0,24);
            Check.Equal((ushort)2,f.Character.Area);
        }
        var leader=clients[0];var mate=clients[1];
        var a=leader.Socket;var b=mate.Socket;
        Check.True(leader.Id!=mate.Id);
        Check.Bytes([1],(await Request(a,10,[..Id(mate.Id),..new byte[11]],8,1,10)).Body);
        Check.Equal(leader.Id,BinaryPrimitives.ReadUInt16LittleEndian((await Receive(b,0,7,0)).Body));
        Check.Equal((byte)1,(await Request(b,11,[..Id(leader.Id),..new byte[5]],9,1,11)).Body[0]);
        await Both(p=>Receive(p.Socket,0,153,0));
        using var owner=LocalAccountContext.Use(leader.Account);
        var party=await world.PartyOfAsync(f.Owner,f.Token);
        Check.Equal(2,party!.Members.Count);
        Console.WriteLine($"PARTY_JOINED party={party.Id} leader={leader.Id} member={mate.Id} bytes={leader.Bytes}/{mate.Bytes}");
        ushort seq=10;
        for(int round=1;round<=9;round++)
        {
            full=round is 2 or 5 or 7 or 8;
            await Request(a,15,new byte[4],seq++,0,27);
            var pause=GC.GetTotalPauseDuration();
            var watch=Stopwatch.StartNew();
            await LocalEntryTests.Send(a,16,EnterBody(),seq);
            var ack=await Receive(a,1,16,seq);
            double ackMs=watch.Elapsed.TotalMilliseconds;
            Check.Equal((byte)1,ack.Body[0]);
            var times=await Task.WhenAll(Entry(a,seq),Entry(b,0));
            seq++;
            await Both(p=>Loaded(p.Socket,seq));
            double ready=watch.Elapsed.TotalMilliseconds;
            await Both(p=>Receive(p.Socket,0,LocalDungeonSpecialRewardPackets.CountNotification,seq));
            seq++;
            Console.WriteLine($"PARTY_ENTRY round={round} full={full} ackMs={ackMs:F2} leaderMs={times[0]:F2} memberMs={times[1]:F2} readyMs={ready:F2} countersMs={watch.Elapsed.TotalMilliseconds:F2} gcMs={(GC.GetTotalPauseDuration()-pause).TotalMilliseconds:F2}");
            var seed=f.Run.Seed;
            await Both(p=>{
                Check.Equal(LocalDungeonPhase.Ready,f.Run.Phase);
                Check.Equal(seed,f.Run.Seed);
                Check.True(f.Run.PartyActors.SetEquals([leader.Id,mate.Id]));
                Check.Equal((byte)2,f.Run.PartyMemberCount);
                return Task.CompletedTask;
            });
            if(specialMaterials)
            {
                var body=new byte[74];
                Check.Equal(2,f.Run.Definition!.Start.SpecialMaterials.Length);
                BinaryPrimitives.WriteUInt32LittleEndian(body,68001);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),ushort.MaxValue);
                body[37]=1;
                for(ushort stamp=1;stamp<=2;stamp++)
                {
                    // Replay the first report under a new sequence before collecting the second placement.
                    if(stamp==2)await LocalEntryTests.Send(a,39,body,seq++);
                    BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(39),stamp);
                    await LocalEntryTests.Send(a,39,body,seq);
                    await Both(async p=>{
                        var packet=await Receive(p.Socket,0,13,seq,true);
                        Check.True(packet.Body.Length>119);
                        var saved=await f.Store.ReadAssetsAsync(f.Account,f.Token);
                        Check.Equal((uint)stamp,LocalItemRules.All(saved).Single(i=>i.Template.TemplateId==10099829).Count);
                        Check.Equal((int)stamp,saved.Receipts.Keys.Count(k=>k.StartsWith("special-material:",StringComparison.Ordinal)));
                        Check.Equal(LocalDungeonPhase.Ready,f.Run.Phase);
                    });
                    seq++;
                }
                return;
            }
            await Fight();
            for(byte x=1;x<=2;x++)
            {
                var move=new byte[64];move[0]=x;move[1]=1;
                watch.Restart();
                await LocalEntryTests.Send(a,45,move,seq);
                await Both(async p=>{
                    Check.Bytes([1],(await Receive(p.Socket,1,45,seq)).Body);
                    AssertMap((await Receive(p.Socket,0,29,seq)).Body,true,58548U+x,(byte)(x-1));
                    await Receive(p.Socket,0,36,seq);
                });
                seq++;
                await Both(p=>Loaded(p.Socket,seq));
                Console.WriteLine($"PARTY_DOOR round={round} x={x} readyMs={watch.Elapsed.TotalMilliseconds:F2}");
                if(x==1)await Both(p=>QuestProjection(p.Socket,seq,0,0,false));
                await Both(p=>Receive(p.Socket,0,LocalDungeonSpecialRewardPackets.CountNotification,seq));
                seq++;
            }
            ushort boss=LocalDungeonNavigation.ActorBase(f.Run);
            await Fight();
            if(round==1)
            {
                // A client cannot present the other member as its own reporter.
                var rejected=await Request(b,117,[..Id(leader.Id),..Id(boss),..new byte[35]],seq++,0,115);
                Check.Bytes(LocalDungeonSettlementPackets.ConfirmationRejected(),rejected.Body);
            }
            watch.Restart();
            await LocalEntryTests.Send(a,117,[..Id(leader.Id),..Id(boss),..new byte[35]],seq);
            await Both(async p=>{
                Check.Bytes([1,1,..Id(boss)],(await Receive(p.Socket,0,115,seq)).Body);
                Check.Bytes([0],(await Receive(p.Socket,0,31,seq)).Body);
            });
            seq++;
            await LocalEntryTests.Send(a,46,Result(),seq);
            await Both(async p=>{
                await Receive(p.Socket,0,34,seq);
                await Receive(p.Socket,0,35,seq);
                await Receive(p.Socket,0,36,seq);
                Check.Equal((ulong)(round*30),f.Character.Gameplay.Progression.Experience);
            });
            Console.WriteLine($"PARTY_SETTLE round={round} resultMs={watch.Elapsed.TotalMilliseconds:F2}");
            seq++;
            await Both(async p=>{
                foreach(ushort op in new ushort[]{69,70,71})
                {
                    var card=await Request(p.Socket,op,op==71?[0]:[],seq,1,op);
                    Check.Equal((byte)1,card.Body[0]);
                    if(op==70)Check.Equal((ushort)(156-round*3),BinaryPrimitives.ReadUInt16LittleEndian(card.Body.AsSpan(1)));
                }
                await Request(p.Socket,72,[1,2,1],seq,0,24);
                await Request(p.Socket,35,LocalEntryTests.Position(699,284),(ushort)(seq+1),0,120);
                Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);
            });
            seq+=2;
            Check.Equal(party.Id,(await world.PartyOfAsync(f.Owner,f.Token))!.Id);

            async Task<double> Entry(Socket s,ushort number)
            {
                if(s==b)await Receive(s,0,27,0);
                await Receive(s,0,28,number);
                AssertMap((await Receive(s,0,29,number)).Body,true,58548,2);
                await Receive(s,0,120,number);
                return watch.Elapsed.TotalMilliseconds;
            }
            async Task Fight()
            {
                ushort actor=LocalDungeonNavigation.ActorBase(f.Run);
                await LocalEntryTests.Send(a,39,Death(actor,leader.Id),seq);
                await Both(async p=>{
                    await DeathNotice(p.Socket,seq,actor);
                    await Receive(p.Socket,0,37,seq);
                    Check.True(f.Run.DeadActors.Contains(actor));
                });
                seq++;
            }
        }
        Check.Equal("[[270],[270]]",SqlFacts(f.Database,"SELECT experience FROM native_progress ORDER BY character_id"));
        Check.Equal("[[0]]",SqlFacts(f.Database,"SELECT count(*) FROM s9a1_pending"));
        Check.Equal("[]",SqlFacts(f.Database,"PRAGMA foreign_key_check"));

        // A trigger which touches more than the intended rows must force a full
        // read-back, so the invalid write is caught before the transaction commits.
        var actor=f.Character;
        var progress=actor.Gameplay.Progression;
        var charged=actor with {Gameplay=actor.Gameplay with {Progression=progress with {Fatigue=(ushort)(progress.Fatigue-1)}}};
        Fault(f,"CREATE TRIGGER test_extra_write AFTER UPDATE OF gameplay_json ON local_entry_characters BEGIN UPDATE local_entry_characters SET gold=gold+1 WHERE id=NEW.id; END");
        await Check.ThrowsAsync<InvalidDataException>(async()=>{
            using var change=await f.Store.PrepareDungeonTransitionAsync(f.Account,f.Assets,charged,f.Assets,f.Token);
        });
        Check.Equal("[[0]]",SqlFacts(f.Database,"SELECT sum(gold) FROM s9a1_local_entry_characters"));

        Task Both(Func<Farmer,Task> action)=>Task.WhenAll(clients.Select(async p=>{
            using var scope=LocalAccountContext.Use(p.Account);
            await action(p);
        }));
        static async Task<WirePacket> Request(Socket s,ushort op,byte[] body,ushort seq,byte cls,ushort last)
        {
            await LocalEntryTests.Send(s,op,body,seq);
            return await Receive(s,cls,last,seq);
        }
        // Town visibility and party roster pushes may interleave with replies.
        static async Task<WirePacket> Receive(Socket s,byte cls,ushort op,ushort seq,bool material=false)
        {
            for(int i=0;i<100;i++)
            {
                var packet=await LocalEntryTests.Read(s);
                if(packet.Class==cls&&packet.Opcode==op&&packet.Sequence==seq)return packet;
                if(material)Check.True(packet.Class!=0||packet.Opcode is not (13 or 38),$"Unexpected material packet N{packet.Opcode} seq={packet.Sequence}");
                Check.True(packet.Class==0||packet.Opcode==120||packet.Body[0]==1,$"Rejected {packet.Opcode} waiting for {cls}/{op} seq={seq}");
            }
            throw new InvalidDataException($"Missing {cls}/{op} seq={seq}");
        }
    }
}
