using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Only native C236/C603 repair; reuse the host PVF and main database.</summary>
public static class Cn115ExpertRepairRegistration
{
    public static void Attach(ICollection<IGameMessageHandler> handlers, PvfContentSource source,
        SqliteConnectionFactory database, ICharacterStore characters, Cn115Inventory inventory, IProtocolLog log)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(characters);
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(log);
        // Validate both keys before mutating the handler table. Never replace a
        // different handler or route through the unproved generic expert opcode.
        if (handlers.Any(h => h.Category == 1 && h.OpCode is Cn115ExpertRepairWire.Extraction or Cn115ExpertRepairWire.Enchant))
            throw new InvalidOperationException("Native expert repair opcode already registered");
        var selections = handlers.OfType<Cn115SelectCharacterHandler>().ToArray();
        if (selections.Any(h => h.ExpertMachines != null))
            throw new InvalidOperationException("Expert selection lifecycle already registered");
        var finishes = handlers.OfType<Cn115QuestFinishHandler>().ToArray();
        if (finishes.Any(h => h.ExpertMachines != null))
            throw new InvalidOperationException("Expert quest lifecycle already registered");
        var stores = new Cn115ExpertStores(new Cn115ExpertStoreStore(database), log)
        {
            Rules = new PvfExpertJobCatalog(source)
        };
        handlers.Add(new Cn115ExpertRepairHandler(Cn115ExpertRepairWire.Extraction, stores, characters, inventory, log));
        handlers.Add(new Cn115ExpertRepairHandler(Cn115ExpertRepairWire.Enchant, stores, characters, inventory, log));
        Cn115ExpertUpgradeRegistration.Attach(handlers, source, database, characters, log, inventory);
        foreach (var selection in selections) selection.ExpertMachines = stores;
        foreach (var finish in finishes) finish.ExpertMachines = stores;
    }

    /// <summary>Run only after authenticated C4 selection; never from a repair request.</summary>
    public static void InitializeSelected(Cn115ExpertStores stores, GameConnectionState connection, CharacterRecord character)
    {
        ArgumentNullException.ThrowIfNull(stores);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(character);
        if (connection.Disconnected.IsCancellationRequested
            || connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId != character.AccountId
            || connection.Session.SelectedCharacterId != character.Id) return;
        // Each existing store call rechecks character/account/job/level in its
        // transaction. Only the actual machine job can insert; ON CONFLICT does
        // not reset durability, charge gold, or grant another profession.
        stores.EnsureMachine(character.AccountId, character.Id, ExpertJobCn115.Enchant);
        stores.EnsureMachine(character.AccountId, character.Id, ExpertJobCn115.Extraction);
    }
}
