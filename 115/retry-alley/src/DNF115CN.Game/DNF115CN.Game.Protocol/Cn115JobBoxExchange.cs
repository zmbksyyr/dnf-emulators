#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115CreatedItemExchange
{
    // [SERVER_POLICY] Cost of one of each original offer. No box, result, draw or
    // original quota is issued here; the NPC sale and package opening remain separate.
    private static readonly uint[] SwordBoxes = [490000311, 490000312, 490000313, 490000314, 490000315, 490000316];
    private static readonly uint[] KnightBoxes = [490000741, 490000743, 490000747, 490000748];

    private bool CanSupplyJobLot(CharacterRecord role, PvfContentRecord material, uint units, DateTimeOffset now)
    {
        uint materialId = checked((uint)material.Id);
        string? job = inventory.JobToken(role);
        var ids = (materialId, job) switch
        {
            (490000310, "[at swordman]") => SwordBoxes,
            (490000749, "[knight]") => KnightBoxes,
            _ => null
        };
        var rule = PvfStackableInventoryRules.Read(material);
        if (ids == null || rule.AccountCommon || SqliteAccountMaterialStore.Contains(materialId) ||
            material.Sections.TryGetProperty("[purchase limit]", out _) || shop.Destination(materialId).Space != 0) return false;
        var limits = purchases.NpcPurchaseLimits(role.AccountId, role.Id);
        uint total = 0;
        bool available = false;
        foreach (uint id in ids)
        {
            var box = shop.Stackable(id);
            if (box == null || !calendar.ReadItemDates(box).MayUse(now)) return false;
            var use = PvfConsumableRules.Read(box, false);
            if (use.Type != "[booster]" || use.Jobs.Length != 1 || use.Jobs[0] != job || role.Level < use.MinimumLevel) return false;
            var cap = Cn115NpcPurchase.DailyLimit(box, 1, null, localCalendar:calendar);
            var cost = Cn115NpcPurchase.MaterialCosts(box, 1, purchaseLimitHandled:cap != null);
            if (cost == null || cost.Count != 1 || !cost.TryGetValue(materialId, out uint price) || price == 0) return false;
            total = checked(total + price);
            if (cap == null) available = true;
            else
            {
                if (!cap.AccountWide || cap.Window != "npc:accumulate" || cap.LimitCommodity != id) return false;
                if (!limits.Any(x => x.ScopeCharacter == 0 && x.Item == id && x.Window == cap.Window && x.Quantity >= cap.Maximum)) available = true;
            }
        }
        return available && units == total;
    }
}
