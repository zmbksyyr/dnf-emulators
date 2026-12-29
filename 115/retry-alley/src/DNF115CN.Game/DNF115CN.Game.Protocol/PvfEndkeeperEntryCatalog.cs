#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Read-only current-CN Endkeeper admission data. This is a dependency of the pending
/// entry handler, not a handler or proof of gameplay integration.
/// Current client parser 0x1479658b0 writes [required item with trans] rows to +0x330;
/// 0x1479c1760 reads item/count/pcroom/arad-pass raw values into a 16-byte row.
/// 0x143047b80 projects those rows to runtime +1760; 0x144ac9b30 consumes them.
/// Free-entry count and early-processing flag are authored PVF facts; their runtime
/// authority, counter ownership, reset rules, discount composition and debit timing
/// are NOT inferred. This reader performs no debit, send, database write or registration.
/// </summary>
public sealed class PvfEndkeeperEntryCatalog
{
    public const string RequiredFingerprint = "a296ca1e3eee7dfdf1f819dca21d1443f94c323c23bc0cb1d47ed56cfa7fe774";
    public const string NormalPath = "contents/2026/endkeeperoforder/dungeon/endkeeperoforder.dgn";
    public const string EventPath = "contents/2026/endkeeperoforder_0922_event/dungeon/endkeeperoforder_0922_event.dgn";
    public const uint NormalId = 100005014;
    public const uint EventId = 400002341;

    public sealed record PartyRecommendation(int Minimum, int Maximum);
    public sealed record RequiredItemCost(int ItemId, int DefaultCount, int PcroomRawDiscount, int AradPassRawDiscount);
    public sealed record Definition(uint DungeonId, string Path, string DungeonType,
        int MinimumRequiredLevel, int LimitPartyCount, IReadOnlyList<PartyRecommendation> PartyRecommendations,
        int FreeEntryClearCount, bool EarlyProcessEntryCost, IReadOnlyList<RequiredItemCost> RequiredItems,
        string RawSha256, int TokenCount);

    public sealed record EventDrop(uint Boss, int Group, uint Item, uint Count);
    public EventDrop EventReward { get; }
    public IReadOnlyList<uint> OmenPool { get; }
    public string Fingerprint { get; }
    public string IndexRawSha256 { get; }
    public IReadOnlyDictionary<uint, Definition> Definitions { get; }

    public PvfEndkeeperEntryCatalog(PvfContentSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        RequireCurrentFingerprint(source.Fingerprint);
        Fingerprint = source.Fingerprint;
        byte[] indexRaw = source.ReadRaw("list/dungeon.lst");
        IndexRawSha256 = Hash(indexRaw);
        IReadOnlyDictionary<uint, string> identities = ResolveCurrentIndex(PvfTokens.List(source.Read("list/dungeon.lst")));
        var parsed = new Dictionary<uint, Definition>();
        foreach (var pair in identities)
        {
            byte[] raw = source.ReadRaw(pair.Value);
            PvfToken[] tokens = source.Read(pair.Value).ToArray();
            parsed.Add(pair.Key, ParseAuthoredTokens(pair.Key, pair.Value, tokens, Hash(raw)));
        }
        Definitions = new ReadOnlyDictionary<uint, Definition>(parsed);
        var groups=source.Read("etc/dungeondroptablebygroup.etc").ToArray();
        var eventDungeon=source.Read(EventPath).ToArray();
        EventReward=ParseEventReward(eventDungeon,groups);
        OmenPool=ParseOmenRewards(source.Read(NormalPath).ToArray(),eventDungeon,groups);
    }

    // The event's two UI markers are not items to deliver. Attach only the independently
    // defined normal drop group. A shape change must not silently fall back to normal abyss rewards.
    public static IReadOnlyList<uint> ParseOmenRewards(IReadOnlyList<PvfToken> normal,IReadOnlyList<PvfToken> efficient,IReadOnlyList<PvfToken> groups)
    {
        foreach(var d in new[]{normal,efficient})
        {
            int first=Unique(d,"special custom reward info")+1;
            var data=d.Skip(first).Take(End(d,first)-first).Where(x=>x.IsInteger).Select(x=>x.Bits).ToArray();
            if(data is not [320,10326884,1,21477])throw Bad("unexpected omen reward reference");
        }
        var hits=Enumerable.Range(1,groups.Count-2).Where(k=>groups[k].Label=="group" && groups[k+1].IsInteger && groups[k+1].Bits==21477).ToArray();
        if(hits.Length!=1)throw Bad("missing or duplicate omen group");
        int pos=hits[0];
        if(pos+14>=groups.Count || groups[pos-1].Label!="table" || groups[pos+2].Label!="drop item" ||
           groups[pos+13].Label!="/drop item" || groups[pos+14].Label!="/table")throw Bad("unexpected omen group layout");
        var pairs=Enumerable.Range(pos+3,10).Select(i=>Integer(groups,i)).ToArray();
        if(pairs is not [10417539,1,10417540,1,10417548,1,10417549,1,10416148,1])throw Bad("unexpected omen pool");
        return Array.AsReadOnly(pairs.Chunk(2).Select(pair=>checked((uint)pair[0])).ToArray());
    }

    public static EventDrop ParseEventReward(IReadOnlyList<PvfToken> dungeon, IReadOnlyList<PvfToken> groups)
    {
        int[] Row(IReadOnlyList<PvfToken> data,int label)
        {
            int end=End(data,label+1);
            return Enumerable.Range(label+1,end-label-1).Select(pos=>Integer(data,pos)).ToArray();
        }
        int[][] Rows(string name) => Enumerable.Range(0,dungeon.Count).Where(i=>dungeon[i].Label==name)
            .Select(i=>Row(dungeon,i)).ToArray();
        var bosses=Rows("hunt boss");var multipliers=Rows("reward multiple info");
        if(bosses.Length!=2 || bosses.Any(x=>x is not [407005647,1]) ||
           Row(dungeon,Unique(dungeon,"item index")) is not [10326880,10326884,10427298,10427299] ||
           Row(dungeon,Unique(dungeon,"normal group index")) is not [1,21251,1,21476] ||
           multipliers.Length!=2 || multipliers[0] is not [2,2] || multipliers[1] is not [3,2])
            throw Bad("unexpected event boss, preview or group mapping");
        const int group=21476;
        int at=-1;
        for(int i=0;i+1<groups.Count;i++)
        {
            if(groups[i].Label!="group" || !groups[i+1].IsInteger || groups[i+1].Bits!=group)continue;
            if(at>=0)throw Bad("duplicate event drop group");
            at=i;
        }
        if(at<1 || at+6>=groups.Count || groups[at-1].Label!="table" || groups[at+2].Label!="drop item" ||
           groups[at+5].Label!="/drop item" || groups[at+6].Label!="/table" || Row(groups,at+2) is not [10419716,1])
            throw Bad("missing or changed Endkeeper event booster");
        // [SERVER_POLICY] One base booster per local reward multiple. No unsupported smart-drop odds.
        return new((uint)bosses[0][0],group,(uint)Integer(groups,at+3),(uint)multipliers[0][1]);
    }

    public Definition? Find(uint dungeonId) => Definitions.TryGetValue(dungeonId, out Definition? value) ? value : null;

    public static void RequireCurrentFingerprint(string fingerprint)
    {
        if (!string.Equals(fingerprint, RequiredFingerprint, StringComparison.Ordinal))
            throw new InvalidDataException("Endkeeper admission catalog requires the exact current CN fingerprint");
    }

    public static IReadOnlyDictionary<uint, string> ResolveCurrentIndex(IEnumerable<KeyValuePair<int, string>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var all = entries.Select(e => (Id: e.Key, Path: Normalize(e.Value))).ToArray();
        var result = new Dictionary<uint, string>();
        foreach (var pin in new[] { (Id: NormalId, Path: NormalPath), (Id: EventId, Path: EventPath) })
        {
            var byPath = all.Where(e => e.Path == pin.Path).ToArray();
            var byId = all.Where(e => e.Id == pin.Id).ToArray();
            if (byPath.Length != 1 || byId.Length != 1 || byPath[0].Id != pin.Id || byId[0].Path != pin.Path)
                throw new InvalidDataException($"Endkeeper current index identity is missing, duplicated or mismatched: {pin.Path}");
            result.Add(pin.Id, pin.Path);
        }
        return new ReadOnlyDictionary<uint, string>(result);
    }

    /// <summary>Strict token parser; only the source constructor additionally attests the pinned PVF fingerprint.</summary>
    public static Definition ParseAuthoredTokens(uint dungeonId, string path, IReadOnlyList<PvfToken> tokens, string rawSha256)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        string normalized = Normalize(path);
        string expectedType;
        if (dungeonId == NormalId && normalized == NormalPath) expectedType = "endkeeper of order";
        else if (dungeonId == EventId && normalized == EventPath) expectedType = "endkeeper of order event";
        else throw Bad("unexpected dungeon identity");
        int level = Scalar(tokens, "minimum required level");
        int limit = Scalar(tokens, "limit party count");
        int freeCount = Scalar(tokens, "free entry clear count");
        int typeAt = Unique(tokens, "dungeon type");
        if (typeAt + 1 >= tokens.Count || tokens[typeAt + 1].Kind != 6 || tokens[typeAt + 1].Text != expectedType || End(tokens, typeAt + 1) != typeAt + 2)
            throw Bad("dungeon type does not match the current path");
        int earlyAt = Unique(tokens, "early process entry cost");
        if (End(tokens, earlyAt + 1) != earlyAt + 1) throw Bad("early-processing flag must have no value");
        int partyStart = Unique(tokens, "recommend party"), partyEnd = Unique(tokens, "/recommend party");
        if (partyEnd <= partyStart || partyEnd - partyStart - 1 != 15) throw Bad("expected five authored party recommendations");
        var parties = new List<PartyRecommendation>();
        for (int i = partyStart + 1; i < partyEnd; i += 3)
        {
            if (tokens[i].Kind != 6 || tokens[i].Text != "between") throw Bad("invalid party recommendation operator");
            int min = Integer(tokens, i + 1), max = Integer(tokens, i + 2);
            if (min < 1 || max < min || max > limit) throw Bad("invalid party recommendation range");
            parties.Add(new PartyRecommendation(min, max));
        }
        if (level < 1 || limit < 1 || freeCount < 0) throw Bad("invalid level, party limit or free count");
        int begin = Unique(tokens, "required item with trans"), end = Unique(tokens, "/required item with trans");
        if (end <= begin) throw Bad("unclosed required-item block");
        var costs = new List<RequiredItemCost>();
        int at = begin + 1;
        while (at < end)
        {
            Expect(tokens, ref at, "cost");
            Expect(tokens, ref at, "default");
            int item = Integer(tokens, at++), count = Integer(tokens, at++);
            if (item <= 0 || count <= 0) throw Bad("invalid required item or count");
            Expect(tokens, ref at, "discount");
            var discounts = new Dictionary<string, int>(StringComparer.Ordinal);
            while (at < end && tokens[at].Label != "/discount")
            {
                PvfToken key = tokens[at++];
                if (key.Kind != 6 || (key.Text != "pcroom" && key.Text != "arad pass")) throw Bad("unknown raw discount field");
                int value = Integer(tokens, at++);
                if (value < 0 || !discounts.TryAdd(key.Text!, value)) throw Bad("negative or duplicate raw discount");
            }
            Expect(tokens, ref at, "/discount");
            Expect(tokens, ref at, "/cost");
            if (discounts.Count != 2) throw Bad("both current raw discount fields are required");
            costs.Add(new RequiredItemCost(item, count, discounts["pcroom"], discounts["arad pass"]));
        }
        if (at != end || costs.Count == 0) throw Bad("empty or malformed required-item list");
        return new Definition(dungeonId, normalized, expectedType, level, limit, parties.AsReadOnly(), freeCount,
            true, costs.AsReadOnly(), rawSha256, tokens.Count);
    }

    private static string Normalize(string path) => path.Replace('\\', '/').Trim('/').ToLowerInvariant();
    private static string Hash(byte[] raw) => Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
    private static InvalidDataException Bad(string message) => new("Endkeeper admission PVF: " + message);
    private static int Unique(IReadOnlyList<PvfToken> tokens, string label)
    {
        int at = -1;
        for (int i = 0; i < tokens.Count; i++)
            if (tokens[i].Label == label) { if (at >= 0) throw Bad("duplicate [" + label + "]"); at = i; }
        if (at < 0) throw Bad("missing [" + label + "]");
        return at;
    }
    private static int End(IReadOnlyList<PvfToken> tokens, int at)
    { while (at < tokens.Count && tokens[at].Label is null) at++; return at; }
    private static int Scalar(IReadOnlyList<PvfToken> tokens, string label)
    {
        int at = Unique(tokens, label);
        if (End(tokens, at + 1) != at + 2) throw Bad("expected one integer after [" + label + "]");
        return Integer(tokens, at + 1);
    }
    private static int Integer(IReadOnlyList<PvfToken> tokens, int at)
    { if (at >= tokens.Count || !tokens[at].IsInteger) throw Bad("expected integer token"); return tokens[at].Bits; }
    private static void Expect(IReadOnlyList<PvfToken> tokens, ref int at, string label)
    { if (at >= tokens.Count || tokens[at].Label != label) throw Bad("expected [" + label + "]"); at++; }
}
