using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static class AvatarEmblemTests
{
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private sealed class Catalog:ILocalEmblemCatalog
    {
        public ImmutableArray<ushort> EquipmentSocketTypes(ushort wornSlot)=>wornSlot==14?[4,4]:[];
        public int EmblemColor(uint templateId)=>templateId switch
        {
            >=2500000 and <=2500004=>1,>=2510000 and <=2510004=>2,
            >=2520000 and <=2520004=>4,>=2530000 and <=2530004=>8,_=>0
        };
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Emblem 201/907/908 native packets reject padding and mismatched colors",Packets);
        yield return("Emblem 201/908/907 plans persist their socket blocks and roll back atomically",Storage);
    }
    private static LocalItemTemplate Equipment()=>new(700001,LocalItemKind.Equipment,9,64,14,1,45,1,ushort.MaxValue,Hash){WornSlotIsNative=true};
    private static LocalItemTemplate Emblem(uint id)=>new(id,LocalItemKind.Stackable,289,360,ushort.MaxValue,10,0,1,ushort.MaxValue,Hash);
    private static LocalItemTemplate SocketMaterial()=>new(LocalEquipmentSocketRules.MaterialTemplate,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,Hash);
    private static long Now=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private static LocalSpecialTemplate AvatarTemplate()=>SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar)
        with{InitialAvatarSocketCount=2,InitialAvatarSocketLayout=new(4,4)};
    private static async Task<QuestCinematicTests.Fixture> Create()
    {
        var f=await QuestCinematicTests.Fixture.Create("emblem");
        var template=AvatarTemplate();
        var avatar=new LocalSpecialAsset(Guid.Empty,template,1,0,new(1234567u,37),new byte[153].ToImmutableArray(),
            new LocalAvatarDetail(Guid.Empty,LocalSpecialAssetsRules.InitialAvatarSockets(template),ImmutableArray<byte>.Empty,0));
        await f.Save(f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay
            with{SpecialAssets=new LocalSpecialAssetsState([avatar])}});
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,
            new LocalAssetGrant(Equipment(),1,new(1234567u,45)),
            new LocalAssetGrant(SocketMaterial(),1,new(1234567u,0)),
            new LocalAssetGrant(Emblem(2520000),2,new(1234567u,0)),
            new LocalAssetGrant(Emblem(2500000),1,new(1234567u,0)));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        return f;
    }
    private static ushort Slot(QuestCinematicTests.Fixture f,uint template)=>LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==template).Slot;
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
        Check.Bytes([1,1,0x21,0x01,20,0,0,0],LocalEmblemPackets.Accepted([new(289,20)]));
        return Task.CompletedTask;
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
