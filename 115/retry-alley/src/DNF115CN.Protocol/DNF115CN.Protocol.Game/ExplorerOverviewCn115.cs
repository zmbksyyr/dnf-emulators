using System.Collections.Generic;

namespace DNF115CN.Protocol.Game;

public sealed record ExplorerOverviewCn115(uint Level, ulong Experience, ushort Characters, IReadOnlyDictionary<byte, (uint Points, uint Remainder)> Wallets, IReadOnlyDictionary<uint, uint> Purchases);
