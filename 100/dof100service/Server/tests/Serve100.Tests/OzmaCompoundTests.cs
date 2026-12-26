using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using static Serve100.Protocol.LocalOzmaCompoundPackets;

namespace Serve100.Tests;

internal static class OzmaCompoundTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Ozma compound C1903, S1903 and fixed five-group N2071",Packets);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Ozma compound PVF pool, four rounds, cold restore and single claim",Flow);
    }
    private static byte[] Request(ushort left,ushort right,int count,byte action=0)
    {
        var bytes=new byte[132];
        bytes[1]=action;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2),left);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4),right);
        for(int i=0;i<count;i++)BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12+i*4),LocalOzmaCompound.Pool[i]);
        return bytes;
    }
    private static Task Packets()
    {
        var body=Request(10,11,6);
        var request=Read(body);
        Check.Equal((0,10,11,6),((int)request.Action,(int)request.Left,(int)request.Right,request.Excluded.Length));
        Check.True(request.Excluded.SequenceEqual(LocalOzmaCompound.Pool.Take(6)));
        Check.Throws<ProtocolException>(()=>Read(body[..131]));
        body[6]=1;
        Check.Throws<ProtocolException>(()=>Read(body));
        body[6]=0;body[100]=1;
        Check.Throws<ProtocolException>(()=>Read(body));
        Check.Bytes([0,20,0,0,1,0,0,0,0],Reply(1,0,20));
        Check.Bytes([1,0,0,4,3,2,1],Reply(0,0x01020304));
        var result=LocalOzmaCompound.Pool[^1];
        var preview=State(result,request.Excluded.AsSpan());
        Check.Equal(630,preview.Length);
        Check.Equal((byte)1,preview[1]);
        Check.Equal(result,BitConverter.ToUInt32(preview,2));
        Check.Bytes(body[12..36],preview[6..30]);
        for(int i=1;i<5;i++)Check.Equal((byte)255,preview[i*126]);
        Check.Equal(5,State().Count(b=>b==255));
        return Task.CompletedTask;
    }
    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand,IModuleOutcome
    {
        public string Status=>"Seed";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,LocalDungeonState.Empty,
            new LocalChannelState(LocalChannelKind.Ozma,true,new(98,2,500,300,5))];
    }
    private sealed class Bootstrap(ICommandExecutor executor):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",seed)):executor.ExecuteAsync(command,context,token);
    }
    private static async Task Flow()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalOzmaCompoundCatalog(new LocalPvfItemTemplates(pvf));
        var pool=LocalOzmaCompound.Pool;
        Check.Equal(25,pool.Distinct().Count());
        foreach(uint id in pool)Check.Equal(id,catalog.Get(id).TemplateId);
        var f=await LocalGmGameTests.New("ozma-compound",weight:1000000);
        string path=Path.Combine(Program.Work,"ozma-compound-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,f.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!);
        await store.InitializeLocalEntryAsync(default);
        GameSession Open()=>new(4,new Bootstrap(new LocalOzmaCompoundExecutor(store,catalog,new FoundationExecutor())));
        async Task Login(GameSession session,bool seed)
        {
            LocalAccountSnapshot owner;
            using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();owner=login.Proposed;}
            using(var selected=await store.PrepareSaveAsync(owner,owner with {Phase=LocalEntryPhase.TownReady,Selected=owner.Characters.Single()},false,default))
            {selected.Commit();owner=selected.Proposed;}
            if(seed)
            {
                var before=await store.ReadAssetsAsync(owner,default);
                var items=LocalAssetMutations.PlanChange(owner,before,[],[..pool.Take(5).Select(i=>LocalOzmaCompound.Product(catalog.Get(i)))],new());
                using var save=await store.PrepareGameplayChangeAsync(owner,before,owner.Selected! with {Level=100},items,default);
                save.Commit();owner=save.ProposedAccount;
            }
            await session.SubmitAsync(new Seed(owner,await store.ReadAssetsAsync(owner,default)));
        }
        var frames=new List<WirePacket>();
        RouteContext Context(GameSession session)=>new(session,(raw,_)=>{
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var route=LocalOzmaCompoundModule.Routes().Single().Value;
        async Task Send(GameSession session,byte[] body,bool success)
        {
            frames.Clear();
            var result=await route.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1903,1,false,body,[]),Context(session),default);
            Check.True(result.Outcome==(success?"LocalOzmaCompoundApplied":"LocalOzmaCompoundRejected"),result.Detail??"");
            Check.True(frames.Select(f=>f.Opcode).SequenceEqual(success?new ushort[]{13,2071,1903}:[1903,2071]));
        }
        LocalItemAsset[] Gear(GameSession session)=>session.Snapshot.Get<LocalAssetsSnapshot>()!.Items
            .Where(i=>pool.Contains(i.Template.TemplateId)).OrderBy(i=>i.Slot).ToArray();
        byte[] saved;
        await using(var first=Open())
        {
            await Login(first,true);
            var gear=Gear(first);
            Check.Equal(5,gear.Length);
            var account=first.Snapshot.Get<LocalAccountSnapshot>()!;
            var bag=first.Snapshot.Get<LocalAssetsSnapshot>()!;
            var material=gear[0];
            var startRound=new LocalOzmaCompoundCommand(0,material.Slot,gear[1].Slot,pool[..6]);
            foreach(var attributes in new[]{material.Attributes with {Locked=true},material.Attributes with {Amalgamation=1},
                material.Attributes with {Reinforcement=1}})
            {
                var blocked=bag with {Items=bag.Items.Replace(material,material with {Attributes=attributes})};
                Check.Throws<InvalidDataException>(()=>LocalOzmaCompound.Plan(account,blocked,startRound,catalog));
            }
            await Send(first,Request(gear[0].Slot,gear[0].Slot,6),false);
            var start=Request(gear[0].Slot,gear[1].Slot,6);
            await Send(first,start,true);
            saved=frames[1].Body;
            Check.Equal(3,Gear(first).Length);
            await Send(first,start,false);
            Check.Bytes(saved,frames[1].Body);
            await store.ReleaseOwnerAsync(first.Id,default);
        }
        await using var again=Open();
        await Login(again,false);
        frames.Clear();
        await LocalOzmaCompoundModule.RestoreAsync(Context(again),1,default);
        Check.Bytes(saved,frames.Single().Body);
        var invalid=Request(0,Gear(again)[0].Slot,12);
        BinaryPrimitives.WriteUInt32LittleEndian(invalid.AsSpan(12),pool[^1]);
        await Send(again,invalid,false);
        Check.Bytes(saved,frames[1].Body);
        for(int round=2;round<=4;round++)
        {
            await Send(again,Request(0,Gear(again)[0].Slot,round*6),true);
            Check.Equal((byte)round,frames[1].Body[1]);
            Check.Equal(4-round,Gear(again).Length);
        }
        Check.Equal(pool[^1],BitConverter.ToUInt32(frames[1].Body,2));
        var owner=again.Snapshot.Get<LocalAccountSnapshot>()!;
        var remaining=again.Snapshot.Get<LocalAssetsSnapshot>()!;
        var product=LocalOzmaCompound.Product(catalog.Get(pool[^1]));
        var template=product.Template;
        int slots=LocalItemRules.BagLastSlot(template,remaining)-template.FirstBagSlot+1;
        var full=remaining with {Items=[..Enumerable.Range(template.FirstBagSlot,slots).Select(slot=>
            new LocalItemAsset(Guid.NewGuid(),template,1,0,(ushort)slot,product.Attributes,product.Raw119,[]))]};
        Check.Throws<InvalidDataException>(()=>LocalOzmaCompound.Plan(owner,full,new(1,0,0,[]),catalog));
        Check.Equal(pool[^1],owner.Selected!.Gameplay.OzmaCompound!.Result);
        await Send(again,Request(0,0,0,1),true);
        Check.Bytes(State(),frames[1].Body);
        Check.Bytes(Reply(1,pool[^1]),frames[2].Body);
        await Send(again,Request(0,0,0,1),false);
        var prize=Gear(again).Single();
        Check.Equal(pool[^1],prize.Template.TemplateId);
        Check.Equal((byte)3,prize.Raw119[114]);
        var cold=await SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!).ReadAssetsAsync(again.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.True(LocalItemRules.SameAssets(again.Snapshot.Get<LocalAssetsSnapshot>()!,cold));
    }
}
