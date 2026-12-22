using System;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Build every debit against the original snapshot before touching storage.
    internal CharRow[] StartRaidParty(CharRow[] rows, byte kind, DateTimeOffset now, long[] preyTickets = null)
    {
        if (rows.Length == 0 || rows.Any(r => r == null) ||
            rows.Select(r => r.Id).Distinct().Count() != rows.Length ||
            rows.Select(r => r.AccountId).Distinct().Count() != rows.Length ||
            (kind == 9 && preyTickets?.Length != rows.Length)) return null;

        var plans = new string[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            (string state, long ticket, int cost) = kind switch
            {
                8 => (PlanOzmaEntry(row, now), OzmaRun.EntryCostItem, OzmaRun.EntryCostCount),
                9 when preyTickets[i] is PreyRun.EntryCostItem or PreyRun.EntryCostItemGuide =>
                    (PlanPreyEntry(row, now), preyTickets[i], PreyRun.EntryCostCount),
                10 => (PlanSiroccoRaidEntry(row, now), SiroccoDungeons.EntryCostItem, SiroccoDungeons.EntryCostCount),
                12 => (PlanCosmoFiendEntry(row, now), CosmoFiendWarRun.EntryCostItem, CosmoFiendWarRun.EntryCostCount),
                _ => ((string)null, 0L, 0)
            };
            if (state == null) return null;
            plans[i] = PlanSpendItem(row with { StateJson = state }, ticket, cost);
        }
        return CommitSpecialParty(rows, plans);
    }
}
