#nullable enable
using System;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// Decodes the current-image 2718 mission UI C680 identity from the generic
/// activity command. The pinned current PVF and client parser contain IDs 0..1
/// in Daily and Weekly, and 0..9 in Accum. This is a bounded UI identity,
/// not proof that a request is authorized, eligible or should receive rewards.
/// No handler, state, reset, reply, transport or packet send is provided.
/// </summary>
public static class BuliangrenMissionRequestCn115
{
    public const uint Event = 2718;

    public enum Group : uint { Daily = 1, Weekly = 2, Accum = 3 }

    public readonly record struct MissionKey(Group Group, uint Id);

    public static bool TryDecodeKnown(ushort opcode, ActivityEventCn115.Command? command, out MissionKey key)
    {
        key = default;
        if (opcode != ActivityEventCn115.RewardCommand || command is null ||
            command.Event != Event || command.Words is null || command.Words.Length is not (2 or 3))
            return false;
        if (command.Words.Length == 3 && command.Words[2] != 0)
            return false;
        uint id = command.Words[0];
        uint group = command.Words[1];
        bool known = group switch
        {
            (uint)Group.Daily => id < 2,
            (uint)Group.Weekly => id < 2,
            (uint)Group.Accum => id < 10,
            _ => false
        };
        if (!known) return false;
        key = new MissionKey((Group)group, id);
        return true;
    }
}
