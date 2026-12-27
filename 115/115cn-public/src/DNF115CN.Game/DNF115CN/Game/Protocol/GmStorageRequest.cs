using System;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed record GmStorageRequest(long CharacterId, Guid RequestId, string Revision, byte Space = 2, ushort Capacity = 0, uint Amount = 0u, bool Deposit = true, ItemMoveCn115.Request? Move = null, short[]? Permutation = null);
