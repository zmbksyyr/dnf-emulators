using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class ContainerCouponTests
{
    private sealed class Catalog:ILocalContainerCouponCatalog
    {
        public LocalItemTemplate Inventory=new(490709683,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64));
        public LocalItemTemplate Cargo=new(490709474,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('B',64));
        public LocalContainerCouponSource? Source(uint id)=>id==Inventory.TemplateId?new(Inventory,false,true,true,true)
            :id==Cargo.TemplateId?new(Cargo,true,true,true,false):null;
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
        yield return("Container coupons independent native400422 vectors and complete source qualification",Rules);
        yield return("Container coupons SQLite source capacity rollback proof and reconnect",Storage);
        yield return("Container422 no invented ACK committed capacity send failure and replay",()=>Handler());
        yield return("Container422 quick-slot source native request commit and replay",()=>Handler(7));
        yield return("Container422 native length probe retains the high byte for all supported slot ranges",Padded);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 container coupons all registered41 inventory22 cargo sources",Actual);}
    private static LocalContainerCouponCommand Request(LocalAssetsSnapshot a,bool cargo=false,ushort seq=422)
        =>new(seq,LocalItemRules.All(a).Single(x=>x.Template.TemplateId==(cargo?490709474u:490709683u)).Slot,cargo);
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create()
    {
        var f=await QuestCinematicTests.Fixture.Create("container-coupon");var c=new Catalog();
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(c.Inventory,3,DateTimeOffset.UtcNow),LocalGiftBoxRules.Grant(c.Cargo,2,DateTimeOffset.UtcNow));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        return(f,c);
    }
    private static async Task Rules()
    {
        Check.Equal((ushort)65,LocalContainerCouponPackets.Read([65,0]));
        Check.Bytes([1],LocalContainerCouponPackets.CargoResult(true));Check.Bytes([0,0,0],LocalContainerCouponPackets.CargoResult(false));
        foreach(var b in new byte[][]{[],[65],[65,0,0],[64,0],[121,0]})Check.Throws<ProtocolException>(()=>LocalContainerCouponPackets.Read(b));
        var(f,c)=await Create();var request=Request(f.Assets);long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(ushort expansion in new ushort[]{0,8,16})
        {
            var before=f.Assets with {BagExpansion=expansion};var p=LocalContainerCouponRules.Plan(f.Account,before,request,c,now);
            Check.Equal((ushort)(expansion+8),p.Assets.BagExpansion);Check.Equal(before.Cera,p.Assets.Cera);Check.Equal(before.Gold,p.Assets.Gold);
            Check.Equal(2u,LocalItemRules.All(p.Assets).Single(x=>x.Template.TemplateId==c.Inventory.TemplateId).Count);
            LocalContainerCouponRules.ValidatePlan(f.Account,before,p);
        }
        Check.Throws<InvalidDataException>(()=>LocalContainerCouponRules.Plan(f.Account,f.Assets with {BagExpansion=24},request,c,now));
        Check.Throws<InvalidDataException>(()=>LocalContainerCouponRules.Plan(f.Account,f.Assets,request with {Cargo=true},c,now));
        var source=LocalItemRules.All(f.Assets).Single(x=>x.Slot==request.SourceSlot);
        foreach(bool cargoSource in new[]{false,true})
        {
            var use=Request(f.Assets,cargoSource);
            var row=LocalItemRules.All(f.Assets).Single(x=>x.Slot==use.SourceSlot);
            for(ushort slot=3;slot<=8;slot++)
            {
                Check.Equal(slot,LocalContainerCouponPackets.Read(new PacketWriter(2).U16(slot).Bytes()));
                // Acquisition now occupies quick positions too. Relocate the
                // other occupant to the source's vacated slot, preserving both UIDs.
                var before=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(x=>x.InstanceId==row.InstanceId
                    ?x with {Slot=slot}:x.Location==0&&x.Slot==slot?x with {Slot=row.Slot}:x));
                var p=LocalContainerCouponRules.Plan(f.Account,before,use with {SourceSlot=slot},c,now);
                Check.Equal(row.Count-1,LocalItemRules.All(p.Assets).Single(x=>x.InstanceId==row.InstanceId).Count);
                Check.Equal(slot,LocalItemRules.All(p.Assets).Single(x=>x.InstanceId==row.InstanceId).Slot);
                LocalContainerCouponRules.ValidatePlan(f.Account,before,p);
            }
            for(ushort slot=9;slot<=64;slot++)
            {
                Check.Throws<ProtocolException>(()=>LocalContainerCouponPackets.Read(new PacketWriter(2).U16(slot).Bytes()));
                Check.Throws<InvalidDataException>(()=>LocalContainerCouponRules.Plan(f.Account,f.Assets,use with {SourceSlot=slot},c,now));
            }
        }
        var locked=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(x=>x.InstanceId==source.InstanceId?x with {Attributes=x.Attributes with {Locked=true}}:x));
        Check.Throws<InvalidDataException>(()=>LocalContainerCouponRules.Plan(f.Account,locked,request,c,now));
        var cargo=LocalContainerCouponRules.Plan(f.Account,f.Assets with {PersonalCargoCapacity=248},Request(f.Assets,true),c,now);
        Check.Equal((ushort)264,cargo.Assets.PersonalCargoCapacity);
        Check.Throws<InvalidDataException>(()=>LocalContainerCouponRules.Plan(f.Account,f.Assets with {PersonalCargoCapacity=264},Request(f.Assets,true),c,now));
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var before=f.Assets;var p=LocalContainerCouponRules.Plan(f.Account,before,Request(before),c,now);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.Store.PrepareGameplayChangeAsync(f.Account,before,p.Character,p.Assets,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.Store.PrepareContainerCouponAsync(f.Account,before,p with {Assets=p.Assets with {Gold=p.Assets.Gold+1}},default);});
        f.Sql("CREATE TRIGGER reject_container BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'container rollback'); END");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var w=await f.Store.PrepareContainerCouponAsync(f.Account,before,p,default);w.Commit();});}
        finally{f.Sql("DROP TRIGGER reject_container");}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        using(var w=await f.Store.PrepareContainerCouponAsync(f.Account,before,p,default))
        {w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        ushort expansion=f.Assets.BagExpansion;var instance=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==c.Inventory.TemplateId);
        await f.Reconnect(Guid.NewGuid());Check.Equal(expansion,f.Assets.BagExpansion);
        var restored=LocalItemRules.All(f.Assets).Single(x=>x.InstanceId==instance.InstanceId);Check.Equal(2u,restored.Count);
        var cargo=LocalContainerCouponRules.Plan(f.Account,f.Assets,Request(f.Assets,true),c,now);
        using(var w=await f.Store.PrepareContainerCouponAsync(f.Account,f.Assets,cargo,default)){w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
        ushort capacity=f.Assets.PersonalCargoCapacity;await f.Reconnect(Guid.NewGuid());Check.Equal(capacity,f.Assets.PersonalCargoCapacity);
    }
    private sealed record Boot(QuestCinematicTests.Fixture F):IModuleOutcome
    {public string Status=>"CouponBoot";public ImmutableArray<IModuleState> StateChanges=>[F.Account,F.Assets,new LocalChannelState(LocalChannelKind.Town)];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext context,CancellationToken token)=>c is ObserveFrameCommand {Name:"CouponBoot"}
        ?ValueTask.FromResult(new CommandEffect("CouponBoot",new Boot(f))):inner.ExecuteAsync(c,context,token);}
    private static Task Padded()
    {
        _=LocalContainerCouponModule.Routes().ToArray();
        var probe=BodyProbes.For(422)!;
        int block=Cn115CipherDispatch.Slots[Cn115CipherDispatch.SelectAlgo(422)].BlockSize;
        WirePacket Decode(byte[] raw)=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
        byte[] Frame(byte[] body)=>PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,422,9,body);
        foreach(byte slot in new byte[]{3,8,65,120})
        {
            var padded=new byte[block];padded[0]=slot;
            var options=NativeGameCodec.LengthCandidates(Frame(padded)).Select(Decode).ToArray();
            Check.Equal(1,options[0].Body.Length);Check.Bytes([slot,0],options.Single(probe.Accepts).Body);
            Check.True(!probe.Accepts(Decode(Frame([slot,0,1]))));
        }
        foreach(byte slot in new byte[]{0,2,9,64,121})
            Check.True(!probe.Accepts(Decode(Frame([slot,0]))));
        return Task.CompletedTask;
    }
    private static async Task Handler(ushort? quickSlot=null)
    {
        var(f,c)=await Create();
        if(quickSlot is {} quick)
        {
            var source=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==c.Inventory.TemplateId);
            var move=new LocalAssetMove(9,0,quick,0,0,0,source.Slot,source.Template.TemplateId,0,uint.MaxValue,0,0);
            var moved=LocalAssetsRules.Plan(f.Account,f.Assets,move).Next;
            using var write=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,moved,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalContainerCouponExecutor(f.Store,c,new Towns(),new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("CouponBoot"));
        var request=Request(f.Assets);var handler=LocalContainerCouponModule.Routes().Single(x=>x.Key.Opcode==422).Value;
        bool fail=true;var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{if(fail)throw new IOException("send failed");frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,422,422,new PacketWriter(2).U16(request.SourceSlot).Bytes()),TransportKind.Game,PacketDirection.ClientToServer);
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,context,default));
        Check.Equal(2u,LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single(x=>x.Template.TemplateId==c.Inventory.TemplateId).Count);
        fail=false;await handler.HandleAsync(packet,context,default);Check.Equal(1,frames.Count);Check.Equal((byte)0,frames[0].Class);Check.Equal((ushort)13,frames[0].Opcode);
        Check.Equal(2u,LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single(x=>x.Template.TemplateId==c.Inventory.TemplateId).Count);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var c=new LocalPvfContainerCouponCatalog(provider);c.Prepare();
        Check.Equal(63,LocalPvfContainerCouponCatalog.SourceIds.Length);
        Check.Equal(63,c.Templates.Count());Check.Equal(0,c.Unsupported.Count);
        Check.Equal(41,LocalPvfContainerCouponCatalog.SourceIds.Count(id=>c.Source(id) is {Cargo:false}));
        Check.Equal(22,LocalPvfContainerCouponCatalog.SourceIds.Count(id=>c.Source(id) is {Cargo:true}));
        Check.True(c.Source(490709683) is {Cargo:false,Village:true,Seria:true,ForbidScene8:true});
        Check.True(c.Source(490709474) is {Cargo:true});
        foreach(uint id in LocalPvfContainerCouponCatalog.SourceIds)
        {
            var s=c.Source(id);Check.True(s is not null||c.Unsupported.ContainsKey(id));
            if(s is null)continue;
            Check.True(LocalItemRules.ValidTemplate(s.Template));Check.Equal(id,s.Template.TemplateId);
        }
        return Task.CompletedTask;
    }
}
