using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SpecialAssetsIntegrationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Special sort independent native20 wire and full UID detail lock expansion partition rules",SortRules);
        yield return("Special sort orders native20 avatar grade and part locked detail rollback repeat and reconnect",SortOrdersTcp);
        yield return("Special sort native20 real TCP avatar pet rollback repeat unsupported talisman and reconnect",SortTcp);
        yield return("Special sort unknown COMMIT retires owner and restores actual SQLite positions",SortUnknown);
        yield return("Pet hatch TCP commit rollback replay identities output and cold reconnect",HatchTcp);
        yield return("Native pet rows survive ordinary equipment updates and retain independent serials",NativePetProjection);
        yield return("Native aura and pet skins remain independent across C19 swaps and removal",NativeAuraAndPetSkins);
        yield return("Native pet equip and reverse unequip refresh serials before actors and retain the weapon",NativePetMove);
        yield return("Pet worn TCP slot26 update replacement empty clear and cold reconnect",()=>PetWornTcp(201));
        yield return("Pet worn TCP same-template stale target rejection resync and serial swap",()=>PetWornTcp(200));
        yield return("Pet nickname TCP default clear custom preservation movement and cold reconnect without saved mutation",PetNamesTcp);

        yield return("Pet skin TCP slot33 insert replace rollback replay remove and cold reconnect",PetSkinTcp);
        yield return("Special real SQLite UID detail serial rollback complete move and restart",Storage);
        yield return("Special real TCP28B avatar pet artifact move suffix actor and reloaded projection",Tcp);
        yield return("Aura skin TCP source slot9 to11 insert replace rollback replay and cold restore",AuraSkinTcp);
    }
    private static SqliteConnection Open(string path)
    {path=Path.GetFullPath(path);if(OperatingSystem.IsWindows() && !path.StartsWith(@"\\?\"))path=@"\\?\"+path;var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,ForeignKeys=true,Pooling=false}.ToString());db.Open();return db;}
    private static void Sql(string path,string sql){using var db=Open(path);using var c=db.CreateCommand();c.CommandText=sql;c.ExecuteNonQuery();}
    private static LocalAssetMove Move(ushort sequence,byte source,ushort slot,uint id,byte destination,ushort to,uint target=0)
        =>new(sequence,source,slot,id,0,destination,to,target,0,uint.MaxValue,0,0);
    private static async Task<LocalSpecialAssetsState> Seed(string path)
    {
        await CommerceIntegrationTests.Seed(path);var store=new SqliteStateStore(path);LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default)){select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);var grants=new[]{
            new LocalSpecialAssetGrant(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,id:100),new(1234567,37),new byte[153].ToImmutableArray(),Avatar:new(Guid.Empty,[],[],0)),
            new LocalSpecialAssetGrant(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet,id:200),new(0,0),new byte[153].ToImmutableArray(),Pet:new(Guid.Empty,0,"PET",1,0,100,0,0,0,0,0)),
            new LocalSpecialAssetGrant(SpecialAssetsTests.Template(LocalSpecialItemKind.PetArtifact,id:300),new(7654321,31),new byte[153].ToImmutableArray(),Artifact:new(Guid.Empty,27))};
        var profile=LocalAssetMutations.PlanSpecialGrant(account.Selected!.Gameplay,grants);var assets=LocalAssetMutations.PlanChange(account,before,[],[],new(Gold:-50,Cera:-5));
        Sql(path,"CREATE TRIGGER reject_special_seed BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'special seed rollback'); END");
        bool failed=false;try{using var rejected=await store.PrepareGameplayChangeAsync(account,before,account.Selected with {Gameplay=profile},assets,default);rejected.Commit();}catch(LocalEntryPersistenceException){failed=true;}
        Check.True(failed);Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        using(var db=Open(path)){using var c=db.CreateCommand();c.CommandText="SELECT next FROM local_asset_sequences WHERE name='pet_serial'";Check.Equal(1L,(long)c.ExecuteScalar()!);}
        Sql(path,"DROP TRIGGER reject_special_seed");
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected with {Gameplay=profile},assets,default))
        {Check.True(LocalSpecialAssetsRules.MatchesSpecialMaterialization(profile,write.ProposedAccount.Selected!.Gameplay));write.Commit();account=write.ProposedAccount;}
        var created=account.Selected!.Gameplay.SpecialAssets;Check.Equal(3,created.Items.Length);Check.Equal(1u,created.Items.Single(r=>r.Pet is not null).Pet!.NativeSerial);
        Check.Equal(6,created.Items.Select(r=>r.InstanceId).Concat(created.Items.Select(LocalSpecialAssetsRules.DetailIdentity)).Distinct().Count());
        using(var exit=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        // Offline persisted fixture represents source-owned complete existing details; grants above exercised the one actual writer.
        var frozen=created with {Items=created.Items.Select(row=>
        {
            byte[] raw=row.Core153.ToArray();raw[130]=77;raw[152]=91;
            return row with {Core153=raw.ToImmutableArray(),Avatar=row.Avatar is {} a?a with {Sockets=[1,2,3],Colors=[4,5],Option=7}:null,
                Pet=row.Pet is {} p?p with {Level=5,Exp=90,Satiety=80,SatietyMicros=1234,ModeFlag=1,Evolution=2,EvolutionProgress=3,TailFlag=1}:null};
        }).ToImmutableArray()};
        using(var db=Open(path))
        {using var c=db.CreateCommand();c.CommandText="UPDATE local_entry_characters SET gameplay_json=$profile,revision=revision+1";
            c.Parameters.AddWithValue("$profile",JsonSerializer.Serialize(account.Characters.Single().Gameplay with {SpecialAssets=frozen}));c.ExecuteNonQuery();}
        return frozen;
    }
    private static GameSession Owner(SqliteStateStore store)=>new(8,new LocalPetHatchExecutor(store,new HatchCatalog(),new LocalSpecialAssetsExecutor(store,new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new CommerceIntegrationTests.Characters())))));
    private static async Task Enter(GameSession owner){await owner.SubmitAsync(new LocalLoginCommand());await owner.SubmitAsync(new LocalListCommand());await owner.SubmitAsync(new LocalSelectCommand(0));await owner.SubmitAsync(new LocalTownSyncCommand());await owner.SubmitAsync(new LocalTownSyncCommand());}
    private static LocalAccountSnapshot Account(GameSession owner)=>owner.Snapshot.Get<LocalAccountSnapshot>()!;
    private static async Task<LocalSpecialAssetsOutcome> Run(GameSession owner,LocalAssetMove move)=>(LocalSpecialAssetsOutcome)(await owner.SubmitAsync(new LocalSpecialAssetsMoveCommand(move))).Outcome!;
    private static async Task Storage()
    {
        string path=Path.Combine(Program.Work,"special-storage.db");var seed=await Seed(path);var store=new SqliteStateStore(path);LocalSpecialAssetsState committed;
        await using(var owner=Owner(store))
        {
            await Enter(owner);var avatar=await Run(owner,Move(60,1,0,100,3,0));Check.Equal(LocalSpecialAssetsStatus.Moved,avatar.Result);
            Check.True(LocalSpecialAssetsRules.Same(seed.Items.Single(r=>r.Avatar is not null) with {Location=3},Account(owner).Selected!.Gameplay.SpecialAssets.Items.Single(r=>r.Avatar is not null)));
            Check.Equal(450L,avatar.Assets!.Gold);Check.Equal(45L,avatar.Assets.Cera);long revision=Account(owner).Selected!.Revision;
            Sql(path,"CREATE TRIGGER reject_special_move BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'special move rollback'); END");
            var failure=await Run(owner,Move(61,7,0,200,3,26));Check.Equal(LocalSpecialAssetsStatus.PersistenceFailure,failure.Result);Check.Equal(revision,Account(owner).Selected!.Revision);
            Check.True(Account(owner).Selected!.Gameplay.SpecialAssets.Items.Single(r=>r.Pet is not null).Location==7);
            Sql(path,"DROP TRIGGER reject_special_move");var pet=await Run(owner,Move(61,7,0,200,3,26));Check.Equal(LocalSpecialAssetsStatus.Moved,pet.Result);
            Check.Equal(seed.Items.Single(r=>r.Pet is not null).Pet,Account(owner).Selected!.Gameplay.SpecialAssets.Items.Single(r=>r.Pet is not null).Pet);
            revision=Account(owner).Selected!.Revision;Check.Equal(LocalSpecialAssetsStatus.Replayed,(await Run(owner,Move(61,7,0,200,3,26))).Result);Check.Equal(revision,Account(owner).Selected!.Revision);
            Check.Equal(LocalSpecialAssetsStatus.Rejected,(await Run(owner,Move(62,7,160,300,3,28))).Result);
            Check.Equal(LocalSpecialAssetsStatus.Moved,(await Run(owner,Move(63,7,160,300,3,27))).Result);committed=Account(owner).Selected!.Gameplay.SpecialAssets;
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        var restarted=new SqliteStateStore(path);await restarted.InitializeLocalEntryAsync(default);await using var reconnect=Owner(restarted);await Enter(reconnect);
        Check.True(LocalSpecialAssetsRules.SameState(committed,Account(reconnect).Selected!.Gameplay.SpecialAssets));var assets=await restarted.ReadAssetsAsync(Account(reconnect),default);Check.Equal(450L,assets.Gold);Check.Equal(45L,assets.Cera);
        Check.Equal(LocalSpecialAssetsStatus.Rejected,(await Run(reconnect,Move(64,7,0,200,3,26))).Result);
    }
    private static async Task Tcp()
    {
        string folder=Path.Combine(Program.Work,"special-tcp");Directory.CreateDirectory(folder);var seed=await Seed(Path.Combine(folder,"special.db"));
        await using(var fixture=await Fixture.Create(folder))
        {
            using var socket=await fixture.Open();await Enter(socket);
            await Send(socket,19,MoveBody(1,0,100,3,0),60);Check.Bytes([1,1,0,0,0,0,0,0,3,0,0],(await Expected(socket,1,19,60)).Body);
            await Expected(socket,0,13,60);var actor=await Expected(socket,0,2,60);Check.Equal((byte)1,actor.Body[0]);
            var bag=await Expected(socket,0,13,60);Check.Bytes([1,0,0,0,0],bag.Body);var worn=await Expected(socket,0,14,60);Check.Equal(3+12*119+17,worn.Body.Length);
            Check.Equal(100u,BinaryPrimitives.ReadUInt32LittleEndian(worn.Body.AsSpan(5)));Check.Bytes([1,2,3],worn.Body.AsSpan(126,3).ToArray());await Expected(socket,0,2,60);
            await Send(socket,19,MoveBody(7,0,200,3,26),61);Check.Equal(11,(await Expected(socket,1,19,61)).Body.Length);await Expected(socket,0,13,61);var petActor=await Expected(socket,0,2,61);Check.True(petActor.Body.AsSpan().IndexOf(BitConverter.GetBytes(seed.Items.Single(r=>r.Pet is not null).Pet!.NativeSerial))>=0);
            await Expected(socket,0,13,61);await Expected(socket,0,14,61);var wornPet=await Expected(socket,0,14,61);
            Check.Equal((ushort)26,BinaryPrimitives.ReadUInt16LittleEndian(wornPet.Body.AsSpan(3)));Check.Equal(200u,BinaryPrimitives.ReadUInt32LittleEndian(wornPet.Body.AsSpan(5)));
            Check.Bytes(Convert.FromHexString("010100000050015A0000000203050300000050455401"),(await Expected(socket,0,105,61)).Body);await Expected(socket,0,2,61);
            await Send(socket,19,MoveBody(7,160,300,3,27),62);await Expected(socket,1,19,62);await Expected(socket,0,13,62);await Expected(socket,0,2,62);await Expected(socket,0,13,62);
            var artifact=await Expected(socket,0,14,62);Check.Equal(300u,BinaryPrimitives.ReadUInt32LittleEndian(artifact.Body.AsSpan(5)));await Expected(socket,0,14,62);await Expected(socket,0,105,62);await Expected(socket,0,2,62);
            await Send(socket,19,MoveBody(7,139,999,3,26),63);Check.Bytes(LocalAssetsPackets.MoveRejected(7,3),(await Expected(socket,1,19,63)).Body);
        }
        await using(var restarted=await Fixture.Create(folder))
        {using var socket=await restarted.Open();var packets=await Enter(socket);
            Check.Bytes([0,2,1,7],packets.Where(p=>p.Opcode==13).Select(p=>p.Body[0]).ToArray());
            Check.True(packets.Any(p=>p.Opcode==53));
            foreach(var wallet in packets.Where(p=>p.Opcode==53))Check.Bytes(LocalEntryPackets.AccountWallet(45,0),wallet.Body);
            Check.True(packets.Any(p=>p.Opcode==105 && p.Body.Length>1));
            Check.True(restarted.Account.Selected!.Gameplay.SpecialAssets.Items.All(r=>r.Location==3));Check.Equal(seed.Items.Single(r=>r.Pet is not null).Pet,restarted.Account.Selected.Gameplay.SpecialAssets.Items.Single(r=>r.Pet is not null).Pet);}
    }
    private static byte[] MoveBody(byte source,ushort slot,uint id,byte destination,ushort to)=>new PacketWriter().U8(source).U16(slot).U32(id).U32(0).U8(destination).U16(to).U32(0).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
    private static async Task Send(Socket socket,ushort op,byte[] body,ushort sequence)
    {byte[] frame=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,sequence,body);int at=0;while(at<frame.Length)at+=await socket.SendAsync(frame.AsMemory(at),SocketFlags.None);}
    private static async Task<WirePacket> Read(Socket socket)
    {
        async Task Exact(Memory<byte> b){using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));int at=0;while(at<b.Length){int n=await socket.ReceiveAsync(b[at..],SocketFlags.None,timeout.Token);if(n==0)throw new EndOfStreamException();at+=n;}}
        byte[] prefix=new byte[16];await Exact(prefix);int length=BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(3));if(length is <16 or >1048576)throw new IOException("Invalid special response frame");
        byte[] frame=new byte[length];prefix.CopyTo(frame,0);await Exact(frame.AsMemory(16));return PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient);
    }
    private static async Task<WirePacket> Expected(Socket socket,byte cls,ushort op,ushort seq){var p=await Read(socket);Check.Equal(cls,p.Class);Check.Equal(op,p.Opcode);Check.Equal(seq,p.Sequence);return p;}
    private static async Task<List<WirePacket>> Enter(Socket socket)
    {
        await Send(socket,8,[255,255,2],1);await Expected(socket,0,2,1);await Send(socket,4,[0,0],10);while((await Read(socket)).Opcode!=1378){ }
        await Send(socket,143,Convert.FromHexString("002400000001"),11);var packets=new List<WirePacket>();for(int n=0;n<50;n++){var packet=await Read(socket);packets.Add(packet);if(packet.Opcode==14 && packet.Body.Length>=3 && BinaryPrimitives.ReadUInt16LittleEndian(packet.Body.AsSpan(1))==12)break;}
        var mailbox=await Expected(socket,0,97,11);Check.Bytes(new byte[6],mailbox.Body);packets.Add(mailbox);
        var alarm=await Expected(socket,0,99,11);Check.Bytes([0,0],alarm.Body);packets.Add(alarm);
        await Send(socket,120,[],12);await Expected(socket,1,120,12);packets.Add(await Expected(socket,0,2,12));return packets;
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public required SqliteStateStore Store {get;init;}public required TcpServer Server {get;init;}public required LocalEntryModule Entry {get;init;}public required JsonLinesDiagnosticSink Sink {get;init;}
        public List<GameSession> Sessions {get;}=[];public LocalAccountSnapshot Account=>Sessions.Last().Snapshot.Get<LocalAccountSnapshot>()!;
        public static async Task<Fixture> Create(string folder,ILocalPetNameCatalog? petNames=null,ILocalInventorySortCatalog? sorting=null,Action<IEnumerable<LocalInventorySortSource>>? prepareSort=null)
        {
            var store=new SqliteStateStore(Path.Combine(folder,"special.db"));await store.InitializeLocalEntryAsync(default);var sink=new JsonLinesDiagnosticSink(Path.Combine(folder,"frames.jsonl"));TcpServer? server=null;Fixture? fixture=null;
            var entry=new LocalEntryModule(store,Encoding.UTF8.GetBytes("[server]\n0\n19 `#ch.19` 22 `synthetic-only`\n[/server]\n"),()=>server!.GamePort);
            server=new(new(){ChannelPort=0,GamePort=0},RouteRegistry.Foundation(LocalPetHatchModule.Routes(LocalSpecialAssetsModule.Routes(LocalAssetsModule.Routes(entry.Routes(),prepareSort))),false),sink,NullLogger.Instance,
                ()=>{var owner=new GameSession(8,new ChannelEntryExecutor(new LocalMailboxPresentationExecutor(new LocalPetHatchExecutor(store,new HatchCatalog(),new LocalSpecialAssetsExecutor(store,new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new CommerceIntegrationTests.Characters()),sortCatalog:sorting))))));fixture!.Sessions.Add(owner);return owner;},entry,petNames:petNames);
            fixture=new(){Store=store,Server=server,Entry=entry,Sink=sink};await server.StartAsync();return fixture;
        }
        public async Task<Socket> Open(){var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};await socket.ConnectAsync(IPAddress.Loopback,Server.GamePort);await Expected(socket,1,1,0);return socket;}
        public async ValueTask DisposeAsync(){await Server.DisposeAsync();Entry.Dispose();await Sink.DisposeAsync();}
    }
}
