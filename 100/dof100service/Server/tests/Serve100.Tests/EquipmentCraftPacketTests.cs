using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EquipmentCraftPacketTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Equipment craft native80 430 272 593 complete request boundaries",Requests);
        yield return("Equipment craft independent success rejection and destruction tails",Responses);
    }
    private static Task Requests()
    {
        // Independent synthetic bytes, grounded in native sender widths; not a captured game operation.
        const string upgrade="01030900785634120B00FFFF02000000B2E20100FFFF";
        Check.Equal(new LocalEquipmentUpgradeRequest(1,3,9,0x12345678,11,-1,"测",1,-1),
            LocalEquipmentCraftPackets.ReadUpgrade(Convert.FromHexString(upgrade)));
        Check.Equal(new LocalEquipmentForgeRequest(3,12,0x12345678,11,"测",0),
            LocalEquipmentCraftPackets.ReadForge(Convert.FromHexString("030C00785634120B0002000000B2E200")));
        Check.Equal(new LocalEquipmentBeadRequest(0,65,3,12,259),LocalEquipmentCraftPackets.ReadBead(Convert.FromHexString("004100030C0003010000")));
        Check.Equal(new LocalEquipmentBeadRequest(0,65,0,9,-1),LocalEquipmentCraftPackets.ReadBead(Convert.FromHexString("004100000900FFFFFFFF")));
        Check.Equal(new LocalEquipmentExpertEnchantRequest(17,10015129,2,0,9,0,233),
            LocalEquipmentCraftPackets.ReadExpertEnchant(Convert.FromHexString("110099D198000200090000E900")));
        foreach(var parser in new Func<byte[],object>[]
        {
            b=>LocalEquipmentCraftPackets.ReadUpgrade(b),b=>LocalEquipmentCraftPackets.ReadForge(b),
            b=>LocalEquipmentCraftPackets.ReadBead(b),b=>LocalEquipmentCraftPackets.ReadExpertEnchant(b)
        })Check.Throws<ProtocolException>(()=>parser([]));
        foreach(string hex in new[]{upgrade[..^2],upgrade+"00",upgrade[..24]+"FFFFFFFF"+upgrade[32..],
            upgrade[..32]+"0000"+upgrade[36..],upgrade[..32]+"81FF"+upgrade[36..]})
            Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadUpgrade(Convert.FromHexString(hex)));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadForge(Convert.FromHexString("030C00785634120B00000000000000")));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadBead(new byte[16]));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadExpertEnchant(new byte[16]));
        return Task.CompletedTask;
    }
    private static Task Responses()
    {
        var result=new LocalEquipmentUpgradeView(1,3,12,11,500,-1,0,7,0,8);
        Check.Bytes(Convert.FromHexString("01010B00F4010000FFFF00070008030C00FFFFFFFF000000000000"),LocalEquipmentCraftPackets.Upgraded(result));
        Check.Bytes(Convert.FromHexString("01010B00F4010000FFFF00070300030C00FFFF010A007856341202000000FFFF000000000000"),
            LocalEquipmentCraftPackets.Upgraded(result with {ResultCode=3,NewLevel=0,Rewards=[new(10,0x12345678,2)]}));
        Check.Bytes(Convert.FromHexString("010B00F4010000070008030C00"),LocalEquipmentCraftPackets.Forged(3,12,11,500,7,true,8));
        Check.Bytes(Convert.FromHexString("010B00F4010000070107030C00"),LocalEquipmentCraftPackets.Forged(3,12,11,500,7,false,7));
        Check.Bytes(Convert.FromHexString("01030C00"),LocalEquipmentCraftPackets.BeadSucceeded(3,12));
        Check.Bytes(Convert.FromHexString("01012B03000000F90000000900000003000000"),LocalEquipmentCraftPackets.ExpertEnchanted(true,811,0,249,9,3));
        Check.Bytes(Convert.FromHexString("01002B03000000F90000000900000003000000"),LocalEquipmentCraftPackets.ExpertEnchanted(false,811,0,249,9,3));
        Check.Bytes(Convert.FromHexString("001300"),LocalEquipmentCraftPackets.Rejected());
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.Upgraded(result with {Rewards=[new(10,1,1)]}));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.Upgraded(result with {ResultCode=3,Rewards=[new(-1,1,1)]}));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.Forged(3,12,11,500,7,false,8));
        return Task.CompletedTask;
    }
}
