using System;
using System.IO;
using System.Text.Json.Serialization;

namespace DNF115CN.Game.Protocol;

public sealed record QuestAdventureProfile(uint Id, ushort Quest, string SelectionHex, string RequestHex, string InfoHex, string LoadingAckHex, string LoadingResultHex, string ClearHex, string ResultHex, string RewardsHex, QuestAdventureRoom[] Rooms, uint Experience)
{
	public PvfBakalLayout? BakalLayout { get; set; }

	public byte MinimumLevel { get; set; } = 1;

	public byte BasisLevel { get; set; }

	public decimal ExperienceWeight { get; set; }

	public uint? MazeWeight { get; set; }

	public QuestTerminalScene? TerminalScene { get; set; }

	public bool NoFatigue { get; set; }

	public bool NoClearGold { get; set; }

	public bool DisableDrop { get; set; }

	public bool ExcludeGoldDrop { get; set; }

	public bool DisableExperience { get; set; }

	public bool IsWeiyang { get; set; }

	public bool IsOdyssey { get; set; }

	public bool IsBoostUpTraining { get; set; }

	public bool IsTrainingRoom { get; set; }

	public bool AllowsPractice { get; set; }

	public bool IsPractice { get; set; }

	public bool FreeSkillMaterials { get; set; }

	public bool AutoRevivalDungeon { get; set; }

	public bool DisableCardReward { get; set; }

	public bool Graph { get; set; }

	public bool MoveMapEvenEnemy { get; set; }

	public bool IndividualMapMovement { get; set; }

	public byte ContinuationPreservationMask { get; set; }

	public uint ObjectiveMap { get; set; }

	public uint ClearMap { get; set; }

    public uint[] AlternativeClearMaps { get; set; } = Array.Empty<uint>();

	public uint HuntMonster { get; set; }

	public PvfQuestObjectives.CheckpointTarget[] CheckpointTargets { get; set; } = Array.Empty<PvfQuestObjectives.CheckpointTarget>();

	public QuestBossEntrance? BossEntrance { get; set; }

	public QuestTournament? Tournament { get; set; }

	public int CinematicScene { get; set; }

	public bool CinematicAutoExit { get; set; } = true;

	public byte[] EntryDifficulties { get; set; } = new byte[1];

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public System.Collections.Generic.Dictionary<byte,byte>? PartyDifficultyValues { get; init; }

	[JsonIgnore]
	public byte Difficulty => Convert.FromHexString(InfoHex)[4];

	public bool Ordinary => Quest == 0;

	public bool QuestOnlyEntry { get; set; }

	public bool UsesGraph
	{
		get
		{
			if (!Ordinary)
			{
				return Graph;
			}
			return true;
		}
	}

	public QuestAdventureProfile SelectDifficulty(byte difficulty)
	{
		if (!EntryDifficulties.Contains(difficulty))
		{
			throw new InvalidDataException("Difficulty is not supported by this dungeon profile");
		}
		byte[] array = Convert.FromHexString(InfoHex);
		byte[] array2 = Convert.FromHexString(RequestHex);
		array[4] = (array2[4] = difficulty);
		return this with
		{
			InfoHex = Convert.ToHexString(array),
			RequestHex = Convert.ToHexString(array2)
		};
	}
}
