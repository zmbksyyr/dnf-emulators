#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FreshRoot;

internal sealed record ChallengeRule(int Id, int Category, string Kind, int Goal, int Main, int Sub,
    int[] Conditions, int[] Requires, int Item, int Quantity, int Emotion);

internal readonly record struct ChallengeView(int Id, int Count, int Goal, bool Completed, bool Claimed, int FinishedDate);

internal static partial class ChallengeCatalog
{
    // Define the indexes lazily. The generated rules are in a different partial file.
    private static readonly Lazy<Dictionary<int, ChallengeRule>> Index = new(BuildIndex);
    private static Dictionary<int, ChallengeRule> BuildIndex() => Rules.ToDictionary(r => r.Id);
    internal static ChallengeRule? Find(int id) => Index.Value.GetValueOrDefault(id);
}

internal sealed partial class ChallengeLedger
{
    public Dictionary<int,int> Counts { get; set; } = new();
    public Dictionary<int,int> Finished { get; set; } = new();
    public HashSet<int> Claimed { get; set; } = new();
    public Dictionary<int,HashSet<int>> Distinct { get; set; } = new();
    public int DailyDay { get; set; }
    public int DailyStreak { get; set; }
    [JsonIgnore] internal bool Dirty { get; private set; }

    internal static ChallengeLedger Read(string? text) => string.IsNullOrEmpty(text)
        ? new() : JsonSerializer.Deserialize<ChallengeLedger>(text) ?? new();

    internal ChallengeView View(ChallengeRule rule)
    {
        bool done = Finished.TryGetValue(rule.Id, out int date);
        bool claimed = Claimed.Contains(rule.Id) || (done && rule.Item == 0 && rule.Emotion == 0);
        return new(rule.Id, Counts.GetValueOrDefault(rule.Id), rule.Goal, done, claimed, date);
    }

    private bool Enabled(ChallengeRule rule) => !Finished.ContainsKey(rule.Id) && rule.Requires.All(Finished.ContainsKey);

    internal void Observe(ChallengeRule rule, int value)
    {
        if (!Enabled(rule)) return;
        int count = Math.Clamp(value, 0, rule.Goal);
        if (Counts.GetValueOrDefault(rule.Id) != count)
        {
            if (count == 0) Counts.Remove(rule.Id);
            else Counts[rule.Id] = count;
            Dirty = true;
        }
        if (count == rule.Goal)
        {
            Finished[rule.Id] = checked((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Dirty = true;
        }
    }

    internal void Add(ChallengeRule rule, int amount = 1)
    {
        if (amount <= 0 || !Enabled(rule)) return;
        Observe(rule, (int)Math.Min(rule.Goal, (long)Counts.GetValueOrDefault(rule.Id) + amount));
    }

    internal void Remember(ChallengeRule rule, int key)
    {
        if (!Enabled(rule)) return;
        if (!Distinct.TryGetValue(rule.Id, out var seen)) Distinct[rule.Id] = seen = new();
        if (!seen.Add(key)) return;
        Dirty = true;
        Observe(rule, seen.Count);
    }

    // Yesterday still leaves all of today to continue the streak.
    // A missed service day only resets unfinished progress.
    internal int CurrentDailyStreak(int day) =>
        DailyDay > 0 && DailyDay >= day-1 ? DailyStreak : 0;

    internal void DailyClear(int day)
    {
        if (day <= DailyDay) return;
        DailyStreak = day == DailyDay + 1 ? DailyStreak + 1 : 1;
        DailyDay = day;
        Dirty = true;
    }
}
