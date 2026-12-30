using System;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public static class PvfLegionRoute
{
	public sealed record Route(int[] Order, int[][] Pools);

	private static int[] MorosAcceptanceOrder(PvfLegionCatalog.Definition rule)
	{
		(PvfLegionCatalog.Stage stage, int index)[] bosses = (from s in rule.Stages.Select((PvfLegionCatalog.Stage stage, int index) => (stage: stage, index: index))
			where s.stage.NameReference == "<7::DimensionCloister_Moros_name>"
			select s).ToArray();
		if (bosses.Length != 1 || (object)rule.Rotation == null)
		{
			throw new InvalidDataException("Moros acceptance requires the authored Cloister rotation");
		}
		int[][] array = rule.Rotation.Weeks.Where((int[] row) => row.Length == rule.LastPhase + 1 && row.Length != 0 && row[^1] == bosses[0].index).ToArray();
		if (array.Length != 1)
		{
			throw new InvalidDataException("Moros acceptance requires one authored terminal-Moros week");
		}
		return array[0].ToArray();
	}

	private static Route CreateCloisterRoute(PvfLegionCatalog.Definition rule, int[] order, int[] available)
	{
		if (rule.LastPhase != 2 || order.Length != 3 || order.Distinct().Count() != 3 || order.Any((int i) => i < 0 || i >= rule.Stages.Length) || !available.SequenceEqual(new int[4] { 0, 1, 2, 3 }))
		{
			throw new InvalidDataException("Current Cloister phase or memory pools changed");
		}
		return new Route(order, order.Select((int _, int phase) => (phase != rule.LastPhase) ? available[..3] : available.ToArray()).ToArray());
	}

	public static Route Create(PvfLegionCatalog.Definition rule, string difficulty, DateTime localTime, Random random, bool morosAcceptanceRotation = false)
	{
		int[] array = (rule.SemiRaid?.Rotation ?? rule.Rotation)?.At(localTime) ?? Enumerable.Range(0, rule.LastPhase + 1).ToArray();
		if (morosAcceptanceRotation && rule.Name == "Dimension Cloister")
		{
			array = MorosAcceptanceOrder(rule);
		}
		if (rule.OperationModes.Count == 0)
		{
			if (rule.Name == "Venus Legion" && rule.LateRules != null && rule.Stages.Length == 4 && rule.LastPhase == 3)
			{
				return new Route(new int[4] { 0, 1, 2, 3 }, new int[4][]
				{
					Array.Empty<int>(),
					Array.Empty<int>(),
					Array.Empty<int>(),
					Array.Empty<int>()
				});
			}
			if (rule.Name == "Apocalypse" && rule.LateRules != null && rule.Stages.Length == 6 && rule.LastPhase == 5)
			{
				PvfLateLegionCatalog.Operation operation = rule.LateRules.ApocalypseSelectedOperation(0);
				int[][] schedules = operation.GateScheduleRows;
				if (schedules.Length != 1 || !schedules[0].Skip(1).SequenceEqual(new int[4] { 1, 0, 0, 0 }))
				{
					throw new InvalidDataException("Ordinary Apocalypse needs its authored sole gate schedule before admission");
				}
				int[][] array2 = operation.GateFlowRows.Where((int[] row) => row[0] == schedules[0][1]).ToArray();
				if (rule.LateRules.ApocalypseTerminalPhase(0) != 3 || array2.Length != 1 || !array2[0].SequenceEqual(new int[5] { 1, 2, 3, -1, -1 }))
				{
					throw new InvalidDataException("Ordinary Apocalypse needs its authored sole gate route before admission");
				}
				byte[] array3 = new byte[2] { 1, 2 };
				foreach (byte choice in array3)
				{
					PvfLateLegionCatalog.Operation operation2 = rule.LateRules.ApocalypseSelectedOperation(choice);
					if (operation2.GateScheduleRows.Max((int[] row) => row[0]) != operation2.PhaseSeconds[1])
					{
						throw new InvalidDataException("Apocalypse first-boss gate clock differs from its phase clock");
					}
					int[][] gateScheduleRows = operation2.GateScheduleRows;
					foreach (int[] array4 in gateScheduleRows)
					{
						for (int num3 = 0; num3 < 4; num3++)
						{
							if (array4[num3 + 1] != 0)
							{
								int[] array5 = PvfApocalypseGates.Path(operation2, array4[num3 + 1]);
								if (array5[0] != num3 + 2 || array5[^1] != rule.LateRules.ApocalypseTerminalPhase(choice))
								{
									throw new InvalidDataException("Apocalypse gate differs from its physical door or terminal");
								}
							}
						}
					}
				}
				return new Route(new int[6] { 0, 1, 2, 3, 4, 5 }, new int[6][]
				{
					Array.Empty<int>(),
					Array.Empty<int>(),
					Array.Empty<int>(),
					Array.Empty<int>(),
					Array.Empty<int>(),
					Array.Empty<int>()
				});
			}
			PvfLegionCatalog.SemiRaid semiRaid = rule.SemiRaid;
			if ((object)semiRaid != null)
			{
				int[] array6 = semiRaid.Rotation?.At(localTime) ?? Enumerable.Range(0, semiRaid.Stages.Count).ToArray();
				if (array6.Length != rule.LastPhase + 1 || array6.Any((int i) => i < 0 || i >= rule.Stages.Length) || array6.Distinct().Count() != array6.Length)
				{
					throw new InvalidDataException("Invalid semi-raid authored schedule");
				}
				return new Route(array6, array6.Select((int _) => Array.Empty<int>()).ToArray());
			}
			throw new InvalidDataException("Legion route needs its authored scheduling dialect");
		}
		if (!rule.OperationModes.TryGetValue(difficulty, out int[] value))
		{
			throw new InvalidDataException("Unknown legion difficulty");
		}
		if (rule.Name == "Ispins")
		{
			random.Shuffle(array);
		}
		int[] available = (from id in value
			select rule.Operations[id] into o
			where o.Weight > 0
			select o.Pool).Distinct().Order().ToArray();
		if (rule.Name == "Dimension Cloister")
		{
			return CreateCloisterRoute(rule, array, available);
		}
		string name = rule.Name;
		int[][] array7;
		if ((name == "Ispins" || name == "ForestOfAwakeningNormal") ? true : false)
		{
			array7 = array.Select((int _) => available.ToArray()).ToArray();
		}
		else
		{
			if (!(rule.Name == "DuskyIsland") || !(difficulty == "normal"))
			{
				throw new InvalidDataException("Legion route needs its authored scheduling dialect");
			}
			int[] extra = available.Where((int p) => p > 2).ToArray();
			if (extra.Length != array.Length)
			{
				throw new InvalidDataException("Dusky phase card pools changed");
			}
			array7 = array.Select((int _, int phase) => available.Where((int p) => p <= 2).Append(extra[phase]).ToArray()).ToArray();
		}
		if (array.Length != rule.LastPhase + 1 || array.Distinct().Count() != array.Length || array.Any((int i) => i < 0 || i >= rule.Stages.Length) || array7.Any(delegate(int[] p)
		{
			int num4 = p.Length;
			string name2 = rule.Name;
			bool flag = ((name2 == "Ispins" || name2 == "ForestOfAwakeningNormal") ? true : false);
			return num4 != (flag ? 3 : 4);
		}))
		{
			throw new InvalidDataException("Invalid current legion route");
		}
		return new Route(array, array7);
	}
}
