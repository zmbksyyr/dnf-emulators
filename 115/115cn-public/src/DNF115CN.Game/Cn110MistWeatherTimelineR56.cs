#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.SpecialDungeons;

/// <summary>
/// Durable first-floor Mist weather timeline observations. The four authored
/// integers are intentionally kept opaque until the client projection is
/// evidenced; the phase VM remains the sole owner of timer deadlines.
/// </summary>
public sealed partial class ModernRaidRun
{
    private const int MistWeatherPulseLimit = 10000;

    public sealed record MistWeatherPulse(
        long Serial,
        int Phase,
        long AtMilliseconds,
        int First,
        int Second,
        int Third,
        int Fourth);

    private readonly List<MistWeatherPulse> mistWeatherPulses = new();
    private long mistWeatherPulseSerial;

    public IReadOnlyList<MistWeatherPulse> MistWeatherPulses => mistWeatherPulses.ToArray();

    public long MistWeatherPulseSerial => mistWeatherPulseSerial;

    /// <summary>
    /// Moves authored, timer-fired first-floor weather pulses out of the phase
    /// queue and into the run checkpoint. This does not invent a duration,
    /// packet opcode, reward, or interpretation for the four values.
    /// </summary>
    private void ApplyMistWeatherTimeline()
    {
        if (RaidId != 11 || phase.Symbol("floor") != 1)
        {
            return;
        }

        ModernRaidPhase.Effect[] effects = phase.TakeEffects("send raid set timer");
        if (effects.Length == 0)
        {
            return;
        }
        if (mistWeatherPulses.Count > MistWeatherPulseLimit - effects.Length)
        {
            throw new InvalidDataException("Mist weather pulse budget exhausted");
        }

        foreach (ModernRaidPhase.Effect effect in effects)
        {
            if (effect.Values.Length != 4 || effect.Values.Any(value => !value.IsInteger))
            {
                throw new InvalidDataException("Invalid Mist weather timer effect");
            }

            long observedAt = effect.AtMilliseconds ?? phase.Now.ToUnixTimeMilliseconds();
            if (observedAt < 0 || observedAt > phase.Now.ToUnixTimeMilliseconds())
            {
                throw new InvalidDataException("Invalid Mist weather timer timestamp");
            }

            mistWeatherPulses.Add(new MistWeatherPulse(
                checked(++mistWeatherPulseSerial),
                phaseIndex,
                observedAt,
                effect.Values[0].Bits,
                effect.Values[1].Bits,
                effect.Values[2].Bits,
                effect.Values[3].Bits));
        }
    }

    private void RestoreMistWeatherTimeline(Checkpoint saved)
    {
        MistWeatherPulse[] pulses = saved.MistWeatherPulses ?? Array.Empty<MistWeatherPulse>();
        if (saved.MistWeatherPulseSerial < 0 || pulses.Length > MistWeatherPulseLimit ||
            (RaidId != 11 && (pulses.Length != 0 || saved.MistWeatherPulseSerial != 0)) ||
            saved.MistWeatherPulseSerial != pulses.Length ||
            pulses.Select(pulse => pulse.Serial).Distinct().Count() != pulses.Length ||
            !pulses.SequenceEqual(pulses.OrderBy(pulse => pulse.Serial)) ||
            pulses.Any(pulse => pulse.Serial <= 0 || pulse.Serial > saved.MistWeatherPulseSerial ||
                pulse.Phase < 0 || pulse.Phase >= phases.Length || pulse.Phase > saved.PhaseIndex ||
                pulse.AtMilliseconds < 0 || pulse.AtMilliseconds > saved.Phase.NowMilliseconds))
        {
            throw new InvalidDataException("Invalid Mist weather timeline checkpoint");
        }

        mistWeatherPulses.AddRange(pulses);
        mistWeatherPulseSerial = saved.MistWeatherPulseSerial;
    }
}
