using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Only the three confirmed ordinary, default-visible mainline NPC objectives.
// Hidden quest NPCs require a visibility owner and remain unsupported.
internal static class MainlineNpcRangeResources
{
    internal const string BoardHash = "7EDF83117E63E07B22C7BE24A34D96E0A0F9602509A9697C8484370538ED996E";
    internal const string MintaiHash = "82FFA8FFB03B05323AEE3C0804EFC030CEC4D51A3BCB5521DEABBDD59F9E850B";
    internal static bool IsKnown(ushort id) => id is 3224 or 3672 or 3281;
    internal static bool Supports(ushort id, ImmutableArray<int> data) => !data.IsDefault && (id switch
    {
        3224 => data.SequenceEqual(new[] { 15, 100, 100 }),
        3672 => data.SequenceEqual(new[] { 15, 50, 50 }),
        3281 => data.SequenceEqual(new[] { 39, 250, 250 }),
        _ => false
    });

    internal static LocalQuestNpcRangeTarget Prepare(PvfResourceProvider resources, LocalQuestDefinition quest)
    {
        if (!Supports(quest.Id, quest.Data)) throw new InvalidDataException("Unconfirmed NPC range objective");
        uint npcId = (uint)quest.Data[0];
        ushort townId = npcId == 15 ? (ushort)39 : (ushort)43;
        var towns = resources.ReadIndex("town", 1024 * 1024);
        var npcs = resources.ReadIndex("npc", 1024 * 1024);
        if (!towns.Entries.TryGetValue(townId, out string? townPath) || !npcs.Entries.TryGetValue(npcId, out string? npcPath))
            throw new InvalidDataException("NPC range town or NPC index entry is missing");
        townPath = LocalGameplayResourceText.Path(townPath, "town");
        npcPath = LocalGameplayResourceText.Path(npcPath, "npc");
        string npcHash = resources.Probe(npcPath).Sha256;
        string hiddenHash = resources.Probe(TownNpcPlacements.HiddenNpcPath).Sha256;
        TownNpcPlacements.ValidateVisibility(resources.ReadText(TownNpcPlacements.HiddenNpcPath, 1024 * 1024),
            resources.ReadText(npcPath, 1024 * 1024), npcHash, npcId, npcId == 15 ? BoardHash : MintaiHash);
        var target = TownNpcPlacements.FreezeTarget(resources.ReadText(townPath, 1024 * 1024), resources.Probe(townPath).Sha256,
            path => (resources.ReadText(path, 1024 * 1024), resources.Probe(path).Sha256), npcId, townId, 0);
        return target with { ResourceHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            target.ResourceHash + "\n" + hiddenHash + "\n" + npcHash))) };
    }
}
