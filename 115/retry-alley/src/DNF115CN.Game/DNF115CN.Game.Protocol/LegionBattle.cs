using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class LegionBattle(string runId, long attempt, PvfLegionStageProfile rules)
{
	public sealed record Participant(long Account, long Character, byte Seat, GameConnectionState Connection, QuestAdventureState State)
	{
		public bool EntrySent { get; set; }

		public bool RoomSent { get; set; } = true;

		internal PvfLegionCatalog.SeamlessLoading? EntryEffect { get; set; }

		internal DateTimeOffset? EntryReadyAt { get; set; }

		internal byte[]? DeferredEntryResponse { get; set; }

		internal bool PreservePreviousScene { get; set; }
	}

	public sealed record DynamicActor(int Room, ushort Actor, uint Code, byte Level, byte Rank)
	{
		public byte[] DeathRecord()
		{
			byte[] array = new byte[22];
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(6), Actor);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), Code);
			array[12] = Level;
			array[13] = Rank;
			return array;
		}

		public BakalBattleCn115.Monster Native()
		{
			return new BakalBattleCn115.Monster(-1, -1, Actor, Code, Level, Rank, -1, -1)
			{
				NativeTail = Convert.FromHexString("FFFFFFFF00000000")
			};
		}
	}

	public string RunId { get; } = runId;

	public long Attempt { get; } = attempt;

	public PvfLegionStageProfile Rules { get; } = rules;

	internal Dictionary<(int, int), HashSet<ushort>> Deaths { get; } = new Dictionary<(int, int), HashSet<ushort>>();

	internal List<Participant> Roster { get; } = new List<Participant>();

	internal List<DynamicActor> DynamicActors { get; } = new List<DynamicActor>();

	public IReadOnlyList<DynamicActor> Monsters => DynamicActors.AsReadOnly();

	public IReadOnlyList<Participant> Members => Roster.AsReadOnly();

	public byte[]? DynamicDeathRecord(QuestAdventureState state, ushort actor)
	{
		if (state.Legion != this || state.Layer != -1)
		{
			return null;
		}
		return DynamicActors.SingleOrDefault((DynamicActor a) => a.Room == state.Room && a.Actor == actor)?.DeathRecord();
	}

	public bool KilledSource(QuestAdventureState state, uint code)
	{
		if (state.Legion == this && state.Layer == -1)
		{
			if (!DynamicActors.Any((DynamicActor a) => a.Room == state.Room && a.Code == code && state.Dead.Contains(a.Actor)))
			{
				return state.CurrentRoom.Map.Records.Any((byte[] a) => BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(8)) == code && state.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(a.AsSpan(6))));
			}
			return true;
		}
		return false;
	}
}
