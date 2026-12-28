using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class LocalWeeklyPanelCatalog
{
    public static ImmutableArray<byte> Defaults(PvfResourceProvider provider)
    {
        var script=new GiftResourceScript(provider.ReadText("etc/adventurersystem/adventurersystem2018.etc",1048576));
        var slots=GiftResourceScript.Integers(script.Last("first weekly dungeon info config")).Select(n=>checked((byte)n)).ToImmutableArray();
        if(!LocalWeeklyPanel.Valid(slots))throw new InvalidDataException("冒险团默认周常栏无效。");
        return slots;
    }
}
