using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class BlackCrowEliteTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("BlackCrow elite C1810 resolves saved native identities, stats, equipment and real learned skills",Load);
        yield return("BlackCrow elite C1810 refuses wrong group, scene, missing member and changed login selection",Reject);
    }

    private sealed class Store:ILocalRaidSquadStore,ILocalAdventureStore
    {
        public Func<Task>? BeforeProfile;
        public LocalRaidSquadMember? Member=new(307,[..Enumerable.Repeat(0,30)],false,0);
        public Task<ImmutableArray<LocalRaidSquad>> ReadRaidSquadsAsync(LocalAccountSnapshot account,CancellationToken token)
            =>Task.FromResult<ImmutableArray<LocalRaidSquad>>([new(2,[null,null,Member,null])]);
        public async Task<(LocalAdventureProfile Profile,LocalAssetsSnapshot? Assets)> ReadAdventureAsync(LocalAccountSnapshot account,
            bool inventory,CancellationToken token)
        {
            if(BeforeProfile is not null)await BeforeProfile();
            return (LocalAdventureProfile.Default(account) with {Characters=ImmutableDictionary<ushort,uint>.Empty.Add(1,301).Add(2,307)},null);
        }
        public Task<ImmutableArray<LocalRaidSquad>?> WriteRaidSquadAsync(LocalAccountSnapshot account,LocalRaidSquad squad,int frame,CancellationToken token)
            =>throw new NotSupportedException();
        public Task<LocalAdventureProgress?> ReadAdventureProgressAsync(LocalAccountSnapshot account,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAdventureAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalAdventurePlan plan,CancellationToken token)=>throw new NotSupportedException();
    }
    private sealed class Fixture:IAsyncDisposable
    {
        public readonly Store Teams=new();
        public readonly GameSession Session=new(8,new EvildomWarTests.Seed(new FoundationExecutor()));
        public readonly List<WirePacket> Frames=[];
        public LocalCharacter Member=null!;
        public async Task Init()
        {
            var template=new EvildomWarTests.RewardCharacters().Get(0)!;
            var player=new LocalCharacter(1,0,"Owner",0,100,0,0,template.Stats,85,1,0,0,0,0,template.SourceHash){Gameplay=template.Gameplay};
            Member=player with {Id=2,StorageSlot=1,Job=1,Name="Ally",
                Weapon=new(Guid.NewGuid(),80001,31,10,20,1,ushort.MaxValue,PotionTests.Hash),
                Gameplay=template.Gameplay with {Progression=template.Gameplay.Progression with {GrowType=0x21},
                    Skills=[new(102,4,300),new(17,3,4),new(515,1,2)]}};
            await Seed(new LocalAccountSnapshot("local",Session.Id,1,LocalEntryPhase.TownReady,[player,Member],player));
            await Seed(new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=1});
        }
        public async Task Seed(IModuleState state)=>await Session.SubmitAsync(new EvildomWarTests.SeedCommand(state));
        public async Task<string> Load(ushort group=2,ushort channel=73)
        {
            Frames.Clear();
            var context=new RouteContext(Session,(raw,_)=>{
                Frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask){ChannelId=channel};
            var route=LocalBlackCrowEliteModule.Routes(Teams).Single();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1810,37,new PacketWriter().U16(group).Bytes());
            return (await route.Value.HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),context,default)).Outcome;
        }
        public ValueTask DisposeAsync()=>Session.DisposeAsync();
    }
    private static async Task Load()
    {
        await using var f=new Fixture();await f.Init();
        Check.Equal("LocalBlackCrowEliteLoaded",await f.Load());
        Check.Equal("1:1810,0:1382,0:1887",string.Join(',',f.Frames.Select(p=>$"{p.Class}:{p.Opcode}")));
        Check.True(f.Frames.All(p=>p.Sequence==37));
        Check.Bytes([1],f.Frames[0].Body);
        Check.Bytes([2,0],f.Frames[2].Body);
        var reader=new PacketReader(f.Frames[1].Body);
        Check.Bytes([1,1,0,1,1],reader.Raw(5).ToArray());
        Check.Bytes("Ally"u8.ToArray(),reader.Block(30).ToArray());
        Check.Equal((ushort)307,reader.U16());
        Check.Bytes([100,1,33],reader.Raw(3).ToArray());
        reader.Raw(7);
        Check.Bytes(LocalEntryModule.View(f.Member).Stats,reader.Block(92).ToArray());
        reader.Raw(14);
        Check.Equal(LocalEntryModule.View(f.Member).EquipmentSlotMask,reader.U8());
        Check.Equal((byte)1,reader.U8());
        Check.Bytes(LocalEquipmentPackets.NativeActorRow(new(12,80001,31,10,new byte[119])),reader.Raw(103).ToArray());
        reader.Raw(8);
        Check.Bytes([2,0,4,17,0,3,255,102,0,4],reader.Raw(10).ToArray());
        reader.Raw(41);reader.End();
    }
    private static async Task Reject()
    {
        await using var f=new Fixture();await f.Init();
        async Task Denied(ushort group=2,ushort channel=73)
        {
            Check.Equal("LocalBlackCrowEliteRejected",await f.Load(group,channel));
            Check.Bytes([0,1,0],f.Frames.Single().Body);
        }
        await Denied(1);await Denied(channel:71);
        var valid=f.Teams.Member!;
        f.Teams.Member=valid with {CharacterId=2};await Denied();
        f.Teams.Member=valid with {CharacterId=301};await Denied();
        f.Teams.Member=valid with {IsEventApc=true};await Denied();
        f.Teams.Member=null;await Denied();
        f.Teams.Member=valid;
        f.Teams.BeforeProfile=()=>f.Seed(new LocalChannelState(LocalChannelKind.Town){SelectionGeneration=2});
        await Denied();
        await f.Seed(f.Session.Snapshot.Get<LocalAccountSnapshot>()! with {Phase=LocalEntryPhase.Selected});
        await Denied();
    }
}
