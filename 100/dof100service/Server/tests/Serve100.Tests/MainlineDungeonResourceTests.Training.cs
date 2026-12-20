using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class MainlineDungeonResourceTests
{
    private static async Task PoongjinTraining()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var towns=new LocalTownRoutes(resources);var catalog=new LocalDungeonCatalog(resources);
        Check.Equal(102,towns.DungeonGate(39,0)!.Value);
        var body=Convert.FromHexString("881300000000000001FFFF00000000000000000000");
        var request=RequestParser.Enter(body);
        Check.True(LocalDungeonPackets.SupportedTrainingOptions(request)&&!LocalDungeonPackets.SupportedOptions(request));
        foreach(var invalid in new[]{request with {Dungeon=3},request with {Difficulty=1},request with {Field5=1},
            request with {Field7=1},request with {Field8=2},request with {Field9=1},request with {Flag=1},request with {NativeExtension=1}})
            Check.True(!LocalDungeonPackets.SupportedTrainingOptions(invalid));

        string path=Path.Combine(Program.Work,"poongjin.db");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        var templates=new LocalEntryTests.SyntheticTemplates();
        var template=templates.Get(0)! with {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();account=list.Proposed;}
        using(var create=await store.PrepareCreateAsync(account,"TRAINING",template,1,default)){create.Commit();account=create.Proposed;}
        using(var exit=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString()))
        {
            db.Open();using var sql=db.CreateCommand();sql.CommandText="UPDATE local_entry_characters SET town=39,area=0,revision=revision+1";
            Check.Equal(1,sql.ExecuteNonQuery());
        }
        await using var owner=new GameSession(8,new LocalDungeonExecutor(store,towns,catalog,
            new LocalAssetsExecutor(store,new LocalEntryExecutor(store,templates)),store,clientDelegatedCombat:true));
        foreach(var command in new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand(),new LocalSelectCommand(0),
            new LocalTownSyncCommand(),new LocalTownSyncCommand()})await owner.SubmitAsync(command);
        var character=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        Check.True(character is {Town:39,Area:0});
        Check.True(catalog.GetForCharacter(2,5000,character,0,[],0) is null);
        Check.True(catalog.GetForCharacter(102,5000,character,0,[],1) is null);
        Check.True(catalog.GetForCharacter(102,5000,character,0,[],0,0,1) is null);
        using var module=new LocalEntryModule(store,[1],()=>0);
        var handlers=module.Routes().Where(r=>r.Key.Opcode is 15 or 16 or 37).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        ushort seq=0;
        async Task Send(ushort opcode,byte[] payload)
        {
            frames.Clear();
            await handlers[opcode].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,++seq,false,payload,[]),context,default);
        }
        await Send(16,body);
        Check.Equal((byte)0,frames.Single(p=>p.Class==1&&p.Opcode==16).Body[0]);
        await Send(15,[0x88,0x13,0,0]);
        Check.Equal(LocalDungeonPhase.Selecting,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        var bad=body.ToArray();bad[8]=2;await Send(16,bad);
        Check.Equal((byte)0,frames.Single(p=>p.Class==1&&p.Opcode==16).Body[0]);
        await Send(16,body);
        Check.Equal((byte)1,frames.Single(p=>p.Class==1&&p.Opcode==16).Body[0]);
        var run=owner.Snapshot.Get<LocalDungeonState>()!;
        Check.True(run is {Gate:102,Phase:LocalDungeonPhase.Loading,Room.MapId:36250,
            Definition:{Id:5000,EntryFatigueCost:0,RoomFatigueCost:0,DisableDrops:true,DisableExperience:true,DisableClearReward:true}});
        await Send(37,new byte[8]);
        Check.Equal(LocalDungeonPhase.Ready,owner.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.Equal(character.Gameplay.Progression.Fatigue,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);
    }
}
