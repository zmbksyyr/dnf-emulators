using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed record QuestSpecialPassiveDropEntry(uint ItemId, int Probability);

public sealed record QuestSpecialPassiveDrop(byte ScriptLineNum, int Difficulty, int Count, QuestSpecialPassiveDropEntry[] Entries);

public sealed record QuestTempleSummonMonster(uint MonsterId, int X, int Y, int Z);

public sealed record QuestTempleSummonGroup(int GroupIndex, uint PassiveObjectId, bool IsVoteObject, int X, int Y, int Z, QuestTempleSummonMonster[] Monsters);

public sealed record QuestAdventureRoom(string BodyHex, bool Compressed, ushort[] NonBlockingEntities, string StatusHex)
{
	public bool? CanRebirth { get; set; }

	public int[] BakalStartArea { get; set; } = Array.Empty<int>();

	public int Doors { get; set; }

	public int[][] WarpTargets { get; set; } = Array.Empty<int[]>();

	public ushort[] ClearSignalEntities { get; set; } = Array.Empty<ushort>();

	public QuestAdventureRoom[] Layers { get; set; } = Array.Empty<QuestAdventureRoom>();

	public bool ReturnToBase { get; set; }

	public bool ConditionalLayerEntry { get; set; }

	public uint[] TransitionDeaths { get; set; } = Array.Empty<uint>();

	public bool AllowsLiveTransition { get; set; }

	public short[] NextPosition { get; set; } = Array.Empty<short>();

	public QuestElevator? Elevator { get; set; }

	public QuestAutoMove? AutoMove { get; set; }

	public QuestSceneVisit? SceneVisit { get; set; }

	public QuestExternalSceneExit? ExternalSceneExit { get; set; }

	public QuestMovieWarp[] MovieWarps { get; init; } = Array.Empty<QuestMovieWarp>();

	public QuestSpecialPassiveDrop[] SpecialPassiveDrops { get; set; } = Array.Empty<QuestSpecialPassiveDrop>();

	public QuestTempleSummonGroup[] TempleSummonGroups { get; set; } = Array.Empty<QuestTempleSummonGroup>();

	[JsonIgnore]
	public StartMapCn115.Body Map => StartMapCn115.Parse(Convert.FromHexString(BodyHex), Compressed);

	[JsonIgnore]
	public IEnumerable<QuestAdventureRoom> Scenes => new QuestAdventureRoom[1] { this }.Concat(Layers);
}
