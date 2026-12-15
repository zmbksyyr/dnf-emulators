using Serve100.Host;

namespace Serve100.Tests;

internal static class GmWebServiceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM web equipment types use canonical frontend codes",EquipmentTypes);
    }

    private static Task EquipmentTypes()
    {
        Check.Equal("weapon",GmWebService.EquipmentType("equipment/weapon/sword/sword.equ"));
        Check.Equal("coat",GmWebService.EquipmentType("equipment/character/common/jacket/cloth/sht_ragcloth.equ"));
        Check.Equal("pants",GmWebService.EquipmentType("equipment/character/common/pants/foo.equ"));
        Check.Equal("shoes",GmWebService.EquipmentType("equipment/character/common/shoes/foo.equ"));
        Check.Equal("shoulder",GmWebService.EquipmentType("equipment/character/common/shoulder/foo.equ"));
        Check.Equal("waist",GmWebService.EquipmentType("equipment/character/common/belt/foo.equ"));
        Check.Equal("magic stone",GmWebService.EquipmentType("equipment/character/common/magicstone/foo.equ"));
        Check.Equal("hat avatar",GmWebService.EquipmentType("equipment/character/common/avatar/cap/foo.equ"));
        Check.Equal("aurora avatar",GmWebService.EquipmentType("equipment/character/common/avatar/aura/foo.equ"));
        Check.Equal("title name",GmWebService.EquipmentType("equipment/character/common/title/foo.equ"));
        Check.Equal("creature",GmWebService.EquipmentType("equipment/creature/faras.equ"));
        return Task.CompletedTask;
    }
}
