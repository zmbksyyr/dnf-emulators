using System;

namespace DNF115CN.Protocol.Game;

public static partial class LegionCommandCn115
{
    // Native 1.1.0 RVA 1731400: C2044 uses 16, despite its five meaningful bytes.
    // Shared by request parsing and response padding; other commands retain their layout.
    public static int BlockSize(ushort opcode) => opcode switch
    {
        Start or Enter or CloisterSelection or DuskySelection or ForestSelection => 8,
        Abandon or Reward or IspinsSelection or VenusOperationSelect or VenusEndAtPhase4
            or OperationSelect or RoleSelect => 16,
        VenusRelic => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(opcode))
    };
}
