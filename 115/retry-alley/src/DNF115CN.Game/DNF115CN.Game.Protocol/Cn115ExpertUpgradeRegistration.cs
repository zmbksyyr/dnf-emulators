using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public static class Cn115ExpertUpgradeRegistration
{
    public static void Attach(ICollection<IGameMessageHandler> handlers, PvfContentSource source,
        SqliteConnectionFactory database, ICharacterStore characters, IProtocolLog log, Cn115Inventory? inventory = null)
    {
        if (handlers.Any(h => h.Category == 1 && h.OpCode == Cn115ExpertUpgradeWire.OpCode))
            throw new InvalidOperationException("C240 already registered");
        var catalog = new PvfExpertJobCatalog(source);
        var levels = new PvfExpertUpgradeRules(source);
        new Cn115ExpertStoreStore(database).EnsureSchema();
        Cn115ExpertShopStore.EnsureShopTables(database);
        var store = new Cn115ExpertUpgradeStore(database, catalog, levels);
        store.EnsureSchema();
        handlers.Add(new Cn115ExpertUpgradeHandler(store, characters, log, inventory));
    }
}
