using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class LegionBattle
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

	public sealed record MonsterState(int Room, int Layer, ushort Actor, uint Code, byte Level, byte Rank, long BaseMaxHp, int HpMultiplier, long EffectiveMaxHp);

	public LegionBattle(string runId, long attempt, PvfLegionStageProfile rules, int hpMultiplier = 1)
	{
		RunId = runId;
		Attempt = attempt;
		Rules = rules;
		HpMultiplier = Math.Clamp(hpMultiplier, 1, 10);
		InitializeMonsters();
	}

	public string RunId { get; }

	public long Attempt { get; }

	public PvfLegionStageProfile Rules { get; }

	public int HpMultiplier { get; }

	internal Dictionary<(int, int), HashSet<ushort>> Deaths { get; } = new Dictionary<(int, int), HashSet<ushort>>();

	internal List<Participant> Roster { get; } = new List<Participant>();

	internal List<DynamicActor> DynamicActors { get; } = new List<DynamicActor>();

	internal List<MonsterState> MonsterStates { get; } = new List<MonsterState>();

	public IReadOnlyList<DynamicActor> Monsters => DynamicActors.AsReadOnly();

	public IReadOnlyList<MonsterState> InitializedMonsters => MonsterStates.AsReadOnly();

	public IReadOnlyList<Participant> Members => Roster.AsReadOnly();

	internal void InitializeMonsters()
	{
		MonsterStates.Clear();
		if (Rules?.Profile?.Rooms == null)
		{
			return;
		}
		for (int roomIndex = 0; roomIndex < Rules.Profile.Rooms.Length; roomIndex++)
		{
			QuestAdventureRoom[] scenes = Rules.Profile.Rooms[roomIndex].Scenes.ToArray();
			for (int sceneIndex = 0; sceneIndex < scenes.Length; sceneIndex++)
			{
				QuestAdventureRoom scene = scenes[sceneIndex];
				int layer = sceneIndex - 1;
				foreach (byte[] rec in scene.Map.Records)
				{
					if (rec.Length < 21)
					{
						continue;
					}
					uint team = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(17));
					ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(rec.AsSpan(6));
					if (team == 0 || scene.NonBlockingEntities.Contains(actor))
					{
						continue;
					}
					uint code = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(8));
					byte level = rec[12];
					byte rank = rec[13];
					long baseHp = Rules.ResolveBaseMonsterHp(code, level);
					long effectiveHp = checked(baseHp * HpMultiplier);
					MonsterStates.Add(new MonsterState(roomIndex, layer, actor, code, level, rank, baseHp, HpMultiplier, effectiveHp));
				}
			}
		}
		foreach (DynamicActor dyn in DynamicActors)
		{
			long baseHp = Rules.ResolveBaseMonsterHp(dyn.Code, dyn.Level);
			long effectiveHp = checked(baseHp * HpMultiplier);
			MonsterStates.Add(new MonsterState(dyn.Room, -1, dyn.Actor, dyn.Code, dyn.Level, dyn.Rank, baseHp, HpMultiplier, effectiveHp));
		}
	}

	public MonsterState? FindMonster(ushort actor)
	{
		return MonsterStates.FirstOrDefault((MonsterState m) => m.Actor == actor);
	}

	public MonsterState? FindBoss(uint bossCode)
	{
		return MonsterStates.FirstOrDefault((MonsterState m) => m.Code == bossCode && m.Rank == 3)
			?? MonsterStates.FirstOrDefault((MonsterState m) => m.Code == bossCode);
	}

	public byte[]? DynamicDeathRecord(QuestAdventureState state, ushort actor)
	{
		if (state.Legion != this || state.Layer != -1)
		{
			return null;
		}
		return DynamicActors.SingleOrDefault((DynamicActor a) => a.Room == state.Room && a.Actor == actor)?.DeathRecord();
	}

	public bool HasRelicSource(QuestAdventureState state, uint code)
	{
		if (state.Legion == this && state.Layer == -1)
		{
			if (!DynamicActors.Any((DynamicActor a) => a.Room == state.Room && a.Code == code))
			{
				return state.CurrentRoom.Map.Records.Any((byte[] a) => BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(8)) == code);
			}
			return true;
		}
		return false;
	}
}
