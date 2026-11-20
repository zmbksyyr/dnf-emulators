// Account and character records. One account per person, keyed by Mid
// (the account string the launcher sends). One account owns many characters.

namespace DnfServer.Game;

public sealed record Account(int Id, string Mid, string? LastLoginIp, DateTimeOffset? LastLoginAt, DateTimeOffset CreatedAt);

public sealed record Character(
    int Id,
    int AccountId,
    int Slot,
    string Name,
    byte Job,
    byte GrowType,
    byte Level,
    int TownId,
    int AreaId,
    int X,
    int Y,
    long Exp);
