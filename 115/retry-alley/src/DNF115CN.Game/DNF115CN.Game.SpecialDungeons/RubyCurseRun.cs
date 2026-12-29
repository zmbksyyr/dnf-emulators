using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class RubyCurseRun
{
	public enum RunState
	{
		Town,
		Fighting,
		Suspended,
		Cleared,
		Closed
	}

	public sealed record ReturnTown(ushort Town, byte Area, ushort X, ushort Y);

	public sealed record Checkpoint(Guid Id, string RulesHash, SpecialDungeonOwner Owner, string Period, long Connection, long Attempt, RunState State, int Floor, bool Hidden, uint Seed, bool RewardCommitted, bool Dead, int LifeGeneration, SemiraidEncounter.Checkpoint? Encounter, string? SceneHash, ReturnTown? Return, int ActorStart, int ActorNext, long ActorAttempt)
	{
		public GroundDrop[] Ground { get; init; } = Array.Empty<GroundDrop>();

		public SemiraidEncounter.Death[] RolledDeaths { get; init; } = Array.Empty<SemiraidEncounter.Death>();

		public uint DropNext { get; init; } = 1u;

		public ushort LifeX { get; init; }

		public ushort LifeY { get; init; }

		public Cn115GmMaterialRules? GmMaterials { get; init; }
	}

	public sealed record GroundDrop(uint Key, int Room, int Layer, int MonsterSlot, byte[] Core, short? PickedSlot = null);

	private readonly PvfRubyCurseCatalog catalog;

	private Cn115GmMaterialRules? gmMaterials;

	private readonly List<GroundDrop> ground = new List<GroundDrop>();

	private readonly HashSet<SemiraidEncounter.Death> rolledDeaths = new HashSet<SemiraidEncounter.Death>();

	public Cn115GmMaterialRules? GmMaterials => gmMaterials?.Copy();

	public Guid Id { get; private set; } = Guid.NewGuid();

	public string RulesHash => catalog.Fingerprint;

	public SpecialDungeonOwner Owner { get; }

	public string Period { get; }

	public long Connection { get; private set; }

	public long Attempt { get; private set; }

	public RunState State { get; private set; }

	public int Floor { get; private set; }

	public bool Hidden { get; private set; }

	public uint Seed { get; private set; }

	public bool RewardCommitted { get; private set; }

	public bool Dead { get; private set; }

	public int LifeGeneration { get; private set; }

	public ushort LifeX { get; private set; }

	public ushort LifeY { get; private set; }

	public SemiraidEncounter? Encounter { get; private set; }

	public string? SceneHash { get; private set; }

	public ReturnTown? Return { get; init; }

	public int ActorStart { get; private set; }

	public int ActorNext { get; private set; }

	public long ActorAttempt { get; private set; }

	public bool Closed => State == RunState.Closed;

	public int EntryFatigue
	{
		get
		{
			if (!Hidden)
			{
				return catalog.Floors[Floor].Fatigue;
			}
			return catalog.HiddenFatigue;
		}
	}

	public uint DropNext { get; private set; } = 1u;

	public IReadOnlyList<GroundDrop> GroundDrops => ground.Select(Copy).ToArray();

	public void FreezeGm(DungeonDropProfile? profile)
	{
		if (State != RunState.Fighting || Encounter.Deaths.Count != 0 || RewardCommitted)
		{
			throw Bad("GM entry policy");
		}
		gmMaterials = Cn115GmMaterialRules.Capture(profile);
	}

	public PvfContentRewardRecipe.Selection[] CustomMaterials()
	{
		return gmMaterials?.Roll(Seed, $"ruby:{Floor}:{Hidden}") ?? Array.Empty<PvfContentRewardRecipe.Selection>();
	}

	public RubyCurseRun(PvfRubyCurseCatalog catalog, SpecialDungeonOwner owner, string period, long connection)
	{
		if (owner.Account < 0 || owner.Character <= 0 || connection <= 0 || string.IsNullOrWhiteSpace(period) || period.Length > 64)
		{
			throw Bad("identity");
		}
		this.catalog = catalog;
		Owner = owner;
		Period = period;
		Connection = connection;
	}

	public bool Owns(SpecialDungeonOwner owner, long connection)
	{
		if (!Closed && Owner == owner && Connection == connection)
		{
			return connection > 0;
		}
		return false;
	}

	public bool Enter(long connection, RubyCurseAccount account, QuestAdventureProfile profile, uint seed)
	{
		if (!Owns(Owner, connection) || account.Account != Owner.Account || account.Period != Period || (State != RunState.Town && (State != RunState.Cleared || !RewardCommitted)))
		{
			return false;
		}
		RubyCurseAccount.Progress progress = account.Character(Owner.Character);
		int num = checked((int)profile.Id);
		PvfRubyCurseCatalog.FloorRule floorRule = catalog.FindFloor(num);
		int floor;
		bool hidden;
		if ((object)floorRule != null)
		{
			if (floorRule.Floor == account.NextFloor(Owner.Character) && profile.Difficulty == floorRule.Difficulty)
			{
				RubyCurseAccount.Route route = progress.Route;
				if ((object)route == null || !route.HiddenEntered || route.HiddenCompleted)
				{
					floor = floorRule.Floor;
					hidden = false;
					goto IL_0123;
				}
			}
			return false;
		}
		if (catalog.HiddenDungeons.ContainsKey(num))
		{
			RubyCurseAccount.Route route2 = progress.Route;
			if ((object)route2 != null && route2.HiddenEntered && !route2.HiddenCompleted && route2.HiddenDungeon == num)
			{
				floor = route2.Floor;
				hidden = true;
				seed = route2.Seed;
				goto IL_0123;
			}
		}
		return false;
		IL_0123:
		SemiraidEncounter encounter = new SemiraidEncounter(new PvfLegacyRaidScene(profile, IndividualMovement: false, MoveWithEnemies: false), requireClear: true, 0);
		Floor = floor;
		Hidden = hidden;
		Seed = seed;
		Encounter = encounter;
		SceneHash = Hash(profile);
		ground.Clear();
		rolledDeaths.Clear();
		gmMaterials = null;
		checked
		{
			Attempt++;
			State = RunState.Fighting;
			RewardCommitted = false;
			Dead = false;
			LifeGeneration = 0;
			ushort lifeX = (LifeY = 0);
			LifeX = lifeX;
			return true;
		}
	}

	private bool Fighting(long connection, long attempt)
	{
		if (Connection == connection && connection > 0 && Attempt == attempt && State == RunState.Fighting)
		{
			return !Dead;
		}
		return false;
	}

	public bool Kill(long connection, long attempt, int room, int layer, int slot, uint monster)
	{
		if (!Fighting(connection, attempt) || !Encounter.Kill(room, layer, slot, monster))
		{
			return false;
		}
		if (Encounter.Defeated)
		{
			State = RunState.Cleared;
		}
		return true;
	}

	public bool Move(long connection, long attempt, int x, int y, bool nextLayer, bool allowUncleared = false)
	{
		if (Fighting(connection, attempt))
		{
			return Encounter.Move(x, y, nextLayer, allowUncleared);
		}
		return false;
	}

	public bool Die(long connection, long attempt, int generation, ushort x = 0, ushort y = 0)
	{
		if (!Fighting(connection, attempt) || generation != LifeGeneration + 1)
		{
			return false;
		}
		Dead = true;
		LifeGeneration = generation;
		LifeX = x;
		LifeY = y;
		return true;
	}

	public bool Revive(long connection, long attempt, int generation)
	{
		if (Connection != connection || connection <= 0 || Attempt != attempt || State != RunState.Fighting || !Dead || generation != LifeGeneration || Encounter.Current.CanRebirth == false)
		{
			return false;
		}
		Dead = false;
		return true;
	}

	public bool MarkReward(RubyCurseAccount account)
	{
		if (State != RunState.Cleared || RewardCommitted || account.Account != Owner.Account || account.Period != Period)
		{
			return false;
		}
		RubyCurseAccount.Progress progress = account.Character(Owner.Character);
		if (progress.Completed == Floor)
		{
			RubyCurseAccount.Route route = progress.Route;
			if ((object)route != null && (!Hidden || (route.HiddenCompleted && route.HiddenDungeon == Encounter.Dungeon)))
			{
				RewardCommitted = true;
				return true;
			}
		}
		return false;
	}

	public bool Disconnect(long connection)
	{
		if (Connection != connection || connection <= 0 || Closed)
		{
			return false;
		}
		Connection = 0L;
		checked
		{
			if (State == RunState.Fighting)
			{
				State = RunState.Suspended;
				Attempt++;
			}
			return true;
		}
	}

	public bool Reconnect(SpecialDungeonOwner owner, long connection)
	{
		if (Owner != owner || connection <= 0 || Closed || (Connection != 0L && Connection != connection))
		{
			return false;
		}
		checked
		{
			if (Connection == 0L && State == RunState.Cleared)
			{
				Attempt++;
			}
			Connection = connection;
			return true;
		}
	}

	public bool Resume(long connection)
	{
		if (Connection != connection || connection <= 0 || State != RunState.Suspended)
		{
			return false;
		}
		checked
		{
			Attempt++;
			State = RunState.Fighting;
			return true;
		}
	}

	public bool ReserveActors(long connection, int first)
	{
		bool flag = Connection != connection || connection <= 0;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = ((state == RunState.Fighting || state == RunState.Cleared) ? true : false);
			flag = !flag2;
		}
		if (flag || ActorAttempt == Attempt)
		{
			return false;
		}
		int num = Encounter.Scene.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		int num2 = Math.Max(ActorNext, first);
		if (num2 <= Owner.Character || num2 > 65535 || num > 65535 - num2 + 1)
		{
			return false;
		}
		ActorStart = num2;
		ActorNext = num2 + num;
		ActorAttempt = Attempt;
		return true;
	}

	public bool Close(long connection)
	{
		if (!Owns(Owner, connection) || (State == RunState.Cleared && !RewardCommitted))
		{
			return false;
		}
		State = RunState.Closed;
		return true;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Id, RulesHash, Owner, Period, Connection, Attempt, State, Floor, Hidden, Seed, RewardCommitted, Dead, LifeGeneration, Encounter?.Capture(), SceneHash, Return, ActorStart, ActorNext, ActorAttempt)
		{
			Ground = GroundDrops.ToArray(),
			RolledDeaths = (from d in rolledDeaths
				orderby d.Room, d.Layer, d.Slot
				select d).ToArray(),
			DropNext = DropNext,
			LifeX = LifeX,
			LifeY = LifeY,
			GmMaterials = gmMaterials?.Copy()
		};
	}

	public static RubyCurseRun Restore(PvfRubyCurseCatalog catalog, Checkpoint saved, bool disconnect = false)
	{
		RubyCurseRun rubyCurseRun = new RubyCurseRun(catalog, saved.Owner, saved.Period, Math.Max(1L, saved.Connection))
		{
			Return = saved.Return
		};
		rubyCurseRun.gmMaterials = saved.GmMaterials?.Copy();
		if ((object)saved.Encounter == null && (object)saved.GmMaterials != null)
		{
			throw Bad("GM policy without an entered floor");
		}
		if (!(saved.Id == Guid.Empty) && !(saved.RulesHash != catalog.Fingerprint) && saved.Connection >= 0 && saved.Attempt >= 0 && Enum.IsDefined(saved.State) && saved.LifeGeneration >= 0 && (!saved.Dead || saved.LifeGeneration != 0))
		{
			ReturnTown returnTown = saved.Return;
			if ((object)returnTown == null || (returnTown.Town != 0 && returnTown.Area != byte.MaxValue))
			{
				if ((object)saved.Encounter == null)
				{
					bool flag = saved.Floor != 0 || saved.Attempt != 0L || saved.Hidden || saved.Seed != 0 || saved.RewardCommitted || saved.Dead || saved.LifeGeneration != 0 || saved.SceneHash != null;
					if (!flag)
					{
						RunState state = saved.State;
						bool flag2 = ((state == RunState.Town || state == RunState.Closed) ? true : false);
						flag = !flag2;
					}
					if (flag)
					{
						throw Bad("town checkpoint");
					}
				}
				else
				{
					SemiraidEncounter semiraidEncounter = SemiraidEncounter.Restore(saved.Encounter);
					bool flag = !saved.Encounter.RequireClear || saved.SceneHash != Hash(semiraidEncounter.Scene.Profile) || !catalog.Floors.ContainsKey(saved.Floor) || saved.Attempt == 0L || (saved.Hidden && !catalog.HiddenDungeons.ContainsKey(semiraidEncounter.Dungeon)) || (!saved.Hidden && catalog.Floors[saved.Floor].Dungeon != semiraidEncounter.Dungeon) || saved.State == RunState.Town || (saved.State == RunState.Cleared && !semiraidEncounter.Defeated);
					if (!flag)
					{
						RunState state = saved.State;
						bool flag2 = (uint)(state - 1) <= 1u;
						flag = flag2 && semiraidEncounter.Defeated;
					}
					if (flag || (saved.RewardCommitted && !semiraidEncounter.Defeated) || (saved.State == RunState.Closed && semiraidEncounter.Defeated && !saved.RewardCommitted) || (saved.Dead && semiraidEncounter.Defeated))
					{
						throw Bad("battle checkpoint");
					}
					rubyCurseRun.Encounter = semiraidEncounter;
				}
				int num = saved.Encounter?.Scene.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length) ?? 0;
				if (saved.ActorAttempt < 0 || saved.ActorAttempt > saved.Attempt || (saved.ActorAttempt == 0L && (saved.ActorStart != 0 || saved.ActorNext != 0)) || (saved.ActorAttempt > 0 && (saved.ActorStart <= saved.Owner.Character || saved.ActorNext > 65536 || saved.ActorNext <= saved.ActorStart)) || (saved.ActorAttempt == saved.Attempt && saved.ActorAttempt > 0 && saved.ActorNext != saved.ActorStart + num))
				{
					throw Bad("actor generation");
				}
				rubyCurseRun.Id = saved.Id;
				rubyCurseRun.Connection = saved.Connection;
				rubyCurseRun.Attempt = saved.Attempt;
				rubyCurseRun.State = saved.State;
				rubyCurseRun.Floor = saved.Floor;
				rubyCurseRun.Hidden = saved.Hidden;
				rubyCurseRun.Seed = saved.Seed;
				rubyCurseRun.RewardCommitted = saved.RewardCommitted;
				rubyCurseRun.Dead = saved.Dead;
				rubyCurseRun.LifeGeneration = saved.LifeGeneration;
				rubyCurseRun.LifeX = saved.LifeX;
				rubyCurseRun.LifeY = saved.LifeY;
				rubyCurseRun.SceneHash = saved.SceneHash;
				rubyCurseRun.ActorStart = saved.ActorStart;
				rubyCurseRun.ActorNext = saved.ActorNext;
				rubyCurseRun.ActorAttempt = saved.ActorAttempt;
				rubyCurseRun.ValidateGround(saved.Ground, saved.RolledDeaths, saved.DropNext);
				rubyCurseRun.ground.AddRange(saved.Ground.Select(Copy));
				rubyCurseRun.rolledDeaths.UnionWith(saved.RolledDeaths);
				rubyCurseRun.DropNext = saved.DropNext;
				if (disconnect && !rubyCurseRun.Closed && rubyCurseRun.Connection > 0)
				{
					rubyCurseRun.Disconnect(rubyCurseRun.Connection);
				}
				return rubyCurseRun;
			}
		}
		throw Bad("checkpoint identity");
	}

	private static string Hash(QuestAdventureProfile profile)
	{
		return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(profile)));
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid Ruby run " + detail);
	}

	public bool LootRolled(int room, int layer, int slot)
	{
		return rolledDeaths.Contains(new SemiraidEncounter.Death(room, layer, slot));
	}

	public void AddGroundDrops(int room, int layer, int slot, IReadOnlyList<GroundDrop> drops)
	{
		SemiraidEncounter.Death death = new SemiraidEncounter.Death(room, layer, slot);
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Cleared) ? true : false);
		if (!flag || Encounter.Scene.Profile.DisableDrop || room != Encounter.Room || layer != Encounter.Layer || !Encounter.Deaths.Contains(death) || rolledDeaths.Contains(death) || drops.Any((GroundDrop d) => d.Room != room || d.Layer != layer || d.MonsterSlot != slot || d.PickedSlot.HasValue || d.Key < DropNext))
		{
			throw Bad("ground death");
		}
		uint num = ((drops.Count == 0) ? DropNext : checked(drops.Max((GroundDrop d) => d.Key) + 1));
		ValidateGround(ground.Concat(drops).ToArray(), rolledDeaths.Append(death).ToArray(), num);
		ground.AddRange(drops.Select(Copy));
		rolledDeaths.Add(death);
		DropNext = num;
	}

	public bool PickGround(long connection, long attempt, uint key, short slot)
	{
		bool flag = !Owns(Owner, connection) || Attempt != attempt;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = ((state == RunState.Fighting || state == RunState.Cleared) ? true : false);
			flag = !flag2;
		}
		if (flag || Dead || slot < 0)
		{
			return false;
		}
		int num = ground.FindIndex((GroundDrop d) => d.Key == key && d.Room == Encounter.Room && d.Layer == Encounter.Layer && !d.PickedSlot.HasValue);
		if (num < 0)
		{
			return false;
		}
		ground[num] = ground[num]with
		{
			PickedSlot = slot
		};
		return true;
	}

	private void ValidateGround(IReadOnlyList<GroundDrop> drops, IReadOnlyList<SemiraidEncounter.Death> rolled, uint next)
	{
		if (next == 0 || drops.Count > 2048 || drops.Select((GroundDrop d) => d.Key).Distinct().Count() != drops.Count || rolled.Distinct().Count() != rolled.Count || ((drops.Count > 0 || rolled.Count > 0) && (Encounter == null || Encounter.Scene.Profile.DisableDrop)) || rolled.Any((SemiraidEncounter.Death d) => !Encounter.Deaths.Contains(d)) || drops.Any(delegate(GroundDrop d)
		{
			uint key = d.Key;
			bool flag = ((key == 0 || key == uint.MaxValue) ? true : false);
			if (!flag && d.Key < next && rolled.Contains(new SemiraidEncounter.Death(d.Room, d.Layer, d.MonsterSlot)) && d.Core.Length == 212)
			{
				short? pickedSlot = d.PickedSlot;
				if ((!pickedSlot.HasValue || pickedSlot.GetValueOrDefault() >= 0) && BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(2)) != uint.MaxValue)
				{
					if (BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(2)) == 0)
					{
						return BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(6)) == 0;
					}
					return false;
				}
			}
			return true;
		}))
		{
			throw Bad("ground checkpoint");
		}
	}

	private static GroundDrop Copy(GroundDrop d)
	{
		return d with
		{
			Core = d.Core.ToArray()
		};
	}
}
