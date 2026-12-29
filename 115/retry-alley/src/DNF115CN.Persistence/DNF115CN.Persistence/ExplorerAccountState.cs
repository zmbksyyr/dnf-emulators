using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record ExplorerAccountState(long Experience, string CreatedAt, byte[] Name, IReadOnlyList<ExplorerWallet> Wallets, IReadOnlyDictionary<uint, uint> Purchases);
