using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CollectBoxTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Collection box restores 11 grids, switches themes and atomically shares librarian beads across characters",Flow);
    }
    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand,IModuleOutcome
    {
        public string Status=>"Seed";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,LocalDungeonState.Empty];
    }
    private sealed class Bootstrap(ICommandExecutor executor):ICommandExecutor,IFrameHandler
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",seed)):executor.ExecuteAsync(command,context,token);
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("LocalEntryTownReady"));
    }
    private static async Task Flow()
    {
        const uint bead=490708055;
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var rules=LocalCollectBoxCatalog.Load(pvf);
        var items=new LocalPvfItemTemplates(pvf);items.PrepareGm(bead);
        var seed=await LocalGmGameTests.New("collect-box",weight:1000000);
        await seed.Store.ReleaseOwnerAsync(seed.Account.OwnerGuid,default);
        LocalAccountSnapshot acc;
        using(var login=await seed.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();acc=login.Proposed;}
        using(var list=await seed.Store.PrepareSaveAsync(acc,acc with {Phase=LocalEntryPhase.CharacterList},false,default))
        {list.Commit();acc=list.Proposed;}
        using(var create=await seed.Store.PrepareCreateAsync(acc,"BoxAlly",new EvildomWarTests.RewardCharacters().Get(1)!,2,default))
        {create.Commit();acc=create.Proposed;}
        await seed.Store.ReleaseOwnerAsync(acc.OwnerGuid,default);
        string path=Path.Combine(Program.Work,"collect-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,seed.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        var bootstrap=new Bootstrap(new LocalCollectBoxExecutor(store,new(()=>rules),new FoundationExecutor()));
        var routes=LocalCollectBoxModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,143),bootstrap)])
            .ToDictionary(x=>x.Key.Opcode,x=>x.Value);
        var frames=new List<WirePacket>();
        void Sql(string text)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText=text;cmd.ExecuteNonQuery();
        }
        for(int step=0;step<3;step++)
        {
            await using var session=new GameSession(4,bootstrap);
            using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();acc=login.Proposed;}
            using(var select=await store.PrepareSaveAsync(acc,acc with {Phase=LocalEntryPhase.TownReady,Selected=acc.Characters[step%2]},false,default))
            {select.Commit();acc=select.Proposed;}
            var before=await store.ReadAssetsAsync(acc,default);
            if(step==0)
            {
                var next=LocalAssetMutations.PlanChange(acc,before,[],[new(items.GetGm(bead)!,2,new(0,0))],new(),preferQuickSlots:false);
                using var save=await store.PrepareGameplayChangeAsync(acc,before,acc.Selected!,next,default);
                save.Commit();acc=save.ProposedAccount;before=save.ProposedAssets;
            }
            await session.SubmitAsync(new Seed(acc,before));
            var context=new RouteContext(session,(raw,_)=>{
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            ushort seq=0;
            async Task Send(ushort op,byte[] body,bool ok=true)
            {
                frames.Clear();
                var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,++seq,body),TransportKind.Game,PacketDirection.ClientToServer);
                var result=await routes[op].HandleAsync(packet,context,default);
                if(op!=143)Check.True(frames[0].Class==1&&frames[0].Opcode==op&&frames[0].Body[0]==(ok?1:0),$"C{op}: {result.Outcome} {result.Detail}");
            }
            LocalCollectBoxState View()=>session.Snapshot.Get<LocalCollectBoxState>()!;
            long Count()=>session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Where(x=>x.Template.TemplateId==bead).Sum(x=>(long)x.Count);
            await Send(143,[0]);
            Check.True(frames.Count==11&&frames.All(x=>x.Opcode==1018&&x.Class==0));
            if(step==0)
            {
                Check.Bytes(Convert.FromHexString("0A00000000000100"),frames[9].Body);
                Check.Bytes(Convert.FromHexString("0B01000000000100"),frames[10].Body);
                ushort slot=before.Items.Single(x=>x.Template.TemplateId==bead).Slot;
                byte[] put=new PacketWriter().U8(10).U8(0).U16(slot).U32(bead).Bytes();
                await Send(1016,put,false);await Send(1015,[12],false);await Send(1015,[10]);
                Check.Bytes([1,10],frames[0].Body);
                await Send(1018,put,false);
                Sql("CREATE TRIGGER abort_collection AFTER INSERT ON native_account_doc WHEN NEW.domain='s9a1_collect_box_v1' BEGIN SELECT RAISE(ABORT,'rollback'); END");
                await Send(1016,put,false);
                Sql("DROP TRIGGER abort_collection");
                Check.True(Count()==2&&View().Pages[10].IsEmpty);
                await Send(1016,put);
                Check.True(frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{1016,13,1018}));
                Check.Bytes(new PacketWriter().U8(10).U8(1).U32(0).U8(1).U8(1).U32(bead).Bytes(),frames[2].Body);
                await Send(1016,put,false);
                Check.True(Count()==1&&View().Bonus is {Stats:10,Element:2,Fame:20});
            }
            else if(step==1)
            {
                Check.True(View().Selected==11&&View().Pages[10].SequenceEqual(new[]{bead})&&View().Bonus.Fame==0);
                await Send(1015,[10]);Check.Equal(20,View().Bonus.Fame);
                byte[] take=new PacketWriter().U8(10).U32(bead).Bytes();
                await Send(1017,take);await Send(1017,take,false);
                Check.True(Count()==1&&View().Bonus.Fame==0);
            }
            else Check.True(View().Selected==10&&View().Pages[10].IsEmpty&&Count()==1);
            await store.ReleaseOwnerAsync(session.Id,default);
        }
    }
}
