#nullable enable
using System;
using System.Collections.Generic;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.SpecialDungeons;

/// <summary>
/// Owned Mist raid element state transitions.  The caller must still prove the
/// native client action before invoking these transitions; no opcode is guessed
/// here.  State lives in <see cref="ModernRaidRun"/>'s existing checkpointed
/// element map, so a successful store transaction survives reconnect/restart.
/// </summary>
public sealed partial class ModernRaidRun
{
    public bool ExchangeMistElements(long actor, long peer, DateTimeOffset now)
    {
        if (RaidId != 11 || State != RunState.Fighting || actor == peer ||
            !CanAct(actor, now) || !CanAct(peer, now) ||
            !members.TryGetValue(actor, out Member? left) ||
            !members.TryGetValue(peer, out Member? right) ||
            left.Party == 0 || left.Party != right.Party)
        {
            return false;
        }

        byte first = mistElements.GetValueOrDefault(actor, (byte)5);
        byte second = mistElements.GetValueOrDefault(peer, (byte)5);
        if (first > 5 || second > 5 || first == second)
        {
            return false;
        }

        SetMistElement(actor, second);
        SetMistElement(peer, first);
        return true;
    }

    public bool ConsumeMistElement(long actor, byte expected, DateTimeOffset now)
    {
        if (RaidId != 11 || State != RunState.Fighting || expected > 4 ||
            !CanAct(actor, now) || !mistElements.TryGetValue(actor, out byte held) ||
            held != expected)
        {
            return false;
        }

        mistElements.Remove(actor);
        return true;
    }

    private void SetMistElement(long character, byte element)
    {
        if (element == 5)
        {
            mistElements.Remove(character);
            return;
        }
        if (element > 4)
        {
            throw new InvalidOperationException("Invalid Mist element");
        }
        mistElements[character] = element;
    }
}
