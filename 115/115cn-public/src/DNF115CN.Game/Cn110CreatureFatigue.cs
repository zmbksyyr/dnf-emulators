using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110CreatureFatigue
{
    // Native b36d60 / composition callback 1933780. The caller supplies actual charged fatigue.
    public static CreatureExperienceGrant? Prepare(SqliteCreatureStore store, Cn115Inventory inventory,
        PvfCreatureGrowthCatalog catalog, CharacterRecord character, uint amount, DateTimeOffset now)
    {
        if (amount == 0) return null;
        var item = inventory.Items(character).SingleOrDefault(i => i.Address == new ItemAddress(3, 26) &&
            catalog.Find(i.Item) is { Egg: false });
        if (item == null || item.State.Length != 212 ||
            Cn115ItemExpiration.IsExpired(item.State, null, now, inventory.ItemsNeverExpire)) return null;
        var rule = catalog.Find(item.Item)!;
        var state = store.Ensure(character.AccountId, character.Id,
            [new CreatureIdentity(item.Instance, item.Item, rule.InitialExperience)])[item.Instance];
        if (state.Satiety == 0 || state.Experience >= rule.MaximumExperience) return null;
        return new(item.Instance, item.Item, amount, rule.MaximumExperience) { ExpectedItem = item };
    }

    sealed class Observed
    {
        public long Character;
        public long Instance;
        public uint Experience;
    }
    static readonly ConditionalWeakTable<GameConnectionState, Observed> observed = new();

    // Publish only committed changes. Notification is deliberately separate from awarding.
    public static async Task ObserveAsync(GameConnectionState c, CharacterRecord character,
        InventoryItemRecord? worn, CreatureState? state, Cn115Creatures creatures, CancellationToken ct)
    {
        var previous = observed.GetOrCreateValue(c);
        if (worn == null || state == null)
        {
            previous.Character = character.Id; previous.Instance = 0; previous.Experience = 0; return;
        }
        if (previous.Character == character.Id && previous.Instance == worn.Instance && previous.Experience == state.Experience) return;
        var stamp = c.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id) return;
        await creatures.SendGrowthAsync(c, character, ct);
        if (!c.Session.Owns(stamp)) return;
        previous.Character = character.Id; previous.Instance = worn.Instance; previous.Experience = state.Experience;
    }
}
