using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110TutorialRewards
{
    private readonly Lazy<Dictionary<byte, (uint Item, uint Count)[]>> rules;
    private readonly SqliteInventoryStore store;
    private readonly Cn115Inventory inventory;
    private readonly Cn115ShopInventory delivery;

    public Cn110TutorialRewards(PvfGameContent live, SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery)
    {
        this.store = store;
        this.inventory = inventory;
        this.delivery = delivery;
        rules = new(() => Load(live.Documents));
    }

    // Native 145e590 and 145e8c0: author-supplied triples grouped by guide 1..101.
    private static Dictionary<byte, (uint, uint)[]> Load(PvfDocuments documents)
    {
        var sections = PvfTokens.Sections(documents.Source.Read("etc/(r)serverparameter.etc"));
        var entries = new List<(byte Guide, uint Item, uint Count)>();
        foreach (var section in sections.Where(s => s.Name == "escalade tutorial reward"))
        {
            var values = section.Integers;
            if (values.Length % 3 != 0) throw new InvalidDataException("Invalid tutorial reward table width");
            for (int i = 0; i < values.Length; i += 3)
            {
                if (values[i] is < 1 or > 101 || values[i + 1] <= 0 || values[i + 2] <= 0)
                    throw new InvalidDataException("Invalid tutorial reward row");
                entries.Add(((byte)values[i], (uint)values[i + 1], (uint)values[i + 2]));
            }
        }
        return entries.GroupBy(e => e.Guide).ToDictionary(g => g.Key, g => g.Select(e => (e.Item, e.Count)).ToArray());
    }

    public bool HasRule(byte guide) => rules.Value.ContainsKey(guide);

    public bool TryGrant(CharacterRecord owner, byte guide)
    {
        if (!rules.Value.TryGetValue(guide, out var rewards)) return false;
        string key = "ordinary:tutorial-guide:" + guide;
        if (store.HasCharacterGrant(owner.AccountId, owner.Id, key)) return true;
        var owned = inventory.Items(owner);
        var plan = delivery.Plan(owned, rewards, avatarLastSlot: inventory.AvatarLastSlot(owner));
        return plan != null && store.ApplyDungeonReward(owner.AccountId, owner.Id, key, owner.Experience, 0, owner.Level, 0,
            deliveries: plan.NewItems, stackUpdates: plan.Updates, expectedInventory: owned);
    }
}
