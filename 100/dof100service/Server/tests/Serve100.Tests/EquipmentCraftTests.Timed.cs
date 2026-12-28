using System.Buffers.Binary;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class EquipmentCraftTests
{
    private static async Task TimedCraft()
    {
        var f=await Seed("timed");var templates=new Templates();var catalog=new Catalog();
        static LocalItemAsset Timed(LocalItemAsset row,int expiry)
        {
            var raw=row.Raw119.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),expiry);
            return row with {Template=row.Template with {PvfGiftItem=true,RelativeLifetimeSeconds=86400},
                Attributes=row.Attributes with {ExpiresAt=expiry},Raw119=[..raw]};
        }
        int deadline=checked((int)DateTimeOffset.UtcNow.AddHours(2).ToUnixTimeSeconds());
        var live=Replace(f.Assets,Material,row=>Timed(row,deadline));
        foreach(var method in new[]{LocalEquipmentCraftMethod.Reinforce,LocalEquipmentCraftMethod.Amplify,
            LocalEquipmentCraftMethod.Forge,LocalEquipmentCraftMethod.Enchant})
        {
            var before=Replace(live,Weapon,row=>Timed(LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with
            {
                Durability=0,AmplificationType=method==LocalEquipmentCraftMethod.Amplify?(byte)2:(byte)0,
                MagicSeal=new(new(74,21,25),null,null,8,150,Hash)
            }),deadline));
            LocalAssetsRules.Validate(before,f.Account);
            var command=Command(before,method);
            LocalEquipmentCraftPlan Run(LocalAssetsSnapshot basis)=>LocalEquipmentCraftRules.Plan(f.Account,basis,command,catalog,templates,99999);
            var plan=Run(before);
            var target=Item(plan.Assets,Weapon);
            Check.True(plan.Result.Succeeded);
            await AssertTarget(Item(before,Weapon),target);
            Check.Equal(Item(before,Weapon).Attributes.MagicSeal,target.Attributes.MagicSeal);
            Check.Equal((long?)deadline,target.Attributes.ExpiresAt);
            Check.Equal(deadline,BinaryPrimitives.ReadInt32LittleEndian(target.Raw119.AsSpan(56,4)));
            LocalItemRules.Validate(target,plan.Assets);
            Check.Throws<InvalidDataException>(()=>Run(Replace(before,Weapon,row=>Timed(row,1))));
            if(method!=LocalEquipmentCraftMethod.Enchant)
                Check.Throws<InvalidDataException>(()=>Run(Replace(before,Material,row=>Timed(row,1))));
        }
    }
}
