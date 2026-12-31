using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class BlackCrowRemodelTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Black Crow C1854 paid preview, C1855 confirmation, stale receipts and master costs",Preview);
        yield return("Black Crow native preview, paid retry, confirmation, N14 and SQLite relogin",()=>Native(false));
        yield return("Black Crow paid preview survives town position save before C1855",()=>Native(false,true));
        yield return("Black Crow C1856 light upgrade, C1854 three options, N14 order and SQLite relogin",()=>Native(true));
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Black Crow actual PVF selection prices, weights and maximum option",Actual);
    }

    private static readonly string Hash=new('A',64);
    private sealed class Catalog:ILocalEquipmentCraftCatalog,ILocalBlackCrowRemodelCatalog
    {
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>new(id,Hash,"[ring]",(short)(id%100),100,106,4);
        public static LocalItemTemplate Product(uint id)=>new(id,LocalItemKind.Equipment,9,64,21,1,45,100,ushort.MaxValue,Hash)
            {WornSlotIsNative=true,WeaponQualification=LocalWeaponQualification.None};
        public void PrepareLight(uint source,uint output)
        {
            if(source!=8121||output!=8221)throw new InvalidDataException("Unknown light recipe");
        }
        public LocalBlackCrowLight? Light(uint source)=>source==8121?new(Product(8121),Product(8221),new(10319636,317,1500000),Hash):null;
        private static readonly ImmutableArray<LocalBlackCrowOption> Table=[new(1,1,1,480000),new(1,3,2,400000),new(1,4,3,120000)];
        public LocalEquipmentEnchantDefinition? FindEnchant(uint id)=>null;
        public LocalEquipmentTicketDefinition? FindEquipmentTicket(uint id)=>null;
        public void PrepareUse(uint target,uint material){}
        public void PrepareBlackCrow(IEnumerable<uint> worn,uint target){}
        public LocalBlackCrowRule? BlackCrow(uint target)=>target==8021?new([new(1,1,1,600000),new(1,4,4,400000)],
            new(10319615,165,20000),new(10319635,13,300000),Hash):target==8221?new(Table,new(10319636,10,20000),new(0,0,0),Hash)
            {Type="remodel",Keys=[119,120,121],Second=Table,Third=Table}:null;
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)=>throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition d,byte level,LocalEquipmentCraftMethod method)=>throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition d,byte level)=>throw new NotSupportedException();
    }

    private static async Task Preview()
    {
        byte[] request=[3,21,0,..BitConverter.GetBytes(8021u),0,0,0,0];
        Check.Equal(new LocalBlackCrowRemodelCommand(1,21,8021,0),LocalBlackCrowRemodelModule.Read(1854,1,[..request,..new byte[5]]));
        Check.Equal(new LocalBlackCrowRemodelCommand(2,21,8021,255),LocalBlackCrowRemodelModule.Read(1855,2,request[1..7]));
        Check.Throws<ProtocolException>(()=>LocalBlackCrowRemodelModule.Read(1854,1,[..request,1]));
        Check.Throws<ProtocolException>(()=>LocalBlackCrowRemodelModule.Read(1854,1,[..request[..7],3,0,0,0]));
        var fixture=await QuestCinematicTests.Fixture.Create("black-crow-remodel");
        var account=fixture.Account;
        var rows=Set().Select(row=>row with {InstanceId=Guid.NewGuid()}).ToArray();
        var before=LocalItemRules.WithItems(fixture.Assets,rows) with {Gold=320000};
        var catalog=new Catalog();
        var items=new EquipmentCraftTests.Templates();
        LocalItemAsset Ring(LocalAssetsSnapshot s)=>s.Worn.Single(x=>x.Slot==21);
        LocalEquipmentCraftPlan Make(LocalAssetsSnapshot s,byte mode,int draw=0,long? preview=null)=>LocalEquipmentCraftRules.Plan(account,s,
            new(1,LocalEquipmentCraftMethod.BlackCrowRemodel,3,21,8021,Mode:mode)
                {BlackCrowPreviewRevision=mode==255?preview??s.Revision:0},catalog,items,draw);
        void Commit(LocalAssetsSnapshot s)
        {
            var hero=account.Selected! with {Revision=s.Revision+1};
            account=account with {Selected=hero,Characters=[hero]};
            before=s with {Revision=hero.Revision};
        }
        Check.Throws<InvalidDataException>(()=>Make(before,255));
        Check.Throws<InvalidDataException>(()=>Make(before,1));
        Check.Throws<InvalidDataException>(()=>Make(LocalItemRules.WithItems(before,rows.Where(x=>x.Slot!=25)),0));
        Check.Throws<InvalidDataException>(()=>Make(before with {Gold=19999},0));
        var rolled=Make(before,0);
        Check.Equal(300000L,rolled.Assets.Gold);
        Check.Equal(5u,rolled.Assets.Items.Single(i=>i.Template.TemplateId==10319615).Count);
        Check.True(LocalItemRules.Same(Ring(before),Ring(rolled.Assets)));
        LocalEquipmentCraftRules.ValidateTransition(account,before,account.Selected!,rolled.Assets,catalog,items);
        Commit(rolled.Assets);
        long paid=before.Revision;
        Check.Throws<InvalidDataException>(()=>Make(before,255,preview:paid+1));
        var ring=Ring(before);
        LocalAssetsSnapshot Swap(LocalItemAsset other)=>LocalItemRules.WithItems(before,
            LocalItemRules.All(before).Select(i=>i.InstanceId==ring.InstanceId?other:i));
        Check.Throws<InvalidDataException>(()=>Make(Swap(ring with {InstanceId=Guid.NewGuid()}),255));
        Check.Throws<InvalidDataException>(()=>Make(Swap(ring with {Attributes=ring.Attributes with {ChangeAbility=4}}),255));
        Check.Throws<InvalidDataException>(()=>Make(before,255,600000));
        var accepted=Make(before,255);
        Check.Equal(1u,Ring(accepted.Assets).Attributes.ChangeAbility);
        Check.Equal(300000L,accepted.Assets.Gold);
        LocalEquipmentCraftRules.ValidateTransition(account,before,account.Selected!,accepted.Assets,catalog,items);
        Commit(accepted.Assets);
        Check.Throws<InvalidDataException>(()=>Make(before,255));
        Check.Throws<InvalidDataException>(()=>Make(before,255,preview:paid));
        var master=Make(before,1);
        Check.Equal(0L,master.Assets.Gold);
        Check.Equal(4u,Ring(master.Assets).Attributes.ChangeAbility);
        Check.Equal(Ring(before).InstanceId,Ring(master.Assets).InstanceId);
        Check.True(!master.Assets.Items.Any(i=>i.Template.TemplateId==10319635));
        Commit(master.Assets);
        Check.Throws<InvalidDataException>(()=>Make(before,1));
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
        void Add(uint id,uint count,ushort slot)=>rows.Add(new(Guid.Empty,
            new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,10000,0,1,ushort.MaxValue,Hash),
            count,0,slot,new(0,0),[..new byte[119]],[]));
        Add(10319615,150,121);Add(10319615,20,122);Add(10319635,13,123);
        return rows;
    }

    private static async Task Native(bool light,bool move=false)
    {
        var f=await QuestCinematicTests.Fixture.Create(light?"black-crow-native-light":"black-crow-native");
        await f.Save(f.Account.Selected! with {Level=100});
        var rows=Set();
        if(light)
        {
            await f.Position(85,1,180,260);
            var material=rows.Single(i=>i.Slot==121);
            rows=[new(Guid.Empty,Catalog.Product(8121),1,0,9,new(111,42),[..new byte[119]],[]),
                material with {Template=material.Template with {TemplateId=10319636},Count=327}];
        }
        var seeded=LocalItemRules.WithItems(f.Assets,rows) with {Gold=light?1520000:320000};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {
            write.Commit();
            f.Account=write.ProposedAccount;
            f.Assets=write.ProposedAssets;
        }
        Guid ring=light?f.Assets.Items.Single(i=>i.Slot==9).InstanceId:f.Assets.Worn.Single(i=>i.Slot==21).InstanceId;
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var inner=new LocalEntryExecutor(f.Store,new LocalEntryTests.SyntheticTemplates());
            int n=0;
            int[] draws=[0,480000,880000,999999,479999,879999];
            await using var session=new GameSession(4,new LocalBlackCrowRemodelExecutor(f.Store,new Catalog(),
                new EquipmentCraftTests.Templates(),inner,()=>light?draws[n++%draws.Length]:0));
            await session.SubmitAsync(new LocalLoginCommand());
            await session.SubmitAsync(new LocalSelectCommand(0));
            await session.SubmitAsync(new LocalTownSyncCommand());
            await session.SubmitAsync(new LocalTownSyncCommand());
            var handlers=LocalBlackCrowRemodelModule.Routes().ToDictionary(r=>r.Key.Opcode,r=>r.Value);
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(raw,_)=>{
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            async Task Send(ushort op,ushort sequence,byte[] body,params ushort[] expected)
            {
                frames.Clear();
                var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,sequence,body);
                var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
                var result=await handlers[op].HandleAsync(packet,context,default);
                Check.True(frames.Select(p=>p.Opcode).SequenceEqual(expected),$"{result.Outcome}/{result.Detail}");
                Check.True(frames.All(p=>p.Sequence==sequence&&p.Class==(p.Opcode==op?1:0)));
            }
            if(light)
            {
                byte[] upgrade=[9,0,..BitConverter.GetBytes(8121u),0,0,0,1,..BitConverter.GetBytes(8221u),0];
                Check.Throws<ProtocolException>(()=>LocalBlackCrowRemodelModule.Read(1856,1,[..upgrade[..14],2]));
                await Send(1856,1,[..upgrade[..10],..BitConverter.GetBytes(8021u),0],1856);
                Check.Equal((byte)0,frames[0].Body[0]);
                n=0;
                await Send(1856,2,upgrade,14,1856);
                Check.Bytes([1,9,0,..BitConverter.GetBytes(8221u)],frames[1].Body);
                Check.Equal(8221u,BitConverter.ToUInt32(frames[0].Body,3+153+2));
                Check.Equal(0x030201u,BitConverter.ToUInt32(frames[0].Body,3+153+144));
                var converted=session.Snapshot.Get<LocalAssetsSnapshot>()!;
                Check.Equal(20000L,converted.Gold);
                Check.Equal(10u,converted.Items.Single(i=>i.Template.TemplateId==10319636).Count);
                Check.Equal(8221u,converted.Items.Single(i=>i.InstanceId==ring).Template.TemplateId);
                await Send(1856,2,upgrade,1856);
                Check.Equal((byte)0,frames[0].Body[0]);
                byte[] reroll=[0,9,0,..BitConverter.GetBytes(8221u),2,0,0,0];
                await Send(1854,3,reroll,14,1854);
                Check.Equal(0x020103u,BitConverter.ToUInt32(frames[0].Body,3+153+144));
                Check.Bytes([1,3,1,2,0,2,0,0,0],frames[1].Body);
                await Send(1855,4,reroll[1..7],1855);
                Check.Equal((byte)0,frames[0].Body[0]);
                f.Account=session.Snapshot.Get<LocalAccountSnapshot>()!;
                await f.Reconnect(Guid.NewGuid());
                var saved=f.Assets.Items.Single(i=>i.InstanceId==ring);
                Check.Equal(0L,f.Assets.Gold);
                Check.True(!f.Assets.Items.Any(i=>i.Template.TemplateId==10319636));
                Check.Equal(8221u,saved.Template.TemplateId);
                Check.Equal(0x020103u,saved.Attributes.ChangeAbility);
                Check.Equal((ushort)42,saved.Attributes.Durability);
                return;
            }
            byte[] request=[3,21,0,..BitConverter.GetBytes(8021u),..new byte[9]];
            await Send(1854,1,request,1854,14);
            Check.Bytes([1,1,0,0,0,0,0,0,0],frames[0].Body);
            var paid=session.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(300000L,paid.Gold);
            Check.Equal(5u,paid.Items.Single(i=>i.Template.TemplateId==10319615).Count);
            Check.Equal(0u,paid.Worn.Single(i=>i.InstanceId==ring).Attributes.ChangeAbility);
            await Send(1854,1,request,1854);
            Check.Equal((byte)0,frames[0].Body[0]);
            if(move)
            {
                var position=await session.SubmitAsync(new LocalPositionCommand(451,235,1));
                Check.Equal("PositionSaved",position.Status);
                Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision>paid.Revision);
                await Send(1855,2,[16,0,..BitConverter.GetBytes(8016u)],1855);
                Check.Equal((byte)0,frames[0].Body[0]);
            }
            await Send(1855,2,request[1..7],1855,14,2);
            Check.Bytes([1],frames[0].Body);
            Check.Equal(156,frames[1].Body.Length);
            Check.Equal(1u,BitConverter.ToUInt32(frames[1].Body,3+144));
            await Send(1855,3,request[1..7],1855);
            Check.Equal((byte)0,frames[0].Body[0]);
            f.Account=session.Snapshot.Get<LocalAccountSnapshot>()!;
            await f.Reconnect(Guid.NewGuid());
            Check.Equal(300000L,f.Assets.Gold);
            Check.Equal(5u,f.Assets.Items.Single(i=>i.Template.TemplateId==10319615).Count);
            Check.Equal(1u,f.Assets.Worn.Single(i=>i.InstanceId==ring).Attributes.ChangeAbility);
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),
            Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalEquipmentCraftCatalog(provider);
        foreach(uint id in new uint[]{101011025,100322713,100345240,100323033,100100795})
        {
            catalog.PrepareBlackCrow([id],id);
            var rule=catalog.BlackCrow(id)!;
            Check.Equal(new LocalBlackCrowFee(10319615,165,20000),rule.Normal);
            Check.Equal(new LocalBlackCrowFee(10319635,13,300000),rule.Master);
            Check.Equal((byte)1,rule.Roll(0));
            Check.Equal((byte)(id==101011025?48:24),rule.Roll(999999));
            byte max=rule.Maximum(1);
            Check.Equal((byte)(id==100323033?25:4),max);
            Check.Throws<InvalidDataException>(()=>rule.Maximum(max));
        }
        foreach(var (source,output) in new[]{(100051047u,100051066u),(100050952u,100051087u)})
        {
            catalog.PrepareLight(source,output);
            var recipe=catalog.Light(source)!;
            Check.Equal(source,recipe.Source.TemplateId);
            Check.Equal(output,recipe.Output.TemplateId);
            Check.Equal(new LocalBlackCrowFee(10319636,317,1500000),recipe.Fee);
            var rule=catalog.BlackCrow(output)!;
            Check.Equal("remodel",rule.Type);
            Check.True(rule.Keys.SequenceEqual(output==100051066?[119,120,121]:[527,528,529]));
            Check.Equal(new LocalBlackCrowFee(10319636,10,20000),rule.Normal);
            Check.Equal(0x030201u,rule.RollPacked(479999,480000,880000));
            Check.True(rule.Valid(0x010203)&&!rule.Valid(0x01020301)&&!rule.Valid(0x0200)&&!rule.Valid(0x646464));
            Check.Throws<InvalidDataException>(()=>rule.MaximumPacked(0x010203));
            Check.Throws<InvalidDataException>(()=>catalog.PrepareLight(source,output+1));
        }
        return Task.CompletedTask;
    }
}
