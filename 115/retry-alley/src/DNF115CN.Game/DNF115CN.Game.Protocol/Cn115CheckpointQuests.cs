using System;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public static class Cn115CheckpointQuests
{
	public const ushort Quest = 23053;

	public const uint InitialProgress = 73u;

	public static bool Supported(ushort quest, PvfQuestObjectives.Objective? objective)
	{
		if (objective is not PvfQuestObjectives.Checkpoints checkpoints || checkpoints.Difficulty != -1)
		{
			return false;
		}
		PvfQuestObjectives.CheckpointTarget[] expected = quest switch
		{
			23053 => new[] { new PvfQuestObjectives.CheckpointTarget(109019626, 7, 3), new PvfQuestObjectives.CheckpointTarget(109019627, 7, 1), new PvfQuestObjectives.CheckpointTarget(109019630, -1, -1) },
			23054 => new[] { new PvfQuestObjectives.CheckpointTarget(109019626, 1, 8), new PvfQuestObjectives.CheckpointTarget(109019627, 2, 5), new PvfQuestObjectives.CheckpointTarget(109019630, -1, -1) },
			23055 => new[] { new PvfQuestObjectives.CheckpointTarget(109019626, 0, 9), new PvfQuestObjectives.CheckpointTarget(109019627, 3, 6), new PvfQuestObjectives.CheckpointTarget(109019628, 5, 2), new PvfQuestObjectives.CheckpointTarget(109019630, -1, -1) },
			23099 => new[] { new PvfQuestObjectives.CheckpointTarget(109019626, 1, 8), new PvfQuestObjectives.CheckpointTarget(109019627, 3, 5), new PvfQuestObjectives.CheckpointTarget(109019628, 1, 3), new PvfQuestObjectives.CheckpointTarget(109019629, 2, 1), new PvfQuestObjectives.CheckpointTarget(109019630, -1, -1) },
			23105 => new[] { new PvfQuestObjectives.CheckpointTarget(109019626, 8, 2), new PvfQuestObjectives.CheckpointTarget(109019630, -1, -1) },
			23130 => new[] { new PvfQuestObjectives.CheckpointTarget(109019626, 6, 15), new PvfQuestObjectives.CheckpointTarget(109019627, 2, 10), new PvfQuestObjectives.CheckpointTarget(109019628, 0, 1), new PvfQuestObjectives.CheckpointTarget(109019630, -1, -1) },
			_ => Array.Empty<PvfQuestObjectives.CheckpointTarget>()
		};
		return expected.Length > 0 && checkpoints.Dungeon == (quest switch { 23053 => 100005114, 23054 => 100005115, 23055 => 100005116, 23099 => 100005220, 23105 => 100005232, 23130 => 100005276, _ => 0 })
			&& checkpoints.Targets.SequenceEqual(expected);
	}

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

	/// <summary>
	/// The 2026 scenario checkpoint routes below have PVF-authored actor/grid targets and
	/// pass the builder's timed-neutral-actor binding validation. Their 3–5 targets use
	/// the existing idempotent count-progress store and ordinary quest-progress projection;
	/// they do not use the three-bit flag response reserved for Verified() routes.
	/// </summary>
	public static bool CounterProgressSupported(ushort quest, PvfQuestObjectives.Objective? objective)
	{
		return (quest is 23054 or 23055 or 23099 or 23130) && Supported(quest, objective);
	}

	public static bool DefaultRouteSupported(ushort quest, PvfQuestObjectives.Objective? objective)
	{
		return Verified(quest, objective) || CounterProgressSupported(quest, objective);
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
		return code >= 109019626 && code <= 109019630;
	}
}
