using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class BlackCrowToolsTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Black Crow C1921 exact material and tier, C1922 transfer, replay and SQLite relogin",()=>Native(false));
        yield return("Black Crow C44 opens a voucher without charge, C1854 mode 2 consumes it on confirmation",()=>Native(true));
        yield return("Black Crow transfer rejects incompatible, locked, pending and underfunded items",Guards);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Black Crow transfer and maximum vouchers from actual PVF",Actual);
    }

    private const uint Voucher=490023505;
    private static readonly string Hash=new('A',64);
    private sealed class Catalog:ILocalEquipmentCraftCatalog,ILocalBlackCrowToolsCatalog
    {
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>new(id,Hash,
            id%100==21?"[ring]":"[support]",(short)(id%100),100,106,4);
        public LocalEquipmentEnchantDefinition? FindEnchant(uint id)=>null;
        public LocalEquipmentTicketDefinition? FindEquipmentTicket(uint id)=>null;
        public void PrepareUse(uint target,uint material){}
        public void PrepareBlackCrow(IEnumerable<uint> worn,uint target){}
        public void PrepareTools(uint target){}
        public LocalBlackCrowTools? Tools(uint target)=>new(new(10319635,2,100000),100000,
            ImmutableDictionary<uint,string>.Empty.Add(Voucher,Hash));
        public LocalBlackCrowRule? BlackCrow(uint target)=>new(
            [new(1,1,1,500000),new(1,4,4,0),new(2,1,5,500000),new(2,4,8,0)],
            new(10319615,165,20000),new(10319635,13,300000),Hash){Type=target==8221?"spring festival":"change epic"};
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)=>throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition d,byte level,LocalEquipmentCraftMethod method)=>throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition d,byte level)=>throw new NotSupportedException();
    }

    private static List<LocalItemAsset> Set()
    {
        var rows=new List<LocalItemAsset>();
        foreach(ushort slot in LocalItemRules.OrdinaryWearSlots.Where(s=>s is not (13 or 32)))
        {
            var template=new LocalItemTemplate(8000u+slot,slot==12?LocalItemKind.Weapon:LocalItemKind.Equipment,9,64,slot,
                1,45,100,ushort.MaxValue,Hash){WornSlotIsNative=true,WeaponQualification=LocalWeaponQualification.None};
            rows.Add(new(Guid.Empty,template,1,3,slot,new(111,42),[..new byte[119]],[]));
        }
        var ring=rows.Single(i=>i.Slot==21);
        rows.Add(ring with {Location=0,Slot=9,Template=ring.Template with {TemplateId=8121}});
        void Add(uint id,uint count,ushort slot,ushort first=121)=>rows.Add(new(Guid.Empty,
            new(id,LocalItemKind.Stackable,first,(ushort)(first+55),ushort.MaxValue,10000,0,1,ushort.MaxValue,Hash),
            count,0,slot,new(0,0),[..new byte[119]],[]));
        Add(10319615,165,121);Add(10319635,2,122);Add(Voucher,2,65,65);
        return rows;
    }

    private static async Task Guards()
    {
        Check.Throws<ProtocolException>(()=>LocalBlackCrowToolsModule.Read(1921,1,[3,21,0,65,0]));
        Check.Throws<ProtocolException>(()=>LocalBlackCrowToolsModule.Read(1922,1,[3,21,0,0,9,0,1]));
        var f=await QuestCinematicTests.Fixture.Create("black-crow-transfer");
        var catalog=new Catalog();
        var templates=new EquipmentCraftTests.Templates();
        var transfer=LocalBlackCrowToolsModule.Read(1922,1,[3,21,0,0,9,0]);
        var rows=Set().Select(i=>i with {InstanceId=Guid.NewGuid()}).ToArray();
        var src=rows.Single(i=>i.Slot==21);
        var dst=rows.Single(i=>i.Slot==9);
        src=src with {Attributes=src.Attributes with {ChangeAbility=1}};
        dst=dst with {Attributes=dst.Attributes with {ChangeAbility=5}};
        LocalAssetsSnapshot Snapshot(LocalItemAsset source,LocalItemAsset dest)=>LocalItemRules.WithItems(f.Assets,
            rows.Select(i=>i.Slot==21?source:i.Slot==9?dest:i)) with {Gold=100000};
        LocalAssetsSnapshot Apply(LocalAssetsSnapshot assets,LocalEquipmentCraftCommand? request=null)
            =>LocalEquipmentCraftRules.Plan(f.Account,assets,request??transfer,catalog,templates,0).Assets;
        var before=Snapshot(src,dst);
        Check.Throws<InvalidDataException>(()=>Apply(before with {Gold=99999}));
        Check.Throws<InvalidDataException>(()=>Apply(before,transfer with {List=3,Slot=21}));
        Check.Throws<InvalidDataException>(()=>Apply(before,transfer with {List=3,Slot=22}));
        Check.Throws<InvalidDataException>(()=>Apply(Snapshot(src,dst with {Template=dst.Template with {TemplateId=8221}})));
        Check.Throws<InvalidDataException>(()=>Apply(Snapshot(src,dst with {Attributes=dst.Attributes with {Locked=true}})));
        Check.Throws<InvalidDataException>(()=>Apply(Snapshot(src with {Attributes=src.Attributes with {PendingChangeAbility=4}},dst)));
        var next=Apply(before);
        Check.Equal(0L,next.Gold);
        Check.Equal(0u,next.Worn.Single(i=>i.InstanceId==src.InstanceId).Attributes.ChangeAbility);
        Check.Equal(1u,next.Items.Single(i=>i.InstanceId==dst.InstanceId).Attributes.ChangeAbility);
        Check.True(LocalEquipmentCraftRules.ValidateTransition(f.Account,before,f.Account.Selected!,next,catalog,templates)
            .SetEquals([src.InstanceId,dst.InstanceId]));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(f.Account,before,f.Account.Selected!,
            next with {Gold=1},catalog,templates));
    }

    private static async Task Native(bool window)
    {
        var f=await QuestCinematicTests.Fixture.Create("black-crow-tools");
        await f.Save(f.Account.Selected! with {Level=100});
        var seed=LocalItemRules.WithItems(f.Assets,Set()) with {Gold=220000};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seed,default))
        {
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        Guid source=f.Assets.Worn.Single(i=>i.Slot==21).InstanceId;
        Guid receiver=f.Assets.Items.Single(i=>i.Slot==9).InstanceId;
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var catalog=new Catalog();
            var templates=new EquipmentCraftTests.Templates();
            var inner=new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates());
            var craft=new LocalEquipmentCraftExecutor(f.Store,catalog,templates,inner);
            await using var session=new GameSession(4,new LocalBlackCrowRemodelExecutor(f.Store,catalog,templates,craft,()=>0));
            await session.SubmitAsync(new LocalLoginCommand());
            await session.SubmitAsync(new LocalSelectCommand(0));
            await session.SubmitAsync(new LocalTownSyncCommand());
            await session.SubmitAsync(new LocalTownSyncCommand());
            await session.SubmitAsync(new LocalBlackCrowRemodelCommand(1,21,8021,0));
            await session.SubmitAsync(new LocalBlackCrowRemodelCommand(2,21,8021,255));
            LocalAssetsSnapshot Assets()=>session.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(1u,Assets().Worn.Single(i=>i.InstanceId==source).Attributes.ChangeAbility);
            var handlers=LocalBlackCrowToolsModule.Routes().Concat(LocalPotionModule.Routes())
                .Concat(LocalBlackCrowRemodelModule.Routes()).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(raw,_)=>{
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            async Task Dispatch(ushort op,ushort sequence,byte[] body,params ushort[] expected)
            {
                frames.Clear();
                var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,sequence,body);
                var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
                var result=await handlers[op].HandleAsync(packet,context,default);
                Check.True(frames.Select(p=>p.Opcode).SequenceEqual(expected),$"{result.Outcome}/{result.Detail}");
                Check.True(frames.All(p=>p.Sequence==sequence&&p.Class==(p.Opcode==op?1:0)));
            }
            async Task Send(ushort op,ushort sequence,byte[] body,params ushort[] notifications)
            {
                var before=Assets();
                await Dispatch(op,sequence,body,[..notifications,op]);
                bool rejected=notifications.Length==0;
                Check.Bytes([1,rejected?(byte)19:(byte)0,0,0,0],frames[^1].Body);
                if(rejected)Check.True(LocalItemRules.SameAssets(before,Assets()));
            }
            if(window)
            {
                byte[] open=new PacketWriter(16).U16(65).U8(0).U32(12345).U32(Voucher).U32(0).U8(0).Bytes();
                byte[] use=new PacketWriter(11).U8(3).U16(21).U32(8021).U32(2).Bytes();
                var before=Assets();
                await Dispatch(44,3,open,44,14);
                Check.Bytes(LocalPotionPackets.Accepted(LocalPotionPackets.Read(open)),frames[0].Body);
                Check.Bytes(LocalAssetsPackets.OrdinaryBagUpdate(null,
                    [LocalAssetsModule.ItemView(before.Items.Single(i=>i.Slot==65))]),frames[1].Body);
                Check.True(LocalItemRules.SameAssets(before,Assets()));
                byte[] wrong=(byte[])use.Clone();
                wrong[3]++;
                await Dispatch(1854,4,wrong,1854);
                Check.Equal((byte)0,frames[0].Body[0]);
                Check.True(LocalItemRules.SameAssets(before,Assets()));
                await Dispatch(1854,5,use,14,14,2,1854);
                Check.Bytes([1,4,0,0,0,2,0,0,0],frames[^1].Body);
                Check.Equal(4u,BitConverter.ToUInt32(frames[1].Body,3+144));
                await Dispatch(1854,6,use,1854);
                Check.Equal((byte)0,frames[0].Body[0]);
                f.Account=session.Snapshot.Get<LocalAccountSnapshot>()!;
                await f.Reconnect(Guid.NewGuid());
                Check.Equal(before.Gold,f.Assets.Gold);
                Check.Equal(1u,f.Assets.Items.Single(i=>i.Template.TemplateId==Voucher).Count);
                Check.Equal(4u,f.Assets.Worn.Single(i=>i.InstanceId==source).Attributes.ChangeAbility);
                return;
            }
            await Send(1921,3,[3,21,0,122,0,8]);
            await Send(1921,4,[3,21,0,122,0,255]);
            await Send(1921,5,[3,21,0,122,0,5],14,14,2);
            Check.Equal(100000L,Assets().Gold);
            Check.True(!Assets().Items.Any(i=>i.Template.TemplateId==10319635));
            await Send(1922,6,[3,21,0,0,9,0],14,14,2);
            Check.Equal(0u,BitConverter.ToUInt32(frames[1].Body,3+144));
            Check.Equal(5u,Assets().Items.Single(i=>i.InstanceId==receiver).Attributes.ChangeAbility);
            await Send(1922,6,[3,21,0,0,9,0],14,14,2);
            await Send(1922,7,[3,21,0,0,9,0]);
            await Send(1921,8,[0,9,0,65,0,255],14);
            await Send(1921,9,[0,9,0,65,0,255]);
            f.Account=session.Snapshot.Get<LocalAccountSnapshot>()!;
            await f.Reconnect(Guid.NewGuid());
            Check.Equal(0L,f.Assets.Gold);
            Check.Equal(1u,f.Assets.Items.Single(i=>i.Template.TemplateId==Voucher).Count);
            Check.Equal(0u,f.Assets.Worn.Single(i=>i.InstanceId==source).Attributes.ChangeAbility);
            Check.Equal(8u,f.Assets.Items.Single(i=>i.InstanceId==receiver).Attributes.ChangeAbility);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static async Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalEquipmentCraftCatalog(provider);
        foreach(uint id in new uint[]{101011025,100322713,100322714,100345240,100323033})
        {
            catalog.PrepareTools(id);
            var fees=catalog.Tools(id)!;
            Check.Equal(100000,fees.TransferGold);
            if(id==100323033)Check.True(fees.Select is null);
            else Check.Equal(new LocalBlackCrowFee(10319635,2,100000),fees.Select!);
            Check.True(fees.Blessings.Keys.Order().SequenceEqual(new uint[]{Voucher,490709415,490709590}));
            Check.True(fees.Blessings.Values.All(hash=>hash.Length==64));
            Check.Equal((byte)(id==100323033?25:4),catalog.BlackCrow(id)!.Maximum(1));
        }
        Check.True(!LocalEquipmentCraftRules.BlackCrowVoucher(490710371)&&!LocalEquipmentCraftRules.BlackCrowVoucher(490710935));
        var f=await QuestCinematicTests.Fixture.Create("black-crow-tools-pvf");
        var items=new LocalPvfItemTemplates(provider);
        LocalItemAsset Item(uint id,ushort slot,uint option=0)
        {
            items.PrepareGm(id);
            var grant=LocalGiftBoxRules.Grant(items.GetGm(id)!,1,DateTimeOffset.UtcNow,111);
            return new(Guid.NewGuid(),grant.Template,1,0,slot,grant.Attributes with {ChangeAbility=option},grant.Raw119,[]);
        }
        foreach(uint id in new uint[]{100322713,100323033})
        foreach(uint voucher in catalog.Tools(id)!.Blessings.Keys)
        {
            var ring=Item(id,9,1);
            var ticket=Item(voucher,65);
            var before=LocalItemRules.WithItems(f.Assets,[ring,ticket]) with {Gold=0};
            var cmd=LocalBlackCrowToolsModule.Read(1921,1,[0,9,0,65,0,255]);
            var plan=LocalEquipmentCraftRules.Plan(f.Account,before,cmd,catalog,items,0);
            Check.Equal(0L,plan.Assets.Gold);
            Check.Equal(id==100323033?25u:4u,plan.Assets.Items.Single().Attributes.ChangeAbility);
            LocalEquipmentCraftRules.ValidateTransition(f.Account,before,f.Account.Selected!,plan.Assets,catalog,items);
        }
    }
}
