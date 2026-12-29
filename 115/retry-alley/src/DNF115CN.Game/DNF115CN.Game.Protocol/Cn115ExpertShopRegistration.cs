using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Native C590/C591/C592 and transactional C235 ordinary-equipment service. Host owns authenticated selection and successful entity-delivery hooks.</summary>
public static class Cn115ExpertShopRegistration
{
    public static Cn115ExpertShopLifecycle Attach(ICollection<IGameMessageHandler> handlers,PvfContentSource source,
        SqliteConnectionFactory database,ICharacterStore characters,IProtocolLog log,Cn115Inventory? inventory=null,Cn115ShopInventory? delivery=null)
    {
        ArgumentNullException.ThrowIfNull(handlers);ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(database);ArgumentNullException.ThrowIfNull(characters);ArgumentNullException.ThrowIfNull(log);
        if(handlers.Any(h=>h.Category==1&&h.OpCode is Cn115ExpertShopWire.Open or Cn115ExpertShopWire.Query or Cn115ExpertShopWire.Close or Cn115ExpertShopDisjointWire.OpCode or Cn115ExpertEnchantWire.OpCode))
            throw new InvalidOperationException("Native expert shop opcode already registered");
        var catalog=new PvfExpertJobCatalog(source);
        var lifecycle=new Cn115ExpertShopLifecycle(new Cn115ExpertShopStore(database,catalog),log);
        var service=new Cn115ExpertShopDisjointStore(database,new SqliteInventoryStore(database),catalog);
        service.EnsureSchema();
        handlers.Add(new Cn115ExpertShopHandler(Cn115ExpertShopWire.Open,lifecycle,characters,log));
        handlers.Add(new Cn115ExpertShopHandler(Cn115ExpertShopWire.Close,lifecycle,characters,log));
        handlers.Add(new Cn115ExpertShopQueryHandler(lifecycle,characters,log));
        handlers.Add(new Cn115ExpertShopDisjointHandler(lifecycle,characters,log,service,inventory,delivery,new Cn115ExpertDisjointRules(catalog)));
        var enchant=new Cn115ExpertShopEnchantStore(database,new SqliteInventoryStore(database),catalog,new PvfExpertUpgradeRules(source));
        enchant.EnsureSchema();
        handlers.Add(new Cn115ExpertShopEnchantHandler(lifecycle,characters,log,enchant,inventory,delivery,
            new Cn115ExpertEnchantRules(new PvfExpertEnchantmentRecipes(source.Read("character/expertjob/enchanter.exj")),
                new PvfContentStore(new PvfDocuments(source)))));
        return lifecycle;
    }
}
