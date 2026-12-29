#nullable enable
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Stable request identities for remaining item-backed account and equipment services.</summary>
public static class Cn110ServiceDurableWireReplayR420
{
    public static string Gauge(long account, long character, string gauge, ushort sequence, byte[] request) => Resolve(account, character, $"gauge-{gauge}", sequence, request);
    public static string Fatigue(long account, long character, ushort sequence, byte[] request) => Resolve(account, character, "fatigue-recovery", sequence, request);
    public static string AsrahanRecovery(long account, long character, ushort sequence, byte[] request) => Resolve(account, character, "asrahan-recovery", sequence, request);
    public static string EquipmentAwakening(long account, long character, ushort sequence, byte[] request) => Resolve(account, character, "equipment-awakening", sequence, request);
    public static string Oath(long account, long character, ushort sequence, byte[] request) => Resolve(account, character, "oath-selection", sequence, request);
    public static string Option(long account, long character, ushort opcode, ushort sequence, byte[] request) => Resolve(account, character, $"equipment-option-{opcode}", sequence, request);
    public static string Sole(long account, long character, ushort opcode, ushort sequence, byte[] request) => Resolve(account, character, $"sole-equipment-{opcode}", sequence, request);

    private static string Resolve(long account, long character, string family, ushort sequence, byte[] request) =>
        Cn110EconomicWireReplayR130.Resolve(account, character, family, sequence, request);
}
