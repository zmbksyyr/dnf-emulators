using System;
using System.Collections.Generic;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115QuestEvidence
{
	public sealed record Entry(ushort Id, long BeforeExperience, byte AfterLevel, string FinishHex, string TriggerHex)
	{
		public QuestCompletionCn115.Reply Finish => QuestCompletionCn115.Parse(Convert.FromHexString(FinishHex));
	}

	public static IReadOnlyList<Entry> Entries { get; } = Array.Empty<Entry>();
}
