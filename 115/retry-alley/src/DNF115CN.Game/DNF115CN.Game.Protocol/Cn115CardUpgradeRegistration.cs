#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public static class Cn115CardUpgradeRegistration
{
    public static void Attach(ICollection<IGameMessageHandler> handlers, PvfContentSource source,
        SqliteConnectionFactory database, ICharacterStore characters, Cn115Inventory inventory, IProtocolLog log,
        Cn115LocalActivityCalendar? localCalendar=null)
    {
        if (handlers.Any(h => h.Category == 1 && h.OpCode == CardUpgrade595Cn115.OpCode))
            throw new InvalidOperationException("C595 already registered");
        var store = new Cn115CardUpgradeStore(new SqliteInventoryStore(database), new Cn115CardUpgradeRules(new PvfContentStore(new PvfDocuments(source)),localCalendar));
        handlers.Add(new Cn115CardUpgradeHandler(store, characters, inventory, log));
    }
}
