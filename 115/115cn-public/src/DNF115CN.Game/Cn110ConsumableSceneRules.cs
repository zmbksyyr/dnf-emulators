#nullable enable
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110ConsumableSceneRules(PvfDocuments documents)
{
    // Instance is pinned to the same PVF documents as the rest of the server;
    // no global cache that survives a resource change.
    private readonly ConcurrentDictionary<uint, bool> awakening = new();

    public bool IsAwakening(uint dungeon) => awakening.GetOrAdd(dungeon, id =>
    {
        if (id > int.MaxValue || !documents.Index("dungeon").TryGetValue((int)id, out string? relative))
            throw new InvalidDataException("Consumable dungeon identity has no current DGN");
        string path = documents.Resolve("dungeon", relative);
        // RVAs12a19f0/12a1b00: exact Kind3 token, not a substring of a description.
        return documents.Source.Read(path).Any(t => t.Kind == 3 && t.Text == "awakening dungeon");
    });

    public static bool CategoryAllowed(string value, PvfConsumableRules.Rule rule) =>
        value is "auction free" or "event" ||
        value == "disible limit dungeon" && rule.ExcludedDungeons.Length != 0;

    public static bool ContentKnown(string value) =>
        value is "gift" or "ban redeemitem" or "raid dungeon" or "beast dungeon";

    public static void ValidateContent(string[] restrictions, GameConnectionState connection,
        Cn110ConsumableSceneRules? rules)
    {
        if (restrictions.Any(value => !ContentKnown(value)))
            throw new InvalidDataException("Unverified item content restriction");
        // Native152b730 performs the beast-server predicate but has no active
        // rejection branch in this local reference. Do not invent a channel ID.
        if (!restrictions.Contains("raid dungeon")) return;
        bool dungeon = connection.QuestAdventure != null || connection.SceneEntrySent && !connection.TutorialReturnSent;
        if (!dungeon) return;
        var scene = connection.QuestAdventure ?? throw new InvalidDataException("Consumable requires its current dungeon identity");
        if ((rules ?? throw new InvalidDataException("Consumable dungeon rules unavailable")).IsAwakening(scene.Profile.Id))
            throw new InvalidDataException("Consumable cannot be used in an awakening dungeon");
    }

    // RVA12a1b40 recognises these as purchase metadata. The existing parser still
    // validates material/count pairs; the use transaction does not charge them.
    public static bool SupportsPurchasePrice(string type, PvfContentRecord item,
        PvfConsumableRules.Recovery? hp, PvfConsumableRules.Recovery? mp)
    {
        bool stat = item.Sections.TryGetProperty("[stat change]", out _);
        return (type is "[unlimited waste]" or "[town status potion]") ? stat : type == "[waste]" &&
            (stat || hp != null || mp != null || item.Sections.TryGetProperty("[active status recovery]", out _) ||
             item.Sections.TryGetProperty("[sanity recovery]", out _));
    }
}
