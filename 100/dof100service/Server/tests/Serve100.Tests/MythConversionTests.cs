using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class MythConversionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Mythology conversion swaps every PVF group once, rerolls options and survives reopening",Flow);
    }
    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand,IModuleOutcome
    {
        public string Status=>"Seed";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,LocalDungeonState.Empty];
    }
    private sealed class Bootstrap(ICommandExecutor executor):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",seed)):executor.ExecuteAsync(command,context,token);
    }
    private static async Task Flow()
    {
        const uint ticket=490023508;
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(resources);
        var mythology=new LocalOculusBossEquipmentCatalog(resources,items);
        mythology.Prepare();
        var catalog=new LocalMythConversionCatalog(resources,items,mythology);
        var pools=catalog.Pools(ticket);
        Check.Equal(6,pools.Length);
        Check.True(pools.All(p=>p.Outputs.Length==35&&p.Outputs.All(x=>x.Weight==100))&&catalog.Pools(3037).IsEmpty);
        foreach(uint id in pools.SelectMany(p=>p.Outputs).Select(x=>x.Item).Distinct())
            Check.True(catalog.Create(id).Attributes.Mythology is {Valid:true},id.ToString());

        var old=await LocalGmGameTests.New("myth",weight:1000000);
        var path=Path.Combine(Program.Work,"myth-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,old.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        await using var session=new GameSession(4,new Bootstrap(new LocalMythConversionExecutor(store,catalog,new FoundationExecutor())));
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        items.PrepareGm(ticket);
        items.PrepareGm(3037);
        var grants=pools.Select(p=>catalog.Create(p.Inputs.Min())).Append(LocalGiftBoxRules.Grant(items.GetGm(ticket)!,6,DateTimeOffset.UtcNow))
            .Append(LocalGiftBoxRules.Grant(items.GetGm(3037)!,5,DateTimeOffset.UtcNow)).ToImmutableArray();
        var next=LocalAssetMutations.PlanChange(account,before,[],grants,new());
        using(var save=await store.PrepareGameplayChangeAsync(account,before,account.Selected! with {Level=100},next,default))
        {save.Commit();account=save.ProposedAccount;}
        await session.SubmitAsync(new Seed(account,await store.ReadAssetsAsync(account,default)));

        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var route=LocalMythConversionModule.Routes().Single().Value;
        async Task<RouteResult> Send(ushort slot,uint template,ushort pay)
        {
            frames.Clear();
            var body=new byte[9];
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1),slot);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3),template);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(7),pay);
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1908,1,body);
            return await route.HandleAsync(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer),context,default);
        }
        LocalAssetsSnapshot Now()=>session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var first=Now().Items.First(x=>x.Template.MythologyHash is not null);
        ushort paper=Now().Items.Single(x=>x.Template.TemplateId==3037).Slot;
        Check.Equal("LocalMythConversionInvalid",(await Send(first.Slot,first.Template.TemplateId,paper)).Outcome);
        Check.Equal("LocalMythConversionInvalid",(await Send(first.Slot,first.Template.TemplateId+1,paper)).Outcome);
        Check.True(frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{1908,488})&&frames[0].Body[0]==0);
        foreach(var source in Now().Items.Where(x=>x.Template.MythologyHash is not null).ToArray())
        {
            var pay=Now().Items.Single(x=>x.Template.TemplateId==ticket);
            var result=await Send(source.Slot,source.Template.TemplateId,pay.Slot);
            Check.True(result.Outcome=="LocalMythConversionApplied",result.Detail??"");
            Check.True(frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{13,1908}));
            var made=Now().Items.Single(x=>x.Location==0&&x.Slot==BinaryPrimitives.ReadUInt16LittleEndian(frames[1].Body.AsSpan(6)));
            var pool=pools.Single(p=>p.Inputs.Contains(source.Template.TemplateId));
            Check.True(made.Template.TemplateId!=source.Template.TemplateId&&pool.Outputs.Any(x=>x.Item==made.Template.TemplateId)
                &&made.Attributes.Mythology is {Valid:true}&&made.InstanceId!=source.InstanceId);
            Check.True(Now().Items.All(x=>x.InstanceId!=source.InstanceId));
        }
        Check.True(Now().Items.All(x=>x.Template.TemplateId!=ticket)&&Now().Items.Count(x=>x.Template.MythologyHash is not null)==6);
        var cold=await SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!).ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.True(LocalItemRules.SameAssets(Now(),cold));
    }
}
