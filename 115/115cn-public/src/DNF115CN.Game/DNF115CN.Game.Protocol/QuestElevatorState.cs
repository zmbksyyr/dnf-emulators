using System;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class QuestElevatorState
{
	public byte Stages { get; }

	public byte Counter { get; private set; }

	public bool Completed { get; private set; }

	public byte CompletionState
	{
		get
		{
			if (Counter >= stages_P)
			{
				return 2;
			}
			return 1;
		}
	}

	private byte stages_P;

	public QuestElevatorState(byte stages)
	{
		stages_P = stages;
		if (stages_P != 4)
		{
			throw new ArgumentOutOfRangeException("stages");
		}
		Stages = stages_P;
	}

	public byte[]? Tick()
	{
		if (!Completed && Counter < stages_P)
		{
			return ElevatorCn115.Build(++Counter, 0);
		}
		return null;
	}

	public byte[]? Complete()
	{
		if (Completed)
		{
			return null;
		}
		Completed = true;
		return ElevatorCn115.Build(Counter, CompletionState);
	}
}
