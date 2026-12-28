using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class MedalCraftTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Guild gem and compound packets keep their captured native layouts",Packets);
        yield return("Medal upgrade, guardian gem embed and both guild compound families plan and revalidate",Flow);
        yield return("Medal upgrade and compound commit through SQLite and survive a fresh read",Storage);
        yield return("Guild compound request with empty trailing slots reaches the craft owner",Request);
        yield return("C823 worn guardian gems survive a native character update and SQLite reload",GemStorage);
    }

    private sealed class Capture:ICommandExecutor
    {
        public SessionCommand? Last;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {Last=command;return ValueTask.FromResult(new CommandEffect("Capture"));}
    }
    private static async Task Request()
    {
        var owner=new Capture();await using var session=new GameSession(8,owner);
        var context=new RouteContext(session,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask);
        var handler=LocalGuildCompoundModule.Routes().Single(r=>r.Key.Opcode==829).Value;
        var body=Convert.FromHexString("00000000000000000000000000"+"0200000003000000"+"3800000039000000FFFFFFFFFFFFFFFF");
        await Check.ThrowsAsync<ProtocolException>(async()=>await handler.HandleAsync(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,829,1,false,body,[]),context,default));
        Check.True(owner.Last is LocalEquipmentCraftCommand {CompoundCount:2,CompoundGrade:3} craft&&craft.CompoundSlots.SequenceEqual(new ushort[]{56,57}));
    }
    private static Task Packets()
    {
        // Live frames 308/315/459: worn medal, gem stack and socket.
        var gem=LocalMedalPackets.ReadGem(Convert.FromHexString("84ADFB053800B15F010003"));
        Check.Equal((100380036u,(ushort)56,90033u,(byte)3),(gem.Medal,gem.GemSlot,gem.Gem,gem.Socket));
        Check.Bytes([1],LocalMedalPackets.GemAccepted());
        Check.Bytes([0,1,0],LocalMedalPackets.GemRejected());
        // Live frame 485: two grade-3 guardian gems from slots56 and61.
        var compound=LocalGuildCompoundPackets.Read(Convert.FromHexString("1094A59A00000000288B544A010200000003000000380000003D000000FFFFFFFFFFFFFFFF"));
        Check.Equal(2u,compound.Count);Check.Equal(3u,compound.Grade);
        Check.True(compound.Slots.SequenceEqual(new uint[]{56,61,uint.MaxValue,uint.MaxValue}));
        var bad=Convert.FromHexString("1094A59A00000000288B544A010200000003000000380000003D00000000000000FFFFFFFF");
        Check.Throws<ProtocolException>(()=>LocalGuildCompoundPackets.Read(bad));
        Check.Throws<ProtocolException>(()=>LocalGuildCompoundPackets.Read(new byte[36]));
        Check.Bytes([1,0xB2,0x5F,0x01,0],LocalGuildCompoundPackets.Accepted(90034));
        Check.Bytes([0,1],LocalGuildCompoundPackets.Rejected());
        var medal=LocalGuildCompoundPackets.Read(Convert.FromHexString("000000000000000000000000000300000047000000010000000200000003000000FFFFFFFF"));
        Check.Equal((3u,71u),(medal.Count,medal.Grade));
        Check.True(medal.Slots.SequenceEqual(new uint[]{1,2,3,uint.MaxValue}));
        return Task.CompletedTask;
    }

    private static PvfResourceProvider Pvf()=>new(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));

    private sealed class Fixture:IDisposable
    {
        public readonly PvfResourceProvider Resources;
        public readonly LocalPvfItemTemplates Templates;
        public readonly LocalEquipmentCraftCatalog Catalog;
        public LocalAccountSnapshot Account;
        public LocalCharacter Character;
        public Fixture()
        {
            Resources=Pvf();
            Templates=new(Resources);
            Catalog=new(Resources,items:Templates);
            uint[] ids=[100380036,100380037,100380047,100380051,90032,90033,90042,90043,490011648];
            Templates.Prepare(ids);
            foreach(uint id in ids)if(Templates.Get(id) is null)throw new InvalidOperationException("Missing PVF template "+id);
            Catalog.Prepare([100380036]);
            var progression=LocalProgressionState.Empty with {Hp=100,FatigueLimit=100};
            var profile=LocalGameplayProfile.Empty with {Initialized=true,Progression=progression};
            Character=new LocalCharacter(1,0,"MEDAL",0,100,1,1,new(ImmutableDictionary<string,long>.Empty),38,1,0,0,0,0,new('A',64))
                {Gameplay=profile};
            Account=new LocalAccountSnapshot("medal-test",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[Character],Character);
        }
        public LocalItemTemplate Template(uint id)=>Templates.Get(id)??throw new InvalidOperationException("Missing template "+id);
        public LocalItemAsset Asset(uint id,uint count,byte location,ushort slot,uint? quality=123456)
        {
            var template=Template(id);var grant=LocalGiftBoxRules.Grant(template,count,DateTimeOffset.UtcNow,quality);
            return new(Guid.NewGuid(),template,count,location,slot,grant.Attributes,grant.Raw119,grant.Detail.IsDefault?ImmutableArray<byte>.Empty:grant.Detail);
        }
        public LocalItemAsset ToolAsset(uint id,uint count,ushort slot)
        {
            var template=new LocalItemTemplate(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1,0,1,ushort.MaxValue,new('B',64)){PvfGiftItem=true};
            var grant=LocalGiftBoxRules.Grant(template,count,DateTimeOffset.UtcNow);
            return new(Guid.NewGuid(),template,count,0,slot,grant.Attributes,grant.Raw119,grant.Detail.IsDefault?ImmutableArray<byte>.Empty:grant.Detail);
        }
        public LocalItemAsset AtLevel(LocalItemAsset medal,byte level)
        {
            var raw=medal.Raw119.ToArray();raw[10]=level;
            return medal with {Attributes=medal.Attributes with {Reinforcement=level},Raw119=raw.ToImmutableArray()};
        }
        public LocalAssetsSnapshot Snapshot(params LocalItemAsset[] items)
            =>new(Account.OwnerGuid,Account.Epoch,Character.Id,Character.Revision,[]){Items=items.ToImmutableArray()};
        public LocalAssetsSnapshot After(LocalAssetsSnapshot before,LocalEquipmentCraftPlan plan)
        {
            var seen=LocalEquipmentCraftRules.ValidateTransition(Account,before,Character,plan.Assets,Catalog,Templates);
            Check.True(seen.Count>0);
            var next=plan.Assets with {Revision=checked(Character.Revision+1)};
            Character=Character with {Revision=next.Revision};
            Account=Account with {Selected=Character,Characters=[Character],AssetRevision=next.AccountRevision};
            return next;
        }
        public void Dispose()=>Resources.Dispose();
    }

    private static Task Flow()
    {
        using var f=new Fixture();
        // C823: embed grade-3 attack-speed and fire gems; same attribute family on another socket is rejected.
        var worn=f.Asset(100380036,1,3,32);
        var speed3=f.Asset(90033,2,38,56);
        var speed2=f.Asset(90032,1,38,57);
        var fire3=f.Asset(90043,1,38,61);
        var before=f.Snapshot(worn,speed3,speed2,fire3);
        LocalAssetsRules.Validate(before,f.Account);
        LocalEquipmentCraftCommand Gem(ushort socket,uint gem,ushort slot)=>new(1,LocalEquipmentCraftMethod.MedalGem,38,socket,100380036,checked((short)slot))
            {GemTemplate=gem};
        var plan=LocalEquipmentCraftRules.Plan(f.Account,before,Gem(0,90033,56),f.Catalog,f.Templates,0,77);
        var after=f.After(before,plan);
        var medal=LocalItemRules.All(after).Single(row=>row.Location==3&&row.Slot==32);
        Check.Equal((ushort)34,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(medal.Raw119.AsSpan()[101..]));
        Check.Equal(1u,LocalItemRules.All(after).Single(row=>row.Slot==56&&row.Location==38).Count);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,after,Gem(0,90033,56),f.Catalog,f.Templates,0,78));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,after,Gem(1,90032,57),f.Catalog,f.Templates,0,78));
        var firePlan=LocalEquipmentCraftRules.Plan(f.Account,after,Gem(2,90043,61),f.Catalog,f.Templates,0,79);
        var both=f.After(after,firePlan);
        medal=LocalItemRules.All(both).Single(row=>row.Location==3&&row.Slot==32);
        Check.Equal((ushort)44,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(medal.Raw119.AsSpan()[105..]));
        Check.True(!LocalItemRules.All(both).Any(row=>row.Slot==61&&row.Location==38));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,both,Gem(4,90033,56),f.Catalog,f.Templates,0,80));

        // C80 list38: fixed +10 ticket, level-9 portable failure to +6, and level-10 portable destruction.
        var ticket=f.ToolAsset(490026233,1,5);
        var medal0=f.Asset(100380036,1,38,0);
        var upgradeBefore=f.Snapshot(ticket,medal0);
        LocalAssetsRules.Validate(upgradeBefore,f.Account);
        LocalEquipmentCraftCommand Upgrade(ushort slot,uint medalId,short material)=>new(2,LocalEquipmentCraftMethod.MedalUpgrade,38,slot,medalId,material){RawMethod=0};
        var fixedPlan=LocalEquipmentCraftRules.Plan(f.Account,upgradeBefore,Upgrade(0,100380036,5),f.Catalog,f.Templates,0,9);
        var fixedAfter=f.After(upgradeBefore,fixedPlan);
        var fixedMedal=LocalItemRules.All(fixedAfter).Single(row=>row.Location==38&&row.Slot==0);
        Check.Equal((byte)10,fixedMedal.Raw119[10]);Check.Equal((byte)10,fixedMedal.Attributes.Reinforcement);
        Check.True(!LocalItemRules.All(fixedAfter).Any(row=>row.Location==0&&row.Slot==5));
        var tool=f.ToolAsset(490026250,1,6);
        var medal9=f.AtLevel(f.Asset(100380036,1,38,0),9);
        var failedPlan=LocalEquipmentCraftRules.Plan(f.Account,f.Snapshot(tool,medal9),Upgrade(0,100380036,6),f.Catalog,f.Templates,0,10);
        Check.True(!failedPlan.Result.Succeeded&&failedPlan.Result.ResultCode==2&&failedPlan.Result.NewLevel==6);
        var failedAfter=f.After(f.Snapshot(tool,medal9),failedPlan);
        Check.Equal((byte)6,LocalItemRules.All(failedAfter).Single(row=>row.Location==38&&row.Slot==0).Raw119[10]);
        var tool2=f.ToolAsset(490026250,1,6);
        var medal10=f.AtLevel(f.Asset(100380036,1,38,0),10);
        var destroyPlan=LocalEquipmentCraftRules.Plan(f.Account,f.Snapshot(tool2,medal10),Upgrade(0,100380036,6),f.Catalog,f.Templates,0,11);
        Check.True(!destroyPlan.Result.Succeeded&&destroyPlan.Result.ResultCode==3);
        var destroyAfter=f.After(f.Snapshot(tool2,medal10),destroyPlan);
        Check.True(!LocalItemRules.All(destroyAfter).Any(row=>row.Location==38));

        // Paid guild coins scale with medal rarity; exact target stack is consumed first.
        var currency=f.Asset(490011648,1000,0,7);
        var paidBefore=f.Snapshot(currency,medal0);
        var paidPlan=LocalEquipmentCraftRules.Plan(f.Account,paidBefore,Upgrade(0,100380036,7),f.Catalog,f.Templates,99999,12);
        Check.True(paidPlan.Result.Succeeded&&paidPlan.Result.NewLevel==1);
        var paidAfter=f.After(paidBefore,paidPlan);
        uint left=LocalItemRules.All(paidAfter).Single(row=>row.Location==0&&row.Slot==7).Count;
        int rarity=f.Catalog.GuildMedalRarity(100380036)!.Value;
        Check.Equal(2,rarity);
        float[] weights=[1f,2.2f,5.5f,10.5f,20f,15f,18.4f,20f];
        Check.Equal(1000u-(uint)(1*weights[rarity]),left);

        // C829: four identical grade-2 gems upgrade the same attribute; a captured pair rolls a grade-3 candidate.
        var four=f.Asset(90032,4,38,56);
        var fourBefore=f.Snapshot(four);
        var fourPlan=LocalEquipmentCraftRules.Plan(f.Account,fourBefore,
            new(3,LocalEquipmentCraftMethod.GuildCompoundGem,38,0,0){CompoundSlots=[56,56,56,56],CompoundGrade=2,CompoundCount=4},f.Catalog,f.Templates,0,13);
        Check.Equal(90033u,fourPlan.Result.ProducedTemplate);
        var fourAfter=f.After(fourBefore,fourPlan);
        Check.True(!LocalItemRules.All(fourAfter).Any(row=>row.Template.TemplateId==90032&&row.Location==38));
        Check.Equal(1u,LocalItemRules.All(fourAfter).Single(row=>row.Location==38&&row.Slot==56).Count);
        var pairBefore=f.Snapshot(f.Asset(90033,1,38,56),f.Asset(90043,1,38,61));
        var pairPlan=LocalEquipmentCraftRules.Plan(f.Account,pairBefore,
            new(4,LocalEquipmentCraftMethod.GuildCompoundGem,38,0,0){CompoundSlots=[56,61],CompoundGrade=3,CompoundCount=2},f.Catalog,f.Templates,1,14);
        Check.Equal(LocalEquipmentCraftRules.GuildCompoundCandidates(true,3)[1],pairPlan.Result.ProducedTemplate);
        f.After(pairBefore,pairPlan);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,f.Snapshot(f.Asset(90033,1,38,56),f.Asset(90043,1,38,61)),
            new(5,LocalEquipmentCraftMethod.GuildCompoundGem,38,0,0){CompoundSlots=[56,61],CompoundGrade=2,CompoundCount=2},f.Catalog,f.Templates,1,15));

        // C858: two ordinary grade-2 medals produce one random grade-3 medal; enhanced or socketed inputs are rejected.
        var medalA=f.Asset(100380036,1,38,0);
        var medalB=f.Asset(100380037,1,38,1);
        var medalBefore=f.Snapshot(medalA,medalB);
        var medalPlan=LocalEquipmentCraftRules.Plan(f.Account,medalBefore,
            new(6,LocalEquipmentCraftMethod.GuildCompoundMedal,38,0,0){CompoundSlots=[0,1],CompoundGrade=2,CompoundCount=2},f.Catalog,f.Templates,3,16);
        Check.Equal(LocalEquipmentCraftRules.GuildCompoundCandidates(false,3)[3],medalPlan.Result.ProducedTemplate);
        var medalAfter=f.After(medalBefore,medalPlan);
        var produced=LocalItemRules.All(medalAfter).Single(row=>row.Location==38);
        Check.Equal(medalPlan.Result.ProducedTemplate,produced.Template.TemplateId);
        Check.Equal(1u,produced.Count);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,f.Snapshot(f.AtLevel(medalA,1),medalB),
            new(7,LocalEquipmentCraftMethod.GuildCompoundMedal,38,0,0){CompoundSlots=[0,1],CompoundGrade=2,CompoundCount=2},f.Catalog,f.Templates,3,17));
        var socketed=medalA with {Raw119=medalA.Raw119.SetItem(101,(byte)34)};
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,f.Snapshot(socketed,medalB),
            new(8,LocalEquipmentCraftMethod.GuildCompoundMedal,38,0,0){CompoundSlots=[0,1],CompoundGrade=2,CompoundCount=2},f.Catalog,f.Templates,3,18));

        // Native list38 projection uses the medal sentinel quantity and exposes tier/sockets in the same row.
        var wire=LocalAssetsModule.MedalPacket(fixedAfter);
        Check.Equal(999999998u,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(3+6)));
        Check.Equal((byte)10,wire[3+10]);
        var socketWire=LocalMedalPackets.Inventory([LocalAssetsModule.ItemView(medal with {Location=38,Slot=0})]);
        Check.Equal((ushort)34,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(socketWire.AsSpan(3+101)));
        Check.Equal((ushort)44,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(socketWire.AsSpan(3+105)));
        // C823 后 N14 成功显示的两颗珠子，不能被紧随其后的 N2 重建成空孔。
        var equipment=LocalAssetsModule.EquipmentView(medal);
        var native=LocalEquipmentPackets.NativeActorRow(equipment);
        Check.Equal(LocalEquipmentPackets.NativeActorRowWidth+8,native.Length);
        Check.Bytes(Convert.FromHexString("0000000008000000220000002C0000000005000000"),native[49..70]);
        var empty=LocalEquipmentPackets.NativeActorRow(LocalAssetsModule.EquipmentView(worn));
        Check.Bytes(new byte[8],empty[57..65]);
        Check.Bytes(native[65..],empty[65..]);
        var withEarlierBlock=(byte[])equipment.Raw119.Clone();
        withEarlierBlock[60]=1;
        var shifted=LocalEquipmentPackets.NativeActorRow(equipment with {Raw119=withEarlierBlock});
        Check.Bytes(native[49..],shifted[53..]);
        return Task.CompletedTask;
    }

    private static async Task Storage()
    {
        using var f=new Fixture();
        var db=await QuestCinematicTests.Fixture.Create("medal-craft");
        var now=DateTimeOffset.UtcNow;
        var grants=new[]
        {
            LocalGiftBoxRules.Grant(f.Template(100380036),1,now,123456),
            LocalGiftBoxRules.Grant(f.Template(90033),1,now),
            LocalGiftBoxRules.Grant(f.Template(90043),1,now),
            LocalGiftBoxRules.Grant(f.Template(490011648),1000,now)
        };
        var seeded=LocalAssetMutations.PlanChange(db.Account,db.Assets,[],grants.ToImmutableArray(),new());
        using(var write=await db.Store.PrepareGameplayChangeAsync(db.Account,db.Assets,db.Account.Selected!,seeded,default))
        {write.Commit();db.Account=write.ProposedAccount;db.Assets=write.ProposedAssets;}
        var medal=LocalItemRules.All(db.Assets).Single(row=>row.Template.TemplateId==100380036);
        var gemA=LocalItemRules.All(db.Assets).Single(row=>row.Template.TemplateId==90033);
        var gemB=LocalItemRules.All(db.Assets).Single(row=>row.Template.TemplateId==90043);
        var coin=LocalItemRules.All(db.Assets).Single(row=>row.Template.TemplateId==490011648);
        Check.True(medal.Location==38&&gemA.Location==38&&gemB.Location==38);
        var upgrade=new LocalEquipmentCraftCommand(301,LocalEquipmentCraftMethod.MedalUpgrade,38,medal.Slot,100380036,checked((short)coin.Slot)){RawMethod=0};
        var upgradePlan=LocalEquipmentCraftRules.Plan(db.Account,db.Assets,upgrade,f.Catalog,f.Templates,99999,1234);
        using(var write=await db.Store.PrepareEquipmentCraftAsync(db.Account,db.Assets,upgradePlan.Assets,f.Catalog,f.Templates,default))
        {write.Commit();db.Account=write.ProposedAccount;db.Assets=write.ProposedAssets;}
        var reread=await db.Store.ReadAssetsAsync(db.Account,default);
        var saved=LocalItemRules.All(reread).Single(row=>row.Template.TemplateId==100380036);
        Check.True(saved.Location==38&&saved.Raw119[10]==1&&saved.Attributes.Reinforcement==1);
        Check.Equal(995u,LocalItemRules.All(reread).Single(row=>row.Template.TemplateId==490011648).Count);
        Check.True(reread.Receipts.Keys.Any(key=>key.StartsWith("equipment-craft:",StringComparison.Ordinal)));

        var compound=new LocalEquipmentCraftCommand(302,LocalEquipmentCraftMethod.GuildCompoundGem,38,0,0)
            {CompoundSlots=[gemA.Slot,gemB.Slot],CompoundGrade=3,CompoundCount=2};
        var compoundPlan=LocalEquipmentCraftRules.Plan(db.Account,reread,compound,f.Catalog,f.Templates,1,1235);
        using(var write=await db.Store.PrepareEquipmentCraftAsync(db.Account,reread,compoundPlan.Assets,f.Catalog,f.Templates,default))
        {write.Commit();db.Account=write.ProposedAccount;db.Assets=write.ProposedAssets;}
        var after=await db.Store.ReadAssetsAsync(db.Account,default);
        var rows=LocalItemRules.All(after).Where(row=>row.Location==38).ToArray();
        Check.True(!rows.Any(row=>row.Template.TemplateId is 90033 or 90043));
        Check.Equal(1,rows.Count(row=>row.Template.TemplateId==LocalEquipmentCraftRules.GuildCompoundCandidates(true,3)[1]));
        Check.Equal(1u,rows.Single(row=>row.Template.TemplateId==LocalEquipmentCraftRules.GuildCompoundCandidates(true,3)[1]).Count);
    }
}
