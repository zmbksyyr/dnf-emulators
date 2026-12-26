using System;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn110NabelRoomCommitRecoveryR116
{
	public static string WireReceipt(string process, (long Connection, ushort Opcode, ushort Sequence) key) =>
		$"nabel-room-wire:{process}:{key.Connection}:{key.Opcode}:{key.Sequence}";

	public static SpecialDungeonCommitResult? Resolve(
		Func<SpecialDungeonCommitResult?> readReceipt,
		Func<SpecialDungeonCommitResult?> commit) => readReceipt() ?? commit();
}
