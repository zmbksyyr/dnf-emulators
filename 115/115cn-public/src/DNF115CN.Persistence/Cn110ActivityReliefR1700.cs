#nullable enable
using System;

namespace DNF115CN.Persistence;

public class Cn110ActivityReliefOptionsR1700
{
    public bool Enabled { get; set; } = true;
    public int ProgressMultiplier { get; set; } = 2;
    public int OnlineTimeMultiplier { get; set; } = 3;
    public int EpicGrowthMultiplier { get; set; } = 2;
    public int FreeDailyTaskSwaps { get; set; } = 3;
    public int ClubSignHonor { get; set; } = 50;
    public int[] DailyTaskGoals { get; set; } = [1, 3, 1, 1, 1, 1];
    public int[] WeeklyTaskGoals { get; set; } = [3, 15, 6, 2, 2, 2];
}

/// <summary>
/// Process-wide activity relief policy. The server configures it once before any
/// gameplay service is composed. Defaults are intentionally useful when an older
/// server.json has no activityRelief section.
/// </summary>
public static class Cn110ActivityReliefR1700
{
    private static Cn110ActivityReliefOptionsR1700 current = Normalize(new());

    public static Cn110ActivityReliefOptionsR1700 Current => current;

    public static void Configure(Cn110ActivityReliefOptionsR1700? options) =>
        current = Normalize(options ?? new Cn110ActivityReliefOptionsR1700());

    public static int TaskGoal(bool weekly, int kind)
    {
        int[] fallback = weekly ? [6, 30, 15, 4, 3, 4] : [1, 5, 3, 1, 1, 1];
        if (!current.Enabled || kind < 0 || kind >= 6) return fallback[Math.Clamp(kind, 0, 5)];
        return (weekly ? current.WeeklyTaskGoals : current.DailyTaskGoals)[kind];
    }

    public static bool FreeDailySwap(int completedSwaps) =>
        current.Enabled && completedSwaps < current.FreeDailyTaskSwaps;

    public static long Progress(long amount) => Scale(amount, current.ProgressMultiplier);
    public static long OnlineSeconds(long amount) => Scale(amount, current.OnlineTimeMultiplier);
    public static int EpicGrowth(int amount) => checked((int)Scale(amount, current.EpicGrowthMultiplier));
    public static int ClubHonor => current.Enabled ? current.ClubSignHonor : 10;

    private static long Scale(long amount, int multiplier) =>
        current.Enabled && amount > 0 ? checked(amount * multiplier) : amount;

    private static Cn110ActivityReliefOptionsR1700 Normalize(Cn110ActivityReliefOptionsR1700 options)
    {
        options.ProgressMultiplier = Math.Clamp(options.ProgressMultiplier, 1, 10);
        options.OnlineTimeMultiplier = Math.Clamp(options.OnlineTimeMultiplier, 1, 10);
        options.EpicGrowthMultiplier = Math.Clamp(options.EpicGrowthMultiplier, 1, 10);
        options.FreeDailyTaskSwaps = Math.Clamp(options.FreeDailyTaskSwaps, 0, 20);
        options.ClubSignHonor = Math.Clamp(options.ClubSignHonor, 1, 1000);
        options.DailyTaskGoals = Goals(options.DailyTaskGoals, [1, 3, 1, 1, 1, 1]);
        options.WeeklyTaskGoals = Goals(options.WeeklyTaskGoals, [3, 15, 6, 2, 2, 2]);
        return options;
    }

    private static int[] Goals(int[]? values, int[] fallback)
    {
        if (values is null || values.Length != 6) return fallback;
        var result = new int[6];
        for (int i = 0; i < result.Length; i++) result[i] = Math.Clamp(values[i], 1, 100000);
        return result;
    }
}
