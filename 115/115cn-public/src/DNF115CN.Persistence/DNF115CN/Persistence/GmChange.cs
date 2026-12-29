using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DNF115CN.Persistence;

public sealed record GmChange(byte? Growth = null, byte? Awakening = null, byte Unlock = 0, int AddSp = 0, int AddCustomization = 0, long[]? DeleteItems = null, ushort[]? CompleteQuests = null, long[]? DeleteMail = null, byte? Level = null, long? Experience = null, long? Gold = null, long? Cash = null, uint? Material = null, uint? MaterialCount = null, ushort[]? ReadyQuests = null, ushort[]? AbandonQuests = null, ushort[]? UncompleteQuests = null, BlackDiamondExtension? BlackDiamond = null, Dictionary<ushort, byte>? QuestAnswers = null, QuestRecord[]? AcceptQuests = null, ushort[]? AccountScopedUncompleteQuests = null)
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool RepairTutorial { get; init; }
}
