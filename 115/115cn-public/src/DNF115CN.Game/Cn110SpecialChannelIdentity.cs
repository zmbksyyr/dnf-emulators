using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Channels;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110SpecialChannelIdentity
{
    // Exact dungeon tags registered in the 1.1.0 official channel script.
    private static readonly HashSet<string> Special = new(StringComparer.OrdinalIgnoreCase)
    {
        "[prey_raid]", "[siroco_raid]", "[ozma_raid]", "[bakal_raid]", "[asrahan_raid]",
        "[nabel_raid]", "[inae_dusk_war_raid]", "[delezie_raid]", "[delezie_raid_match]",
        "[michaela_raid]", "[ispins_legion]", "[myres_legion]", "[duskyisland_legion]",
        "[foa_legion]", "[venus_legion]"
    };

    // Additional CN115 routes whose numeric type and dungeon token are paired
    // in the official channel script and used by the recovered game services.
    private static readonly Dictionary<string, int> Additional = new(StringComparer.OrdinalIgnoreCase)
    {
        ["[fiendwar]"] = 45, ["[oculus]"] = 63, ["[siroco_guide]"] = 68,
        ["[miang]"] = 69, ["[black_purgatory]"] = 73, ["[ozma_guide]"] = 78,
        ["[pre_bakal]"] = 83, ["[pre_asrahan]"] = 92, ["[borderline]"] = 95,
        ["[memory_of_feat]"] = 100, ["[moonlake]"] = 101, ["[azuremain]"] = 102,
        ["[temple_of_death]"] = 103, ["[bleeding_mine]"] = 106, ["[nabel_match]"] = 107,
        ["[u_nightmare]"] = 108, ["[u_nightmare_c]"] = 109, ["[auction_system]"] = 110,
        ["[world_boss]"] = 113, ["[grand_turtle_lib]"] = 116, ["[castle_of_apostate]"] = 117,
        ["[labyrinth_paradox]"] = 118, ["[apocalypse]"] = 119, ["[the_final_trial]"] = 122,
        ["[michaela_match]"] = 126, ["[defOfAfterGlow]"] = 130
    };

    private static bool KnownRoute(ChannelScriptCatalog.Entry entry) =>
        Special.Contains(entry.Dungeon) ||
        Additional.TryGetValue(entry.Dungeon, out var type) && type == entry.Type;

    private readonly Dictionary<(int Server, int Port), int> servers = new();

    public Cn110SpecialChannelIdentity(ChannelCatalog catalog, ChannelScriptCatalog script)
    {
        var active = from server in catalog.Servers
                     from endpoint in server.Channels
                     where server.ServerId is > 0 and <= byte.MaxValue &&
                           endpoint.Port > 0 && endpoint.MaxUsers > 0 &&
                           !string.IsNullOrWhiteSpace(endpoint.Host)
                     let entry = script.Find(server.ServerId, endpoint.ChannelNo)
                     where entry != null && KnownRoute(entry)
                     group (server.ServerId, endpoint.Port) by (Root: script.Resolve(server.ServerId), Host: endpoint.Host.ToUpperInvariant(), endpoint.ChannelNo,
                         entry.Type, Dungeon: entry.Dungeon.ToUpperInvariant());
        foreach (var pool in active)
        {
            int canonical = pool.Min(member => member.ServerId);
            foreach (var member in pool)
                servers[member] = canonical;
        }
    }

    public int Resolve(int server, int port) => servers.GetValueOrDefault((server, port), server);
}
