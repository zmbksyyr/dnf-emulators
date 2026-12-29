#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY] Missing event NPCs are NOT registered. Town-only preview and confirmation
// use the authored single material price and the same account ledger as real NPC purchases.
public sealed partial class Cn115CreatedItemExchange
{
    private sealed record EventOffer(string Path, uint Source, uint Cost, string MaterialPath);
    // [SERVER_POLICY] A town exchange for the authored selection box. Its price is a
    // usable account emote ticket, not an account-material balance or a local gold lot.
    private const uint PricedSelectionId = 10358635;
    private static readonly EventOffer PricedSelection = new("stackable/10358001/10358635.stk", 490034515, 1, "stackable/490034001/chn_490034515.stk");
    // [SERVER_POLICY] Expose only indexed rows. Never turn the original material charge into a gold price.
    private static readonly Dictionary<uint,EventOffer> RecipeOffers = new()
    {
        [10087835] = new("stackable/10087001/10087835.stk", 10087830, 5, "stackable/10087001/10087830.stk"),
        [10090079] = new("stackable/10090001/10090079.stk", 10090088, 6, "stackable/10090001/10090088.stk"),
        [10090080] = new("stackable/10090001/10090080.stk", 10090088, 8, "stackable/10090001/10090088.stk"),
        [10090081] = new("stackable/10090001/10090081.stk", 10090088, 2, "stackable/10090001/10090088.stk"),
        [10090082] = new("stackable/10090001/10090082.stk", 10090088, 4, "stackable/10090001/10090088.stk"),
        [10090083] = new("stackable/10090001/10090083.stk", 10090088, 10, "stackable/10090001/10090088.stk"),
        [10090084] = new("stackable/10090001/10090084.stk", 10090088, 5, "stackable/10090001/10090088.stk"),
        [10090085] = new("stackable/10090001/10090085.stk", 10090088, 10, "stackable/10090001/10090088.stk"),
        [10090086] = new("stackable/10090001/10090086.stk", 10090088, 65, "stackable/10090001/10090088.stk"),
        [10090087] = new("stackable/10090001/10090087.stk", 10090088, 135, "stackable/10090001/10090088.stk"),
        [10090089] = new("stackable/10090001/10090089.stk", 10090088, 35, "stackable/10090001/10090088.stk"),
        [10090090] = new("stackable/10090001/10090090.stk", 10090088, 50, "stackable/10090001/10090088.stk"),
    };

    private static bool RecipeTerms(uint id, PvfContentRecord item, EventOffer offer)
    {
        string expected = id switch
        {
            10087835 => "[upgradable legacy]",
            10090084 => "[waste]",
            10090089 or 10090090 => "[booster]",
            >= 10090079 and <= 10090083 or >= 10090085 and <= 10090087 => "[etc]",
            _ => ""
        };
        if (item.Id != id || item.Path != offer.Path || item.Sections.TryGetProperty("[purchase limit]", out _) ||
            PvfStackableInventoryRules.Read(item).Type != expected) return false;
        var gold = PvfUpgradeTicket.Values(item, "[price]");
        if (gold.Length > 0 && (gold.Length != 1 || !gold[0].TryGetInt32(out int price) || price != 0)) return false;
        var costs = Cn115NpcPurchase.MaterialCosts(item, 1);
        return costs != null && costs.Count == 1 && costs.GetValueOrDefault(offer.Source) == offer.Cost;
    }

    // No native shelf found. Keep these prices and limits separate from pages 1–4.
    private static readonly Dictionary<uint,EventOffer> StyleOffers = new()
    {
        [10303468] = new("stackable/10303001/10303468.stk", 10303488, 2018, "stackable/10303001/10303488.stk"),
        [10305295] = new("stackable/10305001/10305295.stk", 10305281, 100, "stackable/10305001/10305281.stk"),
        [490702737] = new("stackable/cash/chn_490702737.stk", 490702726, 2, "stackable/cash/chn_490702726.stk"),
    };
    private static readonly Dictionary<uint,EventOffer> EventOffers = new()
    {
        [10315506] = new("stackable/10315001/10315506.stk", 10315309, 150, "stackable/10315001/10315309.stk"),
        [10315535] = new("stackable/10315001/10315535.stk", 10315309, 150, "stackable/10315001/10315309.stk"),
        [10315943] = new("stackable/10315001/10315943.stk", 10315963, 200, "stackable/10315001/10315963.stk"),
        [10339183] = new("stackable/10339001/10339183.stk", 10339083, 3500, "stackable/10339001/10339083.stk"),
        [10342187] = new("stackable/10342001/10342187.stk", 10342186, 250, "stackable/10342001/10342186.stk"),
        [10357467] = new("stackable/10357001/10357467.stk", 10357465, 250, "stackable/10357001/10357465.stk"),
        [10362289] = new("stackable/10362001/10362289.stk", 10362292, 300, "stackable/10362001/10362292.stk"),
        [490011348] = new("stackable/490011001/chn_490011348.stk", 490011343, 1000, "stackable/490011001/chn_490011343.stk"),
        [490011349] = new("stackable/490011001/chn_490011349.stk", 490011343, 1000, "stackable/490011001/chn_490011343.stk"),
        [490011350] = new("stackable/490011001/chn_490011350.stk", 490011343, 1000, "stackable/490011001/chn_490011343.stk"),
        [490013495] = new("stackable/490013001/chn_490013495.stk", 490013587, 1000, "stackable/490013001/chn_490013587.stk"),
        [490013498] = new("stackable/490013001/chn_490013498.stk", 490013587, 1000, "stackable/490013001/chn_490013587.stk"),
        [490013499] = new("stackable/490013001/chn_490013499.stk", 490013587, 1000, "stackable/490013001/chn_490013587.stk"),
        [490013500] = new("stackable/490013001/chn_490013500.stk", 490013587, 1000, "stackable/490013001/chn_490013587.stk"),
        [490021586] = new("stackable/490021001/chn_490021586.stk", 490021574, 270, "stackable/490021001/chn_490021574.stk"),
        [490023515] = new("stackable/490023001/chn_490023515.stk", 490023498, 30, "stackable/490023001/chn_490023498.stk"),
        [490036178] = new("stackable/490036001/chn_490036178.stk", 10353529, 360, "stackable/10353001/10353529.stk"),
    };
    private static readonly WindowOutcome InvalidEvent = new(false,"[活动兑换] 请核对物品或确认码，重新预览。");
    public static void RegisterEventMaterials(PvfGameContent live,Cn115ShopInventory shop)
    {
        if(!string.Equals(live.Source.Fingerprint,Cn115LocalActivityCalendar.Baseline,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Event materials require the pinned source");
        var primary=live.Documents.Index("stackable");var secondary=live.Documents.Index("stackable_expire");
        // Pinned secondary rows only. Registration does not supply an item, waive
        // its original purchase price, or grant its effect to a character.
        var archived = new (uint Id, string Type, string Path)[]
        {
            // Original rewards of 10090438, 490704346 and the nested weighted draw.
            (10089814, "[expert town potion]", "stackable/10089001/10089814.stk"),
            (10090433, "[booster]", "stackable/10090001/10090433.stk"),
            (490704347, "[upgradable legacy]", "stackable/cash/chn_490704347.stk"),
            (490704348, "[booster selection]", "stackable/cash/chn_490704348.stk"),
            (490704349, "[booster selection]", "stackable/cash/chn_490704349.stk"),
            (490704350, "[booster selection]", "stackable/cash/chn_490704350.stk"),
            (490704351, "[booster selection]", "stackable/cash/chn_490704351.stk"),
            (490704352, "[booster selection]", "stackable/cash/chn_490704352.stk"),
            // Verified recipe inputs, outputs and the six possible rewards of 10087835.
            (10087830, "[material]", "stackable/10087001/10087830.stk"),
            (10090088, "[material]", "stackable/10090001/10090088.stk"),
            (10015726, "[expert town potion]", "stackable/10015001/10015726.stk"),
            (10087831, "[waste]", "stackable/10087001/10087831.stk"),
            (10087832, "[waste]", "stackable/10087001/10087832.stk"),
            (10087833, "[waste]", "stackable/10087001/10087833.stk"),
            (10087834, "[waste]", "stackable/10087001/10087834.stk"),
            (10087835, "[upgradable legacy]", "stackable/10087001/10087835.stk"),
            (10090079, "[etc]", "stackable/10090001/10090079.stk"),
            (10090080, "[etc]", "stackable/10090001/10090080.stk"),
            (10090081, "[etc]", "stackable/10090001/10090081.stk"),
            (10090082, "[etc]", "stackable/10090001/10090082.stk"),
            (10090083, "[etc]", "stackable/10090001/10090083.stk"),
            (10090085, "[etc]", "stackable/10090001/10090085.stk"),
            (10090086, "[etc]", "stackable/10090001/10090086.stk"),
            (10090087, "[etc]", "stackable/10090001/10090087.stk"),
            (10090089, "[booster]", "stackable/10090001/10090089.stk"),
            (10090090, "[booster]", "stackable/10090001/10090090.stk"),
            // Legacy selector candidates: expose them as possible deliveries, not offers.
            (490000569, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_ssword_490000569.stk"),
            (490000570, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_hsword_490000570.stk"),
            (490000571, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_club_490000571.stk"),
            (490000572, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_katana_490000572.stk"),
            (490000573, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_beamsword_490000573.stk"),
            (490000574, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_knuckle_490000574.stk"),
            (490000575, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_gauntlet_490000575.stk"),
            (490000576, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_claw_490000576.stk"),
            (490000577, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_tonfa_490000577.stk"),
            (490000578, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_boxglove_490000578.stk"),
            (490000579, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_revolver_490000579.stk"),
            (490000580, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_automatic_490000580.stk"),
            (490000581, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_bowgun_490000581.stk"),
            (490000582, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_musket_490000582.stk"),
            (490000583, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_hcannon_490000583.stk"),
            (490000584, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_spear_490000584.stk"),
            (490000585, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_rod_490000585.stk"),
            (490000586, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_pole_490000586.stk"),
            (490000587, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_staff_490000587.stk"),
            (490000588, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_broom_490000588.stk"),
            (490000589, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_cross_490000589.stk"),
            (490000590, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_rosary_490000590.stk"),
            (490000591, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_totem_490000591.stk"),
            (490000592, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_axe_490000592.stk"),
            (490000593, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_scythe_490000593.stk"),
            (490000594, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_dagger_490000594.stk"),
            (490000595, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_twinsword_490000595.stk"),
            (490000596, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_wand_490000596.stk"),
            (490000597, "[upgradable legacy]", "stackable/event/chn_event_20160126_dnf_friend/chn_epic_chakrawepon_490000597.stk"),
            // Secondary booster outputs; not sold individually.
            (10092766, "[waste]", "stackable/10092001/10092766.stk"),
            (10093749, "[etc]", "stackable/10093001/10093749.stk"),
            (10093753, "[booster selection]", "stackable/10093001/10093753.stk"),
            (10093754, "[booster selection]", "stackable/10093001/10093754.stk"),
            (10093757, "[etc]", "stackable/10093001/10093757.stk"),
            (490010274, "[random reward item]", "stackable/490010001/chn_490010274.stk"),
            (490010614, "[booster]", "stackable/490010001/chn_490010614.stk"),
            (490010698, "[booster]", "stackable/490010001/chn_490010698.stk"),
            (490010700, "[booster]", "stackable/490010001/chn_490010700.stk"),
            (490010711, "[material]", "stackable/490010001/chn_490010711.stk"),
            (490700358, "[random reward item]", "stackable/cash/chn_490700358.stk"),
            // Delivery dependencies only: no new standalone offer or override to a child item's price.
            (10008119, "[etc]", "stackable/cash/chn_20150827_blind_purchase/puregold_amplifying_scroll_10008119.stk"),
            (10008120, "[etc]", "stackable/cash/chn_20150827_blind_purchase/cargo_upgrade_ticket_10008120.stk"),
            (10008121, "[etc]", "stackable/cash/chn_20150827_blind_purchase/deed_8equipmentamplify_10008121.stk"),
            (490700006, "[etc]", "stackable/cash/chn_490700006.stk"),
            (490700005, "[etc]", "stackable/cash/chn_490700005.stk"),
            (490700004, "[material]", "stackable/cash/chn_490700004.stk"),
            (490000603, "[booster]", "stackable/event/chn_event_battleheros_20160126/chn_event_choisanggeub_hero_cardpack_490000603.stk"),
            (490700003, "[etc]", "stackable/cash/chn_490700003.stk"),
            (490700020, "[booster selection]", "stackable/cash/chn_490700020.stk"),
            (490004294, "[material]", "stackable/490004001/chn_490004294.stk"),
            (490004196, "[town and dungeon]", "stackable/490004001/chn_490004196.stk"),
            (490004197, "[etc]", "stackable/490004001/chn_490004197.stk"),
            (490004238, "[booster]", "stackable/490004001/chn_490004238.stk"),
            (490004292, "[booster]", "stackable/490004001/chn_490004292.stk"),
            (490004198, "[etc]", "stackable/490004001/chn_490004198.stk"),
            (490004200, "[material]", "stackable/490004001/chn_490004200.stk"),
            (490007295, "[material]", "stackable/490007001/chn_490007295.stk"),
            (490007308, "[booster]", "stackable/490007001/chn_490007308.stk"),
            (490007309, "[etc]", "stackable/490007001/chn_490007309.stk"),
            (490007298, "[waste]", "stackable/490007001/chn_490007298.stk"),
            (490007299, "[etc]", "stackable/490007001/chn_490007299.stk"),
            (490007307, "[town and dungeon]", "stackable/490007001/chn_490007307.stk"),
            (490007312, "[material]", "stackable/490007001/chn_490007312.stk"),
            (490007311, "[etc]", "stackable/490007001/chn_490007311.stk"),
            (490007313, "[expert town potion]", "stackable/490007001/chn_490007313.stk"),
            (490007316, "[booster]", "stackable/490007001/chn_490007316.stk"),
            (490007317, "[random reward item]", "stackable/490007001/chn_490007317.stk"),
            (490009256, "[material]", "stackable/490009001/chn_490009256.stk"),
            (490009257, "[waste]", "stackable/490009001/chn_490009257.stk"),
            (490009258, "[expert town potion]", "stackable/490009001/chn_490009258.stk"),
            (490009259, "[etc]", "stackable/490009001/chn_490009259.stk"),
            (490009260, "[booster]", "stackable/490009001/chn_490009260.stk"),
            (490009261, "[booster selection]", "stackable/490009001/chn_490009261.stk"),
            (490009262, "[town and dungeon]", "stackable/490009001/chn_490009262.stk"),
            (490009263, "[material]", "stackable/490009001/chn_490009263.stk"),
            (490009264, "[booster]", "stackable/490009001/chn_490009264.stk"),
            (10303468, "[waste]", "stackable/10303001/10303468.stk"),
            (10303488, "[material]", "stackable/10303001/10303488.stk"),
            (10305281, "[material]", "stackable/10305001/10305281.stk"),
            (10305295, "[waste]", "stackable/10305001/10305295.stk"),
            (490702726, "[material]", "stackable/cash/chn_490702726.stk"),
            (490702737, "[waste]", "stackable/cash/chn_490702737.stk"),
            (10160602, "[waste]", "stackable/10160001/10160602.stk"),
            (10162061, "[waste]", "stackable/10162001/10162061.stk"),
            (10304656, "[waste]", "stackable/10304001/10304656.stk"),
            (10304657, "[waste]", "stackable/10304001/10304657.stk"),
            (10306810, "[waste]", "stackable/10306001/10306810.stk"),
            (10307222, "[waste]", "stackable/10307001/10307222.stk"),
            (10308003, "[waste]", "stackable/10308001/10308003.stk"),
            (10308326, "[waste]", "stackable/10308001/10308326.stk"),
            (10309786, "[waste]", "stackable/10309001/10309786.stk"),
            (10309787, "[waste]", "stackable/10309001/10309787.stk"),
            (10310174, "[waste]", "stackable/10310001/10310174.stk"),
            (10311692, "[waste]", "stackable/10311001/10311692.stk"),
            (10312275, "[waste]", "stackable/10312001/10312275.stk"),
            (490010291, "[waste]", "stackable/490010001/chn_490010291.stk"),
            (490011608, "[waste]", "stackable/490011001/chn_490011608.stk"),
            (490011609, "[waste]", "stackable/490011001/chn_490011609.stk"),
            (490011610, "[waste]", "stackable/490011001/chn_490011610.stk"),
            (490011611, "[waste]", "stackable/490011001/chn_490011611.stk"),
            (490013037, "[waste]", "stackable/490013001/chn_490013037.stk"),
            (490013038, "[waste]", "stackable/490013001/chn_490013038.stk"),
            (490005476, "[waste]", "stackable/490005001/chn_490005476.stk"),
            (490013318, "[waste]", "stackable/490013001/chn_490013318.stk"),
            (490000310, "[material]", "stackable/event/chn_event_20160114_atswordman_ready/chn_piece_490000310.stk"),
            (490000311, "[booster]", "stackable/event/chn_event_20160114_atswordman_ready/chn_2_clear_box_490000311.stk"),
            (490000312, "[booster]", "stackable/event/chn_event_20160114_atswordman_ready/chn_levelup_box_490000312.stk"),
            (490000313, "[booster]", "stackable/event/chn_event_20160114_atswordman_ready/chn_potion_box_490000313.stk"),
            (490000314, "[booster]", "stackable/event/chn_event_20160114_atswordman_ready/chn_bojo_box_490000314.stk"),
            (490000315, "[booster]", "stackable/event/chn_event_20160114_atswordman_ready/chn_magic_box_490000315.stk"),
            (490000316, "[booster]", "stackable/event/chn_event_20160114_atswordman_ready/chn_silver_box_490000316.stk"),
            (490000317, "[etc]", "stackable/event/chn_event_20160114_atswordman_ready/chn_2job_clear_490000317.stk"),
            (490000318, "[etc]", "stackable/event/chn_event_20160114_atswordman_ready/chn_levelup_490000318.stk"),
            (490000319, "[waste]", "stackable/event/chn_event_20160114_atswordman_ready/chn_hp_mp_490000319.stk"),
            (490000741, "[booster]", "stackable/event/chn_event_20160310_knight_2nd/chn_2_clear_box_490000741.stk"),
            (490000742, "[etc]", "stackable/event/chn_event_20160310_knight_2nd/chn_2job_clear_490000742.stk"),
            (490000743, "[booster]", "stackable/event/chn_event_20160310_knight_2nd/chn_levelup_box_490000743.stk"),
            (490000744, "[etc]", "stackable/event/chn_event_20160310_knight_2nd/chn_levelup_490000744.stk"),
            (490000747, "[booster]", "stackable/event/chn_event_20160310_knight_2nd/chn_magic_box_490000747.stk"),
            (490000748, "[booster]", "stackable/event/chn_event_20160310_knight_2nd/chn_bojo_box_490000748.stk"),
            (490000749, "[material]", "stackable/event/chn_event_20160310_knight_2nd/chn_piece_490000749.stk"),
            (490009905, "[material]", "stackable/490009001/chn_490009905.stk"),
            (490011658, "[material]", "stackable/490011001/chn_490011658.stk"),
            (490009899, "[waste]", "stackable/490009001/chn_490009899.stk"),
            (490011632, "[waste]", "stackable/490011001/chn_490011632.stk")
        };
        var fixedPackages = MemoryTickets.Where(pair => pair.Value.Scope == MemoryScope.FixedPackage)
            .Select(pair => (pair.Key, "[usable cera package]", pair.Value.Path));
        var boosters = MemoryTickets.Where(pair => pair.Value.Scope == MemoryScope.ArchiveBooster)
            .Select(pair => (pair.Key, "[booster]", pair.Value.Path));
        var selections = MemoryTickets.Where(pair => pair.Value.Scope == MemoryScope.ArchiveSelection)
            .Select(pair => (pair.Key, "[booster selection]", pair.Value.Path));
        foreach (var (id, type, path) in archived.Concat(fixedPackages).Concat(boosters).Concat(selections))
        {
            int key = checked((int)id);
            if (primary.ContainsKey(key) || !secondary.TryGetValue(key, out var relative) || live.Documents.Resolve("stackable",relative) != path ||
                live.Documents.Index("equipment").ContainsKey(key) || live.Documents.Index("equipment_expire").ContainsKey(key) ||
                !live.Source.Contains(path) || SqliteAccountMaterialStore.Contains(id))
                throw new InvalidDataException($"Unexpected archived exchange index: {id}");
            var doc = live.Documents.Script(path);
            var tokens = doc.GetProperty("tokens");
            var candidate = new PvfContentRecord(id,path,doc.GetProperty("sha256").GetString()!,DNF115CN.Pvf.PvfDocuments.Sections(tokens),tokens);
            if (PvfStackableInventoryRules.Read(candidate).Type != type) throw new InvalidDataException($"Unexpected archived exchange type: {id}");
            var current = shop.Stackable(id) ?? shop.RegisterCurrentPvfStackable(id,path);
            if (current.Path != path || current.Sha256 != candidate.Sha256) throw new InvalidDataException($"Conflicting archived exchange item: {id}");
        }
        foreach(var id in new uint[]{490011343,10353529})
        {
            var path=id==490011343 ? "stackable/490011001/chn_490011343.stk" : "stackable/10353001/10353529.stk";
            int key=checked((int)id);
            bool present=secondary.TryGetValue(key,out var relative);
            if(primary.ContainsKey(key) || present!=(id==490011343) || (present && live.Documents.Resolve("stackable",relative!)!=path)
                || live.Documents.Index("equipment").ContainsKey(key) || live.Documents.Index("equipment_expire").ContainsKey(key)
                || !live.Source.Contains(path) || SqliteAccountMaterialStore.Contains(id))
                throw new InvalidDataException($"Unexpected material index: {id}");
            var doc=live.Documents.Script(path);var tokens=doc.GetProperty("tokens");
            var candidate=new PvfContentRecord(id,path,doc.GetProperty("sha256").GetString()!,DNF115CN.Pvf.PvfDocuments.Sections(tokens),tokens);
            if(PvfStackableInventoryRules.Read(candidate).Type!="[material]")throw new InvalidDataException($"Unexpected material type: {id}");
            var current=shop.Stackable(id)??shop.RegisterCurrentPvfStackable(id,path);
            if(current.Path!=path || current.Sha256!=candidate.Sha256)throw new InvalidDataException($"Conflicting material: {id}");
        }
    }

    public WindowOutcome ExecuteEvent(long account,long character,string[] args,Action selected)
    {
        selected();
        if(args.Length==0 || args[0]!="!eventshop" || characters.Find(account,character) is not { TutorialCompleted:true } role)return InvalidEvent;
        if(args.Length==1)return new(true,"[活动兑换·单机] !eventshop 1组～4组 材料兑换，5～6组 外观，7组 礼包，8～11组 外观礼包，12组 材料补给，13组 材料礼包，14组 共用材料，常规每月1次。15组 90级自选与通关挑战，16组 表情与字体材料，17组 女鬼剑与守护者材料，18～19组 外观券，20组 字体材料，21～29组 固定礼包，30～32组 活动盒，33组 自选盒，34组 配方，35组 活动盒，36组 战舰字体券（86级），37组 图纸材料，38组 万圣节图纸，39组 情人节与圣诞图纸。!eventshop 编号 预览；自选盒10358635用表情券490034515，水晶盒490026353，药剂8120用 !eventshop mix 换药。");
        if(args[1]=="mix")return PharmacyTrade(role,args,selected);
        if(args[1]=="490026353")return CrystalExchange(account,character,args,selected);
        if (args.Length == 2 && args[1] == "39组")
            return new(true,"[活动兑换·单机] 情人节图纸7184，材料7090～7096依次3/3/3/6/6/3/3；圣诞图纸7285，材料7287×6。每种1金币，账号每月限1次。产物仅通过合成取得。");
        if (args.Length == 2 && args[1] == "38组")
            return new(true,"[活动兑换·单机] 万圣节图纸7711～7724各1张，材料7725×700。每种1金币，账号每月限1次。每张用50份材料合成对应礼包，产物不直接出售。");
        if (args.Length == 2 && args[1] == "37组")
            return new(true,"[活动兑换·单机] 39级图纸材料，每种账号每月限1：3243×100需1000金，3244×25需250金，3245×10需100金，共享3262×250需100000金。图纸另向NPC26购买。");
        if (args.Length == 2 && args[1] == "34组")
            return new(true,"[活动兑换·单机] 材料每种1金币，账号每月限1：10087830×5 换10087835；10090088×330 可换10090079～87、10090089、10090090。按物品编号预览原价。");
        if (args.Length == 2 && args[1] == "33组")
        {
            var ids = MemoryTickets.Where(x => x.Value.Scope == MemoryScope.ArchiveSelection && x.Value.Page == 33)
                .Select(x => x.Key).OrderBy(x => x);
            return new(true,$"[活动兑换·单机] 自选盒33组，1金币，每种账号每月限1：{string.Join("、",ids)}。");
        }
        if (args.Length == 2 && args[1] is "30组" or "31组" or "32组" or "35组")
        {
            int page = int.Parse(args[1].AsSpan(0, 2), CultureInfo.InvariantCulture);
            var ids = MemoryTickets.Where(x => x.Value.Scope == MemoryScope.ArchiveBooster && x.Value.Page == page)
                .Select(x => x.Key).OrderBy(x => x);
            string mode = page == 30 ? "随机" : "固定";
            return new(true,$"[活动兑换·单机] {mode}活动盒{page}组，1金币，每种账号每月限1：{string.Join("、",ids)}。");
        }
        if (args.Length == 2 && args[1] is "21组" or "22组" or "23组" or "24组" or "25组" or "26组" or "27组" or "28组" or "29组")
        {
            int page = int.Parse(args[1].AsSpan(0, 2), CultureInfo.InvariantCulture);
            var ids = MemoryTickets.Where(x => x.Value.Scope == MemoryScope.FixedPackage && x.Value.Page == page)
                .Select(x => x.Key).OrderBy(x => x);
            return new(true,$"[活动兑换·单机] 固定礼包{page}组，1金币，每种账号每月限1：{string.Join("、",ids)}。");
        }
        if (args.Length == 2 && args[1] == "20组")
            return new(true,"[活动兑换·单机] 字体材料，1金币，每种账号每月限1：10303488×2018换10303468，10305281×300分3次换10305295，490702726×2换490702737。原累计限1/3/1。");
        if (args.Length == 2 && args[1] is "18组" or "19组" or "36组")
        {
            int page = int.Parse(args[1].AsSpan(0, 2), CultureInfo.InvariantCulture);
            var ids = MemoryTickets.Where(x => x.Value.Page == page).Select(x => x.Key).OrderBy(x => x);
            return new(true,$"[活动兑换·单机] 外观券{page}组，1金币，同款账号每月限1，使用后30天：{string.Join("、",ids)}。");
        }
        if (args.Length == 2 && args[1] == "17组")
            return new(true,"[活动兑换·单机] 职业材料，1金币，每种账号每月限1：女鬼剑490000310×225（商店1265），守护者490000749×160（商店1269）。原价与限购不变。");
        if (args.Length == 2 && args[1] == "16组")
            return new(true,"[活动兑换·单机] 表情与字体材料，1金币，每种账号每月限1：490009905×100换购490009899，490011658×10换购490011632。原商店累计限1/2。");
        if (args.Length == 2 && args[1] == "15组")
            return new(true,"[活动兑换·单机] 90级自选490008740，1金币，账号累计1。子物开封1000万金币。!eventshop trial 查单机通关挑战。");
        if (args[1] == "trial")
        {
            if (args.Length != 2 && !(args.Length == 3 && args[2] == "claim")) return InvalidEvent;
            var award = inventory.PersistenceStore.VeteranMilestone(account,character,args.Length == 3,selected);
            return award.Status switch
            {
                SqliteInventoryStore.VeteranStatus.Ineligible => new(false,"[活动兑换] 单机通关挑战需要90级。"),
                SqliteInventoryStore.VeteranStatus.Progress => new(false,$"[活动兑换] 单机通关挑战 {award.Runs}/10，普通副本需击杀、拾取并通关，账号一次1000万金币。"),
                SqliteInventoryStore.VeteranStatus.Ready => new(true,"[活动兑换] 单机通关挑战 10/10，账号一次1000万金币，输入 !eventshop trial claim 领取。"),
                SqliteInventoryStore.VeteranStatus.Paid => new(true,"[活动兑换] 单机通关挑战完成，已领取1000万金币。",true),
                SqliteInventoryStore.VeteranStatus.Claimed => new(true,"[活动兑换记录] 单机通关挑战账号已领取，不重复发放。"),
                _ => new(false,"[活动兑换] 钱包空间不足，未领取。")
            };
        }
        if (args.Length == 2 && args[1] == "14组")
        {
            var lots = MemoryTickets.Where(x => x.Value.Scope == MemoryScope.CommonLot).OrderBy(x => x.Key)
                .Select(x => $"{x.Key}×{x.Value.Units}");
            return new(true, "[活动兑换·单机] 回忆铺共用材料，1金币，每种账号每月限1：" + string.Join("、", lots));
        }
        if (args.Length == 2 && args[1] == "13组")
        {
            var bundles = MemoryTickets.Where(x => x.Value.Scope == MemoryScope.SupplyBox).OrderBy(x => x.Key)
                .Select(x => $"{x.Key}×{x.Value.Units}");
            return new(true, "[活动兑换·单机] 回忆铺材料礼包，1金币，每种账号每月限1：" + string.Join("、", bundles));
        }
        if (args.Length == 2 && args[1] == "12组")
        {
            var lots = MemoryTickets.Where(x => x.Value.Scope == MemoryScope.Material).OrderBy(x => x.Key)
                .Select(x => $"{x.Key}×{x.Value.Units}");
            return new(true, "[活动兑换·单机] 回忆铺材料，1金币，每种账号每月限1：" + string.Join("、", lots));
        }
        if (args.Length == 2 && args[1] is "8组" or "9组" or "10组" or "11组")
        {
            int page = int.Parse(args[1].AsSpan(0, args[1].Length - 1), CultureInfo.InvariantCulture);
            var boxes = MemoryTickets.Where(x => x.Value.Scope is MemoryScope.TicketBox or MemoryScope.TicketChoice)
                .Select(x => x.Key).OrderBy(id => id).Skip((page - 8) * 7).Take(7);
            return new(true, "[活动兑换·单机] 回忆铺外观礼包，1金币，每种账号每月限1：" + string.Join("、", boxes));
        }
        if(args.Length==2 && args[1]=="7组")
            return new(true,"[活动兑换·单机] 回忆铺礼包，1金币，每种账号每月限1："+string.Join("、",MemoryTickets.Where(x=>x.Value.Scope==MemoryScope.Package).Select(x=>x.Key).OrderBy(x=>x)));
        if(args.Length==2 && args[1] is "5组" or "6组")
            return new(true,"[活动兑换·单机] 回忆铺，1金币，同款账号每月限1："+string.Join("、",MemoryTickets.Where(x=>x.Value.Page==0 && (x.Value.Scope is MemoryScope.Character or MemoryScope.Account or MemoryScope.Background)).Select(x=>x.Key).OrderBy(x=>x).Skip((args[1][0]-'5')*6).Take(6)));
        if(uint.TryParse(args[1],NumberStyles.None,CultureInfo.InvariantCulture,out uint memoryId) && MemoryTickets.ContainsKey(memoryId))
            return MemoryPurchase(role,memoryId,args,selected);
        if(args.Length==2 && args[1] is "1组" or "2组" or "3组" or "4组")
            return new(true,"[活动兑换·单机] "+string.Join("、",EventOffers.Keys.OrderBy(x=>x).Skip((args[1][0]-'1')*5).Take(5)));
        if(args.Length is not (2 or 3) || !uint.TryParse(args[1],NumberStyles.None,CultureInfo.InvariantCulture,out var id)
            || args[1]!=id.ToString(CultureInfo.InvariantCulture))return InvalidEvent;
        bool selection=id==PricedSelectionId;
        bool recipe=RecipeOffers.ContainsKey(id);
        var offer=selection?PricedSelection:EventOffers.GetValueOrDefault(id) ?? StyleOffers.GetValueOrDefault(id) ?? RecipeOffers.GetValueOrDefault(id);
        if(offer==null)return InvalidEvent;
        bool commit=args.Length==3;string supplied=commit?args[2]:"";
        if(commit && (supplied.Length!=16 || !supplied.All(char.IsAsciiHexDigitUpper)))return InvalidEvent;
        var prefix=FormattableString.Invariant($"event-ticket-v1:{character}:{id}:");
        var key=prefix+supplied;var identity=Encoding.ASCII.GetBytes(key);
        WindowOutcome Replay()=>new(true,$"[活动兑换记录] {id} ×1 已兑换，不重复扣除。",true,Value:(int)id);
        uint maximum = id == 10305295 ? 3u : 1u;
        WindowOutcome Full()=>new(false,$"[活动兑换] {id} 账号累计限兑{maximum}次，未扣除。");
        if(commit && purchases.FindPurchase(account,character,key,identity) is { } saved)
        {
            selected();return saved.Status==CashShopStatus.Replayed?Replay():InvalidEvent;
        }
        var item=shop.Stackable(id);var material=shop.Stackable(offer.Source);
        if(item==null || item.Path!=offer.Path || material==null || material.Path!=offer.MaterialPath
            || PvfStackableInventoryRules.Read(material).Type!=(selection?"[waste]":"[material]") || SqliteAccountMaterialStore.Contains(offer.Source))return InvalidEvent;
        if ((recipe || StyleOffers.ContainsKey(id)) && !calendar.ReadItemDates(material).MayUse(time.GetUtcNow())) return InvalidEvent;
        var dates=calendar.ReadItemDates(item);var rule=PvfConsumableRules.Read(item,false);
        var price=Cn115NpcPurchase.MaterialCosts(item,1,purchaseLimitHandled:true);
        var limit=Cn115NpcPurchase.DailyLimit(item,1,null,localCalendar:calendar);
        if(!dates.MayUse(time.GetUtcNow()) || role.Level<rule.MinimumLevel ||
            (recipe ? !RecipeTerms(id,item,offer) : rule.Type!=(selection?"[booster selection]":"[waste]") || rule.MinimumLevel!=1)
            || !rule.Jobs.SequenceEqual(new[]{"[all]"}) || price==null || price.Count!=1 || price.GetValueOrDefault(offer.Source)!=offer.Cost)return InvalidEvent;
        if(recipe)
        {
            if(limit!=null) return InvalidEvent;
        }
        else if(selection)
        {
            if(limit!=null || item.Sections.TryGetProperty("[price]",out _) || item.Sections.TryGetProperty("[purchase limit]",out _) ||
                !calendar.ReadItemDates(material).MayUse(time.GetUtcNow()) || PvfPackageCosts.Read(item,1).Length!=0)return InvalidEvent;
            var table=new PvfSelectionTable(item);
            if(table.Categories.Length!=1 || table.Categories[0]!=(0,0) || table.RequiredCount(0,0)!=1 ||
                !table.Candidates(0,0).Select(x=>x.Item).SequenceEqual(new uint[]{10358636,10358637,10358639,10358638}) ||
                table.Candidates(0,0).Any(x=>x.Count!=1 || shop.Stackable(x.Item)==null))return InvalidEvent;
        }
        else
        {
            if(limit is not {AccountWide:true,Window:"npc:accumulate",Quantity:1} || limit.Maximum!=maximum || limit.LimitCommodity!=id)return InvalidEvent;
            if(purchases.NpcPurchaseLimits(account,character).Any(x=>x.ScopeCharacter==0 && x.Item==id && x.Window==limit.Window && x.Quantity>=limit.Maximum))return Full();
        }
        Cn115NpcPurchase.Payment payment;
        try
        {
            payment=Cn115NpcPurchase.Plan(item,1,inventory.MaterialItems(role),new Dictionary<uint,uint>(),shop,neverExpire:false,localCalendar:calendar);
        }
        catch(InvalidDataException)
        {
            return new(false,$"[活动兑换] {id} ×1 需要可用材料 {offer.Source} ×{offer.Cost}，未扣除。");
        }
        if(payment.Gold!=0 || payment.Limit!=limit || payment.Materials is not { } materials || materials.Shared.Count!=0 || materials.Items.Count==0
            || materials.Items.Any(m=>m.Before.Item!=offer.Source))return InvalidEvent;
        var code=Code(account,character,id,offer.Source,offer.Cost,materials,purchases.ReceiptCount(account,prefix),"event-ticket-v1");
        if(commit && supplied!=code)return InvalidEvent;
        var plan=shop.Plan(payment.Remaining,new[]{(id,1u)});
        if(plan==null)return new(false,"[活动兑换] 背包没有足够空间，未扣除。");
        if(!commit)return new(true,$"[活动兑换] {offer.Source} ×{offer.Cost} 换 {id} ×1，确认：!eventshop {id} {code}",Code:code);
        void Verify()
        {
            selected();var now=time.GetUtcNow();
            if(!dates.MayUse(now) || (selection || recipe || StyleOffers.ContainsKey(id)) && !calendar.ReadItemDates(material).MayUse(now))throw new InvalidDataException("Exchange time changed");
        }
        var result=purchases.Purchase(account,character,key,id,0,plan.NewItems,stackUpdates:plan.Updates,limit:limit,
            requestIdentity:identity,materials:materials,ensureCurrentSelection:Verify);
        return result.Status switch
        {
            CashShopStatus.Applied=>new(true,$"[活动兑换] 已用 {offer.Source} ×{offer.Cost} 换取 {id} ×1。",true,Value:(int)id),
            CashShopStatus.Replayed=>Replay(),
            CashShopStatus.PurchaseLimit=>Full(),
            _=>new(false,"[活动兑换] 物品状态变化，请重新预览。")
        };
    }
}
