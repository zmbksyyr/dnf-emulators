using System;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Build every debit against the original snapshot before touching storage.
    // tickets: optional per-member entry item, used when the raid mode picks a
    // guide/single ticket instead of the normal one (kinds 8 Ozma / 9 Prey /
    // 10 Sirocco / 12 Cosmo Fiend War).
    internal CharRow[] StartRaidParty(CharRow[] rows, byte kind, DateTimeOffset now, long[] tickets = null)
    {
        if (rows.Length == 0 || rows.Any(r => r == null) ||
            rows.Select(r => r.Id).Distinct().Count() != rows.Length ||
            rows.Select(r => r.AccountId).Distinct().Count() != rows.Length ||
            (kind == 9 && tickets?.Length != rows.Length) ||
            (tickets != null && tickets.Length != rows.Length)) return null;

        var plans = new string[rows.Length];
        var instance=Guid.NewGuid();
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if(ReadRaidDebit(row) is {} pending && pending.Process!=RaidProcess && pending.ExpiresAt>now.ToUnixTimeSeconds())return null;
            long order = tickets?[i] ?? 0;
            (string state, long ticket, int cost) = kind switch
            {
                8 when order is 0 or OzmaRun.EntryCostItem or OzmaRun.EntryCostItemGuide =>
                    (PlanOzmaEntry(row, now), order == 0 ? OzmaRun.EntryCostItem : order, OzmaRun.EntryCostCount),
                9 when order is PreyRun.EntryCostItem or PreyRun.EntryCostItemGuide =>
                    (PlanPreyEntry(row, now), order, PreyRun.EntryCostCount),
                10 when order is 0 or SiroccoDungeons.EntryCostItem or SiroccoDungeons.EntryCostItemGuide =>
                    (PlanSiroccoRaidEntry(row, now), order == 0 ? SiroccoDungeons.EntryCostItem : order, SiroccoDungeons.EntryCostCount),
                12 when order is 0 or CosmoFiendWarRun.EntryCostItem or CosmoFiendWarRun.EntryCostItemGuide =>
                    (PlanCosmoFiendEntry(row, now), order == 0 ? CosmoFiendWarRun.EntryCostItem : order, CosmoFiendWarRun.EntryCostCount),
                _ => ((string)null, 0L, 0)
            };
            if (state == null || ticket == 0) return null;
            plans[i] = PlanSpendItem(row with { StateJson = state }, ticket, cost);
            if(plans[i]==null)return null;
            plans[i]=RegisterRaidDebit(row,plans[i],kind,ticket,cost,instance,now);
        }
        return CommitSpecialParty(rows, plans);
    }
}
