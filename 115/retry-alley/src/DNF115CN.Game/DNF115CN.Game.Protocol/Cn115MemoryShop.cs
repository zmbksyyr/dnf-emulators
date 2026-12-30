#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115CreatedItemExchange
{
    // [SERVER_POLICY] The local archive uses the existing one-gold convention, not a PVF
    // price. Quotas are local to this shelf, never advertised as native shop limits.
    public SqliteSkinStore? MemorySkins { private get; init; }
    public SqliteRosterBackgroundStore? MemoryBackgrounds { private get; init; }
    private enum MemoryScope { Character, Account, Background, Package, Potion, TicketBox, TicketChoice, Material, SupplyBox, CommonLot, LegacyChoice, ArchiveToken, JobLot, StyleMaterial, FixedPackage, ArchiveBooster, ArchiveSelection, RecipeLot, BlueprintLot, FestivalFormula, FestivalSupply }
    private sealed record MemoryTicket(string Path, MemoryScope Scope, uint Grant, uint QuotaItem, uint Units = 1, int Page = 0,
        (uint Item, uint Count)[]? Contents = null);
    private static readonly Dictionary<uint, MemoryTicket> MemoryTickets = new()
    {
        // [SERVER_POLICY] One earned gold per monthly lot. Quantities cover one purchase of
        // each listed recipe; actual exchange prices still come from [need material].
        [10087830] = new("stackable/10087001/10087830.stk", MemoryScope.RecipeLot, 0, 10087830, 5, Page: 34),
        [10090088] = new("stackable/10090001/10090088.stk", MemoryScope.RecipeLot, 0, 10090088, 330, Page: 34),
        // [SERVER_POLICY] Only these unpriced, fixed-content secondary packages join the shelf.
        // The shelf awards the sealed item only; C510 still consumes it and delivers its PVF contents.
        [10005246] = new("stackable/event/chn_event_2015_returnhero/chn_cera_box_10005246.stk", MemoryScope.FixedPackage, 0, 10005246, Page: 21, Contents: [(2681917, 1800)]),
        [10007703] = new("stackable/cash/chn_20150326_blind_purchase/chn_2015_blindbox_1day_10007703.stk", MemoryScope.FixedPackage, 0, 10007703, Page: 21, Contents: [(3330, 100)]),
        [10007704] = new("stackable/cash/chn_20150326_blind_purchase/chn_2015_blindbox_2day_10007704.stk", MemoryScope.FixedPackage, 0, 10007704, Page: 21, Contents: [(28, 1)]),
        [10007705] = new("stackable/cash/chn_20150326_blind_purchase/chn_2015_blindbox_3day_10007705.stk", MemoryScope.FixedPackage, 0, 10007705, Page: 21, Contents: [(10007367, 11)]),
        [10007707] = new("stackable/cash/chn_20150326_blind_purchase/chn_2015_blindbox_5day_10007707.stk", MemoryScope.FixedPackage, 0, 10007707, Page: 21, Contents: [(2681593, 1)]),
        [10007708] = new("stackable/cash/chn_20150326_blind_purchase/chn_2015_blindbox_6day_10007708.stk", MemoryScope.FixedPackage, 0, 10007708, Page: 21, Contents: [(15, 5)]),
        [10007709] = new("stackable/cash/chn_20150326_blind_purchase/chn_2015_blindbox_7day_10007709.stk", MemoryScope.FixedPackage, 0, 10007709, Page: 21, Contents: [(2683432, 1)]),
        [10007710] = new("stackable/cash/chn_20150326_blind_purchase/chn_2015_blindbox_8day_10007710.stk", MemoryScope.FixedPackage, 0, 10007710, Page: 21, Contents: [(2660409, 1)]),
        [10007711] = new("stackable/cash/chn_20150326_blind_purchase/chn_2015_blindbox_9day_10007711.stk", MemoryScope.FixedPackage, 0, 10007711, Page: 21, Contents: [(2682151, 1)]),
        [10007712] = new("stackable/cash/chn_20150326_blind_purchase/chn_2015_blindbox_10day_10007712.stk", MemoryScope.FixedPackage, 0, 10007712, Page: 21, Contents: [(2660238, 1)]),
        [10007713] = new("stackable/cash/chn_20150326_blind_purchase/chn_2015_blindbox_11day_10007713.stk", MemoryScope.FixedPackage, 0, 10007713, Page: 22, Contents: [(2660671, 100)]),
        [10007714] = new("stackable/cash/chn_20150326_blind_purchase/chn_2015_blindbox_12day_10007714.stk", MemoryScope.FixedPackage, 0, 10007714, Page: 22, Contents: [(2682591, 1)]),
        [10007715] = new("stackable/cash/chn_20150326_blind_purchase/chn_2015_blindbox_13day_10007715.stk", MemoryScope.FixedPackage, 0, 10007715, Page: 22, Contents: [(24, 300)]),
        [10007716] = new("stackable/cash/chn_20150326_blind_purchase/chn_2015_blindbox_14day_10007716.stk", MemoryScope.FixedPackage, 0, 10007716, Page: 22, Contents: [(2683325, 1)]),
        [10008122] = new("stackable/cash/chn_20150827_blind_purchase/chn_2015_blindbox_1day_10008122.stk", MemoryScope.FixedPackage, 0, 10008122, Page: 22, Contents: [(3330, 100)]),
        [10008123] = new("stackable/cash/chn_20150827_blind_purchase/chn_2015_blindbox_2day_10008123.stk", MemoryScope.FixedPackage, 0, 10008123, Page: 22, Contents: [(2660671, 100)]),
        [10008124] = new("stackable/cash/chn_20150827_blind_purchase/chn_2015_blindbox_3day_10008124.stk", MemoryScope.FixedPackage, 0, 10008124, Page: 22, Contents: [(2681594, 1)]),
        [10008125] = new("stackable/cash/chn_20150827_blind_purchase/chn_2015_blindbox_4day_10008125.stk", MemoryScope.FixedPackage, 0, 10008125, Page: 22, Contents: [(1, 10)]),
        [10008126] = new("stackable/cash/chn_20150827_blind_purchase/chn_2015_blindbox_5day_10008126.stk", MemoryScope.FixedPackage, 0, 10008126, Page: 22, Contents: [(28, 1)]),
        [10008127] = new("stackable/cash/chn_20150827_blind_purchase/chn_2015_blindbox_6day_10008127.stk", MemoryScope.FixedPackage, 0, 10008127, Page: 22, Contents: [(31, 1), (44, 1)]),
        [10008128] = new("stackable/cash/chn_20150827_blind_purchase/chn_2015_blindbox_7day_10008128.stk", MemoryScope.FixedPackage, 0, 10008128, Page: 23, Contents: [(10007367, 15)]),
        [10008129] = new("stackable/cash/chn_20150827_blind_purchase/chn_2015_blindbox_8day_10008129.stk", MemoryScope.FixedPackage, 0, 10008129, Page: 23, Contents: [(24, 300)]),
        [10008130] = new("stackable/cash/chn_20150827_blind_purchase/chn_2015_blindbox_9day_10008130.stk", MemoryScope.FixedPackage, 0, 10008130, Page: 23, Contents: [(2681593, 1)]),
        [10008134] = new("stackable/cash/chn_20150827_blind_purchase/chn_2015_blindbox_13day_10008134.stk", MemoryScope.FixedPackage, 0, 10008134, Page: 23, Contents: [(15, 5)]),
        [490700002] = new("stackable/cash/chn_490700002.stk", MemoryScope.FixedPackage, 0, 490700002, Page: 23, Contents: [(3330, 100)]),
        [490700007] = new("stackable/cash/chn_490700007.stk", MemoryScope.FixedPackage, 0, 490700007, Page: 23, Contents: [(3326, 300)]),
        [490700012] = new("stackable/cash/chn_490700012.stk", MemoryScope.FixedPackage, 0, 490700012, Page: 23, Contents: [(31, 1), (44, 1), (2660409, 1)]),
        [490700013] = new("stackable/cash/chn_490700013.stk", MemoryScope.FixedPackage, 0, 490700013, Page: 23, Contents: [(28, 1)]),
        [490700015] = new("stackable/cash/chn_490700015.stk", MemoryScope.FixedPackage, 0, 490700015, Page: 23, Contents: [(10007367, 10)]),
        [490700017] = new("stackable/cash/chn_490700017.stk", MemoryScope.FixedPackage, 0, 490700017, Page: 23, Contents: [(10008554, 200)]),
        [490700932] = new("stackable/cash/chn_490700932.stk", MemoryScope.FixedPackage, 0, 490700932, Page: 24, Contents: [(24, 100)]),
        [490700934] = new("stackable/cash/chn_490700934.stk", MemoryScope.FixedPackage, 0, 490700934, Page: 24, Contents: [(2660671, 100)]),
        [490700937] = new("stackable/cash/chn_490700937.stk", MemoryScope.FixedPackage, 0, 490700937, Page: 24, Contents: [(2681593, 1)]),
        [490700941] = new("stackable/cash/chn_490700941.stk", MemoryScope.FixedPackage, 0, 490700941, Page: 24, Contents: [(15, 5)]),
        [490700942] = new("stackable/cash/chn_490700942.stk", MemoryScope.FixedPackage, 0, 490700942, Page: 24, Contents: [(42, 20)]),
        [490701983] = new("stackable/cash/chn_490701983.stk", MemoryScope.FixedPackage, 0, 490701983, Page: 24, Contents: [(24, 300)]),
        [490701987] = new("stackable/cash/chn_490701987.stk", MemoryScope.FixedPackage, 0, 490701987, Page: 24, Contents: [(42, 10)]),
        [490701989] = new("stackable/cash/chn_490701989.stk", MemoryScope.FixedPackage, 0, 490701989, Page: 24, Contents: [(10007368, 10)]),
        [490702672] = new("stackable/cash/chn_490702672.stk", MemoryScope.FixedPackage, 0, 490702672, Page: 24, Contents: [(42, 20)]),
        [490702675] = new("stackable/cash/chn_490702675.stk", MemoryScope.FixedPackage, 0, 490702675, Page: 24, Contents: [(15, 5)]),
        [10008131] = new("stackable/cash/chn_20150827_blind_purchase/chn_2015_blindbox_10day_10008131.stk", MemoryScope.FixedPackage, 0, 10008131, Page: 25, Contents: [(10008119, 1)]),
        [10008133] = new("stackable/cash/chn_20150827_blind_purchase/chn_2015_blindbox_12day_10008133.stk", MemoryScope.FixedPackage, 0, 10008133, Page: 25, Contents: [(10008120, 1)]),
        [10008135] = new("stackable/cash/chn_20150827_blind_purchase/chn_2015_blindbox_14day_10008135.stk", MemoryScope.FixedPackage, 0, 10008135, Page: 25, Contents: [(10008121, 1)]),
        [490700008] = new("stackable/cash/chn_490700008.stk", MemoryScope.FixedPackage, 0, 490700008, Page: 25, Contents: [(490700006, 1)]),
        [490700009] = new("stackable/cash/chn_490700009.stk", MemoryScope.FixedPackage, 0, 490700009, Page: 25, Contents: [(490700005, 1)]),
        [490700011] = new("stackable/cash/chn_490700011.stk", MemoryScope.FixedPackage, 0, 490700011, Page: 25, Contents: [(490700004, 1)]),
        [490700014] = new("stackable/cash/chn_490700014.stk", MemoryScope.FixedPackage, 0, 490700014, Page: 25, Contents: [(490000603, 1)]),
        [490700016] = new("stackable/cash/chn_490700016.stk", MemoryScope.FixedPackage, 0, 490700016, Page: 25, Contents: [(490700003, 1)]),
        [490700018] = new("stackable/cash/chn_490700018.stk", MemoryScope.FixedPackage, 0, 490700018, Page: 25, Contents: [(490700020, 1)]),
        [490700931] = new("stackable/cash/chn_490700931.stk", MemoryScope.FixedPackage, 0, 490700931, Page: 26, Contents: [(490004294, 5)]),
        [490700933] = new("stackable/cash/chn_490700933.stk", MemoryScope.FixedPackage, 0, 490700933, Page: 26, Contents: [(490004196, 3)]),
        [490700935] = new("stackable/cash/chn_490700935.stk", MemoryScope.FixedPackage, 0, 490700935, Page: 26, Contents: [(490004197, 1)]),
        [490700936] = new("stackable/cash/chn_490700936.stk", MemoryScope.FixedPackage, 0, 490700936, Page: 26, Contents: [(490004238, 1)]),
        [490700938] = new("stackable/cash/chn_490700938.stk", MemoryScope.FixedPackage, 0, 490700938, Page: 26, Contents: [(490004292, 1)]),
        [490700939] = new("stackable/cash/chn_490700939.stk", MemoryScope.FixedPackage, 0, 490700939, Page: 26, Contents: [(490004198, 1)]),
        [490700940] = new("stackable/cash/chn_490700940.stk", MemoryScope.FixedPackage, 0, 490700940, Page: 26, Contents: [(490004200, 1)]),
        [490701981] = new("stackable/cash/chn_490701981.stk", MemoryScope.FixedPackage, 0, 490701981, Page: 26, Contents: [(490007295, 10)]),
        [490701982] = new("stackable/cash/chn_490701982.stk", MemoryScope.FixedPackage, 0, 490701982, Page: 26, Contents: [(490007308, 1)]),
        [490701984] = new("stackable/cash/chn_490701984.stk", MemoryScope.FixedPackage, 0, 490701984, Page: 27, Contents: [(490007309, 1)]),
        [490701985] = new("stackable/cash/chn_490701985.stk", MemoryScope.FixedPackage, 0, 490701985, Page: 27, Contents: [(490007298, 20)]),
        [490701986] = new("stackable/cash/chn_490701986.stk", MemoryScope.FixedPackage, 0, 490701986, Page: 27, Contents: [(490007299, 5)]),
        [490701988] = new("stackable/cash/chn_490701988.stk", MemoryScope.FixedPackage, 0, 490701988, Page: 27, Contents: [(490007307, 2)]),
        [490701990] = new("stackable/cash/chn_490701990.stk", MemoryScope.FixedPackage, 0, 490701990, Page: 27, Contents: [(490007312, 1)]),
        [490701991] = new("stackable/cash/chn_490701991.stk", MemoryScope.FixedPackage, 0, 490701991, Page: 27, Contents: [(490007311, 1)]),
        [490701992] = new("stackable/cash/chn_490701992.stk", MemoryScope.FixedPackage, 0, 490701992, Page: 27, Contents: [(490007313, 1)]),
        [490701993] = new("stackable/cash/chn_490701993.stk", MemoryScope.FixedPackage, 0, 490701993, Page: 27, Contents: [(490007316, 1)]),
        [490701994] = new("stackable/cash/chn_490701994.stk", MemoryScope.FixedPackage, 0, 490701994, Page: 27, Contents: [(490007317, 400)]),
        [490702667] = new("stackable/cash/chn_490702667.stk", MemoryScope.FixedPackage, 0, 490702667, Page: 28, Contents: [(490009256, 10)]),
        [490702668] = new("stackable/cash/chn_490702668.stk", MemoryScope.FixedPackage, 0, 490702668, Page: 28, Contents: [(490009257, 50)]),
        [490702669] = new("stackable/cash/chn_490702669.stk", MemoryScope.FixedPackage, 0, 490702669, Page: 28, Contents: [(490009258, 1)]),
        [490702670] = new("stackable/cash/chn_490702670.stk", MemoryScope.FixedPackage, 0, 490702670, Page: 28, Contents: [(490009259, 1)]),
        [490702671] = new("stackable/cash/chn_490702671.stk", MemoryScope.FixedPackage, 0, 490702671, Page: 28, Contents: [(490009260, 1)]),
        [490702673] = new("stackable/cash/chn_490702673.stk", MemoryScope.FixedPackage, 0, 490702673, Page: 28, Contents: [(490009261, 1)]),
        [490702674] = new("stackable/cash/chn_490702674.stk", MemoryScope.FixedPackage, 0, 490702674, Page: 28, Contents: [(490009262, 2)]),
        [490702676] = new("stackable/cash/chn_490702676.stk", MemoryScope.FixedPackage, 0, 490702676, Page: 28, Contents: [(490009263, 10)]),
        [490702677] = new("stackable/cash/chn_490702677.stk", MemoryScope.FixedPackage, 0, 490702677, Page: 28, Contents: [(490009264, 1)]),
        [10007706] = new("stackable/cash/chn_20150326_blind_purchase/chn_2015_blindbox_4day_10007706.stk", MemoryScope.FixedPackage, 0, 10007706, Page: 29, Contents: [(63023, 1)]),
        [10008132] = new("stackable/cash/chn_20150827_blind_purchase/chn_2015_blindbox_11day_10008132.stk", MemoryScope.FixedPackage, 0, 10008132, Page: 29, Contents: [(63009, 1)]),
        [490700010] = new("stackable/cash/chn_490700010.stk", MemoryScope.FixedPackage, 0, 490700010, Page: 29, Contents: [(400990102, 1)]),
        // [SERVER_POLICY] Unpriced secondary boxes. The shelf sells a sealed box; C160
        // owns the draw and resolves every original PVF group in its original order.
        [10089725] = new("stackable/10089001/10089725.stk", MemoryScope.ArchiveBooster, 0, 10089725, Page: 30),
        [10089726] = new("stackable/10089001/10089726.stk", MemoryScope.ArchiveBooster, 0, 10089726, Page: 30),
        [10089727] = new("stackable/10089001/10089727.stk", MemoryScope.ArchiveBooster, 0, 10089727, Page: 30),
        [10089728] = new("stackable/10089001/10089728.stk", MemoryScope.ArchiveBooster, 0, 10089728, Page: 30),
        [10089729] = new("stackable/10089001/10089729.stk", MemoryScope.ArchiveBooster, 0, 10089729, Page: 30),
        [10092769] = new("stackable/10092001/10092769.stk", MemoryScope.ArchiveBooster, 0, 10092769, Page: 31),
        [10092770] = new("stackable/10092001/10092770.stk", MemoryScope.ArchiveBooster, 0, 10092770, Page: 31),
        [10092774] = new("stackable/10092001/10092774.stk", MemoryScope.ArchiveBooster, 0, 10092774, Page: 31),
        [10092775] = new("stackable/10092001/10092775.stk", MemoryScope.ArchiveBooster, 0, 10092775, Page: 31),
        [10092776] = new("stackable/10092001/10092776.stk", MemoryScope.ArchiveBooster, 0, 10092776, Page: 31),
        [10092777] = new("stackable/10092001/10092777.stk", MemoryScope.ArchiveBooster, 0, 10092777, Page: 31),
        [10092778] = new("stackable/10092001/10092778.stk", MemoryScope.ArchiveBooster, 0, 10092778, Page: 31),
        [10092779] = new("stackable/10092001/10092779.stk", MemoryScope.ArchiveBooster, 0, 10092779, Page: 31),
        [490000525] = new("stackable/event/chn_event_20160126_dnf_friend/chn_newyear_hell_party_box_490000525.stk", MemoryScope.ArchiveBooster, 0, 490000525, Page: 32),
        [490002710] = new("stackable/490002001/chn_490002710.stk", MemoryScope.ArchiveBooster, 0, 490002710, Page: 32),
        [490010279] = new("stackable/490010001/chn_490010279.stk", MemoryScope.ArchiveBooster, 0, 490010279, Page: 32),
        // [SERVER_POLICY] Only sealed source packs; contents retain the authored draw and use rules.
        [10090438] = new("stackable/10090001/10090438.stk", MemoryScope.ArchiveBooster, 0, 10090438, Page: 35),
        [490704346] = new("stackable/cash/chn_490704346.stk", MemoryScope.ArchiveBooster, 0, 490704346, Page: 35),
        [490010691] = new("stackable/490010001/chn_490010691.stk", MemoryScope.ArchiveBooster, 0, 490010691, Page: 32),
        // [SERVER_POLICY] Only the sealed selector is sold. The package handler checks
        // the actual category, required count and individual choices against the PVF.
        [10092771] = new("stackable/10092001/10092771.stk", MemoryScope.ArchiveSelection, 0, 10092771, Page: 33),
        [10092772] = new("stackable/10092001/10092772.stk", MemoryScope.ArchiveSelection, 0, 10092772, Page: 33),
        [10092773] = new("stackable/10092001/10092773.stk", MemoryScope.ArchiveSelection, 0, 10092773, Page: 33),
        [490000523] = new("stackable/event/chn_event_20160126_dnf_friend/chn_epic_weapon_box_490000523.stk", MemoryScope.ArchiveSelection, 0, 490000523, Page: 33),
        [490010165] = new("stackable/490010001/chn_490010165.stk", MemoryScope.ArchiveSelection, 0, 490010165, Page: 33),
        // [SERVER_POLICY] Pages 18/19 contain only unpriced secondary skin tickets.
        // Same-scope variants that unlock the same skin share the monthly quota.
        [10160602] = new("stackable/10160001/10160602.stk", MemoryScope.Character, 2, 10160602, Page: 18),
        [10162061] = new("stackable/10162001/10162061.stk", MemoryScope.Character, 6, 10162061, Page: 19),
        [10304656] = new("stackable/10304001/10304656.stk", MemoryScope.Character, 10, 10304656, Page: 18),
        [10304657] = new("stackable/10304001/10304657.stk", MemoryScope.Character, 10, 10304656, Page: 19),
        [10306810] = new("stackable/10306001/10306810.stk", MemoryScope.Character, 13, 10306810, Page: 18),
        [10307222] = new("stackable/10307001/10307222.stk", MemoryScope.Character, 17, 10307222, Page: 19),
        [10308003] = new("stackable/10308001/10308003.stk", MemoryScope.Character, 34, 10308003, Page: 18),
        [10308326] = new("stackable/10308001/10308326.stk", MemoryScope.Character, 34, 10308003, Page: 19),
        [10309786] = new("stackable/10309001/10309786.stk", MemoryScope.Account, 20017, 10309786, Page: 18),
        [10309787] = new("stackable/10309001/10309787.stk", MemoryScope.Account, 20018, 10309787, Page: 19),
        [10310174] = new("stackable/10310001/10310174.stk", MemoryScope.Character, 36, 10310174, Page: 18),
        [10311692] = new("stackable/10311001/10311692.stk", MemoryScope.Character, 38, 10311692, Page: 19),
        [10312275] = new("stackable/10312001/10312275.stk", MemoryScope.Character, 39, 10312275, Page: 18),
        [490010291] = new("stackable/490010001/chn_490010291.stk", MemoryScope.Account, 420000000, 490010291, Page: 19),
        [490011608] = new("stackable/490011001/chn_490011608.stk", MemoryScope.Character, 430000116, 490011608, Page: 18),
        [490011609] = new("stackable/490011001/chn_490011609.stk", MemoryScope.Character, 430000117, 490011609, Page: 19),
        [490011610] = new("stackable/490011001/chn_490011610.stk", MemoryScope.Character, 430000118, 490011610, Page: 18),
        [490011611] = new("stackable/490011001/chn_490011611.stk", MemoryScope.Character, 430000119, 490011611, Page: 19),
        [490013037] = new("stackable/490013001/chn_490013037.stk", MemoryScope.Character, 400000025, 490013037, Page: 18),
        [490013038] = new("stackable/490013001/chn_490013038.stk", MemoryScope.Character, 420000003, 490013038, Page: 19),
        // [SERVER_POLICY] One set per holiday and account/month. The supply points to
        // its recipe, not its output. Only normal crafting can create the result here.
        [7184] = new("stackable/event/valentine/rcp_seriachoco.stk", MemoryScope.FestivalFormula, 7183, 7184, 1, 39),
        [7090] = new("stackable/event/valentine/letterv_v.stk", MemoryScope.FestivalSupply, 7184, 7090, 3, 39),
        [7091] = new("stackable/event/valentine/letterv_a.stk", MemoryScope.FestivalSupply, 7184, 7091, 3, 39),
        [7092] = new("stackable/event/valentine/letterv_l.stk", MemoryScope.FestivalSupply, 7184, 7092, 3, 39),
        [7093] = new("stackable/event/valentine/letterv_e.stk", MemoryScope.FestivalSupply, 7184, 7093, 6, 39),
        [7094] = new("stackable/event/valentine/letterv_n.stk", MemoryScope.FestivalSupply, 7184, 7094, 6, 39),
        [7095] = new("stackable/event/valentine/letterv_t.stk", MemoryScope.FestivalSupply, 7184, 7095, 3, 39),
        [7096] = new("stackable/event/valentine/letterv_i.stk", MemoryScope.FestivalSupply, 7184, 7096, 3, 39),
        [7285] = new("stackable/event/christmas/rcp_blessed.stk", MemoryScope.FestivalFormula, 7286, 7285, 1, 39),
        [7287] = new("stackable/event/christmas/piece_blessed.stk", MemoryScope.FestivalSupply, 7285, 7287, 6, 39),
        // [SERVER_POLICY] Preserve the 14 Halloween recipes and the shared stack of ingredients.
        // Sell one copy of each recipe and one aggregate lot per account/month; the boosters
        // themselves are available here only by completing the normal crafting transaction.
        [7711] = new("stackable/event/halloween/event_7711.stk", MemoryScope.FestivalFormula, 7726, 7711, 1, 38),
        [7712] = new("stackable/event/halloween/event_7712.stk", MemoryScope.FestivalFormula, 7727, 7712, 1, 38),
        [7713] = new("stackable/event/halloween/event_7713.stk", MemoryScope.FestivalFormula, 7728, 7713, 1, 38),
        [7714] = new("stackable/event/halloween/event_7714.stk", MemoryScope.FestivalFormula, 7729, 7714, 1, 38),
        [7715] = new("stackable/event/halloween/event_7715.stk", MemoryScope.FestivalFormula, 7730, 7715, 1, 38),
        [7716] = new("stackable/event/halloween/event_7716.stk", MemoryScope.FestivalFormula, 7731, 7716, 1, 38),
        [7717] = new("stackable/event/halloween/event_7717.stk", MemoryScope.FestivalFormula, 7732, 7717, 1, 38),
        [7718] = new("stackable/event/halloween/event_7718.stk", MemoryScope.FestivalFormula, 7733, 7718, 1, 38),
        [7719] = new("stackable/event/halloween/event_7719.stk", MemoryScope.FestivalFormula, 7734, 7719, 1, 38),
        [7720] = new("stackable/event/halloween/event_7720.stk", MemoryScope.FestivalFormula, 7735, 7720, 1, 38),
        [7721] = new("stackable/event/halloween/event_7721.stk", MemoryScope.FestivalFormula, 7736, 7721, 1, 38),
        [7722] = new("stackable/event/halloween/event_7722.stk", MemoryScope.FestivalFormula, 7737, 7722, 1, 38),
        [7723] = new("stackable/event/halloween/event_7723.stk", MemoryScope.FestivalFormula, 7738, 7723, 1, 38),
        [7724] = new("stackable/event/halloween/event_7724.stk", MemoryScope.FestivalFormula, 7739, 7724, 1, 38),
        [7725] = new("stackable/event/halloween/event_7725.stk", MemoryScope.FestivalSupply, 0, 7725, 700, 38),
        // [SERVER_POLICY] Supply just the material demand for one of each NPC 26 blueprint.
        // No recipe or output is granted here. The native NPC shop and crafting rules still apply.
        [3243] = new("stackable/material/vestiges_intensive.stk", MemoryScope.BlueprintLot, 0, 3243, 100, 37),
        [3244] = new("stackable/material/crystal_pure.stk", MemoryScope.BlueprintLot, 0, 3244, 25, 37),
        [3245] = new("stackable/material/crystal_purifying.stk", MemoryScope.BlueprintLot, 0, 3245, 10, 37),
        [3262] = new("stackable/material/cubepiece_gold.stk", MemoryScope.BlueprintLot, 0, 3262, 250, 37),
        // [SERVER_POLICY] The archived quest script has no quest.lst entry. Offer its ticket, not direct ownership.
        [490005476] = new("stackable/490005001/chn_490005476.stk", MemoryScope.Character, 7, 490005476, Page: 36),
        [490013318] = new("stackable/490013001/chn_490013318.stk", MemoryScope.Character, 420000004, 490013318, Page: 18),
        [10313989] = new("stackable/10313001/10313989.stk", MemoryScope.Character, 40, 10313989),
        [10320104] = new("stackable/10320001/10320104.stk", MemoryScope.Character, 44, 10320104),
        [10327740] = new("stackable/10327001/10327740.stk", MemoryScope.Character, 51, 10327740),
        [10336725] = new("stackable/10336001/10336725.stk", MemoryScope.Character, 54, 10336725),
        [10350604] = new("stackable/10350001/10350604.stk", MemoryScope.Character, 61, 10350604),
        [10362469] = new("stackable/10362001/10362469.stk", MemoryScope.Character, 73, 10362469),
        [10403446] = new("stackable/10403001/10403446.stk", MemoryScope.Character, 80, 10403446),
        [10412251] = new("stackable/10412001/10412251.stk", MemoryScope.Character, 80, 10403446),
        [490010627] = new("stackable/490010001/chn_490010627.stk", MemoryScope.Account, 20010, 490010627),
        [490037390] = new("stackable/490037001/chn_490037390.stk", MemoryScope.Background, 33, 490037390),
        [490705750] = new("stackable/cash/chn_490705750.stk", MemoryScope.Character, 400000027, 490705750),
        [490707158] = new("stackable/cash/chn_490707158.stk", MemoryScope.Background, 0, 490707158),
        [8120] = new("stackable/event/common/event_8120.stk", MemoryScope.Potion, 0, 8120),
        // [SERVER_POLICY] Root packages only. Descendants are obtained by opening their parent.
        [8391] = new("stackable/event/christmas/event_8391.stk", MemoryScope.Package, 0, 8391),
        [2682570] = new("stackable/cash/chn_20121023_blind_event/chn_blind_box_cerashop.stk", MemoryScope.Package, 0, 2682570),
        [2682608] = new("stackable/cash/chn_20130108_fortune_cookie_event/fortune_cookie_cerashop.stk", MemoryScope.Package, 0, 2682608),
        [2749651] = new("stackable/event/chn_event_winter_5min_2012/chn_box_mysticbox.stk", MemoryScope.Package, 0, 2749651),
        [2749683] = new("stackable/event/chn_event_winter_5min_2012/chn_box_mysticbox_test.stk", MemoryScope.Package, 0, 2749683),
        [490019396] = new("stackable/490019001/chn_490019396.stk", MemoryScope.Package, 0, 490019396),
        [490705517] = new("stackable/cash/chn_490705517.stk", MemoryScope.Package, 0, 490705517),
        // [SERVER_POLICY] Archive only root packages without a PVF purchase cost.
        // Keep the 7th page unchanged. 10358635 costs 490034515 and is not on this shelf.
        [10307156] = new("stackable/10307001/10307156.stk", MemoryScope.TicketBox, 0, 10307156),
        [10314623] = new("stackable/10314001/10314623.stk", MemoryScope.TicketBox, 0, 10314623),
        [10314624] = new("stackable/10314001/10314624.stk", MemoryScope.TicketBox, 0, 10314624),
        [10314881] = new("stackable/10314001/10314881.stk", MemoryScope.TicketBox, 0, 10314881),
        [10316920] = new("stackable/10316001/10316920.stk", MemoryScope.TicketBox, 0, 10316920),
        [10316921] = new("stackable/10316001/10316921.stk", MemoryScope.TicketBox, 0, 10316921),
        [10320000] = new("stackable/10319001/10320000.stk", MemoryScope.TicketBox, 0, 10320000),
        [10320001] = new("stackable/10320001/10320001.stk", MemoryScope.TicketBox, 0, 10320001),
        [10321491] = new("stackable/10321001/10321491.stk", MemoryScope.TicketBox, 0, 10321491),
        [10323459] = new("stackable/10323001/10323459.stk", MemoryScope.TicketBox, 0, 10323459),
        [10323460] = new("stackable/10323001/10323460.stk", MemoryScope.TicketBox, 0, 10323460),
        [10327748] = new("stackable/10327001/10327748.stk", MemoryScope.TicketBox, 0, 10327748),
        [10327749] = new("stackable/10327001/10327749.stk", MemoryScope.TicketBox, 0, 10327749),
        [10329312] = new("stackable/10329001/10329312.stk", MemoryScope.TicketBox, 0, 10329312),
        [10333113] = new("stackable/10333001/10333113.stk", MemoryScope.TicketBox, 0, 10333113),
        [10337249] = new("stackable/10337001/10337249.stk", MemoryScope.TicketBox, 0, 10337249),
        [10339997] = new("stackable/10339001/10339997.stk", MemoryScope.TicketBox, 0, 10339997),
        [10340635] = new("stackable/10340001/10340635.stk", MemoryScope.TicketBox, 0, 10340635),
        [10350588] = new("stackable/10350001/10350588.stk", MemoryScope.TicketChoice, 0, 10350588),
        [10354085] = new("stackable/10354001/10354085.stk", MemoryScope.TicketChoice, 0, 10354085),
        [10355811] = new("stackable/10355001/10355811.stk", MemoryScope.TicketChoice, 0, 10355811),
        [10362310] = new("stackable/10362001/10362310.stk", MemoryScope.TicketChoice, 0, 10362310),
        [10362464] = new("stackable/10362001/10362464.stk", MemoryScope.TicketBox, 0, 10362464),
        [10403286] = new("stackable/10403001/10403286.stk", MemoryScope.TicketChoice, 0, 10403286),
        [10405229] = new("stackable/10405001/10405229.stk", MemoryScope.TicketBox, 0, 10405229),
        [10412278] = new("stackable/10412001/10412278.stk", MemoryScope.TicketChoice, 0, 10412278),
        // [SERVER_POLICY] Five unopened boxes fund one original 250-unit exchange.
        // The normal package transaction, not the shop, awards both independent draws.
        // [SERVER_POLICY] Standalone archive. These are paid supplies, not generated
        // match results, monster drops or quest completions. Never credit their rewards here.
        // [SERVER_POLICY] This single archive listing uses its actual account lifetime cap.
        [490008740] = new("stackable/490008001/chn_490008740.stk", MemoryScope.LegacyChoice, 0, 490008740),
        // [SERVER_POLICY] One paid material lot for a single authored NPC exchange.
        // [SERVER_POLICY] Paid monthly, per account. Supply only the material, not the boxes.
        [490000310] = new("stackable/event/chn_event_20160114_atswordman_ready/chn_piece_490000310.stk", MemoryScope.JobLot, 0, 490000310, 225),
        [490000749] = new("stackable/event/chn_event_20160310_knight_2nd/chn_piece_490000749.stk", MemoryScope.JobLot, 0, 490000749, 160),
        // [SERVER_POLICY] Supply the exact material for each original cumulative quota.
        [10303488] = new("stackable/10303001/10303488.stk", MemoryScope.StyleMaterial, 10303468, 10303488, 2018),
        [10305281] = new("stackable/10305001/10305281.stk", MemoryScope.StyleMaterial, 10305295, 10305281, 300),
        [490702726] = new("stackable/cash/chn_490702726.stk", MemoryScope.StyleMaterial, 490702737, 490702726, 2),
        [490009905] = new("stackable/490009001/chn_490009905.stk", MemoryScope.ArchiveToken, 490009899, 490009905, 100),
        [490011658] = new("stackable/490011001/chn_490011658.stk", MemoryScope.ArchiveToken, 490011632, 490011658, 10),
        [490013247] = new("stackable/490013001/chn_490013247.stk", MemoryScope.CommonLot, 490013271, 490013247, 100),
        [490019754] = new("stackable/490019001/chn_490019754.stk", MemoryScope.CommonLot, 490019417, 490019754, 100),
        [490026303] = new("stackable/490026001/chn_490026303.stk", MemoryScope.CommonLot, 490026353, 490026303, 600),
        [10342196] = new("stackable/10342001/10342196.stk", MemoryScope.SupplyBox, 0, 10342196, 5),
        [10357477] = new("stackable/10357001/10357477.stk", MemoryScope.SupplyBox, 0, 10357477, 5),
        // [SERVER_POLICY] One monthly lot covers each currently defined exchange once.
        // This is an alternative source, not a replacement for the PVF exchange price.
        [10315309] = new("stackable/10315001/10315309.stk", MemoryScope.Material, 0, 10315309, 300),
        [10315963] = new("stackable/10315001/10315963.stk", MemoryScope.Material, 0, 10315963, 200),
        [10339083] = new("stackable/10339001/10339083.stk", MemoryScope.Material, 0, 10339083, 3500),
        [10353529] = new("stackable/10353001/10353529.stk", MemoryScope.Material, 0, 10353529, 360),
        [10362292] = new("stackable/10362001/10362292.stk", MemoryScope.Material, 0, 10362292, 300),
        [490011343] = new("stackable/490011001/chn_490011343.stk", MemoryScope.Material, 0, 490011343, 3000),
        [490013587] = new("stackable/490013001/chn_490013587.stk", MemoryScope.Material, 0, 490013587, 4000),
    };
    private const int MemoryPrice = 1;
    public static CashPurchaseLimit? MemoryLimit(uint item, DateTimeOffset stamp)
    {
        if (!MemoryTickets.TryGetValue(item, out var offer)) return null;
        if (offer.Scope == MemoryScope.LegacyChoice) return new CashPurchaseLimit(true,"npc:accumulate",1,1,item);
        var month = stamp.ToOffset(Cn115LocalActivityCalendar.Zone).AddHours(-6).ToString("yyyy-MM", CultureInfo.InvariantCulture);
        return new CashPurchaseLimit(true, "npc:local-memory-v1:" + month, 1, 1, offer.QuotaItem);
    }

    // Pet packages resolve against the current equipment list, never a synthetic stackable.
    private bool ValidFixedOutput(uint product, uint count)
    {
        string? pet = product switch
        {
            63023 => "equipment/creature/bobo.equ",
            63009 => "equipment/creature/marbas.equ",
            400990102 => "equipment/creature/chn_monkeyking/unlimited_monkeyking.equ",
            _ => null
        };
        if (pet == null) return shop.Stackable(product) != null;
        return count == 1 && shop.Stackable(product) == null && inventory.Equipment(product)?.Path == pet &&
            inventory.Shape(product) == DNF115CN.Protocol.Game.TownEquipmentCn115.Shape.Creature && shop.Destination(product).Space == 7;
    }

    private bool ValidBlueprintLot(uint id, MemoryTicket offer, PvfContentRecord material)
    {
        if (offer.Page != 37 || offer.QuotaItem != id || offer.Units == 0 ||
            material.Sections.TryGetProperty("[purchase limit]", out _) ||
            SqliteAccountMaterialStore.Contains(id) != (id == 3262) || shop.Destination(id).Space != (id == 3262 ? 36 : 0)) return false;
        // The two authored prices are 10. For unpriced 3245 use the same local unit price;
        // for shared gold cube fragments preserve the PVF value, not the one-gold archive price.
        bool priced = material.Sections.TryGetProperty("[price]", out _);
        if (id is 3243 or 3244 ? !priced || PvfNpcShopCatalog.Price(material) != 10 : priced) return false;
        if (id == 3262 && PvfNpcShopCatalog.Price(material) != 400) return false;
        long demand = 0;
        foreach (uint recipe in new uint[] { 490034669, 490034670, 490034671 })
        {
            var source = shop.Stackable(recipe);
            if (source == null || PvfNpcShopCatalog.Price(source) != 150000) return false;
            var rule = PvfCompoundItemRules.Read(source);
            if (rule.MinimumLevel != 39 || rule.Materials.Length != 2 || rule.Outputs.Length != 1) return false;
            foreach (var input in rule.Materials)
                if (input.Item == id) demand += input.Count;
        }
        return demand == offer.Units;
    }

    private bool ValidHolidaySet(uint id, MemoryTicket offer, PvfContentRecord source)
    {
        if (id != offer.QuotaItem || source.Sections.TryGetProperty("[purchase limit]", out _) ||
            shop.Destination(id).Space != 0 || SqliteAccountMaterialStore.Contains(id)) return false;
        var storage = PvfStackableInventoryRules.Read(source);
        if (storage.AccountCommon || storage.AccountInventory || storage.StackLimit < offer.Units) return false;

        var recipe = offer.Scope == MemoryScope.FestivalSupply ? offer.Grant : id;
        if (recipe is not (7184 or 7285) || !MemoryTickets.TryGetValue(recipe, out var formula) ||
            formula is not { Page: 39, Scope: MemoryScope.FestivalFormula, Units: 1 } || formula.QuotaItem != recipe ||
            formula.Grant != (recipe == 7184 ? 7183u : 7286u)) return false;
        var script = shop.Stackable(recipe);
        var product = shop.Stackable(formula.Grant);
        var outputPath = recipe == 7184 ? "stackable/event/valentine/case_seriachoco.stk" : "stackable/event/christmas/uplegacy_blessed.stk";
        if (script == null || script.Path.Replace('\\','/') != formula.Path || product == null ||
            product.Path.Replace('\\','/') != outputPath || shop.Destination(formula.Grant).Space != 0 ||
            PvfStackableInventoryRules.Read(product).Type != (recipe == 7184 ? "[material]" : "[upgradable legacy]")) return false;
        var plan = PvfCompoundItemRules.Read(script);
        if (plan.MinimumLevel != 1 || !plan.Jobs.SequenceEqual(new[]{"[all]"}) ||
            plan.Outputs.Length != 1 || plan.Outputs[0] != (formula.Grant, 1u) ||
            plan.Materials.Length != (recipe == 7184 ? 7 : 1)) return false;
        // Validate every lot, including the two repeated letters in VALENTINE.
        for (int n = 0; n < plan.Materials.Length; n++)
        {
            var (ingredient, count) = plan.Materials[n];
            if (ingredient != (recipe == 7184 ? 7090u + (uint)n : 7287u) ||
                !MemoryTickets.TryGetValue(ingredient, out var part) || part.Scope != MemoryScope.FestivalSupply ||
                part.Page != 39 || part.Grant != recipe || part.QuotaItem != ingredient || part.Units != count) return false;
        }
        return id == recipe || plan.Materials.Any(x => x.Item == id && x.Count == offer.Units);
    }

    private bool ValidFestivalOffer(uint id, MemoryTicket offer, PvfContentRecord source)
    {
        if (offer.Page == 39) return ValidHolidaySet(id, offer, source);
        const uint ingredient = 7725;
        if (offer.Page != 38 || offer.QuotaItem != id || source.Sections.TryGetProperty("[purchase limit]", out _) ||
            shop.Destination(id).Space != 0 || SqliteAccountMaterialStore.Contains(id)) return false;
        var storage = PvfStackableInventoryRules.Read(source);
        if (storage.AccountCommon || storage.AccountInventory || storage.StackLimit != 1000) return false;
        if (offer.Scope == MemoryScope.FestivalSupply)
        {
            if (id != ingredient || offer.Grant != 0 || offer.Units != 700) return false;
        }
        else if (id is < 7711 or > 7724 || offer.Grant != id + 15 || offer.Units != 1) return false;
        uint total = 0;
        for (uint recipe = 7711; recipe <= 7724; recipe++)
        {
            if (id != ingredient && recipe != id) continue;
            if (!MemoryTickets.TryGetValue(recipe, out var formula) || formula.Scope != MemoryScope.FestivalFormula ||
                formula.Grant != recipe + 15 || formula.Page != 38 || formula.Units != 1 || formula.QuotaItem != recipe) return false;
            var script = shop.Stackable(recipe);
            var output = shop.Stackable(formula.Grant);
            if (script == null || output == null || script.Path.Replace('\\','/') != formula.Path ||
                output.Path.Replace('\\','/') != FormattableString.Invariant($"stackable/event/halloween/event_{formula.Grant}.stk") ||
                PvfStackableInventoryRules.Read(output).Type != "[booster]" || !output.Sections.TryGetProperty("[booster info]", out _)) return false;
            var plan = PvfCompoundItemRules.Read(script);
            if (plan.Materials.Length != 1 || plan.Materials[0] != (ingredient, 50u) ||
                plan.Outputs.Length != 1 || plan.Outputs[0] != (formula.Grant, 1u) || plan.MinimumLevel != 1 ||
                !plan.Jobs.SequenceEqual(new[]{"[all]"})) return false;
            total = checked(total + plan.Materials[0].Count);
        }
        return total == (id == ingredient ? offer.Units : 50u);
    }

    private WindowOutcome MemoryPurchase(CharacterRecord role, uint id, string[] args, Action selected)
    {
        if (args.Length is not (2 or 3) || MemorySkins == null || MemoryBackgrounds == null ||
            !MemoryTickets.TryGetValue(id, out var offer) || args[1] != id.ToString(CultureInfo.InvariantCulture)) return InvalidEvent;
        bool common = offer.Scope == MemoryScope.CommonLot;
        bool archiveToken = offer.Scope == MemoryScope.ArchiveToken;
        bool jobLot = offer.Scope == MemoryScope.JobLot;
        bool styleMaterial = offer.Scope == MemoryScope.StyleMaterial;
        bool recipeLot = offer.Scope == MemoryScope.RecipeLot;
        bool festival = offer.Scope is MemoryScope.FestivalFormula or MemoryScope.FestivalSupply;
        bool blueprint = offer.Scope == MemoryScope.BlueprintLot;
        uint lotPrice = blueprint ? checked(offer.Units * (id == 3262 ? 400u : 10u)) : MemoryPrice;
        bool material = festival || blueprint || recipeLot || common || archiveToken || styleMaterial || jobLot || offer.Scope == MemoryScope.Material;
        bool legacy = offer.Scope == MemoryScope.LegacyChoice;
        bool choice = offer.Scope == MemoryScope.TicketChoice;
        bool supplyBox = offer.Scope == MemoryScope.SupplyBox;
        bool fixedPackage = offer.Scope == MemoryScope.FixedPackage;
        bool archiveBooster = offer.Scope == MemoryScope.ArchiveBooster;
        bool archiveSelection = offer.Scope == MemoryScope.ArchiveSelection;
        bool package = archiveSelection || archiveBooster || fixedPackage || legacy || supplyBox || offer.Scope is MemoryScope.Package or MemoryScope.TicketBox or MemoryScope.TicketChoice;
        bool potion = offer.Scope == MemoryScope.Potion;
        bool commit = args.Length == 3;
        string supplied = commit ? args[2] : "";
        if (commit && (supplied.Length != 16 || !supplied.All(char.IsAsciiHexDigitUpper))) return InvalidEvent;
        long account = role.AccountId, character = role.Id;
        string prefix = FormattableString.Invariant($"memory-ticket-v1:{character}:{id}:");
        string key = prefix + supplied;
        var identity = Encoding.ASCII.GetBytes(key);
        WindowOutcome Replay() => new(true, $"[活动兑换记录] {id} ×{offer.Units} 已兑换，不重复扣除。", true, Value:(int)id);
        WindowOutcome Full() => new(false, festival ? $"[活动兑换] {id} 节日补给账号本月限兑1次，未扣除。" : legacy ? $"[活动兑换] {id} 账号累计限兑1次，未扣除。" : material ? $"[活动兑换] {id} 材料账号本月限兑1次，未扣除。" : potion ? "[活动兑换] 8120 药剂账号本月限兑1次，未扣除。" : package ? $"[活动兑换] {id} 礼包账号本月限兑1次，未扣除。" : $"[活动兑换] {id} 同款外观账号本月限兑1次，未扣除。");
        WindowOutcome Short() => new(false, $"[活动兑换] {id} 需要{lotPrice}金币，未扣除。");
        if (commit && purchases.FindPurchase(account, character, key, identity) is { } old)
        {
            selected();
            return old.Status == CashShopStatus.Replayed ? Replay() : InvalidEvent;
        }
        var now = time.GetUtcNow();
        var item = shop.Stackable(id);
        if (item == null || item.Path.Replace('\\','/') != offer.Path || (!blueprint && item.Sections.TryGetProperty("[price]", out _)) ||
            item.Sections.TryGetProperty("[need material]", out _) || Cn115NpcPurchase.MaterialCosts(item, 1, purchaseLimitHandled:legacy) != null) return InvalidEvent;
        var dates = calendar.ReadItemDates(item);
        var rule = PvfConsumableRules.Read(item, false);
        string expectedType = offer.Scope switch
        {
            MemoryScope.FestivalFormula => "[recipe]",
            MemoryScope.FestivalSupply or MemoryScope.BlueprintLot or MemoryScope.RecipeLot or MemoryScope.Material or MemoryScope.CommonLot or MemoryScope.ArchiveToken or MemoryScope.JobLot or MemoryScope.StyleMaterial => "[material]",
            MemoryScope.Potion => Cn115TownMovePotion.Type,
            MemoryScope.ArchiveSelection or MemoryScope.TicketChoice or MemoryScope.LegacyChoice => "[booster selection]",
            MemoryScope.FixedPackage => "[usable cera package]",
            MemoryScope.Package or MemoryScope.TicketBox or MemoryScope.SupplyBox or MemoryScope.ArchiveBooster => "[booster]",
            _ => "[waste]"
        };
        if (!dates.MayUse(now) || rule.Type != expectedType || role.Level < rule.MinimumLevel || !rule.Jobs.SequenceEqual(new[]{"[all]"})) return InvalidEvent;
        if (common)
        {
            var commonRule = PvfStackableInventoryRules.Read(item);
            var product = shop.Stackable(offer.Grant);
            if (!shop.UsesAccountCommonItems || !commonRule.AccountCommon || commonRule.AccountInventory ||
                SqliteAccountMaterialStore.Contains(id) || item.Sections.TryGetProperty("[purchase limit]", out _) ||
                product == null || offer.QuotaItem != id || offer.Units == 0) return InvalidEvent;
            var cost = Cn115NpcPurchase.MaterialCosts(product, 1, purchaseLimitHandled:true);
            uint count = offer.Grant == 490026353 ? 150u : 1u;
            if (cost == null || cost.Count != 1 || cost.GetValueOrDefault(id) != (count == 1 ? 100u : 4u)
                || checked(cost[id] * count) != offer.Units) return InvalidEvent;
        }
        else if (festival)
        {
            if (!ValidFestivalOffer(id, offer, item)) return InvalidEvent;
        }
        else if (blueprint)
        {
            if (!ValidBlueprintLot(id, offer, item)) return InvalidEvent;
            if (role.Level < 39) return new(false, "[活动兑换] 图纸材料需要39级，未扣除。");
        }
        else if (recipeLot)
        {
            var shape = PvfStackableInventoryRules.Read(item);
            if (shape.AccountCommon || shape.AccountInventory || SqliteAccountMaterialStore.Contains(id) ||
                item.Sections.TryGetProperty("[purchase limit]", out _) || shop.Destination(id).Space != 0 ||
                offer.QuotaItem != id || offer.Units == 0 || rule.MinimumLevel != 1) return InvalidEvent;
            long total = 0;
            foreach (var pair in RecipeOffers.Where(pair => pair.Value.Source == id))
            {
                var product = shop.Stackable(pair.Key);
                if (product == null || pair.Value.MaterialPath != item.Path || product.Path != pair.Value.Path ||
                    !RecipeTerms(pair.Key, product, pair.Value)) return InvalidEvent;
                total += pair.Value.Cost;
            }
            if (total != offer.Units) return InvalidEvent;
        }
        else if (styleMaterial)
        {
            var source = PvfStackableInventoryRules.Read(item);
            var product = shop.Stackable(offer.Grant);
            if (product == null || !StyleOffers.TryGetValue(offer.Grant, out var exchange) ||
                exchange.Source != id || product.Path != exchange.Path || item.Path != exchange.MaterialPath ||
                source.AccountCommon || source.AccountInventory || shop.Destination(id).Space != 0 ||
                offer.QuotaItem != id || SqliteAccountMaterialStore.Contains(id) ||
                item.Sections.TryGetProperty("[purchase limit]", out _) || !calendar.ReadItemDates(product).MayUse(now)) return InvalidEvent;
            var cap = Cn115NpcPurchase.DailyLimit(product, 1, null, localCalendar:calendar);
            var price = Cn115NpcPurchase.MaterialCosts(product, 1, purchaseLimitHandled:true);
            if (cap is not { AccountWide:true, Window:"npc:accumulate", Quantity:1 } || cap.LimitCommodity != offer.Grant ||
                price == null || price.Count != 1 || price.GetValueOrDefault(id) != exchange.Cost ||
                checked(exchange.Cost * cap.Maximum) != offer.Units) return InvalidEvent;
            if (purchases.NpcPurchaseLimits(account, character).Any(x => x.ScopeCharacter == 0 && x.Item == offer.Grant &&
                x.Window == cap.Window && x.Quantity >= cap.Maximum))
                return new(false, $"[活动兑换] {offer.Grant} 账号累计购买已达上限，未扣除。");
        }
        else if (jobLot)
        {
            if (offer.QuotaItem != id || !CanSupplyJobLot(role, item, offer.Units, now)) return InvalidEvent;
        }
        else if (archiveToken)
        {
            var source = PvfStackableInventoryRules.Read(item);
            var product = shop.Stackable(offer.Grant);
            if (source.AccountInventory || source.AccountCommon || SqliteAccountMaterialStore.Contains(id) ||
                item.Sections.TryGetProperty("[purchase limit]", out _) || product == null || offer.QuotaItem != id ||
                offer.Units == 0 || shop.Destination(id).Space != 0) return InvalidEvent;
            var cap = Cn115NpcPurchase.DailyLimit(product, 1, null, localCalendar:calendar);
            var price = Cn115NpcPurchase.MaterialCosts(product, 1, purchaseLimitHandled:true);
            if (cap is not { AccountWide:true, Window:"npc:accumulate" } || cap.LimitCommodity != offer.Grant ||
                cap.Maximum != (offer.Grant == 490009899 ? 1u : 2u) || price == null || price.Count != 1 || price.GetValueOrDefault(id) != offer.Units)
                return InvalidEvent;
            if (purchases.NpcPurchaseLimits(account, character).Any(x => x.ScopeCharacter == 0 && x.Item == offer.Grant &&
                    x.Window == cap.Window && x.Quantity >= cap.Maximum))
                return new(false, $"[活动兑换] {offer.Grant} 账号累计购买已达上限，未扣除。");
        }
        else if (material)
        {
            var inventoryRule = PvfStackableInventoryRules.Read(item);
            if (!inventoryRule.AccountInventory || inventoryRule.AccountCommon || SqliteAccountMaterialStore.Contains(id) ||
                item.Sections.TryGetProperty("[purchase limit]", out _) || rule.MinimumLevel != 1 ||
                offer.Units == 0 || EventOffers.Values.Where(x => x.Source == id && x.MaterialPath == offer.Path)
                    .Sum(x => (long)x.Cost) != offer.Units) return InvalidEvent;
        }
        if (potion && !PharmacyCatalog(shop, calendar, now)) return InvalidEvent;
        // Do not vend a box whose current time slice has no usable reward table.
        // Drawing still happens only in the normal package-open transaction.
        if (package && PvfPackageCosts.Read(item, 1).Length != 0) return InvalidEvent;
        if (legacy)
        {
            var selector = new PvfSelectionTable(item);
            if (rule.MinimumLevel != 90 || offer.Units != 1 || Cn115NpcPurchase.DailyLimit(item,1,null,localCalendar:calendar) != MemoryLimit(id,now) ||
                selector.Categories.Length != 9 || selector.RequiredCount(8,0) != 1 || selector.Candidates(8,0).Length != 4 ||
                selector.Candidates(8,0)[2].Item != 490008814 || selector.Candidates(8,0)[2].Count != 1) return InvalidEvent;
            foreach (var category in selector.Categories)
            {
                var choices = selector.Candidates(category.Item1,category.Item2);
                if (choices.Length == 0 || selector.RequiredCount(category.Item1,category.Item2) != 1) return InvalidEvent;
                foreach (var value in choices)
                {
                    var ticket = shop.Stackable(value.Item);
                    if (value.Count != 1 || value.Avatar || ticket == null || PvfLotteryTable.Read(ticket).GoldCost != SqliteInventoryStore.VeteranAward) return InvalidEvent;
                }
            }
        }
        else if (archiveSelection)
        {
            var selector = new PvfSelectionTable(item);
            int categories = id switch { 490010165 => 10, 490000523 => 6, _ => 1 };
            int picks = id switch { 10092771 => 2, 10092772 or 490010165 => 3, 10092773 => 4, 490000523 => 1, _ => 0 };
            if (offer.Units != 1 || offer.QuotaItem != id || shop.Destination(id).Space != 0 ||
                item.Sections.TryGetProperty("[purchase limit]", out _) || selector.Categories.Length != categories) return InvalidEvent;
            foreach (var (a,b) in selector.Categories)
            {
                if (selector.RequiredCount(a,b) != picks) return InvalidEvent;
                foreach (var candidate in selector.Candidates(a,b))
                {
                    if (candidate.Count != 1 || candidate.Item == id || candidate.Avatar != (id == 490010165)) return InvalidEvent;
                    if (candidate.Avatar)
                    {
                        if (candidate.AvatarType != 3 || candidate.Option != 0 || inventory.Equipment(candidate.Item) == null ||
                            inventory.Shape(candidate.Item) != DNF115CN.Protocol.Game.TownEquipmentCn115.Shape.Avatar) return InvalidEvent;
                        inventory.RequirePermanentAvatar(candidate.Item, candidate.AvatarType);
                    }
                    else if (shop.Stackable(candidate.Item) == null && inventory.Equipment(candidate.Item) == null) return InvalidEvent;
                }
            }
        }
        else if (choice)
        {
            var selector = new PvfSelectionTable(item);
            if (selector.Categories.Length != 1 || selector.Categories[0] != (0, 0) ||
                selector.RequiredCount(0, 0) < 1 || selector.Candidates(0, 0).Any(c => c.Count == 0 || shop.Stackable(c.Item) == null)) return InvalidEvent;
        }
        else if (fixedPackage)
        {
            if (offer.Contents is not { Length: > 0 } || offer.Units != 1 || offer.QuotaItem != id ||
                item.Sections.TryGetProperty("[purchase limit]", out _) || shop.Destination(id).Space != 0 ||
                !rule.Package.Select(r => (r.Item, r.Count)).SequenceEqual(offer.Contents) ||
                rule.Package.Any(r => r.Item == id || r.Count == 0 || !ValidFixedOutput(r.Item, r.Count))) return InvalidEvent;
        }
        else if (package)
        {
            var schedule = Cn115AuxiliaryBoxSchedule.Read(calendar, item);
            var table = schedule?.RewardTable(item, now, k => shop.Stackable(k)) ?? item;
            var pools = PvfBoosterTable.Read(table);
            if (pools.Length == 0) return InvalidEvent;
            if (archiveBooster)
            {
                if (schedule != null || offer.Units != 1 || offer.QuotaItem != id || rule.Package.Length != 0 ||
                    item.Sections.TryGetProperty("[purchase limit]", out _) || shop.Destination(id).Space != 0 ||
                    pools.Any(p => p.Draws != 1 || p.Candidates.Length == 0 || p.Candidates.Any(c => c.Item == id ||
                        c.Weight <= 0 || c.Quantity == 0 || (c.Item == 100312071
                            ? c.Quantity != 1 || inventory.Equipment(c.Item)?.Path != "equipment/character/common/wrist/100312071.equ"
                            : shop.Stackable(c.Item) == null)))) return InvalidEvent;
                if (offer.Page == 30 ? pools.Length != 1 || pools[0].Candidates.Sum(c => c.Weight) != 10000
                    : pools.Any(p => p.Candidates.Length != 1)) return InvalidEvent;
            }
            if ((supplyBox || offer.Scope == MemoryScope.TicketBox) && pools.Any(p => p.Draws != 1 || p.Candidates.Length != 1 ||
                p.Candidates[0].Weight <= 0 || p.Candidates[0].Quantity == 0 || shop.Stackable(p.Candidates[0].Item) == null)) return InvalidEvent;
            if (supplyBox)
            {
                if (pools.Length != 2 || item.Sections.TryGetProperty("[purchase limit]", out _) || rule.MinimumLevel != 1) return InvalidEvent;
                var primary = pools[0].Candidates[0];
                var extra = pools[1].Candidates[0];
                var expected = id switch
                {
                    10342196 => (Material: 10342186u, Bonus: 10342195u, Units: 3u),
                    10357477 => (Material: 10357465u, Bonus: 10357476u, Units: 1u),
                    _ => default
                };
                if (primary.Item != expected.Material || primary.Quantity != 50 || extra.Item != expected.Bonus ||
                    extra.Quantity != expected.Units || primary.Weight != 5000 || extra.Weight != 5000 ||
                    !EventOffers.Values.Any(x => x.Source == primary.Item && x.Cost == (long)primary.Quantity * offer.Units)) return InvalidEvent;
            }
        }
        var limit = MemoryLimit(id, now)!;
        if (purchases.NpcPurchaseLimits(account, character).Any(x => x.ScopeCharacter == 0 && x.Item == offer.QuotaItem && x.Window == limit.Window && x.Quantity >= 1)) return Full();
        var rows = inventory.MaterialItems(role);
        bool owned;
        bool checkOwnership = !(package || potion || material);
        if (!checkOwnership) owned = false;
        else if (offer.Scope == MemoryScope.Background)
            owned = MemoryBackgrounds.Read(account, now.ToUnixTimeSeconds()).Owned.Any(x => x.Background.Category == 1 && x.Background.Id == offer.Grant);
        else
        {
            var skins = MemorySkins.Read(account, character);
            owned = (offer.Scope == MemoryScope.Account ? skins.AccountExpirations : skins.CharacterExpirations).ContainsKey(offer.Grant);
        }
        if (owned || checkOwnership && rows.Any(r => MemoryTickets.TryGetValue(r.Item, out var other) && other.QuotaItem == offer.QuotaItem &&
            !Cn115ItemExpiration.IsExpired(r.State, null, now, false)))
            return new(false, $"[活动兑换] {id} 已持有同款票或权益，未扣除。");
        long gold = inventory.PersistenceStore.Gold(account, character);
        if (gold < lotPrice) return Short();
        string code = Code(account, character, id, offer.QuotaItem, lotPrice, new PurchaseMaterials([], []),
            purchases.ReceiptCount(account, prefix), supplyBox
                ? FormattableString.Invariant($"memory-box-lot-v1:{limit.Window}:{gold}:{offer.Units}")
                : material
                ? FormattableString.Invariant($"memory-material-v1:{limit.Window}:{gold}:{offer.Units}")
                : FormattableString.Invariant($"memory-ticket-v1:{limit.Window}:{gold}"));
        if (commit && supplied != code) return InvalidEvent;
        var plan = shop.Plan(rows, new[]{(id,offer.Units)});
        if (plan == null) return new(false, "[活动兑换] 背包没有足够空间，未扣除。");
        if (!commit && legacy) return new(true, $"[活动兑换] 单机回忆铺 1金币换 {id} ×1，账号累计限1，子物开封另需1000万金币，确认：!eventshop {id} {code}", Code:code);
        if (!commit && festival) return new(true, $"[活动兑换] 单机回忆铺 {lotPrice}金币换 {id} ×{offer.Units}，节日补给账号每月限1，确认：!eventshop {id} {code}", Code:code);
        if (!commit && material) return new(true, $"[活动兑换] 单机回忆铺 {lotPrice}金币换 {id} ×{offer.Units}，材料账号每月限1，确认：!eventshop {id} {code}", Code:code);
        if (!commit && potion) return new(true, $"[活动兑换] 单机8120仅供 !eventshop mix 换药，1金币，账号每月限1，确认：!eventshop 8120 {code}", Code:code);
        if (!commit) return new(true, $"[活动兑换] 单机回忆铺 1金币换 {id} ×{offer.Units}，同款每月限1，确认：!eventshop {id} {code}", Code:code);
        void Verify()
        {
            selected();
            var stamp = time.GetUtcNow();
            if (!dates.MayUse(stamp) || limit != MemoryLimit(id, stamp)) throw new InvalidDataException("Local shop period changed");
        }
        var result = purchases.Purchase(account, character, key, id, 0, plan.NewItems, goldPrice:lotPrice, stackUpdates:plan.Updates,
            requestIdentity:identity, limit:limit, ensureCurrentSelection:Verify);
        return result.Status switch
        {
            CashShopStatus.Applied => new(true, $"[活动兑换] 已用{lotPrice}金币换取 {id} ×{offer.Units}。", true, Value:(int)id),
            CashShopStatus.Replayed => Replay(),
            CashShopStatus.PurchaseLimit => Full(),
            CashShopStatus.InsufficientGold => Short(),
            _ => new(false, "[活动兑换] 物品状态变化，请重新预览。")
        };
    }
}
