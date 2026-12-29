using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfGmDropCatalog(PvfGameContent content, PvfAdventureCatalog? adventures)
{
	public sealed record Region(int Id, string Name);

	public sealed record Member(int DungeonId, int Difficulties);

	public sealed record Scope(string Key, string Name, Member[] Members, Region[] Regions, int[] Difficulties, string Special = "", bool Normal105 = false, bool Configurable = true);

	public sealed record PreviewRequest(string Scope, int DungeonId = 0, int Difficulty = 0, uint Monster = 0u, int Mode = 1, bool IncludeItems = false);

	private sealed record ClearRecipe(uint Recipe, uint Count, int Weight, int Difficulty, string Context, long Denominator = 0L);

	private sealed record Dedicated(int Dungeon, int Basis, int[] Difficulties, ClearRecipe[] Roots, string Note);

	private sealed record RewardPreview(uint Item, decimal Chance, uint Count, uint Rolls);

	private sealed record Valley(int Dungeon, int Basis, int Difficulty, string Kind, int Floor = 0);

	private readonly Lazy<PvfOrdinaryRewards> ordinary = new Lazy<PvfOrdinaryRewards>(() => new PvfOrdinaryRewards(content.OrdinaryRewards, 1L));

	private readonly Lazy<PvfOrdinaryCardCatalog> cards = new Lazy<PvfOrdinaryCardCatalog>(() => new PvfOrdinaryCardCatalog(content));

	private readonly Lazy<PvfAbyssRewards> abyss = new Lazy<PvfAbyssRewards>(() => new PvfAbyssRewards(content.AbyssRewards));

	private readonly Lazy<Scope[]> scopes = new Lazy<Scope[]>(() => BuildScopes(content, adventures));

	private static readonly ConditionalWeakTable<PvfGameContent, Dictionary<string, string>> Text = new ConditionalWeakTable<PvfGameContent, Dictionary<string, string>>();

	private readonly Lazy<Dictionary<uint, Dedicated>> dedicated = new Lazy<Dictionary<uint, Dedicated>>(() => BuildDedicated(content));

	private readonly Lazy<Dictionary<uint, Valley>> valley = new Lazy<Dictionary<uint, Valley>>(() => BuildValley(content));

	public Cn115AsrahanLibraryOptions? LibraryOptions { get; init; }

	public Cn115WatcherRandomPolicy? WatcherOptions { get; init; }

	public Cn115WisdomOptions? WisdomOptions { get; init; }

	public Scope[] Scopes => scopes.Value;

	public string Fingerprint => content.Source.Fingerprint;

	private static object UnavailablePreview()
	{
		return new
		{
			percentages = Array.Empty<decimal>(),
			cardPercentages = Array.Empty<decimal>(),
			paidCardPercentages = Array.Empty<decimal>(),
			groundDisabled = true,
			cardsDisabled = true,
			clearMaterialsDisabled = true,
			configurable = false,
			source = "当前PVF保留的副本条目；当前服务端尚无可配置的掉落路径。",
			specialSource = "此处仅供查看目录，使用原规则。资源存在不代表当前入口或奖励已开放；自定义配置不会被静默保存。",
			itemGroups = Array.Empty<object>()
		};
	}

	public static bool IsNormal105(string path)
	{
		return path.Replace('\\', '/').StartsWith("contents/2022/110levelnormaldungeon/", StringComparison.OrdinalIgnoreCase);
	}

	private QuestAdventureProfile? Adventure(uint dungeon, byte difficulty)
	{
		return (adventures?.Ordinary.Concat(adventures.Quests) ?? Array.Empty<QuestAdventureProfile>()).FirstOrDefault((QuestAdventureProfile p) => p.Id == dungeon && p.Difficulty == difficulty);
	}

	public long[][] CardEquipment(uint dungeon, byte difficulty)
	{
		if (!IsRuby(dungeon))
		{
			if (!valley.Value.TryGetValue(dungeon, out Valley value))
			{
				if (!dedicated.Value.TryGetValue(dungeon, out Dedicated value2))
				{
					if (!content.GetTayberrs().Variants.TryGetValue((int)dungeon, out PvfTayberrsCatalog.Variant value3))
					{
						QuestAdventureProfile questAdventureProfile = Adventure(dungeon, difficulty);
						if ((object)questAdventureProfile == null || questAdventureProfile.DisableCardReward || questAdventureProfile.IsWeiyang)
						{
							return Array.Empty<long[]>();
						}
						return cards.Value.Candidates(questAdventureProfile, paid: false).Concat(cards.Value.Candidates(questAdventureProfile, paid: true)).ToArray();
					}
					return value3.Equipment.Select((PvfTayberrsCatalog.ItemRow r) => new long[2] { r.Item, r.Weight }).ToArray();
				}
				return DedicatedCards(value2, difficulty);
			}
			return ValleyEquipment(value);
		}
		return Array.Empty<long[]>();
	}

	private ArbitratorRewardRates ArbitratorDefaults()
	{
		FrozenDictionary<string, int> presentation = content.GetArbitrator().Presentation;
		return checked(new ArbitratorRewardRates
		{
			EnergyType = (byte)presentation["SR"],
			SafetyTwoType = (byte)presentation["SSR"],
			SafetyThreeType = (byte)presentation["SSR"],
			SafetyFourType = (byte)presentation["SSSR"]
		});
	}

	private static Scope[] BuildScopes(PvfGameContent content, PvfAdventureCatalog? adventures)
	{
		Dictionary<int, List<Region>> regions = new Dictionary<int, List<Region>>();
		HashSet<int> knownDungeons = content.Documents.Index("dungeon").Keys.ToHashSet();
		HashSet<int> knownQuests = content.Documents.Index("quest").Keys.ToHashSet();
		foreach (var (num2, relative) in content.Documents.Index("worldmap"))
		{
			IReadOnlyList<PvfToken> tokens = content.Source.Read(content.Documents.Resolve("worldmap", relative));
			string raw = PvfSpecialFields.Field(tokens, "name").FirstOrDefault()?.Text ?? $"区域 {num2}";
			foreach (int item in (from e in PvfGmWorldmap.Entries(tokens, knownDungeons, knownQuests)
				select e.Dungeon).Distinct())
			{
				if (!regions.TryGetValue(item, out List<Region> value))
				{
					value = (regions[item] = new List<Region>());
				}
				value.Add(new Region(num2, Resolve(content, raw)));
			}
		}
		Dictionary<uint, int[]> ordinary = (from p in (adventures?.Ordinary ?? Array.Empty<QuestAdventureProfile>()).Concat(adventures?.Quests ?? Array.Empty<QuestAdventureProfile>())
			group p by p.Id).ToDictionary((IGrouping<uint, QuestAdventureProfile> g) => g.Key, (IGrouping<uint, QuestAdventureProfile> g) => ((IEnumerable<QuestAdventureProfile>)g).Select((Func<QuestAdventureProfile, int>)((QuestAdventureProfile p) => p.Difficulty)).Distinct().Order()
			.ToArray());
		Dictionary<uint, Dedicated> specials = BuildDedicated(content);
		Dictionary<uint, Valley> valley = BuildValley(content);
		uint abyssDungeon = new PvfAbyssRewards(content.AbyssRewards).Dungeon;
		return (from r in content.Documents.Index("dungeon")
			orderby r.Key
			select r).Select(delegate(KeyValuePair<int, string> row)
		{
			IReadOnlyList<PvfToken> tokens2 = content.Source.Read(content.Documents.Resolve("dungeon", row.Value));
			int[] array = ordinary.GetValueOrDefault((uint)row.Key) ?? new int[1];
			string text2 = ((row.Key == content.GetArbitrator().Dungeon) ? "arbitrator" : "");
			QuestAdventureProfile[] array2 = adventures?.Quests.Where((QuestAdventureProfile p) => p.Id == row.Key && (object)p.Tournament != null).ToArray() ?? Array.Empty<QuestAdventureProfile>();
			if (array2.Length != 0)
			{
				text2 = "tournament";
				array = array2.SelectMany((QuestAdventureProfile p) => p.EntryDifficulties).Select((Func<byte, int>)((byte d) => d)).Distinct()
					.Order()
					.ToArray();
			}
			if (text2 == "arbitrator")
			{
				array = content.GetArbitrator().Difficulties.Select((int d) => d).ToArray();
			}
			if (row.Key == content.GetWisdom().Dungeon)
			{
				text2 = "wisdom";
				array = ((IEnumerable<byte>)content.GetWisdom().Difficulties).Select((Func<byte, int>)((byte d) => d)).ToArray();
			}
			if (row.Key == content.GetAsrahanLibrary().Dungeon)
			{
				text2 = "library";
				array = new int[1] { content.GetAsrahanLibrary().Difficulty };
			}
			if (content.GetWatcher().Variants.TryGetValue(row.Key, out PvfWatcherCatalog.Variant value2) && value2.Paid)
			{
				text2 = "watcher";
				array = new int[1] { value2.Difficulty };
			}
			if (content.GetTayberrs().Variants.TryGetValue(row.Key, out PvfTayberrsCatalog.Variant value3))
			{
				text2 = "tayberrs";
				array = new int[1] { value3.Difficulty };
			}
			if (specials.TryGetValue((uint)row.Key, out Dedicated value4))
			{
				text2 = "special";
				array = value4.Difficulties;
			}
			if (valley.TryGetValue((uint)row.Key, out Valley value5))
			{
				text2 = "valley";
				array = new int[1] { value5.Difficulty };
			}
			PvfRubyCurseCatalog rubyCurse = content.GetRubyCurse();
			PvfRubyCurseCatalog.FloorRule floorRule = rubyCurse.FindFloor(row.Key);
			if ((object)floorRule != null)
			{
				text2 = "ruby";
				array = new int[1] { floorRule.Difficulty };
			}
			else if (rubyCurse.HiddenDungeons.ContainsKey(row.Key))
			{
				text2 = "ruby";
				array = new int[1] { ConfigurationDifficulty(content, (uint)row.Key) };
			}
            if ((uint)row.Key == PvfEndkeeperEntryCatalog.NormalId) text2 = "endkeeper";
            if ((uint)row.Key == PvfEndkeeperEntryCatalog.EventId) text2 = "endkeeper-event";
			return new Scope($"dungeon:{row.Key}", Resolve(content, PvfSpecialFields.Field(tokens2, "name").FirstOrDefault()?.Text ?? $"副本 {row.Key}"), new Member[1]
			{
				new Member(row.Key, array.Length)
			}, regions.GetValueOrDefault(row.Key)?.DistinctBy((Region r) => r.Id).ToArray() ?? new Region[1]
			{
				new Region(-1, "其他 / 剧情副本")
			}, array, text2, IsNormal105(row.Value), text2.Length > 0 || ordinary.ContainsKey((uint)row.Key) || row.Key == abyssDungeon);
		}).ToArray();
	}

	private static string Resolve(PvfGameContent content, string raw)
	{
		return Text.GetValue(content, delegate(PvfGameContent c)
		{
			Dictionary<string, string> dictionary = new Dictionary<string, string>();
			foreach (KeyValuePair<int, string> item in PvfTokens.List(c.Source.Read("list/n_string.lst")))
			{
				item.Deconstruct(out var i, out var value);
				int value2 = i;
				string text = value;
				if (text.Contains("worldmap", StringComparison.OrdinalIgnoreCase) || text.Contains("dungeon", StringComparison.OrdinalIgnoreCase))
				{
					string[] array = c.Source.ReadText(text).Split('\n');
					for (i = 0; i < array.Length; i++)
					{
						string text2 = array[i];
						int num = text2.IndexOf('>');
						if (num >= 0 && !text2.StartsWith("//"))
						{
							dictionary[$"<{value2}::{text2.Substring(0, num).Trim().TrimStart('\ufeff')}>"] = text2.Substring(num + 1).Trim();
						}
					}
				}
			}
			return dictionary;
		}).GetValueOrDefault(raw, raw);
	}

	public long[][] Equipment(uint dungeon, byte difficulty, uint monster = 0u)
	{
		if (dungeon == content.GetWisdom().Dungeon)
		{
			return (from row in content.GetWisdom().Epic.Concat(content.GetWisdom().Mythic)
				where cards.Value.Rarity((uint)row[0]) >= 0
				select row).ToArray();
		}
		if (valley.Value.ContainsKey(dungeon))
		{
			return Array.Empty<long[]>();
		}
		if (dungeon == abyss.Value.Dungeon)
		{
			return abyss.Value.EquipmentPool;
		}
		if (dedicated.Value.ContainsKey(dungeon))
		{
			return DedicatedGround(dungeon);
		}
		if (content.GetWatcher().Variants.TryGetValue((int)dungeon, out PvfWatcherCatalog.Variant value) && value.Paid)
		{
			PvfWatcherRewards watcherRewards = content.GetWatcherRewards();
			return (from row in watcherRewards.Epic.Concat(watcherRewards.Pools[2])
				where cards.Value.Rarity((uint)row[0]) >= 0
				select row).ToArray();
		}
		if (dungeon == content.GetArbitrator().Dungeon)
		{
			return content.GetArbitratorRewards().Equipment(difficulty);
		}
		if (dungeon == content.GetAsrahanLibrary().Dungeon)
		{
			PvfAsrahanLibraryRewards asrahanLibraryRewards = content.GetAsrahanLibraryRewards();
			return (from c in asrahanLibraryRewards.NormalEpics.Concat(asrahanLibraryRewards.Fusion()).Concat(asrahanLibraryRewards.Fusion(8))
				select new long[2] { c.Item, c.Weight }).ToArray();
		}
		PvfOrdinaryRewards.Data tables = ordinary.Value.Tables;
		PvfDungeonDrops pvfDungeonDrops = (((object)tables.DungeonDrops == null) ? null : new PvfDungeonDrops(tables.DungeonDrops));
		if ((object)pvfDungeonDrops?.Find(dungeon, difficulty) != null)
		{
			return pvfDungeonDrops.Pool(dungeon, difficulty, monster, equipment: true);
		}
		QuestAdventureProfile questAdventureProfile = (adventures?.Ordinary.Concat(adventures.Quests) ?? Array.Empty<QuestAdventureProfile>()).FirstOrDefault((QuestAdventureProfile p) => p.Id == dungeon);
		if ((object)questAdventureProfile == null && !content.GetTayberrs().Variants.ContainsKey((int)dungeon) && !IsRuby(dungeon))
		{
			return Array.Empty<long[]>();
		}
		byte level = questAdventureProfile?.BasisLevel ?? checked((byte)DungeonBasis(content, (int)dungeon));
		return Enumerable.Range(0, 9).SelectMany((int r) => ordinary.Value.EquipmentWeights(level, r)).ToArray();
	}

	private Scope ValidateDungeon(int dungeon, int? difficulty)
	{
		if (!content.Documents.Index("dungeon").ContainsKey(dungeon))
		{
			throw new ArgumentException($"当前PVF没有副本 {dungeon}。");
		}
		Scope scope = Scopes.Single((Scope s) => s.Members[0].DungeonId == dungeon);
		if (difficulty.HasValue && !scope.Difficulties.Contains(difficulty.Value))
		{
			throw new ArgumentException($"副本 {dungeon} 没有当前难度 {difficulty.Value}。");
		}
		return scope;
	}

	public void Validate(DropRateState state)
	{
		state.Validate();
		foreach (DungeonDropOverride entry in state.Overrides)
		{
			ValidateDungeon(entry.DungeonId, entry.Difficulty);
		}
		DungeonDropProfile[] profiles = state.Profiles;
		foreach (DungeonDropProfile p in profiles)
		{
			Scope scope = ValidateDungeon(p.DungeonId, p.Difficulty);
			if (p.Custom && !scope.Configurable)
			{
				throw new ArgumentException($"副本 {p.DungeonId} 当前没有已接入的掉落配置路径，请使用原规则。");
			}
			ValidateCapabilities(p, scope);
			if (valley.Value.TryGetValue((uint)p.DungeonId, out Valley value))
			{
				ValidateValley(p, value);
			}
			if (p.Custom && IsRuby((uint)p.DungeonId) && (p.Cards != new DropPercentages() || p.CardEquipmentItems != null))
			{
				throw new ArgumentException("红玉使用账号宝箱及专属材料奖励，不支持普通翻牌配置。");
			}
			int? difficulty;
			foreach (WisdomMaterialRule item in (p.SpecialGroundMaterials ?? Array.Empty<WisdomMaterialRule>()).Concat(p.SpecialClearMaterials ?? Array.Empty<WisdomMaterialRule>()).Concat(p.Arbitrator?.Materials ?? Array.Empty<WisdomMaterialRule>()).Concat(p.Wisdom?.Materials ?? Array.Empty<WisdomMaterialRule>())
				.Concat(p.Cosmo?.Materials ?? Array.Empty<WisdomMaterialRule>()))
			{
				if ((object)content.Items.FindStackable(item.ItemId) == null)
				{
					throw new ArgumentException($"当前PVF没有材料 {item.ItemId}。");
				}
			}
			if ((object)p.Arbitrator != null && p.DungeonId != content.GetArbitrator().Dungeon)
			{
				throw new ArgumentException("仲裁者专属配置与副本不匹配。");
			}
			ArbitratorRewardRates arbitrator = p.Arbitrator;
			if ((object)arbitrator != null && new byte[4] { arbitrator.EnergyType, arbitrator.SafetyTwoType, arbitrator.SafetyThreeType, arbitrator.SafetyFourType }.Any((byte v) => !content.GetArbitrator().Presentation.Values.Contains(v)))
			{
				throw new ArgumentException("表现档位不属于当前115CN PVF。");
			}
			difficulty = p.Difficulty;
			object obj;
			if (difficulty.HasValue)
			{
				int valueOrDefault2 = difficulty.GetValueOrDefault();
				obj = new int[1] { valueOrDefault2 };
			}
			else
			{
				obj = scope.Difficulties;
			}
			int[] array = (int[])obj;
			foreach (int difficulty2 in array)
			{
				PvfDungeonDrops.Data dungeonDrops = ordinary.Value.Tables.DungeonDrops;
				HashSet<long> allowed = (from r in Enumerable.Concat(second: (((object)dungeonDrops != null) ? new PvfDungeonDrops(dungeonDrops).Find((uint)p.DungeonId, (byte)difficulty2) : null)?.Monsters.Keys.AsEnumerable() ?? Array.Empty<uint>(), first: new uint[1]).SelectMany((uint monster) => Equipment((uint)p.DungeonId, (byte)difficulty2, monster))
					select r[0]).ToHashSet();
				Dictionary<int, decimal>? groundEquipmentItems = p.GroundEquipmentItems;
				if (groundEquipmentItems != null && groundEquipmentItems.Keys.Any((int id) => !allowed.Contains(id)))
				{
					throw new ArgumentException($"副本 {p.DungeonId}/{difficulty2} 的装备覆盖超出当前PVF有效池。");
				}
				HashSet<long> cardAllowed = (from r in CardEquipment((uint)p.DungeonId, (byte)difficulty2)
					select r[0]).ToHashSet();
				Dictionary<int, decimal>? cardEquipmentItems = p.CardEquipmentItems;
				if (cardEquipmentItems != null && cardEquipmentItems.Keys.Any((int id) => !cardAllowed.Contains(id)))
				{
					throw new ArgumentException($"副本 {p.DungeonId}/{difficulty2} 的翻牌覆盖超出当前PVF有效池。");
				}
				if (p.Custom && p.DungeonId == content.GetArbitrator().Dungeon && (p.Arbitrator?.EnergyEquipmentCount ?? 1) > 0 && !Cn115GmDropRules.ItemPool(Equipment((uint)p.DungeonId, (byte)difficulty2), p.GroundEquipmentItems).Any((long[] r) => content.GetArbitratorRewards().Rarities.GetValueOrDefault((uint)r[0]) == 4))
				{
					throw new ArgumentException("能量兑换需要保留至少一件当前PVF史诗；空装备池请同时将兑换数量设为0。");
				}
			}
		}
	}

    // The two Endkeeper routes have separate boss plans. Display deterministic items separately
    // from weighted bonus rolls. Neither item preview marker nor the generic dungeon pool is a grant.
    private object EndkeeperPreview(PreviewRequest request)
    {
        uint dungeon=(uint)request.DungeonId;
        var cost=content.EndkeeperEntry.Find(dungeon)?.RequiredItems.Single()
            ?? throw new InvalidOperationException("缺少最终调律者入场数据。");
        bool seasonal=dungeon==PvfEndkeeperEntryCatalog.EventId;
        var authored=content.EndkeeperEntry.EventReward;
        var boss=seasonal?authored.Boss:abyss.Value.ClearBoss;
        if(request.Monster!=0 && request.Monster!=boss)
            throw new ArgumentException("请选择此版本的通关首领或留空。",nameof(request));
        var guaranteed=seasonal?new PvfAbyssRewards.Candidate(checked((int)authored.Item),1,authored.Count):abyss.Value.Guaranteed;
        if(guaranteed.Item<=0 || guaranteed.Quantity==0)throw new InvalidOperationException("首领基础奖励无效。");
        var plan=new { itemId=guaranteed.Item, count=guaranteed.Quantity };
        return new
        {
            dungeonId=dungeon, difficulty=request.Difficulty, variant=seasonal?"event":"normal", dedicated=true,
            boss, entryMaterial=cost.ItemId, defaultCost=cost.DefaultCount, groundDisabled=false,
            guaranteed=request.IncludeItems?plan:null, group=seasonal?(int?)authored.Group:null,
            source=seasonal?"[SERVER_POLICY] 活动首领基础组，按主包活动倍率投放；不代表官方概率。":"普通首领基础奖励。随机奖励和追加装备另行判定，不计入保底。",
            specialSource="仅列本次首领的确定掉落，不包含额外随机池、翻牌或手动配置。"
        };
    }

	public object Preview(PreviewRequest request)
	{
		if (request.Scope == "hell" && request.DungeonId == 0)
		{
			long[][] rows = abyss.Value.EquipmentPool;
			decimal total = ((IEnumerable<long[]>)rows).Sum((Func<long[], decimal>)((long[] r) => r[1]));
			return new
			{
				percentages = (from r in Enumerable.Range(0, 9)
					select (!(total == 0m)) ? (rows.Where(delegate(long[] i)
					{
						PvfContentRecord? pvfContentRecord = content.Items.FindEquipment((uint)i[0]);
						return (object)pvfContentRecord != null && pvfContentRecord.Sections.GetProperty("[rarity]")[0][0].GetInt32() == r;
					}).Sum((Func<long[], decimal>)((long[] i) => i[1])) * 100m / total) : 0m).ToArray(),
				source = "当前115CN深渊的PVF追加装备池；配置在原生追加槽命中后生效，基础奖励和誓约进度保持当前版本规则。自定义数值为非官方本地规则。",
				dungeonId = abyss.Value.Dungeon
			};
		}
		bool flag = request.Scope != $"dungeon:{request.DungeonId}";
		if (!flag)
		{
			int difficulty = request.Difficulty;
			bool flag2 = ((difficulty < 0 || difficulty > 4) ? true : false);
			flag = flag2;
		}
		if (flag || !content.Documents.Index("dungeon").ContainsKey(request.DungeonId))
		{
			throw new ArgumentException("副本、难度或配置组无效。");
		}
		uint dungeonId = (uint)request.DungeonId;
		byte difficulty2 = (byte)request.Difficulty;
		Scope scope = Scopes.Single((Scope s) => s.Members[0].DungeonId == request.DungeonId);
		if (!scope.Difficulties.Contains(request.Difficulty))
		{
			throw new ArgumentException("The requested difficulty is not available for this current-PVF dungeon.", nameof(request));
		}
		if (!scope.Configurable)
		{
			return UnavailablePreview();
		}
        if(dungeonId is PvfEndkeeperEntryCatalog.NormalId or PvfEndkeeperEntryCatalog.EventId)
            return EndkeeperPreview(request);
		QuestAdventureProfile questAdventureProfile = Tournament(dungeonId, difficulty2);
		if ((object)questAdventureProfile != null)
		{
			return TournamentPreview(questAdventureProfile, request);
		}
		if (valley.Value.TryGetValue(dungeonId, out Valley value))
		{
			return ValleyPreview(value, request);
		}
		if (dungeonId == content.GetAsrahanLibrary().Dungeon)
		{
			return LibraryPreview(request);
		}
		if (dungeonId == content.GetWisdom().Dungeon)
		{
			return WisdomPreview(request);
		}
		if (content.GetWatcher().Variants.TryGetValue((int)dungeonId, out PvfWatcherCatalog.Variant value2) && value2.Paid)
		{
			return WatcherPreview(value2, request);
		}
		if (dedicated.Value.TryGetValue(dungeonId, out Dedicated value3))
		{
			return DedicatedPreview(value3, request);
		}
		if (content.IsRaidGroundDisabled(dungeonId))
		{
			return UnavailablePreview();
		}
		PvfOrdinaryRewards.Data data = ordinary.Value.Tables;
		PvfDungeonDrops.Data dungeonDrops = data.DungeonDrops;
		PvfDungeonDrops.Profile profile = (((object)dungeonDrops != null) ? new PvfDungeonDrops(dungeonDrops).Find(dungeonId, difficulty2) : null);
		if (request.Monster != 0 && ((object)profile == null || !profile.Monsters.ContainsKey(request.Monster)))
		{
			throw new ArgumentException("当前副本不存在此怪物的专用掉落池。");
		}
		long[][] array = Equipment(dungeonId, difficulty2, request.Monster);
		var equipment = (from r in array
			where r[0] > 0 && r[1] > 0
			group r by r[0] into g
			select new
			{
				Item = (uint)g.Key,
				Weight = ((IEnumerable<long[]>)g).Sum((Func<long[], decimal>)((long[] r) => r[1]))
			}).ToArray();
		decimal sum = equipment.Sum(r => r.Weight);
		decimal[] array2 = (from r in Enumerable.Range(0, 9)
			select (!(sum == 0m)) ? (equipment.Where(i => Rarity(i.Item) == r).Sum(i => i.Weight) * 100m / sum) : 0m).ToArray();
		QuestAdventureProfile questAdventureProfile2 = Adventure(dungeonId, difficulty2);
		PvfTayberrsCatalog.Variant valueOrDefault = content.GetTayberrs().Variants.GetValueOrDefault((int)dungeonId);
		bool flag3 = IsRuby(dungeonId);
		int basis = ((int?)questAdventureProfile2?.BasisLevel) ?? (((object)valueOrDefault == null && !flag3) ? 1 : DungeonBasis(content, (int)dungeonId));
		int[] rate = data.Rates.SingleOrDefault((int[] r) => basis >= r[0] && basis <= r[1]);
		bool flag4 = dungeonId == content.GetArbitrator().Dungeon;
		bool flag5 = !flag4 && dungeonId != abyss.Value.Dungeon && (object)profile == null;
		if (flag5)
		{
			array2 = NativeQualities(data.Rarity[0]);
		}
		bool flag6 = !flag3 && !flag4 && ((object)valueOrDefault != null || ((object)questAdventureProfile2 != null && !questAdventureProfile2.DisableCardReward && !questAdventureProfile2.IsWeiyang));
		long[][] cardPool = (long[][])(((object)valueOrDefault != null) ? CardEquipment(dungeonId, difficulty2) : (flag6 ? ((Array)cards.Value.Candidates(questAdventureProfile2, paid: false)) : ((Array)Array.Empty<long[]>())));
		int[][] paidDedicated = (int[][])(((object)valueOrDefault != null) ? ((Array)content.GetTayberrs().PaidItems.Select((PvfTayberrsCatalog.ItemRow r) => new int[3] { r.Item, r.Weight, r.Count }).ToArray()) : ((Array)(flag6 ? cards.Value.Dedicated(questAdventureProfile2, paid: true) : null)));
		long[][] array3 = (long[][])(((object)valueOrDefault != null) ? Array.Empty<long[]>() : (flag6 ? ((Array)cards.Value.Candidates(questAdventureProfile2, paid: true)) : ((Array)Array.Empty<long[]>())));
		decimal cardSum = ((IEnumerable<long[]>)cardPool).Sum((Func<long[], decimal>)((long[] r) => r[1]));
		decimal[] array4 = (from r in Enumerable.Range(0, 9)
			select (!(cardSum == 0m)) ? (cardPool.Where((long[] i) => Rarity((uint)i[0]) == r).Sum((Func<long[], decimal>)((long[] i) => i[1])) * 100m / cardSum) : 0m).ToArray();
		if ((flag5 & flag6) && (object)valueOrDefault == null)
		{
			array4 = NativeQualities(cards.Value.Tables.Rarity);
		}
		decimal paidSum = paidDedicated?.Sum((Func<int[], decimal>)((int[] r) => r[1])) ?? ((IEnumerable<long[]>)array3).Sum((Func<long[], decimal>)((long[] r) => r[1]));
		decimal[] array5 = ((paidDedicated == null) ? array4 : (from r in Enumerable.Range(0, 9)
			select (!(paidSum == 0m)) ? (paidDedicated.Where((int[] i) => Rarity((uint)i[0]) == r).Sum((Func<int[], decimal>)((int[] i) => i[1])) * 100m / paidSum) : 0m).ToArray());
		List<object> groups = new List<object>();
		if (request.IncludeItems)
		{
			AddGroup("地面装备", "ground", array, array2, flag5);
			if (request.Monster == 0 && (object)profile != null)
			{
				foreach (uint item in profile.Monsters.Keys.Order())
				{
					AddGroup($"怪物 {item} 地面装备", "ground", Equipment(dungeonId, difficulty2, item), array2, staged: false);
				}
			}
			if (cardPool.Length != 0)
			{
				AddGroup("免费翻牌装备", "cards", cardPool, array4, flag5 && (object)valueOrDefault == null, valueOrDefault?.Equipment.Select((PvfTayberrsCatalog.ItemRow r) => new int[3] { r.Item, r.Weight, r.Count }).ToArray());
			}
			if (paidDedicated != null)
			{
				AddGroup("付费翻牌专属奖励", ((object)valueOrDefault == null) ? "cards" : null, paidDedicated.Select((int[] r) => new long[2]
				{
					r[0],
					r[1]
				}).ToArray(), array5, staged: false, paidDedicated);
			}
			else if (array3.Length != 0)
			{
				AddGroup("付费翻牌装备", "cards", array3, array5, flag5);
			}
			if ((object)valueOrDefault != null)
			{
				AddTayberrsPreview(valueOrDefault, groups);
			}
			if (flag3)
			{
				AddRubyPreview(dungeonId, groups);
			}
		}
		return new
		{
			percentages = array2,
			cardPercentages = array4,
			paidCardPercentages = array5,
			monsters = (profile?.Monsters.Keys.Order().ToArray() ?? Array.Empty<uint>()),
			source = "当前115CN PVF；自定义数值为本地测试规则，非官方概率",
			basisLevel = basis,
			groundTriggers = Enumerable.Range(0, 4).Select(delegate(int rank)
			{
				double equipment2;
				if (rate != null)
				{
					double num = (double)rate[4] * data.TypeBonus[2][rank];
					double[][]? difficultyBonus = data.DifficultyBonus;
					equipment2 = Math.Clamp(num * ((difficultyBonus != null) ? difficultyBonus[2][difficulty2] : 1.0), 0.0, 10000.0) / 100.0;
				}
				else
				{
					equipment2 = 0.0;
				}
				double material;
				if (rate != null)
				{
					double num2 = (double)rate[3] * data.TypeBonus[1][rank];
					double[][]? difficultyBonus2 = data.DifficultyBonus;
					material = Math.Clamp(num2 * ((difficultyBonus2 != null) ? difficultyBonus2[1][difficulty2] : 1.0), 0.0, 10000.0) / 100.0;
				}
				else
				{
					material = 0.0;
				}
				return new
				{
					monsterType = rank,
					equipment = equipment2,
					material = material
				};
			}),
			freeCardTrigger = (((object)valueOrDefault != null) ? ((decimal)valueOrDefault.EquipmentChance / 10000m) : (((object)questAdventureProfile2 == null) ? 0m : cards.Value.NativeTrigger(questAdventureProfile2, questAdventureProfile2.Rooms.Length, paid: false))),
			paidCardTrigger = (((object)valueOrDefault != null) ? ((decimal)content.GetTayberrs().PaidProfiles.Single((PvfTayberrsCatalog.PaidProfile p) => basis >= p.MinimumLevel && basis <= p.MaximumLevel).Chance / 100m) : (((object)questAdventureProfile2 == null) ? 0m : cards.Value.NativeTrigger(questAdventureProfile2, questAdventureProfile2.Rooms.Length, paid: true))),
			cardsDisabled = !flag6,
			groundDisabled = false,
			groundTriggerDisabled = flag4,
			clearMaterialsDisabled = (!flag6 && !flag3),
			dedicated = flag4,
			specialCards = ((object)valueOrDefault != null),
			specialDefaults = (flag4 ? ArbitratorDefaults() : null),
			presentationTypes = (flag4 ? (from p in Enumerable.Select(content.GetArbitrator().Presentation, (KeyValuePair<string, int> p) => new
				{
					value = p.Value,
					label = p.Key
				})
				orderby p.value
				select p).ToArray() : Array.Empty<object>()),
			specialSource = (flag4 ? "当前PVF仲裁者装备池、材料池、能量和完全均衡；概率为本地规则。" : (flag3 ? "红玉本层及隐藏试炼的自定义结算材料在入场时冻结，通关直接交付，替代该次原生宝箱（包括原本无宝箱的楼层）；层数、隐藏路线、已有账号宝箱、合成和周领取资格保留，满背包使用邮件。自定义规则非官方。" : (((object)valueOrDefault != null) ? "当前PVF泰波尔斯三模式各自配方、独立通关槽与付费专属池。装备触发控制免费独立装备槽和付费触发；品阶、装备名单及结算材料仅作用免费奖励。付费内容不受材料替换影响，实际价格和原生触发依角色等级。" : "当前普通地面奖励池。自定义地面材料只替换首领的非任务材料，保留金币和装备；结算材料只替换免费翻牌材料，付费牌保持独立。"))),
			itemGroups = groups
		};
		void AddGroup(string title, string? channel, long[][] source, decimal[] qualities, bool staged, int[][]? dedicated = null)
		{
			decimal total2 = ((IEnumerable<long[]>)source).Sum((Func<long[], decimal>)((long[] r) => r[1]));
			Dictionary<int, decimal> rarityTotals = (from r in source
				group r by Rarity((uint)r[0])).ToDictionary((IGrouping<int, long[]> g) => g.Key, (IGrouping<int, long[]> g) => ((IEnumerable<long[]>)g).Sum((Func<long[], decimal>)((long[] r) => r[1])));
			groups.Add(new
			{
				title = title,
				note = (staged ? "命中装备类别后的原生概率；先抽品阶再按生成权重抽物品，空品阶不补发。" : "对应PVF奖励池内的概率；外层触发单独计算。"),
				equipmentChannel = channel,
				items = source.Select(delegate(long[] r)
				{
					int itemId = (int)r[0];
					bool equipment2 = Rarity((uint)r[0]) >= 0;
					decimal chancePercent = Chance(r);
					int[][]? array6 = dedicated;
					int countMin = ((array6 == null) ? 1 : array6.First((int[] i) => i[0] == r[0])[2]);
					int[][]? array7 = dedicated;
					return new
					{
						itemId = (uint)itemId,
						equipment = equipment2,
						chancePercent = chancePercent,
						countMin = countMin,
						countMax = ((array7 == null) ? 1 : array7.First((int[] i) => i[0] == r[0])[2]),
						rolls = 1
					};
				})
			});
			decimal Chance(long[] row)
			{
				int num = Rarity((uint)row[0]);
				if (!staged)
				{
					if (!(total2 > 0m))
					{
						return 0m;
					}
					return (decimal)row[1] * 100m / total2;
				}
				if (num < 0 || num >= 9 || !(rarityTotals.GetValueOrDefault(num) > 0m))
				{
					return 0m;
				}
				return qualities[num] * (decimal)row[1] / rarityTotals[num];
			}
		}
		int Rarity(uint item)
		{
			return cards.Value.Rarity(item);
		}
	}

	public static decimal[] NativeQualities(int[] cumulative)
	{
		return (from w in Cn115GmDropRules.RarityWeights(cumulative)
			select (decimal)w / 10000m).ToArray();
	}

	private object LibraryPreview(PreviewRequest request)
	{
		PvfAsrahanLibraryCatalog asrahanLibrary = content.GetAsrahanLibrary();
		PvfAsrahanLibraryRewards pool = content.GetAsrahanLibraryRewards();
		if (request.Difficulty != asrahanLibrary.Difficulty || request.Monster != 0)
		{
			throw new ArgumentException("书库难度或奖励来源无效。");
		}
		List<object> groups = new List<object>();
		if (request.IncludeItems)
		{
			Add("普通史诗", pool.NormalEpics, "ground", LibraryOptions?.EpicPercent);
			Add("非太初融合石", pool.Fusion(), "ground", LibraryOptions?.FusionPercent);
			Add("自然太初融合石", pool.Fusion(8), "ground", LibraryOptions?.PrimevalPercent);
			Add("崭新的记录兑换（独立，不受自然装备开关影响）", pool.Fusion(4), null);
			Add("太初保底（独立，不受自然装备开关影响）", pool.Fusion(8), null);
			PvfBoosterTable.Candidate[] materials = pool.Materials;
			foreach (PvfBoosterTable.Candidate candidate in materials)
			{
				if (pool.Bundles.TryGetValue(candidate.Item, out PvfBoosterTable.Group[] value))
				{
					PvfBoosterTable.Group[] array = value;
					foreach (PvfBoosterTable.Group obj in array)
					{
						Add("额外材料原生礼包", obj.Candidates, null, LibraryOptions?.MaterialPercent);
					}
				}
				else
				{
					Add("额外材料", new PvfBoosterTable.Candidate[1] { candidate }, null, LibraryOptions?.MaterialPercent);
				}
			}
		}
		return new
		{
			percentages = Array.Empty<decimal>(),
			cardPercentages = Array.Empty<decimal>(),
			paidCardPercentages = Array.Empty<decimal>(),
			source = "115CN书库当前PVF奖励池",
			specialSource = "自然装备触发替换本服外层概率，类别比例保持本服配置；品阶与白名单只作用于命中的类别池。材料列表替换自然材料，材料触发再作外层判定。记录兑换和太初保底保持独立。自定义及本服默认概率均非官方。",
			dedicated = true,
			cardsDisabled = true,
			groundDisabled = false,
			clearMaterialsDisabled = true,
			itemGroups = groups,
			libraryDefaults = LibraryOptions,
			libraryRules = new
			{
				rates = asrahanLibrary.GaugeFactors,
				baseValue = asrahanLibrary.BaseGauge,
				threshold = asrahanLibrary.GuideGauge
			}
		};
		void Add(string title, PvfBoosterTable.Candidate[] rows, string? channel, decimal? trigger = null)
		{
			decimal total = ((IEnumerable<PvfBoosterTable.Candidate>)rows).Sum((Func<PvfBoosterTable.Candidate, decimal>)((PvfBoosterTable.Candidate r) => r.Weight));
			groups.Add(new
			{
				title = title,
				equipmentChannel = channel,
				note = "当前PVF池内条件概率；自然类别先按本服配置互斥抽取，保底独立。非官方外层概率：" + (trigger?.ToString() ?? "未配置") + "%",
				items = rows.Select((PvfBoosterTable.Candidate r) => new
				{
					itemId = r.Item,
					equipment = pool.Rarities.ContainsKey(r.Item),
					chancePercent = ((total == 0m) ? 0m : ((decimal)r.Weight * 100m / total)),
					countMin = r.Quantity,
					countMax = r.Quantity,
					rolls = 1
				})
			});
		}
	}

	private bool IsRuby(uint dungeon)
	{
		if ((object)content.GetRubyCurse().FindFloor((int)dungeon) == null)
		{
			return content.GetRubyCurse().HiddenDungeons.ContainsKey((int)dungeon);
		}
		return true;
	}

	private void AddRubyPreview(uint dungeon, List<object> groups)
	{
		PvfRubyCurseCatalog rules = content.GetRubyCurse();
		PvfRubyCurseCatalog.FloorRule floorRule = rules.FindFloor((int)dungeon);
		if ((object)floorRule != null)
		{
			if (rules.BossRewards.TryGetValue(floorRule.Floor, out int[] value))
			{
				Add($"第 {floorRule.Floor} 层宝箱", value);
			}
			return;
		}
		int grade = rules.HiddenDungeons[(int)dungeon].Grade;
		foreach (PvfRubyCurseCatalog.HiddenReward item in rules.HiddenRewards.Where((PvfRubyCurseCatalog.HiddenReward r) => r.Grade == grade))
		{
			for (int num = 0; num < item.Rolls.Length; num++)
			{
				Add($"来源层 {item.FirstFloor}–{item.LastFloor} / 隐藏宝箱 {num + 1}", item.Rolls[num]);
			}
		}
		void Add(string title, int[] weights)
		{
			groups.Add(new
			{
				title = title,
				equipmentChannel = (string)null,
				note = "原生宝箱先进入账号保管，领取后仍为未打开物品；自定义结算材料替换整次宝箱，通关时直接交付。",
				items = (from r in weights.Select((int weight, int index) => new
					{
						itemId = rules.BoxItems[index],
						equipment = false,
						chancePercent = weight,
						countMin = 1,
						countMax = 1,
						rolls = 1
					})
					where r.chancePercent > 0
					select r).ToArray()
			});
		}
	}

	private static Dictionary<uint, Dedicated> BuildDedicated(PvfGameContent content)
	{
		Dictionary<uint, Dedicated> result = new Dictionary<uint, Dedicated>();
		PvfCastleCatalog destroyedCastle = content.GetDestroyedCastle();
		Add(destroyedCastle.Dungeon, destroyedCastle.BasisLevel, destroyedCastle.Difficulties, destroyedCastle.Rewards.Dungeons[destroyedCastle.Dungeon].Roots.Where((PvfDungeonSpecialRewardCatalog.Root r) => r.Subselector == 0));
		PvfSeonDungeon[] array = new PvfSeonDungeon[3]
		{
			content.GetWhiteCloud().Common,
			content.GetSolidaris().Common,
			content.GetNoblesseDusk().Common
		};
		foreach (PvfSeonDungeon pvfSeonDungeon in array)
		{
			Add(pvfSeonDungeon.Dungeon, pvfSeonDungeon.BasisLevel, pvfSeonDungeon.Difficulties, pvfSeonDungeon.Rewards.Dungeons[pvfSeonDungeon.Dungeon].Roots.Where((PvfDungeonSpecialRewardCatalog.Root r) => r.Subselector == 0));
		}
		PvfMeisterCatalog meister = content.GetMeister();
		foreach (PvfMeisterCatalog.Phase phase in meister.Phases)
		{
			int dungeon = phase.Dungeon;
			int basisLevel = phase.BasisLevel;
			int[] difficulties = phase.Difficulties;
			IEnumerable<PvfDungeonSpecialRewardCatalog.Root> roots;
			if (phase.Dungeon != meister.CounterDungeon)
			{
				IEnumerable<PvfDungeonSpecialRewardCatalog.Root> enumerable = Array.Empty<PvfDungeonSpecialRewardCatalog.Root>();
				roots = enumerable;
			}
			else
			{
				roots = meister.Rewards.Dungeons[meister.CounterDungeon].Roots.Where((PvfDungeonSpecialRewardCatalog.Root r) => r.Subselector == 0);
			}
			Add(dungeon, basisLevel, difficulties, roots, $"机械战神结算统一在副本 #{meister.CounterDungeon} 配置，其余阶段只配置当前地面掉落。");
		}
		PvfTotalWarCatalog totalWar = content.GetTotalWar();
		Add(totalWar.Dungeon, totalWar.BasisLevel, new global::_003C_003Ez__ReadOnlySingleElementList<int>(0), totalWar.Rewards.Dungeons[totalWar.Dungeon].Roots.Where((PvfDungeonSpecialRewardCatalog.Root r) => r.Subselector == 1));
		PvfAsrahanPreCatalog asrahanPre = content.GetAsrahanPre();
		Add(asrahanPre.Dungeon, asrahanPre.BasisLevel, asrahanPre.Modes.Select((PvfAsrahanPreCatalog.Mode m) => m.Id), asrahanPre.Rewards.Roots.Where((PvfDungeonSpecialRewardCatalog.Root r) => r.Subselector == 1));
		PvfAsrahanScriptoriumCatalog asrahanScriptorium = content.GetAsrahanScriptorium();
		Add(asrahanScriptorium.Dungeon, asrahanScriptorium.BasisLevel, new global::_003C_003Ez__ReadOnlySingleElementList<int>(asrahanScriptorium.Difficulty), Array.Empty<PvfDungeonSpecialRewardCatalog.Root>(), "记录室逐怪奖励进入本局保管；材料替换对每次可领奖击杀生效，梦境无奖励实体保持不发奖。");
		PvfStormCatalog storm = content.GetStorm();
		foreach (PvfStormCatalog.Variant variant in storm.Variants.Values)
		{
			int dungeon2 = variant.Dungeon;
			int basisLevel2 = variant.BasisLevel;
			global::_003C_003Ez__ReadOnlySingleElementList<int> difficulties2 = new global::_003C_003Ez__ReadOnlySingleElementList<int>(variant.Difficulty);
			IEnumerable<PvfDungeonSpecialRewardCatalog.Root> roots2;
			if (!variant.Weekly || variant.DisableClearReward)
			{
				IEnumerable<PvfDungeonSpecialRewardCatalog.Root> enumerable = Array.Empty<PvfDungeonSpecialRewardCatalog.Root>();
				roots2 = enumerable;
			}
			else
			{
				roots2 = storm.WeeklyRewards.Roots.Where((PvfDungeonSpecialRewardCatalog.Root r) => r.Subselector == 0 && r.Difficulty == variant.Difficulty);
			}
			Add(dungeon2, basisLevel2, difficulties2, roots2);
		}
		foreach (PvfOculusCatalog.Mode value in content.GetOculus().Modes.Values)
		{
			Add(value.Dungeon, value.BasisLevel, new global::_003C_003Ez__ReadOnlySingleElementList<int>(value.Difficulty), content.GetOculus().Rewards.Dungeons[value.Dungeon].Roots.Where((PvfDungeonSpecialRewardCatalog.Root r) => r.Subselector == 0), "特殊与重复奖励各按当前角色资格抽取，普通翻牌金币保持独立。", repeats: true);
		}
		foreach (PvfBlackPurgatoryCatalog.Mode value2 in content.GetBlackPurgatory().Modes.Values)
		{
			Add(value2.Dungeon, DungeonBasis(content, value2.Dungeon), new global::_003C_003Ez__ReadOnlySingleElementList<int>(value2.Difficulty), content.GetBlackPurgatory().Rewards.Dungeons[value2.Dungeon].Roots, "各阶段及特殊/重复奖励分别展示，实际只抽取本次通关阶段与角色有资格的路径。", repeats: true);
		}
		AddTeamRewards(content, result);
		return result;
		void Add(int num2, int basis, IEnumerable<int> source, IEnumerable<PvfDungeonSpecialRewardCatalog.Root> source2, string note = "", bool repeats = false)
		{
			result.Add((uint)num2, new Dedicated(num2, basis, source.Distinct().Order().ToArray(), (from r in source2
				where (r.Kind == 0 || (repeats && r.Kind == 2)) && r.Weight > 0
				select new ClearRecipe(r.Recipe, r.Count, r.Weight, r.Difficulty, $"类别{r.Kind} / 阶段{r.Subselector}", 0L)).ToArray(), note));
		}
	}

	private RewardPreview[] RecipePreview(uint recipe, uint count = 1u)
	{
		return content.GetContentRewardRecipe(recipe).Groups.SelectMany(delegate(PvfContentRewardRecipe.Group group)
		{
			decimal total = ((IEnumerable<PvfContentRewardRecipe.Candidate>)group.Candidates).Sum((Func<PvfContentRewardRecipe.Candidate, decimal>)((PvfContentRewardRecipe.Candidate c) => c.Weight));
			return group.Candidates.Where((PvfContentRewardRecipe.Candidate c) => c.Item > 0 && c.Weight > 0).SelectMany((PvfContentRewardRecipe.Candidate c) => from v in content.GetContentRewardPools().Preview(new PvfContentRewardRecipe.Selection((uint)c.Item, c.Count, @group.Equipment))
				select new RewardPreview(v.Item.Item, (decimal)c.Weight / total * v.Chance, v.Item.Count, checked(count * (uint)@group.Draws * v.Rolls)));
		}).ToArray();
	}

	private long[][] DedicatedCards(Dedicated special, byte difficulty)
	{
		return (from r in special.Roots.Where((ClearRecipe r) => r.Difficulty == difficulty).SelectMany((ClearRecipe r) => RecipePreview(r.Recipe, r.Count))
			where cards.Value.Rarity(r.Item) >= 0
			select new long[2]
			{
				r.Item,
				Math.Max(1L, decimal.ToInt64(decimal.Round(r.Chance * 1000000m)))
			}).ToArray();
	}

	public PvfSpecialGroundDrops? SpecialGround(uint dungeon)
	{
		PvfStormCatalog.Variant value;
		if (content.HasSpecialGroundDrops(dungeon))
		{
			return content.GetSpecialGroundDrops(dungeon, (content.GetStorm().Variants.TryGetValue((int)dungeon, out value) && !value.Weekly) ? "dgn_hell" : "dgn_normal");
		}
		return null;
	}

	private long[][] DedicatedGround(uint dungeon)
	{
		PvfSpecialGroundDrops pvfSpecialGroundDrops = SpecialGround(dungeon);
		if (pvfSpecialGroundDrops != null)
		{
			return (from r in pvfSpecialGroundDrops.Groups.Values.SelectMany((PvfSpecialGroundDrops.Group g) => g.Candidates.Where((PvfSpecialGroundDrops.Candidate c) => c.Item != 0).SelectMany((PvfSpecialGroundDrops.Candidate c) => (!g.Equipment && content.IsContentGroundRecipe(c.Item)) ? (from r in RecipePreview(c.Item)
					select new long[2]
					{
						r.Item,
						Math.Max(1L, decimal.ToInt64(decimal.Round((decimal)c.Weight * r.Chance)))
					}) : new long[1][] { new long[2] { c.Item, c.Weight } }))
				where cards.Value.Rarity((uint)r[0]) >= 0
				select r).ToArray();
		}
		return Array.Empty<long[]>();
	}

	private object DedicatedPreview(Dedicated special, PreviewRequest request)
	{
		if (!special.Difficulties.Contains(request.Difficulty) || request.Monster != 0)
		{
			throw new ArgumentException("当前专属奖励难度或来源无效。");
		}
		bool flag = content.HasSpecialGroundDrops((uint)special.Dungeon);
		ClearRecipe[] array = special.Roots.Where((ClearRecipe r) => r.Difficulty == request.Difficulty).ToArray();
		List<object> groups = new List<object>();
		PvfSpecialGroundDrops drops;
		if (request.IncludeItems)
		{
			ClearRecipe[] array2 = array;
			foreach (ClearRecipe root in array2)
			{
				decimal rootTotal = ((root.Denominator > 0) ? ((decimal)root.Denominator) : array.Where((ClearRecipe r) => r.Context == root.Context).Sum((Func<ClearRecipe, decimal>)((ClearRecipe r) => r.Weight)));
				Add($"{root.Context} / 配方 {root.Recipe}", "cards", from r in RecipePreview(root.Recipe, root.Count)
					select r with
					{
						Chance = r.Chance * (decimal)root.Weight / rootTotal
					});
			}
			if (flag)
			{
				drops = SpecialGround((uint)special.Dungeon);
				foreach (PvfSpecialGroundDrops.Slot slot in drops.Slots)
				{
					if (slot.SpecialKey != 0)
					{
						PvfSpecialGroundDrops.Special[] array3 = drops.Specials[slot.SpecialKey];
						foreach (PvfSpecialGroundDrops.Special special2 in array3)
						{
							GroundGroup(special2.Group, special2.Rate, special2.Count, $"{slot.Monster} / 怪物 {special2.Monster}", slot.WeaponRate);
						}
					}
					else if (slot.Type == "special")
					{
						foreach (KeyValuePair<uint, int> monsterGroup in drops.MonsterGroups)
						{
							GroundGroup(monsterGroup.Value, slot.Rates[request.Difficulty], 1, $"{slot.Monster} / 怪物 {monsterGroup.Key}", null);
						}
					}
					else
					{
						GroundGroup(slot.Group, slot.Rates[request.Difficulty], 1, slot.Monster, slot.WeaponRate);
					}
				}
			}
		}
		return new
		{
			percentages = Array.Empty<decimal>(),
			cardPercentages = Array.Empty<decimal>(),
			paidCardPercentages = Array.Empty<decimal>(),
			source = "当前115CN逐怪掉落槽及结算配方",
			specialSource = "装备和材料在当前原生槽内抽取，保留数量及成长信息。配置只影响后续首次冻结的奖励。" + special.Note,
			specialCards = (array.Length != 0),
			cardsDisabled = (array.Length == 0),
			groundDisabled = !flag,
			clearMaterialsDisabled = (array.Length == 0),
			basisLevel = special.Basis,
			itemGroups = groups,
			clearRecipes = array.Select((ClearRecipe r) => new { r.Recipe, r.Count, r.Weight })
		};
		void Add(string title, string channel, IEnumerable<RewardPreview> rows)
		{
			groups.Add(new
			{
				title = title,
				equipmentChannel = channel,
				note = "当前PVF该路径概率；重复槽独立抽取，权重不跨路径相加。",
				items = rows.Select((RewardPreview r) => new
				{
					itemId = r.Item,
					equipment = (cards.Value.Rarity(r.Item) >= 0),
					chancePercent = r.Chance * 100m,
					countMin = r.Count,
					countMax = r.Count,
					rolls = r.Rolls
				}).ToArray()
			});
		}
		void GroundGroup(int group, int rate, int count, string title, int? weaponRate)
		{
			if (!drops.Groups.TryGetValue(group, out PvfSpecialGroundDrops.Group value))
			{
				return;
			}
			foreach (PvfSpecialGroundDrops.Candidate row in value.Candidates.Where((PvfSpecialGroundDrops.Candidate c) => c.Item != 0 && c.Weight > 0))
			{
				IEnumerable<PvfSpecialGroundDrops.Candidate> source;
				if (!value.Equipment || !weaponRate.HasValue)
				{
					IEnumerable<PvfSpecialGroundDrops.Candidate> candidates = value.Candidates;
					source = candidates;
				}
				else
				{
					source = value.Candidates.Where((PvfSpecialGroundDrops.Candidate c) => c.Weapon == row.Weapon);
				}
				decimal num2 = source.Sum((Func<PvfSpecialGroundDrops.Candidate, decimal>)((PvfSpecialGroundDrops.Candidate c) => c.Weight));
				decimal obj;
				if (value.Equipment && weaponRate.HasValue)
				{
					int valueOrDefault = weaponRate.GetValueOrDefault();
					obj = (decimal)(row.Weapon ? valueOrDefault : (drops.Basis - valueOrDefault)) / (decimal)drops.Basis;
				}
				else
				{
					obj = 1m;
				}
				decimal num3 = obj;
				decimal chance = (decimal)rate / (decimal)drops.Basis * num3 * (decimal)row.Weight / num2;
				RewardPreview[] source2 = checked((!value.Equipment && content.IsContentGroundRecipe(row.Item)) ? RecipePreview(row.Item, (uint)count) : new RewardPreview[1]
				{
					new RewardPreview(row.Item, 1m, (uint)count, 1u)
				});
				Add(title + $" / 组 {group}", "ground", source2.Select((RewardPreview r) => r with
				{
					Chance = r.Chance * chance
				}));
			}
		}
	}

	private void AddTayberrsPreview(PvfTayberrsCatalog.Variant variant, List<object> groups)
	{
		decimal total = ((IEnumerable<PvfTayberrsCatalog.ItemRow>)variant.Cards).Sum((Func<PvfTayberrsCatalog.ItemRow, decimal>)((PvfTayberrsCatalog.ItemRow r) => r.Weight));
		PvfTayberrsCatalog.ItemRow[] array = variant.Cards;
		foreach (PvfTayberrsCatalog.ItemRow root in array)
		{
			Add($"泰波尔斯材料配方 {root.Item}", from r in RecipePreview((uint)root.Item, (uint)root.Count)
				select r with
				{
					Chance = r.Chance * (decimal)root.Weight / total
				});
		}
		Add("独立通关槽", variant.Independent.Select((PvfTayberrsCatalog.ItemRow r) => new RewardPreview((uint)r.Item, (decimal)r.Weight / 1000000m, (uint)r.Count, 1u)));
		void Add(string title, IEnumerable<RewardPreview> items)
		{
			groups.Add(new
			{
				title = title,
				equipmentChannel = (string)null,
				note = "原生免费通关奖励，各独立槽分开判定，实体奖励箱保持未打开。",
				items = items.Select((RewardPreview r) => new
				{
					itemId = r.Item,
					equipment = (cards.Value.Rarity(r.Item) >= 0),
					chancePercent = r.Chance * 100m,
					countMin = r.Count,
					countMax = r.Count,
					rolls = r.Rolls
				}).ToArray()
			});
		}
	}

	private static IReadOnlyList<PvfToken> DungeonTokens(PvfGameContent content, int dungeon)
	{
		return content.Source.Read(content.Documents.Resolve("dungeon", content.Documents.Index("dungeon")[dungeon]));
	}

	private static int DungeonBasis(PvfGameContent content, int dungeon)
	{
		(PvfToken[] Header, PvfToken[] Block) tuple = PvfAdventureBuilder.LegacyBlock(DungeonTokens(content, dungeon).ToArray(), 0);
		var (tokens, _) = tuple;
		return PvfSpecialFields.OptionalInteger(tuple.Block, "basis level") ?? PvfSpecialFields.OptionalInteger(tokens, "basis level") ?? 1;
	}

	public static byte ConfigurationDifficulty(PvfGameContent content, uint dungeon)
	{
		(PvfToken[] Header, PvfToken[] Block) tuple = PvfAdventureBuilder.LegacyBlock(DungeonTokens(content, (int)dungeon).ToArray(), 0);
		var (tokens, _) = tuple;
		return checked((byte)(PvfSpecialFields.OptionalInteger(tuple.Block, "designate dungeon difficulty") ?? PvfSpecialFields.OptionalInteger(tokens, "designate dungeon difficulty").GetValueOrDefault()));
	}

	private static int DungeonDifficulty(PvfGameContent content, int dungeon)
	{
		return ConfigurationDifficulty(content, (uint)dungeon);
	}

	private static void AddTeamRewards(PvfGameContent content, Dictionary<uint, Dedicated> result)
	{
		foreach (PvfLegionCatalog.Definition item in content.GetPvfLegions().Definitions.Values.Where((PvfLegionCatalog.Definition r) => r.Stages.Length != 0 && r.Operations.Count > 0))
		{
			PvfLegionCatalog.Stage[] stages = item.Stages;
			foreach (PvfLegionCatalog.Stage stage in stages)
			{
				int difficulty = DungeonDifficulty(content, stage.Dungeon);
				long denominator = PvfSpecialFields.Integer(item.SourceTokens, "total probability rate");
				IEnumerable<ClearRecipe> rows = item.Rewards.SelectMany<KeyValuePair<string, PvfLegionCatalog.Reward[]>, ClearRecipe>((KeyValuePair<string, PvfLegionCatalog.Reward[]> party) => from r in party.Value
					where r.Kind == "basic"
					select new ClearRecipe((uint)r.Recipe, (uint)r.Count, r.Weight, difficulty, party.Key + "/" + r.Difficulty + "/基础", denominator)).Concat(from r in item.DisconnectRewards
					where r.Kind == "basic"
					select new ClearRecipe((uint)r.Recipe, (uint)r.Count, r.Weight, difficulty, "断线/" + r.Difficulty + "/基础", denominator)).Concat(item.Operations.Values.SelectMany((PvfLegionCatalog.Operation operation) => operation.Rewards.Select((PvfLegionCatalog.CardReward r) => new ClearRecipe((uint)r.Recipe, (uint)r.Count, r.Weight, difficulty, $"作战{operation.Id}/{r.Difficulty}/成功", denominator)).Concat(operation.DisconnectRewards.Select((PvfLegionCatalog.CardReward r) => new ClearRecipe((uint)r.Recipe, (uint)r.Count, r.Weight, difficulty, $"作战{operation.Id}/{r.Difficulty}/断线", denominator)))));
				Add(stage.Dungeon, rows, "军团基础与作战奖励仅在当前队伍/作战/通关条件成立时抽取；空奖励概率保留。难度字段为当前DGN指定档位，作战等级共用本场景配置。");
			}
		}
		PvfRaidKind[] values = Enum.GetValues<PvfRaidKind>();
		foreach (PvfRaidKind kind in values)
		{
			PvfRaidCatalog raid = content.GetPvfRaid(kind);
			RaidRules.Variant[] variants = raid.Variants;
			foreach (RaidRules.Variant mode in variants)
			{
				RaidRules.Phase[] phases = mode.Phases;
				foreach (RaidRules.Phase phase in phases)
				{
					uint num4 = Cn115LegacyRaidAwards.ConfigurationDungeon(raid, mode.Mode, phase.Index);
					foreach (RaidRules.Dungeon item2 in phase.Dungeons.Where((RaidRules.Dungeon d) => raid.SelectableDungeon(mode.Mode, d.Id)))
					{
						int difficulty2 = DungeonDifficulty(content, item2.Id);
						IEnumerable<ClearRecipe> enumerable2;
						if (item2.Id != num4 || (raid.IsPrey && phase.Index == 0))
						{
							IEnumerable<ClearRecipe> enumerable = Array.Empty<ClearRecipe>();
							enumerable2 = enumerable;
						}
						else
						{
							enumerable2 = from r in phase.Rewards.Where(delegate(RaidRules.Reward r)
								{
									string kind2 = r.Kind;
									return (kind2 == "party_card" || kind2 == "squad_item") ? true : false;
								})
								select new ClearRecipe((uint)r.Recipe, 1u, r.Weight, difficulty2, $"{mode.Mode}/阶段{phase.Index + 1}/{r.Kind}/条件{r.Index}", 0L);
						}
						IEnumerable<ClearRecipe> rows2 = enumerable2;
						Add(item2.Id, rows2, $"{mode.Mode}第{phase.Index + 1}阶段结算统一在副本 #{num4} 配置；最低通关数、竞拍与战利品购买资格保持独立。");
					}
				}
			}
		}
		PvfModernRaidCatalog.Entry entry = content.GetPvfModernRaids()[8];
		int finaleDungeon = entry.BakalEncounters.Palace.FinaleDungeon;
		int finalDifficulty = 0;
		PvfRaidRewardsCatalog table = content.GetPvfRaidRewards();
		foreach (int item3 in (from d in entry.Phases.Concat(entry.HardPhases).SelectMany((PvfModernRaidCatalog.Phase p) => p.Dungeons)
			select d.Index).Distinct())
		{
			IEnumerable<ClearRecipe> rows3;
			if (item3 == finaleDungeon)
			{
				rows3 = new string[2] { "normal", "hard" }.SelectMany((string text) => from r in table.ModernPhase(8, text, 0).Where(delegate(RaidRules.Reward r)
					{
						string kind2 = r.Kind;
						return (kind2 == "party_card" || kind2 == "squad_item") ? true : false;
					})
					select new ClearRecipe((uint)r.Recipe, 1u, r.Weight, finalDifficulty, "巴卡尔/" + text + "/" + r.Kind, 0L));
			}
			else
			{
				IEnumerable<ClearRecipe> enumerable = Array.Empty<ClearRecipe>();
				rows3 = enumerable;
			}
			Add(item3, rows3, $"巴卡尔全团最终结算统一在副本 #{finaleDungeon} 配置；竞拍独立，材料替换不增加通关资格。", finalDifficulty);
		}
		void Add(int dungeon, IEnumerable<ClearRecipe> source, string note, int? difficultyOverride = null)
		{
			int num5 = difficultyOverride ?? DungeonDifficulty(content, dungeon);
			ClearRecipe[] array = source.Where((ClearRecipe r) => r.Weight > 0 && r.Count != 0).ToArray();
			if (result.TryGetValue((uint)dungeon, out Dedicated value))
			{
				result[(uint)dungeon] = value with
				{
					Roots = value.Roots.Concat(array).Distinct().ToArray(),
					Note = value.Note + note
				};
			}
			else
			{
				result.Add((uint)dungeon, new Dedicated(dungeon, DungeonBasis(content, dungeon), new int[1] { num5 }, array, note));
			}
		}
	}

	private QuestAdventureProfile? Tournament(uint dungeon, int difficulty)
	{
		return adventures?.Quests.FirstOrDefault((QuestAdventureProfile p) => p.Id == dungeon && (object)p.Tournament != null && p.EntryDifficulties.Contains((byte)difficulty));
	}

	private static object TournamentPreview(QuestAdventureProfile profile, PreviewRequest request)
	{
		if (request.Monster != 0)
		{
			throw new ArgumentException("武斗大会没有逐怪专属奖励池。");
		}
		QuestTournament tournament = profile.Tournament;
		decimal total = ((IEnumerable<TournamentItem>)tournament.Rewards).Sum((Func<TournamentItem, decimal>)((TournamentItem r) => r.Weight));
		return new
		{
			percentages = Array.Empty<decimal>(),
			cardPercentages = Array.Empty<decimal>(),
			paidCardPercentages = Array.Empty<decimal>(),
			dedicated = true,
			specialCards = false,
			clearEquipmentConfigurable = false,
			cardsDisabled = true,
			groundDisabled = true,
			clearMaterialsDisabled = false,
			basisLevel = profile.BasisLevel,
			source = "当前115CN任务武斗大会PVF材料牌",
			specialSource = "自定义材料在入场时冻结，每张材料牌最多一种材料；空表生成空牌。金币牌、四轮比赛、任务进度和手动选牌保持原规则。自定义概率为非官方本地规则。",
			itemGroups = ((!request.IncludeItems) ? Array.Empty<object>() : new[]
			{
				new
				{
					title = "材料牌候选（两张任选一张）",
					equipmentChannel = (string)null,
					note = "每张牌独立抽取；概率为当前PVF权重，金币牌独立。",
					items = (from r in tournament.Rewards
						group r by (Item: r.Item, Count: r.Count) into g
						select new
						{
							itemId = g.Key.Item,
							equipment = false,
							chancePercent = ((IEnumerable<TournamentItem>)g).Sum((Func<TournamentItem, decimal>)((TournamentItem r) => r.Weight)) * 100m / total,
							countMin = g.Key.Count,
							countMax = g.Key.Count,
							rolls = 1
						}).ToArray()
				}
			})
		};
	}

	private void ValidateCapabilities(DungeonDropProfile profile, Scope scope)
	{
		if (!profile.Custom)
		{
			return;
		}
		uint dungeonId = (uint)profile.DungeonId;
		bool flag = !content.IsRaidGroundDisabled(dungeonId);
		bool flag2 = true;
		bool flag3 = true;
		Dedicated special;
		PvfWatcherCatalog.Variant value;
		if (scope.Special == "tournament")
		{
			flag = (flag2 = false);
			WisdomMaterialRule[]? specialClearMaterials = profile.SpecialClearMaterials;
			if (specialClearMaterials != null && specialClearMaterials.Select((WisdomMaterialRule r) => r.ItemId).Distinct().Count() > 1)
			{
				throw new ArgumentException("武斗大会每张材料牌最多一种材料；同种材料可合并数量。");
			}
		}
		else if (dedicated.Value.TryGetValue(dungeonId, out special))
		{
			flag = content.HasSpecialGroundDrops(dungeonId);
			int? difficulty = profile.Difficulty;
			object source;
			if (difficulty.HasValue)
			{
				int valueOrDefault = difficulty.GetValueOrDefault();
				source = new int[1] { valueOrDefault };
			}
			else
			{
				source = scope.Difficulties;
			}
			flag2 = (flag3 = ((IEnumerable<int>)source).All((int d) => special.Roots.Any((ClearRecipe r) => r.Difficulty == d)));
			if (profile.Ground.Card.HasValue || profile.Cards.Card.HasValue)
			{
				throw new ArgumentException("专属奖励没有普通卡片触发通道，请使用装备或材料配置。");
			}
			ValidateLegionCapacity(profile, special);
		}
		else if (dungeonId == content.GetAsrahanLibrary().Dungeon)
		{
			flag2 = (flag3 = false);
		}
		else if (dungeonId == content.GetWisdom().Dungeon || (content.GetWatcher().Variants.TryGetValue(profile.DungeonId, out value) && value.Paid))
		{
			flag2 = (flag3 = false);
			if (profile.Ground != new DropPercentages() || profile.SpecialGroundMaterials != null || (dungeonId != content.GetWisdom().Dungeon && profile.Wisdom?.WishEpicPercent > (decimal?)0m))
			{
				throw new ArgumentException("智慧／裂缝使用专属史诗/神话概率和材料表，不使用普通地面概率；裂缝不支持许愿命中率。");
			}
		}
		else if (dungeonId == content.GetArbitrator().Dungeon)
		{
			flag2 = (flag3 = false);
			if (profile.Ground.Equipment.HasValue || profile.Ground.Material.HasValue || profile.Ground.Card.HasValue || profile.SpecialGroundMaterials != null)
			{
				throw new ArgumentException("仲裁者触发概率和材料使用专属配置，普通地面配置仅支持装备品阶与名单。");
			}
		}
		if (!flag && (profile.Ground != new DropPercentages() || profile.GroundEquipmentItems != null || profile.SpecialGroundMaterials != null))
		{
			throw new ArgumentException("该场景没有专属地面奖励，请在实际奖励场景配置。");
		}
		if ((flag2 || (!(profile.Cards != new DropPercentages()) && profile.CardEquipmentItems == null)) && (flag3 || profile.SpecialClearMaterials == null))
		{
			return;
		}
		throw new ArgumentException("该场景没有结算奖励，请在实际结算场景配置。");
	}

	private void ValidateLegionCapacity(DungeonDropProfile profile, Dedicated special)
	{
		WisdomMaterialRule[] specialClearMaterials = profile.SpecialClearMaterials;
		if (specialClearMaterials == null || !content.GetPvfLegions().Definitions.Values.Any((PvfLegionCatalog.Definition r) => r.Stages.Any((PvfLegionCatalog.Stage s) => s.Dungeon == profile.DungeonId)))
		{
			return;
		}
		decimal? material = profile.Cards.Material;
		int num = ((!((material.GetValueOrDefault() == 0m) & material.HasValue)) ? (from r in specialClearMaterials
			where r.ChancePercent > 0m && r.Rolls > 0
			select r.ItemId).Distinct().Count() : 0);
		PvfContentRewardPools pools = content.GetContentRewardPools();
		foreach (ClearRecipe item in special.Roots.Where((ClearRecipe r) => !profile.Difficulty.HasValue || r.Difficulty == profile.Difficulty))
		{
			long num2 = content.GetContentRewardRecipe(item.Recipe).Groups.Sum((PvfContentRewardRecipe.Group group) => group.Draws * (from c in @group.Candidates
				where c.Item > 0 && c.Weight > 0
				select (from r in pools.Preview(new PvfContentRewardRecipe.Selection((uint)c.Item, c.Count, @group.Equipment))
					where Retained(r.Item.Item)
					select (r.Item.Item != 1) ? ((long)r.Rolls * (long)r.Item.Count) : r.Rolls).DefaultIfEmpty().Max()).DefaultIfEmpty().Max()) * item.Count;
			int num3 = (item.Context.EndsWith("/基础", StringComparison.Ordinal) ? LegionRewardCn115.PlainBaseSlots.Length : 15);
			if (num2 + num > num3)
			{
				throw new ArgumentException($"军团当前奖励视图最多容纳 {num3} 项；本配置最多保留 {num2} 项原生奖励，材料种类超出剩余容量。");
			}
		}
		bool Retained(uint item)
		{
			if (item != 1)
			{
				decimal? equipment = profile.Cards.Equipment;
				if (!((equipment.GetValueOrDefault() == 0m) & equipment.HasValue))
				{
					int num4 = cards.Value.Rarity(item);
					if (num4 >= 0 && (profile.CardEquipmentItems == null || profile.CardEquipmentItems.GetValueOrDefault((int)item) > 0m))
					{
						equipment = profile.Cards.Quality(num4);
						if (equipment.HasValue)
						{
							decimal valueOrDefault = equipment.GetValueOrDefault();
							return valueOrDefault > 0m;
						}
						return Enumerable.Range(0, 9).Sum((int r) => profile.Cards.Quality(r).GetValueOrDefault()) < 100m;
					}
				}
				return false;
			}
			return true;
		}
	}

	private static Dictionary<uint, Valley> BuildValley(PvfGameContent content)
	{
		PvfGraveCatalog grave = content.GetGrave();
		Dictionary<uint, Valley> dictionary = new Dictionary<uint, Valley> { [(uint)grave.Dungeon] = new Valley(grave.Dungeon, grave.BasisLevel, grave.Difficulty, "grave") };
		foreach (PvfGriefCatalog.Floor value in content.GetGrief().Floors.Values)
		{
			dictionary.Add((uint)value.Dungeon, new Valley(value.Dungeon, value.BasisLevel, ConfigurationDifficulty(content, (uint)value.Dungeon), "grief", value.Number));
		}
		foreach (PvfDazzlementCatalog.Variant value2 in content.GetDazzlement().Variants.Values)
		{
			dictionary.Add((uint)value2.Dungeon, new Valley(value2.Dungeon, value2.BasisLevel, ConfigurationDifficulty(content, (uint)value2.Dungeon), "dazzlement"));
		}
		return dictionary;
	}

	private long[][] ValleyEquipment(Valley mode)
	{
		if (!(mode.Kind != "dazzlement"))
		{
			return (from r in content.GetDazzlement().Pools[content.GetDazzlement().Variants[mode.Dungeon].Type].Items
				where content.GetDazzlement().EquipmentRarities.ContainsKey(r.Item)
				select new long[2] { r.Item, r.Weight }).ToArray();
		}
		return Array.Empty<long[]>();
	}

	private object ValleyPreview(Valley mode, PreviewRequest request)
	{
		if (request.Difficulty != mode.Difficulty || request.Monster != 0)
		{
			throw new ArgumentException("当前塔类副本难度或来源无效。");
		}
		List<object> groups = new List<object>();
		if (request.IncludeItems && mode.Kind == "grave")
		{
			PvfGraveCatalog grave = content.GetGrave();
			foreach (KeyValuePair<int, PvfGraveCatalog.Reward[]> item in grave.FloorCoins.OrderBy<KeyValuePair<int, PvfGraveCatalog.Reward[]>, int>((KeyValuePair<int, PvfGraveCatalog.Reward[]> r) => r.Key))
			{
				Add($"第 {item.Key} 层硬币", item.Value.Select((PvfGraveCatalog.Reward r) => (Item: r.Item, Weight: r.Weight, Count: r.Count)), 0m);
			}
			Add("奖励层额外硬币", grave.BonusCoins.Select((PvfGraveCatalog.Reward r) => (Item: r.Item, Weight: r.Weight, Count: r.Count)), 0m);
			Add("奖励层物品条件池", grave.BonusItems.Select((int id) => (id: id, 1, 1)), 0m);
			foreach (KeyValuePair<int, PvfGraveCatalog.Reward[]> item2 in grave.RankCoins.OrderBy<KeyValuePair<int, PvfGraveCatalog.Reward[]>, int>((KeyValuePair<int, PvfGraveCatalog.Reward[]> r) => r.Key))
			{
				Add($"第 {item2.Key} 层里程碑（独立）", item2.Value.Select((PvfGraveCatalog.Reward r) => (Item: r.Item, Weight: r.Weight, Count: r.Count)), 0m);
			}
		}
		else if (request.IncludeItems && mode.Kind == "dazzlement")
		{
			PvfDazzlementCatalog rules = content.GetDazzlement();
			PvfDazzlementCatalog.Pool pool = rules.Pools[rules.Variants[mode.Dungeon].Type];
			Add("基本材料独立槽", rules.MaterialCounts.Select((int[] r) => (Material: rules.Material, r[1], r[0])), 0m);
			Add("本层保管物品", pool.Items.Select((PvfDazzlementCatalog.Reward r) => (Item: r.Item, Weight: r.Weight, Count: r.Count)), 0m, "cards", pool.Count);
		}
		else if (request.IncludeItems)
		{
			PvfGriefCatalog grief = content.GetGrief();
			foreach (IGrouping<int, PvfGriefCatalog.Reward> item3 in from r in grief.Rewards[grief.Floors[mode.Floor].RewardTable]
				group r by r.Slot)
			{
				Add($"第 {mode.Floor} 层 / 奖励槽 {item3.Key}", item3.Select((PvfGriefCatalog.Reward r) => (Item: r.Item, Weight: r.Weight, Count: r.Count)), 10000m);
			}
		}
		string text = ((mode.Kind == "grave") ? "自定义材料替换每层硬币及奖励层物品，最多3种；账号硬币上限与独立里程碑奖励保留。" : ((mode.Kind == "dazzlement") ? "装备配置作用本层保管池；材料替换保留装备，基本材料单独累计，其余进入选择保管。每层保管最多3条、每周21条，保存时校验容量。每日通关与每周层数、可选格数保持原规则。" : "材料替换当前楼层奖励，最多8种；永久爬塔进度和每日通关规则保留。免入场材料适用于失败重试门票。"));
		return new
		{
			percentages = Array.Empty<decimal>(),
			cardPercentages = Array.Empty<decimal>(),
			paidCardPercentages = Array.Empty<decimal>(),
			dedicated = true,
			specialCards = (mode.Kind == "dazzlement"),
			clearEquipmentConfigurable = (mode.Kind == "dazzlement"),
			cardsDisabled = true,
			groundDisabled = true,
			clearMaterialsDisabled = false,
			basisLevel = mode.Basis,
			source = "当前115CN塔类材料奖励",
			specialSource = text + "配置在创建挑战时冻结，改动影响下一次入场。自定义概率为非官方本地规则。",
			itemGroups = groups
		};
		void Add(string title, IEnumerable<(int Item, int Weight, int Count)> rows, decimal denominator, string? channel = null, int rolls = 1)
		{
			(int, int, int)[] source = rows.ToArray();
			if (denominator == 0m)
			{
				denominator = ((IEnumerable<(int, int, int)>)source).Sum((Func<(int, int, int), decimal>)(((int Item, int Weight, int Count) r) => r.Weight));
			}
			groups.Add(new
			{
				title = title,
				equipmentChannel = channel,
				note = "当前PVF路径概率；未命中保持空结果，实体箱不预先打开。",
				items = source.Select(((int Item, int Weight, int Count) r) => new
				{
					itemId = r.Item,
					equipment = (cards.Value.Rarity((uint)r.Item) >= 0),
					chancePercent = (decimal)r.Weight * 100m / denominator,
					countMin = r.Count,
					countMax = r.Count,
					rolls = rolls
				}).ToArray()
			});
		}
	}

	private void ValidateValley(DungeonDropProfile profile, Valley mode)
	{
		if (!profile.Custom)
		{
			return;
		}
		if (profile.Ground != new DropPercentages() || (mode.Kind != "dazzlement" && (profile.Cards != new DropPercentages() || profile.CardEquipmentItems != null)) || profile.GroundEquipmentItems != null || profile.SpecialGroundMaterials != null || (object)profile.Wisdom != null || (object)profile.Cosmo != null || (object)profile.Arbitrator != null || profile.GaebolgSecurityWeights != null)
		{
			throw new ArgumentException("该塔类副本只支持通关材料配置，地面与翻牌设置不适用。");
		}
		if (mode.Kind == "dazzlement")
		{
			if (profile.Cards.Material.HasValue || profile.Cards.Card.HasValue)
			{
				throw new ArgumentException("眩惑材料使用专属材料表，不能配置普通翻牌材料或卡片触发率。");
			}
			Cn115DazzlementGmRewards.Capture(content.GetDazzlement(), mode.Dungeon, profile);
		}
		if (mode.Kind == "grave")
		{
			WisdomMaterialRule[]? specialClearMaterials = profile.SpecialClearMaterials;
			if (specialClearMaterials != null && specialClearMaterials.Select((WisdomMaterialRule r) => r.ItemId).Distinct().Count() > 3)
			{
				throw new ArgumentException("115CN冥灵之塔每层最多展示3种奖励，结算材料最多配置3种。");
			}
		}
	}

	private object WatcherPreview(PvfWatcherCatalog.Variant variant, PreviewRequest request)
	{
		if (request.Difficulty != variant.Difficulty || request.Monster != 0)
		{
			throw new ArgumentException("裂缝副本难度或奖励来源无效。");
		}
		PvfWatcherRewards watcherRewards = content.GetWatcherRewards();
		List<object> groups = new List<object>();
		if (request.IncludeItems)
		{
			Add("首领史诗", watcherRewards.Epic, "ground");
			Add("首领神话", watcherRewards.Pools[2], "ground");
			PvfWatcherCatalog watcher = content.GetWatcher();
			HashSet<int> eligible = (from row in (variant.Dungeon == watcher.BasicDungeon) ? watcher.BasicChances : watcher.RewardChances
				where row.Weight > 0
				select row.Monster).ToHashSet();
			foreach (KeyValuePair<int, int> item in watcherRewards.IntruderGroups.Where((KeyValuePair<int, int> pair) => eligible.Contains(pair.Key)))
			{
				Add($"乱入怪物 {item.Key}（独立）", watcherRewards.Pools[item.Value], null);
			}
		}
		return new
		{
			percentages = Array.Empty<decimal>(),
			cardPercentages = Array.Empty<decimal>(),
			paidCardPercentages = Array.Empty<decimal>(),
			source = "当前115CN裂缝首领及乱入专属池",
			specialSource = "显式自定义时首领史诗/神话与空结果按配置互斥抽取，取代原保证地图的首领保底；乱入奖励、能量扣除和原生怪物材料独立。概率及材料配置在入场付款前冻结，途中更改仅影响下次入场，所有自定义概率均非官方。",
			dedicated = true,
			cardsDisabled = true,
			clearMaterialsDisabled = true,
			groundDisabled = false,
			groundRatesDisabled = true,
			basisLevel = variant.BasisLevel,
			specialDefaults = new WisdomRewardRates((WatcherOptions?.EpicPercent).GetValueOrDefault(), (WatcherOptions?.MythicPercent).GetValueOrDefault())
			{
				WishEpicPercent = 0m
			},
			itemGroups = groups
		};
		void Add(string title, long[][] rows, string? channel)
		{
			decimal total = ((IEnumerable<long[]>)rows).Sum((Func<long[], decimal>)((long[] r) => r[1]));
			groups.Add(new
			{
				title = title,
				equipmentChannel = channel,
				note = "当前PVF池内条件概率，首领外层触发为本地规则，乱入奖励独立。",
				items = rows.Select((long[] r) => new
				{
					itemId = r[0],
					equipment = (cards.Value.Rarity((uint)r[0]) >= 0),
					chancePercent = (decimal)r[1] * 100m / total,
					countMin = 1,
					countMax = 1,
					rolls = 1
				}).ToArray()
			});
		}
	}

	private object WisdomPreview(PreviewRequest request)
	{
		PvfWisdomCatalog wisdom = content.GetWisdom();
		if (!wisdom.Difficulties.Contains((byte)request.Difficulty) || request.Monster != 0)
		{
			throw new ArgumentException("智慧的引导难度或奖励来源无效。");
		}
		List<object> list = new List<object>();
		if (request.IncludeItems)
		{
			(string, long[][])[] array = new(string, long[][])[2]
			{
				("智慧史诗奖励", wisdom.Epic),
				("智慧神话奖励", wisdom.Mythic)
			};
			for (int i = 0; i < array.Length; i++)
			{
				(string, long[][]) tuple = array[i];
				string item = tuple.Item1;
				long[][] item2 = tuple.Item2;
				decimal total = ((IEnumerable<long[]>)item2).Sum((Func<long[], decimal>)((long[] r) => r[1]));
				list.Add(new
				{
					title = item,
					equipmentChannel = "ground",
					note = "当前PVF池内条件概率，外层触发为可编辑的本地规则。",
					items = item2.Select((long[] r) => new
					{
						itemId = r[0],
						equipment = (cards.Value.Rarity((uint)r[0]) >= 0),
						chancePercent = (decimal)r[1] * 100m / total,
						countMin = 1,
						countMax = 1,
						rolls = 1
					}).ToArray()
				});
			}
		}
		return new
		{
			percentages = Array.Empty<decimal>(),
			cardPercentages = Array.Empty<decimal>(),
			paidCardPercentages = Array.Empty<decimal>(),
			source = "当前115CN智慧的引导专属池",
			specialSource = "入场时固定奖励和柱子品级；最终目标击破后落地，材料逐件落地、拾取合堆。途中修改仅影响下一局。外层概率和材料数量为非官方本地规则。",
			dedicated = true,
			cardsDisabled = true,
			clearMaterialsDisabled = true,
			groundDisabled = false,
			groundRatesDisabled = true,
			wishDisabled = false,
			basisLevel = wisdom.BasisLevel,
			specialDefaults = (WisdomOptions ?? new Cn115WisdomOptions()).Rewards,
			itemGroups = list
		};
	}
}
