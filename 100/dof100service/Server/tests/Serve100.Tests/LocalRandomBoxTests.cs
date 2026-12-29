using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalRandomBoxTests
{
    private static LocalItemTemplate Template(uint id,ushort first=65,ushort last=120)=>new(id,LocalItemKind.Stackable,first,last,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new string('C',64))
        {PvfGiftItem=true,WeaponQualification=LocalWeaponQualification.None};
    private static readonly LocalRandomBoxDefinition Definition=new(Template(490708133),Template(490708134,121,176),Template(490708135),2554);
    private sealed class Catalog(bool broadcast=false):ILocalRandomBoxCatalog
    {
        public LocalRandomBoxDefinition? FindRandomBox(uint id)=>id!=Definition.Source.TemplateId?null:
            broadcast?Definition with {DefaultBroadcast=true,RewardBroadcast=true}:Definition;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Keyed random box inactive event exact instances complete quantity and capacity",Rules);
        yield return("Keyed random box atomic source key reward rollback and cold restore",Storage);
        yield return("Box event records only committed reward deltas and skips rejected or replayed openings",BoxEvent);
        yield return("Keyed random box1122 actual handler delta ACK before N13 replay and inactivity",Handler);
        yield return("Keyed random box1122 native ACK gain then sorted N14 clears key and publishes merged reward",NativeHandler);
        yield return("Keyed random box complete resource block rejects extra reward and missing key",Resources);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual100 ancient relic complete fixed reward and preserved activity2554",Actual);
        yield return("Gift notice PVF vending machine prize requires group and exact quantity",VendingNotices);
        yield return("N86 female gunner box uses the single PVF use flag and its own item",GunnerBoxNotice);
    }
    private static Task GunnerBoxNotice()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var gifts=new LocalPvfGiftBoxCatalog(provider);
        gifts.Prepare([2680707,2680708]);
        Check.True(gifts.Get(2680707) is {BroadcastOnUse:false});
        Check.True(gifts.Get(LocalEventNoticePackets.GunnerBox) is {BroadcastOnUse:true,RequestOpcode:160,RandomPools.Length:3});
        return Task.CompletedTask;
    }
    private static Task VendingNotices()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var list=new LocalPvfVendingNotices(provider);
        Check.True(list.Contains(1,1,2681080,1)&&list.Contains(1,1,7273,1));
        Check.True(list.Contains(6,1,10015529,1)&&list.Contains(6,1,7456,1));
        Check.True(!list.Contains(1,1,7273,2)&&!list.Contains(6,1,7273,1)&&!list.Contains(1,2,7273,1));
        Check.True(!list.Contains(1,1,7463,4));
        Check.Equal((2u,123u,3u),LocalPvfVendingNotices.Parse(
            "[item group]\n[group num]\n2\n[bonus output]\n123 55 3 1 321 45 1 0\n[/bonus output]\n[/item group]\n").Single());
        return Task.CompletedTask;
    }
    private static async Task<QuestCinematicTests.Fixture> Create(bool nativeLayout=false)
    {
        var f=await QuestCinematicTests.Fixture.Create("random-box");var now=DateTimeOffset.UtcNow;
        if(nativeLayout)
        {
            // The observed source and merged reward use slots beyond the default 32-cell tab.
            f.Sql("UPDATE local_entry_characters SET bag_expansion=24");
            f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        }
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(Definition.Source,5,now),
            LocalGiftBoxRules.Grant(Definition.Key,nativeLayout?4u:5u,now),LocalGiftBoxRules.Grant(Definition.Reward,7,now)],new());
        if(nativeLayout)
            seeded=seeded with {Items=seeded.Items.Select(row=>row with {Slot=row.Template.TemplateId switch
                {490708133=>107,490708134=>6,490708135=>116,_=>row.Slot}}).ToImmutableArray()};
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return f;
    }
    private static uint Count(LocalAssetsSnapshot assets,uint id)=>LocalItemRules.All(assets).Where(x=>x.Template.TemplateId==id).Aggregate(0u,(sum,x)=>sum+x.Count);
    private static LocalRandomBoxOpenCommand Request(LocalAssetsSnapshot assets,ushort count=2)=>new(10,
        LocalItemRules.All(assets).Single(x=>x.Template.TemplateId==490708133).Slot,490708133,
        LocalItemRules.All(assets).Single(x=>x.Template.TemplateId==490708134).Slot,490708134,count);
    private static async Task Rules()
    {
        var f=await Create();var request=Request(f.Assets);var now=DateTimeOffset.UtcNow;var catalog=new Catalog();string facts=f.Facts();
        Check.Equal(facts,f.Facts());
        var plan=LocalRandomBoxRules.Plan(f.Account,f.Assets,request,catalog,now);
        Check.Equal(3u,Count(plan.Assets,490708133));Check.Equal(3u,Count(plan.Assets,490708134));Check.Equal(9u,Count(plan.Assets,490708135));
        Check.Equal(f.Assets.Gold,plan.Assets.Gold);Check.Equal(f.Assets.Cera,plan.Assets.Cera);Check.Equal(2,plan.Debits.Length);
        foreach(var bad in new[]{request with {Count=0},request with {Count=101},request with {Count=6},request with {SourceTemplateId=490708134},
            request with {KeyTemplateId=490708135},request with {KeySlot=request.SourceSlot},request with {SourceSlot=120}})
            Check.Throws<InvalidDataException>(()=>LocalRandomBoxRules.Plan(f.Account,f.Assets,bad,catalog,now));
        foreach(uint id in new uint[]{490708133,490708134})
        {
            var locked=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(x=>x.Template.TemplateId==id?x with {Attributes=x.Attributes with {Locked=true}}:x));
            Check.Throws<InvalidDataException>(()=>LocalRandomBoxRules.Plan(f.Account,locked,request,catalog,now));
        }
        // Leave source present after one debit; no slot is freed for a new reward.
        var withoutReward=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Where(x=>x.Template.TemplateId!=490708135));
        ushort last=LocalItemRules.BagLastSlot(Definition.Source,withoutReward);
        var grants=Enumerable.Range(0,last-65).Select(i=>LocalGiftBoxRules.Grant(Template((uint)(100000+i)),1,now)).ToImmutableArray();
        var filled=LocalAssetMutations.PlanChange(f.Account,withoutReward,[],grants,new());
        ushort bagSlot=65;
        filled=LocalItemRules.WithItems(filled,LocalItemRules.All(filled).Select(row=>row.Template.FirstBagSlot==65
            ?row with {Slot=bagSlot++}:row));
        request=Request(filled);
        // Ordinary bag full is not full inventory: complete ordinary gifts can
        // still occupy the native shared quick slots 3..8.
        using(var prepared=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,filled,default))
        {
            var quick=LocalRandomBoxRules.Plan(prepared.ProposedAccount,prepared.ProposedAssets,request with {Count=1},catalog,now);
            Check.True(LocalItemRules.All(quick.Assets).Single(x=>x.Template.TemplateId==Definition.Reward.TemplateId).Slot is >=3 and <=8);
        }
        filled=LocalAssetMutations.PlanChange(f.Account,filled,[],Enumerable.Range(0,6)
            .Select(i=>LocalGiftBoxRules.Grant(Template((uint)(200000+i)),1,now)).ToImmutableArray(),new());
        using(var prepared=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,filled,default))
            Check.Throws<InvalidDataException>(()=>LocalRandomBoxRules.Plan(prepared.ProposedAccount,prepared.ProposedAssets,request with {Count=1},catalog,now));
    }
    private static async Task Storage()
    {
        var f=await Create();var before=f.Assets;var plan=LocalRandomBoxRules.Plan(f.Account,before,Request(before),new Catalog(),DateTimeOffset.UtcNow);
        using(var aborted=await f.Store.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        f.Sql("CREATE TRIGGER reject_random_box BEFORE UPDATE ON local_item_assets WHEN NEW.count>OLD.count BEGIN SELECT RAISE(ABORT,'random box merged reward rollback'); END");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default);write.Commit();});
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));f.Sql("DROP TRIGGER reject_random_box");
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var reward=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==490708135);var stale=f.Account;
        await f.Reconnect(Guid.NewGuid());Check.Equal(3u,Count(f.Assets,490708133));Check.Equal(3u,Count(f.Assets,490708134));Check.Equal(9u,Count(f.Assets,490708135));
        var restored=LocalItemRules.All(f.Assets).Single(x=>x.InstanceId==reward.InstanceId);Check.True(LocalItemRules.Same(reward,restored));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{await f.Store.ReadAssetsAsync(stale,default);});
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"Boot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        =>command is ObserveFrameCommand {Name:"RandomBoxBoot"}?ValueTask.FromResult(new CommandEffect("RandomBoxBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);}
    private static async Task BoxEvent()
    {
        var f=await Create();
        string path=Path.Combine(Program.Work,"box-"+Guid.NewGuid().ToString("N"));
        await using var logs=new Serve100.Infrastructure.Storage.GameplayEventLogs(path,(_,error)=>throw error);
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalRandomBoxExecutor(f.Store,new Catalog(),new FoundationExecutor())))
            {RecordEvent=logs.Record};
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("RandomBoxBoot"));
        var request=Request(f.Assets);
        var invalid=request with {Count=6};
        Check.True(LocalBoxEvent.From(invalid,(await owner.SubmitAsync(invalid)).Outcome) is null);
        var result=(await owner.SubmitAsync(request)).Outcome;
        var entry=LocalBoxEvent.From(request,result);
        Check.True(entry is {Kind:"RandomBox",Template:490708133,Count:2});
        using var json=System.Text.Json.JsonDocument.Parse(entry!.RewardsJson);
        Check.Equal(1,json.RootElement.GetArrayLength());
        Check.Equal(490708135u,json.RootElement[0].GetProperty("TemplateId").GetUInt32());
        Check.Equal(2u,json.RootElement[0].GetProperty("Count").GetUInt32());
        Check.Equal(9u,Count(owner.Snapshot.Get<LocalAssetsSnapshot>()!,490708135));
        Check.True(LocalBoxEvent.From(request,(await owner.SubmitAsync(request)).Outcome) is null);
        Check.True(LocalBoxEvent.From(new ObserveFrameCommand("Other"),result) is null);
        await logs.DisposeAsync();
        using var db=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}.boxes.db;Pooling=false;Mode=ReadOnly");
        db.Open();using var rows=db.CreateCommand();
        rows.CommandText="SELECT count(*) FROM events WHERE kind='RandomBox' AND template=490708133 AND count=2";
        Check.Equal(1L,(long)rows.ExecuteScalar()!);
    }
    private static async Task Handler()
    {
        var f=await Create();
        await using(var owner=new GameSession(8,new Bootstrap(f,new LocalRandomBoxExecutor(f.Store,new Catalog(true),new FoundationExecutor()))))
        {
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("RandomBoxBoot"));
            var frames=new List<WirePacket>();var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            using var notices=new LocalGmOperatorService(Program.Work,new LocalGmPolicy([]),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<LocalGmOperatorService>.Instance,route:_=>context);
            notices.Register(owner);
            var request=Request(f.Assets);var handler=LocalRandomBoxModule.Routes(notices).Single().Value;
            byte[] body=new PacketWriter().U8(0).U16(request.SourceSlot).U32(request.SourceTemplateId).U16(request.KeySlot).U32(request.KeyTemplateId).U16(request.Count).Bytes();
            WirePacket Packet()=>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1122,10,body),TransportKind.Game,PacketDirection.ClientToServer);
            await handler.HandleAsync(Packet(),context,default);
            Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,1122),(0,13),(0,86)}));
            Check.Bytes(new PacketWriter().U8(4).U8(1).U16(f.Account.Selected!.Id).U32(490708135).U32(490708133).U8(0).Bytes(),frames[2].Body);
            Check.Equal((byte)1,frames[0].Body[0]);Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(frames[0].Body.AsSpan(17)));
            var saved=owner.Snapshot.Get<LocalAssetsSnapshot>()!;Check.Equal(9u,Count(saved,490708135));Check.Equal(3u,Count(saved,490708133));
            frames.Clear();await handler.HandleAsync(Packet(),context,default);Check.Equal((byte)0,frames[0].Body[0]);Check.True(LocalItemRules.SameAssets(saved,await f.Store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
            Check.Equal(2,frames.Count);
        }
    }
    private static async Task NativeHandler()
    {
        var f=await Create(nativeLayout:true);
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalRandomBoxExecutor(f.Store,new Catalog(),new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("RandomBoxBoot"));
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var handler=LocalRandomBoxModule.Routes().Single().Value;
        bool previous=Serve100.Protocol.Native.NativeGameCodec.Enabled;
        try
        {
            Serve100.Protocol.Native.NativeGameCodec.Enabled=true;
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1122,10,Convert.FromHexString("006B00A59C3F1D0600A69C3F1D040000"));
            var packet=Serve100.Protocol.Native.NativeGameCodec.LengthCandidates(raw)
                .Select(bytes=>PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ClientToServer)).Single(BodyProbes.For(1122)!.Accepts);
            Check.Equal(15,packet.Body.Length);
            await handler.HandleAsync(packet,context,default);
            Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,1122),(0,14)}));
            Check.Equal(168,frames[0].Body.Length);
            Check.Bytes(Convert.FromHexString("01000004006B00060001007400A79C3F1D04000000"),frames[0].Body[..21]);
            var delta=frames[1].Body;
            Check.Equal(3+3*153,delta.Length);
            Check.Bytes(Convert.FromHexString("0003000600FFFFFFFF00000000"),delta[..13]);
            Check.Bytes(Convert.FromHexString("6B00A59C3F1D01000000"),delta[(3+153)..(13+153)]);
            Check.Bytes(Convert.FromHexString("7400A79C3F1D0B000000"),delta[(3+2*153)..(13+2*153)]);
            var saved=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(1u,Count(saved,490708133));Check.Equal(0u,Count(saved,490708134));Check.Equal(11u,Count(saved,490708135));
            frames.Clear();await handler.HandleAsync(packet,context,default);
            Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(new (byte,ushort)[]{(1,1122),(0,13)}));
            Check.Equal((byte)0,frames[0].Body[0]);
            Check.True(LocalItemRules.SameAssets(saved,await f.Store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default)));
        }
        finally{Serve100.Protocol.Native.NativeGameCodec.Enabled=previous;}
    }
    private const string SourceText="""
        [name]
        `Relic`
        [minimum level]
        1
        [usable job]
        `[all]`
        [/usable job]
        [attach type]
        `[account]`
        [stackable type]
        `[random upgradable legacy]` 1
        [action type]
        `[randombox]` 1
        [/action type]
        [RANDOMBOX]
        [int data]
        490708135 1 0 490708135 50000 1 0
        [/int data]
        [sealing removal item]
        2 490708134 1 490708133 1
        [/sealing removal item]
        [/RANDOMBOX]
        [action usable place]
        `[village]` `[seria room]`
        [/action usable place]
        [usable event]
        2554
        """;
    private static LocalPvfRandomBoxCatalog Synthetic(string source=SourceText,string? key=null,bool commerceRoots=false)
    {
        var texts=new Dictionary<string,string>{{"source",source},{"key",key??"[stackable type]\n`[material]` 1\n[minimum level]\n1\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[/usable job]\n"},
            {"reward","[stackable type]\n`[lucky box]` 1\n[minimum level]\n1\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[/usable job]\n[action type]\n`[ancient hero lucky box]`\n[/action type]\n"}};
        var index=new Dictionary<long,string>{{490708133,"source"},{490708134,"key"},{490708135,"reward"}};
        if(commerceRoots)
        {
            texts["ordinary"]="[stackable type]\n`[material]` 0\n[stackable type]\n`[quest]` 0\n";
            foreach(int id in Enumerable.Range(1000,5000))index[id]="ordinary";
        }
        return new(new CommerceResourceTexts(texts,new Dictionary<string,IReadOnlyDictionary<long,string>>{{"stackable",index}}));
    }
    private static Task Resources()
    {
        var catalog=Synthetic();Check.True(catalog.Prepare([490708133])==1,catalog.Unavailable.GetValueOrDefault(490708133u,"Complete synthetic source not admitted"));Check.Equal(3,catalog.Templates.Count());
        Check.Equal((ushort)2554,catalog.FindRandomBox(490708133)!.UsableEvent);
        Check.True(!catalog.FindRandomBox(490708133)!.Announce(10,_=>throw new Exception("Unmarked fixed result must not roll")));
        var marked=Synthetic(SourceText.Replace("50000 1 0","50000 1 1"));
        Check.Equal(1,marked.Prepare([490708133]));
        var item=marked.FindRandomBox(490708133)!;
        Check.True(item.Announce(1,n=>{Check.Equal(1_000_000,n);return 49_999;}));
        Check.True(!item.Announce(1,_=>50_000));
        Check.True((item with {RewardBroadcast=false,DefaultBroadcast=true}).Announce(1,_=>50_000));
        foreach(var text in new[]{SourceText.Replace("50000 1 0","50000 1 0 490708136 1 1 0"),
            SourceText.Replace("2 490708134 1","2 490708134 2")})
        {var bad=Synthetic(text);Check.Equal(0,bad.Prepare([490708133]));Check.True(bad.Unavailable.ContainsKey(490708133));}
        Check.Equal(1,Synthetic(SourceText+"\n[unknown future effect]\n1\n").Prepare([490708133]));
        var mixed=Synthetic(commerceRoots:true);
        Check.Equal(1,mixed.Prepare(Enumerable.Range(1000,5000).Select(id=>(uint)id).Append(490708133u)));
        Check.Equal(3,mixed.Templates.Count());Check.Equal(0,mixed.Unavailable.Count);
        var duplicate=Synthetic(SourceText+"\n[stackable type]\n`[material]` 0\n");
        Check.Equal(0,duplicate.Prepare([490708133]));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalPvfRandomBoxCatalog(provider);Check.Equal(1,catalog.Prepare([490708133]));
        var row=catalog.FindRandomBox(490708133)!;Check.Equal(490708134u,row.Key.TemplateId);Check.Equal(490708135u,row.Reward.TemplateId);
        Check.Equal((ushort)2554,row.UsableEvent);Check.True(LocalServerActivities.Current.Contains(row.UsableEvent));Check.Equal((ushort)121,row.Key.FirstBagSlot);
        // The PVF listed in resource-manifest.json (4CA336BC...) has a distinct complete set of source hashes.
        if(row.Source.ResourceHash=="FB3F773C458C82501479AA0571083C793D48506A9558D21A54AC2BBC23563E9F")
        {
            Check.Equal("F7A29FAC66E1B0C2071CA604D7C5212A5A497A80B7A11DDCA34A57A4DE091F15",row.Key.ResourceHash);
            Check.Equal("05DC72835975AB16D85A905BA18A51509B9A81702EEB49DCCA9E0CDBD0B8267B",row.Reward.ResourceHash);
        }
        else Check.Equal("1E8E3D90F677129B50F898EDB32B5724CC1A5A950C46734876C7939B9CCDFFE5",row.Source.ResourceHash);
        return Task.CompletedTask;
    }
}
