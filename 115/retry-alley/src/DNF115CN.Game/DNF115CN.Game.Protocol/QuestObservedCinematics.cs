using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class QuestObservedCinematics
{
	private readonly Dictionary<int, long> scenes = new Dictionary<int, long>();
	private readonly Dictionary<ushort, long> acceptedAt = new Dictionary<ushort, long>();
	private long sequence;

	public int Count => scenes.Count;

	public bool ContainsScene(int scene) => scenes.ContainsKey(scene);

	public void Observe(int scene)
	{
		if (scene <= 0)
		{
			return;
		}
		sequence = checked(sequence + 1);
		scenes[scene] = sequence;
	}

	public void MarkAccepted(ushort quest)
	{
		if (quest == 0)
		{
			return;
		}
		acceptedAt[quest] = sequence;
	}

	public bool Matches(ushort quest, PvfQuestObjectives.Cinematic objective, PvfQuestObjectives.Run? run)
	{
		return scenes.TryGetValue(objective.Scene, out long observedAt)
			&& observedAt > acceptedAt.GetValueOrDefault(quest)
			&& PvfQuestObjectives.Matches(objective, objective.Scene, run);
	}

	public void Clear()
	{
		scenes.Clear();
		acceptedAt.Clear();
		sequence = 0;
	}
}
