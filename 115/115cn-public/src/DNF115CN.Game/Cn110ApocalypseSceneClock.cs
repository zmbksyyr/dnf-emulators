using System;
using System.Buffers.Binary;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public static partial class Cn115LegionState
{
    // Native e9bcf0: only the scene-entry projection may use the previous clock.
    // Build(run) and persisted progress always retain the current entry time.
    public static byte[] SceneEntry(LegionRun run, bool previousFirstBossClock = false)
    {
        byte[] body = Build(run);
        if (previousFirstBossClock && run.Phase == 1 && run.Apocalypse is { } apocalypse)
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(202), apocalypse.PreviousFirstBossEnteredAt);
        if (run.State == LegionRun.RunState.Result)
        {
            int offset = run.Content == "ForestOfAwakeningHard" ? 2 : 3;
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset), 2);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset + 4), 0);
        }
        return body;
    }
}
