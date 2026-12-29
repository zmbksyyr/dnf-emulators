using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class LocalCharacterRenameTests
{
    private sealed class Catalog:ILocalCharacterRenameCatalog
    {
        public LocalCashOffer? Purchase {get;set;}=new(100902,2682290,1,8800);
        public LocalItemTemplate Bag=new(2660698,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64));
        public LocalCharacterRenameSource? Source(uint id)=>id switch
        {2660698=>new(Bag,false),2682290=>new(Bag with {TemplateId=id,MinimumLevel=30},true),_=>null};
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>true;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Character rename135 501 exact native bodies encoding and roster qualification",Wire);
        yield return("Character rename purchase and bag source proofs reject forged state and roll back",Grant);
        yield return("Character rename selector atomic rename global collision old-name reservation and reconnect",Complete);
        yield return("Character rename lets import-prefixed names change without a card and keeps other names gated",Imported);
        yield return("Character rename owner replay exact purchase and bag rejection preserve unrelated goods",Owner);
        yield return("Character rename501 and135 handlers commit before replies and survive send failure replay",()=>Handler(false));
        yield return("Character rename501 native return waits for C8 before roster and C135",()=>Handler(true));
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 character rename source pair and exact instant purchase resource policy",Actual);}
    private static Task Wire()
    {
        var request=LocalCharacterRenamePackets.ReadRename(Convert.FromHexString("01030000004F6C64030000004E657701"));
        Check.Equal((byte)1,request.Index);Check.Equal("Old",request.OldName);Check.Equal("New",request.NewName);Check.Equal((byte)1,request.Reason);
        Check.Equal((ushort)65,LocalCharacterRenamePackets.ReadActivate([65,0]));
        Check.Bytes([1],LocalCharacterRenamePackets.Accepted());Check.Bytes([0,20,0],LocalCharacterRenamePackets.Rejected(20));
        foreach(var bytes in new byte[][]{[],[65],[65,0,0]})Check.Throws<ProtocolException>(()=>LocalCharacterRenamePackets.ReadActivate(bytes));
        foreach(string bad in new[]{"01030000004F6C64030000004E6577","01030000004F6C64030000004E65770100","01030000004F6C64030000004E007701","01030000004F6C64030000004E657703"})
            Check.Throws<ProtocolException>(()=>LocalCharacterRenamePackets.ReadRename(Convert.FromHexString(bad)));
        Check.True(LocalCharacterRenameRules.ValidNewName("六个中文字符"));Check.True(!LocalCharacterRenameRules.ValidNewName("七个中文字符啊"));
        Check.True(LocalCharacterRenameRules.ValidNewName("abcdefghijkl"));Check.True(!LocalCharacterRenameRules.ValidNewName("abcdefghijklm"));
        Check.True(!LocalCharacterRenameRules.ValidNewName("bad name"));Check.True(!LocalCharacterRenameRules.ValidNewName("a\0b"));
        var view=new LocalCharacterView(1,"ab",0,1,0,1,new byte[92],true){RenamePending=true,PurchasedRename=true};
        // 15-byte roster header + display U16 + DSTR U32 + two encoded bytes.
        var roster=LocalEntryPackets.Roster([view]);Check.Equal((byte)1,roster[23]);Check.Equal((byte)1,roster[24]);
        var bag=LocalEntryPackets.Roster([view with {PurchasedRename=false}]);Check.Equal((byte)1,bag[23]);Check.Equal((byte)0,bag[24]);
        Check.Equal((byte)0,bag[28]);Check.Equal((byte)0,bag[29]);
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Roster([view with {RenamePending=false}]));
        return Task.CompletedTask;
    }
    private static async Task<(QuestCinematicTests.Fixture,Catalog)> Create(string label)
    {
        var f=await QuestCinematicTests.Fixture.Create("rename-"+label);var c=new Catalog();
        await f.Save(f.Account.Selected! with {Level=30});
        f.Sql("UPDATE local_entry_accounts SET cera=30000 WHERE account='local'");
        f.Account=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        var items=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(c.Bag,2,DateTimeOffset.UtcNow));
        using(var writer=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,items,default))
        {writer.Commit();f.Account=writer.ProposedAccount;f.Assets=writer.ProposedAssets;}
        return(f,c);
    }
    private static ushort Slot(QuestCinematicTests.Fixture f)=>LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==2660698).Slot;
    private static long Now=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private static async Task Grant()
    {
        var(f,c)=await Create("grant");long now=Now;var buy=new LocalCashBuyCommand(44,100902);
        var plan=LocalCharacterRenameRules.Grant(f.Account,f.Assets,null,buy,c,now);
        Check.Equal(21200L,plan.Assets.Cera);Check.Equal(2682290u,plan.Character.Gameplay.CharacterRename!.PendingSource);
        Check.Equal(2u,LocalItemRules.All(plan.Assets).Single().Count);
        using(var rollback=await f.Store.PrepareCharacterRenameGrantAsync(f.Account,f.Assets,plan,default)){}
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
        foreach(var forged in new[]{plan with {Assets=plan.Assets with {Cera=30000}},plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}},
            plan with {Character=plan.Character with {Gameplay=plan.Character.Gameplay with {CharacterRename=plan.Character.Gameplay.CharacterRename! with {PendingSource=2660698}}}}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var writer=await f.Store.PrepareCharacterRenameGrantAsync(f.Account,f.Assets,forged,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var writer=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,plan.Character,plan.Assets,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var writer=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=plan.Character},false,default);});
        var source=LocalItemRules.All(f.Assets).Single();
        foreach(var attributes in new[]{source.Attributes with {Locked=true},source.Attributes with {ExpiresAt=now-1}})
        {
            var altered=source with {Attributes=attributes};
            var invalid=LocalItemRules.WithItems(f.Assets,[altered]);
            Check.Throws<InvalidDataException>(()=>LocalCharacterRenameRules.Grant(f.Account,invalid,source.Slot,null,c,now));
        }
        foreach(var bad in new[]{new LocalCashBuyCommand(44,[100902,100902]),new LocalCashBuyCommand(44,[100902,42]),
            buy with {Selections=[new(100902,0,255,0){CouponTemplate=99}]},buy with {Selections=[new(100902,1,255,0)]}})
            Check.Throws<InvalidDataException>(()=>LocalCharacterRenameRules.Grant(f.Account,f.Assets,null,bad,c,now));
        c.Purchase=c.Purchase! with {Cera=1};Check.Throws<InvalidDataException>(()=>LocalCharacterRenameRules.Grant(f.Account,f.Assets,null,buy,c,now));c.Purchase=new(100902,2682290,1,8800);
        f.Sql("CREATE TRIGGER reject_rename BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'rename rollback'); END");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var writer=await f.Store.PrepareCharacterRenameGrantAsync(f.Account,f.Assets,plan,default);writer.Commit();});}
        finally{f.Sql("DROP TRIGGER reject_rename");}
        Check.Equal(30000L,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Cera);
        var bag=LocalCharacterRenameRules.Grant(f.Account,f.Assets,Slot(f),null,c,now);
        Check.Equal(30000L,bag.Assets.Cera);Check.Equal(1u,LocalItemRules.All(bag.Assets).Single().Count);
        using(var writer=await f.Store.PrepareCharacterRenameGrantAsync(f.Account,f.Assets,bag,default))
        {writer.Commit();f.Account=writer.ProposedAccount;f.Assets=writer.ProposedAssets;}
        Check.Throws<InvalidDataException>(()=>LocalCharacterRenameRules.Grant(f.Account,f.Assets,Slot(f),null,c,now));
        await ToList(f);string oldName=f.Account.Characters[0].Name;
        using(var writer=await f.Store.PrepareCharacterRenameAsync(f.Account,new(49,0,oldName,"BagRenamed",1),now,default))
        {writer.Commit();f.Account=writer.Proposed;}
        Check.Equal(0L,LocalCharacterRenameRules.State(f.Account.Characters[0]).NextAllowedAt);
        Check.True(await f.Store.IsLocalNameAvailableAsync(f.Account,oldName,default));
    }
    private static async Task ToList(QuestCinematicTests.Fixture f)
    {using var writer=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default);writer.Commit();f.Account=writer.Proposed;}
    private static async Task Complete()
    {
        var(f,c)=await Create("complete");long now=Now;
        var plan=LocalCharacterRenameRules.Grant(f.Account,f.Assets,null,new(50,100902),c,now);
        using(var grant=await f.Store.PrepareCharacterRenameGrantAsync(f.Account,f.Assets,plan,default))
        {grant.Commit();f.Account=grant.ProposedAccount;f.Assets=grant.ProposedAssets;}
        await ToList(f);
        using(var create=await f.Store.PrepareCreateAsync(f.Account,"Taken",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default))
        {create.Commit();f.Account=create.Proposed;}
        var original=f.Account.Characters[0];var request=new LocalCharacterRenameCommand(60,0,original.Name,"Renamed",1);
        foreach(var invalid in new[]{request with {OldName="wrong"},request with {DisplayIndex=1},request with {NewName="TooLongName123"},request with {Reason=0}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var writer=await f.Store.PrepareCharacterRenameAsync(f.Account,invalid,now,default);});
        await Check.ThrowsAsync<LocalEntryNameTakenException>(async()=>{using var writer=await f.Store.PrepareCharacterRenameAsync(f.Account,request with {NewName="taken"},now,default);});
        Check.True(LocalCharacterRenameRules.State((await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Characters[0]).Pending);
        using(var rollback=await f.Store.PrepareCharacterRenameAsync(f.Account,request,now,default)){}
        Check.True(await f.Store.IsLocalNameAvailableAsync(f.Account,"Renamed",default));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=original,Phase=LocalEntryPhase.TownReady},false,default);});
        f.Sql("CREATE TRIGGER reject_new_name BEFORE UPDATE OF name ON local_entry_characters BEGIN SELECT RAISE(ABORT,'name rollback'); END");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var writer=await f.Store.PrepareCharacterRenameAsync(f.Account,request,now,default);writer.Commit();});}
        finally{f.Sql("DROP TRIGGER reject_new_name");}
        using(var writer=await f.Store.PrepareCharacterRenameAsync(f.Account,request,now,default)){writer.Commit();f.Account=writer.Proposed;}
        var renamed=f.Account.Characters[0];Check.Equal("Renamed",renamed.Name);Check.Equal(now+90L*86400,LocalCharacterRenameRules.State(renamed).NextAllowedAt);
        Check.True(!await f.Store.IsLocalNameAvailableAsync(f.Account,original.Name.ToUpperInvariant(),default));
        await Check.ThrowsAsync<LocalEntryNameTakenException>(async()=>{using var writer=await f.Store.PrepareCreateAsync(f.Account,original.Name,new LocalEntryTests.SyntheticTemplates().Get(0)!,uint.MaxValue,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var writer=await f.Store.PrepareCharacterRenameAsync(f.Account,request,now,default);});
        var old=f.Account;await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        Check.Equal("Renamed",f.Account.Characters[0].Name);Check.True(!LocalEntryModule.View(f.Account.Characters[0]).RenamePending);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>await f.Store.IsLocalNameAvailableAsync(old,"Fresh",default));
        Check.True(!await f.Store.IsLocalNameAvailableAsync(f.Account,original.Name,default));
        f.Sql("UPDATE local_name_reservations SET expires_at=1");Check.True(await f.Store.IsLocalNameAvailableAsync(f.Account,original.Name,default));
    }
    private static async Task Imported()
    {
        foreach(string name in new[]{"1_12312312","65535_ab"})Check.True(LocalCharacterRenameRules.HasImportPrefix(name));
        foreach(string name in new[]{"12312312","_ab","a1_b"})Check.True(!LocalCharacterRenameRules.HasImportPrefix(name));
        var(f,_)=await Create("imported");long now=Now;await ToList(f);
        string plain=f.Account.Characters[0].Name;
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var writer=await f.Store.PrepareCharacterRenameAsync(f.Account,new(70,0,plain,"Fresh",1),now,default);});
        f.Sql("UPDATE local_entry_characters SET name='1_12312312',name_key='1_12312312'");
        f.Account=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        // 旧存档带来的改名冷却不能挡住强制改名，也不能被它清掉。
        var held=f.Account.Characters[0];
        var cooling=f.Account with {Characters=[held with {Gameplay=held.Gameplay with {CharacterRename=new(0,0,now+1000,now-1000)}}]};
        Check.Equal(now+1000,LocalCharacterRenameRules.State(LocalCharacterRenameRules.Complete(cooling,new(71,0,"1_12312312","Fresh",1),now)).NextAllowedAt);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var writer=await f.Store.PrepareCharacterRenameAsync(f.Account,new(71,0,"wrong","Fresh",1),now,default);});
        using(var writer=await f.Store.PrepareCharacterRenameAsync(f.Account,new(71,0,"1_12312312","3212312",1),now,default))
        {writer.Commit();f.Account=writer.Proposed;}
        var renamed=f.Account.Characters[0];Check.Equal("3212312",renamed.Name);
        Check.True(!LocalCharacterRenameRules.State(renamed).Pending);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var writer=await f.Store.PrepareCharacterRenameAsync(f.Account,new(72,0,"3212312","Again",1),now,default);});
    }
    private static async Task Owner()
    {
        var(f,c)=await Create("owner");var context=f.Context();context=context with {Snapshot=context.Snapshot with
            {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town))}};
        var owner=new LocalCharacterRenameExecutor(f.Store,f.Store,f.Store,c,new FoundationExecutor(),new Towns());
        var command=new LocalCashBuyCommand(123,100902);var effect=await owner.ExecuteAsync(command,context,default);
        using(var prepared=effect.Prepared!)
        {
            Check.True(prepared is not null);Check.True(prepared!.Commit() is null);
            var result=(LocalCommerceOutcome)prepared.Success.Outcome!;Check.Equal(LocalCommerceStatus.CashBought,result.Result);
            f.Account=result.Account;f.Assets=result.Assets!;
            foreach(var state in result.StateChanges)context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(state.GetType(),state)}};
            var repeat=await owner.ExecuteAsync(command,context,default);Check.True(repeat.Prepared is null);Check.Equal(LocalCommerceStatus.CashBought,((LocalCommerceOutcome)repeat.Outcome!).Result);
            Check.Equal(21200L,((LocalCommerceOutcome)repeat.Outcome!).Assets!.Cera);
            var other=await owner.ExecuteAsync(command with {Seq=124},context,default);Check.True(other.Prepared is null);Check.Equal(LocalCommerceStatus.Rejected,((LocalCommerceOutcome)other.Outcome!).Result);
            var activate=await owner.ExecuteAsync(new LocalCharacterRenameActivateCommand(125,Slot(f)),context,default);
            Check.Equal(LocalCharacterRenameStatus.Rejected,((LocalCharacterRenameOutcome)activate.Outcome!).Result);
        }
        await ToList(f);await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        var view=LocalEntryModule.View(f.Account.Characters[0]);Check.True(view.RenamePending&&view.PurchasedRename);
        Check.Equal(21200L,f.Account.Cera);
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"RenameBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,new LocalChannelState(LocalChannelKind.Town)];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>command is ObserveFrameCommand {Name:"RenameBoot"}
        ?ValueTask.FromResult(new CommandEffect("RenameBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);}
    private static async Task Handler(bool native)
    {
        bool previous=NativeGameCodec.Enabled;
        try{NativeGameCodec.Enabled=native;await RunHandler(native);}
        finally{NativeGameCodec.Enabled=previous;}
    }
    private static async Task RunHandler(bool native)
    {
        var(f,c)=await Create(native?"native":"handler");var towns=new Towns();
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalCharacterRenameExecutor(f.Store,f.Store,f.Store,c,
            new LocalAdventureExecutor(f.Store,null,new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates())),towns)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("RenameBoot"));
        bool fail=false;var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{if(fail)throw new IOException("send failed");frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        using var entry=new LocalEntryModule(f.Store,[],()=>0);
        var routes=LocalCharacterRenameModule.Routes(entry.Routes()).Where(x=>x.Key.Transport==TransportKind.Game).ToDictionary(x=>x.Key.Opcode,x=>x.Value);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,501,40,new PacketWriter(2).U16(Slot(f)).Bytes()),TransportKind.Game,PacketDirection.ClientToServer);
        await routes[501].HandleAsync(packet with {Sequence=39,Body=[0,0]},context,default);
        Check.Bytes([0,19,0],frames.Single().Body);
        Check.Equal(LocalEntryPhase.TownReady,owner.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
        frames.Clear();fail=true;
        await Check.ThrowsAsync<IOException>(async()=>await routes[501].HandleAsync(packet,context,default));
        Check.Equal(1u,LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single().Count);
        fail=false;await routes[501].HandleAsync(packet,context,default);
        Check.Equal((ushort)501,frames[0].Opcode);Check.Bytes([1],frames[0].Body);
        Check.Equal((ushort)7,frames[1].Opcode);Check.Equal(packet.Sequence,frames[1].Sequence);
        Check.Bytes(native?Convert.FromHexString("01000000000000000000000000000000"):[1],frames[1].Body);
        var returned=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.Equal(LocalEntryPhase.CharacterList,returned.Phase);Check.True(returned.Selected is null);
        Check.Equal(1u,LocalItemRules.All(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Single().Count);
        if(native)
        {
            Check.Equal(2,frames.Count);
            await routes[8].HandleAsync(packet with {Opcode=8,Sequence=41,Body=[255,255,2]},context,default);
        }
        string oldName=returned.Characters[0].Name;
        var roster=frames.Single(x=>x.Class==0&&x.Opcode==2).Body;
        int flags=21+Encoding.ASCII.GetByteCount(oldName);
        Check.Equal((byte)1,roster[flags]);Check.Equal((byte)0,roster[flags+1]);
        var bytes=Encoding.ASCII.GetBytes(oldName);var body=new PacketWriter(40).U8(0).U32((uint)bytes.Length).Raw(bytes).U32(6).Raw(Encoding.ASCII.GetBytes("Native")).U8(1).Bytes();
        packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,135,42,body),TransportKind.Game,PacketDirection.ClientToServer);
        fail=true;await Check.ThrowsAsync<IOException>(async()=>await routes[135].HandleAsync(packet,context,default));
        Check.Equal("Native",owner.Snapshot.Get<LocalAccountSnapshot>()!.Characters[0].Name);
        fail=false;await routes[135].HandleAsync(packet,context,default);Check.Bytes([1],frames.Last().Body);Check.Equal((ushort)135,frames.Last().Opcode);
        var saved=await f.Store.ReadLocalEntryAsync(owner.Id,owner.Snapshot.Get<LocalAccountSnapshot>()!.Epoch,default);
        Check.Equal("Native",saved.Characters[0].Name);Check.True(!LocalCharacterRenameRules.State(saved.Characters[0]).Pending);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalPvfCharacterRenameCatalog(provider);bool strict=ResourcePins.Strict;
        try
        {
            ResourcePins.Strict=!string.Equals(config.Settings["Resources:StrictContentPins"],"false",StringComparison.OrdinalIgnoreCase);
            catalog.Prepare();
        }
        finally{ResourcePins.Strict=strict;}
        Check.Equal(1,catalog.Templates.Count());Check.Equal(2660698u,catalog.Templates.Single().TemplateId);
        Check.Equal(8800u,catalog.Purchase!.Cera);Check.Equal((byte)30,catalog.Source(2682290)!.Template.MinimumLevel);
        Check.True(catalog.Source(25) is null);Check.True(catalog.Source(745) is null);return Task.CompletedTask;
    }
}
