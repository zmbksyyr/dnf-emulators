using System;
using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110LegionPhaseRecoveryWait
{
    private readonly Dictionary<string, (long Attempt, DateTimeOffset Since)> pending = new();

    public bool Elapsed(string runId, long attempt, DateTimeOffset now)
    {
        if (!pending.TryGetValue(runId, out var wait) || wait.Attempt != attempt)
        {
            pending[runId] = (attempt, now);
            return false;
        }
        return now - wait.Since >= TimeSpan.FromSeconds(10);
    }

    public void Clear(string runId) => pending.Remove(runId);
}
