using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class RubyCurseAccount
{
	public sealed record Chest(int Floor, int HiddenDungeon, int Index, int Item);

	public sealed record Route(int Floor, int NextFloor, int HiddenDungeon, int LastHiddenFloor, uint Seed, bool HiddenEntered = false, bool HiddenCompleted = false, bool CompoundUsed = false);

	public sealed record Progress(int Completed, Route? Route, Chest[] Pending);

	public sealed record Checkpoint(long Account, string Period, string RulesHash, int[] Boxes, int[] Claimed, Dictionary<long, Progress> Characters, int ReservedAccountValue);

	private readonly PvfRubyCurseCatalog catalog;

	private readonly Dictionary<long, Progress> characters = new Dictionary<long, Progress>();

	private readonly List<int> boxes = new List<int>();

	private readonly List<int> claimed = new List<int>();

	public long Account { get; }

	public string Period { get; }

	public int ReservedAccountValue { get; }

	public IReadOnlyList<int> Boxes => boxes.ToArray();

	public IReadOnlyList<int> Claimed => claimed.ToArray();

	public RubyCurseAccount(PvfRubyCurseCatalog catalog, long account, string period, int reservedAccountValue)
	{
		if (account < 0 || string.IsNullOrWhiteSpace(period) || period.Length > 64)
		{
			throw Bad("identity");
		}
		this.catalog = catalog;
		Account = account;
		Period = period;
		ReservedAccountValue = reservedAccountValue;
	}

	public Progress Character(long character)
	{
		if (character <= 0)
		{
			throw Bad("character");
		}
		return Copy(characters.GetValueOrDefault(character) ?? new Progress(0, null, Array.Empty<Chest>()));
	}

	public int NextFloor(long character)
	{
		Progress progress = Character(character);
		return progress.Route?.NextFloor ?? (progress.Completed + 1);
	}

	public bool ClearFloor(long character, int floor, int nextFloor, int hiddenDungeon, uint seed, Func<int> percentile, bool suppressChest = false)
	{
		Progress progress = Character(character);
		if (catalog.Floors.ContainsKey(floor) && progress.Completed < floor && NextFloor(character) == floor && ValidNext(floor, nextFloor) && ValidHidden(floor, hiddenDungeon))
		{
			if (hiddenDungeon != 0)
			{
				Route route = progress.Route;
				if ((object)route != null && route.LastHiddenFloor > 0 && floor - route.LastHiddenFloor <= catalog.HiddenSpacing)
				{
					goto IL_006f;
				}
			}
			int num = catalog.RollBox(floor, percentile());
			if (suppressChest)
			{
				num = 0;
			}
			Route route2 = new Route(floor, nextFloor, hiddenDungeon, (hiddenDungeon != 0) ? floor : (progress.Route?.LastHiddenFloor ?? 0), seed);
			characters[character] = new Progress(floor, route2, progress.Pending.Concat((num == 0) ? ((IEnumerable<Chest>)Array.Empty<Chest>()) : ((IEnumerable<Chest>)new Chest[1]
			{
				new Chest(floor, 0, 0, num)
			})).ToArray());
			return true;
		}
		goto IL_006f;
		IL_006f:
		return false;
	}

	public bool EnterHidden(long character, int dungeon)
	{
		Progress progress = Character(character);
		Route route = progress.Route;
		if ((object)route == null || route.HiddenEntered || route.HiddenCompleted || route.HiddenDungeon == 0 || route.HiddenDungeon != dungeon)
		{
			return false;
		}
		characters[character] = progress with
		{
			Route = route with
			{
				HiddenEntered = true
			}
		};
		return true;
	}

	public bool ClearHidden(long character, int dungeon, Func<int> percentile, bool suppressChests = false)
	{
		Progress progress = Character(character);
		Route r = progress.Route;
		if ((object)r == null || !r.HiddenEntered || r.HiddenCompleted || r.HiddenDungeon != dungeon || !catalog.HiddenDungeons.TryGetValue(dungeon, out PvfRubyCurseCatalog.HiddenRule value))
		{
			return false;
		}
		int[] source = catalog.RollHiddenBoxes(r.Floor, value.Grade, percentile);
		if (suppressChests)
		{
			source = Array.Empty<int>();
		}
		characters[character] = progress with
		{
			Route = r with
			{
				HiddenCompleted = true
			},
			Pending = progress.Pending.Concat(source.Select((int item, int i) => new Chest(r.Floor, dungeon, i, item))).ToArray()
		};
		return true;
	}

	public bool Collect(long character, Chest chest)
	{
		Progress progress = Character(character);
		if (!progress.Pending.Contains(chest))
		{
			return false;
		}
		int num = boxes.IndexOf(-1);
		if (num >= 0)
		{
			boxes[num] = chest.Item;
		}
		else
		{
			if (boxes.Count >= 100)
			{
				return false;
			}
			boxes.Add(chest.Item);
		}
		characters[character] = progress with
		{
			Pending = progress.Pending.Where((Chest c) => c != chest).ToArray()
		};
		return true;
	}

	public int[]? Claim(IReadOnlyList<int> indices)
	{
		if (indices.Count == 0 || claimed.Count + indices.Count > 5 || !ValidIndices(indices))
		{
			return null;
		}
		int[] array = indices.Select((int i) => boxes[i]).ToArray();
		foreach (int index in indices)
		{
			boxes[index] = -1;
		}
		claimed.AddRange(array);
		return array;
	}

	public int Compound(long character, IReadOnlyList<int> indices, int percentile, bool inHidden)
	{
		if (!ValidIndices(indices))
		{
			return 0;
		}
		Progress progress = Character(character);
		if (inHidden)
		{
			Route route = progress.Route;
			if ((object)route == null || !route.HiddenEntered || !route.HiddenCompleted || route.CompoundUsed)
			{
				return 0;
			}
		}
		int num = catalog.Compound(indices.Select((int i) => boxes[i]).ToArray(), percentile);
		if (num == 0)
		{
			return 0;
		}
		HashSet<int> selected = indices.ToHashSet();
		int[] collection = boxes.Where((int id, int i) => id > 0 && !selected.Contains(i)).ToArray();
		boxes.Clear();
		boxes.AddRange(collection);
		boxes.Add(num);
		if (inHidden)
		{
			characters[character] = progress with
			{
				Route = progress.Route with
				{
					CompoundUsed = true
				}
			};
		}
		return num;
	}

	private bool ValidIndices(IReadOnlyList<int> indices)
	{
		int count = indices.Count;
		if (count > 0 && count <= 5 && indices.Distinct().Count() == indices.Count)
		{
			return indices.All((int i) => i >= 0 && i < boxes.Count && boxes[i] > 0);
		}
		return false;
	}

	private bool ValidHidden(int floor, int dungeon)
	{
		if (dungeon != 0)
		{
			if (catalog.HiddenDungeons.TryGetValue(dungeon, out PvfRubyCurseCatalog.HiddenRule value))
			{
				return floor >= catalog.HiddenMinimumFloors[value.Grade];
			}
			return false;
		}
		return true;
	}

	private bool ValidNext(int floor, int next)
	{
		if (next == floor + 1)
		{
			return true;
		}
		int num = catalog.BossRewards.Keys.Where((int f) => f > floor).DefaultIfEmpty(catalog.MaximumFloor + 1).Min();
		PvfRubyCurseCatalog.JumpBand jumpBand = catalog.JumpBands.First((PvfRubyCurseCatalog.JumpBand b) => floor <= b.LastFloor);
		if (next > floor + 1 && next <= num && jumpBand.Weights.TryGetValue(Math.Min(num - floor, jumpBand.Weights.Keys.Max()), out int[] value) && next - floor - 2 < value.Length)
		{
			return value[next - floor - 2] > 0;
		}
		return false;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Account, Period, catalog.Fingerprint, boxes.ToArray(), claimed.ToArray(), characters.ToDictionary<KeyValuePair<long, Progress>, long, Progress>((KeyValuePair<long, Progress> p) => p.Key, (KeyValuePair<long, Progress> p) => Copy(p.Value)), ReservedAccountValue);
	}

	public static RubyCurseAccount Restore(PvfRubyCurseCatalog catalog, Checkpoint saved)
	{
		RubyCurseAccount state = new RubyCurseAccount(catalog, saved.Account, saved.Period, saved.ReservedAccountValue);
		if (saved.RulesHash != catalog.Fingerprint || saved.Boxes.Length > 100 || saved.Claimed.Length > 5 || saved.Boxes.Any((int i) => i != -1 && !catalog.IsBox(i)) || saved.Claimed.Any((int i) => !catalog.IsBox(i)))
		{
			throw Bad("stash");
		}
		foreach (KeyValuePair<long, Progress> character in saved.Characters)
		{
			var (num2, p) = character;
			if (num2 <= 0 || p.Completed < 0 || p.Completed > catalog.MaximumFloor || p.Completed == 0 != ((object)p.Route == null) || p.Pending.DistinctBy((Chest c) => (Floor: c.Floor, HiddenDungeon: c.HiddenDungeon, Index: c.Index)).Count() != p.Pending.Length || p.Pending.Any((Chest c) => c.Floor > p.Completed || !state.ValidChest(c)))
			{
				throw Bad("progress");
			}
			Route route = p.Route;
			if ((object)route != null && (route.Floor != p.Completed || !state.ValidNext(route.Floor, route.NextFloor) || !state.ValidHidden(route.Floor, route.HiddenDungeon) || route.LastHiddenFloor < 0 || route.LastHiddenFloor > route.Floor || (route.HiddenDungeon != 0 && route.LastHiddenFloor != route.Floor) || (route.HiddenEntered && route.HiddenDungeon == 0) || (route.HiddenCompleted && !route.HiddenEntered) || (route.CompoundUsed && !route.HiddenCompleted)))
			{
				throw Bad("route");
			}
			state.characters.Add(num2, Copy(p));
		}
		state.boxes.AddRange(saved.Boxes);
		state.claimed.AddRange(saved.Claimed);
		return state;
	}

	private bool ValidChest(Chest chest)
	{
		if (!catalog.Floors.ContainsKey(chest.Floor) || !ValidHidden(chest.Floor, chest.HiddenDungeon))
		{
			return false;
		}
		int num = Array.IndexOf(catalog.BoxItems, chest.Item);
		if (num < 0)
		{
			return false;
		}
		if (chest.HiddenDungeon == 0)
		{
			if (chest.Index == 0 && catalog.BossRewards.TryGetValue(chest.Floor, out int[] value))
			{
				return value[num] > 0;
			}
			return false;
		}
		int[][] rolls = catalog.HiddenRewards.Single((PvfRubyCurseCatalog.HiddenReward r) => r.Grade == catalog.HiddenDungeons[chest.HiddenDungeon].Grade && chest.Floor >= r.FirstFloor && chest.Floor <= r.LastFloor).Rolls;
		if (chest.Index >= 0 && chest.Index < rolls.Length)
		{
			return rolls[chest.Index][num] > 0;
		}
		return false;
	}

	private static Progress Copy(Progress p)
	{
		return p with
		{
			Pending = p.Pending.ToArray()
		};
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid Ruby account " + detail);
	}
}
