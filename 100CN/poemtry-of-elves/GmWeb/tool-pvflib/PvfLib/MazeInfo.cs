using System.Collections.Generic;

namespace PvfLib;

public class MazeInfo
{
	public int Width { get; set; }

	public int Height { get; set; }

	public string Greed { get; set; }

	public string MapSpecification { get; set; }

	public List<MapSpecificationItem> MapSpecifications { get; set; } = new List<MapSpecificationItem>();

	public int[] StartMap { get; set; }

	public int[] BossMap { get; set; }

	public int[] HitCount { get; set; }

	public int SealDoorAppearRate { get; set; } = -1;

	public int SealDoorMapIndex { get; set; } = -1;

	public int[] SealDoorPos { get; set; }

	public int SeasonSealDoorMapIndex { get; set; } = -1;

	public int[] SeasonSealDoorPos { get; set; }

	public int[] QuestConnection { get; set; }

	public RidableObjectScript RidableScript { get; set; }

	public List<RidableObjectScript> RidableScripts { get; set; } = new List<RidableObjectScript>();

	public List<ClearConditionEntry> ClearConditions { get; set; } = new List<ClearConditionEntry>();

	public List<MazeMinimapIconInfo> MinimapIcons { get; set; } = new List<MazeMinimapIconInfo>();

	public int EventMonsterRandomMap { get; set; } = -1;

	public string BossMapSpecification { get; set; }

	public string LayeredMapSpecification { get; set; }

	public List<ScriptNode> Nodes { get; set; } = new List<ScriptNode>();
}
