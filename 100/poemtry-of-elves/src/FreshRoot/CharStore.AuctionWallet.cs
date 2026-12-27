#nullable enable
namespace FreshRoot;

public sealed partial class CharStore
{
    // The character snapshot used to price the trade must still be current.
    internal CharRow? SettleAuctionWallet(CharRow? row, string account, long goldDelta, long ceraCredit = 0)
    {
        if (row == null || row.AccountId != account || ceraCredit is < 0 or > int.MaxValue) return null;
        int gold = GetGold(row);
        if (goldDelta < -gold || goldDelta > int.MaxValue - gold) return null;
        int next = gold + (int)goldDelta;
        string state = goldDelta == 0 ? row.StateJson : WithGold(row.StateJson, next);
        if (GetGold(row with { StateJson = state }) != next) return null;
        return CommitCharacterState(row, state, ceraCredit: (int)ceraCredit);
    }
}
