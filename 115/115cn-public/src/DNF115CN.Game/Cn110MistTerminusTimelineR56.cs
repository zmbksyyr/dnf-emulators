#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.SpecialDungeons;

/// <summary>
/// Durable third-floor Mist terminus timer observations. The four authored
/// integers remain opaque until their client projection is evidenced; the
/// phase VM remains the sole owner of timer scheduling and deadlines.
/// </summary>
public sealed partial class ModernRaidRun
{
    private const int MistTerminusPulseLimit = 10000;

    public sealed record MistTerminusPulse(
        long Serial,
        int Phase,
        long AtMilliseconds,
        int First,
        int Second,
        int Third,
        int Fourth);

    private readonly List<MistTerminusPulse> mistTerminusPulses = new();
    private long mistTerminusPulseSerial;

    public IReadOnlyList<MistTerminusPulse> MistTerminusPulses => mistTerminusPulses.ToArray();

    public long MistTerminusPulseSerial => mistTerminusPulseSerial;

    /// <summary>
    /// Moves authored, timer-fired third-floor signals out of the phase queue
    /// and into the run checkpoint. This does not invent a duration, packet
    /// opcode, reward, restriction-board rule, or meaning for the four values.
    /// </summary>
    private void ApplyMistTerminusTimeline()
    {
        if (RaidId != 11 || phase.Symbol("floor") != 3)
        {
            return;
        }

        ModernRaidPhase.Effect[] effects = phase.TakeEffects("send raid set timer");
        if (effects.Length == 0)
        {
            return;
        }
        if (mistTerminusPulses.Count > MistTerminusPulseLimit - effects.Length)
        {
            throw new InvalidDataException("Mist terminus pulse budget exhausted");
        }

        long nowMilliseconds = phase.Now.ToUnixTimeMilliseconds();
        foreach (ModernRaidPhase.Effect effect in effects)
        {
            if (effect.Values.Length != 4 || effect.Values.Any(value => !value.IsInteger))
            {
                throw new InvalidDataException("Invalid Mist terminus timer effect");
            }

            long observedAt = effect.AtMilliseconds ?? nowMilliseconds;
            if (observedAt < 0 || observedAt > nowMilliseconds)
            {
                throw new InvalidDataException("Invalid Mist terminus timer timestamp");
            }

            mistTerminusPulses.Add(new MistTerminusPulse(
                checked(++mistTerminusPulseSerial),
                phaseIndex,
                observedAt,
                effect.Values[0].Bits,
                effect.Values[1].Bits,
                effect.Values[2].Bits,
                effect.Values[3].Bits));
        }
    }

    private void RestoreMistTerminusTimeline(Checkpoint saved)
    {
        MistTerminusPulse[] pulses = saved.MistTerminusPulses ?? Array.Empty<MistTerminusPulse>();
        if (saved.MistTerminusPulseSerial < 0 || pulses.Length > MistTerminusPulseLimit ||
            (RaidId != 11 && (pulses.Length != 0 || saved.MistTerminusPulseSerial != 0)) ||
            saved.MistTerminusPulseSerial != pulses.Length ||
            pulses.Select(pulse => pulse.Serial).Distinct().Count() != pulses.Length ||
            !pulses.SequenceEqual(pulses.OrderBy(pulse => pulse.Serial)) ||
            pulses.Any(pulse => pulse.Serial <= 0 || pulse.Serial > saved.MistTerminusPulseSerial ||
                pulse.Phase < 0 || pulse.Phase >= phases.Length || pulse.Phase > saved.PhaseIndex ||
                pulse.AtMilliseconds < 0 || pulse.AtMilliseconds > saved.Phase.NowMilliseconds))
        {
            throw new InvalidDataException("Invalid Mist terminus timeline checkpoint");
        }

        mistTerminusPulses.AddRange(pulses);
        mistTerminusPulseSerial = saved.MistTerminusPulseSerial;
    }
}
