using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class AssetsTests
{
    private sealed class WeaponLoginOwner(LocalCharacter actor,LocalAssetsSnapshot inventory):ICommandExecutor,ILocalAssetsStore
    {
        public int Reads {get;private set;}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)
        {
            Reads++;
            return Task.FromResult(inventory with {Owner=expected.OwnerGuid});
        }
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new InvalidOperationException("Login changed a stable inventory");

        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var selected=new LocalAccountSnapshot("local",context.SessionId,1,LocalEntryPhase.Selected,[actor],actor);
            var loading=selected with {Phase=LocalEntryPhase.TownLoading};
            IModuleOutcome result=command switch
            {
                ObserveFrameCommand=>new LocalEntryOutcome(LocalEntryStatus.Selected,selected,true),
                LocalGameplayInitializeCommand=>new LocalGameplayOutcome(LocalGameplayStatus.Unchanged,selected,null),
                LocalTownSyncCommand=>new LocalEntryOutcome(LocalEntryStatus.TownLoading,loading,true),
                LocalAdventureProgressCommand=>throw new NotSupportedException(), // This host has no adventure ledger.
                _=>throw new InvalidOperationException(command.GetType().Name)
            };
            return ValueTask.FromResult(new CommandEffect("WeaponLogin",result));
        }
    }

    private static async Task NativeWeaponLogin()
    {
        bool previous=NativeGameCodec.Enabled;
        try
        {
            foreach(var (native,equipped,opcode) in new (bool,bool,ushort)[]{(true,true,120),(true,true,143),(true,false,120),(false,true,120)})
            {
                NativeGameCodec.Enabled=native;
                var weapon=Weapon() with {Qualification=new(true,[new(0,95)])};
                var inventory=new LocalAssetsSnapshot(Guid.Empty,1,1,0,[new(weapon,equipped?(byte)3:(byte)0,equipped?(ushort)12:(ushort)9,Raw())]);
                var actor=Account(equipped?weapon:null).Selected! with
                {
                    Stats=new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats,
                    Gameplay=new([new(95,1,0)],new(0,13,0,0,144,156,20261014,100,80),LocalQuestState.Empty,true)
                };
                var login=new WeaponLoginOwner(actor,inventory);
                await using var owner=new GameSession(8,new LocalAssetsExecutor(login,login));
                await owner.SubmitAsync(new ObserveFrameCommand("Select"));
                using var entry=new LocalEntryModule(new SqliteStateStore(Path.Combine(Program.Work,"weapon-login-unused.sqlite")),[],()=>0);
                var routes=new RouteRegistry(LocalSkillsModule.Routes(LocalAssetsModule.Routes(entry.Routes())));
                var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,16,false,
                    opcode==143?[0,36,0,0,0,1]:[],[]);
                var frames=new List<WirePacket>();
                var context=new RouteContext(owner,(raw,_)=>{
                    frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },(_,_)=>ValueTask.CompletedTask);
                Check.True(routes.TryGet(packet.Key,out var route));
                await route.HandleAsync(packet,context,default);
                Check.Equal(1,login.Reads);
                int appearance=frames.FindIndex(p=>p.Opcode==2&&p.Body[0]==0);
                int binding=frames.FindIndex(p=>p.Opcode==2&&p.Body[0]==1);
                int skills=frames.FindIndex(p=>p.Opcode==19);
                // Legacy scene initialization shares 376 with command locks but has a three-byte body.
                int locks=frames.FindIndex(p=>p.Opcode==376&&p.Body.Length==516);
                int worn=frames.FindIndex(p=>p.Opcode==14&&p.Body[0]==3);
                Check.Bytes(LocalSkillsModule.SkillsBody(actor),frames.Single(p=>p.Opcode==19).Body);
                Check.Equal(1,frames.Count(p=>p.Opcode==LocalEntryPackets.SceneIndexInitializeOp&&p.Body.Length==3));
                Check.Equal(1,frames.Count(p=>p.Opcode==376&&p.Body.Length==516));
                Check.Equal(native?1:2,frames.Count(p=>p.Opcode==376));
                Check.True(appearance>=0&&binding>appearance&&worn>binding);
                if(native&&equipped)
                {
                    Check.True(appearance<skills&&skills<binding&&binding<locks&&locks<worn);
                    Check.Equal(Template,BinaryPrimitives.ReadUInt32LittleEndian(frames[worn].Body.AsSpan(5)));
                }
                else Check.True(worn<locks&&locks<skills);
                Check.Equal(actor,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected);
            }
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}
