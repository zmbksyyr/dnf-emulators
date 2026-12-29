#nullable enable
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110SkillReplayR141
{
    public static string Resolve(long account, long character, ushort opcode, ushort sequence, byte[] request) =>
        Cn110SkillWireReplayR139.Resolve(account, character, opcode, sequence, request);

    public static byte[] Success() => [1];
}
