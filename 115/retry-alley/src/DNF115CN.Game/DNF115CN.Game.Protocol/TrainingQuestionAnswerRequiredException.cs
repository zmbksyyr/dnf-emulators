using System;

namespace DNF115CN.Game.Protocol;

public sealed class TrainingQuestionAnswerRequiredException(ushort quest) : ArgumentException($"Unverified training auto-clear answer for quest {quest}")
{
	public ushort Quest { get; } = quest;
}
