#nullable enable
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Stable request identities for already-atomic equipment utility operations.
/// This changes only replay scope; the authoritative inventory services still
/// validate every item, wallet, PVF rule and response inside their transaction.
/// </summary>
public static class Cn110EquipmentUtilityWireReplayR360
{
    public static string Repair(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "equipment-repair", sequence, request);

    public static string AvatarDisjoint(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "avatar-disjoint", sequence, request);

    public static string AvatarRecast(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "avatar-recast", sequence, request);

    public static string Compound(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "compound-item", sequence, request);

    public static string DevilRepair(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "devil-repair", sequence, request);

    public static string DevilStamina(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "devil-stamina", sequence, request);

    public static string SkillDiscard(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "skill-material-discard", sequence, request);

    public static string UpgradeTicket(long account, long character, ushort sequence, byte[] request) =>
        Resolve(account, character, "upgrade-ticket", sequence, request);

    private static string Resolve(long account, long character, string family, ushort sequence, byte[] request) =>
        Cn110EconomicWireReplayR130.Resolve(account, character, family, sequence, request);
}
