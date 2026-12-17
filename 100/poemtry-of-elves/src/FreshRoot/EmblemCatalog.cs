using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// 统一徽章目录（由 pvf-s100 gen-emblems 从当前 PVF 生成）：
// 徽章颜色/品级、时装初始插槽、徽章合成配方与随机池、时装分解配置、璀璨徽章升级映射。
public sealed class EmblemCatalog
{
    public sealed record EmblemDef(int Grade, int Mask, int StackLimit);
    public sealed record AvatarDef(int Grade, int WornSlot, ushort[] Sockets);
    public sealed record PoolEntry(uint Item, int Weight, int Count);
    public sealed record Pool(int Draw, int Jobs, int? GrowType, int MinLevel, int MaxLevel, PoolEntry[] Entries);
    public sealed record Node(bool Leaf, Pool[] Pools);
    public sealed record Tier(int Min, int Max, uint[] Boosters);
    public sealed record Recipe(int Grade, int Count, uint Root);

    private sealed class RawFile
    {
        public Dictionary<long, RawEmblem> Emblems { get; set; } = new();
        public Dictionary<long, RawAvatar> Avatars { get; set; } = new();
        public Dictionary<int, int> AvatarPoints { get; set; } = new();
        public Dictionary<int, int> EmblemPoints { get; set; } = new();
        public List<Tier> Tiers { get; set; } = new();
        public Dictionary<long, Node> Nodes { get; set; } = new();
        public List<Recipe> Compound { get; set; } = new();
        public Dictionary<long, long> Upgrade { get; set; } = new();
        public long UpgradeTicket { get; set; } = 490706394;
        public long DrillItem { get; set; } = 7421;
    }
    private sealed class RawEmblem
    {
        public int Grade { get; set; }
        public int Mask { get; set; }
        public int StackLimit { get; set; }
    }
    private sealed class RawAvatar
    {
        public int Grade { get; set; }
        public int WornSlot { get; set; } = -1;
        public ushort[] Sockets { get; set; } = Array.Empty<ushort>();
    }

    private readonly Dictionary<long, EmblemDef> _emblems = new();
    private readonly Dictionary<long, AvatarDef> _avatars = new();
    private readonly Dictionary<int, int> _avatarPoints;
    private readonly Dictionary<int, int> _emblemPoints;
    private readonly List<Tier> _tiers;
    private readonly Dictionary<long, Node> _nodes = new();
    private readonly Dictionary<(int Grade, int Count), uint> _recipes = new();
    private readonly Dictionary<long, long> _upgrade;
    public long UpgradeTicket { get; }
    public long DrillItem { get; }

    public static readonly Lazy<EmblemCatalog> Instance = new(() => new EmblemCatalog());
    public static EmblemCatalog Current => Instance.Value;

    private EmblemCatalog()
    {
        using var stream = typeof(EmblemCatalog).Assembly.GetManifestResourceStream("FreshRoot.emblem-catalog.json.gz")
            ?? throw new InvalidOperationException("FreshRoot.emblem-catalog.json.gz is missing");
        using var gz = new GZipStream(stream, CompressionMode.Decompress);
        var raw = JsonSerializer.Deserialize<RawFile>(gz, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? new RawFile();
        foreach (var (id, e) in raw.Emblems)
            _emblems[id] = new EmblemDef(e.Grade, e.Mask, e.StackLimit);
        foreach (var (id, a) in raw.Avatars)
            _avatars[id] = new AvatarDef(a.Grade, a.WornSlot, a.Sockets ?? Array.Empty<ushort>());
        _avatarPoints = raw.AvatarPoints ?? new();
        _emblemPoints = raw.EmblemPoints ?? new();
        _tiers = raw.Tiers ?? new();
        foreach (var (id, n) in raw.Nodes)
            _nodes[id] = new Node(n.Leaf, n.Pools ?? Array.Empty<Pool>());
        foreach (var r in raw.Compound ?? new())
            _recipes[(r.Grade, r.Count)] = r.Root;
        _upgrade = raw.Upgrade ?? new();
        UpgradeTicket = raw.UpgradeTicket > 0 ? raw.UpgradeTicket : 490706394;
        DrillItem = raw.DrillItem > 0 ? raw.DrillItem : 7421;
    }

    public int EmblemCount => _emblems.Count;
    public bool IsEmblem(long itemId) => _emblems.ContainsKey(itemId);
    public EmblemDef? GetEmblem(long itemId) => _emblems.TryGetValue(itemId, out var e) ? e : null;
    public AvatarDef? GetAvatar(long itemId) => _avatars.TryGetValue(itemId, out var a) ? a : null;
    public bool Matches(int socketType, int emblemMask) => socketType != 0 && (socketType & emblemMask) != 0;
    public uint? RecipeRoot(int grade, int count) => _recipes.TryGetValue((grade, count), out uint root) ? root : null;
    public int AvatarPoint(int grade) => _avatarPoints.TryGetValue(grade, out int p) ? p : -1;
    public int EmblemPoint(int grade)
    {
        if (grade == 0) return 0;
        return _emblemPoints.TryGetValue(grade, out int p) ? p : -1;
    }
    public Tier? TierFor(int points)
    {
        if (_tiers.Count == 0) return null;
        int top = _tiers.Max(t => t.Max);
        int clamped = Math.Min(points, top);
        return _tiers.FirstOrDefault(t => clamped >= t.Min && clamped <= t.Max);
    }
    public bool TryResolveUpgrade(long oldEmblem, long material, out long destination)
    {
        destination = 0;
        if (!_upgrade.TryGetValue(oldEmblem, out long a) || !_upgrade.TryGetValue(material, out long b) || a != b) return false;
        destination = a;
        return true;
    }

    // 按 110 规则生成 30 字节目饰插槽区：每个槽 [U16 类型][I32 徽章ID=-1；未开槽类型=0、ID=0]。
    public byte[] InitialSockets(long avatarId)
    {
        var def = GetAvatar(avatarId);
        if (def == null || def.Sockets.Length == 0) return Array.Empty<byte>();
        var data = new byte[30];
        for (int i = 0; i < def.Sockets.Length && i < 5; i++)
        {
            BitConverter.GetBytes(def.Sockets[i]).CopyTo(data, i * 6);
            BitConverter.GetBytes(-1).CopyTo(data, i * 6 + 2);
        }
        return data;
    }

    // 徽章合成/分解随机池抽取：只展开 boosters，徽章与材料叶节点返回给调用方入包。
    public void DrawRewards(uint rootId, CharRow row, Random rng, Dictionary<long, long> rewards)
    {
        int steps = 0;
        int job = row.Job;
        int level = row.Level;
        int grow = CharStore.GetGrowType(row) & 15;
        void Draw(long id, int depth)
        {
            if (depth > 8 || ++steps > 4096) throw new InvalidDataException("Emblem reward graph too deep");
            if (!_nodes.TryGetValue(id, out var node)) throw new InvalidDataException("Unknown emblem reward node " + id);
            if (node.Leaf || node.Pools.Length == 0)
            {
                rewards[id] = checked(rewards.GetValueOrDefault(id) + 1);
                return;
            }
            var pools = node.Pools.Where(p =>
                (job >= 0 && job < 16 ? (p.Jobs & (1 << job)) != 0 : p.Jobs != 0)
                && level >= p.MinLevel && level <= p.MaxLevel
                && (p.GrowType == null || p.GrowType.Value == grow)).ToArray();
            if (pools.Length == 0) throw new InvalidDataException("Emblem reward pool does not match character");
            foreach (var pool in pools)
            {
                for (int draw = 0; draw < pool.Draw; draw++)
                {
                    long total = 0;
                    foreach (var e in pool.Entries) total += Math.Max(0, e.Weight);
                    if (total <= 0) throw new InvalidDataException("Emblem reward pool has no weight");
                    long roll = rng.NextInt64(total);
                    PoolEntry? chosen = null;
                    foreach (var e in pool.Entries)
                    {
                        if (e.Weight <= 0) continue;
                        if (roll < e.Weight) { chosen = e; break; }
                        roll -= e.Weight;
                    }
                    if (chosen == null) throw new InvalidDataException("Emblem reward roll had no entry");
                    for (int n = 0; n < chosen.Count; n++) Draw(chosen.Item, depth + 1);
                }
            }
        }
        Draw(rootId, 0);
    }
}
