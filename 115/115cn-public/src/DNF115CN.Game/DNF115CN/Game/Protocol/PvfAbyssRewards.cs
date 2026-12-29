using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfAbyssRewards
{
	public sealed record Candidate(int Item, int Weight, uint Quantity, int Grade = 0);

	public sealed record Data(int Version, uint Dungeon, uint ClearBoss, uint AuxiliaryBoss, string Mode, Candidate[] Base, Candidate[] Primer, Candidate[] Bonus, Dictionary<string, Candidate[]> Virtual);

	public sealed record Prepared(uint Boss, uint AuxiliaryBoss, int PrimerGrade, int OathGrade, byte[][] Cores, int RewardBoostIndex = 0);

	private sealed record DropEntry(int Item, long Weight, uint Count = 1);

	private sealed record FixedTable(int Maze, DropEntry[] List);

	private sealed record Additional(int SelectProb, int DropCount, int EffectIndex, DropEntry[] List);

	private sealed record BorderRule(uint Dungeon, FixedTable[] Fixed, Additional[] Additional, Dictionary<int, Dictionary<(int Part, int Set), int>> Hidden);

	private sealed record BorderCatalog(Dictionary<uint, BorderRule> Rules, Dictionary<int, DropEntry[]> GroupTables);

	private readonly Data _data;

	private readonly PvfRewardExpansion expansion;

	private readonly object _borderGate = new();

	private PvfGameContent? _content;

	private BorderCatalog? _borderCatalog;

	public uint Dungeon => _data.Dungeon;

	public Cn115GmDropRules? GmDrops { get; set; }

	public Func<uint, int>? EquipmentRarity { get; set; }

	public PvfGameContent? Content
	{
		get => _content;
		set
		{
			lock (_borderGate)
			{
				if (!ReferenceEquals(_content, value))
				{
					_content = value;
					_borderCatalog = null;
				}
			}
		}
	}

	public long[][] EquipmentPool => (from r in _data.Virtual.Values.SelectMany((Candidate[] r) => r)
		group r by r.Item into g
		select new long[2]
		{
			g.Key,
			((IEnumerable<Candidate>)g).Sum((Func<Candidate, long>)((Candidate r) => r.Weight))
		}).ToArray();

	public PvfAbyssRewards(string path)
		: this(PvfCatalogInput.Read(path))
	{
	}

	public PvfAbyssRewards(JsonElement source)
	{
		_data = source.Deserialize<Data>(new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true
		}) ?? throw new InvalidDataException("Missing abyss catalog");
		if (_data.Version != 1 || _data.Mode != "pvf-compensation-normal" || _data.Dungeon == 0 || _data.ClearBoss == 0 || _data.AuxiliaryBoss == _data.ClearBoss || _data.Base.Length != 1 || _data.Primer.Any((Candidate c) =>
		{
			int grade = c.Grade;
			return (grade < 40 || grade > 45) ? true : false;
		}) || _data.Primer.Select((Candidate c) => c.Grade).Distinct().Count() != 6)
		{
			throw new InvalidDataException("Invalid abyss catalog");
		}
		foreach (Candidate[] item2 in new Candidate[3][] { _data.Base, _data.Primer, _data.Bonus }.Concat(_data.Virtual.Values))
		{
			if (item2.Length == 0 || item2.Any((Candidate c) =>
			{
				int item = c.Item;
				bool flag = ((item < -1 || item == 0) ? true : false);
				return flag || c.Weight <= 0 || c.Quantity == 0;
			}) || ((IEnumerable<Candidate>)item2).Sum((Func<Candidate, long>)((Candidate c) => c.Weight)) > int.MaxValue)
			{
				throw new InvalidDataException("Invalid abyss reward candidates");
			}
		}
		if (_data.Bonus.Any((Candidate c) => c.Item > 0 && !_data.Virtual.ContainsKey(c.Item.ToString())))
		{
			throw new InvalidDataException("Missing abyss virtual equipment pool");
		}
		expansion = new PvfRewardExpansion(_data.Virtual.ToDictionary((KeyValuePair<string, Candidate[]> p) => uint.Parse(p.Key, CultureInfo.InvariantCulture), (KeyValuePair<string, Candidate[]> p) => new PvfBoosterTable.Group[1]
		{
			new PvfBoosterTable.Group(1, p.Value.Select((Candidate c) =>
			{
				if (c.Item <= 0)
				{
					throw new InvalidDataException("Invalid abyss virtual carrier target");
				}
				return new PvfBoosterTable.Candidate((uint)c.Item, c.Weight, c.Quantity);
			}).ToArray())
		}));
	}

	private static Candidate Pick(Candidate[] table, Random random)
	{
		int num = random.Next(table.Sum((Candidate c) => c.Weight));
		foreach (Candidate candidate in table)
		{
			if ((num -= candidate.Weight) < 0)
			{
				return candidate;
			}
		}
		throw new InvalidDataException("Invalid abyss reward weights");
	}

	public Prepared Prepare(Cn115Inventory inventory, Random random)
	{
		Candidate candidate = Pick(_data.Primer, random);
		List<Candidate> list = new List<Candidate> { _data.Base[0] };
		if (candidate.Grade > 40)
		{
			list.Add(candidate);
		}
		Candidate candidate2 = Pick(_data.Bonus, random);
		DropRateState state;
		DungeonDropProfile profile;
		if (candidate2.Item > 0)
		{
			state = GmDrops?.Snapshot;
			profile = state?.Profile(Dungeon, 0);
			if ((object)state != null && EquipmentRarity != null && (Enumerable.Range(0, 9).Any((int r) => Quality(r).HasValue) || ((object)profile != null && profile.Custom && profile.GroundEquipmentItems != null)))
			{
				Candidate[] source = _data.Virtual[candidate2.Item.ToString(CultureInfo.InvariantCulture)];
				for (uint num = 0u; num < candidate2.Quantity; num++)
				{
					uint selected = Cn115GmDropRules.Choose(source.Select((Candidate r) => new long[2] { r.Item, r.Weight }).ToArray(), EquipmentRarity, Quality, ((object)profile != null && profile.Custom) ? profile.GroundEquipmentItems : null, random);
					if (selected != 0)
					{
						list.Add(source.First((Candidate r) => r.Item == selected));
					}
				}
			}
			else
			{
				list.AddRange(from r in expansion.Roll((uint)candidate2.Item, candidate2.Quantity, random)
					select new Candidate(checked((int)r.Item), 1, r.Count));
			}
		}
		byte[][] cores = list.Select((Candidate r) => inventory.NewGroundState(checked((uint)r.Item), r.Quantity)).ToArray();
		return new Prepared(_data.ClearBoss, _data.AuxiliaryBoss, candidate.Grade, 40, cores);
		decimal? Quality(int rarity)
		{
			if ((object)profile == null)
			{
				return state?.TraditionalHell.Quality(rarity);
			}
			DungeonDropProfile dungeonDropProfile = profile;
			if (!dungeonDropProfile.Custom)
			{
				return null;
			}
			return dungeonDropProfile.Ground.Quality(rarity);
		}
	}

	private static readonly int[] LegendaryBorderPools = [10362484, 10355161, 10362485, 10362486, 10355162, 10362487, 10362488, 10355163, 10362489];
	private static readonly int[] EpicBorderPools = [10362486, 10355162, 10362487, 10362488, 10355163, 10362489];
	private static readonly HashSet<int> PrimevalBorderPools = [10362488, 10355163, 10362489];
	private static readonly HashSet<int> EpicOnlyBorderPools = [10362486, 10355162, 10362487];
	private const uint VoidSoulItemId = 10400396;
	private const uint PrimevalStarlightBoundItemId = 10409489;

	public Prepared PrepareBorder(uint dungeon, uint bossMobId, Cn115Inventory inventory, Random random, int maze = 0)
	{
		if (TryPrepareBorderFromPvf(dungeon, bossMobId, inventory, random, maze) is { } pvfPrepared)
		{
			return pvfPrepared;
		}
		bool isEpic = dungeon == Cn110TunerAdmission.EpicBorder;
		int minGrade = isEpic ? 44 : 43;
		int[] allowedPools = isEpic ? EpicBorderPools : LegendaryBorderPools;
		Candidate[] poolTable = _data.Bonus.Where(c => c.Item > 0 && allowedPools.Contains(c.Item) && _data.Virtual.ContainsKey(c.Item.ToString(CultureInfo.InvariantCulture))).ToArray();
		if (poolTable.Length == 0)
		{
			return Prepare(inventory, random) with { Boss = bossMobId, AuxiliaryBoss = 0u };
		}

		List<Candidate> drops = new List<Candidate>();
		// Base currency (scaled for Border Abyss efficiency)
		uint baseMult = isEpic ? 12u : 6u;
		drops.Add(_data.Base[0] with { Quantity = _data.Base[0].Quantity * baseMult });

		// Primer (minimum Legendary for 100005067, Epic for 100005068)
		Candidate[] primerTable = _data.Primer.Where(c => c.Grade >= minGrade).ToArray();
		Candidate primer = primerTable.Length > 0 ? Pick(primerTable, random) : Pick(_data.Primer, random);
		if (primer.Grade > 40)
		{
			drops.Add(primer);
		}
		int highestGrade = Math.Max(minGrade, primer.Grade);

		DropRateState? state = GmDrops?.Snapshot;
		DungeonDropProfile? profile = state?.Profile(dungeon, 0);
		decimal? Quality(int rarity)
		{
			if ((object?)profile == null)
			{
				return state?.TraditionalHell.Quality(rarity);
			}
			return profile.Custom ? profile.Ground.Quality(rarity) : null;
		}

		void RollBorderEquipment()
		{
			Candidate poolChoice = Pick(poolTable, random);
			if (PrimevalBorderPools.Contains(poolChoice.Item)) highestGrade = Math.Max(highestGrade, 45);
			else if (EpicOnlyBorderPools.Contains(poolChoice.Item)) highestGrade = Math.Max(highestGrade, 44);

			string key = poolChoice.Item.ToString(CultureInfo.InvariantCulture);
			if ((object?)state != null && EquipmentRarity != null &&
				(Enumerable.Range(0, 9).Any(r => Quality(r).HasValue) || ((object?)profile != null && profile.Custom && profile.GroundEquipmentItems != null)))
			{
				Candidate[] source = _data.Virtual[key];
				uint selected = Cn115GmDropRules.Choose(
					source.Select(r => new long[2] { r.Item, r.Weight }).ToArray(),
					EquipmentRarity,
					Quality,
					((object?)profile != null && profile.Custom) ? profile.GroundEquipmentItems : null,
					random);
				if (selected != 0)
				{
					drops.Add(source.First(r => r.Item == selected));
					return;
				}
			}
			drops.AddRange(expansion.Roll((uint)poolChoice.Item, 1u, random).Select(r => new Candidate(checked((int)r.Item), 1, r.Count)));
		}

		// Guaranteed 1 equipment of target tier or higher
		RollBorderEquipment();

		// Guaranteed 1 bonus border reward (extra equipment / starlight / void souls)
		int bonusRoll = random.Next(100);
		if (bonusRoll < (isEpic ? 55 : 60))
		{
			RollBorderEquipment();
		}
		else if (isEpic && bonusRoll < 80)
		{
			drops.Add(new Candidate((int)PrimevalStarlightBoundItemId, 1, 1u));
		}
		else
		{
			uint soulQty = isEpic ? (uint)random.Next(5, 11) : (uint)random.Next(3, 6);
			drops.Add(new Candidate((int)VoidSoulItemId, 1, soulQty));
		}

		List<byte[]> cores = new List<byte[]>(drops.Count);
		foreach (Candidate item in drops)
		{
			try
			{
				cores.Add(inventory.NewGroundState(checked((uint)item.Item), item.Quantity));
			}
			catch (InvalidDataException)
			{
				// Skip optional bonus stackable if absent in minimal test PVF fixtures
			}
		}
		if (maze >= 2)
		{
			highestGrade = Math.Max(highestGrade, 45);
		}
		else if (maze == 1)
		{
			highestGrade = Math.Max(highestGrade, 44);
		}
		return new Prepared(bossMobId, 0u, highestGrade, highestGrade, cores.ToArray());
	}

	public bool TryPrepareBorderHiddenDrop(
		uint dungeon,
		int maze,
		int part,
		int set,
		Cn115Inventory inventory,
		Random random,
		out byte[][] cores,
		out int[] itemIds)
	{
		cores = Array.Empty<byte[]>();
		itemIds = Array.Empty<int>();
		PvfGameContent? content = Content;
		if (content == null || maze <= 0)
		{
			return false;
		}
		BorderCatalog? catalog = EnsureBorderCatalog(content);
		if (catalog == null || !catalog.Rules.TryGetValue(dungeon, out BorderRule? rule))
		{
			return false;
		}
		if (!rule.Hidden.TryGetValue(maze, out Dictionary<(int Part, int Set), int>? table))
		{
			return false;
		}
		(int Part, int Set) key = part == 0 ? (0, 0) : (part, set);
		if (!table.TryGetValue(key, out int carrierItemId) || carrierItemId <= 0)
		{
			return false;
		}
		List<Candidate> drops = new();
		ExpandBorderDrop(
			(uint)carrierItemId,
			1u,
			content,
			catalog.GroupTables,
			drops,
			random,
			0,
			gmState: null,
			gmProfile: null,
			static _ => null);
		List<byte[]> coreList = new(drops.Count);
		List<int> idList = new(drops.Count);
		foreach (Candidate d in drops)
		{
			if (d.Item <= 0) continue;
			if (content.Items.FindStackable(d.Item) == null && content.Items.FindEquipment(d.Item) == null) continue;
			try
			{
				coreList.Add(inventory.NewGroundState(checked((uint)d.Item), d.Quantity));
				idList.Add(d.Item);
			}
			catch (InvalidDataException)
			{
			}
		}
		if (coreList.Count == 0)
		{
			return false;
		}
		cores = coreList.ToArray();
		itemIds = idList.ToArray();
		return true;
	}

	private Prepared? TryPrepareBorderFromPvf(uint dungeon, uint bossMobId, Cn115Inventory inventory, Random random, int maze)
	{
		PvfGameContent? content = Content;
		if (content == null)
		{
			return null;
		}
		BorderCatalog? catalog = EnsureBorderCatalog(content);
		if (catalog == null || !catalog.Rules.TryGetValue(dungeon, out BorderRule? rule))
		{
			return null;
		}
		DropRateState? gmState = GmDrops?.Snapshot;
		DungeonDropProfile? gmProfile = gmState?.Profile(dungeon, 0);
		decimal? Quality(int rarity)
		{
			if ((object?)gmProfile == null)
			{
				return gmState?.TraditionalHell.Quality(rarity);
			}
			return gmProfile.Custom ? gmProfile.Ground.Quality(rarity) : null;
		}

		List<Candidate> drops = new();
		if (rule.Fixed.Length > 0)
		{
			FixedTable chosen = rule.Fixed.FirstOrDefault(f => f.Maze == maze) ?? rule.Fixed[0];
			DropEntry fixedPick = PickDrop(chosen.List, random);
			ExpandBorderDrop((uint)fixedPick.Item, fixedPick.Count, content, catalog.GroupTables, drops, random, 0, gmState, gmProfile, Quality);
		}
		int rewardBoostIndex = 0;
		if (rule.Additional.Length > 0)
		{
			long totalSelectProb = rule.Additional.Sum(a => (long)a.SelectProb);
			long rollDomain = Math.Max(1_000_000L, totalSelectProb);
			long roll = random.NextInt64(rollDomain);
			Additional? chosenExtra = null;
			foreach (Additional extra in rule.Additional)
			{
				roll -= extra.SelectProb;
				if (roll < 0)
				{
					chosenExtra = extra;
					break;
				}
			}
			if (chosenExtra != null)
			{
				rewardBoostIndex = chosenExtra.EffectIndex;
				for (int i = 0; i < chosenExtra.DropCount; i++)
				{
					DropEntry pick = PickDrop(chosenExtra.List, random);
					ExpandBorderDrop((uint)pick.Item, pick.Count, content, catalog.GroupTables, drops, random, 0, gmState, gmProfile, Quality);
				}
			}
		}

		List<Candidate> validDrops = new(drops.Count);
		List<byte[]> cores = new(drops.Count);
		foreach (Candidate d in drops)
		{
			if (d.Item <= 0) continue;
			if (content.Items.FindStackable(d.Item) == null && content.Items.FindEquipment(d.Item) == null) continue;
			try
			{
				cores.Add(inventory.NewGroundState(checked((uint)d.Item), d.Quantity));
				validDrops.Add(d);
			}
			catch (InvalidDataException)
			{
			}
		}

		int primerGrade = dungeon == Cn110TunerAdmission.EpicBorder ? 44
			: dungeon == Cn110TunerAdmission.LegendaryBorder ? 43
			: 40;
		if (maze >= 2)
		{
			primerGrade = Math.Max(primerGrade, 45);
		}
		else if (maze == 1)
		{
			primerGrade = Math.Max(primerGrade, 44);
		}
		foreach (Candidate d in validDrops)
		{
			Candidate? knownPrimer = Array.Find(_data.Primer, p => p.Item == d.Item);
			if (knownPrimer != null && knownPrimer.Grade > primerGrade)
			{
				primerGrade = knownPrimer.Grade;
			}
			if (content.Items.FindEquipment(d.Item) is { } eq)
			{
				int rarity = EquipmentRarity?.Invoke((uint)d.Item)
					?? (eq.Sections.TryGetProperty("[rarity]", out JsonElement r) && r.GetArrayLength() > 0 && r[0].GetArrayLength() > 0 && r[0][0].ValueKind == JsonValueKind.Number && r[0][0].TryGetInt32(out int rv) ? rv : -1);
				int mapped = rarity switch
				{
					2 => 41,
					3 => 42,
					6 => 43,
					4 => 44,
					8 => 45,
					_ => 40
				};
				if (mapped > primerGrade)
				{
					primerGrade = mapped;
				}
			}
		}
		return new Prepared(bossMobId, 0u, primerGrade, primerGrade, cores.ToArray(), rewardBoostIndex);
	}

	private BorderCatalog? EnsureBorderCatalog(PvfGameContent content)
	{
		lock (_borderGate)
		{
			if (_borderCatalog != null)
			{
				return _borderCatalog;
			}
			string[] candidates =
			{
				"etc/rewardboostinfo/skyofathousandseasofborder/unique.ctp",
				"etc/rewardboostinfo/skyofathousandseasofborder/legendary.ctp",
				"etc/rewardboostinfo/skyofathousandseasofborder/epic.ctp"
			};
			Dictionary<uint, BorderRule> rules = new();
			foreach (string path in candidates)
			{
				if (!content.Source.Contains(path))
				{
					continue;
				}
				PvfCtpTable ctp = new(content.Source.ReadRaw(path));
				PvfCtpTable.Record? rootDungeon = ctp.Records.FirstOrDefault(r => r.Key == "[dungeon index]");
				if (rootDungeon == null || rootDungeon.Values.Length == 0)
				{
					continue;
				}
				uint dgn = (uint)rootDungeon.Values[0].Integer;
				if (dgn == 0)
				{
					continue;
				}
				(FixedTable[] fixedTables, Additional[] additional, Dictionary<int, Dictionary<(int Part, int Set), int>> hidden) = ParseBorderCtp(ctp);
				rules[dgn] = new BorderRule(dgn, fixedTables, additional, hidden);
			}
			if (rules.Count == 0)
			{
				return null;
			}
			Dictionary<int, DropEntry[]> groupTables = LoadBorderDropTables(content);
			_borderCatalog = new BorderCatalog(rules, groupTables);
			return _borderCatalog;
		}
	}

	private static Dictionary<int, DropEntry[]> LoadBorderDropTables(PvfGameContent content)
	{
		Dictionary<int, DropEntry[]> result = new();
		if (!content.Source.Contains("etc/dungeondroptablebygroup.etc"))
		{
			return result;
		}
		IReadOnlyList<PvfToken> tokens = content.Source.Read("etc/dungeondroptablebygroup.etc");
		foreach (IReadOnlyList<PvfToken> table in PvfSpecialFields.Blocks(tokens, "table"))
		{
			IReadOnlyList<PvfToken> g = PvfSpecialFields.Field(table, "group");
			if (g.Count == 0 || !g[0].IsInteger)
			{
				continue;
			}
			int id = g[0].Bits;
			List<DropEntry> list = new();
			foreach (string name in new[] { "smart drop item", "drop item" })
			{
				int[]? pairs = PvfSpecialFields.Integers(table, name);
				if (pairs == null)
				{
					continue;
				}
				List<int> zeroWeightItems = new();
				int addedPositive = 0;
				for (int i = 0; i + 1 < pairs.Length; i += 2)
				{
					int item = pairs[i];
					int weight = pairs[i + 1];
					if (item > 0 && weight > 0)
					{
						list.Add(new DropEntry(item, weight));
						addedPositive++;
					}
					else if (item > 0 && weight == 0)
					{
						zeroWeightItems.Add(item);
					}
				}
				if (addedPositive == 0 && zeroWeightItems.Count > 0)
				{
					foreach (int item in zeroWeightItems)
					{
						list.Add(new DropEntry(item, 1));
					}
				}
			}
			if (list.Count > 0)
			{
				result[id] = list.ToArray();
			}
		}
		return result;
	}

	private static (FixedTable[] Fixed, Additional[] Additional, Dictionary<int, Dictionary<(int Part, int Set), int>> Hidden) ParseBorderCtp(PvfCtpTable ctp)
	{
		List<FixedTable> fixedTables = new();
		List<Additional> additional = new();
		Dictionary<int, Dictionary<(int Part, int Set), int>> hidden = new();
		foreach (PvfCtpTable.Record root in ctp.Records.Where(r => r.Parent == -1))
		{
			if (root.Key == "[fixed drop table]")
			{
				int maze = ReadCtpInt(ctp, root, "[maze]");
				DropEntry[] list = ReadCtpList(ctp, root, "[drop list]") ?? Array.Empty<DropEntry>();
				if (list.Length > 0)
				{
					fixedTables.Add(new FixedTable(maze, list));
				}
			}
			else if (root.Key == "[additional drop table]")
			{
				int select = ReadCtpInt(ctp, root, "[select prob]");
				int count = ReadCtpInt(ctp, root, "[drop count]");
				int effectIndex = ReadCtpInt(ctp, root, "[effect index]");
				DropEntry[] list = ReadCtpList(ctp, root, "[drop list]") ?? Array.Empty<DropEntry>();
				if (list.Length > 0 && count > 0 && select > 0)
				{
					additional.Add(new Additional(select, count, effectIndex, list));
				}
			}
			else if (root.Key == "[hidden drop table]")
			{
				int maze = ReadCtpInt(ctp, root, "[maze]");
				if (maze <= 0)
				{
					continue;
				}
				if (!hidden.TryGetValue(maze, out Dictionary<(int Part, int Set), int>? byChoice))
				{
					byChoice = new Dictionary<(int Part, int Set), int>();
					hidden[maze] = byChoice;
				}
				foreach (var link in root.Children)
				{
					if (link.Key != "[drop list]" || link.Records == null)
					{
						continue;
					}
					foreach (int recordIndex in link.Records)
					{
						PvfCtpTable.Record child = ctp.Records[recordIndex];
						if (child.Values.Length < 4 || (child.Values.Length - 1) % 3 != 0)
						{
							continue;
						}
						int part = child.Values[0].Integer;
						for (int i = 1; i + 2 < child.Values.Length; i += 3)
						{
							int setIndex = child.Values[i + 1].Integer;
							int itemId = child.Values[i + 2].Integer;
							if (itemId > 0)
							{
								byChoice[(part, part == 0 ? 0 : setIndex)] = itemId;
							}
						}
					}
				}
			}
		}
		return (fixedTables.ToArray(), additional.ToArray(), hidden);
	}

	private static int ReadCtpInt(PvfCtpTable ctp, PvfCtpTable.Record parent, string key)
	{
		PvfCtpTable.Record? child = CtpChild(ctp, parent, key);
		return child == null || child.Values.Length == 0 ? 0 : child.Values[0].Integer;
	}

	private static DropEntry[]? ReadCtpList(PvfCtpTable ctp, PvfCtpTable.Record parent, string key)
	{
		PvfCtpTable.Record? child = CtpChild(ctp, parent, key);
		if (child == null || child.Values.Length % 3 != 0)
		{
			return null;
		}
		List<DropEntry> list = new();
		for (int i = 0; i < child.Values.Length; i += 3)
		{
			int weight = child.Values[i + 1].Integer;
			int item = child.Values[i + 2].Integer;
			if (item > 0 && weight > 0)
			{
				list.Add(new DropEntry(item, weight));
			}
		}
		return list.ToArray();
	}

	private static PvfCtpTable.Record? CtpChild(PvfCtpTable ctp, PvfCtpTable.Record parent, string key)
	{
		var link = parent.Children.FirstOrDefault(c => c.Key == key);
		return link.Records == null || link.Records.Length == 0 ? null : ctp.Records[link.Records[0]];
	}

	private void ExpandBorderDrop(
		uint item,
		uint count,
		PvfGameContent content,
		Dictionary<int, DropEntry[]> groupTables,
		List<Candidate> output,
		Random random,
		int depth,
		DropRateState? gmState,
		DungeonDropProfile? gmProfile,
		Func<int, decimal?> quality)
	{
		if (depth > 16)
		{
			output.Add(new Candidate((int)item, 1, count));
			return;
		}
		PvfContentRecord? def = item <= int.MaxValue ? content.Items.FindStackable((int)item) : null;
		if (def != null)
		{
			int smart = SmartDropGroup(def);
			if (smart > 0 && groupTables.TryGetValue(smart, out DropEntry[]? pool) && pool.Length > 0)
			{
				if ((object?)gmState != null && EquipmentRarity != null &&
					(Enumerable.Range(0, 9).Any(r => quality(r).HasValue) || ((object?)gmProfile != null && gmProfile.Custom && gmProfile.GroundEquipmentItems != null)))
				{
					uint selected = Cn115GmDropRules.Choose(
						pool.Select(r => new long[2] { r.Item, r.Weight }).ToArray(),
						EquipmentRarity,
						quality,
						((object?)gmProfile != null && gmProfile.Custom) ? gmProfile.GroundEquipmentItems : null,
						random);
					if (selected != 0)
					{
						ExpandBorderDrop(selected, 1u, content, groupTables, output, random, depth + 1, gmState, gmProfile, quality);
					}
					return;
				}
				DropEntry pick = PickDrop(pool, random);
				ExpandBorderDrop((uint)pick.Item, pick.Count, content, groupTables, output, random, depth + 1, gmState, gmProfile, quality);
				return;
			}
			if (smart > 0)
			{
				return;
			}
			try
			{
				PvfBoosterTable.Group[] groups = PvfBoosterTable.Read(def, null, allowEmpty: true);
				int emitted = 0;
				foreach (PvfBoosterTable.Group group in groups)
				{
					int totalWeight = group.Candidates.Sum(c => c.Weight);
					for (int draw = 0; draw < group.Draws; draw++)
					{
						PvfBoosterTable.Candidate pick = PvfBoosterTable.Pick(group, random.Next(totalWeight));
						if (pick.Item == 0)
						{
							continue;
						}
						ExpandBorderDrop(pick.Item, pick.Quantity, content, groupTables, output, random, depth + 1, gmState, gmProfile, quality);
						emitted++;
					}
				}
				if (emitted > 0 || groups.Length > 0)
				{
					return;
				}
			}
			catch (InvalidDataException)
			{
			}
		}
		output.Add(new Candidate((int)item, 1, count));
	}

	private static int SmartDropGroup(PvfContentRecord def)
	{
		if (!def.Sections.TryGetProperty("[smart drop group id]", out JsonElement sg))
		{
			return 0;
		}
		while (sg.ValueKind == JsonValueKind.Array)
		{
			if (sg.GetArrayLength() == 0)
			{
				return 0;
			}
			sg = sg[0];
		}
		return sg.ValueKind == JsonValueKind.Number && sg.TryGetInt32(out int id) ? id : 0;
	}

	private static DropEntry PickDrop(DropEntry[] table, Random random)
	{
		long total = table.Sum(t => t.Weight);
		long pick = random.NextInt64(total);
		foreach (DropEntry e in table)
		{
			pick -= e.Weight;
			if (pick < 0)
			{
				return e;
			}
		}
		return table[^1];
	}
}
