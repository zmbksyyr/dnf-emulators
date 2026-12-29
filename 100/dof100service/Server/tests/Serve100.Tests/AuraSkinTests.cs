using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;
namespace Serve100.Tests;

internal static class AuraSkinTests
{
    private const string Resource="""
        [name]
        `光环幻化栏扩展券`
        [grade]
        1
        [rarity]
        2
        [usable job]
        `[all]`
        [/usable job]
        [attach type]
        `[account]`
        [minimum level]
        1
        [weight]
        0
        [stackable type]
        `[material]` 0
        [stack limit]
        1
        [need material]
        490705400 3
        [/need material]
        [daily purchase limit]
        `account` 1
        """;
    private sealed class Catalog:ILocalAuraSkinCatalog
    {public LocalItemTemplate? Source {get;set;}=LocalAuraSkinCatalog.Parse(Resource,new('A',64));}
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Aura skin857 independent vectors exact ticket qualification and native mask preserving equipment quests",Rules);
        yield return("Aura native type9 appearance slot11 preserves full instances swap and cold restore",AppearanceMoves);
        yield return("Aura skin857 atomic ticket and permanent flag rollback forgery stale owner repeat and cold restore",Storage);
        yield return("Aura skin857 TCP unlock preserves equipped avatar pet artifact and immediate pet replacement",Tcp);
        yield return("Aura skin857 no ticket native sentinel rejects without mutation or disconnect",NoTicketTcp);
        yield return("Aura skin857 uncertain commit retires owner and restores only actual saved facts",Unknown);
        yield return("Pet skin action source accepts complete event category and rejects unknown malformed metadata",PetMetadata);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual PVF490700411 retains native material source and complete acquisition requirements",Actual);
        yield return("Actual PVF seven aura action127 coupons enforce town and room, source, lifetime, TCP and cold restore",ActualAuraCoupons);
        yield return("Actual PVF three pet skin tickets use507 and857 preserve legacy GM sources debit once and cold restore",ActualPets);
    }
    private static Task PetMetadata()
    {
        string resource=Resource.Replace("\r","").Replace("[weight]\n0\n","").Replace("`[material]` 0","`[etc]` 1")+
            "\n[action type]\n`[open creature skin slot]`\n[/action type]\n[use action packet]\n0\n[item category]\n`event`\n[/item category]\n";
        var item=LocalPvfGiftItemTemplates.Parse(490022060,false,resource,new('C',64));
        Check.Equal((uint)490022060,item.TemplateId);Check.Equal((ushort)65,item.FirstBagSlot);

        return Task.CompletedTask;
    }
    private sealed class UnexpectedPetUse:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>throw new InvalidOperationException("Pet skin request escaped its handler");
    }
    private sealed class SkinTown(bool room):ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>room;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private static async Task ActualAuraCoupons()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF evidence is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalAuraSkinCatalog(provider);catalog.Prepare();
        Check.Throws<InvalidDataException>(()=>catalog.PrepareAura(490700411));
        Check.Throws<InvalidDataException>(()=>catalog.PrepareAura(490020769));
        var(f,_)=await Create();
        var town=new SkinTown(false);var room=new SkinTown(true);
        var now=DateTimeOffset.UtcNow;
        foreach(uint id in new uint[]{10157209,10157992,490707530,490003364,490013268,10314593,490021588})
        {
            catalog.PrepareAura(id);
            var coupon=catalog.AuraSource(id)!;
            Check.Equal(id,coupon.Template.TemplateId);
            Check.Equal(id is 490707530 or 490003364 or 490021588,coupon.AllowRoom);
            Check.Equal(id is 10157992 or 490013268?2592000u:0u,coupon.Template.RelativeLifetimeSeconds);
            Check.Equal(id is 490707530 or 10314593 or 490021588,coupon.Template.ResourceExpiration==int.MaxValue);
            var pending=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(coupon.Template,2,now));
            using var prepared=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,pending,default);
            var assets=prepared.ProposedAssets;
            var source=LocalItemRules.All(assets).First(row=>row.Template.TemplateId==id);
            var request=new LocalAuraSkinCommand(1,source.Slot,11,127);
            LocalAuraSkinPlan Unlock(LocalAuraSkinCommand use,SkinTown place,long? at=null)
                =>LocalAuraSkinRules.Plan(prepared.ProposedAccount,assets,use,catalog,at??now.ToUnixTimeSeconds(),place);
            var plan=Unlock(request,town);
            LocalAuraSkinRules.ValidatePlan(prepared.ProposedAccount,assets,plan);
            Check.True(plan.Character.Gameplay.AuraSkinUnlocked&&!plan.Character.Gameplay.PetSkinUnlocked);
            Check.Equal(1L,LocalItemRules.All(plan.Assets).Where(x=>x.Template.TemplateId==id).Sum(x=>(long)x.Count));
            Check.Throws<InvalidDataException>(()=>Unlock(request with {Action=0},town));
            Check.Throws<InvalidDataException>(()=>Unlock(request with {Source=121},town));
            Check.Throws<InvalidDataException>(()=>Unlock(request with {Action=230,Target=33},town));
            if(coupon.AllowRoom)Check.True(Unlock(request,room).Character.Gameplay.AuraSkinUnlocked);
            else Check.Throws<InvalidDataException>(()=>Unlock(request,room));
            if(source.Attributes.ExpiresAt is {} expiry)Check.Throws<InvalidDataException>(()=>Unlock(request,town,expiry));
        }
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(catalog.AuraSource(490003364)!.Template,2,now));
        using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;}
        var special=await SeedWorn(f);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAuraSkinExecutor(f.Store,catalog,new FoundationExecutor(),towns:room)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("AuraBoot"));
        var routes=LocalAuraSkinModule.Routes(catalog.Prepare,catalog.PreparePet).Append(new KeyValuePair<RouteKey,IFrameHandler>(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,507),new UnexpectedPetUse()));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},
            new RouteRegistry(LocalAuraSkinModule.SkinUseRoutes(routes,catalog.PreparePet,catalog.PrepareAura)),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        Check.Equal((ushort)3,f.Assets.Items.Single(row=>row.Template.TemplateId==490003364).Slot);
        byte[] body=Convert.FromHexString("030000000000007F0000000000000000000000");
        string before=f.Facts();
        foreach(int index in new[]{2,3,11,15})
        {
            var wrong=body.ToArray();wrong[index]=1;
            await LocalEntryTests.Send(socket,507,wrong,75);
            Check.Bytes(LocalQuestTicketPackets.Rejected(LocalQuestTicketPackets.Read(wrong)),(await LocalEntryTests.ReadExpected(socket,1,507,75)).Body);
        }
        Check.Equal(before,f.Facts());
        await LocalEntryTests.Send(socket,507,body,76);
        Check.Bytes(Convert.FromHexString("010300007F000000"),(await LocalEntryTests.ReadExpected(socket,1,507,76)).Body);
        CheckUnlockActor((await LocalEntryTests.ReadExpected(socket,0,2,76)).Body,8,special);
        await LocalEntryTests.ReadExpected(socket,0,13,76);
        await ReadUnlockProjection(socket,76,special,false);
        string committed=f.Facts();await LocalEntryTests.Send(socket,507,body,76);
        Check.Bytes(Convert.FromHexString("0000000300007F000000"),(await LocalEntryTests.ReadExpected(socket,1,507,76)).Body);
        Check.Equal(committed,f.Facts());
        await f.Reconnect(Guid.NewGuid());
        Check.True(f.Account.Selected!.Gameplay.AuraSkinUnlocked&&!f.Account.Selected.Gameplay.PetSkinUnlocked);
        Check.Equal(1u,f.Assets.Items.Single(row=>row.Template.TemplateId==490003364).Count);
        Check.Equal(2,f.Assets.Items.Count(row=>row.Template.TemplateId==490700411));
    }
    private static async Task ActualPets()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF evidence is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        foreach(var entry in new[]{(Id:490020769u,Path:"stackable/490020001/chn_490020769.stk"),
            (Id:490022060u,Path:"stackable/490022001/chn_490022060.stk"),(Id:490703887u,Path:"stackable/cash/chn_490703887.stk")})
        foreach(ushort opcode in new ushort[]{507,857})
        {
            var catalog=new LocalAuraSkinCatalog(provider);catalog.PreparePet(entry.Id);
            Check.True(catalog.Source is null);
            foreach(uint other in new uint[]{490020769,490022060,490703887}.Where(id=>id!=entry.Id))Check.True(catalog.PetSource(other) is null);
            var template=catalog.PetSource(entry.Id)!;Check.True(template is not null);
            string definition=provider.ReadText(entry.Path,1024*1024);
            // Recreate the previous GM fallback without changing the original hash or stored creation facts.
            var legacy=LocalPvfItemTemplates.ParseGm(entry.Id,false,definition+"\n[unknown acquisition field]\n0\n",template!.ResourceHash)!;
            Check.True(LocalItemRules.SameBoxSourceTemplate(legacy,template),"legacy GM source must remain usable");
            var(f,_)=await Create();
            var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(legacy,2,DateTimeOffset.UtcNow));
            var source=LocalItemRules.All(granted).First(row=>row.Template.TemplateId==entry.Id);
            if(opcode==507){granted=LocalItemRules.WithItems(granted,LocalItemRules.All(granted).Select(row=>row.InstanceId==source.InstanceId?row with {Slot=3}:row));source=source with {Slot=3};}
            using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
            {save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;}
            var special=await SeedWorn(f);
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalAuraSkinExecutor(f.Store,catalog,new LocalSpecialAssetsExecutor(f.Store,new FoundationExecutor()))));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("AuraBoot"));
            var routes=LocalAuraSkinModule.Routes(catalog.Prepare,catalog.PreparePet).Append(new KeyValuePair<RouteKey,IFrameHandler>(
                new(TransportKind.Game,PacketDirection.ClientToServer,1,507),new UnexpectedPetUse())).Append(new KeyValuePair<RouteKey,IFrameHandler>(
                new(TransportKind.Game,PacketDirection.ClientToServer,1,19),new UnexpectedPetUse()));
            await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalSpecialAssetsModule.Routes(LocalAuraSkinModule.SkinUseRoutes(routes,catalog.PreparePet,catalog.PrepareAura))),new MemorySink(),NullLogger.Instance,()=>owner);
            await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
            using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
            var dto=new LocalQuestTicketDto(source.Slot,0,0,230,0,0);
            byte[] body=opcode==507?new PacketWriter(19).U16(source.Slot).U8(0).U32(0).U32(230).U32(0).U32(0).Bytes():new PacketWriter(4).U16(source.Slot).U16(33).Bytes();
            await LocalEntryTests.Send(socket,opcode,body,77);
            if(opcode==507)Check.Bytes(LocalQuestTicketPackets.Accepted(dto),(await LocalEntryTests.ReadExpected(socket,1,507,77)).Body);
            CheckUnlockActor((await LocalEntryTests.ReadExpected(socket,0,2,77)).Body,32,special);
            if(opcode==857)Check.Bytes(LocalAuraSkinPackets.Accepted(33),(await LocalEntryTests.ReadExpected(socket,1,857,77)).Body);
            await LocalEntryTests.ReadExpected(socket,0,13,77);
            await ReadUnlockProjection(socket,77,special,true);
            f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.True(f.Account.Selected!.Gameplay.PetSkinUnlocked);Check.True(!f.Account.Selected.Gameplay.AuraSkinUnlocked);
            Check.Equal((uint)1,LocalItemRules.All(f.Assets).Where(row=>row.Template.TemplateId==entry.Id).Aggregate(0u,(sum,row)=>sum+row.Count));
            Check.True(LocalSpecialAssetsRules.SameState(special,f.Account.Selected.Gameplay.SpecialAssets));
            string committed=f.Facts();await LocalEntryTests.Send(socket,opcode,body,77);
            Check.Bytes(opcode==507?LocalQuestTicketPackets.Rejected(dto):LocalAuraSkinPackets.Rejected(33),(await LocalEntryTests.ReadExpected(socket,1,opcode,77)).Body);
            Check.Equal(committed,f.Facts());await ReplacePet(socket,owner,78,special);
            await f.Reconnect(Guid.NewGuid());Check.True(f.Account.Selected!.Gameplay.PetSkinUnlocked);
            Check.Equal(201u,f.Account.Selected.Gameplay.SpecialAssets.Items.Single(r=>r.Location==3&&r.Slot==26).Template.TemplateId);
            Check.Equal((byte)32,(byte)(LocalEntryModule.View(f.Account.Selected).EquipmentSlotMask&32));
        }
    }
    private static async Task<LocalSpecialAssetsState> SeedWorn(QuestCinematicTests.Fixture f)
    {
        LocalSpecialAssetGrant Pet(uint id)=>new(SpecialAssetsTests.Template(LocalSpecialItemKind.Pet,id:id),new(0,0),
            new byte[153].ToImmutableArray(),Pet:new(Guid.Empty,0,"PET",1,0,100,0,0,0,0,0));
        var profile=LocalSpecialAssetsRules.PlanGrant(f.Account.Selected!.Gameplay,[Pet(200),Pet(201),
            new(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,id:100),new(1234567,37),new byte[153].ToImmutableArray(),Avatar:new(Guid.Empty,[],[],0)),
            new(SpecialAssetsTests.Template(LocalSpecialItemKind.PetArtifact,id:300),new(7654321,31),new byte[153].ToImmutableArray(),Artifact:new(Guid.Empty,27))]);
        using(var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected with {Gameplay=profile},f.Assets,default))
        {save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;}
        foreach(var pair in new[]{(Id:200u,Slot:(ushort)26),(Id:100u,Slot:(ushort)0),(Id:300u,Slot:(ushort)27)})
        {
            var row=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(r=>r.Template.TemplateId==pair.Id);
            var move=new LocalAssetMove(1,row.Location,row.Slot,pair.Id,1,3,pair.Slot,0,0,uint.MaxValue,0,0);
            var changed=LocalSpecialMoveRules.Plan(f.Account,f.Account.Selected.Gameplay,move).Next;
            using var save=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected with {Gameplay=changed},f.Assets,default);
            save.Commit();f.Account=save.ProposedAccount;f.Assets=save.ProposedAssets;
        }
        return f.Account.Selected!.Gameplay.SpecialAssets;
    }
    private static void CheckUnlockActor(byte[] body,byte mask,LocalSpecialAssetsState before)
    {
        Check.Equal(mask,(byte)(body[127]&mask));Check.Equal((byte)3,body[128]);
        // Independent native slot26 vector: template, original serial, permanent -1 lifetime.
        var pet=before.Items.Single(r=>r.Location==3&&r.Slot==26);byte[] row=new byte[60];row[0]=26;
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(1),200);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(5),pet.Pet!.NativeSerial);
        BinaryPrimitives.WriteInt32LittleEndian(row.AsSpan(24),-1);
        Check.True(body.AsSpan().IndexOf(row)>=129,"Unlock actor must recreate the existing equipped pet, not clear all slots");
    }
    private static async Task ReadUnlockProjection(Socket socket,ushort sequence,LocalSpecialAssetsState before,bool skin,bool clearDefaultNames=false)
    {
        await LocalEntryTests.ReadExpected(socket,0,13,sequence); // avatar bag
        var bag=(await LocalEntryTests.ReadExpected(socket,0,13,sequence)).Body;
        Check.Equal((byte)7,bag[0]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(1)));
        Check.Equal(201u,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(5)));
        var creatures=(await LocalEntryTests.ReadExpected(socket,0,105,sequence)).Body;Check.Equal((byte)2,creatures[0]);
        if(clearDefaultNames)
        {
            var reader=new PacketReader(creatures);Check.Equal((byte)2,reader.U8());
            for(int i=0;i<2;i++){reader.Raw(5);Check.Equal((byte)0,reader.U8());reader.Raw(5);Check.Equal(0,reader.Block(29).Length);reader.U8();}
            reader.End();
        }
        await LocalEntryTests.ReadExpected(socket,0,14,sequence); // artifacts
        var worn=(await LocalEntryTests.ReadExpected(socket,0,14,sequence)).Body;
        Check.Equal((ushort)(skin?2:1),BinaryPrimitives.ReadUInt16LittleEndian(worn.AsSpan(1)));
        Check.Equal((ushort)26,BinaryPrimitives.ReadUInt16LittleEndian(worn.AsSpan(3)));
        Check.Equal(200u,BinaryPrimitives.ReadUInt32LittleEndian(worn.AsSpan(5)));
        Check.Equal(before.Items.Single(r=>r.Location==3&&r.Slot==26).Pet!.NativeSerial,BinaryPrimitives.ReadUInt32LittleEndian(worn.AsSpan(9)));
        if(skin){Check.Equal((ushort)33,BinaryPrimitives.ReadUInt16LittleEndian(worn.AsSpan(122)));Check.Equal(uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(worn.AsSpan(124)));}
        await LocalEntryTests.ReadExpected(socket,0,14,sequence); // avatars
        var town=(await LocalEntryTests.ReadExpected(socket,0,2,sequence)).Body;
        Check.Equal((byte)0,town[0]);Check.True(town.AsSpan().IndexOf(Convert.FromHexString("C80000000300000050455401"))>=0);
    }
    private static async Task ReplacePet(Socket socket,GameSession owner,ushort sequence,LocalSpecialAssetsState before)
    {
        var replacement=before.Items.Single(r=>r.Template.TemplateId==201);
        var request=new PacketWriter().U8(7).U16(replacement.Slot).U32(201).U32(1).U8(3).U16(26).U32(200).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
        await LocalEntryTests.Send(socket,19,request,sequence);
        Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(socket,1,19,sequence)).Body[0]);
        foreach(ushort op in new ushort[]{13,2,13,14,14,105,2})await LocalEntryTests.ReadExpected(socket,0,op,sequence);
        var after=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets;
        foreach(var row in before.Items)
        {
            var expected=row.Template.TemplateId==200?row with {Location=7,Slot=replacement.Slot}:row.Template.TemplateId==201?row with {Location=3,Slot=26}:row;
            Check.True(LocalSpecialAssetsRules.Same(expected,after.Items.Single(r=>r.InstanceId==row.InstanceId)));
        }
    }
    private static LocalAuraSkinCommand Request(ushort source=121)=>new(857,source,11);
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create(bool grantTicket=true)
    {
        var f=await QuestCinematicTests.Fixture.Create("aura-skin");var c=new Catalog();
        if(!grantTicket)return(f,c);
        var assets=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(c.Source!,2,DateTimeOffset.UtcNow));
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,assets,default);
        write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;return(f,c);
    }
    private static LocalAuraSkinPlan Plan(QuestCinematicTests.Fixture f,Catalog c,ushort slot=121)
        =>LocalAuraSkinRules.Plan(f.Account,f.Assets,Request(slot),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    private static async Task Rules()
    {
        Check.Equal(((ushort)121,(ushort)11),LocalAuraSkinPackets.Read(Convert.FromHexString("79000B00")));
        Check.Equal((ushort.MaxValue,(ushort)11),LocalAuraSkinPackets.Read(Convert.FromHexString("FFFF0B00")));
        Check.Equal((ushort.MaxValue,(ushort)33),LocalAuraSkinPackets.Read(Convert.FromHexString("FFFF2100")));
        Check.Bytes(Convert.FromHexString("010B00"),LocalAuraSkinPackets.Accepted(11));
        Check.Bytes(Convert.FromHexString("0000000B00"),LocalAuraSkinPackets.Rejected(11));
        Check.Bytes(Convert.FromHexString("0001000B00"),LocalAuraSkinPackets.Rejected(11,true));
        Check.Bytes(Convert.FromHexString("0001002100"),LocalAuraSkinPackets.Rejected(33,true));
        foreach(var b in new byte[][]{[],[121,0,11],[121,0,11,0,0],[0,0,11,0],[121,0,12,0],[255,255,12,0]})
            Check.Throws<ProtocolException>(()=>LocalAuraSkinPackets.Read(b));
        foreach(ushort slot in new ushort[]{3,8,121,176})Check.Equal(slot,LocalAuraSkinPackets.Read([(byte)slot,(byte)(slot>>8),11,0]).Source);
        Check.Throws<InvalidDataException>(()=>LocalAuraSkinCatalog.Parse(Resource.Replace("[material]","[etc]"),new('A',64)));
        var(f,c)=await Create();Check.Equal(2,f.Assets.Items.Length);Check.Equal((ushort)121,f.Assets.Items.Min(x=>x.Slot));
        var plan=Plan(f,c);Check.True(plan.Character.Gameplay.AuraSkinUnlocked);Check.Equal(1,plan.Assets.Items.Length);
        Check.Equal(f.Assets.Items.Single(x=>x.Slot==122).InstanceId,plan.Assets.Items.Single().InstanceId);
        foreach(byte mask in new byte[]{0,1,2,3,16,19})
        {
            var quests=LocalQuestState.Empty;
            foreach(var pair in new[]{(Bit:1,Quest:(ushort)649),(Bit:2,Quest:(ushort)650),(Bit:16,Quest:(ushort)2636)})
                if((mask&pair.Bit)!=0)quests=quests with {Cleared=quests.Cleared.Add(pair.Quest,1)};
            var character=plan.Character with {Gameplay=plan.Character.Gameplay with {Quests=quests}};
            var view=LocalEntryModule.View(character);Check.Equal((byte)(mask|8),view.EquipmentSlotMask);
            Check.Equal((byte)(mask|8),LocalEntryPackets.Mode1(view)[127]);Check.Equal((byte)(mask|8),LocalEntryPackets.Mode3(view)[119]);
        }
        var aura=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar) with {Template=SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,9)};
        var closed=f.Account.Selected!.Gameplay with {SpecialAssets=f.Account.Selected.Gameplay.SpecialAssets with {Items=[aura]}};
        var move=new LocalAssetMove(19,1,0,100,1,3,11,0,0,uint.MaxValue,0,0);
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(f.Account,closed,move));
        var opened=closed with {AuraSkinUnlocked=true};var worn=LocalSpecialMoveRules.Plan(f.Account,opened,move).Next;
        Check.Equal(aura.InstanceId,worn.SpecialAssets.Items.Single().InstanceId);Check.Equal((byte)3,worn.SpecialAssets.Items.Single().Location);
        // The merged level entitlement must not bypass the independent aura unlock.
        var overlevel=aura with {Template=aura.Template with {MinimumLevel=checked((byte)(f.Account.Selected!.Level+10))}};
        var premium=f.Account with {Premium=new(DateTimeOffset.UtcNow.ToUnixTimeSeconds()+3600)};
        var higherClosed=closed with {SpecialAssets=closed.SpecialAssets with {Items=[overlevel]}};
        var higherOpened=higherClosed with {AuraSkinUnlocked=true};
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(premium,higherClosed,move));
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(f.Account,higherOpened,move));
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(premium,higherOpened,move,allowPremium:false));
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(premium with {Premium=new(1)},higherOpened,move));
        Check.Equal(overlevel.InstanceId,LocalSpecialMoveRules.Plan(premium,higherOpened,move).Next.SpecialAssets.Items.Single().InstanceId);
        var original=c.Source!;c.Source=original with {ResourceHash=new('B',64)};
        c.Source=original;
        foreach(var source in new[]{f.Assets.Items[0] with {Attributes=f.Assets.Items[0].Attributes with {Locked=true}},
            f.Assets.Items[0] with {Attributes=f.Assets.Items[0].Attributes with {ExpiresAt=1}}})
        {
            var assets=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(x=>x.InstanceId==source.InstanceId?source:x));
            Check.Throws<InvalidDataException>(()=>LocalAuraSkinRules.Plan(f.Account,assets,Request(source.Slot),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        }
        Check.Throws<InvalidDataException>(()=>LocalAuraSkinRules.Plan(f.Account,f.Assets,Request() with {Target=33},c,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
    }
    private static async Task AppearanceMoves()
    {
        var(f,c)=await Create();var unlock=Plan(f,c);
        using(var saved=await f.Store.PrepareAuraSkinAsync(f.Account,f.Assets,unlock,default))
        {saved.Commit();f.Account=saved.ProposedAccount;f.Assets=saved.ProposedAssets;}
        var template=LocalPvfSpecialTemplates.Parse(401590137,"[equipment type]\n`[aurora avatar]`\n[usable job]\n`[all]`\n",new('A',64));
        Check.Equal((ushort)9,template.WornSlot);
        var grant=new LocalSpecialAssetGrant(template,new(1234567,45),new byte[153].ToImmutableArray(),new(Guid.Empty,[],[],0));
        var seed=LocalSpecialAssetsRules.PlanGrant(f.Account.Selected!.Gameplay,[grant,grant,grant]);
        using(var saved=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected with {Gameplay=seed},f.Assets,default))
        {saved.Commit();f.Account=saved.ProposedAccount;f.Assets=saved.ProposedAssets;}
        var originals=f.Account.Selected!.Gameplay.SpecialAssets.Items.OrderBy(r=>r.Slot).ToArray();
        var stats=f.Account.Selected.Stats;
        LocalAssetMove Move(byte from,ushort slot,uint id,byte to,ushort dest,uint other=0)=>new(19,from,slot,id,1,to,dest,other,0,uint.MaxValue,0,0);
        async Task Apply(LocalAssetMove request)
        {
            var next=LocalSpecialMoveRules.Plan(f.Account,f.Account.Selected!.Gameplay,request).Next;
            using var saved=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected with {Gameplay=next},f.Assets,default);
            saved.Commit();f.Account=saved.ProposedAccount;f.Assets=saved.ProposedAssets;
        }
        await Apply(Move(1,0,template.TemplateId,3,9));
        await Apply(Move(1,1,template.TemplateId,3,11));
        await f.Reconnect(Guid.NewGuid());
        var profile=f.Account.Selected!.Gameplay;
        Check.True(LocalSpecialAssetsRules.Same(originals[0] with {Location=3,Slot=9},profile.SpecialAssets.Items.Single(r=>r.Slot==9&&r.Location==3)));
        Check.True(LocalSpecialAssetsRules.Same(originals[1] with {Location=3,Slot=11},profile.SpecialAssets.Items.Single(r=>r.Slot==11&&r.Location==3)));
        Check.True(stats.Values.OrderBy(x=>x.Key).SequenceEqual(f.Account.Selected.Stats.Values.OrderBy(x=>x.Key)));
        var view=LocalEntryModule.View(f.Account.Selected);
        Check.Equal(1,view.Worn.Count(r=>r.Slot==9));Check.Equal(1,view.Worn.Count(r=>r.Slot==11));
        Check.True(LocalEntryPackets.Mode1(view).Length>0);Check.True(LocalEntryPackets.Mode3(view).Length>0);
        Check.True(LocalSpecialAssetsModule.BuildProjection(f.Account.Selected,f.Assets).Last().Body.Length>0);
        foreach(ushort wrongType in new ushort[]{0,8,10})
        {
            var wrong=originals[2] with {Template=template with {WornSlot=wrongType}};
            var invalid=profile with {SpecialAssets=profile.SpecialAssets with {Items=profile.SpecialAssets.Items.Select(r=>r.InstanceId==wrong.InstanceId?wrong:r).ToImmutableArray()}};
            Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(f.Account,invalid,Move(1,2,template.TemplateId,3,11,template.TemplateId)));
            Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.Validate(new([wrong with {Location=3,Slot=11}])));
        }
        foreach(var attributes in new[]{originals[2].Attributes with {Locked=true},originals[2].Attributes with {ExpiresAt=1}})
        {
            var bad=profile with {SpecialAssets=profile.SpecialAssets with {Items=profile.SpecialAssets.Items.Select(r=>r.InstanceId==originals[2].InstanceId?r with {Attributes=attributes}:r).ToImmutableArray()}};
            Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(f.Account,bad,Move(1,2,template.TemplateId,3,11,template.TemplateId)));
        }
        await Apply(Move(1,2,template.TemplateId,3,11,template.TemplateId));
        Check.True(LocalSpecialAssetsRules.Same(originals[2] with {Location=3,Slot=11},f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(r=>r.Location==3&&r.Slot==11)));
        Check.True(LocalSpecialAssetsRules.Same(originals[1] with {Slot=2},f.Account.Selected.Gameplay.SpecialAssets.Items.Single(r=>r.Location==1&&r.Slot==2)));
        await Apply(Move(3,11,template.TemplateId,1,ushort.MaxValue));
        await f.Reconnect(Guid.NewGuid());
        Check.True(f.Account.Selected!.Gameplay.SpecialAssets.Items.All(r=>r.Location!=3||r.Slot!=11));
        Check.True(LocalSpecialAssetsRules.Same(originals[2] with {Slot=0},f.Account.Selected.Gameplay.SpecialAssets.Items.Single(r=>r.InstanceId==originals[2].InstanceId)));
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();var plan=Plan(f,c);string before=f.Facts();
        using(await f.Store.PrepareAuraSkinAsync(f.Account,f.Assets,plan,default)){}Check.Equal(before,f.Facts());
        f.Sql("CREATE TRIGGER fail_aura BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'aura rollback'); END;");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var ignored=await f.Store.PrepareAuraSkinAsync(f.Account,f.Assets,plan,default);});}
        finally{f.Sql("DROP TRIGGER fail_aura;");}Check.Equal(before,f.Facts());
        using(var cts=new CancellationTokenSource())
        {cts.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>{using var ignored=await f.Store.PrepareAuraSkinAsync(f.Account,f.Assets,plan,cts.Token);});}
        Check.Equal(before,f.Facts());
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,plan.Character,plan.Assets,default);});
        var forged=plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.Store.PrepareAuraSkinAsync(f.Account,f.Assets,forged,default);});
        var oldAccount=f.Account;var oldAssets=f.Assets;await f.Reconnect(Guid.NewGuid());
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var ignored=await f.Store.PrepareAuraSkinAsync(oldAccount,oldAssets,plan,default);});
        plan=Plan(f,c);
        using(var saved=await f.Store.PrepareAuraSkinAsync(f.Account,f.Assets,plan,default))
        {saved.Commit();f.Account=saved.ProposedAccount;f.Assets=saved.ProposedAssets;}
        await f.Reconnect(Guid.NewGuid());Check.True(f.Account.Selected!.Gameplay.AuraSkinUnlocked);Check.Equal(1,f.Assets.Items.Length);
        Check.Equal((byte)8,(byte)(LocalEntryModule.View(f.Account.Selected).EquipmentSlotMask&8));
        string committed=f.Facts();Check.Throws<InvalidDataException>(()=>Plan(f,c,122));Check.Equal(committed,f.Facts());
        var reset=f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with {AuraSkinUnlocked=false}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var ignored=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,reset,f.Assets,default);});
    }
    private sealed record Boot(QuestCinematicTests.Fixture F):IModuleOutcome
    {public string Status=>"AuraBoot";public ImmutableArray<IModuleState> StateChanges=>[F.Account,F.Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        =>command is ObserveFrameCommand {Name:"AuraBoot"}?ValueTask.FromResult(new CommandEffect("AuraBoot",new Boot(f))):inner.ExecuteAsync(command,context,token);}
    private sealed class UnlockPetNames:ILocalPetNameCatalog
    {public string? DefaultName(uint id,string hash)=>id is 200 or 201?"PET":null;}
    private static async Task Tcp()
    {
        var(f,c)=await Create();var special=await SeedWorn(f);using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAuraSkinExecutor(f.Store,c,new LocalSpecialAssetsExecutor(f.Store,new FoundationExecutor()))));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("AuraBoot"));
        var routes=LocalAuraSkinModule.Routes(()=>{}).Append(new KeyValuePair<RouteKey,IFrameHandler>(new(TransportKind.Game,PacketDirection.ClientToServer,1,19),new UnexpectedPetUse()));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalSpecialAssetsModule.Routes(routes)),new MemorySink(),NullLogger.Instance,()=>owner,petNames:new UnlockPetNames());
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        string before=f.Facts();await LocalEntryTests.Send(socket,857,Convert.FromHexString("FFFF0B00"),856);
        Check.Bytes(Convert.FromHexString("0001000B00"),(await LocalEntryTests.ReadExpected(socket,1,857,856)).Body);
        Check.Equal(before,f.Facts()); // A valid unlock must still work on this same connection.
        await LocalEntryTests.Send(socket,857,Convert.FromHexString("79000B00"),857);
        CheckUnlockActor((await LocalEntryTests.ReadExpected(socket,0,2,857)).Body,8,special);
        Check.Bytes(Convert.FromHexString("010B00"),(await LocalEntryTests.ReadExpected(socket,1,857,857)).Body);
        await LocalEntryTests.ReadExpected(socket,0,13,857);
        await ReadUnlockProjection(socket,857,special,false,true);
        Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.AuraSkinUnlocked);
        Check.Equal(1,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Length);
        Check.True(LocalSpecialAssetsRules.SameState(special,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets));
        string committed=f.Facts();await LocalEntryTests.Send(socket,857,Convert.FromHexString("79000B00"),857);
        Check.Bytes(Convert.FromHexString("0000000B00"),(await LocalEntryTests.ReadExpected(socket,1,857,857)).Body);Check.Equal(committed,f.Facts());
        await ReplacePet(socket,owner,858,special);
    }
    private static async Task NoTicketTcp()
    {
        var(f,c)=await Create(false);var special=await SeedWorn(f);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAuraSkinExecutor(f.Store,c,new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("AuraBoot"));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry(LocalAuraSkinModule.Routes(()=>{},_=>{})),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync();using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        string before=f.Facts();ushort sequence=80;
        foreach(var body in new[]{"FFFF0B00","FFFF0B00","FFFF2100","79000B00"})
        {
            await LocalEntryTests.Send(socket,857,Convert.FromHexString(body),sequence);
            string expected=body switch {"FFFF2100"=>"0001002100","FFFF0B00"=>"0001000B00",_=>"0000000B00"};
            Check.Bytes(Convert.FromHexString(expected),(await LocalEntryTests.ReadExpected(socket,1,857,sequence++)).Body);
            Check.Equal(before,f.Facts());Check.True(owner.Snapshot.Active);
            var profile=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay;
            Check.True(!profile.AuraSkinUnlocked&&!profile.PetSkinUnlocked);
            Check.True(LocalSpecialAssetsRules.SameState(special,profile.SpecialAssets));
        }
    }
    private static async Task Unknown()
    {
        foreach(var fault in new[]{PotionTests.Fault.Before,PotionTests.Fault.After})
        {
            var(f,c)=await Create();var store=new PotionTests.FaultStore(f.Store){Next=fault};
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalAuraSkinExecutor(store,c,new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("AuraBoot"));
            Exception? error=null;try{await owner.SubmitAsync(Request());}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(store.Cause,error));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(store.Cause,owner.UncertainCommit!.Cause));
            Check.True(!owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.AuraSkinUnlocked);
            Check.Equal(1,store.Calls);await f.Reconnect(Guid.NewGuid());bool committed=fault==PotionTests.Fault.After;
            Check.Equal(committed,f.Account.Selected!.Gameplay.AuraSkinUnlocked);Check.Equal(committed?1:2,f.Assets.Items.Length);
        }
    }
    private static Task Actual()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF evidence is required");
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var c=new LocalAuraSkinCatalog(provider);c.Prepare();Check.True(c.Source is {TemplateId:490700411,FirstBagSlot:121,LastBagSlot:176,StackLimit:1});
        var templates=new LocalPvfSpecialTemplates(provider);templates.Prepare([401590137,401590070]);
        var actual=templates.Get(401590137)??throw new InvalidDataException("Actual aura template is absent");
        Check.Equal(LocalSpecialItemKind.Avatar,actual.Kind);Check.Equal((ushort)9,actual.WornSlot);
        Check.True(LocalSpecialAssetsRules.FitsWornSlot(actual,9));Check.True(LocalSpecialAssetsRules.FitsWornSlot(actual,11));
        Check.True(!LocalSpecialAssetsRules.FitsWornSlot(actual,10));
        Check.True(templates.Get(401590070) is {Kind:LocalSpecialItemKind.Avatar,WornSlot:9});
        return Task.CompletedTask;
    }
}
