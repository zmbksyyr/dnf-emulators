using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Fatigue
{
    // Native c56f30: preserve nominal cost, discount only the unavailable tail.
    // Minimum zero deliberately permits finishing an already admitted run.
    public CharacterFatigueConsumption? QuoteOrdinary(long account, long character,
        ushort cost, ushort minimum, DateTimeOffset now, DungeonAccessSettings? frozenAccess = null)
    {
        if (cost == 0) throw new ArgumentOutOfRangeException(nameof(cost));
        ushort bonus = Bonus(account, now);
        DungeonAccessSettings? access = frozenAccess ?? GmDrops?.Access;
        var quote = new CharacterFatigueConsumption(store.Find(account, character), Day(now),
            checked((ushort)(limit + bonus)), cost)
        {
            BonusLimit = bonus,
            Waived = access?.InfiniteFatigue == true
        };
        if (!quote.Waived)
        {
            if (quote.Available < minimum) return null;
            quote = quote with { Discount = checked((ushort)(cost - Math.Min(cost, quote.Available))) };
        }
        if (SqliteFatigueStore.Project(quote) == null) return null;
        quote.CreatureExperience = ResolveCreatureExperience(account, character, quote);
        return quote;
    }
}

// Native 10091a0/1009450/1009490. Generic adventure entry only; dedicated
// admission services keep their own fatigue rules and receipts.
public sealed class Cn110OrdinaryFatigue(PvfGameContent content, SqliteInventoryStore items,
    Cn115Fatigue fatigue, Cn115FatigueOptions options)
{
    public sealed record Rule(ushort Cost, ushort Minimum, bool WholeDungeon);
    private readonly ConcurrentDictionary<uint, Rule> rules = new();

    public Rule? Find(QuestAdventureProfile profile)
    {
        if (profile.IsWeiyang || profile.IsPractice ||
            profile.IsBoostUpTraining || profile.IsTrainingRoom) return null;
        if (profile.Id is 100004136 or 100004137)
        {
            var moonRule = rules.GetOrAdd(profile.Id, _ =>
            {
                const string moonPath = "contents/2025/moonlake/etc/moonlake.cos";
                if (!content.Source.Contains(moonPath)) return new Rule(0, 0, false);
                int need = PvfSpecialFields.OptionalInteger(content.Source.Read(moonPath), "need fatigue") ?? 0;
                return need > 0 ? new Rule(checked((ushort)need), checked((ushort)need), WholeDungeon: true) : new Rule(0, 0, false);
            });
            return moonRule.Cost == 0 ? null : moonRule;
        }
        if (profile.NoFatigue) return null;
        var rule = rules.GetOrAdd(profile.Id, id =>
        {
            var index = content.Documents.Index("dungeon");
            var tokens = content.Source.Read(content.Documents.Resolve("dungeon", index[checked((int)id)]));
            bool Has(string label) => tokens.Any(t => t.Kind == 3 && t.Label == label);
            ushort Scalar(string label, ushort fallback) => checked((ushort)(PvfSpecialFields.OptionalInteger(tokens, label) ?? fallback));
            if (Has("no fatigue") || Has("use fatigue only first enter") || Has("tournament round fatigue"))
                return new Rule(0, 0, false);
            bool whole = Has("use fatigue only start dungeon");
            ushort cost = whole ? Scalar("use fatigue only start dungeon", 0) : Scalar("room use fatigue", options.OrdinaryRoomCost);
            ushort minimum = Scalar("enter without fatigue", 0) != 0 ? (ushort)0 : Scalar("minimum enter fatigue", options.OrdinaryMinimumEntry);
            return new Rule(cost, minimum, whole);
        });
        return rule.Cost == 0 ? null : rule;
    }

    internal Cn110FrozenAccessSnapshot CaptureAccessSnapshot() =>
        QuestAdventureState.CaptureAccess(fatigue.GmDrops);

    public bool CanEnter(CharacterRecord player, Rule rule, DateTimeOffset now,
        DungeonAccessSettings? frozenAccess = null) =>
        fatigue.QuoteOrdinary(player.AccountId, player.Id, rule.Cost, rule.Minimum, now, frozenAccess) != null;

    public bool PayLoadedRoom(CharacterRecord player, QuestAdventureState run, DateTimeOffset now)
    {
        var rule = run.OrdinaryFatigue;
        if (rule == null) return true;
        if (!Guid.TryParseExact(run.RunId, "N", out _)) throw new InvalidDataException("Invalid ordinary fatigue run ID");
        if (run.FrozenAccess == null && !run.LegacySnapshotMissingFrozenAccess)
        {
            run.FrozenAccess = CaptureAccessSnapshot();
        }
        int room = rule.WholeDungeon ? 0 : run.Room;
        int layer = rule.WholeDungeon ? -1 : run.Layer;
        uint map = rule.WholeDungeon ? run.Profile.Rooms[0].Map.MapId : run.CurrentRoom.Map.MapId;
        var identity = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(identity, run.Profile.Id);
        BinaryPrimitives.WriteInt32LittleEndian(identity.AsSpan(4), room);
        BinaryPrimitives.WriteInt32LittleEndian(identity.AsSpan(8), layer);
        BinaryPrimitives.WriteUInt32LittleEndian(identity.AsSpan(12), map);
        string key = $"ordinary-{(rule.WholeDungeon ? "entry" : "room")}:{run.RunId}:{room}:{layer}";
        if (items.FindUse(player.AccountId, player.Id, key, identity) != null) return true;
        var charge = fatigue.QuoteOrdinary(player.AccountId, player.Id, rule.Cost,
            room == 0 && layer == -1 ? rule.Minimum : (ushort)0, now,
            run.FrozenAccess?.Access);
        if (charge == null) return false;
        return items.EnhanceOnce(player.AccountId, player.Id, key, identity, null, null,
            [], checked((uint)items.Gold(player.AccountId, player.Id)), 0, [], [1], fatigue: charge) != null;
    }
}
