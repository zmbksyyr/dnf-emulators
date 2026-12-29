using System;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public static class Cn115CheckpointQuests
{
	public const ushort Quest = 23053;

	public const uint InitialProgress = 73u;

	public static bool Verified(ushort quest, PvfQuestObjectives.Objective? objective)
	{
		if (objective is not PvfQuestObjectives.Checkpoints checkpoints
			|| checkpoints.Difficulty != -1
			|| checkpoints.Dungeon <= 0
			|| checkpoints.Targets.Length == 0
			|| checkpoints.Targets.Length > 9)
		{
			return false;
		}
		PvfQuestObjectives.CheckpointTarget last = checkpoints.Targets[^1];
		if (last.Monster != 109019630 || last.X != -1 || last.Y != -1)
		{
			return false;
		}
		for (int i = 0; i < checkpoints.Targets.Length; i++)
		{
			PvfQuestObjectives.CheckpointTarget t = checkpoints.Targets[i];
			if (t.Monster <= 0 || !CapturedActor((uint)t.Monster))
			{
				return false;
			}
			if (i < checkpoints.Targets.Length - 1 && (t.X < 0 || t.Y < 0))
			{
				return false;
			}
		}
		return true;
	}

	public static uint ProgressMask(ushort quest, PvfQuestObjectives.Checkpoints points)
	{
		if (!Verified(quest, points))
		{
			throw new ArgumentException("Checkpoint progress is not resolved for this quest", "quest");
		}
		return Enumerable.Range(0, points.Targets.Length).Aggregate(0u, (uint mask, int index) => mask | TargetFlag(index));
	}

	public static uint TargetFlag(int index)
	{
		// Verified from CN115 client (sub_147ac2f70 / sub_147ad0fd0 / sub_147aedd20):
		// uint32 trigger encodes up to 9 x 3-bit slots (bits 0..26), slot i at 1u << (i * 3).
		if (index < 0 || index >= 9)
		{
			throw new ArgumentOutOfRangeException("index");
		}
		return 1u << (index * 3);
	}

	public static bool CapturedActor(uint code)
	{
		return code >= 109019626u && code <= 109019630u;
	}
}
