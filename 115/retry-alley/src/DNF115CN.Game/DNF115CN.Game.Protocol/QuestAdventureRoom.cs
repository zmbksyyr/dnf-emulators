using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed record QuestAdventureRoom(string BodyHex, bool Compressed, ushort[] NonBlockingEntities, string StatusHex)
{
	public bool? CanRebirth { get; init; }

	public int[] BakalStartArea { get; init; } = Array.Empty<int>();

	public int Doors { get; init; }

	public int[][] WarpTargets { get; init; } = Array.Empty<int[]>();

	public ushort[] ClearSignalEntities { get; init; } = Array.Empty<ushort>();

	public QuestAdventureRoom[] Layers { get; init; } = Array.Empty<QuestAdventureRoom>();

	public uint[] LayerTransitionCinematics { get; init; } = Array.Empty<uint>();

	public bool ReturnToBase { get; init; }

	public bool ConditionalLayerEntry { get; init; }

	public uint[] TransitionDeaths { get; init; } = Array.Empty<uint>();

	public bool AllowsLiveTransition { get; init; }

	public short[] NextPosition { get; init; } = Array.Empty<short>();

	public QuestElevator? Elevator { get; init; }

	public QuestAutoMove? AutoMove { get; init; }

	public QuestSceneVisit? SceneVisit { get; init; }

	public QuestExternalSceneExit? ExternalSceneExit { get; init; }

	[JsonIgnore]
	public StartMapCn115.Body Map => StartMapCn115.Parse(Convert.FromHexString(BodyHex), Compressed);

	[JsonIgnore]
	public IEnumerable<QuestAdventureRoom> Scenes => new QuestAdventureRoom[1] { this }.Concat(Layers);
}
