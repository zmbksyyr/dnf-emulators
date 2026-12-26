using System;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115WeiyangApproximateLoot
{
    // 1.1 RVA 115a800 selects a trade template, otherwise the sealed template
    // (115bc80/115bcb0). A drop cannot start with an already opened seal.
    internal static PvfWeiyangCompoundOutcomeCatalog.Odd DropTemplate(PvfWeiyangCompoundOutcomeCatalog.Odd[] rows) =>
        rows.FirstOrDefault(o => o.Trade == "trade") ?? rows.Single(o => o.Trade == "seal");

    // RVA 115b240 excludes zero only from a real-jade band which crosses zero.
    internal static int RollDropValue(Random rng, int minimum, int maximum, bool real)
    {
        if (!real || minimum > 0 || maximum < 0) return rng.Next(minimum, checked(maximum + 1));
        if (minimum == maximum) throw new InvalidDataException("Real odd band has no nonzero value");
        int sample = rng.Next(minimum, maximum);
        return sample < 0 ? sample : sample + 1;
    }

    // Native 115a600: a base draw plus a separate draw for every matching effect.
    // Summing weights first changes both the distribution and random consumption.
    private int DrawCount(WeiyangRunInfo run, string effect, long weight, int denominator)
    {
        int count = RollCount(weight, denominator, random);
        if (!options.ApplyAdditionalDropEffects) return count;

        var additions = compass.Effects(run.Compass.State).Where(e => e.Kind == effect).ToArray();
        if (additions.Length > 8 || additions.Any(e => e.Value < 0 || e.Value > 50))
            throw new InvalidDataException("Unsupported approximate additional-drop effect");

        foreach (var addition in additions)
            count = checked(count + RollCount(checked(weight * addition.Value) / 100, denominator, random));
        return count;
    }

    // Native 115bc10/115bd60: each independent roll can round up separately.
    // This is deliberately conservative even when additional effects are disabled.
    private static long MaximumDrawCount(long weight, int denominator, bool additional = true)
    {
        if (weight < 0 || denominator <= 0) throw new ArgumentOutOfRangeException(nameof(weight));
        long Ceiling(long value) => value / denominator + (value % denominator == 0 ? 0 : 1);
        return checked(Ceiling(weight) + (additional ? 8 * Ceiling(checked(weight * 50) / 100) : 0));
    }
}
