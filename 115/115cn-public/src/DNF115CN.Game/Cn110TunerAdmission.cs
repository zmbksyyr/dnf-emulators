using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110TunerAdmission
{
    public const uint Final = 100005014;
    public const uint LegendaryBorder = 100005067;
    public const uint EpicBorder = 100005068;
    internal const uint FinalMaterial = 10362429;
    internal const uint FinalEventMaterial = 490043460;

    private sealed record Route(int Limit, int Level, uint Fame, ushort Fatigue, ushort Minimum, Dictionary<uint,uint> Costs);
    private readonly PvfGameContent content;
    private readonly SqliteInventoryStore store;
    private readonly bool permanent;
    private readonly Lazy<PvfDungeonTownGates> gates;
    private readonly ConcurrentDictionary<uint,Route> routes = new();
    private readonly ConcurrentDictionary<int,PvfGmWorldmap.Entry[]> worldEntries = new();
    private readonly Lazy<int[]> passes;
    private readonly Lazy<Cn110MaterialAlternatives?> defaultAlternatives;
    public Cn110MaterialAlternatives? Alternatives { get; set; }
    internal Cn115PartyDirectory Parties { get; }

    public Cn110TunerAdmission(PvfGameContent content, SqliteInventoryStore store, Cn115PartyDirectory parties, bool permanent)
    {
        this.content = content;
        this.store = store;
        this.permanent = permanent;
        Parties = parties;
        gates = new(() => new PvfDungeonTownGates(content.Documents.Index("town").ToDictionary(p => p.Key,
            p => content.Documents.Resolve("town", p.Value)), content.Source.Read));
        passes = new(() => PvfSpecialFields.Integers(content.Source.Read("etc/freepassitem.etc"), "endkeeper of order inf freepass item")
            .Chunk(3).Select(r => r is [> 0, 1, 0] ? r[0] : throw new InvalidDataException("Invalid Endkeeper reusable pass")).ToArray());
        defaultAlternatives = new(() => content.Source.Contains("etc/detectionstone.etc")
            ? new Cn110MaterialAlternatives(content.Documents)
            : null);
    }

    internal static bool Matches(uint id) => id is Final or LegendaryBorder or EpicBorder;

    internal IReadOnlyDictionary<uint,uint> RetryCosts(uint id) => routes.GetOrAdd(id,Read).Costs;

    private Route Read(uint id)
    {
        var path = content.Documents.Resolve("dungeon", content.Documents.Index("dungeon")[(int)id]);
        var requiredPath = id switch
        {
            Final => "endkeeperoforder/dungeon/endkeeperoforder.dgn",
            LegendaryBorder => "skyofathousandseasofborder/dungeon/orderoftheborder_legendary.dgn",
            EpicBorder => "skyofathousandseasofborder/dungeon/orderoftheborder_epic.dgn",
            _ => throw new InvalidDataException("Unknown tuner dungeon")
        };
        if (!path.Replace('\\','/').EndsWith("/" + requiredPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Tuner dungeon identity changed");
        var tokens = content.Source.Read(path);
        var costs = new Dictionary<uint,uint>();
        foreach (var block in PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(tokens,"required item with trans").Single(),"cost"))
        {
            var pair = PvfSpecialFields.Integers(block,"default");
            if (pair is not [> 0, > 0] || !costs.TryAdd((uint)pair[0],(uint)pair[1]))
                throw new InvalidDataException("Invalid tuner entrance materials");
        }
        if (costs.Count != (id == Final ? 1 : 2)) throw new InvalidDataException("Incomplete tuner entrance cost");
        var specific = PvfSpecialFields.Blocks(content.Source.Read("etc/dungeonetc/antievilinfo.etc"),"specific info")
            .Single(row => PvfSpecialFields.OptionalInteger(row,"dungeon index") == (int)id);
        var rates = PvfSpecialFields.Blocks(specific,"difficult").Single();
        int normal = rates.ToList().FindIndex(v => v.Text == "normal");
        if (normal < 0 || normal+1 >= rates.Count || !rates[normal+1].IsInteger || rates[normal+1].Bits < 0)
            throw new InvalidDataException("Missing normal tuner entrance fame");
        return new(PvfSpecialFields.Integer(tokens,"limit party count"),PvfSpecialFields.Integer(tokens,"minimum required level"),
            (uint)rates[normal+1].Bits, checked((ushort)PvfSpecialFields.Integer(tokens,"use fatigue only start dungeon")),
            checked((ushort)PvfSpecialFields.Integer(tokens,"minimum enter fatigue")), costs);
    }

    internal bool AtGate(uint id, GameConnectionState c, CharacterRecord player, SqliteCharacterStore characters)
    {
        var town = c.QuestTownId ?? player.TownId;
        var area = c.QuestTownId.HasValue ? c.QuestTownArea : player.AreaId;
        var gate = gates.Value.Gates.FirstOrDefault(g => g.Town == town && g.Area == area);
        var completed = characters.CompletedQuests(player.AccountId,player.Id);
        if (gate == null || !gates.Value.Allows(gate.World,town,area,player.Level,completed)) return false;
        var entries = worldEntries.GetOrAdd(gate.World, world =>
        {
            var path = content.Documents.Resolve("worldmap",content.Documents.Index("worldmap")[world]);
            return PvfGmWorldmap.Entries(content.Source.Read(path),content.Documents.Index("dungeon").Keys.ToHashSet(),
                content.Documents.Index("quest").Keys.ToHashSet());
        });
        return entries.Any(e => e.Dungeon == id && (e.Quest == null ||
            (e.Condition == "is clear quest" && completed.Contains((uint)e.Quest.Value)) ||
            (e.Condition == "in progress" && characters.ActiveQuests(player.AccountId,player.Id).Any(q => q.Id == e.Quest.Value))));
    }

    internal SpecialDungeonEconomy Quote(uint id, int count, GameConnectionState c, CharacterRecord player,
        Cn115Inventory inventory, SqliteCharacterStore characters, Cn115Fatigue fatigue, bool gmFree, DateTimeOffset now)
    {
        var rule = routes.GetOrAdd(id,Read);
        if (count > rule.Limit || player.Level < rule.Level || !player.TutorialCompleted || inventory.Fame(player) < rule.Fame ||
            !AtGate(id,c,player,characters))
            throw new InvalidDataException("Tuner town, party size, level or fame requirement not met");
        var items = store.ListWithAccountCommonItems(player.AccountId,player.Id);
        InventoryItemRecord? retained = null;
        if (!gmFree && id == Final)
        {
            foreach (int pass in passes.Value)
            {
                var def = content.Items.FindStackable(pass);
                if (def == null) continue;
                var info = PvfStackableInventoryRules.Read(def);
                retained = items.FirstOrDefault(i => i.Item == pass && Cn115MaterialInventory.CanConsume(i,info) &&
                    i.State.Length == 212 && BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(2)) == i.Item &&
                    BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(6)) > 0 &&
                    !Cn115ItemExpiration.IsExpired(i.State,info.ExpirationLocal,now,permanent));
                if (retained != null) break;
            }
        }
        var costs = gmFree || retained != null ? new Dictionary<uint,uint>() : rule.Costs;
        Cn115EquipmentPayment.Plan charge;
        try
        {
            charge = Cn115EquipmentPayment.Quote(store,player,content.Items,items,costs,permanent,now,
                allowMaterialMetadata:true);
        }
        catch (InvalidDataException ex) when (
            ex.Message.StartsWith("Insufficient usable carried equipment materials",StringComparison.Ordinal) ||
            ex.Message.StartsWith("Insufficient shared equipment materials",StringComparison.Ordinal))
        {
            if (ResolveAlternativeCosts(player,items,costs,now) is { } altCosts)
            {
                charge = Cn115EquipmentPayment.Quote(store,player,content.Items,items,altCosts,permanent,now,
                    allowMaterialMetadata:true);
            }
            else if (FinalEventCost(id,costs,permanent) is { } eventCost)
            {
                charge = Cn115EquipmentPayment.Quote(store,player,content.Items,items,eventCost,permanent,now,
                    allowMaterialMetadata:true);
            }
            else
            {
                throw;
            }
        }
        var energy = fatigue.QuoteMinimum(player.AccountId,player.Id,rule.Fatigue,rule.Minimum,now)
            ?? throw new InvalidDataException("Tuner entrance fatigue is insufficient");
        return new(new(player.AccountId,player.Id),charge.GoldBefore,0,0,charge.Materials,charge.Shared,[],[],[])
            { Fatigue = energy, TunerPass = retained };
    }

    private IReadOnlyDictionary<uint,uint>? ResolveAlternativeCosts(
        CharacterRecord player,
        IReadOnlyList<InventoryItemRecord> items,
        IReadOnlyDictionary<uint,uint> costs,
        DateTimeOffset now)
    {
        Cn110MaterialAlternatives? alts = Alternatives ?? defaultAlternatives.Value;
        if (alts == null || costs.Count == 0)
        {
            return null;
        }
        IReadOnlyDictionary<uint,uint>? shared = null;
        InventoryItemRecord[]? combined = null;
        var selected = new Dictionary<uint,uint>();
        foreach (KeyValuePair<uint,uint> cost in costs.Where(c => c.Key != 0 && c.Value > 0))
        {
            uint remaining = cost.Value;
            IEnumerable<uint> order = new[] { cost.Key }.Concat(alts.Find(cost.Key).Where(x => x != cost.Key));
            foreach (uint candidate in order)
            {
                if (remaining == 0) break;
                uint available = Available(candidate);
                uint used = selected.GetValueOrDefault(candidate);
                uint take = Math.Min(remaining, available > used ? available - used : 0u);
                if (take > 0)
                {
                    selected[candidate] = used + take;
                    remaining -= take;
                }
            }
            if (remaining > 0)
            {
                return null;
            }
        }
        return selected;

        uint Available(uint itemId)
        {
            if (SqliteAccountMaterialStore.Contains(itemId))
            {
                shared ??= store.SharedMaterials(player.AccountId);
                return shared.GetValueOrDefault(itemId);
            }
            PvfContentRecord? def = content.Items.FindStackable(itemId);
            if (def == null)
            {
                return 0u;
            }
            PvfStackableInventoryRules.Rule info = PvfStackableInventoryRules.Read(def);
            combined ??= items.Concat(store.AccountCommonItems(player.AccountId))
                .DistinctBy(i => (i.Address.Space, i.Instance)).ToArray();
            uint total = 0u;
            foreach (InventoryItemRecord row in combined)
            {
                if (row.Item == itemId && Cn115MaterialInventory.CanConsume(row, info) &&
                    row.State.Length == 212 &&
                    BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(2)) == itemId &&
                    !Cn115ItemExpiration.IsExpired(row.State, info.ExpirationLocal, now, permanent))
                {
                    total = checked(total + BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6)));
                }
            }
            return total;
        }
    }

    internal static IReadOnlyDictionary<uint,uint>? FinalEventCost(uint dungeon,
        IReadOnlyDictionary<uint,uint> quoted, bool localPermanentItems) =>
        localPermanentItems && dungeon == Final && quoted.Count == 1 && quoted.TryGetValue(FinalMaterial,out var count) && count > 0
            ? new Dictionary<uint,uint> { [FinalEventMaterial] = count }
            : null;

    internal bool Commit(string run, SpecialDungeonOwner leader, IReadOnlyList<SpecialDungeonEconomy> cost,
        byte[] selection, IReadOnlyList<SqliteAdventureStore.TunerCheckpointR167>? adventureR410 = null) =>
        CommitDetailed(run, leader, cost, selection, adventureR410).Result != null;

    internal SpecialDungeonCommitAttempt CommitDetailed(string run, SpecialDungeonOwner leader, IReadOnlyList<SpecialDungeonEconomy> cost,
        byte[] selection, IReadOnlyList<SqliteAdventureStore.TunerCheckpointR167>? adventureR410 = null,
        SpecialDungeonOrphanReleasePlan? orphanReleases = null)
    {
        var owners = cost.Select(q => q.Owner).ToArray();
        var checkpoint = new SpecialDungeonCheckpoint(run,"endkeeper-admission",content.Source.Fingerprint,-1,selection,Closed:true);
        return store.CommitSpecialDungeonDetailed(leader,checkpoint,owners,"entry",selection,[1],cost,
            adventureR410: adventureR410, orphanReleases: orphanReleases);
    }
}
