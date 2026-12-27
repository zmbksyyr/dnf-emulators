using System;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class QuestElevatorState
{
	private readonly byte _stages;

	public byte Stages { get; }

	public byte Counter { get; private set; }

	public bool Completed { get; private set; }

	public byte CompletionState
	{
		get
		{
			if (Counter >= _stages)
			{
				return 2;
			}
			return 1;
		}
	}

	public QuestElevatorState(byte stages)
	{
		_stages = stages;
		if (_stages != 4)
		{
			throw new ArgumentOutOfRangeException("stages");
		}
		Stages = _stages;
	}

	public byte[]? Tick()
	{
		if (!Completed && Counter < _stages)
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
