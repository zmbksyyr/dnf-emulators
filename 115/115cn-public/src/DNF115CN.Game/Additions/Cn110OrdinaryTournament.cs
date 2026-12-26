using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed record Cn110TournamentAdmission(uint Ticket, uint Count, ushort Fatigue, uint[] RoundExperience);

internal sealed partial class PvfAdventureBuilder
{
    private QuestAdventureProfile OrdinaryTournament(int dungeon, int maze, int minimum, int basis, PvfToken[] tokens)
    {
        var fields = Sections(tokens);
        var ticket = One(fields, "[required item]");
        var difficulty = One(fields, "[designate dungeon difficulty]");
        var fatigue = One(fields, "[tournament round fatigue]");
        var exp = One(fields, "[tournament clear reward exp]");
        if (ticket == null || ticket.Length != 3 || ticket[0] is not int item || item <= 0 ||
            ticket[1] is not int count || count <= 0 || ticket[2] is not int kind || kind != 1 ||
            !content.Documents.Index("stackable").ContainsKey(item) ||
            difficulty == null || difficulty.Length != 1 || difficulty[0] is not int slot || slot < 0 || slot > 4 ||
            fatigue == null || fatigue.Length != 1 || fatigue[0] is not int cost || cost < 1 || cost > ushort.MaxValue ||
            fields.ContainsKey("[no fatigue]") || fields.ContainsKey("[disable exp]") || exp == null || exp.Length != 10)
            throw Bad("Unsupported ordinary tournament admission policy");
        var experience = new uint[5];
        for (int i = 0; i < experience.Length; i++)
        {
            if (exp[i * 2] is not int round || round != i || exp[i * 2 + 1] is not int amount || amount < 0)
                throw Bad("Invalid ordinary tournament round experience");
            experience[i] = (uint)amount;
        }
        var arenas = content.Documents.Index("map")
            .Where(p => p.Value.Contains("tournament", StringComparison.OrdinalIgnoreCase))
            .Where(p => One(Sections(Read(PathFor("map", p.Key))), "[dungeon]") is [int owner] && owner == dungeon)
            .Select(p => p.Key).ToArray();
        if (arenas.Length != 1) throw Bad("Ambiguous ordinary tournament arena");
        return Tournament(dungeon, maze, new QuestRule(dungeon, arenas[0], minimum, 0, slot), 0, basis, tokens,
            new((uint)item, (uint)count, (ushort)cost, experience));
    }
}

// Native 112e230/112e5f0: a separate solo admission policy, sharing the existing
// atomic inventory/fatigue receipt. It does not relax ordinary dungeon entry.
public sealed class Cn110OrdinaryTournament
{
    public sealed record Prepared(Cn115EquipmentPayment.Plan Payment, CharacterFatigueConsumption Fatigue, byte[] Identity);
    private readonly PvfGameContent content;
    private readonly SqliteInventoryStore items;
    private readonly SqliteCharacterStore characters;
    private readonly Cn115PartyDirectory parties;
    private readonly bool permanentItems;
    private readonly Lazy<PvfDungeonTownGates> gates;
    private readonly ConcurrentDictionary<int, PvfGmWorldmap.Entry[]> worlds = new();
    public Cn115GmDropRules? GmDrops { get; set; }

    public Cn110OrdinaryTournament(PvfGameContent content, SqliteInventoryStore items,
        SqliteCharacterStore characters, Cn115PartyDirectory parties, bool permanentItems)
    {
        this.content = content;
        this.items = items;
        this.characters = characters;
        this.parties = parties;
        this.permanentItems = permanentItems;
        gates = new(() => new PvfDungeonTownGates(content.Documents.Index("town").ToDictionary(
            p => p.Key, p => content.Documents.Resolve("town", p.Value)), content.Source.Read));
    }

    public Prepared Prepare(GameConnectionState connection, CharacterRecord player, QuestAdventureProfile profile,
        Cn115Fatigue fatigue, DateTimeOffset now)
    {
        var policy = profile.Tournament?.Admission ?? throw new InvalidDataException("Missing ordinary tournament policy");
        var party = parties.Find(connection);
        if (!profile.Ordinary || profile.IsPractice || !player.TutorialCompleted || player.Level < profile.MinimumLevel ||
            (party != null && ((party.Members.Length != 1 && !Cn115PartyDirectory.IsCompanionOnlyParty(party)) || party.Leader != player.Id || party.RunId != null || party.Closing)))
            throw new InvalidDataException("Tournament solo admission rejected");
        var known = content.Documents.Index("quest").Keys.ToHashSet();
        var completed = characters.CompletedQuests(player.AccountId, player.Id);
        uint town = connection.QuestTownId ?? player.TownId;
        uint area = connection.QuestTownId.HasValue ? connection.QuestTownArea : player.AreaId;
        var gate = gates.Value.Gates.SingleOrDefault(g => g.Town == town && g.Area == area);
        if (gate == null || !gates.Value.Allows(gate.World, town, area, player.Level, completed))
            throw new InvalidDataException("Tournament town gate or prerequisite rejected");
        var entries = worlds.GetOrAdd(gate.World, world =>
            PvfGmWorldmap.Entries(content.Source.Read(content.Documents.Resolve("worldmap", content.Documents.Index("worldmap")[world])),
                content.Documents.Index("dungeon").Keys.ToHashSet(), known));
        if (!entries.Any(e => e.Dungeon == profile.Id && (e.Condition == null || (e.Condition == "is clear quest" &&
                (e.Quest is not int q || q <= 0 || !known.Contains(q) || completed.Contains((uint)q))))))
            throw new InvalidDataException("Tournament town gate or prerequisite rejected");
        var materials = new Dictionary<uint, uint>();
        if (GmDrops?.Read().Access.FreeEntryMaterials != true) materials.Add(policy.Ticket, policy.Count);
        var payment = Cn115EquipmentPayment.Quote(items, player, content.Items,
            items.ListWithAccountCommonItems(player.AccountId, player.Id), materials, permanentItems, now);
        var charge = fatigue.QuoteMinimum(player.AccountId, player.Id, policy.Fatigue, policy.Fatigue, now)
            ?? throw new InvalidDataException("Tournament entry fatigue is insufficient");
        return new(payment, charge, Convert.FromHexString(profile.RequestHex));
    }

    public bool Pay(CharacterRecord player, Prepared prepared, string runId)
    {
        if (!Guid.TryParseExact(runId, "N", out _)) throw new ArgumentException("Invalid tournament run ID");
        var p = prepared.Payment;
        return items.EnhanceOnce(player.AccountId, player.Id, "tournament:" + runId + ":entry", prepared.Identity,
            null, null, p.Materials, p.GoldBefore, p.GoldCost, p.Shared, [1], fatigue: prepared.Fatigue) != null;
    }
}
