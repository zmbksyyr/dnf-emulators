using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class MiningCarbonTests
{
    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand,IModuleOutcome
    {
        public string Status=>"Seed";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    private sealed class Bootstrap(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",seed)):inner.ExecuteAsync(command,context,token);
    }
    private sealed class Templates:ILocalItemTemplates,ILocalEventItemCatalog
    {
        public LocalEventItemAction? EventAction(uint template)=>Cases.FirstOrDefault(x=>x.Id==template).Value is >0 and var amount
            ?new(4170,1,(uint)amount,new string('D',64),true):null;
        public LocalItemTemplate? Get(uint id)=>new LocalItemTemplate(id,LocalItemKind.Stackable,
            65,120,ushort.MaxValue,10000,0,1,ushort.MaxValue,new string('D',64))
            {PvfGiftItem=true,ResourceExpiration=int.MaxValue};
    }
    private sealed class OtherUse:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("OtherUse"));
    }

    private static readonly (uint Id,int Value)[] Cases=[(490023726,1250),(490023727,1500),(490023728,1750),(490023729,10000)];
    internal static Task Actual()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var templates=new LocalPvfItemTemplates(provider);
        foreach(var (id,amount) in Cases)
        {
            templates.PrepareGm(id);
            Check.Equal(amount,templates.EventAction(id)!.MiningAmount);
            Check.Equal(templates.GetGm(id)!.ResourceHash,templates.EventAction(id)!.ResourceHash);
        }
        templates.PrepareGm(490023730);
        Check.True(templates.EventAction(490023730) is null);
        return Task.CompletedTask;
    }
    public static async Task Verify(GameSession previous,SqliteStateStore store)
    {
        var now=DateTimeOffset.UtcNow;
        var templates=new Templates();
        var executor=new LocalMiningExecutor(store,store,templates,new FoundationExecutor(),()=>now);
        await using var session=new GameSession(4,new Bootstrap(executor));
        int character=previous.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Id;
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single(c=>c.Id==character)},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var cases=Cases;
        var planned=LocalAssetsRules.PlanGrant(account,before,
            cases.Select(row=>LocalGiftBoxRules.Grant(templates.Get(row.Id)!,2,now)).ToArray());
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,planned,default))
        {
            write.Commit();
            account=write.ProposedAccount;
            before=write.ProposedAssets;
        }
        await session.SubmitAsync(new Seed(account,before));
        int ore=(await store.ReadMiningAsync(account,default)).TotalOre;
        var route=LocalMiningCarbonModule.Routes([
            new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),new OtherUse())],templates).Single().Value;
        var sent=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>{
            sent.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        ushort sequence=91;
        WirePacket Use(ushort slot)=>new(TransportKind.Game,PacketDirection.ClientToServer,1,507,sequence++,false,
            new PacketWriter().U16(slot).U8(0).U32(0).U32(140).U32(0).U32(0).Bytes(),[]);
        var ordinary=before.Items.Single(i=>i.Template.TemplateId==LocalMiningState.Coin);
        Check.Equal("OtherUse",(await route.HandleAsync(Use(ordinary.Slot),context,default)).Outcome);
        foreach(var (id,value) in cases)
        {
            var source=before.Items.Single(i=>i.Template.TemplateId==id);
            var packet=Use(source.Slot);
            var stale=await session.SubmitAsync(new LocalMiningCarbonCommand(packet.Sequence,source.Slot,Guid.NewGuid(),id));
            Check.True(stale.Outcome is LocalMiningOutcome {Accepted:false});
            sent.Clear();
            Check.Equal("LocalMiningCarbonUsed",(await route.HandleAsync(packet,context,default)).Outcome);
            Check.True(sent.Select(p=>(p.Class,p.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,507),(0,13),(0,1985),(0,1981),(0,488)}));
            Check.Bytes(LocalQuestTicketPackets.Accepted(LocalQuestTicketPackets.Read(packet.Body)),sent[0].Body);
            ore+=value;
            Check.Equal(ore,BinaryPrimitives.ReadInt32LittleEndian(sent[2].Body.AsSpan(8)));
            Check.Equal(ore,BinaryPrimitives.ReadInt32LittleEndian(sent[3].Body.AsSpan(8)));
            Check.Bytes(LocalServerNoticePackets.Announcement($"已获得{value}个兰迪晶炭，矿区余额为{ore}。"),sent[4].Body);
            sent.Clear();
            Check.Equal("LocalMiningCarbonRejected",(await route.HandleAsync(packet,context,default)).Outcome);
            Check.Equal((byte)0,sent[0].Body[0]);
            Check.Equal((ushort)488,sent[1].Opcode);
            var current=session.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Equal(ore,(await store.ReadMiningAsync(current,default)).TotalOre);
            Check.Equal(1u,(await store.ReadAssetsAsync(current,default)).Items.Single(i=>i.Template.TemplateId==id).Count);
        }
    }
}
