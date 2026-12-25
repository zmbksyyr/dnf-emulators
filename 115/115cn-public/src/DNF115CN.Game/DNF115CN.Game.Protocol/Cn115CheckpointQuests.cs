using System;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public static class Cn115CheckpointQuests
{
	public const ushort Quest = 23053;

	public const uint InitialProgress = 73u;

	public static bool Verified(ushort quest, PvfQuestObjectives.Objective? objective)
	{
		PvfQuestObjectives.Checkpoints checkpoints = objective as PvfQuestObjectives.Checkpoints;
		bool flag = (object)checkpoints != null && checkpoints.Difficulty == -1;
		bool flag2;
		if (flag)
		{
			int dungeon = checkpoints.Dungeon;
			if (quest != 23053)
			{
				if (quest != 23105 || dungeon != 100005232)
				{
					goto IL_00da;
				}
				flag2 = checkpoints.Targets.SequenceEqual(new PvfQuestObjectives.CheckpointTarget[2]
				{
					new PvfQuestObjectives.CheckpointTarget(109019626, 8, 2),
					new PvfQuestObjectives.CheckpointTarget(109019630, -1, -1)
				});
			}
			else
			{
				if (dungeon != 100005114)
				{
					goto IL_00da;
				}
				flag2 = checkpoints.Targets.SequenceEqual(new PvfQuestObjectives.CheckpointTarget[3]
				{
					new PvfQuestObjectives.CheckpointTarget(109019626, 7, 3),
					new PvfQuestObjectives.CheckpointTarget(109019627, 7, 1),
					new PvfQuestObjectives.CheckpointTarget(109019630, -1, -1)
				});
			}
			goto IL_00dc;
		}
		goto IL_00de;
		IL_00de:
		return flag;
		IL_00dc:
		flag = flag2;
		goto IL_00de;
		IL_00da:
		flag2 = false;
		goto IL_00dc;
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
		return index switch
		{
			0 => 1u,
			1 => 8u,
			2 => 64u,
			_ => throw new ArgumentOutOfRangeException("index"),
		};
	}

	public static bool CapturedActor(uint code)
	{
		if (code - 109019626 <= 1 || code == 109019630)
		{
			return true;
		}
		return false;
	}
}
