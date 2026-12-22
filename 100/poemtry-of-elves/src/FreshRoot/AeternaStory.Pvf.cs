#nullable enable
using System.Linq;

namespace FreshRoot;

// CN100 chn_aeterna.twn, chn_ilrustrea_{2..54}.wdm and
// enterablespecialchannel.etc, [ilrustrea] 8751.
// Only the shared prerequisites. A gate is not a spawned encounter
// and must not itself debit an expedition pass or ordinary dungeon fees.
internal static class AeternaStory
{
    internal const uint Town = 47;
    internal const uint Unlock = 8751;
    internal static bool Open(CharRow? row,uint area) =>
        area <= 54 && row is { Level: >= 100 } &&
        QuestCatalog.EffectiveCompleted(row).Contains(Unlock);
}
