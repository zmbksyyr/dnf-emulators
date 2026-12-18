using Serve100.Protocol;

namespace Serve100.Host;

public static partial class LocalSpecialAssetsModule
{
    // 3060 145343 #1517..1524 and #1623..1630 use the same order in both directions.
    // Replace list7 and match serials before publishing the final worn actor. The other
    // N14 rows in that sample are unrelated slots 34..36, not pet artifacts 27..29.
    private static List<(ushort Opcode,byte[] Body)> NativePetNotices(RouteContext context,LocalCharacterView actor,
        (ushort Opcode,byte[] Body)[] projection)=>
        [projection[1],projection[2],projection[4],(2,LocalActorProjection.Mode0(context,actor)),
            (2,LocalActorProjection.Mode1(context,actor,true)),(1330,[1,1,..new byte[14]])];
}
