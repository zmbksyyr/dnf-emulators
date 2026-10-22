using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static class LocalQualityBoxTests
{
    private static readonly string Hash=new('A',64);
    private sealed class Catalog:ILocalQualityBoxCatalog
    {
        public LocalItemTemplate Equipment=new(1001,LocalItemKind.Equipment,9,64,14,1,100,1,ushort.MaxValue,Hash){WornSlotIsNative=true};
        public LocalItemTemplate Material=new(15,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash);
        public LocalItemTemplate? Source(uint id)=>id==Material.TemplateId?Material:null;
        public LocalItemTemplate? Target(uint id)=>id==Equipment.TemplateId?Equipment:null;
        public LocalQualityBoxTargetFacts Facts=new(Hash,2,0,0);
        public LocalQualityBoxTargetFacts? TargetFacts(uint id)=>id==Equipment.TemplateId?Facts:null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Quality81 original ten-byte request and nine-byte ACK",Wire);
        yield return("Quality81 exact seed mutation guards title durability and forged proof",Rules);
        yield return("Quality81 source debit and seed same SQL rollback replay and cold reconnect",Storage);
        yield return("Quality81 owner handler committed failure replay ACK then target snapshot",Handler);
        yield return("Quality81 master rarity and production qualifiers exact preserved options rollback cold restore",SpecialFamily);
        yield return("Quality81 gold special equipment target scope expiry last-source rollback and persistence",GoldFamily);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 nine quality sources full resource and target qualifiers",Actual);}
    private static Task Wire()
    {
        var request=LocalQualityBoxPackets.Read(Convert.FromHexString("23000165CD1D45000000"));
        Check.Equal((ushort)35,request.TargetSlot);Check.Equal(500000001u,request.TargetTemplate);Check.Equal((ushort)69,request.SourceSlot);Check.Equal((ushort)0,request.Mode);
        Check.Bytes(Convert.FromHexString("014500020000000200"),LocalQualityBoxPackets.Accepted(69,2));
        Check.Bytes(Convert.FromHexString("000100"),LocalQualityBoxPackets.Rejected());
        foreach(int length in new[]{0,8,9,11})Check.Throws<ProtocolException>(()=>LocalQualityBoxPackets.Read(new byte[length]));
        return Task.CompletedTask;
    }
    private static LocalItemAsset Target(LocalAssetsSnapshot a)=>LocalItemRules.All(a).Single(x=>x.Template.TemplateId==1001);
    private static LocalItemAsset Source(LocalAssetsSnapshot a)=>LocalItemRules.All(a).Single(x=>LocalQualityBoxCatalog.SourceIds.Contains(x.Template.TemplateId));
    private static LocalQualityBoxCommand Request(LocalAssetsSnapshot a)=>new(81,Target(a).Slot,1001,Source(a).Slot,0);
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create(uint material=15)
    {
        var f=await QuestCinematicTests.Fixture.Create("quality-box");var c=new Catalog();c.Material=c.Material with {TemplateId=material};
        if(material==490000155){c.Material=c.Material with {StackLimit=1,PvfGiftItem=true,RelativeLifetimeSeconds=7*86400};c.Equipment=c.Equipment with {WornSlot=22};}
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(c.Equipment,1,DateTimeOffset.UtcNow,8123),LocalGiftBoxRules.Grant(c.Material,material==490000155?1u:3u,DateTimeOffset.UtcNow));
        using(var writer=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {writer.Commit();f.Account=writer.ProposedAccount;f.Assets=writer.ProposedAssets;}
        return(f,c);
    }
    private static async Task Rules()
    {
        var(f,c)=await Create();var before=f.Assets;var target=Target(before);var request=Request(before);long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var plan=LocalQualityBoxRules.Plan(f.Account,before,request,c,now,98765);LocalQualityBoxRules.ValidatePlan(f.Account,before,plan);
        Check.Equal(98765u,Target(plan.Assets).Attributes.QualitySeed);Check.Equal(target.InstanceId,Target(plan.Assets).InstanceId);Check.Equal(2u,Source(plan.Assets).Count);
        Check.Equal(98765u,BinaryPrimitives.ReadUInt32LittleEndian(Target(plan.Assets).Raw119.AsSpan(6,4)));
        Check.Bytes(target.Raw119.Where((_,i)=>i<6||i>9).ToArray(),Target(plan.Assets).Raw119.Where((_,i)=>i<6||i>9).ToArray());
        foreach(var bad in new[]{request with {Mode=1},request with {TargetTemplate=1002},request with {TargetSlot=request.SourceSlot}})
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,bad,c,now,10));
        foreach(uint invalid in new[]{0u,999999998u,uint.MaxValue})Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,request,c,now,invalid));
        foreach(var forged in new[]{plan with {Assets=before},plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}},plan with {Target=Guid.NewGuid()}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var writer=await f.Store.PrepareQualityBoxAsync(f.Account,before,forged,default);});
        foreach(var attr in new[]{target.Attributes with {Locked=true},target.Attributes with {ExpiresAt=now+100},target.Attributes with {Durability=99},
            target.Attributes with {MagicSeal=new(new(1,20,30),null,null,0,1,new string('B',64))}})
        {
            var changed=target with {Attributes=attr};var a=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==target.InstanceId?changed:x));
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,a,request,c,now,10));
        }
        var optionState=new LocalMagicSealState(new(15,20,30),new(16,40,50),null,42,1,Hash);
        var optionTarget=target with {Attributes=target.Attributes with {MagicSeal=optionState}};
        var optionAssets=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==target.InstanceId?optionTarget:x));
        var qualityPlan=LocalQualityBoxRules.Plan(f.Account,optionAssets,request,c,now,10);
        LocalQualityBoxRules.ValidatePlan(f.Account,optionAssets,qualityPlan);
        Check.Equal(optionState,Target(qualityPlan.Assets).Attributes.MagicSeal!);Check.Equal(10u,Target(qualityPlan.Assets).Attributes.QualitySeed);
        // Native title13 bypasses the full-durability check, without weakening ordinary equipment.
        c.Equipment=c.Equipment with {WornSlot=13};var title=target with {Template=c.Equipment,Attributes=target.Attributes with {Durability=99}};
        var traw=title.Raw119.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(traw.AsSpan(11),99);title=title with {Raw119=traw.ToImmutableArray()};
        var titleAssets=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==target.InstanceId?title:x));
        Check.Equal(10u,Target(LocalQualityBoxRules.Plan(f.Account,titleAssets,request,c,now,10).Assets).Attributes.QualitySeed);
    }
    private static async Task Storage()
    {
        var(f,c)=await Create(897);var before=f.Assets;var request=Request(before);var plan=LocalQualityBoxRules.Plan(f.Account,before,request,c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),1);
        using(var unused=await f.Store.PrepareQualityBoxAsync(f.Account,before,plan,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        f.Sql("CREATE TRIGGER reject_quality BEFORE UPDATE ON local_item_assets BEGIN SELECT RAISE(ABORT,'quality rollback'); END");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var w=await f.Store.PrepareQualityBoxAsync(f.Account,before,plan,default);w.Commit();});}
        finally{f.Sql("DROP TRIGGER reject_quality");}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.Store.PrepareQualityBoxAsync(f.Account,before,plan with {Assets=plan.Assets with {Gold=9999999}},default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.Store.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default);});
        var executor=new LocalQualityBoxExecutor(f.Store,c,new FoundationExecutor(),draw:_=>1);var effect=await executor.ExecuteAsync(request,f.Context(),default);
        using(var prepared=effect.Prepared!)
        {
            Check.True(prepared.Commit() is null);var success=(LocalQualityBoxOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalQualityBoxStatus.Used,success.Result);f.Account=success.Account;f.Assets=success.Assets!;
            var context=f.Context();context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalQualityBoxReplay),success.Replay!)}};
            var replay=await executor.ExecuteAsync(request,context,default);Check.Equal(LocalQualityBoxStatus.Replay,((LocalQualityBoxOutcome)replay.Outcome!).Result);Check.True(replay.Prepared is null);
        }
        Check.Equal(2u,Source(f.Assets).Count);var committed=Target(f.Assets);var old=f.Account;await f.Reconnect(Guid.NewGuid());
        Check.True(LocalItemRules.Same(committed,Target(f.Assets)));Check.Equal(2u,Source(f.Assets).Count);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var w=await f.Store.PrepareQualityBoxAsync(old,before,plan,default);});
    }
    private static async Task SpecialFamily()
    {
        foreach(uint id in new uint[]{10150860,10150861,10150862,10150863,10150903,10302434})
        {
            var(f,c)=await Create(id);long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();var before=f.Assets;var request=Request(before);
            byte rarity=LocalQualityBoxRules.RequiredRarity(id)!.Value;
            c.Facts=new(Hash,rarity,id==10302434?(byte)2:(byte)0,id==10302434?(byte)2:(byte)0);
            var plan=LocalQualityBoxRules.Plan(f.Account,before,request,c,now,12345);
            uint expected=id==10302434?12345u:999999998u;
            Check.Equal(expected,Target(plan.Assets).Attributes.QualitySeed);Check.Equal(2u,Source(plan.Assets).Count);
            Check.Bytes(Target(before).Raw119.Where((_,i)=>i<6||i>9).ToArray(),Target(plan.Assets).Raw119.Where((_,i)=>i<6||i>9).ToArray());
            var validFacts=c.Facts;
            foreach(var bad in new[]{validFacts with {Rarity=8},validFacts with {ResourceHash=new string('B',64)}})
            {c.Facts=bad;Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,request,c,now,12345));}
            if(id==10302434)
                foreach(var bad in new[]{validFacts with {CustomAbilityCount=0},validFacts with {CustomAbilityType=1},validFacts with {CustomAbilityType=3}})
                {c.Facts=bad;Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,request,c,now,12345));}
            c.Facts=validFacts;
            var original=Target(before);var equipment=c.Equipment;c.Equipment=equipment with {WornSlot=13};
            var titleAssets=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==original.InstanceId?x with {Template=c.Equipment}:x));
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,titleAssets,request,c,now,12345));c.Equipment=equipment;
            var seal=new LocalMagicSealState(new(15,20,30),new(16,40,50),null,42,1,Hash);
            var sealAssets=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==original.InstanceId?x with {Attributes=x.Attributes with {MagicSeal=seal}}:x));
            Check.Equal(seal,Target(LocalQualityBoxRules.Plan(f.Account,sealAssets,request,c,now,12345).Assets).Attributes.MagicSeal!);
            // Exercise both result policies through the real transactional writer and reload.
            if(id is not (10150860 or 10302434))continue;
            f.Sql("CREATE TRIGGER reject_quality_special BEFORE UPDATE ON local_item_assets BEGIN SELECT RAISE(ABORT,'special quality rollback'); END");
            try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var w=await f.Store.PrepareQualityBoxAsync(f.Account,before,plan,default);w.Commit();});}
            finally{f.Sql("DROP TRIGGER reject_quality_special");}
            Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
            var forged=plan with {Assets=LocalItemRules.WithItems(plan.Assets,LocalItemRules.All(plan.Assets).Select(x=>x.InstanceId==original.InstanceId?original:x))};
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.Store.PrepareQualityBoxAsync(f.Account,before,forged,default);});
            using(var w=await f.Store.PrepareQualityBoxAsync(f.Account,before,plan,default)){w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
            await f.Reconnect(Guid.NewGuid());Check.Equal(expected,Target(f.Assets).Attributes.QualitySeed);Check.Equal(2u,Source(f.Assets).Count);
        }
    }
    private static async Task GoldFamily()
    {
        var(f,c)=await Create(490000155);var before=f.Assets;var request=Request(before);long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var source=Source(before);Check.Equal(1u,source.Count);Check.True(source.Attributes.ExpiresAt>now);
        var plan=LocalQualityBoxRules.Plan(f.Account,before,request,c,now,12345);
        Check.Equal(999999998u,Target(plan.Assets).Attributes.QualitySeed);Check.Equal(0u,plan.Result.Remaining);
        Check.True(!LocalItemRules.All(plan.Assets).Any(x=>x.InstanceId==source.InstanceId));
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,request,c,source.Attributes.ExpiresAt!.Value,12345));
        c.Facts=c.Facts with {Rarity=7};Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,request,c,now,12345));c.Facts=c.Facts with {Rarity=2};
        var original=Target(before);var equipment=c.Equipment;
        foreach(ushort slot in new ushort[]{14,13,25,23})
        {
            c.Equipment=equipment with {WornSlot=slot};
            var changed=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==original.InstanceId?x with {Template=c.Equipment}:x));
            if(slot==23)Check.Equal(999999998u,Target(LocalQualityBoxRules.Plan(f.Account,changed,request,c,now,12345).Assets).Attributes.QualitySeed);
            else Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,changed,request,c,now,12345));
        }
        c.Equipment=equipment;
        f.Sql("CREATE TRIGGER reject_quality_gold BEFORE UPDATE ON local_item_assets BEGIN SELECT RAISE(ABORT,'gold quality rollback'); END");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var w=await f.Store.PrepareQualityBoxAsync(f.Account,before,plan,default);w.Commit();});}
        finally{f.Sql("DROP TRIGGER reject_quality_gold");}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        var executor=new LocalQualityBoxExecutor(f.Store,c,new FoundationExecutor(),clock:()=>now,draw:_=>1);
        var effect=await executor.ExecuteAsync(request,f.Context(),default);
        using(var prepared=effect.Prepared!)
        {
            Check.True(prepared.Commit() is null);var success=(LocalQualityBoxOutcome)prepared.Success.Outcome!;f.Account=success.Account;f.Assets=success.Assets!;
            var context=f.Context();context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalQualityBoxReplay),success.Replay!)}};
            var replay=await executor.ExecuteAsync(request,context,default);Check.Equal(LocalQualityBoxStatus.Replay,((LocalQualityBoxOutcome)replay.Outcome!).Result);
        }
        await f.Reconnect(Guid.NewGuid());Check.Equal(999999998u,Target(f.Assets).Attributes.QualitySeed);Check.True(!LocalItemRules.All(f.Assets).Any(x=>x.InstanceId==source.InstanceId));
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"QualityBoxBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext context,CancellationToken token)=>c is ObserveFrameCommand {Name:"QualityBoxBoot"}
        ?ValueTask.FromResult(new CommandEffect("QualityBoxBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(c,context,token);}
    private static async Task Handler()
    {
        var(f,c)=await Create();await using var owner=new GameSession(8,new Bootstrap(f,new LocalQualityBoxExecutor(f.Store,c,new FoundationExecutor(),draw:_=>9)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("QualityBoxBoot"));var request=Request(f.Assets);
        var handler=LocalQualityBoxModule.Routes([]).Single().Value;var frames=new List<WirePacket>();bool fail=true;
        var context=new RouteContext(owner,(raw,_)=>{if(fail)throw new IOException("send failed");frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        byte[] body=new PacketWriter(10).U16(request.TargetSlot).U32(request.TargetTemplate).U16(request.SourceSlot).U16(request.Mode).Bytes();
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,81,81,body),TransportKind.Game,PacketDirection.ClientToServer);
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,context,default));
        Check.Equal(2u,Source(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Count);fail=false;
        await handler.HandleAsync(packet,context,default);Check.Equal(2,frames.Count);Check.Equal((ushort)81,frames[0].Opcode);Check.Equal((ushort)14,frames[1].Opcode);
        Check.Bytes(LocalQualityBoxPackets.Accepted(request.SourceSlot,2),frames[0].Body);
        Check.Equal(2u,Source(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Count);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var items=new LocalPvfItemTemplates(pvf);items.Prepare([27601,101040585]);var catalog=new LocalQualityBoxCatalog(pvf);
        Check.Equal(2,catalog.Prepare([27601,101040585],items));Check.True(catalog.Source(15) is not null);Check.True(catalog.Source(897) is not null);Check.True(catalog.Source(14) is null);
        Check.Equal(LocalItemKind.Weapon,catalog.Target(27601)!.Kind);
        string path=pvf.ReadCommerceIndex("stackable").Entries[15];string text=pvf.ReadCommerceText(path),hash=pvf.Probe(path).Sha256;
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseSource(15,text+"\n[cool time]\n5000\n",hash));
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseSource(15,text,Hash));
        string liberatedPath=pvf.ReadCommerceIndex("stackable").Entries[897],liberated=pvf.ReadCommerceText(liberatedPath),liberatedHash=pvf.Probe(liberatedPath).Sha256;
        Check.True(LocalQualityBoxCatalog.ParseSource(897,liberated,liberatedHash) is not null);
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseSource(897,liberated+"\n[need material]\n10015553 4\n[/need material]\n",liberatedHash));
        foreach(uint supported in LocalQualityBoxCatalog.SourceIds)
        {
            Check.True(catalog.Source(supported) is not null);
            string p=pvf.ReadCommerceIndex("stackable").Entries[supported],t=pvf.ReadCommerceText(p),h=pvf.Probe(p).Sha256;
            Check.True(LocalQualityBoxCatalog.ParseSource(supported,t,h) is not null);
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseSource(supported,t+"\n[cool time]\n5000\n",h));
        }
        var gold=catalog.Source(490000155)!;Check.Equal(1u,gold.StackLimit);Check.Equal(604800u,gold.RelativeLifetimeSeconds);Check.True(gold.PvfGiftItem);
        string goldPath=pvf.ReadCommerceIndex("stackable").Entries[490000155],goldText=pvf.ReadCommerceText(goldPath),goldHash=pvf.Probe(goldPath).Sha256;
        foreach(string bad in new[]{goldText.Replace("`[support]` `[magic stone]`","`[earring]`",StringComparison.Ordinal),goldText.Replace("[usable period]\n7","[usable period]\n0",StringComparison.Ordinal),
            goldText+"\n[except item index]\n1001\n[/except item index]\n"})
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseSource(490000155,bad,goldHash));
        string productionPath=pvf.ReadCommerceIndex("equipment").Entries[106030623];
        var production=LocalQualityBoxCatalog.ParseTargetFacts(pvf.ReadCommerceText(productionPath),pvf.Probe(productionPath).Sha256);
        Check.Equal((byte)4,production.Rarity);Check.Equal((byte)2,production.CustomAbilityCount);Check.Equal((byte)2,production.CustomAbilityType);
        Check.Equal((byte)2,LocalQualityBoxCatalog.ParseTargetFacts("[rarity]\n4\n[custom ability count]\n2\n[custom ability type]\n`epic production`\n",Hash).CustomAbilityType);
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseTargetFacts("[rarity]\n4\n[custom ability count]\n256\n",Hash));
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseTargetFacts("[rarity]\n4\n[custom ability type]\n`epic production`\n[custom ability type]\n`warriors dungeon`\n",Hash));
        return Task.CompletedTask;
    }
}

