using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class ExileRuneTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Exile rune C43 opens one complete pile into list46 and replays only snapshots",()=>Pickup(false));
        yield return("Exile rune C43 keeps the whole box pile when list46 has insufficient space",()=>Pickup(true));
        yield return("Exile rune C43 cannot use another challenge's boss receipt to auto-open boxes",()=>Pickup(false,true));
    }
    private sealed class Stones:ILocalTalismanCatalog
    {
        public LocalRuneBox? Box(uint id)=>id==10317433?new(id,0,8):null;
        public int EquipmentRarity(uint id)=>0;
        public LocalTalismanRules Rules {get;}=new([new(100400003,0,2,0,1,16,95,1)],[],[new(0,8,10000,[(2,10000)])],[]);
    }
    private sealed class NoExperience:ILocalDungeonExperienceCatalog
    {
        public string Hash=>new('C',64);
        public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)=>0;
    }
    private static async Task Pickup(bool full,bool mismatched=false)
    {
        var source=await LocalGmGameTests.New("exile-runes",weight:1000000);
        var path=Path.Combine(Program.Work,"exile-runes-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        var room=new LocalDungeonRoom(0,0,900,[new(11,100,3)]);
        LocalDungeonDefinition Node(uint id)=>new(id,100,0,0,0,room){Rooms=[room],ResourceHash=PotionTests.Hash,EntryFatigueCost=0,RoomFatigueCost=0};
        var mode=new LocalExileMode(0,4,100,100000381,[Node(100000377),Node(100000490),Node(100000379),Node(100000380),Node(100000381)],
            new(3600,30,1,2)){Rewards=new(1,1,1,[],[],[new(1,[new(1,[new(10317433,1,16)])])],PotionTests.Hash)};
        var rules=new LocalExileRules(ImmutableDictionary<ushort,LocalExileMode>.Empty.Add(0,mode));
        var combat=new LocalDungeonCombatExecutor(store,new LocalGameplayRulesTests.QuestCatalog([]),
            new LocalGameplayRulesTests.ProgressionCatalog(),new NoExperience(),new LocalExileExecutor(rules,new FoundationExecutor()),
            true,questItems:id=>PotionTests.Template(id),exile:rules,exileRandom:()=>0);
        await using var session=new GameSession(8,new EvildomWarTests.Seed(new LocalDungeonPickupExecutor(store,combat,talismans:new Stones())));
        LocalAccountSnapshot a;
        using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();a=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(a,a with {Phase=LocalEntryPhase.TownReady,Selected=a.Characters.Single()},false,default))
        {select.Commit();a=select.Proposed;}
        var assets=await store.ReadAssetsAsync(a,default);
        using(var save=await store.PrepareGameplayChangeAsync(a,assets,a.Selected! with {Level=100},assets,default))
        {save.Commit();a=save.ProposedAccount;assets=save.ProposedAssets;}
        if(full)
        {
            var occupied=Enumerable.Range(80,239).Select(s=>new LocalTalismanRow(46,(ushort)s,100400003,
                Guid.NewGuid().ToString("D"),new byte[8].ToImmutableArray())).ToImmutableArray();
            using var add=await store.PrepareTalismanChangeAsync(a,assets,assets,new([],occupied),default);
            add.Commit();a=add.ProposedAccount;
        }
        async Task Seed(IModuleState state)=>await session.SubmitAsync(new EvildomWarTests.SeedCommand(state));
        await Seed(a);await Seed(new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=1});
        await Seed(new LocalExileState(a.OwnerGuid,a.Epoch,a.Selected!.Id,1,0,LocalExilePhase.Running,
            mode.Nodes.Select((n,i)=>new LocalExileNode(n.Id,LocalExileRules.Kinds[i],0,i<4)).ToImmutableArray())
            {Rule=mode.Entry,Challenge=Guid.NewGuid(),StartedAtUnixMilliseconds=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()-10000});
        var entered=(LocalExileOutcome)(await session.SubmitAsync(new LocalExileEnterCommand(100000381))).Outcome!;
        Check.Equal("Entered",entered.Status);
        var run=session.Snapshot.Get<LocalDungeonState>()!;
        await Seed(run with {Phase=LocalDungeonPhase.Ready,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))});
        var body=new byte[88];
        BinaryPrimitives.WriteUInt32LittleEndian(body,run.ActorFirst);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),a.Selected.Id);body[30]=1;body[^1]=0xA5;
        var killed=(LocalDungeonCombatOutcome)(await session.SubmitAsync(new LocalDungeonDeathCommand(run.ActorFirst,a.Selected.Id,body.ToImmutableArray()))).Outcome!;
        Check.True(!killed.Drops.IsDefaultOrEmpty,"Boss failed: "+killed.Reason);
        var drop=killed.Drops.First(d=>d.Reward.Template?.TemplateId==10317433);
        Check.True(drop.Reward.ItemCount>1);
        if(mismatched)await Seed(session.Snapshot.Get<LocalExileState>()! with {Challenge=Guid.NewGuid()});
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask){ChannelId=LocalExileModule.ChannelId};
        var handler=LocalDungeonDropsModule.Routes([]).Single().Value;
        var request=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(request,drop.ObjectKey);
        async Task Pick(string status)
        {
            frames.Clear();
            var result=await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,43,411,false,request,[]),context,default);
            Check.True(result.Outcome=="LocalDungeonPickup"+status,result.Outcome+" "+result.Detail);
        }
        await Pick("Accepted");
        LocalAccountSnapshot Account()=>session.Snapshot.Get<LocalAccountSnapshot>()!;
        var (rows,bag)=await store.ReadTalismanRowsAsync(Account(),true,default);
        if(full||mismatched)
        {
            Check.Equal(full?239:0,rows.Length);
            Check.Equal(drop.Reward.ItemCount,bag!.Items.Single(i=>i.Template.TemplateId==10317433).Count);
        }
        else
        {
            Check.Equal((int)drop.Reward.ItemCount,rows.Length);
            Check.True(rows.All(r=>r.List==46&&r.Slot>=80&&r.Template==100400003));
            Check.True(!bag!.Items.Any(i=>i.Template.TemplateId==10317433));
            Check.Equal(rows.Length,session.Snapshot.Get<LocalTalismanState>()!.Rows.Length);
            Check.True(frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{43,39,13,13}));
            Check.Equal((byte)46,frames[^1].Body[0]);
            Check.Equal((ushort)rows.Length,BinaryPrimitives.ReadUInt16LittleEndian(frames[^1].Body.AsSpan(1)));
        }
        await Pick("Replay");
        Check.True(!frames.Any(p=>p.Opcode==39));
        var (again,after)=await store.ReadTalismanRowsAsync(Account(),true,default);
        Check.True(rows.Select(r=>r.Instance).SequenceEqual(again.Select(r=>r.Instance)));
        Check.Equal(bag!.Revision,after!.Revision);
        request[^1]=1;await Pick("Rejected");
    }
}
