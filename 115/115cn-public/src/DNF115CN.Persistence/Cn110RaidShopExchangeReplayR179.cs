#nullable enable
using System;

namespace DNF115CN.Persistence;

public sealed partial class SqliteCashShopStore
{
    public byte[]? FindRaidShopExchangeR179(
        long account, long character, string operation, ReadOnlySpan<byte> request)
    {
        // R173 stores the request hash and exact response in character_item_use in
        // the same transaction as material consumption and item delivery. R179
        // deliberately reuses that proven receipt rather than adding a parallel ledger.
        return FindPreyRewardExchangeR173(account, character, operation, request);
    }
}
