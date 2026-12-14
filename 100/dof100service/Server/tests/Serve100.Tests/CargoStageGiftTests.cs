using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CargoStageGiftTests
{
    private sealed class Catalog:ILocalCargoStageGiftCatalog
    {
        public LocalItemTemplate? Source {get;}=new(LocalCargoStageGiftRules.SourceId,LocalItemKind.Stackable,65,120,
            ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64));
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort t,ushort a)=>false;
        public bool AllowsPosition(ushort t,ushort a,byte l,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint f,LocalTownPoint t,byte l)=>false;
        public LocalTownPoint? RoomExit(ushort t,ushort a,byte l)=>null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Cargo104 exact booster wire and stage qualification without fake item",Rules);
        yield return("Cargo104 SQLite atomic debit proof rollback and cold reconnect",Storage);
        yield return("Cargo104 actual C160 handler commit send failure and immediate replay",()=>Handler());
        yield return("Cargo104 quick-slot source C160 handler commit and replay",()=>Handler(8));
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 cargo104 complete source expiration and fixed service resource",Actual);}
    private static LocalCashPackageOpenCommand Request(LocalAssetsSnapshot a)=>new(160,
        LocalItemRules.All(a).Single(x=>x.Template.TemplateId==LocalCargoStageGiftRules.SourceId).Slot){RequestOpcode=160,RandomRequest=true};
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create()
    {
        var f=await QuestCinematicTests.Fixture.Create("cargo-stage-gift");var c=new Catalog();
        // The shared cinematic fixture starts with152 cargo slots. This isolated
        // test database must model a new8-slot cargo before granting its coupon.
        f.Sql("UPDATE local_entry_characters SET personal_capacity_100=8");
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(c.Source!,2,DateTimeOffset.UtcNow));
        using(var w=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        return(f,c);
    }
    private static async Task Rules()
    {
        var(f,c)=await Create();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();var request=Request(f.Assets);
        var body=LocalCommercePackets.CargoStageGiftOpened(request.Slot);
        Check.Equal(18,body.Length);var r=new PacketReader(body);Check.Equal((byte)1,r.U8());Check.Equal((byte)0,r.U8());
        Check.Equal(LocalCargoStageGiftRules.SourceId,r.U32());Check.Equal(request.Slot,r.U16());Check.Equal(1u,r.U32());Check.Equal(0u,r.U32());Check.Equal((ushort)0,r.U16());r.End();
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.SelectionBoxOpened(LocalCargoStageGiftRules.SourceId,request.Slot,[]));
        var native=LocalCommercePackets.ReadGiftBoxUse(new PacketWriter().U16(request.Slot).U32(1).Bytes());Check.True(native.Random);
        foreach(ushort capacity in new ushort[]{8,24,40,56,72,88})
        {
            var before=f.Assets with {PersonalCargoCapacity=capacity};var p=LocalCargoStageGiftRules.Plan(f.Account,before,request,c,now);
            Check.Equal((ushort)104,p.Assets.PersonalCargoCapacity);Check.Equal(1u,LocalItemRules.All(p.Assets).Single(x=>x.Template.TemplateId==LocalCargoStageGiftRules.SourceId).Count);
            Check.True(!LocalItemRules.All(p.Assets).Any(x=>x.Template.TemplateId==LocalCargoStageGiftRules.ServiceId));
            LocalCargoStageGiftRules.ValidatePlan(f.Account,before,p);
        }
        foreach(ushort cap in new ushort[]{0,9,104,120,264})
            Check.Throws<InvalidDataException>(()=>LocalCargoStageGiftRules.Plan(f.Account,f.Assets with {PersonalCargoCapacity=cap},request,c,now));
        Check.Throws<InvalidDataException>(()=>LocalCargoStageGiftRules.Plan(f.Account,f.Assets,request with {RandomRequest=false},c,now));
        Check.Throws<InvalidDataException>(()=>LocalCargoStageGiftRules.Plan(f.Account,f.Assets,request with {RequestOpcode=510},c,now));
        var source=LocalItemRules.All(f.Assets).Single(x=>x.Slot==request.Slot);
        for(ushort slot=3;slot<=8;slot++)
        {
            var before=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(x=>x.InstanceId==source.InstanceId?x with {Slot=slot}:x));
            var p=LocalCargoStageGiftRules.Plan(f.Account,before,request with {Slot=slot},c,now);
            Check.Equal((ushort)104,p.Assets.PersonalCargoCapacity);
            var remaining=LocalItemRules.All(p.Assets).Single(x=>x.InstanceId==source.InstanceId);
            Check.Equal(slot,remaining.Slot);Check.Equal(1u,remaining.Count);
            LocalCargoStageGiftRules.ValidatePlan(f.Account,before,p);
        }
        for(ushort slot=9;slot<=64;slot++)
            Check.Throws<InvalidDataException>(()=>LocalCargoStageGiftRules.Plan(f.Account,f.Assets,request with {Slot=slot},c,now));
        foreach(var attribute in new[]{source.Attributes with {Locked=true},source.Attributes with {ExpiresAt=now}})
        {
            var changed=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(x=>x.InstanceId==source.InstanceId?x with {Attributes=attribute}:x));
            Check.Throws<InvalidDataException>(()=>LocalCargoStageGiftRules.Plan(f.Account,changed,request,c,now));
        }
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();var before=f.Assets;var p=LocalCargoStageGiftRules.Plan(f.Account,before,Request(before),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.Store.PrepareGameplayChangeAsync(f.Account,before,p.Character,p.Assets,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.Store.PrepareCargoStageGiftAsync(f.Account,before,p with {Assets=p.Assets with {PersonalCargoCapacity=120}},default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.Store.PrepareCargoStageGiftAsync(f.Account,before,p with {Assets=before with {PersonalCargoCapacity=104}},default);});
        f.Sql("CREATE TRIGGER reject_cargo_stage BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'cargo stage rollback'); END");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var w=await f.Store.PrepareCargoStageGiftAsync(f.Account,before,p,default);w.Commit();});}
        finally{f.Sql("DROP TRIGGER reject_cargo_stage");}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        using(var w=await f.Store.PrepareCargoStageGiftAsync(f.Account,before,p,default)){w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        await f.Reconnect(Guid.NewGuid());Check.Equal((ushort)104,f.Assets.PersonalCargoCapacity);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==LocalCargoStageGiftRules.SourceId).Count);
        Check.Throws<InvalidDataException>(()=>LocalCargoStageGiftRules.Plan(f.Account,f.Assets,Request(f.Assets),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
    }
    private sealed record Boot(QuestCinematicTests.Fixture F):IModuleOutcome
    {public string Status=>"CargoStageBoot";public ImmutableArray<IModuleState> StateChanges=>[F.Account,F.Assets,new LocalChannelState(LocalChannelKind.Town)];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext context,CancellationToken token)=>c is ObserveFrameCommand {Name:"CargoStageBoot"}
        ?ValueTask.FromResult(new CommandEffect("CargoStageBoot",new Boot(f))):inner.ExecuteAsync(c,context,token);}
    private static async Task Handler(ushort? quickSlot=null)
    {
        var(f,c)=await Create();
        if(quickSlot is {} quick)
        {
            var source=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==LocalCargoStageGiftRules.SourceId);
            var move=new LocalAssetMove(9,0,quick,0,0,0,source.Slot,source.Template.TemplateId,0,uint.MaxValue,0,0);
            var moved=LocalAssetsRules.Plan(f.Account,f.Assets,move).Next;
            using var write=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,moved,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalCargoStageGiftExecutor(f.Store,c,new Towns(),new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CargoStageBoot"));
        var req=Request(f.Assets);var handler=LocalCommerceModule.Routes().Single(x=>x.Key.Opcode==160).Value;
        bool fail=true;var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{if(fail)throw new IOException("send failed");frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,160,160,new PacketWriter().U16(req.Slot).U32(1).Bytes()),TransportKind.Game,PacketDirection.ClientToServer);
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,context,default));
        Check.Equal((ushort)104,owner.Snapshot.Get<LocalAssetsSnapshot>()!.PersonalCargoCapacity);
        fail=false;await handler.HandleAsync(packet,context,default);Check.Equal(3,frames.Count);
        Check.Equal((ushort)160,frames[0].Opcode);Check.Equal(18,frames[0].Body.Length);Check.Equal((ushort)13,frames[1].Opcode);Check.Equal((ushort)13,frames[2].Opcode);
        Check.Equal(1u,LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single(x=>x.Template.TemplateId==LocalCargoStageGiftRules.SourceId).Count);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalPvfCargoStageGiftCatalog(provider);catalog.Prepare();Check.True(catalog.Source is not null);
        Check.Equal(LocalCargoStageGiftRules.SourceId,catalog.Source!.TemplateId);Check.True(catalog.Source.ResourceExpiration>0);
        Check.Equal((ushort)65,catalog.Source.FirstBagSlot);Check.Equal((ushort)120,catalog.Source.LastBagSlot);return Task.CompletedTask;
    }
}
