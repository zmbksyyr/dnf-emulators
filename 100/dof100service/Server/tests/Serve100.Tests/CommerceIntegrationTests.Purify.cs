using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static async Task PurifyTcp()
    {
        const uint gear=101040585,book=1183;
        const string equ="[equipment type]\n`[weapon]` 0\n",stk="[stackable type]\n`[etc]` 1\n";
        var catalog=LocalEquipmentCraftCatalog.Parse(new Dictionary<string,string>{
            ["etc/amplifyitem.etc"]="[purify material]\n1183 1\n[purify material]\n1183 1\n[purify only material]\n10314585 1\n",
            ["weapon.equ"]=equ,["purify.stk"]=stk},new Dictionary<string,IReadOnlyDictionary<long,string>>{
            ["equipment"]=new Dictionary<long,string>{{gear,"weapon.equ"}},
            ["stackable"]=new Dictionary<long,string>{{book,"purify.stk"}}});
        static string Digest(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        var items=new EquipmentCraftTests.Templates();
        var target=items.Get(EquipmentCraftTests.Weapon)! with {TemplateId=gear,ResourceHash=Digest(equ)};
        var material=items.Get(EquipmentCraftTests.Bead)! with {TemplateId=book,ResourceHash=Digest(stk)};
        var raw=new byte[119];raw[19]=0x80;
        string folder=await CraftSeed("purify",extra:[
            new(target,1,new(123456,45,AmplificationType:0x84,AmplificationValue:321){InitialAmplification=true},[..raw],[]),
            new(material,1,new(0,0))]);
        await using var fixture=await Fixture.Create(folder,items:items,craft:catalog);
        Task<LocalAssetsSnapshot> Read()=>fixture.Store.ReadAssetsAsync(fixture.Account,default);
        byte[] visible;
        using(var socket=await fixture.Open())
        {
            var initial=CraftBagRow((await Enter(socket)).Body,gear);
            Check.Bytes([0x80,0,0],initial[19..22]);
            var before=await Read();
            var source=CraftItem(before,gear);var cost=CraftItem(before,book);
            byte[] Request(uint equipment,uint id)=>new PacketWriter().U16(source.Slot).U32(equipment).U16(cost.Slot).U32(id).Bytes();
            foreach(var bad in new[]{Request(gear+1,book),Request(gear,book+1)})
            {
                await Send(socket,204,bad,1900);
                Check.Bytes([0,20,0],(await Expected(socket,1,204,1900)).Body);
                Check.True(LocalItemRules.SameAssets(before,await Read()));
            }
            catalog.PreparePurify(gear,10314585);
            Check.True(catalog.FindPurify(gear,10314585) is null);
            catalog.PreparePurify(gear,book);
            var command=new LocalEquipmentCraftCommand(1901,LocalEquipmentCraftMethod.Purify,0,source.Slot,gear,(short)cost.Slot){BookItemId=book};
            LocalEquipmentCraftPlan Plan(LocalItemAsset changed)=>LocalEquipmentCraftRules.Plan(fixture.Account,
                LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==changed.InstanceId?changed:x)),
                command,catalog,items,0);
            foreach(var item in new[]{source,cost})
            {
                Check.Throws<InvalidDataException>(()=>Plan(item with {Attributes=item.Attributes with {Locked=true}}));
                Check.Throws<InvalidDataException>(()=>Plan(item with {Attributes=item.Attributes with {NativeSortLocked=true}}));
                Check.Throws<InvalidDataException>(()=>Plan(item with {Attributes=item.Attributes with {ExpiresAt=1}}));
            }
            Check.Throws<InvalidDataException>(()=>Plan(source with
                {Attributes=source.Attributes with {AmplificationType=0x80,AmplificationValue=0,InitialAmplification=false}}));
            for(byte type=1;type<=4;type++)
            {
                var plan=Plan(source with {Attributes=source.Attributes with {AmplificationType=(byte)(128+type)}});
                var revealed=CraftItem(plan.Assets,gear);
                Check.Equal(type,revealed.Attributes.AmplificationType);
                Check.Equal((ushort)321,revealed.Attributes.AmplificationValue);
            }
            var request=Request(gear,book);
            var ack=new PacketWriter().U8(1).U16(cost.Slot).U32(0).U16(source.Slot).U8(4).U16(321).Bytes();
            await Send(socket,204,request,1901);
            Check.Bytes(ack,(await Expected(socket,1,204,1901)).Body);
            var delta=await CraftUpgradeProjection(socket,1901);
            visible=CraftDeltaRow(delta,gear);
            initial[19]=4;BinaryPrimitives.WriteUInt16LittleEndian(initial.AsSpan(20),321);
            Check.Bytes(initial,visible);
            Check.Equal(cost.Slot,BinaryPrimitives.ReadUInt16LittleEndian(CraftDeltaRow(delta,uint.MaxValue)));
            await Send(socket,204,request,1901);
            Check.Bytes(ack,(await Expected(socket,1,204,1901)).Body);
            Check.Bytes(delta,await CraftUpgradeProjection(socket,1901));
            var saved=await Read();
            Check.Equal(before.Revision+1,saved.Revision);Check.Equal(before.Gold,saved.Gold);
            Check.Equal(source.InstanceId,CraftItem(saved,gear).InstanceId);
            Check.True(LocalItemRules.All(saved).All(x=>x.Template.TemplateId!=book));
        }
        using var reconnect=await fixture.Open();
        Check.Bytes(visible,CraftBagRow((await Enter(reconnect)).Body,gear));
    }
}
