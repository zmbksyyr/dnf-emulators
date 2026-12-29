using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;
namespace Serve100.Tests;
internal static class AvatarEmblemTests
{
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const uint EventDevice=490709680;
    private sealed class Catalog(byte rarity=2):ILocalEmblemCatalog
    {
        public string? SocketMaterialHash(uint templateId)=>templateId is LocalEquipmentSocketRules.MaterialTemplate or EventDevice?Hash:null;
        public (ushort WornSlot,byte Rarity,string Hash)? SocketEquipment(uint templateId)=>templateId==700001?((ushort)14,rarity,Hash):null;
        public ImmutableArray<ushort> EquipmentSocketTypes(ushort wornSlot)=>wornSlot==14?[4,4]:[];
        public int EmblemColor(uint templateId)=>templateId switch
        {
            >=2500000 and <=2500004=>1,>=2510000 and <=2510004=>2,
            >=2520000 and <=2520004=>4,>=2530000 and <=2530004=>8,2550018=>5,2550000=>15,_=>0
        };
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Emblem PVF multi-colour masks preserve platinum separation and fail closed on unknown fields",Masks);
        yield return("Emblem 908 event devices require an eligible source and target at planning and transaction recheck",SocketDevices);
        yield return("Emblem double-colour avatar and four-colour equipment commit once per native replay and survive cold login",Replays);
        yield return("Emblem C907 replaces only the selected occupied socket and reports committed native cores and remaining materials",NativeSequences);
        yield return("Emblem 201/907/908 native packets reject padding and mismatched colors",Packets);
        yield return("Emblem 201/908/907 plans persist their socket blocks and roll back atomically",Storage);
        yield return("Emblem C907 consumes one stack for two distinct equipment sockets and survives cold login",SharedEquipmentStack);
    }
    private static LocalItemTemplate Equipment()=>new(700001,LocalItemKind.Equipment,9,64,14,1,45,1,ushort.MaxValue,Hash){WornSlotIsNative=true};
    private static LocalItemTemplate Emblem(uint id)=>new(id,LocalItemKind.Stackable,289,360,ushort.MaxValue,10,0,1,ushort.MaxValue,Hash);
    private static LocalItemTemplate SocketMaterial()=>new(LocalEquipmentSocketRules.MaterialTemplate,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,Hash);
    private static long Now=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private static LocalSpecialTemplate AvatarTemplate()=>SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar)
        with{InitialAvatarSocketCount=2,InitialAvatarSocketLayout=new(4,4)};
    private static async Task<QuestCinematicTests.Fixture> Create(byte space=1,uint materialCount=1,uint device=LocalEquipmentSocketRules.MaterialTemplate)
    {
        var f=await QuestCinematicTests.Fixture.Create("emblem");
        var template=AvatarTemplate();
        var avatar=new LocalSpecialAsset(Guid.Empty,template,1,0,new(1234567u,37),new byte[153].ToImmutableArray(),
            new LocalAvatarDetail(Guid.Empty,LocalSpecialAssetsRules.InitialAvatarSockets(template),ImmutableArray<byte>.Empty,0));
        await f.Save(f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay
            with{SpecialAssets=new LocalSpecialAssetsState([avatar])}});
        if(space==3)
        {
            var selected=f.Account.Selected!;
            var worn=selected.Gameplay.SpecialAssets.Items.Single() with {Location=3};
            await f.Save(selected with {Gameplay=selected.Gameplay with {SpecialAssets=new([worn])}});
        }
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
            new LocalAssetGrant(Equipment(),1,new(1234567u,45)),
            new LocalAssetGrant(SocketMaterial() with {TemplateId=device},materialCount,new(1234567u,0)),
            new LocalAssetGrant(Emblem(2520000),2,new(1234567u,0)),
            new LocalAssetGrant(Emblem(2500000),1,new(1234567u,0)));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        return f;
    }
    private static ushort Slot(QuestCinematicTests.Fixture f,uint template)=>LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==template).Slot;
    private static async Task SocketDevices()
    {
        var f=await Create(materialCount:4,device:EventDevice);
        var catalog=new Catalog();
        var items=LocalItemRules.All(f.Assets).ToArray();
        var material=items.Single(x=>x.Template.TemplateId==EventDevice);
        var target=items.Single(x=>x.Template.TemplateId==700001);
        var request=new LocalEquipmentSocketCommand(908,target.Slot,13,material.Slot);
        var plan=LocalEquipmentSocketRules.Plan(f.Account,f.Assets,request,catalog,Now);
        Check.Equal(3u,LocalItemRules.All(plan.Assets).Single(x=>x.InstanceId==material.InstanceId).Count);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentSocketRules.Plan(f.Account,f.Assets,request,new Catalog(1),Now));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentSocketRules.Plan(f.Account,f.Assets,
            request with {MaterialSlot=Slot(f,2520000)},catalog,Now));
        foreach(var invalid in new[]{
            material with {Template=material.Template with {TemplateId=490709626}},
            material with {Template=material.Template with {ResourceHash=new string('B',64)}},
            material with {Template=material.Template with {UsableJobs=(ushort)(ushort.MaxValue^(1<<f.Account.Selected!.Job))}},
            material with {Attributes=material.Attributes with {Locked=true}},
            material with {Attributes=material.Attributes with {ExpiresAt=plan.UsedAt}},
            material with {Location=2},
            target with {Template=target.Template with {WornSlot=13}},
            target with {Template=target.Template with {ResourceHash=new string('B',64)}}})
        {
            var changed=LocalItemRules.WithItems(f.Assets,items.Select(row=>row.InstanceId==invalid.InstanceId?invalid:row));
            Check.Throws<InvalidDataException>(()=>LocalEquipmentSocketRules.ValidatePlan(f.Account,changed,plan));
        }
        var forged=plan with {Request=request with {MaterialSlot=Slot(f,2520000)}};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{
            using var write=await f.Store.PrepareEquipmentSocketAsync(f.Account,f.Assets,forged,default);});
        var saved=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.True(LocalItemRules.SameAssets(f.Assets,saved));
    }
    private static Task Packets()
    {
        var writer=new PacketWriter(24);writer.U8(3).U16(9).U32(401342329).U8(1).U16(289).U32(490185290).U8(0);
        var body=new byte[24];writer.Bytes().CopyTo(body,0);
        var decoded=LocalEmblemPackets.ReadAvatar(body);
        Check.Equal((byte)3,decoded.Space);Check.Equal((ushort)9,decoded.Target);Check.Equal(401342329u,decoded.Reference);
        Check.Equal(new LocalEmblemRowView(289,490185290,0),decoded.Rows.Single());
        body[23]=1;Check.Throws<ProtocolException>(()=>LocalEmblemPackets.ReadAvatar(body));
        body[23]=0;body[0]=2;Check.Throws<ProtocolException>(()=>LocalEmblemPackets.ReadAvatar(body));
        Check.Bytes([0,19,0],LocalEmblemPackets.Rejected());
        var ack=LocalEmblemPackets.Accepted([new(290,3),new(289,1)]);
        Check.Bytes([1,2,0x21,0x01,1,0,0,0,0x22,0x01,3,0,0,0],ack);
        var socketWriter=new PacketWriter(16);socketWriter.U16(9).U32(700001).U16(289);
        var socketBody=new byte[16];socketWriter.Bytes().CopyTo(socketBody,0);
        Check.Equal((ushort)289,LocalEmblemPackets.ReadSocket(socketBody).Material);
        Check.Bytes([1,9,0,0x21,0x01],LocalEmblemPackets.AcceptedSocket(9,289));
        Check.Equal((ushort)9,LocalEmblemPackets.ReadSocket([..socketBody,..new byte[7]]).Target);
        Check.Throws<ProtocolException>(()=>LocalEmblemPackets.ReadSocket([..socketBody,..new byte[8]]));
        return Task.CompletedTask;
    }
    private static Task Masks()
    {
        static int Mask(string fields)=>LocalEmblemSocketCatalog.TargetMask(new GiftResourceScript("[avatar emblem target type]\n"+fields+"\n"));
        int ac=Mask("`[A socket]` `[C socket]`"),bd=Mask("`[B socket]`\n[avatar emblem target type]\n`[D socket]`");
        Check.Equal(5,ac);Check.Equal(10,bd);Check.Equal(4,Mask("`[C socket]` `[C socket]`"));
        Check.Equal(15,Mask("`[A socket]` `[B socket]` `[C socket]` `[D socket]`"));
        Check.Equal(0,Mask("`[A socket]` `[X socket]`"));Check.Equal(0,Mask(""));
        foreach(ushort type in new ushort[]{1,2,4,8})
        {
            Check.Equal(type is 1 or 4,LocalEmblemRules.Matches(type,ac));
            Check.Equal(type is 2 or 8,LocalEmblemRules.Matches(type,bd));
            Check.True(LocalEmblemRules.Matches(type,Mask("`[M socket]`")));
            Check.True(!LocalEmblemRules.Matches(type,16));
        }
        Check.True(!LocalEmblemRules.Matches(16,Mask("`[M socket]`")));
        Check.True(LocalEmblemRules.Matches(16,Mask("`[S socket]`")));
        Check.True(!LocalEmblemRules.Matches(0,15)&&!LocalEmblemRules.Matches(4,0));
        return Task.CompletedTask;
    }
    private sealed class Seed(QuestCinematicTests.Fixture f):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>ValueTask.FromResult(new CommandEffect("Seed",new LocalAssetsOutcome(LocalAssetsStatus.Projected,
                f.Account,f.Assets,Apply:true,ApplyAccount:true)));
    }
    private static Task Replays()=>VerifySequence(1,1);
    private static async Task NativeSequences()
    {
        bool enabled=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            await VerifySequence(1,1);
            await VerifySequence(3,4,EventDevice);
        }
        finally{NativeGameCodec.Enabled=enabled;}
    }
    private static async Task VerifySequence(byte space,uint materialCount,uint device=LocalEquipmentSocketRules.MaterialTemplate)
    {
        var f=await Create(space,materialCount,device);var catalog=new Catalog();
        var initial=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Emblem(2550018),2,new(0,0)),
            new LocalAssetGrant(Emblem(2550000),2,new(0,0)));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,initial,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await using var owner=new GameSession(8,new LocalEmblemExecutor(f.Store,catalog,
            new LocalEquipmentSocketExecutor(f.Store,catalog,new LocalEquipmentEmblemExecutor(f.Store,catalog,new Seed(f)))));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new LocalAssetsReadCommand());
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(bytes,_)=>
        {
            frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var handlers=LocalEmblemModule.Routes().Concat(LocalAvatarDrillModule.Routes((_,_)=>throw new InvalidOperationException()))
            .Concat(LocalEmblemCompoundModule.Routes(_=>throw new InvalidOperationException())).ToDictionary(p=>p.Key.Opcode,p=>p.Value);
        async Task<string> Send(ushort op,byte[] body)
        {
            frames.Clear();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,op,body);
            var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
            return (await handlers[op].HandleAsync(packet,context,default)).Outcome;
        }
        ushort dual=Slot(f,2550018),all=Slot(f,2550000),equipment=Slot(f,700001),material=Slot(f,device);
        void VerifyFrames(ushort op)
        {
            ushort first=op==201&&space==1?(ushort)13:(ushort)14;
            Check.True(frames.Select(p=>p.Opcode).SequenceEqual(op==908?new ushort[]{14,908,14}:new ushort[]{first,op}));
            Check.True(frames.All(p=>p.Sequence==op));
            Check.True(frames[0].Class==0&&frames[1].Class==1);
            var target=frames[0].Body;
            if(op==201)
            {
                Check.Equal(space,target[0]);
                int start=(space==1?5:3)+ItemCore.Width+4;
                foreach(int offset in new[]{2,8})
                    Check.Equal(2550018,BinaryPrimitives.ReadInt32LittleEndian(target.AsSpan(start+offset)));
                return;
            }
            Check.Equal(3+ItemCore.Width,target.Length);
            Check.Bytes(new PacketWriter().U8(0).U16(1).U16(equipment).U32(700001).Bytes(),target[..9]);
            Check.Equal((byte)2,target[63]);
            Check.Equal(op==908?-1:2550000,BinaryPrimitives.ReadInt32LittleEndian(target.AsSpan(64)));
            if(op!=908)return;
            Check.Equal((byte)0,frames[2].Class);
            var spent=frames[2].Body;
            Check.Equal(3+ItemCore.Width,spent.Length);
            Check.Bytes(new PacketWriter().U8(0).U16(1).U16(material)
                .U32(materialCount==1?uint.MaxValue:device).U32(materialCount-1).Bytes(),spent[..13]);
            if(materialCount==1)Check.True(spent.Skip(9).All(b=>b==0));
        }
        async Task Apply(ushort op,byte[] body,ushort source,string prefix)
        {
            Check.Equal(prefix+"Used",await Send(op,body));
            VerifyFrames(op);
            Check.Bytes(op==908?new PacketWriter().U8(1).U16(equipment).U16(source).Bytes()
                :LocalEmblemPackets.Accepted([new(source,0)]),frames[1].Body);
            var revision=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision;
            Check.Equal(prefix+"Replay",await Send(op,body));
            VerifyFrames(op);
            Check.Bytes(LocalEmblemPackets.Rejected(),frames[1].Body);
            Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        }
        foreach(ushort op in handlers.Keys)
        {
            Check.True((await Send(op,[])).EndsWith("Rejected",StringComparison.Ordinal));
            Check.Equal(op,frames.Single().Opcode);Check.Equal((byte)0,frames[0].Body[0]);
        }
        Check.Equal(f.Assets.Revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        Check.Throws<InvalidDataException>(()=>LocalEmblemRules.Plan(f.Account,f.Assets,
            new(201,space,0,11,[new(dual,12,0),new(dual,12,0)]),catalog,Now));
        var shortStack=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets)
            .Select(x=>x.Template.TemplateId==2550000?x with {Count=1}:x));
        Check.Throws<InvalidDataException>(()=>LocalEmblemRules.Plan(f.Account,shortStack,
            new(201,space,0,11,[new(all,12,0),new(all,12,1)]),catalog,Now));
        await Apply(201,new PacketWriter().U8(space).U16(0).U32(11).U8(2).U16(dual).U32(12).U8(0).U16(dual).U32(12).U8(1).Bytes(),dual,"LocalEmblem");
        await Apply(908,new PacketWriter().U16(equipment).U32(13).U16(material).Bytes(),material,"LocalEquipmentSocket");
        await Apply(907,new PacketWriter().U16(equipment).U32(13).U8(2).U16(all).U32(14).U8(0).U16(all).U32(14).U8(1).Bytes(),all,"LocalEquipmentEmblem");
        ushort replacement=Slot(f,2520000);
        var mixed=new PacketWriter().U16(equipment).U32(13).U8(2).U16(replacement).U32(15).U8(1)
            .U16(Slot(f,2500000)).U32(16).U8(0).Bytes();
        var revision=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision;
        Check.Equal("LocalEquipmentEmblemRejected",await Send(907,mixed));
        Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        var more=new PacketWriter().U16(equipment).U32(13).U8(1).U16(replacement).U32(15).U8(1).Bytes();
        Check.Equal("LocalEquipmentEmblemUsed",await Send(907,more));
        VerifyFrames(907);
        Check.Equal(2520000,BinaryPrimitives.ReadInt32LittleEndian(frames[0].Body.AsSpan(68)));
        Check.Bytes(LocalEmblemPackets.Accepted([new(replacement,1)]),frames[1].Body);
        Check.Equal("LocalEquipmentEmblemReplay",await Send(907,more));
        var same=new PacketWriter().U16(equipment).U32(13).U8(1).U16(replacement).U32(17).U8(1).Bytes();
        Check.Equal("LocalEquipmentEmblemRejected",await Send(907,same));
        await f.Reconnect(Guid.NewGuid());
        var sockets=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Location==space&&x.Slot==0).Avatar!.Sockets;
        foreach(int at in new[]{2,8})Check.Equal(2550018,BinaryPrimitives.ReadInt32LittleEndian(sockets.AsSpan(at,4)));
        var saved=LocalItemRules.All(f.Assets).ToList();
        var raw=saved.Single(x=>x.Template.TemplateId==700001).Raw119;
        Check.Equal(2550000,BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(61,4)));
        Check.Equal(2520000,BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(65,4)));
        Check.True(saved.All(x=>x.Template.TemplateId is not (2550018 or 2550000)));
        Check.Equal(materialCount-1,saved.SingleOrDefault(x=>x.Template.TemplateId==device)?.Count??0);
        Check.Equal(1u,saved.Single(x=>x.Template.TemplateId==2520000).Count);
    }
    private static async Task SharedEquipmentStack()
    {
        var f=await Create();var catalog=new Catalog();
        ushort equipment=Slot(f,700001),source=Slot(f,2520000);
        var open=LocalEquipmentSocketRules.Plan(f.Account,f.Assets,
            new(908,equipment,700001,Slot(f,LocalEquipmentSocketRules.MaterialTemplate)),catalog,Now);
        using(var write=await f.Store.PrepareEquipmentSocketAsync(f.Account,f.Assets,open,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var request=new LocalEquipmentEmblemCommand(907,equipment,700001,[new(source,2520000,0),new(source,2520000,1)]);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentEmblemRules.Plan(f.Account,f.Assets,
            request with {Rows=[request.Rows[0],request.Rows[0]]},catalog,Now));
        var shortStack=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets)
            .Select(x=>x.Template.TemplateId==2520000?x with {Count=1}:x));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentEmblemRules.Plan(f.Account,shortStack,request,catalog,Now));
        var plan=LocalEquipmentEmblemRules.Plan(f.Account,f.Assets,request,catalog,Now);
        Check.Equal(new LocalEmblemRemaining(source,0),plan.Remaining.Single());
        using(var write=await f.Store.PrepareEquipmentEmblemAsync(f.Account,f.Assets,plan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await f.Reconnect(Guid.NewGuid());
        var items=LocalItemRules.All(f.Assets).ToList();
        Check.True(items.All(x=>x.Template.TemplateId!=2520000));
        var raw=items.Single(x=>x.Template.TemplateId==700001).Raw119;
        foreach(int offset in new[]{61,65})Check.Equal(2520000,BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset,4)));
    }
    private static async Task Storage()
    {
        var f=await Create();var catalog=new Catalog();
        ushort equipment=Slot(f,700001),material=Slot(f,LocalEquipmentSocketRules.MaterialTemplate),cSlot=Slot(f,2520000),aSlot=Slot(f,2500000);
        // 201 embeds one C emblem into the avatar's native C socket.
        var avatarPlan=LocalEmblemRules.Plan(f.Account,f.Assets,
            new LocalEmblemCommand(201,1,0,490185290,[new LocalEmblemSlot(cSlot,490185290,0)]),catalog,Now);
        LocalEmblemRules.ValidatePlan(f.Account,f.Assets,avatarPlan);
        Check.Equal(new LocalEmblemRemaining(cSlot,1),avatarPlan.Remaining.Single());
        var sockets=avatarPlan.Character.Gameplay.SpecialAssets.Items.Single(x=>x.Location==1&&x.Slot==0).Avatar!.Sockets;
        Check.Equal((ushort)4,BinaryPrimitives.ReadUInt16LittleEndian(sockets.AsSpan(0,2)));
        Check.Equal(2520000,BinaryPrimitives.ReadInt32LittleEndian(sockets.AsSpan(2,4)));
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(sockets.AsSpan(8,4)));
        Check.Throws<InvalidDataException>(()=>LocalEmblemRules.Plan(f.Account,f.Assets,
            new LocalEmblemCommand(201,1,0,490185290,[new LocalEmblemSlot(aSlot,490185290,0)]),catalog,Now));
        // The native client may feed one stack into several sockets in one request.
        var sharedStack=LocalEmblemRules.Plan(f.Account,f.Assets,
            new LocalEmblemCommand(201,1,0,490185290,[new LocalEmblemSlot(cSlot,490185290,0),new LocalEmblemSlot(cSlot,490185290,1)]),catalog,Now);
        Check.Equal(new LocalEmblemRemaining(cSlot,0),sharedStack.Remaining.Single());
        Check.Equal(2520000,BinaryPrimitives.ReadInt32LittleEndian(
            sharedStack.Character.Gameplay.SpecialAssets.Items.Single(x=>x.Location==1&&x.Slot==0).Avatar!.Sockets.AsSpan(8,4)));
        using(var write=await f.Store.PrepareAvatarEmblemAsync(f.Account,f.Assets,avatarPlan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==2520000).Count);
        Check.Equal(2520000,BinaryPrimitives.ReadInt32LittleEndian(
            f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Location==1&&x.Slot==0).Avatar!.Sockets.AsSpan(2,4)));
        // 908 opens the two native coat sockets, then 907 embeds the remaining C emblem.
        var openPlan=LocalEquipmentSocketRules.Plan(f.Account,f.Assets,
            new LocalEquipmentSocketCommand(908,equipment,700001,material),catalog,Now);
        LocalEquipmentSocketRules.ValidatePlan(f.Account,f.Assets,openPlan);
        f.Sql("CREATE TRIGGER reject_emblem BEFORE UPDATE ON local_item_assets BEGIN SELECT RAISE(ABORT,'emblem rollback'); END");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{
            using var write=await f.Store.PrepareEquipmentSocketAsync(f.Account,f.Assets,openPlan,default);write.Commit();});
        f.Sql("DROP TRIGGER reject_emblem");
        Check.Equal(0,LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==700001).Raw119[60]);
        using(var write=await f.Store.PrepareEquipmentSocketAsync(f.Account,f.Assets,openPlan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var opened=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==700001);
        Check.Equal((byte)2,opened.Raw119[60]);
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(opened.Raw119.AsSpan(61,4)));
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(opened.Raw119.AsSpan(65,4)));
        Check.True(LocalItemRules.All(f.Assets).All(x=>x.Template.TemplateId!=LocalEquipmentSocketRules.MaterialTemplate));
        var embedPlan=LocalEquipmentEmblemRules.Plan(f.Account,f.Assets,
            new LocalEquipmentEmblemCommand(907,opened.Slot,700001,[new LocalEmblemSlot(cSlot,490185290,0)]),catalog,Now);
        LocalEquipmentEmblemRules.ValidatePlan(f.Account,f.Assets,embedPlan);
        Check.Equal(new LocalEmblemRemaining(cSlot,0),embedPlan.Remaining.Single());
        Check.Throws<InvalidDataException>(()=>LocalEquipmentEmblemRules.Plan(f.Account,f.Assets,
            new LocalEquipmentEmblemCommand(907,opened.Slot,700001,[new LocalEmblemSlot(aSlot,2500000,0)]),catalog,Now));
        using(var write=await f.Store.PrepareEquipmentEmblemAsync(f.Account,f.Assets,embedPlan,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        var embedded=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==700001);
        Check.Equal(2520000,BinaryPrimitives.ReadInt32LittleEndian(embedded.Raw119.AsSpan(61,4)));
        Check.True(LocalItemRules.All(f.Assets).All(x=>x.Template.TemplateId!=2520000));
    }
}
