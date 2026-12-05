using System.Collections.Immutable;
using System.Globalization;
using PvfLib;

namespace DfoServer.GameWorld.Joust;

internal sealed record JoustRider(byte Id, byte AttackType, string Name, ImmutableArray<ushort> Win, ImmutableArray<ushort> Loss);

internal sealed record JoustEventConfig(byte MinLevel, uint MaxBetting, int RewardItemId, int BettingRewardItemId, ImmutableArray<int> Materials);

internal sealed class JoustCatalog
{
    public const string EventPvfPath = "event/chn_event/chn_joust.evt";
    public const int KnightCoinId = 490002916;
    public const int SimpleKnightCoinId = 490700609;
    public const int ParticipationItemId = 490002925;

    public ImmutableArray<JoustRider> Riders { get; }
    public JoustEventConfig Config { get; }

    JoustCatalog(ImmutableArray<JoustRider> riders, JoustEventConfig config)
    {
        Riders = riders;
        Config = config;
    }

    public JoustRider? Rider(byte id) => Riders.FirstOrDefault(rider => rider.Id == id);

    public static JoustCatalog? Load(PvfArchive pvf)
    {
        if (pvf is null || !pvf.Contains(EventPvfPath)) return null;
        string text = pvf.ReadText(EventPvfPath);
        var sections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? current = null;
        string currentValue = "";
        var riders = ImmutableArray.CreateBuilder<JoustRider>();
        var block = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                if (line == "[knight]")
                {
                    block.Clear();
                    continue;
                }
                if (line == "[/knight]")
                {
                    if (TryParseKnight(block, out var rider)) riders.Add(rider);
                    continue;
                }
                if (line.StartsWith("[/")) { current = null; continue; }
                current = line.Trim('[', ']');
                currentValue = "";
                continue;
            }
            if (current is not null)
            {
                currentValue = (currentValue.Length == 0 ? line : currentValue + " " + line).Trim();
                sections[current] = currentValue;
                block[current] = currentValue;
            }
        }
        if (riders.Count < 8) return null;
        var config = new JoustEventConfig(
            MinLevel: checked((byte)Scalar(sections, "min level", 1)),
            MaxBetting: checked((uint)Scalar(sections, "max betting", 1000)),
            RewardItemId: Scalar(sections, "reward", 0),
            BettingRewardItemId: Scalar(sections, "betting reward", 0),
            Materials: ImmutableArray.CreateRange(Integers(sections, "material")));
        return new JoustCatalog(riders.ToImmutable(), config);
    }

    static bool TryParseKnight(Dictionary<string, string> block, out JoustRider rider)
    {
        rider = default!;
        if (!block.TryGetValue("index", out var indexText) || !byte.TryParse(indexText, out var id)) return false;
        if (!block.TryGetValue("attack type", out var attackText) || !byte.TryParse(attackText, out var attack)) return false;
        if (!block.TryGetValue("knight name", out var name)) name = "";
        name = name.Trim('`').Trim();
        if (!block.TryGetValue("win", out var winText) || !TryParseUsorts(winText, 28, out var win)) return false;
        if (!block.TryGetValue("loss", out var lossText) || !TryParseUsorts(lossText, 28, out var loss)) return false;
        rider = new JoustRider(id, attack, name, win, loss);
        return true;
    }

    static bool TryParseUsorts(string text, int count, out ImmutableArray<ushort> values)
    {
        values = default;
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != count) return false;
        var parsed = new ushort[count];
        for (int index = 0; index < count; index++)
        {
            if (!ushort.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out parsed[index]))
                return false;
        }
        values = ImmutableArray.Create(parsed);
        return true;
    }

    static int Scalar(Dictionary<string, string> sections, string name, int fallback)
    {
        if (!sections.TryGetValue(name, out var text)) return fallback;
        var part = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    }

    static IEnumerable<int> Integers(Dictionary<string, string> sections, string name)
    {
        if (!sections.TryGetValue(name, out var text)) yield break;
        foreach (string part in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var value)) yield return value;
        }
    }
}
