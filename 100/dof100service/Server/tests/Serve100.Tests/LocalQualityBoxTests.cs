using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static class LocalQualityBoxTests
{
    private static readonly string Hash=new('A',64);
    // 2683895 declares `[usable equip type] [weapon]`; the two `[fixed probability kaleido]`
    // event boxes list every worn ordinary type but omit the title.
    private sealed class EventCatalog:ILocalQualityBoxCatalog
    {
        public LocalItemTemplate Weapon=new(1001,LocalItemKind.Weapon,9,64,12,1,100,1,1,Hash){WeaponQualification=LocalWeaponQualification.None};
        public LocalItemTemplate Armor=new(1002,LocalItemKind.Equipment,9,64,15,1,100,1,ushort.MaxValue,Hash){WornSlotIsNative=true};
        public LocalItemTemplate Title=new(1003,LocalItemKind.Equipment,9,64,13,1,100,1,ushort.MaxValue,Hash){WornSlotIsNative=true};
        public LocalItemTemplate WeaponBox=new(2683895,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        public LocalItemTemplate Silver=new(490013009,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        // 按 PVF 字段识别的防具箱：只收上衣/头肩，90 级以下，史诗(4)除外。
        public LocalItemTemplate ArmorBox=new(2683896,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        public byte Rarity=3;
        public LocalQualityBoxTargetFacts? TargetFacts(uint id)=>new(Hash,Rarity,0,0);
        public LocalQualityBoxScope? Scope(uint id)=>id==ArmorBox.TemplateId?LocalQualityBoxCatalog.ParseScope(
            "[stackable type]\n`[gold kaleido]` 0\n[usable equip type]\n`[coat]` `[shoulder]`\n[/usable equip type]\n[check usable itemlevel]\n1 90\n[unused rarity]\n4\n[/unused rarity]\n"):null;
        public LocalItemTemplate Gold=new(490013699,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        private LocalItemTemplate[] Boxes=>[WeaponBox,Silver,Gold,ArmorBox];
        private LocalItemTemplate[] Gears=>[Weapon,Armor,Title];
        public LocalItemTemplate? Source(uint id)=>Boxes.SingleOrDefault(x=>x.TemplateId==id);
        public LocalItemTemplate? Target(uint id)=>Gears.SingleOrDefault(x=>x.TemplateId==id);
    }
    private sealed class Catalog:ILocalQualityBoxCatalog
    {
        public LocalItemTemplate Equipment=new(1001,LocalItemKind.Equipment,9,64,14,1,100,1,ushort.MaxValue,Hash){WornSlotIsNative=true};
        public LocalItemTemplate Material=new(15,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash);
        public LocalItemTemplate? Source(uint id)=>id==Material.TemplateId?Material:null;
        public LocalItemTemplate? Target(uint id)=>id==Equipment.TemplateId?Equipment:null;
        public LocalQualityBoxTargetFacts Facts=new(Hash,2,0,0);
        public LocalQualityBoxTargetFacts? TargetFacts(uint id)=>id==Equipment.TemplateId?Facts:null;
    }
    private sealed class MythicCatalog:ILocalQualityBoxCatalog
    {
        public LocalItemTemplate Equipment=new(1001,LocalItemKind.Equipment,9,64,14,1,100,100,ushort.MaxValue,Hash)
            {WornSlotIsNative=true,MythologyHash=Hash,MythologyOptions=3};
        public LocalItemTemplate Grade=new(15,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        public LocalItemTemplate Liberated=>Grade with {TemplateId=897};
        public LocalItemTemplate Box=new(490017880,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        public LocalItemTemplate WeaponBox=new(2683895,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        public LocalItemTemplate? Source(uint id)=>id==Grade.TemplateId?Grade:id==897?Liberated:id==WeaponBox.TemplateId?WeaponBox:null;
        public LocalItemTemplate? MythologySource(uint id)=>id==Box.TemplateId?Box:null;
        public LocalItemTemplate? Target(uint id)=>id==Equipment.TemplateId?Equipment:null;
        public LocalMythologyState? RerollMythology(LocalItemTemplate template,LocalMythologyState state,ushort slot,uint seed)
        {
            if(slot>=3)return null;
            var values=state.Bytes();values[slot]=(byte)(7+slot);
            return new(Hash,3,values[0],values[1],values[2]);
        }
        public LocalMythologyState? RerollAllMythology(LocalItemTemplate template,LocalMythologyState state,uint seed)=>
            seed==8123?new(Hash,3,1,2,3):new(Hash,3,7,8,9);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Quality81 native ten-byte request mythology1733 and native ACKs",Wire);
        yield return("Quality81 exact seed mutation guards title and forged proof",Rules);
        yield return("Quality81 source debit and seed same SQL rollback replay and cold reconnect",Storage);
        yield return("Quality81 owner handler committed failure replay ACK then target snapshot",Handler);
        yield return("Quality81 master rarity and production qualifiers exact preserved options rollback cold restore",SpecialFamily);
        yield return("Quality81 gold special equipment target scope expiry last-source rollback and persistence",GoldFamily);
        yield return("Quality81 and mythology1733 mythic attribute reroll grade preservation and guards",Mythology);
        yield return("Quality81 legacy mythology target without variant metadata grade preservation",Legacy);
        yield return("Quality81 event gold weapon silver and gold boxes target scope top grade",EventFamily);
        yield return("Quality81 PVF scoped boxes honour declared slots level and rarity",ScopedFamily);
        yield return("Quality81 ordinary source rejects non-zero mode without asset changes",ModeGuard);
        yield return("Quality81 three event sources reject non-zero mode without asset changes",EventModeGuard);
        yield return("Quality81 mythology source accepts non-zero attribute ordinal and rejects out of range",MythologyMode);
        yield return("Mythology1733 and1826 host frame order ACK and failed-send replay",MythologyHost);
        yield return("Quality81 1733 1826 preserve native position lock and reject equipment lock without debit",PositionLock);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 quality and mythology sources full resource and target qualifiers",Actual);}
    private static Task Wire()
    {
        var body=new byte[10];BinaryPrimitives.WriteUInt16LittleEndian(body,35);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),500000001);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(6),69);
        var request=LocalQualityBoxPackets.Read(body);
        Check.Equal((ushort)35,request.TargetSlot);Check.Equal(500000001u,request.TargetTemplate);Check.Equal((ushort)69,request.SourceSlot);Check.Equal((ushort)0,request.Mode);
        body[8]=2;Check.Equal((ushort)2,LocalQualityBoxPackets.Read(body).Mode);
        Check.Bytes(Convert.FromHexString("014500020000000200"),LocalQualityBoxPackets.Accepted(69,2));
        Check.Bytes(Convert.FromHexString("001300"),LocalQualityBoxPackets.Rejected());
        Check.Bytes(Convert.FromHexString("01"),LocalQualityBoxPackets.MythologyAccepted());
        foreach(int length in new[]{0,4,8,9,11,12,16})Check.Throws<ProtocolException>(()=>LocalQualityBoxPackets.Read(new byte[length]));
        var mythology=LocalQualityBoxPackets.ReadMythology(Convert.FromHexString("23004500"));
        Check.Equal((ushort)35,mythology.TargetSlot);Check.Equal((ushort)69,mythology.SourceSlot);
        foreach(int length in new[]{0,1,3,5,8})Check.Throws<ProtocolException>(()=>LocalQualityBoxPackets.ReadMythology(new byte[length]));
        // The live client sent these exact five-byte bodies when the single-attribute box was
        // confirmed; its ordinal is zero-based (00 selects the first attribute).
        var single=LocalQualityBoxPackets.ReadMythologySingle(Convert.FromHexString("1A00030001"));
        Check.Equal((ushort)26,single.TargetSlot);Check.Equal((ushort)3,single.SourceSlot);Check.Equal((byte)1,single.Option);
        var first=LocalQualityBoxPackets.ReadMythologySingle(Convert.FromHexString("1A00030000"));
        Check.Equal((byte)0,first.Option);
        foreach(int length in new[]{0,1,3,4,6,9,10})Check.Throws<ProtocolException>(()=>LocalQualityBoxPackets.ReadMythologySingle(new byte[length]));
        var routes=LocalQualityBoxModule.Routes([]).ToArray();
        byte[] padded=[..body,..new byte[6]];
        var probe=BodyProbes.For(81);Check.True(probe is not null);
        Check.True(probe!.Accepts(new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,81,1,false,padded[..10],[])));
        Check.True(!probe.Accepts(new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,81,1,false,padded[..9],[])));
        Check.True(BodyProbes.For(1733)!.Accepts(new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,1733,1,false,Convert.FromHexString("23004500"),[])));
        Check.True(BodyProbes.For(1826)!.Accepts(new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,1826,1,false,Convert.FromHexString("1A00030000"),[])));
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
        foreach(var bad in new[]{request with {Mode=1},request with {TargetTemplate=1002},request with {TargetSlot=request.SourceSlot},
            request with {Opcode=1733,TargetTemplate=0}}) // A regular box does not make ordinary equipment mythic.
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,bad,c,now,10));
        foreach(uint invalid in new[]{0u,999999998u,uint.MaxValue})Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,request,c,now,invalid));
        foreach(var forged in new[]{plan with {Assets=before},plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}},plan with {Target=Guid.NewGuid()}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var writer=await f.Store.PrepareQualityBoxAsync(f.Account,before,forged,default);});
        foreach(var attr in new[]{target.Attributes with {Locked=true},target.Attributes with {ExpiresAt=now+100},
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
        // Native reference has no durability guard; zero durability still adjusts.
        var worn=target with {Attributes=target.Attributes with {Durability=0}};
        var wraw=worn.Raw119.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(wraw.AsSpan(11),0);worn=worn with {Raw119=wraw.ToImmutableArray()};
        var wornAssets=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==target.InstanceId?worn:x));
        Check.Equal(10u,Target(LocalQualityBoxRules.Plan(f.Account,wornAssets,request,c,now,10).Assets).Attributes.QualitySeed);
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
    private static async Task ScopedFamily()
    {
        Check.True(LocalQualityBoxCatalog.ParseScope("[stackable type]\n`[waste]` 0\n") is null);
        var f=await QuestCinematicTests.Fixture.Create("scoped-quality-box");var c=new EventCatalog();var now=DateTimeOffset.UtcNow;
        var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(c.Weapon,1,now,8123),
            LocalGiftBoxRules.Grant(c.Armor,1,now,8124),LocalGiftBoxRules.Grant(c.ArmorBox,2,now));
        using(var writer=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,assets,default))
        {writer.Commit();f.Account=writer.ProposedAccount;f.Assets=writer.ProposedAssets;}
        var rows=LocalItemRules.All(f.Assets);
        LocalQualityBoxPlan Use(uint gear)=>LocalQualityBoxRules.Plan(f.Account,f.Assets,new(1,rows.Single(x=>x.Template.TemplateId==gear).Slot,gear,
            rows.Single(x=>x.Template.TemplateId==2683896).Slot,0),c,now.ToUnixTimeSeconds(),12345);
        var plan=Use(1002);LocalQualityBoxRules.ValidatePlan(f.Account,f.Assets,plan);
        Check.Equal(999999998u,LocalItemRules.All(plan.Assets).Single(x=>x.Template.TemplateId==1002).Attributes.QualitySeed);
        Check.Throws<InvalidDataException>(()=>Use(1001));
        c.Rarity=4;Check.Throws<InvalidDataException>(()=>Use(1002));
    }
    private static async Task EventFamily()
    {
        var f=await QuestCinematicTests.Fixture.Create("event-quality-box");var c=new EventCatalog();var now=DateTimeOffset.UtcNow;
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
            LocalGiftBoxRules.Grant(c.Weapon,1,now,8123),LocalGiftBoxRules.Grant(c.Armor,1,now,8124),
            LocalGiftBoxRules.Grant(c.Title,1,now,8125),LocalGiftBoxRules.Grant(c.WeaponBox,2,now),
            LocalGiftBoxRules.Grant(c.Silver,2,now),LocalGiftBoxRules.Grant(c.Gold,2,now));
        using(var writer=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {writer.Commit();f.Account=writer.ProposedAccount;f.Assets=writer.ProposedAssets;}
        var before=f.Assets;long seconds=DateTimeOffset.UtcNow.ToUnixTimeSeconds();var rows=LocalItemRules.All(before);
        // Only 2683895 restricts the target kind; both event boxes keep the title slot out of scope.
        foreach((uint box,uint gear,bool used) in new[]
        {
            (2683895u,1001u,true),(2683895u,1002u,false),
            (490013009u,1001u,true),(490013009u,1002u,true),(490013009u,1003u,false),
            (490013699u,1002u,true),(490013699u,1003u,false),
        })
        {
            var request=new LocalQualityBoxCommand(1,rows.Single(x=>x.Template.TemplateId==gear).Slot,gear,
                rows.Single(x=>x.Template.TemplateId==box).Slot,0);
            if(!used){Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,request,c,seconds,12345));continue;}
            var plan=LocalQualityBoxRules.Plan(f.Account,before,request,c,seconds,12345);
            LocalQualityBoxRules.ValidatePlan(f.Account,before,plan);
            Check.Equal(999999998u,LocalItemRules.All(plan.Assets).Single(x=>x.Template.TemplateId==gear).Attributes.QualitySeed);
            Check.Equal(1u,plan.Result.Remaining);
        }
        // Event boxes cannot use the mythology opcodes to bypass their target scope.
        foreach(ushort opcode in new ushort[]{1733,1826})
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,
                new LocalQualityBoxCommand(2,rows.Single(x=>x.Template.TemplateId==1002).Slot,0,
                    rows.Single(x=>x.Template.TemplateId==2683895).Slot,0,opcode),c,seconds,12345));
    }
    private static LocalItemAsset Item(LocalAssetsSnapshot a,uint template)=>LocalItemRules.All(a).Single(x=>x.Template.TemplateId==template);
    private static byte[] Body81(ushort target,uint template,ushort source,ushort mode)
    {
        var body=new byte[10];BinaryPrimitives.WriteUInt16LittleEndian(body,target);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),template);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(6),source);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(8),mode);return body;
    }
    private static byte[] Body1733(ushort target,ushort source)
    {
        var body=new byte[4];BinaryPrimitives.WriteUInt16LittleEndian(body,target);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),source);return body;
    }
    private static byte[] Body1826(ushort target,ushort source,byte option)
    {
        var body=new byte[5];BinaryPrimitives.WriteUInt16LittleEndian(body,target);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),source);body[4]=option;return body;
    }
    private static WirePacket Client(ushort opcode,ushort sequence,byte[] body)
        =>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
    private static async Task<GameSession> OwnerOf(QuestCinematicTests.Fixture f,ILocalQualityBoxCatalog c)
    {
        var owner=new GameSession(8,new Bootstrap(f,new LocalQualityBoxExecutor(f.Store,c,new FoundationExecutor(),draw:_=>9)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("QualityBoxBoot"));return owner;
    }
    private static async Task ModeGuard()
    {
        var(f,c)=await Create();await using var owner=await OwnerOf(f,c);
        var handler=LocalQualityBoxModule.Routes([]).Single(x=>x.Key.Opcode==81).Value;
        var before=owner.Snapshot.Get<LocalAssetsSnapshot>()!;var target=Item(before,1001);var source=Source(before);var seed=target.Attributes.QualitySeed;
        foreach(ushort mode in new ushort[]{1,2})
        {
            var frames=new List<WirePacket>();
            var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            await handler.HandleAsync(Client(81,(ushort)(80+mode),Body81(target.Slot,1001,source.Slot,mode)),context,default);
            Check.Equal(2,frames.Count);Check.Equal((ushort)81,frames[0].Opcode);Check.Bytes(LocalQualityBoxPackets.Rejected(),frames[0].Body);
            var now=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(source.Count,Source(now).Count);Check.Equal(seed,Target(now).Attributes.QualitySeed);
        }
    }
    private static async Task EventModeGuard()
    {
        var f=await QuestCinematicTests.Fixture.Create("event-quality-mode");var c=new EventCatalog();var now=DateTimeOffset.UtcNow;
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
            LocalGiftBoxRules.Grant(c.Weapon,1,now,8123),LocalGiftBoxRules.Grant(c.Armor,1,now,8124),
            LocalGiftBoxRules.Grant(c.Title,1,now,8125),LocalGiftBoxRules.Grant(c.WeaponBox,2,now),
            LocalGiftBoxRules.Grant(c.Silver,2,now),LocalGiftBoxRules.Grant(c.Gold,2,now));
        using(var writer=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {writer.Commit();f.Account=writer.ProposedAccount;f.Assets=writer.ProposedAssets;}
        await using var owner=await OwnerOf(f,c);
        var handler=LocalQualityBoxModule.Routes([]).Single(x=>x.Key.Opcode==81).Value;
        var before=owner.Snapshot.Get<LocalAssetsSnapshot>()!;ushort sequence=90;
        foreach((uint box,uint gear) in new[]{(2683895u,1001u),(490013009u,1001u),(490013699u,1002u)})
            foreach(ushort mode in new ushort[]{1,2})
            {
                var frames=new List<WirePacket>();
                var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
                var source=Item(before,box);var target=Item(before,gear);
                await handler.HandleAsync(Client(81,sequence++,Body81(target.Slot,gear,source.Slot,mode)),context,default);
                Check.Equal(2,frames.Count);Check.Equal((ushort)81,frames[0].Opcode);Check.Bytes(LocalQualityBoxPackets.Rejected(),frames[0].Body);
                var after=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
                Check.Equal(source.Count,Item(after,box).Count);Check.Equal(target.Attributes.QualitySeed,Item(after,gear).Attributes.QualitySeed);
            }
    }
    private static async Task<(QuestCinematicTests.Fixture F,MythicCatalog C)> MythicFixture(string name,uint boxes)
    {
        var f=await QuestCinematicTests.Fixture.Create(name);await f.Save(f.Account.Selected! with {Level=100});
        var c=new MythicCatalog();var now=DateTimeOffset.UtcNow;var state=new LocalMythologyState(Hash,3,1,2,3);
        var gear=LocalGiftBoxRules.Grant(c.Equipment,1,now,8123);
        var raw=gear.Raw119.ToArray();state.Bytes().CopyTo(raw,114);
        gear=gear with {Attributes=gear.Attributes with {Mythology=state},Raw119=raw.ToImmutableArray()};
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,gear,LocalGiftBoxRules.Grant(c.Box,boxes,now),
            LocalGiftBoxRules.Grant(c.Grade,boxes,now));
        using(var writer=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {writer.Commit();f.Account=writer.ProposedAccount;f.Assets=writer.ProposedAssets;}
        return(f,c);
    }
    private static async Task MythologyMode()
    {
        var(f,c)=await MythicFixture("mythology-mode",2);await using var owner=await OwnerOf(f,c);
        var handler=LocalQualityBoxModule.Routes([]).Single(x=>x.Key.Opcode==81).Value;
        var before=owner.Snapshot.Get<LocalAssetsSnapshot>()!;var target=Item(before,1001);var box=Item(before,490017880);
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        // On the mythology source the trailing U16 is the zero-based attribute ordinal, so mode1
        // rerolls only the second attribute and keeps the other two.
        await handler.HandleAsync(Client(81,20,Body81(target.Slot,1001,box.Slot,1)),context,default);
        Check.Equal(3,frames.Count);Check.Equal((ushort)14,frames[0].Opcode);Check.Equal((ushort)81,frames[1].Opcode);Check.Equal((ushort)14,frames[2].Opcode);
        Check.Bytes(LocalQualityBoxPackets.Accepted(box.Slot,1),frames[1].Body);
        var after=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(new LocalMythologyState(Hash,3,1,8,3),Item(after,1001).Attributes.Mythology);Check.Equal(1u,Item(after,490017880).Count);
        // An out-of-range ordinal is a normal rejection and must not consume the source.
        frames.Clear();
        await handler.HandleAsync(Client(81,21,Body81(target.Slot,1001,box.Slot,3)),context,default);
        Check.Equal(2,frames.Count);Check.Equal((ushort)81,frames[0].Opcode);Check.Bytes(LocalQualityBoxPackets.Rejected(),frames[0].Body);
        var rejected=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(1u,Item(rejected,490017880).Count);Check.Equal(new LocalMythologyState(Hash,3,1,8,3),Item(rejected,1001).Attributes.Mythology);
    }
    private static async Task PositionLock()
    {
        var (seed,c)=await MythicFixture("quality-position",3);
        string path=Path.Combine(Program.Work,"quality-position-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,seed.File,null,default);
        var store=SqliteStateStore.OpenPlayers(path,Program.Root);
        await store.InitializeLocalEntryAsync(default);
        var f=new QuestCinematicTests.Fixture{File=path,Store=store,Account=seed.Account,Assets=seed.Assets};
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalQualityBoxExecutor(store,c,
            new LocalAssetsExecutor(store,new FoundationExecutor()),draw:_=>9)));
        using(var login=await store.PrepareLoginAsync(owner.Id,default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single()},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await store.ReadAssetsAsync(f.Account,default);
        await owner.SubmitAsync(new ObserveFrameCommand("QualityBoxBoot"));
        LocalAssetsSnapshot Assets()=>owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        var target=Target(Assets());var single=Item(Assets(),490017880);var grade=Item(Assets(),15);
        await owner.SubmitAsync(new LocalItemProtectionCommand(0,target.Slot,LocalItemProtectionKind.PositionLock));
        Check.True(Target(Assets()).Attributes.NativeSortLocked);
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        ushort sequence=10;
        async Task Use(ushort opcode,byte[] body,bool success)
        {
            frames.Clear();
            var handler=LocalQualityBoxModule.Routes([]).Single(x=>x.Key.Opcode==opcode).Value;
            var result=await handler.HandleAsync(Client(opcode,sequence++,body),context,default);
            Check.True(result.Outcome==(success?"LocalQualityBoxUsed":"LocalQualityBoxRejected"),result.Detail??result.Outcome);
            Check.Equal(success?(byte)1:(byte)0,frames.Single(x=>x.Opcode==opcode).Body[0]);
            var saved=await store.ReadAssetsAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,default);
            Check.True(LocalItemRules.SameAssets(Assets(),saved));
            Check.True(Target(saved).Attributes.NativeSortLocked);
            Check.Equal(target.InstanceId,Target(saved).InstanceId);Check.Equal(target.Slot,Target(saved).Slot);
        }
        await Use(1826,Body1826(target.Slot,single.Slot,0),true);
        Check.Equal(new LocalMythologyState(Hash,3,7,2,3),Target(Assets()).Attributes.Mythology);
        await Use(1733,Body1733(target.Slot,grade.Slot),true);
        await Use(81,Body81(target.Slot,1001,grade.Slot,0),true);
        Check.Equal(new LocalMythologyState(Hash,3,7,8,9),Target(Assets()).Attributes.Mythology);
        Check.Equal(10u,Target(Assets()).Attributes.QualitySeed);
        Check.Equal(2u,Item(Assets(),490017880).Count);Check.Equal(1u,Item(Assets(),15).Count);
        await owner.SubmitAsync(new LocalItemProtectionCommand(0,target.Slot,LocalItemProtectionKind.EquipmentLock));
        var locked=Assets();Check.True(Target(locked).Attributes.Locked);
        await Use(1826,Body1826(target.Slot,single.Slot,0),false);
        await Use(1733,Body1733(target.Slot,grade.Slot),false);
        await Use(81,Body81(target.Slot,1001,grade.Slot,0),false);
        Check.True(LocalItemRules.SameAssets(locked,Assets()));
    }
    private static async Task MythologyHost()
    {
        var(f,c)=await MythicFixture("mythology-host",4);await using var owner=await OwnerOf(f,c);
        var before=owner.Snapshot.Get<LocalAssetsSnapshot>()!;var target=Item(before,1001);var box=Item(before,490017880);
        var ordinary=Item(before,15);
        foreach((ushort opcode,ushort sequence,LocalItemAsset source,byte[] body) in new[]
        {
            ((ushort)1826,(ushort)30,box,Body1826(target.Slot,box.Slot,1)),
            ((ushort)1733,(ushort)31,ordinary,Body1733(target.Slot,ordinary.Slot)),
        })
        {
            var handler=LocalQualityBoxModule.Routes([]).Single(x=>x.Key.Opcode==opcode).Value;
            var frames=new List<WirePacket>();bool fail=true;
            var context=new RouteContext(owner,(raw,_)=>{if(fail)throw new IOException("send failed");frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            var packet=Client(opcode,sequence,body);
            await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,context,default));
            // Submission commits before the frames are emitted, so a send failure leaves the store
            // and the session snapshot at the same revision with exactly one source debited.
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.True(LocalItemRules.SameAssets(owner.Snapshot.Get<LocalAssetsSnapshot>()!,await f.Store.ReadAssetsAsync(account,default)));
            Check.Equal(source.Count-1,Item(owner.Snapshot.Get<LocalAssetsSnapshot>()!,source.Template.TemplateId).Count);
            fail=false;
            await handler.HandleAsync(packet,context,default);
            // The reset family refreshes the target first, then the debit, then its bare result byte.
            Check.Equal(3,frames.Count);Check.Equal((ushort)14,frames[0].Opcode);Check.Equal((ushort)14,frames[1].Opcode);Check.Equal(opcode,frames[2].Opcode);
            Check.Bytes(LocalQualityBoxPackets.MythologyAccepted(),frames[2].Body);
            // Replaying the committed request returns its ACK without a second debit.
            Check.Equal(source.Count-1,Item(owner.Snapshot.Get<LocalAssetsSnapshot>()!,source.Template.TemplateId).Count);
        }
        Check.Equal(3u,Item(owner.Snapshot.Get<LocalAssetsSnapshot>()!,490017880).Count);
        Check.Equal(target.Attributes.QualitySeed,Item(owner.Snapshot.Get<LocalAssetsSnapshot>()!,1001).Attributes.QualitySeed);
        Check.Equal(new LocalMythologyState(Hash,3,7,8,9),Item(owner.Snapshot.Get<LocalAssetsSnapshot>()!,1001).Attributes.Mythology);
    }
    private static async Task Mythology()
    {
        var f=await QuestCinematicTests.Fixture.Create("mythology-box");await f.Save(f.Account.Selected! with {Level=100});
        var c=new MythicCatalog();
        var now=DateTimeOffset.UtcNow;var state=new LocalMythologyState(Hash,3,1,2,3);
        var gear=LocalGiftBoxRules.Grant(c.Equipment,1,now,8123);
        var raw=gear.Raw119.ToArray();state.Bytes().CopyTo(raw,114);
        gear=gear with {Attributes=gear.Attributes with {Mythology=state},Raw119=raw.ToImmutableArray()};
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,gear,
            LocalGiftBoxRules.Grant(c.Box,2,now),LocalGiftBoxRules.Grant(c.Grade,2,now),LocalGiftBoxRules.Grant(c.WeaponBox,2,now),
            LocalGiftBoxRules.Grant(c.Liberated,2,now));
        using(var writer=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {writer.Commit();f.Account=writer.ProposedAccount;f.Assets=writer.ProposedAssets;}
        var before=f.Assets;var target=Target(before);
        var box=LocalItemRules.All(before).Single(x=>x.Template.TemplateId==490017880);
        var gradeBox=LocalItemRules.All(before).Single(x=>x.Template.TemplateId==15);
        var weaponBox=LocalItemRules.All(before).Single(x=>x.Template.TemplateId==2683895);
        long seconds=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var single=new LocalQualityBoxCommand(1,target.Slot,1001,box.Slot,0,81,1);
        var plan=LocalQualityBoxRules.Plan(f.Account,before,single,c,seconds,9);
        LocalQualityBoxRules.ValidatePlan(f.Account,before,plan);
        Check.Equal(new LocalMythologyState(Hash,3,1,8,3),Target(plan.Assets).Attributes.Mythology);
        Check.Equal(target.Attributes.QualitySeed,Target(plan.Assets).Attributes.QualitySeed);
        Check.Equal(1u,plan.Result.Remaining);
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,single with {Selection=3},c,seconds,9));
        var all=new LocalQualityBoxCommand(2,target.Slot,0,gradeBox.Slot,0,1733,0);
        var allPlan=LocalQualityBoxRules.Plan(f.Account,before,all,c,seconds,9);
        LocalQualityBoxRules.ValidatePlan(f.Account,before,allPlan);
        Check.Equal(new LocalMythologyState(Hash,3,7,8,9),Target(allPlan.Assets).Attributes.Mythology);
        Check.Equal(target.Attributes.QualitySeed,Target(allPlan.Assets).Attributes.QualitySeed);
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,all with {Selection=1},c,seconds,9));
        Check.Equal(1u,Item(allPlan.Assets,15).Count);Check.Equal(2u,Item(allPlan.Assets,490017880).Count);
        // The single-attribute box and weapon-only event box cannot reroll all attributes.
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,all with {SourceSlot=box.Slot},c,seconds,9));
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,all with {SourceSlot=weaponBox.Slot},c,seconds,9));
        // The source's own target scope also applies to opcode81.
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,
            new LocalQualityBoxCommand(3,target.Slot,1001,weaponBox.Slot,0,81),c,seconds,9));
        // The dedicated1826 request carries no template and indexes the selected attribute from
        // zero; every unselected attribute keeps its committed value.
        var wire=new LocalQualityBoxCommand(6,target.Slot,0,box.Slot,0,1826,0);
        var wirePlan=LocalQualityBoxRules.Plan(f.Account,before,wire,c,seconds,9);
        LocalQualityBoxRules.ValidatePlan(f.Account,before,wirePlan);
        Check.Equal(new LocalMythologyState(Hash,3,7,2,3),Target(wirePlan.Assets).Attributes.Mythology);
        Check.Equal(target.Attributes.QualitySeed,Target(wirePlan.Assets).Attributes.QualitySeed);
        Check.Equal(new LocalMythologyState(Hash,3,1,8,3),Target(LocalQualityBoxRules.Plan(f.Account,before,wire with {Selection=1},c,seconds,9).Assets).Attributes.Mythology);
        Check.Equal(new LocalMythologyState(Hash,3,1,2,9),Target(LocalQualityBoxRules.Plan(f.Account,before,wire with {Selection=2},c,seconds,9).Assets).Attributes.Mythology);
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,wire with {Selection=3},c,seconds,9));
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,wire with {TargetTemplate=1001},c,seconds,9));
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,wire with {SourceSlot=gradeBox.Slot},c,seconds,9));
        // The ordinary grade box adjusts a mythic target's quality seed without touching its variants.
        var grade=new LocalQualityBoxCommand(4,target.Slot,1001,gradeBox.Slot,0,81,0);
        var gradePlan=LocalQualityBoxRules.Plan(f.Account,before,grade,c,seconds,9);
        Check.Equal(new LocalMythologyState(Hash,3,1,2,3),Target(gradePlan.Assets).Attributes.Mythology);
        Check.Equal(9u,Target(gradePlan.Assets).Attributes.QualitySeed);
        // The liberated box has the same two tabs as the account-bound ordinary box.
        var reset=all with {SourceSlot=Item(before,897).Slot};
        var resetPlan=LocalQualityBoxRules.Plan(f.Account,before,reset,c,seconds,9);
        Check.Equal(new LocalMythologyState(Hash,3,7,8,9),Target(resetPlan.Assets).Attributes.Mythology);
        Check.Equal(target.Attributes.QualitySeed,Target(resetPlan.Assets).Attributes.QualitySeed);
        Check.Equal(1u,Item(resetPlan.Assets,897).Count);Check.Equal(2u,Item(resetPlan.Assets,15).Count);
        // Reinforcement and the mythology window coexist without erasing each other.
        var reinforced=LocalEquipmentCraftRules.WithAttributes(target,target.Attributes with {Reinforcement=5});
        var enhanced=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==target.InstanceId?reinforced:x));
        var enhancedPlan=LocalQualityBoxRules.Plan(f.Account,enhanced,grade,c,seconds,9);
        Check.Equal((byte)5,Target(enhancedPlan.Assets).Attributes.Reinforcement);
        Check.Equal(new LocalMythologyState(Hash,3,1,2,3),Target(enhancedPlan.Assets).Attributes.Mythology);
    }
    // Stored mythology equipment created before the variant metadata existed carries neither
    // MythologyHash nor an option count; the grade box must still accept it and leave it untouched.
    private static async Task Legacy()
    {
        var f=await QuestCinematicTests.Fixture.Create("legacy-quality-box");
        var c=new MythicCatalog();var now=DateTimeOffset.UtcNow;
        var saved=c.Equipment with {MythologyHash=null,MythologyOptions=0};
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(saved,1,now,8123),
            LocalGiftBoxRules.Grant(c.Grade,2,now),LocalGiftBoxRules.Grant(c.Box,1,now));
        using(var writer=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {writer.Commit();f.Account=writer.ProposedAccount;f.Assets=writer.ProposedAssets;}
        var before=f.Assets;var request=Request(before);long seconds=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var plan=LocalQualityBoxRules.Plan(f.Account,before,request,c,seconds,9);
        LocalQualityBoxRules.ValidatePlan(f.Account,before,plan);
        Check.Equal(9u,Target(plan.Assets).Attributes.QualitySeed);
        Check.True(Target(plan.Assets).Attributes.Mythology is null);
        Check.True(Target(plan.Assets).Template.MythologyHash is null);
        // A stored variant identity that contradicts the declared profile is still rejected.
        var forged=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>
            x.InstanceId==Target(before).InstanceId?x with {Template=saved with {MythologyHash=new string('B',64)}}:x));
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,forged,request,c,seconds,9));
        var target=Target(before);var box=Item(before,490017880);
        var single=new LocalQualityBoxCommand(2,target.Slot,0,box.Slot,0,1826,0);
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,single with {Selection=3},c,seconds,9));
        var all=LocalQualityBoxRules.Plan(f.Account,before,single with {Opcode=1733,SourceSlot=Item(before,15).Slot},c,seconds,9);
        LocalQualityBoxRules.ValidatePlan(f.Account,before,all);
        Check.Equal(new LocalMythologyState(Hash,3,7,8,9),Target(all.Assets).Attributes.Mythology);
        var adjusted=LocalQualityBoxRules.Plan(f.Account,before,single,c,seconds,9);
        using(var w=await f.Store.PrepareQualityBoxAsync(f.Account,before,adjusted,default))
        {
            LocalQualityBoxRules.ValidatePlan(f.Account,before,adjusted);
            w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;
        }
        await f.Reconnect(Guid.NewGuid());
        var result=Target(f.Assets);
        Check.Equal(target.InstanceId,result.InstanceId);Check.Equal(c.Equipment,result.Template);
        Check.Equal(target.Attributes with {Mythology=new(Hash,3,7,2,3)},result.Attributes);
        Check.Bytes(target.Raw119.AsSpan(0,114).ToArray(),result.Raw119.AsSpan(0,114).ToArray());
        Check.Bytes(new byte[]{7,2,3,0,0},result.Raw119.AsSpan(114,5).ToArray());
        Check.True(!LocalItemRules.All(f.Assets).Any(x=>x.InstanceId==box.InstanceId));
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
        var handler=LocalQualityBoxModule.Routes([]).Single(x=>x.Key.Opcode==81).Value;var frames=new List<WirePacket>();bool fail=true;
        var context=new RouteContext(owner,(raw,_)=>{if(fail)throw new IOException("send failed");frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        byte[] body=new byte[10];BinaryPrimitives.WriteUInt16LittleEndian(body,request.TargetSlot);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),request.TargetTemplate);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(6),request.SourceSlot);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(8),request.Selection);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,81,81,body),TransportKind.Game,PacketDirection.ClientToServer);
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,context,default));
        Check.Equal(2u,Source(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Count);fail=false;
        await handler.HandleAsync(packet,context,default);Check.Equal(3,frames.Count);Check.Equal((ushort)14,frames[0].Opcode);Check.Equal((ushort)81,frames[1].Opcode);Check.Equal((ushort)14,frames[2].Opcode);
        Check.Bytes(LocalQualityBoxPackets.Accepted(request.SourceSlot,2),frames[1].Body);
        Check.Equal(2u,Source(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Count);
    }
    private static async Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var items=new LocalPvfItemTemplates(pvf);items.Prepare([27601,101040585]);
        var commerce=new LocalCommerceCatalog(pvf);var catalog=commerce.QualityBoxes;
        Check.Equal(2,commerce.PrepareQualityBoxes([27601,101040585],items));Check.True(catalog.Source(14) is null);
        Check.Equal(LocalItemKind.Weapon,catalog.Target(27601)!.Kind);
        string path=pvf.ReadCommerceIndex("stackable").Entries[15];string text=pvf.ReadCommerceText(path),hash=pvf.Probe(path).Sha256;

        string liberatedPath=pvf.ReadCommerceIndex("stackable").Entries[897],liberated=pvf.ReadCommerceText(liberatedPath),liberatedHash=pvf.Probe(liberatedPath).Sha256;
        Check.True(LocalQualityBoxCatalog.ParseSource(897,liberated,liberatedHash) is not null);

        foreach(uint supported in LocalQualityBoxCatalog.SourceIds)
        {
            Check.True(catalog.Source(supported) is not null);
            string p=pvf.ReadCommerceIndex("stackable").Entries[supported],t=pvf.ReadCommerceText(p),h=pvf.Probe(p).Sha256;
            Check.Equal(h,catalog.Source(supported)!.ResourceHash);
            Check.Equal(catalog.Source(supported)!,items.Get(supported)!);

            if(supported is 490013009 or 490013699)
            {
                string wrongDate=t.Contains("`2020-",StringComparison.Ordinal)?t.Replace("`2020-","`2030-"):t.Replace("`2030-","`2020-");

            }

        }
        // 防具/首饰/耳环黄金调整箱不在固定表里，按 PVF 字段识别。
        foreach(uint id in new uint[]{2683896,2683897,2683898})
            Check.True(catalog.Source(id)?.TemplateId==id&&catalog.Scope(id) is {Highest:true,WornSlots.IsEmpty:false},"Gold box "+id);
        Check.True(catalog.Source(490017880) is null);Check.True(catalog.MythologySource(490017880) is not null);
        string mythologyPath=pvf.ReadCommerceIndex("stackable").Entries[490017880],mythologyText=pvf.ReadCommerceText(mythologyPath),mythologyHash=pvf.Probe(mythologyPath).Sha256;
        Check.Equal(mythologyHash,catalog.MythologySource(490017880)!.ResourceHash);
        Check.Equal(catalog.MythologySource(490017880)!,items.Get(490017880)!);

        // A missing template can be registered by an operator grant after startup.
        const uint laterWeapon=106030623;
        Check.True(catalog.Target(laterWeapon) is null&&catalog.TargetFacts(laterWeapon) is null);
        items.PrepareGm(laterWeapon);
        var productionFacts=catalog.TargetFacts(laterWeapon);
        Check.True(productionFacts is {Rarity:4,CustomAbilityCount:2,CustomAbilityType:2});
        Check.Equal(items.Get(laterWeapon)!,catalog.Target(laterWeapon)!);
        foreach(uint invalid in new uint[]{0,15,490017880,uint.MaxValue})
            Check.True(catalog.Target(invalid) is null&&catalog.TargetFacts(invalid) is null);
        var oculus=new LocalOculusBossEquipmentCatalog(pvf,items);oculus.Prepare();
        var mythicTemplate=items.PreparedTemplateIds.Select(id=>items.Get(id)!).Select(oculus.WithMythology)
            .FirstOrDefault(t=>t.MythologyHash is not null);
        Check.True(mythicTemplate is not null);
        var late=new LocalQualityBoxCatalog(pvf);
        Check.Equal(0,late.Prepare([],items,oculus));
        uint mythicId=mythicTemplate!.TemplateId;
        Parallel.For(0,32,n=>
        {
            if(n%2==0)Check.Equal(mythicTemplate,late.Target(mythicId));
            var facts=late.TargetFacts(mythicId);
            Check.True(facts is {Rarity:7}&&facts.ResourceHash==mythicTemplate.ResourceHash);
            Check.Equal(mythicTemplate,late.Target(mythicId));
            Check.True(ReferenceEquals(facts,late.TargetFacts(mythicId)));
        });
        var initial=oculus.CreateMythology(mythicTemplate!,_=>0)!;Check.True(initial.Valid);
        var rerolled=oculus.RerollMythology(mythicTemplate!,initial,1,7)!;
        Check.Equal(rerolled,late.RerollMythology(late.Target(mythicId)!,initial,1,7));
        Check.Equal(oculus.RerollAllMythology(mythicTemplate!,initial,7),late.RerollAllMythology(late.Target(mythicId)!,initial,7));
        Check.True(rerolled.Valid);Check.Equal(initial.First,rerolled.First);Check.Equal(initial.Third,rerolled.Third);
        Check.Equal(rerolled,oculus.RerollMythology(mythicTemplate!,initial,1,7));
        Check.True(oculus.RerollAllMythology(mythicTemplate!,initial,7)!.Valid);
        // Exercise real EQU, ordinary and liberated source templates together, not just the option table.
        var fixture=await QuestCinematicTests.Fixture.Create("actual-quality-mythology");
        await fixture.Save(fixture.Account.Selected! with {Level=100});
        var now=DateTimeOffset.UtcNow;
        var gear=LocalGiftBoxRules.Grant(mythicTemplate,1,now,8123);
        var raw=gear.Raw119.ToArray();initial.Bytes().CopyTo(raw,114);
        gear=gear with {Attributes=gear.Attributes with {Mythology=initial},Raw119=[..raw]};
        var grants=LocalAssetsRules.PlanGrant(fixture.Account,fixture.Assets,gear,
            LocalGiftBoxRules.Grant(items.Get(15)!,1,now),LocalGiftBoxRules.Grant(items.Get(897)!,1,now));
        using(var writer=await fixture.Store.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,grants,default))
        {writer.Commit();fixture.Account=writer.ProposedAccount;fixture.Assets=writer.ProposedAssets;}
        foreach(uint id in new uint[]{15,897})
        {
            var assets=fixture.Assets;
            var original=Item(assets,mythicId);
            var command=new LocalQualityBoxCommand(1,original.Slot,0,Item(assets,id).Slot,0,1733);
            var adjusted=LocalQualityBoxRules.Plan(fixture.Account,assets,command,late,now.ToUnixTimeSeconds(),7);
            LocalQualityBoxRules.ValidatePlan(fixture.Account,assets,adjusted);
            var result=Item(adjusted.Assets,mythicId);
            Check.Equal(original.Attributes with {Mythology=oculus.RerollAllMythology(mythicTemplate,initial,7)},result.Attributes);
            Check.Bytes(original.Raw119.AsSpan(0,114).ToArray(),result.Raw119.AsSpan(0,114).ToArray());
            Check.True(!LocalItemRules.All(adjusted.Assets).Any(x=>x.Template.TemplateId==id));
            using(var writer=await fixture.Store.PrepareQualityBoxAsync(fixture.Account,assets,adjusted,default))
            {writer.Commit();fixture.Account=writer.ProposedAccount;fixture.Assets=writer.ProposedAssets;}
            await fixture.Reconnect(Guid.NewGuid());
            Check.Equal(result.Attributes,Item(fixture.Assets,mythicId).Attributes);
        }
        var gold=catalog.Source(490000155)!;Check.Equal(1u,gold.StackLimit);Check.Equal(604800u,gold.RelativeLifetimeSeconds);Check.True(gold.PvfGiftItem);
        string goldPath=pvf.ReadCommerceIndex("stackable").Entries[490000155],goldText=pvf.ReadCommerceText(goldPath),goldHash=pvf.Probe(goldPath).Sha256;

        string productionPath=pvf.ReadCommerceIndex("equipment").Entries[106030623];
        var production=LocalQualityBoxCatalog.ParseTargetFacts(pvf.ReadCommerceText(productionPath),pvf.Probe(productionPath).Sha256);
        Check.Equal(production,productionFacts);
        Check.Equal((byte)4,production.Rarity);Check.Equal((byte)2,production.CustomAbilityCount);Check.Equal((byte)2,production.CustomAbilityType);
        Check.Equal((byte)2,LocalQualityBoxCatalog.ParseTargetFacts("[rarity]\n4\n[custom ability count]\n2\n[custom ability type]\n`epic production`\n",Hash).CustomAbilityType);
        Check.Equal((byte)0,LocalQualityBoxCatalog.ParseTargetFacts("[grade]\n1\n",Hash).Rarity);
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseTargetFacts("[rarity]\n4\n[custom ability count]\n256\n",Hash));

    }
}
