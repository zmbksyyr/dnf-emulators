using System;

namespace DNF115CN.Game.Protocol;

public sealed class TrainingGuideCapacityException : Exception
{
	public TrainingGuideCapacityException()
		: base("Training rewards do not fit the bag")
	{
	}
}
