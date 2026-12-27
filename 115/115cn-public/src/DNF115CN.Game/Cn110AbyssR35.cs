#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

public static class Cn110AbyssR35
{
    public sealed record LegacyRecord(bool Valid, int UnclaimedItems, int Omens);
    public static LegacyRecord RecoverLegacy(LegacyRecord record) => record.Valid ? record : record with { Valid=true };
    public static int CompensationItems(LegacyRecord record) => Math.Max(0,record.UnclaimedItems);
    public static LegacyRecord AddOmen(LegacyRecord record, int amount) => record with { Omens=Math.Max(0,record.Omens+amount) };
    public static LegacyRecord RedeemOmen(LegacyRecord record, int amount) => record.Omens>=amount ? record with { Omens=record.Omens-amount } : throw new InvalidOperationException("insufficient omen");
}
