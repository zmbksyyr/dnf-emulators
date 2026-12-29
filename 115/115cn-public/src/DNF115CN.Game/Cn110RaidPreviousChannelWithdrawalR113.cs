using System;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn110RaidPreviousChannelWithdrawalR113
{
	public static SpecialDungeonCommitResult? Resolve(
		Func<SpecialDungeonCommitResult?> readReceipt,
		Func<SpecialDungeonCommitResult?> commit)
	{
		ArgumentNullException.ThrowIfNull(readReceipt);
		ArgumentNullException.ThrowIfNull(commit);
		return readReceipt() ?? commit();
	}
}
