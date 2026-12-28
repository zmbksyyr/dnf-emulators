using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static async Task EquipmentProtectionTcp()
    {
        const uint weapon=EquipmentCraftTests.Weapon,material=EquipmentCraftTests.Material,guard=EquipmentCraftTests.Bead;
        foreach(byte method in new byte[]{0,1})
        foreach(bool automatic in new[]{false,true})
        {
            string folder=await CraftSeed($"protection-{method}-{automatic}",amplified:method==1,reinforcement:12);
            var items=new EquipmentCraftTests.Templates();
            var kind=method==0?LocalEquipmentTicketKind.ProtectReinforce:LocalEquipmentTicketKind.ProtectAmplify;
            var catalog=new EquipmentCraftTests.Catalog(38)
            {
                Tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty.Add(guard,
                    new(guard,kind,0,[],items.Get(guard)!.ResourceHash))
            };
            catalog.Cost=catalog.Cost with {FailureWeight=0,PenaltyType=3,
                DestroyRewards=ImmutableDictionary<uint,uint>.Empty.Add(EquipmentCraftTests.Reward,7)};
            await using var fixture=await Fixture.Create(folder,items:items,craft:catalog);
            using var socket=await fixture.Open();await Enter(socket);
            Task<LocalAssetsSnapshot> Read()=>fixture.Store.ReadAssetsAsync(fixture.Account,default);
            var before=await Read();
            var target=CraftItem(before,weapon);var voucher=CraftItem(before,guard);
            ushort source=CraftItem(before,material).Slot;
            var request=UpgradeRequest(before,method);
            if(!automatic)BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(10),voucher.Slot);

            // The successful attempt leaves the protection slot untouched.
            await Send(socket,80,request,1900);
            Check.Bytes(UpgradeAck(method,source,18,12,0,13,target.Slot),(await Expected(socket,1,80,1900)).Body);
            Check.Equal((byte)13,CraftDeltaRow(await CraftUpgradeProjection(socket,1900),weapon)[10]);
            var won=await Read();Check.True(LocalItemRules.Same(voucher,CraftItem(won,guard)));

            catalog.Cost=catalog.Cost with {FailureWeight=100000};
            string db=Path.Combine(folder,"commerce.db");
            Sql(db,"CREATE TRIGGER reject_protected BEFORE UPDATE OF attributes_json ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'protected rollback'); END");
            await Send(socket,80,request,1901);
            Check.Bytes([0,19,0],(await Expected(socket,1,80,1901)).Body);
            Sql(db,"DROP TRIGGER reject_protected");
            Check.True(LocalItemRules.SameAssets(won,await Read()));

            await Send(socket,80,request,1902);
            var ack=UpgradeAck(method,source,16,13,2,0,target.Slot);
            BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(19),voucher.Slot);
            BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(21),voucher.Count-1);
            Check.Bytes(ack,(await Expected(socket,1,80,1902)).Body);
            var delta=await CraftUpgradeProjection(socket,1902);
            Check.Equal((byte)0,CraftDeltaRow(delta,weapon)[10]);
            Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(CraftDeltaRow(delta,guard).AsSpan(6)));
            var saved=await Read();var kept=CraftItem(saved,weapon);
            Check.Equal(target.InstanceId,kept.InstanceId);
            Check.Equal(target.Attributes with {Reinforcement=0},kept.Attributes);
            Check.Equal(before.Revision+2,saved.Revision);Check.Equal(before.Gold-200,saved.Gold);
            Check.Equal(16u,CraftItem(saved,material).Count);Check.Equal(2u,CraftItem(saved,guard).Count);
            Check.True(LocalItemRules.All(saved).All(x=>x.Template.TemplateId!=EquipmentCraftTests.Reward));

            int quotes=catalog.QuoteCalls;
            await Send(socket,80,request,1902);
            Check.Bytes(ack,(await Expected(socket,1,80,1902)).Body);
            Check.Bytes(delta,await CraftUpgradeProjection(socket,1902));
            Check.Equal(quotes,catalog.QuoteCalls);Check.True(LocalItemRules.SameAssets(saved,await Read()));
            await CashCartBarrier(socket,1903);
        }
    }
}
