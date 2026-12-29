using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class SpiritHeavenEncounter
{
	public sealed record Checkpoint(SpiritHeavenScene Plan, SemiraidEncounter.Checkpoint Battle, DateTimeOffset? LoadedAt, bool Loaded, int[] Pickups, DateTimeOffset? CompletedAt, PvfSpiritHeavenCatalog.Reward? Reward, int Visit);

	private readonly PvfSpiritHeavenCatalog rules;

	private readonly SpiritHeavenScene plan;

	private readonly HashSet<int> pickups = new HashSet<int>();

	public SemiraidEncounter Battle { get; private set; }

	public DateTimeOffset? LoadedAt { get; private set; }

	public DateTimeOffset? CompletedAt { get; private set; }

	public bool Loaded { get; private set; }

	public int Visit { get; private set; }

	public bool Completed => CompletedAt.HasValue;

	public PvfSpiritHeavenCatalog.Reward? Reward { get; private set; }

	public SpiritHeavenScene Plan => Copy(plan);

	public int Score => Battle.Deaths.Sum((SemiraidEncounter.Death d) => rules.SoulPoints[CellAt(d.Room).Kind]);

	public byte Rank => checked((byte)rules.Rank(Score));

	private SpiritHeavenCn115.Cell CellAt(int room)
	{
		StartMapCn115.Body map = Battle.Scene.Profile.Rooms[room].Map;
		return plan.Cells[map.Prefix[1] * 5 + map.Prefix[0]];
	}

	public SpiritHeavenEncounter(PvfSpiritHeavenCatalog rules, SpiritHeavenScene source)
	{
		this.rules = rules;
		plan = Copy(source);
		Battle = new SemiraidEncounter(plan.Scene, requireClear: false, 0);
		QuestAdventureProfile profile = plan.Scene.Profile;
		if (profile.Id != rules.Dungeon || !rules.Difficulties.Contains(plan.Difficulty) || profile.Difficulty != plan.Difficulty || profile.Rooms.Length != 25 || plan.Cells.Length != 25 || !profile.DisableCardReward || !profile.DisableDrop || !profile.DisableExperience || !profile.NoClearGold || !(from c in plan.Cells
			where c.Monster != 0
			select c.Monster).Order().SequenceEqual(rules.Monsters.Select((int m) => (uint)m).Order()) || plan.Cells.Count((SpiritHeavenCn115.Cell c) => c.Kind == 2) != rules.BossCount || plan.Cells.Count((SpiritHeavenCn115.Cell c) => c.Kind == 1) != rules.NamedCount)
		{
			throw Bad("plan");
		}
		int[] array = ((plan.Difficulty == 1) ? rules.PassiveHard : rules.PassiveNormal);
		int num = 0;
		while (num < profile.Rooms.Length)
		{
			QuestAdventureRoom questAdventureRoom = profile.Rooms[num];
			StartMapCn115.Body map = questAdventureRoom.Map;
			int x = map.Prefix[0];
			int y = map.Prefix[1];
			PvfSpiritHeavenCatalog.Cell cell = rules.Cells.SingleOrDefault((PvfSpiritHeavenCatalog.Cell c) => c.X == x && c.Y == y);
			SpiritHeavenCn115.Cell cell2 = CellAt(num);
			bool flag = x == rules.Start[0] && y == rules.Start[1];
			bool num2;
			if ((object)cell != null && map.MapId == cell.Map && questAdventureRoom.Doors == cell.Doors && questAdventureRoom.Layers.Length == 0 && questAdventureRoom.WarpTargets.Length == 0 && questAdventureRoom.NonBlockingEntities.Length == 0 && cell2.Reserved == 0 && flag == (num == 0) && flag == (cell2.Monster == 0) && cell2.Kind <= 2)
			{
				if (!flag)
				{
					if (cell2.Passive == array[(cell2.Kind != 0) ? 1u : 0u] && map.Records.Length == 1 && BinaryPrimitives.ReadUInt32LittleEndian(map.Records[0].AsSpan(8)) == cell2.Monster && map.Records[0][12] == rules.BasisLevel)
					{
						num2 = map.Records[0][13] != ((cell2.Kind == 2) ? 3 : ((cell2.Kind == 1) ? 2 : 0));
						goto IL_03ca;
					}
				}
				else if (cell2.Kind == 0 && cell2.Passive == 0)
				{
					num2 = map.Records.Length != 0;
					goto IL_03ca;
				}
			}
			goto IL_03cc;
			IL_03cc:
			throw Bad("cell");
			IL_03ca:
			if (!num2)
			{
				num++;
				continue;
			}
			goto IL_03cc;
		}
	}

	public int RemainingSeconds(DateTimeOffset now)
	{
		if (LoadedAt.HasValue)
		{
			return (int)Math.Clamp(Math.Ceiling((LoadedAt.Value.AddSeconds(rules.Seconds) - now).TotalSeconds), 0.0, rules.Seconds);
		}
		return rules.Seconds;
	}

	public bool ReadyToComplete(DateTimeOffset now)
	{
		if (LoadedAt.HasValue)
		{
			if (Rank != rules.RankThresholds.Length)
			{
				return RemainingSeconds(now) == 0;
			}
			return true;
		}
		return false;
	}

	public bool Load(DateTimeOffset now)
	{
		if (!Completed)
		{
			DateTimeOffset? loadedAt;
			DateTimeOffset value;
			if (LoadedAt.HasValue)
			{
				value = now;
				loadedAt = LoadedAt;
				if (value < loadedAt || ReadyToComplete(now))
				{
					goto IL_0045;
				}
			}
			loadedAt = LoadedAt;
			value = loadedAt.GetValueOrDefault();
			if (!loadedAt.HasValue)
			{
				value = now;
				DateTimeOffset? loadedAt2 = value;
				LoadedAt = loadedAt2;
			}
			Loaded = true;
			return true;
		}
		goto IL_0045;
		IL_0045:
		return false;
	}

	public bool Kill(int room, int slot, uint monster, DateTimeOffset now)
	{
		if (Loaded && !Completed && !ReadyToComplete(now))
		{
			DateTimeOffset? loadedAt = LoadedAt;
			if (!(now < loadedAt))
			{
				return Battle.Kill(room, -1, slot, monster);
			}
		}
		return false;
	}

	public bool Move(int x, int y, DateTimeOffset now)
	{
		checked
		{
			if (Loaded && !Completed && !ReadyToComplete(now))
			{
				DateTimeOffset? loadedAt = LoadedAt;
				if (!(now < loadedAt) && Battle.Move(x, y, nextLayer: false))
				{
					Loaded = false;
					Visit++;
					return true;
				}
			}
			return false;
		}
	}

	public bool Pickup(uint passive, DateTimeOffset now)
	{
		if (Loaded && !Completed && !ReadyToComplete(now))
		{
			DateTimeOffset? loadedAt = LoadedAt;
			if (!(now < loadedAt) && passive != 0 && CellAt(Battle.Room).Passive == passive)
			{
				return pickups.Add(Battle.Room);
			}
		}
		return false;
	}

	public bool Complete(DateTimeOffset now)
	{
		if (!Completed && ReadyToComplete(now))
		{
			DateTimeOffset? loadedAt = LoadedAt;
			if (!(now < loadedAt))
			{
				if (Rank > 0)
				{
					PvfSpiritHeavenCatalog.Reward[] array = ((plan.Difficulty == 1) ? rules.HardRewards : rules.NormalRewards)[Rank];
					int num = new Random((int)(plan.Seed ^ 0x53505254)).Next(array.Sum((PvfSpiritHeavenCatalog.Reward r) => r.Weight));
					PvfSpiritHeavenCatalog.Reward[] array2 = array;
					foreach (PvfSpiritHeavenCatalog.Reward reward in array2)
					{
						if (num < reward.Weight)
						{
							Reward = reward;
							break;
						}
						num -= reward.Weight;
					}
					if ((object)Reward == null)
					{
						throw Bad("reward pool");
					}
				}
				CompletedAt = now;
				return true;
			}
		}
		return false;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Copy(plan), Battle.Capture(), LoadedAt, Loaded, pickups.Order().ToArray(), CompletedAt, Reward, Visit);
	}

	public static SpiritHeavenEncounter Restore(PvfSpiritHeavenCatalog rules, Checkpoint saved)
	{
		SpiritHeavenEncounter result = new SpiritHeavenEncounter(rules, saved.Plan);
		if (JsonSerializer.Serialize(saved.Battle.Scene) != JsonSerializer.Serialize(saved.Plan.Scene))
		{
			throw Bad("battle/plan binding");
		}
		result.Battle = SemiraidEncounter.Restore(saved.Battle);
		result.LoadedAt = saved.LoadedAt;
		result.Loaded = saved.Loaded;
		result.Visit = saved.Visit;
		if ((!saved.LoadedAt.HasValue && (saved.Loaded || saved.Battle.Deaths.Length != 0 || saved.Battle.Room != 0 || saved.Pickups.Length != 0 || saved.CompletedAt.HasValue)) || saved.Visit < 0 || (saved.Visit == 0 && saved.Battle.Room != 0) || result.Score >= rules.RankThresholds[^1] + rules.SoulPoints.Max() || saved.Battle.Layers.Count != 0 || saved.Battle.RequireClear || saved.Battle.Quest != 0 || saved.Battle.Deaths.Any((SemiraidEncounter.Death d) => d.Layer != -1 || d.Slot != 0) || saved.Pickups.Distinct().Count() != saved.Pickups.Length || saved.Pickups.Any((int i) => i <= 0 || i >= 25 || result.CellAt(i).Passive == 0) || (!saved.CompletedAt.HasValue && (object)saved.Reward != null))
		{
			throw Bad("checkpoint");
		}
		result.pickups.UnionWith(saved.Pickups);
		DateTimeOffset? completedAt = saved.CompletedAt;
		if (completedAt.HasValue)
		{
			DateTimeOffset valueOrDefault = completedAt.GetValueOrDefault();
			if (!result.Complete(valueOrDefault) || result.Reward != saved.Reward)
			{
				throw Bad("frozen reward");
			}
		}
		return result;
	}

	private static SpiritHeavenScene Copy(SpiritHeavenScene scene)
	{
		return JsonSerializer.Deserialize<SpiritHeavenScene>(JsonSerializer.SerializeToUtf8Bytes(scene));
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid Spirit Heaven " + reason);
	}
}
