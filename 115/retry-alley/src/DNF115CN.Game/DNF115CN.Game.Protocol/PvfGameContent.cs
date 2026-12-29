using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfGameContent : IDisposable
{
	internal sealed record ProfessionSource(int Job, string Name, string Path, PvfToken[] Character, IReadOnlyDictionary<int, string> Skills);

	private sealed record Node(string name, object[] values, Node[] children)
	{
		public Node Child(string key)
		{
			return children.Single((Node n) => n.name == key);
		}

		public int Integer(int index = 0)
		{
			return Convert.ToInt32(values[index], CultureInfo.InvariantCulture);
		}
	}

	private readonly ConcurrentDictionary<string, Lazy<JsonElement>> catalogs = new ConcurrentDictionary<string, Lazy<JsonElement>>();

	private readonly Lazy<PvfSubsystemCatalog> subsystems;

	private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		PropertyNameCaseInsensitive = true
	};

	private PvfDiregieCatalog? diregie;

	private PvfDiregieObjectCatalog? diregieHardObjects;

	private PvfDiregieHeroesObjectCatalog? diregieHeroesObjects;

	private readonly ConcurrentDictionary<int, string> dropReferenceIssues = new ConcurrentDictionary<int, string>();

	private static PvfGameContent? current;

	private readonly ConcurrentDictionary<string, object> instances = new ConcurrentDictionary<string, object>();

	private PvfLateLegionCatalog? lateLegions;

	private PvfBleedingMineRewardScriptCatalog? bleedingMineRewardScript;

	private PvfMichaelaCatalog? michaela;

	private PvfNoticeLiveContentEventCatalog? noticeLiveContentEvent;

	private PvfGoldGameEffectCatalog? goldGameEffect;

	private PvfGoldGameEffect02Catalog? goldGameEffect02;

	private PvfDiregieNormalBuffCatalog? diregieNormalBuffs;

	private PvfDiregieMatchBuffCatalog? diregieMatchBuffs;

	private PvfDiregieMatchObjectCatalog? diregieMatchObjects;

	private PvfWorldMinimapWarpPointCatalog? worldMinimapWarpPoints;

	private PvfNewBuffEventUiCatalog? newBuffEventUi;

	private PvfBoosterMultiOpenCatalog? boosterMultiOpen;

	private PvfContentsOpenConditionCatalog? contentsOpenConditions;

	private PvfMichaelaSingleObjectCatalog? michaelaSingleObjects;

	private PvfDelezieSingleObjectCatalog? delezieSingleObjects;

	private PvfDelezieRaidSystemNoticeCatalog? delezieRaidSystemNotices;

	private PvfShieldWarehouseCatalog? shieldWarehouse;

	private PvfAzureMainCatalog? azureMain;

	private PvfAzureMainRewards? azureMainRewards;

	private PvfAsrahanScriptoriumCatalog? asrahanScriptorium;

	private PvfAsrahanLibraryRewards? asrahanScriptoriumRewards;

	private PvfAsrahanLibraryCatalog? asrahanLibrary;

	private PvfAsrahanLibraryRewards? asrahanLibraryRewards;

	private PvfAsrahanPreCatalog? asrahanPre;

	private PvfGraveCatalog? grave;

	private PvfDazzlementCatalog? dazzlement;

	private PvfOriginCatalog? origin;

	private PvfInflorescenceCatalog? inflorescence;

	private PvfGriefCatalog? grief;

	private PvfSpiritHeavenCatalog? spiritHeaven;

	private PvfArbitratorCatalog? arbitrator;

	private PvfArbitratorRewards? arbitratorRewards;

	private PvfStormCatalog? storm;

	private PvfDungeonTownGates? stormGates;

	private PvfWatcherCatalog? watcher;

	private PvfDungeonTownGates? watcherGates;

	private PvfWatcherRewards? watcherRewards;

	private PvfAssaultCatalog? assault;

	private PvfDungeonTownGates? assaultGates;

	private PvfRubyCurseCatalog? rubyCurse;

	private PvfDungeonTownGates? rubyCurseGates;

	private PvfSemiraidCatalog? evildomWar;

	private PvfSemiraidCatalog? exile;

	private PvfTayberrsCatalog? tayberrs;

	private PvfDungeonTownGates? tayberrsGates;

	private PvfOculusCatalog? oculus;

	private PvfBlackPurgatoryCatalog? blackPurgatory;

	private PvfSingleDungeonCatalog? singleDungeons;

	private readonly object specialContentGate = new object();

	private PvfLegionCatalog? legions;

	private PvfSpecialChannelCatalog? specialChannels;

	private PvfRewardOptionCatalog? rewardOptions;

	private PvfDungeonPotionCatalog? dungeonPotions;

	private PvfEndkeeperCatalog? endkeeper;

	private PvfEndkeeperEntryCatalog? endkeeperEntry;

	private PvfDungeonPvpContentsInfoCatalog? dungeonPvpContentsInfo;

	private PvfBookOfGenesisCatalog? bookOfGenesis;

	private PvfAnotherWorldMissionCatalog? anotherWorldMission;
	private PvfBuliangrenMissionCatalog? buliangrenMission;

	private PvfRaidDirectoryCatalog? raidDirectory;

	private PvfModernRaidCatalog? modernRaids;

	private PvfMichaelaRaid? michaelaRaid;

	private bool michaelaRaidProbed;

	private PvfTotalWarCatalog? totalWar;

	private PvfHigherDungeonAdmission? higherAdmission;

	private PvfMeisterCatalog? meister;

	private PvfCastleCatalog? destroyedCastle;

	private PvfWhiteCloudCatalog? whiteCloud;

	private PvfSolidarisCatalog? solidaris;

	private PvfNoblesseDuskCatalog? noblesseDusk;

	private PvfNoblesseCodeCatalog? noblesseCode;

	private readonly Dictionary<(uint Dungeon, string Channel), PvfSpecialGroundDrops> specialGroundDrops = new Dictionary<(uint, string), PvfSpecialGroundDrops>();

	private HashSet<uint>? specialGroundDungeons;

	private HashSet<uint>? raidGroundDisabledDungeons;

	private readonly Dictionary<uint, bool> namedDropMonsters = new Dictionary<uint, bool>();

	private PvfRaidRewardsCatalog? raidRewards;

	private PvfContentRewardPools? rewardPools;

	private PvfRaidAuctionRules? raidAuction;

	private readonly Dictionary<uint, PvfContentRewardRecipe> contentRewardRecipes = new Dictionary<uint, PvfContentRewardRecipe>();

	private readonly Dictionary<PvfRaidKind, PvfRaidCatalog> raids = new Dictionary<PvfRaidKind, PvfRaidCatalog>();

	private PvfSpecialChannelRooms? specialChannelRooms;

	private PvfWisdomCatalog? wisdom;

	public JsonElement CharacterStats => Cached("character-stats", delegate
	{
		string[] labels = new string[19]
		{
			"hp max", "mp max", "physical attack", "physical defense", "magical attack", "magical defense", "fire resistance", "water resistance", "dark resistance", "light resistance",
			"inventory limit", "hp regen speed", "mp regen speed", "move speed", "attack speed", "cast speed", "hit recovery", "jump power", "weight"
		};
		List<object> list = new List<object>();
		foreach (ProfessionSource item3 in ProfessionSources())
		{
			Dictionary<string, long> initial = new Dictionary<string, long>();
			Dictionary<int, Dictionary<string, long>> dictionary = new Dictionary<int, Dictionary<string, long>>();
			Dictionary<string, long> dictionary2 = null;
			bool flag = false;
			foreach (var item4 in Blocks(item3.Character))
			{
				string item = item4.Tag;
				PvfToken[] item2 = item4.Values;
				string text = item.Trim(new char[2] { '[', ']' }).ToLowerInvariant();
				if (text == "initial value")
				{
					dictionary2 = initial;
					flag = false;
				}
				else
				{
					Match match = Regex.Match(text, "^growtype (\\d+)$");
					if (match != null && match.Success)
					{
						dictionary2 = new Dictionary<string, long>();
						dictionary.Add(int.Parse(match.Groups[1].Value) - 1, dictionary2);
						flag = false;
					}
					else if (text.StartsWith("awakening ", StringComparison.Ordinal))
					{
						dictionary2 = null;
						flag = true;
					}
					else if (labels.Contains(text))
					{
						if (flag)
						{
							throw new InvalidDataException("Awakening contains separate stat growth");
						}
						if (dictionary2 != null)
						{
							bool flag2 = item2.Length != 1;
							if (!flag2)
							{
								byte kind = item2[0].Kind;
								bool flag3 = ((kind == 0 || kind == 2) ? true : false);
								flag2 = !flag3;
							}
							if (flag2)
							{
								throw new InvalidDataException("Invalid PVF stat");
							}
							double num = ((item2[0].Kind == 2) ? item2[0].Single : ((float)item2[0].Bits));
							if (!double.IsFinite(num))
							{
								throw new InvalidDataException("Nonfinite PVF stat");
							}
							dictionary2.Add(text, checked((long)Math.Round(num * 10.0, MidpointRounding.ToEven)));
						}
					}
				}
			}
			list.Add(new
			{
				job = item3.Job,
				path = item3.Path,
				initial = labels.Select((string k) => initial.GetValueOrDefault(k)).ToArray(),
				growth = dictionary.ToDictionary((KeyValuePair<int, Dictionary<string, long>> p) => p.Key.ToString(), (KeyValuePair<int, Dictionary<string, long>> p) => labels.Select((string k) => p.Value.GetValueOrDefault(k)).ToArray())
			});
		}
		return new
		{
			schema = 1,
			fields = labels,
			jobs = list
		};
	});

	public JsonElement Skills => Cached("skills-cooltime-v5", delegate
	{
		List<object> list = new List<object>();
		foreach (ProfessionSource item3 in ProfessionSources())
		{
			int num = -1;
			int num2 = 0;
			int num3 = -1;
			List<int> list2 = new List<int>();
			List<int>[] array = (from _ in Enumerable.Range(0, 6)
				select new List<int>()).ToArray();
			List<object> list3 = new List<object>();
			foreach (var item4 in Blocks(item3.Character))
			{
				string item = item4.Tag;
				PvfToken[] item2 = item4.Values;
				Match match = Regex.Match(item, "^\\[growtype (\\d+)\\]$");
				if (match != null && match.Success)
				{
					num = int.Parse(match.Groups[1].Value) - 1;
					num2 = 0;
					list2.Add(num);
				}
				Match match2 = Regex.Match(item, "^\\[awakening (\\d+)\\]$");
				if (match2 != null && match2.Success)
				{
					num2 = int.Parse(match2.Groups[1].Value);
					array[num].Add(num2);
				}
				if (item == "[max grow count]")
				{
					num3 = item2.Single().Bits;
				}
				if ((item == "[skill]" || item == "[awakening skill]") ? true : false)
				{
					int num4 = ((item == "[skill]") ? 3 : 2);
					int[] array2 = Integers(item2);
					if (array2.Length != item2.Length || array2.Length % num4 != 0)
					{
						throw new InvalidDataException("Invalid character skill grant");
					}
					for (int num5 = 0; num5 < array2.Length; num5 += num4)
					{
						list3.Add(new
						{
							id = array2[num5],
							level = array2[num5 + 1],
							requiredLevel = ((num4 != 3) ? 1 : array2[num5 + 2]),
							growth = num,
							awakening = ((num4 == 2) ? num2 : 0)
						});
					}
				}
			}
			if (num3 < 0)
			{
				throw new InvalidDataException("Missing maximum profession growth");
			}
			object[] skills = item3.Skills.Select<KeyValuePair<int, string>, object>((KeyValuePair<int, string> p) => SkillDefinition(p.Key, Read("skill/" + p.Value))).ToArray();
			list.Add(new
			{
				job = item3.Job,
				name = item3.Name,
				jobToken = item3.Character[1].Text,
				growths = list2,
				maxGrowth = num3,
				awakeningStages = array,
				grants = list3,
				skills = skills
			});
		}
		int[] array3 = Integers(Read("etc/sptable.etc"));
		List<int> list4 = new List<int> { 0 };
		for (int num6 = 0; num6 < array3.Length; num6 += 2)
		{
			if (num6 + 1 >= array3.Length || array3[num6] != list4.Count || array3[num6 + 1] < 0)
			{
				throw new InvalidDataException("Invalid SP level curve");
			}
			checked
			{
				list4.Add(list4[unchecked(list4.Count - 1)] + array3[num6 + 1]);
			}
		}
		return new
		{
			schema = 2,
			professions = list,
			spTotals = list4
		};
	});

	public PvfContentSource Source { get; }

	public PvfDocuments Documents { get; }

	public PvfContentStore Items { get; }

	/// <summary>
	/// Complete V10 top-level PVF prefix inventory.  Individual gameplay
	/// handlers still own their opcode/DB/S2C semantics; this catalog ensures
	/// every PVF subsystem is materialized and observable at runtime.
	/// </summary>
	public PvfSubsystemCatalog Subsystems => subsystems.Value;
    public PvfFatigueUseRewardCatalog FatigueUseReward => (PvfFatigueUseRewardCatalog)instances.GetOrAdd(
        "account-fatigue-use-reward-rules", _ => PvfFatigueUseRewardCatalog.Parse(Source.Read(PvfFatigueUseRewardCatalog.ScriptPath)));
    public PvfGuildBaseCatalog GuildBase => (PvfGuildBaseCatalog)instances.GetOrAdd(
        "guild-base-upgrade-rules", _ => PvfGuildBaseCatalog.Parse(Source.Read(PvfGuildBaseCatalog.ScriptPath)));

	/// <summary>
	/// Current CN Endkeeper table reader. This is a read-only PVF catalog; it does
	/// not imply that an opcode or gameplay handler has been established.
	/// </summary>
	public PvfEndkeeperCatalog Endkeeper => endkeeper ??= new PvfEndkeeperCatalog(Source);

	public PvfAnotherWorldMissionCatalog AnotherWorldMission => anotherWorldMission ??= new PvfAnotherWorldMissionCatalog(Source);
	public PvfBuliangrenMissionCatalog BuliangrenMission => buliangrenMission ??= new PvfBuliangrenMissionCatalog(Source);
	public PvfMiracleMissionCatalog MiracleMissions => (PvfMiracleMissionCatalog)instances.GetOrAdd(
		"act-885-miracle-missions:" + Source.Fingerprint, _ => PvfMiracleMissionCatalog.FromTokens(Source.Read("Live/Event/Chn/2026/0423_MiracleThousandSeasNote/MiracleMissionGuideDailyWeekly.evt")));

	/// <summary>Current CN read-only Endkeeper admission data; no handler or debit semantics.</summary>
	public PvfEndkeeperEntryCatalog EndkeeperEntry => endkeeperEntry ??= new PvfEndkeeperEntryCatalog(Source);

	/// <summary>Read-only current-CN token view for the Road of Domination ETC; no gameplay or wire semantics are assigned.</summary>
	public PvfDungeonPvpContentsInfoCatalog RoadOfDominationDungeonPvpContentsInfo
	{
		get
		{
			lock (specialContentGate)
			{
				return dungeonPvpContentsInfo ??= new PvfDungeonPvpContentsInfoCatalog(Source);
			}
		}
	}

	/// <summary>Read-only current-CN Book of Genesis ETC tokens; no business or wire semantics are assigned.</summary>
	public PvfBookOfGenesisCatalog BookOfGenesis
	{
		get
		{
			lock (specialContentGate)
			{
				return bookOfGenesis ??= new PvfBookOfGenesisCatalog(Source);
			}
		}
	}

    /// <summary>Current-CN event 2717 read-only PVF catalog; no gameplay handler implied.</summary>
    public PvfPurifyMaleficEnergyCatalog PurifyMaleficEnergy => (PvfPurifyMaleficEnergyCatalog)instances.GetOrAdd("purify-malefic-energy-2717", _ => new PvfPurifyMaleficEnergyCatalog(Source));

	public JsonElement Shop => Cached("shop-devil-contract-v3", () => Scripts("etc/(r)cerashop.etc", "etc/chn_cerashop_multibonus.etc", "etc/premiumlist_new.etc", "skill/abilitydatas.dat", "event/chn_event/chn_buycountgiftsecond.evt", "etc/(r)cerashop_devtest.etc", "etc/chn_characpremium.etc"));

	public JsonElement Amplification => Cached("amplification", () => Scripts("etc/amplifyitem.etc", "etc/amplifyupgrade.etc"));

	public JsonElement Reinforcement => Cached("reinforcement-v1", () => Scripts("etc/upgrade.etc"));

	public JsonElement EquipmentUpgrade => Cached("equipment-upgrade-v1", () => Scripts("etc/equipmentupgradesystem.etc"));

	public JsonElement Fame => Cached("fame", () => Scripts("etc/famevalueinfo.etc"));

	/// <summary>称号收藏表（etc/titlebook.etc），用于分类槽位解析与成就奖励映射。</summary>
	public JsonElement TitleBook => Cached("title-book-v1", () => Scripts("etc/titlebook.etc"));

	public JsonElement Forging => Cached("forging-v1", () => Scripts("etc/upgrade_separate.etc"));

	public JsonElement Disjoint => Cached("disjoint", () => Scripts("etc/disjoint.etc"));

	public JsonElement Danjin => Cached("danjin", () => Documents.Script("live/else/chn/common/danjinjar/chn_newluckyboxsystem.evt"));

	public JsonElement EmblemLists => Cached("item-emblem-lists-v1", delegate
	{
		string[] array = (from t in Documents.Tokens("etc/emblem/emblemlist_chn.lst").EnumerateArray().ToArray()
			where t[0].GetInt32() == 6
			select "etc/emblem/" + t[1].GetString().ToLowerInvariant()).ToArray();
		PvfDocuments documents = Documents;
		string text = "etc/emblem/emblemlist_chn.lst";
		string[] array2 = array;
		int num = 0;
		string[] array3 = new string[1 + array2.Length];
		array3[num] = text;
		num++;
		ReadOnlySpan<string> readOnlySpan = new ReadOnlySpan<string>(array2);
		readOnlySpan.CopyTo(new Span<string>(array3).Slice(num, readOnlySpan.Length));
		num += readOnlySpan.Length;
		return documents.Scripts(new global::_003C_003Ez__ReadOnlyArray<string>(array3));
	});

	public JsonElement AvatarChange => Cached("avatar-change", () => Documents.Script("etc/changeavatarreference.etc"));

	// The mainland index retains the ACT-885 NPC but omits its shop. The other
	// Miracle shop is a different event, even though its [NPC] tag is the same.
	public const uint MiracleNoteShopId = 100001024;
	private const uint MiracleNoteNpcId = 100003037;

	private static bool HasScalar(PvfToken[] tokens, string tag, uint value)
	{
		for (int i = 0; i + 1 < tokens.Length; i++)
		{
			if (tokens[i].Kind == 3 && tokens[i].Text == tag && tokens[i + 1].IsInteger && tokens[i + 1].Bits == value)
				return true;
		}
		return false;
	}

	public JsonElement NpcShop => Cached("npc-shops-v5", delegate
	{
		JsonElement itemShopList = Documents.Script("list/itemshop.lst");
		Dictionary<string, JsonElement> dictionary = new Dictionary<string, JsonElement> { ["list/itemshop.lst"] = itemShopList };
		List<object[]> itemShopListTokens = itemShopList.GetProperty("tokens").EnumerateArray()
			.Select(token => new object[] { token[0].GetInt32(), token[1] }).ToList();
		HashSet<uint> indexedShopIds = itemShopList.GetProperty("tokens").EnumerateArray()
			.Where((JsonElement token, int index) => index % 2 == 0 && token[0].GetInt32() == 0 && token[1].TryGetUInt32(out _))
			.Select(token => token[1].GetUInt32()).ToHashSet();
		List<string> list = new List<string>();
		foreach (string item in Documents.Index("itemshop").Values.Distinct())
		{
			try
			{
				dictionary[item] = Documents.Script(Documents.Resolve("itemshop", item));
			}
			catch (FileNotFoundException)
			{
				list.Add(item);
			}
		}
		// Current-CN event NPCs may bind an item shop directly from their
		// [role]/[item shop] block without appearing in list/itemshop.lst.
		foreach (var npcEntry in Documents.Index("npc"))
		{
			uint npcId = unchecked((uint)npcEntry.Key);
			string relative = npcEntry.Value;
			string npcPath = Documents.Resolve("npc", relative);
			PvfToken[] tokens = Read(npcPath);
			for (int i = 0; i + 2 < tokens.Length; i++)
			{
				if (tokens[i].Kind != 3 || tokens[i].Text != "[role]" || tokens[i + 1].Kind != 6 || tokens[i + 1].Text != "[item shop]" || !tokens[i + 2].IsInteger || tokens[i + 2].Bits <= 0)
				{
					continue;
				}
				// Recover only the reciprocal NPC/role binding present in this PVF.
				// An indexed shop always wins; never infer item rows or prices by name.
				if (npcId == MiracleNoteNpcId && tokens[i + 2].Bits == MiracleNoteShopId && !indexedShopIds.Contains(MiracleNoteShopId))
				{
					const string path = "itemshop/100001024_event_miracle.shp";
					if (HasScalar(tokens, "[open visible event]", PvfMiracleMissionCatalog.EventId) &&
						HasScalar(tokens, "[event id]", PvfMiracleMissionCatalog.EventId) && Source.Contains(path))
					{
						PvfToken[] shopTokens = Read(path);
						if (HasScalar(shopTokens, "[NPC]", npcId) && HasScalar(shopTokens, "[show account common inventory item on itemshop]", 490041641))
						{
							dictionary[path] = Documents.Script(path);
							indexedShopIds.Add(MiracleNoteShopId);
							itemShopListTokens.Add(new object[] { 0, MiracleNoteShopId });
							itemShopListTokens.Add(new object[] { 6, path });
						}
					}
					break;
				}
				string itemShopPath = npcPath.Replace("/npc/", "/itemshop/", StringComparison.OrdinalIgnoreCase);
				if (!itemShopPath.EndsWith(".npc", StringComparison.OrdinalIgnoreCase))
				{
					break;
				}
				itemShopPath = (itemShopPath[..^4] + ".shp").ToLowerInvariant();
				if (!Source.Contains(itemShopPath))
				{
					break;
				}
				bool newlyDiscovered = false;
				if (!dictionary.ContainsKey(itemShopPath))
				{
					dictionary[itemShopPath] = Documents.Script(itemShopPath);
					newlyDiscovered = true;
				}
				uint shopId = unchecked((uint)tokens[i + 2].Bits);
				string shopPath = itemShopPath;
				if (newlyDiscovered && indexedShopIds.Add(shopId))
				{
					itemShopListTokens.Add(new object[] { 0, shopId });
					itemShopListTokens.Add(new object[] { 6, shopPath });
				}
				break;
			}
		}
		if (itemShopListTokens.Count != itemShopList.GetProperty("tokens").GetArrayLength())
		{
			dictionary["list/itemshop.lst"] = JsonSerializer.SerializeToElement(new
			{
				path = "list/itemshop.lst",
				tokens = itemShopListTokens,
				tokenSha256 = "",
				sha256 = "",
				fingerprint = Source.Fingerprint
			});
		}
		return new
		{
			scripts = dictionary,
			missing = list
		};
	});

	public JsonElement DisjointNpcs => Cached("disjoint-npcs", delegate
	{
		List<object> list = new List<object>();
		foreach (var (id, relative) in Documents.Index("npc"))
		{
			string path = Documents.Resolve("npc", relative);
			PvfToken[] array = Read(path);
			bool flag = false;
			for (int i = 0; i < array.Length; i++)
			{
				if (array[i].Kind == 3 && array[i].Text == "[role]")
				{
					flag = true;
				}
				else if (array[i].Kind == 3 && array[i].Text == "[/role]")
				{
					flag = false;
				}
				else if (flag && array[i].Kind == 6 && array[i].Text == "[disjoint item]")
				{
					if (i + 1 < array.Length && array[i + 1].Kind == 0)
					{
						list.Add(new
						{
							id = id,
							disjointItem = array[i + 1].Bits
						});
						break;
					}
					throw new InvalidDataException("Invalid NPC disjoint role");
				}
			}
		}
		return new
		{
			npcs = list
		};
	});

	public JsonElement DefaultSkins => Cached("default-skins", delegate
	{
		string[] source = new string[3] { "skin/partyframe/default.skn", "skin/partyrequestframe/default.skn", "skin/characterinfobg/default.skn" };
		IReadOnlyDictionary<int, string> index = Documents.Index("skin");
		return new
		{
			schema = 1,
			defaults = source.Select(delegate(string path)
			{
				Read(path);
				return new
				{
					id = index.Single<KeyValuePair<int, string>>((KeyValuePair<int, string> p) => p.Value.Replace('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase)).Key,
					path = path
				};
			}).ToArray()
		};
	});

	public JsonElement SoleEquipment => Cached("sole-equipment-v1", () => Cos("etc/115lvability/soleequipmentsystem.cos", allContainers: true));

	public JsonElement Armory => Cached("armory", delegate
	{
		Node[] array = Cos("contents/2025/equipmentsetjournal/etc/equipmentsetjournal.cos", allContainers: true);
		Dictionary<string, Node> dictionary = array.ToDictionary((Node n) => n.name);
		Dictionary<int, int[]> groups = EquipmentGroups();
		Dictionary<string, int[]> dictionary2 = new Dictionary<string, int[]>();
		string[] array2 = new string[5] { "sole equipment group", "default group", "amalgamation group", "oath group", "primer group" };
		foreach (string key in array2)
		{
			dictionary2.Add(key, dictionary[key].values.SelectMany((object v) => groups[Convert.ToInt32(v)]).Distinct().Order()
				.ToArray());
		}
		array2 = new string[2] { "weapon group", "peculiar group" };
		foreach (string key2 in array2)
		{
			dictionary2.Add(key2, dictionary[key2].children.SelectMany((Node n) => n.children.Where((Node c) => c.name == "list").SelectMany((Node c) => c.values.Select(Convert.ToInt32))).Distinct().Order()
				.ToArray());
		}
		var initial = (from id in dictionary["first register item index"].values.Select(Convert.ToInt32).Concat(dictionary["first register item group"].children.SelectMany((Node n) => n.children.Where((Node c) => c.name == "item index").SelectMany((Node c) => c.values.Select(Convert.ToInt32))))
			group id by id into g
			orderby g.Key
			select new
			{
				item = g.Key,
				quantity = g.Count()
			}).ToArray();
		return new
		{
			categories = dictionary2,
			initial = initial,
			journal = array,
			transform = Cos("etc/115lvability/equipmenttransformsystem.cos", allContainers: true)
		};
	});

	public JsonElement Equipment115 => Cached("equipment-115", delegate
	{
		Dictionary<int, int[]> dictionary = EquipmentGroups();
		Node[] source = Cos("etc/115lvability/setpointinfo.cos");
		Node node = source.Single((Node n) => n.name == "set point").Child("table");
		Dictionary<string, int> dictionary2 = new Dictionary<string, int>();
		Node[] children = node.children;
		foreach (Node obj in children)
		{
			int key = obj.Child("group").Integer();
			int value = obj.Child("awakening").Integer();
			int num2 = obj.Child("part set index").Integer();
			int num3 = obj.Child("value").Integer();
			int[] array = dictionary[key];
			foreach (int num5 in array)
			{
				PvfContentRecord pvfContentRecord = Items.FindEquipment(num5) ?? throw new InvalidDataException($"Missing set equipment {num5}");
				int value2 = ((num2 == -1) ? Number(pvfContentRecord.Sections, "[part set index]") : num2);
				string text = $"{num5}:{value}:{value2}";
				if (dictionary2.TryGetValue(text, out var value3) && value3 != num3)
				{
					throw new InvalidDataException("Conflicting set points " + text);
				}
				dictionary2[text] = num3;
			}
		}
		object[] grades = source.Single((Node n) => n.name == "grade list").values;
		if (grades.Length % 6 != 0)
		{
			throw new InvalidDataException("Malformed set grades");
		}
		var stages = (from i in Enumerable.Range(0, grades.Length / 6)
			select new
			{
				grade = grades[i * 6],
				points = grades[i * 6 + 1]
			}).ToArray();
		Node[] source2 = Cos("etc/115lvability/equipmentawakeningoptionsystem.cos");
		Dictionary<string, JsonElement> setTables = Source.Paths("etc/115lvability/equipmentsetpointtable/", ".etc").ToDictionary((string p) => p, Documents.Script);
		return new
		{
			points = dictionary2,
			stages = stages,
			setTables = setTables,
			awakeningMaximum = source2.Single((Node n) => n.name == "max awakening").Integer(),
			awakeningRules = source2.Single((Node n) => n.name == "infos").children
		};
	});

	public JsonElement EquipmentOptionPools => Cached("equipment-option-pools", delegate
	{
		Dictionary<int, int[][]> dictionary = new Dictionary<int, int[][]>();
		foreach (var item3 in Blocks(Read("etc/newrandomoption/randomoptiondropgroup.etc")))
		{
			string item = item3.Tag;
			PvfToken[] item2 = item3.Values;
			if (!(item != "[random option type group]"))
			{
				int[] row = Integers(item2);
				if (row.Length != item2.Length || row.Length % 2 != 1)
				{
					throw new InvalidDataException("Malformed equipment option pool");
				}
				dictionary.Add(row[0], (from i in Enumerable.Range(0, row.Length / 2)
					select row[(1 + i * 2)..(3 + i * 2)] into r
					where r[1] > 0
					select r).ToArray());
			}
		}
		return new
		{
			groups = dictionary,
			designs = new Dictionary<uint, int[][]>()
		};
	});

	public PvfDungeonExperience DungeonExperience => new PvfDungeonExperience(Source.Read("n_quest/questparameter.etc").ToArray(), Source.Read("etc/(r)serverparameter.etc").ToArray());

	public PvfExplorerClubCatalog ExplorerClub => new PvfExplorerClubCatalog(Source.Read("etc/adventurersystem/adventurersystem2018.etc").ToArray());

	public PvfExplorerCollectionCatalog ExplorerCollection => new PvfExplorerCollectionCatalog(Source.Read("contents/2023/adventurecollection/etc/adventurecollection.cos").ToArray());

	public static PvfGameContent? Current => Volatile.Read(in current);

	public JsonElement MagicSeals
	{
		get
		{
			return Cached("magic-seals", delegate
			{
				Dictionary<string, int[]> dictionary = new Dictionary<string, int[]>();
				Dictionary<int, int[][]> dictionary2 = new Dictionary<int, int[][]>();
				Dictionary<int, int[][]> dictionary3 = new Dictionary<int, int[][]>();
				int[][] costs = Array.Empty<int[]>();
				foreach (var (text, array) in Blocks(Read("etc/randomoption/optiongroupselection.etc")))
				{
					if (!(text != "[choose option group]"))
					{
						for (int i = 2; i < array.Length; i++)
						{
							string text2 = array[i].Text;
							if (text2 != null && array[i - 1].Bits == -1)
							{
								int bits = array[i - 2].Bits;
								int[] array2 = (from t in array.Skip(i + 1).Where(delegate(PvfToken t)
									{
										if (t.Kind == 0)
										{
											int bits2 = t.Bits;
											if (bits2 >= 1000)
											{
												return bits2 < 2000;
											}
											return false;
										}
										return false;
									}).Take(3)
									select t.Bits).ToArray();
								bool flag = (uint)(bits - 2) <= 1u;
								if (flag && array2.Length == 3)
								{
									dictionary[$"{bits}:{NormalizeOption(text2)}"] = array2;
								}
							}
						}
					}
				}
				foreach (var (text3, values) in Blocks(Read("etc/randomoption/optiongrouping.etc")))
				{
					if (text3 == "[option group]")
					{
						int[] array3 = Integers(values);
						if (array3.Length % 2 != 1)
						{
							throw new InvalidDataException("Malformed seal option group");
						}
						dictionary2[array3[0]] = Pairs(array3[1..]);
					}
				}
				foreach (var (text4, values2) in Blocks(Read("etc/randomoption/optionquantity.etc")))
				{
					if ((text4 == "[common]" || text4 == "[unique]") ? true : false)
					{
						dictionary3[(text4 == "[common]") ? 2 : 3] = Pairs(Integers(values2));
					}
				}
				foreach (var (text5, values3) in Blocks(Read("etc/randomoption/randomizedoptionoverall2.etc")))
				{
					if (text5 == "[break seal cost]")
					{
						int[] row = Integers(values3);
						if (row.Length % 4 != 0)
						{
							throw new InvalidDataException("Malformed seal cost table");
						}
						costs = (from num4 in Enumerable.Range(0, row.Length / 4)
							select row[(num4 * 4)..(num4 * 4 + 4)]).ToArray();
					}
				}
				IReadOnlyDictionary<int, string> readOnlyDictionary = PvfTokens.List(Read("etc/randomoption/randomoption.lst"));
				Dictionary<int, object> dictionary4 = new Dictionary<int, object>();
				foreach (int item in (from r in dictionary2.Values.SelectMany((int[][] g) => g)
					select r[0]).Distinct().Order())
				{
					string path = NormalizeArchivePath("etc/randomoption/" + readOnlyDictionary[item]);
					bool flag2 = false;
					int num = 0;
					int? num2 = null;
					List<PvfToken> list = new List<PvfToken>();
					List<int[]> list2 = new List<int[]>();
					foreach (var (text6, array4) in Blocks(Read(path)))
					{
						if (text6 == "[dungeon]")
						{
							flag2 = true;
						}
						else
						{
							if (text6 == "[/dungeon]")
							{
								break;
							}
							if (flag2)
							{
								switch (text6)
								{
								case "[option]":
									num = Integers(array4)[0];
									break;
								case "[level]":
									num2 = Integers(array4)[0];
									list.Clear();
									break;
								case "[/level]":
								{
									int[] array5;
									if (num >= 244 && num <= 247)
									{
										string text7 = (new string[4] { "fireelement", "waterelement", "darkelement", "lightelement" })[num - 244];
										if (!(from t in list
											where t.Text != null
											select NormalizeOption(t.Text)).SequenceEqual(new string[2] { text7, text7 }))
										{
											throw new InvalidDataException("Unsupported elemental seal option");
										}
										array5 = new int[2] { 1, 1 };
									}
									else
									{
										array5 = (from t in list.Where(delegate(PvfToken t)
											{
												byte kind = t.Kind;
												return (kind == 0 || kind == 2) ? true : false;
											}).TakeLast(2)
											select Math.Clamp((int)((t.Kind == 2) ? t.Single : ((float)t.Bits)), -128, 255) & 0xFF).ToArray();
									}
									if (!num2.HasValue || array5.Length != 2)
									{
										throw new InvalidDataException("Incomplete seal level");
									}
									int value = num2.Value;
									int[] array6 = array5;
									int num3 = 0;
									int[] array7 = new int[1 + array6.Length];
									array7[num3] = value;
									num3++;
									ReadOnlySpan<int> readOnlySpan = new ReadOnlySpan<int>(array6);
									readOnlySpan.CopyTo(new Span<int>(array7).Slice(num3, readOnlySpan.Length));
									num3 += readOnlySpan.Length;
									list2.Add(array7);
									num2 = null;
									break;
								}
								default:
									if (num2.HasValue)
									{
										list.AddRange(array4);
									}
									break;
								}
							}
						}
					}
					if (num == 0 || list2.Count == 0)
					{
						throw new InvalidDataException("Missing seal option definition");
					}
					dictionary4.Add(item, new
					{
						type = num,
						levels = list2
					});
				}
				return new
				{
					quantity = dictionary3,
					groups = dictionary2,
					options = dictionary4,
					selection = dictionary,
					costs = costs,
					items = new Dictionary<string, object>()
				};
			});
			static int[][] Pairs(int[] row)
			{
				return (from i in Enumerable.Range(0, row.Length / 2)
					select row[(i * 2)..(i * 2 + 2)] into p
					where p[1] > 0
					select p).ToArray();
			}
		}
	}

	public JsonElement OptionSystems => Cached("option-systems-v1", () => Scripts("etc/newrandomoption/newrandomoptiongrowthsystem.cos", "etc/newrandomoption/randomoptionleveldesign.etc", "etc/newrandomoption/newrandomoptionmodifycollection.etc", "etc/famevalueinfo.etc"));

	public JsonElement OrdinaryRewards
	{
		get
		{
			return Cached("ordinary-rewards-channels-v6-ancient-normal", delegate
			{
				JsonElement fields = Fields("etc/itemdropinfo_monseter.etc");
				JsonElement fields2 = Fields("etc/itemdropinfo_common.etc");
				PvfToken[] array = Read("etc/itemdropinfo_clearreward.etc");
				int num = Array.FindIndex(array, (PvfToken t) => t.Text == "[dungeon difficulty gold drop bonusrate]");
				int num2 = Array.FindIndex(array, num + 1, (PvfToken t) => t.Text == "[/dungeon difficulty gold drop bonusrate]");
				if (num < 0 || num2 < 0)
				{
					throw new InvalidDataException("Missing clear gold rules");
				}
				PvfToken[] array2 = (from b in Blocks(array[(num + 1)..num2])
					where b.Tag == "[dungeon type]"
					select b.Values).Single((PvfToken[] v) => v.Length == 6 && v[0].Bits == -1);
				double num3 = Convert.ToDouble(PvfDocuments.Value(array2[1]));
				if (num3 <= 0.0)
				{
					throw new InvalidDataException("Invalid clear gold multiplier");
				}
				PvfToken[] exp = Read("monster/monsterexp.tbl");
				if (exp.Length != 600 || exp.Any((PvfToken t) => t.Kind != 0) || Enumerable.Range(0, 300).Any((int i) => exp[i * 2].Bits != i + 1 || exp[i * 2 + 1].Bits <= 0))
				{
					throw new InvalidDataException("Invalid PVF monster experience curve");
				}
				HashSet<string> hashSet = new HashSet<string>
				{
					"[weapon]", "[coat]", "[pants]", "[shoulder]", "[waist]", "[shoes]", "[wrist]", "[amulet]", "[ring]", "[support]",
					"[magic stone]", "[earring]"
				};
				List<long[]> list = new List<long[]>();
				foreach (int item in Documents.Index("equipment").Keys.Order())
				{
					JsonElement fields3 = Items.FindEquipment(item).Sections;
					int? num5 = Int("[creation rate]");
					if (fields3.TryGetProperty("[creation rate]", out var value) && !(num5 > 0))
					{
						continue;
					}
					JsonElement? jsonElement = First("[equipment type]");
					if (!jsonElement.HasValue)
					{
						continue;
					}
					JsonElement valueOrDefault = jsonElement.GetValueOrDefault();
					if (valueOrDefault.ValueKind != JsonValueKind.String || !hashSet.Contains(valueOrDefault.GetString()))
					{
						continue;
					}
					int? num6 = Int("[minimum level]");
					int? num7 = Int("[rarity]", 0);
					int? num8 = Int("[durability]", 0);
					bool flag = ((!num6.HasValue || num6.GetValueOrDefault() < 0) ? true : false);
					bool flag2 = flag;
					bool flag3;
					if (!flag2)
					{
						switch (num7)
						{
						default:
							flag3 = true;
							break;
						case 0:
						case 1:
						case 2:
						case 3:
						case 4:
						case 5:
						case 6:
						case 7:
						case 8:
							flag3 = false;
							break;
						}
						flag2 = flag3;
					}
					bool flag4 = flag2;
					if (!flag4)
					{
						if (num8.HasValue)
						{
							int valueOrDefault2 = num8.GetValueOrDefault();
							if (valueOrDefault2 >= 0 && valueOrDefault2 <= 65535)
							{
								flag3 = false;
								goto IL_03ee;
							}
						}
						flag3 = true;
						goto IL_03ee;
					}
					goto IL_03f2;
					IL_03f2:
					if (!flag4 && fields3.TryGetProperty("[usable job]", out var jobs) && jobs.GetArrayLength() != 0)
					{
						value = jobs[0];
						if (value.GetArrayLength() != 0)
						{
							value = jobs[0];
							if (!value.EnumerateArray().Any((JsonElement v) => v.ValueKind != JsonValueKind.String) && !jobs.EnumerateArray().Any((JsonElement g) => !JsonElement.DeepEquals(g, jobs[0])))
							{
								list.Add(new long[4]
								{
									item,
									num6.Value,
									num7.Value,
									num5.GetValueOrDefault()
								});
							}
						}
					}
					continue;
					IL_03ee:
					flag4 = flag3;
					goto IL_03f2;
					JsonElement? First(string tag)
					{
						if (!fields3.TryGetProperty(tag, out var value2) || value2.GetArrayLength() != 1 || value2[0].GetArrayLength() <= 0)
						{
							return null;
						}
						return value2[0][0];
					}
					int? Int(string tag, int? fallback = null)
					{
						JsonElement? jsonElement2 = First(tag);
						if (jsonElement2.HasValue)
						{
							JsonElement valueOrDefault3 = jsonElement2.GetValueOrDefault();
							if (valueOrDefault3.ValueKind == JsonValueKind.Number && valueOrDefault3.TryGetInt32(out var value2))
							{
								return value2;
							}
						}
						return fallback;
					}
				}
				return new
				{
					experience = from i in Enumerable.Range(0, 300)
						select exp[i * 2 + 1].Bits,
					clearGoldMultiplier = num3,
					rates = Table(fields, "[drop prob]", 7),
					rarity = Table(fields, "[basis of rarity dicision]", 9),
					typeBonus = Table(fields, "[monster type drop bonusrate]", 4),
					gold = Table(fields2, "[gold drop ref table]", 3),
					difficultyBonus = Table(fields, "[dungeon difficulty drop bonusrate]", 5),
					clearGoldMultipliers = from t in array2.Skip(1)
						select Convert.ToDouble(PvfDocuments.Value(t)),
					gradeWindows = Table(fields, "[item drop ref table]", 3),
					items = list,
					dropSources = Cached("monster-drop-sources-v2", () => MonsterDropSources()).Deserialize<PvfMonsterDrops.Sources>(),
					dungeonDrops = DungeonDropSources()
				};
			});
			static JsonElement[][] Table(JsonElement fields, string key, int width)
			{
				if (!fields.TryGetProperty(key, out var value) || value.GetArrayLength() != 1)
				{
					throw new InvalidDataException("Missing PVF table " + key);
				}
				JsonElement[] array = value[0].EnumerateArray().ToArray();
				if (array.Length == 0 || array.Length % width != 0 || array.Any((JsonElement v) => v.ValueKind != JsonValueKind.Number))
				{
					throw new InvalidDataException("Invalid PVF table " + key);
				}
				return array.Chunk(width).ToArray();
			}
		}
	}

	public JsonElement AbyssRewards
	{
		get
		{
			return Cached("abyss-rewards", delegate
			{
				JsonElement property = Stack(10416103).GetProperty("[etc]");
				PvfAbyssRewards.Candidate[] array = Triples(property[property.GetArrayLength() - 1]);
				HashSet<int> hashSet = (from r in array
					where r.Item > 0
					select Number(Stack(r.Item), "[smart drop group id]")).ToHashSet();
				PvfToken[] array2 = Read("etc/dungeondroptablebygroup.etc");
				Dictionary<int, PvfAbyssRewards.Candidate[]> groups = new Dictionary<int, PvfAbyssRewards.Candidate[]>();
				for (int num = 0; num < array2.Length; num++)
				{
					if (!(array2[num].Text != "[table]"))
					{
						int num2 = Array.FindIndex(array2, num + 1, (PvfToken t) => t.Text == "[/table]");
						if (num2 < 0)
						{
							throw new InvalidDataException("Unclosed drop table");
						}
						PvfToken[] subArray = array2[(num + 1)..num2];
						num = num2;
						int bits = Blocks(subArray).Single<(string, PvfToken[])>(((string Tag, PvfToken[] Values) b) => b.Tag == "[group]").Item2.Single().Bits;
						if (hashSet.Contains(bits))
						{
							List<PvfAbyssRewards.Candidate> list = new List<PvfAbyssRewards.Candidate>();
							foreach (var item in Blocks(subArray).Where<(string, PvfToken[])>(delegate((string Tag, PvfToken[] Values) b)
							{
								var (text, _) = b;
								return (text == "[smart drop item]" || text == "[drop item]") ? true : false;
							}))
							{
								if (item.Item2.Length % 2 != 0 || item.Item2.Any((PvfToken t) => t.Kind != 0))
								{
									throw new InvalidDataException("Malformed drop group");
								}
								foreach (PvfToken[] item2 in item.Item2.Chunk(2))
								{
									list.Add(new PvfAbyssRewards.Candidate(item2[0].Bits, item2[1].Bits, 1u));
								}
							}
							if (list.Count > 0)
							{
								groups[bits] = list.ToArray();
							}
						}
					}
				}
				JsonElement row = Stack(10416119).GetProperty("[etc]")[1];
				if (row[0].GetInt32() != 14)
				{
					throw new InvalidDataException("Changed CN115 compensation layout");
				}
				PvfAbyssRewards.Candidate[] primer = Triples(row).Select(delegate(PvfAbyssRewards.Candidate candidate)
				{
					if (candidate.Item == 10362432)
					{
						return candidate with
						{
							Grade = 40
						};
					}
					JsonElement sections = (Items.FindEquipment(candidate.Item) ?? throw new InvalidDataException("Missing primer")).Sections;
					if (Text(sections, "[equipment type]") != "[primer]")
					{
						throw new InvalidDataException("Invalid primer type");
					}
					PvfAbyssRewards.Candidate candidate2 = candidate;
					PvfAbyssRewards.Candidate candidate3 = candidate2;
					candidate2 = candidate2 with { Grade = Number(sections, "[rarity]") switch
					{
						2 => 41, 
						3 => 42, 
						6 => 43, 
						4 => 44, 
						8 => 45, 
						_ => throw new InvalidDataException("Invalid primer rarity"), 
					} };
					return candidate2;
				}).ToArray();
				return new PvfAbyssRewards.Data(1, 100005014u, 109019266u, 109019280u, "pvf-compensation-normal", Triples(property[0]), primer, array, array.Where((PvfAbyssRewards.Candidate r) => r.Item > 0).ToDictionary((PvfAbyssRewards.Candidate r) => r.Item.ToString(), (PvfAbyssRewards.Candidate r) => groups[Number(Stack(r.Item), "[smart drop group id]")]));
			});
			JsonElement Stack(int id)
			{
				return (Items.FindStackable(id) ?? throw new InvalidDataException("Missing compensation source " + id)).Sections;
			}
			static PvfAbyssRewards.Candidate[] Triples(JsonElement row)
			{
				if (row.GetArrayLength() < 4 || (row.GetArrayLength() - 1) % 3 != 0 || row[0].GetInt32() < 1)
				{
					throw new InvalidDataException("Malformed compensation table");
				}
				return (from v in row.EnumerateArray().Skip(1).Chunk(3)
					select new PvfAbyssRewards.Candidate(v[0].GetInt32(), v[1].GetInt32(), v[2].GetUInt32())).ToArray();
			}
		}
	}

	public JsonElement SkinStorage => Cached("skin-storage-v1", () => new
	{
		schema = 1,
		skins = ((IEnumerable<KeyValuePair<int, string>>)(from p in Documents.Index("skin")
			orderby p.Key
			select p)).Select((Func<KeyValuePair<int, string>, PvfSkin>)delegate(KeyValuePair<int, string> p)
		{
			string path = Documents.Resolve("skin", p.Value);
			JsonElement fields = Fields(path);
			return new PvfSkin(checked((uint)p.Key), path, Text("[type]"), Text("[sub type]"));
			string Text(string key)
			{
				if (!fields.TryGetProperty(key, out var value) || value.GetArrayLength() != 1 || value[0].GetArrayLength() != 1)
				{
					return "";
				}
				return value[0][0].GetString();
			}
		}).ToArray()
	});

	public JsonElement Towns => Cached("towns-v5-anchored-runtime", () => new
	{
		towns = TownScriptPaths().Select(delegate((int Town, string Relative) script)
		{
			PvfToken[] tokens = Read(Documents.Resolve("town", script.Relative));
			return new
			{
				id = script.Town,
				disableSavePoint = tokens.Any((PvfToken t) => t.Kind == 3 && t.Label == "disable save point"),
				areas = TownAreas(tokens).Select(delegate((int Area, PvfToken[] Tokens) area)
				{
					JsonElement fields = Fields(area.Tokens);
					JsonElement[] array = Values(fields, "[odyssey enter level]");
					int value;
					return new
					{
						id = area.Area,
						minimumLevel = Math.Max(1, Number(fields, "[need level]", 1)),
						odysseyMinimumLevel = ((array != null && array.Length == 1 && array[0].ValueKind == JsonValueKind.Number && array[0].TryGetInt32(out value) && value > 0 && value <= 255) ? value : 0),
						requiredQuests = Values(fields, "[need quest]"),
						excludedQuests = Values(fields, "[off quest]")
					};
				}).ToArray()
			};
		}).ToArray()
	});

	public JsonElement TownQuestContext => Cached("town-quest-context-v5-life-sites", delegate
	{
		List<object> list = new List<object>();
		PvfLifeQuestSite[] lifeQuestSites = [];
		foreach (var item2 in TownAreas())
		{
			foreach (string item3 in (from t in item2.Tokens
				where t.Kind == 6 && t.Text.EndsWith(".map", StringComparison.OrdinalIgnoreCase)
				select t.Text.Replace('\\', '/').ToLowerInvariant()).Distinct())
			{
				string text;
				PvfToken[] array;
				try
				{
					text = Documents.Resolve("map", item3);
					array = Read(text);
				}
				catch (FileNotFoundException)
				{
					continue;
				}
				if (item2.Town == 136 && item2.Area == 0 && text.EndsWith("/dungeonandlife_main.map", StringComparison.OrdinalIgnoreCase))
				{
					int minimum = PvfSpecialFields.Integer(item2.Tokens, "need level");
					lifeQuestSites = PvfLifeQuestSites.Read(Source, item2.Town, item2.Area, minimum);
				}
				HashSet<int> hashSet = new HashSet<int>();
				List<object> list2 = new List<object>();
				bool flag = false;
				bool flag2 = false;
				PvfToken[] array2 = array;
				foreach (PvfToken pvfToken in array2)
				{
					if (pvfToken.Kind == 3)
					{
						if (pvfToken.Text == "[town movable area]")
						{
							flag = true;
						}
						else if (pvfToken.Text == "[/town movable area]")
						{
							flag = false;
							flag2 = false;
						}
						else if (flag && pvfToken.Text == "[quest condition]")
						{
							flag2 = true;
						}
						else if (pvfToken.Text == "[/quest condition]")
						{
							flag2 = false;
						}
					}
					else if (flag2 && pvfToken.Kind == 0 && pvfToken.Bits > 0)
					{
						hashSet.Add(pvfToken.Bits);
					}
				}
				foreach (var item4 in from b in Blocks(array)
					where b.Tag == "[NPC]"
					select b)
				{
					PvfToken[] item = item4.Item2;
					for (int num2 = 0; num2 < item.Length; num2 += 4)
					{
						if (item[num2].Kind != 0)
						{
							throw new InvalidDataException("Missing town NPC identity");
						}
						int bits = item[num2++].Bits;
						if (num2 < item.Length && item[num2].Text == "[visible on dungeon if quest clear]")
						{
							num2++;
						}
						bool flag3 = num2 + 3 >= item.Length || item[num2].Kind != 6;
						if (!flag3)
						{
							string text2 = item[num2].Text.ToLowerInvariant();
							bool flag4 = ((text2 == "[left]" || text2 == "[right]") ? true : false);
							flag3 = !flag4;
						}
						if (flag3 || item[(num2 + 1)..(num2 + 4)].Any((PvfToken t) => t.Kind != 0))
						{
							throw new InvalidDataException("Unsupported town NPC placement");
						}
						list2.Add(new
						{
							npc = bits,
							x = item[num2 + 1].Bits,
							y = item[num2 + 2].Bits
						});
					}
				}
				list.Add(new
				{
					town = item2.Town,
					area = item2.Area,
					map = text,
					gateQuests = hashSet.Order().ToArray(),
					npcs = list2
				});
			}
		}
		return new
		{
			areas = list,
			lifeQuestSites
		};
	});

	public JsonElement Tutorial => Cached("tutorial-v10", delegate
	{
		(string, JsonElement)[] source = (from p in Source.Paths("map/cataclysm/newtutorial/", ".map")
			select (Path: p, Fields: Fields(p)) into m
			where Values(m.Fields, "[dungeon]").Length != 0
			select m).ToArray();
		List<object> list = new List<object>();
		foreach (KeyValuePair<int, string> item in from p in Documents.Index("dungeon")
			where p.Value.Contains("newtutorial", StringComparison.OrdinalIgnoreCase)
			orderby p.Key
			select p)
		{
			item.Deconstruct(out var key, out var value);
			int dungeon = key;
			string text = value;
			PvfAdventureBuilder.Cell[] array = PvfTutorialCatalog.Route(Read(Documents.Resolve("dungeon", text)));
			List<object> list2 = new List<object>();
			PvfAdventureBuilder.Cell[] array2 = array;
			for (key = 0; key < array2.Length; key++)
			{
				PvfAdventureBuilder.Cell cell = array2[key];
				int map = cell.Map;
				(string, JsonElement) tuple = source.FirstOrDefault(((string Path, JsonElement Fields) m) => Number(m.Fields, "[dungeon]") == dungeon && Path.GetFileName(m.Path).StartsWith(map.ToString(), StringComparison.Ordinal));
				if (tuple.Item1 == null)
				{
					continue;   // 该格没有对应的 map 文件（如名字不带 id 的根）——跳过，不要让 Single 抛异常拖垮启动
				}
				string text2 = Text(tuple.Item2, "[basic action]");
				IReadOnlySet<uint> readOnlySet;
				List<uint> cinematics = new List<uint>();
				if (text2.Length != 0)
				{
					string actionPath = Documents.Resolve("map", Path.GetDirectoryName(tuple.Item1).Replace('\\', '/') + "/" + text2);
					readOnlySet = PvfTutorialCatalog.TutorialKeyRetirements(Read(actionPath));
					// newtutorial 是逐房都有 [basic action] 的那一族（53127.act … 53130.act），
					// 每个 act 的 [CINEMATIC] 就是这一房的过场。旧版外传序章只有 boss 房有，见 legacy 分支。
					PvfToken[] actionTokens = Read(actionPath);
					for (int a = 0; a + 1 < actionTokens.Length; a++)
					{
						if (actionTokens[a].Kind == 3 && string.Equals(actionTokens[a].Label, "cinematic", StringComparison.Ordinal) && actionTokens[a + 1].IsInteger && actionTokens[a + 1].Bits > 0)
						{
							cinematics.Add((uint)actionTokens[a + 1].Bits);
						}
					}
				}
				else
				{
					IReadOnlySet<uint> readOnlySet2 = new HashSet<uint>();
					readOnlySet = readOnlySet2;
				}
				IReadOnlySet<uint> readOnlySet3 = readOnlySet;
				List<object> list3 = new List<object>();
				JsonElement[] array3 = Values(tuple.Item2, "[monster]");
				JsonElement[] array4 = Values(tuple.Item2, "[monster team]");
				int num = 0;
				while (num < array3.Length)
				{
					if (num + 8 > array3.Length || array3.Skip(num).Take(8).Any((JsonElement v) => v.ValueKind != JsonValueKind.Number))
					{
						throw new InvalidDataException("Malformed tutorial monster");
					}
					int @int = array3[num].GetInt32();
					int int2 = array3[num + 3].GetInt32();
					int int3 = array3[num + 4].GetInt32();
					num += 8;
					List<string> list4 = new List<string>();
					while (num < array3.Length && array3[num].ValueKind == JsonValueKind.String)
					{
						list4.Add(array3[num++].GetString());
					}
					int num2 = ((array4.Length != 0) ? array4[list3.Count].GetInt32() : 100);
					list3.Add(new
					{
						code = @int,
						x = int2,
						y = int3,
						tags = list4,
						team = num2,
						blocksRoom = (num2 != 0 && !list4.Contains("[cinematic]")),
						retireAfterCombat = readOnlySet3.Contains((uint)@int)
					});
				}
				if (array4.Length != 0 && array4.Length != list3.Count)
				{
					throw new InvalidDataException("Tutorial monster team count mismatch");
				}
				JsonElement[] actors = Values(tuple.Item2, "[ai character]");
				if (actors.Length % 8 != 0)
				{
					throw new InvalidDataException("Malformed tutorial APCs");
				}
				var aiCharacters = (from n in Enumerable.Range(0, actors.Length / 8)
					select new
					{
						code = actors[n * 8],
						x = actors[n * 8 + 1],
						y = actors[n * 8 + 2],
						tags = new JsonElement[2]
						{
							actors[n * 8 + 4],
							actors[n * 8 + 5]
						}
					}).ToArray();
				bool flag = cell == array[^1];
				list2.Add(new
				{
					index = list2.Count,
					boss = flag,
					kind = (flag ? "boss" : "map"),
					x = cell.X,
					y = cell.Y,
					map = map,
					monsters = list3,
					aiCharacters = aiCharacters,
					npcs = PvfTutorialLegacyPrologues.Npcs(tuple.Item2),
					basicAction = text2,
					cinematics,
					mapDialog = Text(tuple.Item2, "[map dialog]")
				});
			}
			list.Add(new
			{
				dungeon = dungeon,
				script = text,
				rooms = list2
			});
		}
		// 旧版外传序章（dungeon/tutorial/*.dgn）：黑暗武士 10001 / 缔造者 10002 / 魔枪士旧版 10005。
		// 这些 dgn 的房间图不在 map/cataclysm/newtutorial/ 下，上面的扫描永远看不到它们。
		List<object> excluded = new List<object>();
		foreach (object legacy in PvfTutorialLegacyPrologues.Build(Source, Documents, Fields, Read, (string action) => PvfTutorialCatalog.TutorialKeyRetirements(Read(action)), excluded))
		{
			list.Add(legacy);
		}
		return new
		{
			dungeons = list,
			excluded
		};
	});

	public PvfQuestTravel AirshipTravel => Cached("airship-travel-v1", delegate
	{
		int town = Documents.Index("town").Single((KeyValuePair<int, string> p) => Documents.Resolve("town", p.Value) == "town/airship.twn").Key;
		(int, int, PvfToken[]) tuple = TownAreas().Single<(int, int, PvfToken[])>(((int Town, int Area, PvfToken[] Tokens) a) => a.Town == town);
		JsonElement fields = Fields(tuple.Item3);
		string text = tuple.Item3.First((PvfToken t) => t.Kind == 6 && t.Text.EndsWith(".map", StringComparison.OrdinalIgnoreCase)).Text;
		JsonElement jsonElement = Fields(Read(Documents.Resolve("map", text))).GetProperty("[teleport area option]").EnumerateArray().Single((JsonElement g) => g[0].GetString() == "dock");
		return new PvfQuestTravel((uint)town, (uint)tuple.Item2, jsonElement[1].GetUInt16(), jsonElement[2].GetUInt16(), checked((byte)Number(fields, "[need level]", 1)), Quests("[need quest]"), Quests("[off quest]"));
		ushort[] Quests(string key)
		{
			return (from v in Values(fields, key)
				select v.GetUInt16()).ToArray();
		}
	}).Deserialize<PvfQuestTravel>();

	public JsonElement Weiyang => Cached("weiyang-v1", delegate
	{
		var array = (from pair in Documents.Index("dungeon")
			where pair.Value.Contains("miangdevilpalace", StringComparison.OrdinalIgnoreCase)
			select new
			{
				id = pair.Key,
				path = Documents.Resolve("dungeon", pair.Value)
			}).ToArray();
		return new
		{
			scripts = Source.Paths("etc/gcontents/200618_miangdevilpalace/", ".etc").Concat(array.Select(d => d.path)).Distinct()
				.ToDictionary((string path) => path, Documents.Script),
			dungeons = array
		};
	});

	public PvfBoostUpCapsuleRewards? BoostUpCapsuleRewards(PvfStringTable strings)
	{
		if (!Documents.Index("event").TryGetValue(662, out var value))
		{
			return null;
		}
		string path = Documents.Resolve("event", value);
		try
		{
			return PvfBoostUpCapsuleRewards.Build(path, Read(path), strings.Find);
		}
		catch (InvalidDataException)
		{
			return null;
		}
	}

	public PvfAdventureCatalog Adventures(PvfAdventureTemplates templates, bool experimentalCheckpointQuests = false)
	{
		templates = templates with
		{
			ExperimentalCheckpointQuests = experimentalCheckpointQuests
		};
		string text = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(templates)));
		// v83 added the exact QST 23111 route; v84 retains minimum-only fatigue
		// gates; v85 binds layer transitions to each map's basic-action cinematics;
		// v87 accepts trimmed [greed] grids, alternative map ids and boss-weight tables in
		// ordinary mazes, multiple authored entrance/boss candidates and boss-flagged room APCs.
		// v89 also binds the three verified unlisted circulation dungeons and their own maps.
		// v90 binds the six normal Ancient Event routes verified by their individual map owners.
		PvfAdventureCatalog catalog = Cached("adventures-v90-ancient-normal-six:" + (experimentalCheckpointQuests ? "experimental:" : "verified:") + text, () => new PvfAdventureBuilder(this, templates).Build()).Deserialize<PvfAdventureCatalog>() ?? throw new InvalidDataException("Missing runtime PVF adventures");
		// Repair only six cached checkpoint profiles in memory, without cache invalidation or writes.
		return new PvfAdventureBuilder(this, templates).RebindCachedCheckpoints(catalog);
	}

	public QuestAdventureProfile LegacyHellScene(QuestAdventureProfile profile, PvfLegacyHellCatalog.Route route, PvfAdventureTemplates templates)
	{
		return new PvfAdventureBuilder(this, templates).HellRoom(profile, route);
	}

	public PvfBoostUpTrainingModeCatalog BoostUpTrainingMode(IEnumerable<QuestAdventureProfile> profiles)
	{
		if (!Documents.Index("event").TryGetValue(662, out var value))
		{
			throw new InvalidDataException("Current PVF has no training event662");
		}
		string text = Documents.Resolve("event", value);
		return PvfBoostUpTrainingModeCatalog.Build(Source.Fingerprint, text, Read(text), (from p in profiles
			where p.IsBoostUpTraining
			select p.Id).ToHashSet());
	}

	public PvfBoostUpTrainingEnrollmentCatalog BoostUpTrainingEnrollment(PvfBoostUpTrainingModeCatalog mode, PvfQuestChain chain)
	{
		if (!(mode.Fingerprint == Source.Fingerprint))
		{
			throw new InvalidDataException("Training enrollment PVF changed");
		}
		return PvfBoostUpTrainingEnrollmentCatalog.Build(Read(mode.EventPath), (uint id) => Items.FindStackable(id), chain.SlotExpansion);
	}

	public PvfBoostUpTrainingEquipmentGroups BoostUpTrainingGroups()
	{
		return new PvfBoostUpTrainingEquipmentGroups(Read("etc/equipmentgrouping.etc"));
	}

	public CharacterLocation BoostUpTrainingSpawn(PvfBoostUpTrainingModeCatalog mode)
	{
		return checked(TrainingTownGate((uint)mode.Town, (uint)mode.Area));
	}

	public CharacterLocation BoostUpTrainingExit()
	{
		return TrainingTownGate(38u, 1u);
	}

	private CharacterLocation TrainingTownGate(uint town, uint zone)
	{
		(int, int, PvfToken[]) tuple = TownAreas().Single<(int, int, PvfToken[])>(((int Town, int Area, PvfToken[] Tokens) a) => a.Town == town && a.Area == zone);
		int num = Array.FindIndex(tuple.Item3, (PvfToken t) => t.Kind == 6 && t.Text == "[gate]");
		if (num < 0 || num + 2 >= tuple.Item3.Length || !tuple.Item3[num + 1].IsInteger || !tuple.Item3[num + 2].IsInteger)
		{
			throw new InvalidDataException("Missing training town spawn");
		}
		return checked(new CharacterLocation(town, zone, (ushort)tuple.Item3[num + 1].Bits, (ushort)tuple.Item3[num + 2].Bits, 5));
	}

	public PvfBoostUpTrainingEquipmentBoxCatalog BoostUpTrainingEquipmentBoxes()
	{
		return new PvfBoostUpTrainingEquipmentBoxCatalog(Read("etc/oneshotequipmentbox.cos"));
	}

	public PvfBoostUpTrainingGuideCatalog BoostUpTrainingGuides(PvfActivityCatalog activities, int eventId, IEnumerable<QuestAdventureProfile> profiles)
	{
		if (!(activities.Fingerprint != Source.Fingerprint))
		{
			PvfActivityCatalog.Activity? activity = activities.FindCn(eventId);
			if ((object)activity != null && activity.Form == "ok")
			{
				HashSet<uint> trainingDungeons = (from p in profiles
					where p.IsBoostUpTraining
					select p.Id).ToHashSet();
				return PvfBoostUpTrainingGuideCatalog.Build(Source.Fingerprint, eventId, activity.Path, Read(activity.Path), trainingDungeons);
			}
		}
		throw new InvalidDataException("Training guide event does not belong to this readable PVF activity catalog");
	}

	public PvfBoostUpTrainingItemRestrictions BoostUpTrainingItemRestrictions()
	{
		return new PvfBoostUpTrainingItemRestrictions(Read("event/periodrestrictitemproperties.cos"));
	}

	public PvfBoostUpTrainingModeCatalog BoostUpTrainingMode(PvfActivityCatalog activities, IEnumerable<QuestAdventureProfile> profiles)
	{
		if (!(activities.Fingerprint != Source.Fingerprint))
		{
			PvfActivityCatalog.Activity? activity = activities.FindCn(662);
			if ((object)activity != null && activity.Form == "ok")
			{
				return PvfBoostUpTrainingModeCatalog.Build(Source.Fingerprint, activity.Path, Read(activity.Path), (from p in profiles
					where p.IsBoostUpTraining
					select p.Id).ToHashSet());
			}
		}
		throw new InvalidDataException("Current training activity is not readable");
	}

	public PvfBoostUpTrainingQuestClear BoostUpTrainingQuestClear(PvfBoostUpTrainingModeCatalog mode)
	{
		if (!(mode.Fingerprint == Source.Fingerprint))
		{
			throw new InvalidDataException("Training quest-clear PVF changed");
		}
		return PvfBoostUpTrainingQuestClear.Build(Source.Fingerprint, Read(mode.EventPath), Read);
	}

	public PvfBoostUpTrainingSupportApc BoostUpTrainingSupportApc()
	{
		return PvfBoostUpTrainingSupportApc.Build(Read("etc/mycharactersapc/mycharacters_special_apc.etc"));
	}

	public PvfEpicGrowthSimulator? EpicGrowthSimulator(PvfStringTable strings)
	{
		return Cached("epic-growth-simulator-v1", delegate
		{
			string text = Activities(strings).FindCn(2662)?.Path.ToLowerInvariant();
			if (text == null || !text.StartsWith("live/event/chn/2022/1027_epicgrowthsimulator/", StringComparison.Ordinal) || !Source.Contains(text))
			{
				return new PvfEpicGrowthSimulatorScript(null);
			}
			try
			{
				return new PvfEpicGrowthSimulatorScript(PvfEpicGrowthSimulatorParser.Parse((string file) => Source.Read("live/event/chn/2022/1027_epicgrowthsimulator/" + file), Title));
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is FileNotFoundException) ? 1 : 0) != 0)
			{
				return new PvfEpicGrowthSimulatorScript(null);
			}
		}).Deserialize<PvfEpicGrowthSimulatorScript>(JsonOptions)?.Simulator;
		string? Title(string key)
		{
			return strings.Find(4, key) ?? strings.Find(23, key) ?? strings.Find(20, key);
		}
	}

	public PvfActivityCatalog Activities(PvfStringTable strings)
	{
		return Cached("activities-v5", () => PvfActivityCatalog.Build(Source.Fingerprint, Read("list/event.lst"), delegate(string path)
		{
			try
			{
				return (Tokens: Source.Read(path), Form: "ok");
			}
			catch (FileNotFoundException)
			{
				return ((IReadOnlyList<PvfToken>? Tokens, string Form))(Tokens: null, Form: "absent");
			}
			catch (PvfFormatException)
			{
				// Source.Read 只认 DataType 1(token)/3(text)；.ctp 是 DataType 4，
				// 原实现直接抛 PvfFormatException 被这里吞成 unsupported —— 那是 39 个红叉活动的成因。
				// 编译表必须走 PvfCtpTable 解码，再序列化成脚本文本交回同一套 token 解析。
				try
				{
					return (Tokens: PvfTokens.ParseText(CtpScriptText(Source.ReadRaw(path))), Form: "ok");
				}
				catch (PvfFormatException)
				{
					return ((IReadOnlyList<PvfToken>? Tokens, string Form))(Tokens: null, Form: "unsupported");
				}
				catch (InvalidDataException)
				{
					return ((IReadOnlyList<PvfToken>? Tokens, string Form))(Tokens: null, Form: "unsupported");
				}
			}
		}, Source.Contains, Source.Contains("ui/event/informationbuttoninfo.evn") ? Read("ui/event/informationbuttoninfo.evn") : null, strings.Find)).Deserialize<PvfActivityCatalog>(JsonOptions) ?? throw new InvalidDataException("Missing PVF activity catalog");
	}

	/// <summary>把 .ctp 编译表还原成 <c>[section] value…</c> 脚本文本，供 PvfTokens.ParseText 统一解析。</summary>
	private static string CtpScriptText(byte[] raw)
	{
		PvfCtpTable table = new PvfCtpTable(raw);
		System.Text.StringBuilder builder = new System.Text.StringBuilder();
		foreach (PvfCtpTable.Record record in table.Records)
		{
			builder.Append('[').Append(record.Key).Append("]\n");
			foreach (PvfCtpTable.Value value in record.Values)
			{
				if (value.Text != null)
				{
					builder.Append('`').Append(value.Text).Append("` ");
				}
				else if (value.Number.HasValue)
				{
					builder.Append(value.Number.Value.ToString(CultureInfo.InvariantCulture)).Append(' ');
				}
			}
			builder.Append('\n');
		}
		return builder.ToString();
	}

	public PvfActivityEventScripts ActivityEventScripts(PvfStringTable strings)
	{
		return Cached("activity-events-v4", delegate
		{
			PvfActivityCatalog catalog = Activities(strings);
			PvfPeriodConnectionScript periodConnection = null;
			try
			{
				if (Source.Contains(Cn115LegacyActivityScripts.PeriodConnectionPath))
				{
					// 56.2.17 的 387 脚本没有 [db table name]，原解析器会抛异常被吞成 null（=活动永远「尚未接入」）。
					// 统一走兼容层：先原样解析，失败再用首个裸字符串 token 补一段 [db table name]。
					periodConnection = Cn115LegacyActivityScripts.PeriodConnection(Source.Read(Cn115LegacyActivityScripts.PeriodConnectionPath), Title);
				}
			}
			catch (InvalidDataException)
			{
			}
			return new PvfActivityEventScripts(Parse<PvfAttendanceDailyScript>(331, (IReadOnlyList<PvfToken> tokens) => PvfActivityEventScriptParser.Attendance(tokens, Title)), Parse<PvfHoneyTimeScript>(313, PvfActivityEventScriptParser.HoneyTime), periodConnection);
		}).Deserialize<PvfActivityEventScripts>(JsonOptions) ?? throw new InvalidDataException("Missing PVF activity scripts");
		T? Parse<T>(int id, Func<IReadOnlyList<PvfToken>, T> parse) where T : class
		{
			try
			{
				IReadOnlyList<PvfToken> readOnlyList = Script(id);
				return (readOnlyList != null) ? parse(readOnlyList) : null;
			}
			catch (InvalidDataException)
			{
				return null;
			}
		}
		IReadOnlyList<PvfToken>? Script(int id)
		{
			PvfActivityCatalog.Activity? activity = Activities(strings).FindCn(id);
			if ((object)activity == null || !(activity.Form == "ok"))
			{
				return null;
			}
			return Source.Read(activity.Path.ToLowerInvariant());
		}
		string? Title(string key)
		{
			object obj;
			if (key.Length != 0)
			{
				obj = strings.Find(4, key);
				if (obj == null)
				{
					obj = strings.Find(23, key);
					if (obj == null)
					{
						return strings.Find(20, key);
					}
				}
			}
			else
			{
				obj = null;
			}
			return (string?)obj;
		}
	}

	public PvfSpecEventScripts SpecEventScripts(PvfStringTable strings)
	{
		// v6：专用活动脚本只解析 CN region，KOR 候选留在审计 catalog，不进入 handler 输入。
		// v5：662 胶囊的 [event period] 改由 PvfSpecEventScriptParser.BoostUpPeriod 解析（同 .evt 族解析器）。
		//     662 的那条解析本身不在这个缓存里（BoostUpCapsuleRewards 不走 Cached），但按仓库规矩
		//     「改了 PVF 解析器必须 bump 派生缓存键」，这里照样升一级，保证旧 artifacts 一次重算，
		//     不给“改了不生效”留歧义（artifacts 表只校验 JSON 可解析，不校验解析器版本）。
		// v4：2833 棋盘新增 [event period] → From/Until（期窗口闸要用），必须重算一次。
		// v3：2026 CHN 方言（[spec kind]/[raid clear reward]/[weekly limit]）需要重算一次。
		// PVF 没变，旧键 cn115-catalog-v2:spec-events-v2 的派生缓存会被直接命中，
		// 不换键的话解析器改动在重启后也不会生效（artifacts 表只校验 JSON 可解析）。
		return Cached("spec-events-v6", delegate
		{
			PvfActivityCatalog catalog = Activities(strings);
			List<PvfSpecEventScript> events = new List<PvfSpecEventScript>();
			Add(388, (string _, IReadOnlyList<PvfToken> tokens) => PvfSpecEventScriptParser.SpecEvent(388, PvfSpecWindow.NewSpec, tokens, Title));
			Add(510, (string _, IReadOnlyList<PvfToken> tokens) => PvfSpecEventScriptParser.SpecEvent(510, PvfSpecWindow.Dpl, tokens, Title));
			Add(2666, (string path, IReadOnlyList<PvfToken> tokens) => PvfSpecEventScriptParser.Light(2666, path, tokens, Title));
			PvfWanderingBandTown town = null;
			string text = catalog.FindCn(2833)?.Path.ToLowerInvariant();
			if (text != null && Source.Contains(text))
			{
				try
				{
					town = PvfSpecEventScriptParser.Town(2833, text, new PvfCtpTable(Source.ReadRaw(text)), strings.Find);
				}
				catch (InvalidDataException)
				{
				}
			}
		void Add(int id, Func<string, IReadOnlyList<PvfToken>, PvfSpecEventScript> parse)
		{
			PvfActivityCatalog.Activity? activity = Activities(strings).FindCn(id);
			if ((object)activity == null || !(activity.Form == "ok"))
			{
				return;
			}
			string text = activity.Path.ToLowerInvariant();
			try
			{
				events.Add(parse(text, Source.Read(text)));
			}
			catch (InvalidDataException)
			{
			}
		}
			return new PvfSpecEventScripts(events.ToArray(), town);
		}).Deserialize<PvfSpecEventScripts>(JsonOptions) ?? throw new InvalidDataException("Missing PVF spec event scripts");
		string? Title(string text)
		{
			Match match = Regex.Match(text, "^<(\\d+)::(.+)>$");
			if (!match.Success)
			{
				object obj;
				if (text.Length != 0)
				{
					obj = strings.Find(4, text);
					if (obj == null)
					{
						obj = strings.Find(23, text);
						if (obj == null)
						{
							return strings.Find(20, text);
						}
					}
				}
				else
				{
					obj = null;
				}
				return (string?)obj;
			}
			return strings.Find(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), match.Groups[2].Value);
		}
	}

	internal IEnumerable<ProfessionSource> ProfessionSources()
	{
		IReadOnlyList<string> characters = Source.Paths("character/", ".chr");
		foreach (var (job, text2) in PvfTokens.List(Read("skill/skilllist.lst")))
		{
			string name = Path.GetFileNameWithoutExtension(text2).ToLowerInvariant();
			if (name.EndsWith("skill", StringComparison.Ordinal))
			{
				string text3 = name;
				name = text3.Substring(0, text3.Length - 5);
			}
			(string, PvfToken[])[] array = (from p in characters
				where Path.GetFileName(p) == name + ".chr"
				select (Path: p, Tokens: Read(p)) into p
				where p.Tokens.FirstOrDefault()?.Text == "[job]"
				select p).ToArray();
			if (array.Length != 1)
			{
				throw new InvalidDataException("Ambiguous PVF profession " + name);
			}
			yield return new ProfessionSource(job, name, array[0].Item1, array[0].Item2, PvfTokens.List(Read("skill/" + text2)));
		}
	}

	private static object SkillDefinition(int id, PvfToken[] tokens)
	{
		Dictionary<string, string> dictionary = new Dictionary<string, string>
		{
			["[purchase cost]"] = "cost",
			["[required level]"] = "requiredLevel",
			["[required level range]"] = "levelStep",
			["[maximum level]"] = "maximum",
			["[growtype maximum level]"] = "growthMaximum",
			["[awakening maximum level]"] = "awakeningMaximum",
			["[skill fitness growtype]"] = "growths",
			["[skill fitness second growtype]"] = "awakenings",
			["[pre required skill]"] = "prerequisites",
			["[type]"] = "type",
			["[command]"] = "command",
			["[expert skill]"] = "expert",
			["[combo set]"] = "comboSet"
		};
		HashSet<string> hashSet = (from t in tokens
			where t.Kind == 3 && t.Text.StartsWith("[/", StringComparison.Ordinal)
			select t.Text).ToHashSet();
		Dictionary<string, PvfToken[]> fields = new Dictionary<string, PvfToken[]>();
		PvfSkillCatalog.FixedLevelRule fixedLevelRule = null;
		PvfSkillCatalog.VariationRule variation = SkillVariation(tokens);
		double[]? coolTime = null;
		double[]? dungeonCoolTime = null;
		int num = 0;
		while (num < tokens.Length)
		{
			if (tokens[num].Kind != 3)
			{
				num++;
				continue;
			}
			string tag = tokens[num].Text;
			int num2;
			for (num2 = num + 1; num2 < tokens.Length && tokens[num2].Kind != 3; num2++)
			{
			}
			PvfToken[] array = tokens[(num + 1)..num2];
			IReadOnlyList<PvfSection> rule;
			string value;
			if (tag == "[dungeon]")
			{
				// Current archer scripts also terminate the dungeon region at [pvp].
				int end = Array.FindIndex(tokens, num2, t => t.Kind == 3 && t.Text is "[/dungeon]" or "[pvp]");
				if (end < 0) end = tokens.Length;
				for (int cursor = num2; cursor < end; cursor++)
				{
					if (tokens[cursor].Kind != 3) continue;
					string childTag = tokens[cursor].Text;
					if (childTag == "[cool time]")
					{
						int next = cursor + 1;
						while (next < end && tokens[next].Kind != 3) next++;
						double[] values = CoolTimeValues(tokens[(cursor + 1)..next]);
						if (dungeonCoolTime != null && !dungeonCoolTime.SequenceEqual(values))
							throw new InvalidDataException("Conflicting dungeon skill cool time");
						dungeonCoolTime = values;
						cursor = next - 1;
					}
					else if (!childTag.StartsWith("[/", StringComparison.Ordinal))
					{
						// Nested reference-skill and effect blocks own their own cooldowns.
						string close = "[/" + childTag.Substring(1);
						int closed = Array.FindIndex(tokens, cursor + 1, end - cursor - 1,
							t => t.Kind == 3 && t.Text == close);
						if (closed >= 0) cursor = closed;
					}
				}
				num2 = end < tokens.Length && tokens[end].Text == "[/dungeon]" ? end + 1 : end;
			}
			else if (tag == "[cool time]")
			{
				coolTime = CoolTimeValues(array);
			}
			else if (tag == "[fixed level skill]")
			{
				int num3 = Array.FindIndex(tokens, num2, (PvfToken t) => t.Kind == 3 && t.Text == "[/fixed level skill]");
				if (num3 < 0 || (object)fixedLevelRule != null)
				{
					throw new InvalidDataException("Invalid fixed skill block");
				}
				rule = PvfTokens.Sections(tokens[num2..num3]);
				int num4 = Value("is apply contract skillmaster");
				if ((uint)num4 > 1u)
				{
					throw new InvalidDataException("Invalid fixed skill contract flag");
				}
				fixedLevelRule = new PvfSkillCatalog.FixedLevelRule(Value("interval level"), Value("add level per interval"), num4 == 1);
				num2 = num3 + 1;
			}
			else if (dictionary.TryGetValue(tag, out value))
			{
				bool flag = value == "type";
				if (flag)
				{
					bool flag2 = array.Length != 1;
					if (!flag2)
					{
						string text = array[0].Text;
						bool flag3 = ((text == "[active]" || text == "[passive]") ? true : false);
						flag2 = !flag3;
					}
					flag = flag2;
				}
				if (flag)
				{
					num = num2;
					continue;
				}
				if (fields.TryGetValue(value, out PvfToken[] value2) && !value2.SequenceEqual(array))
				{
					if ((value == "prerequisites" || value == "growths") ? true : false)
					{
						if (array.Length == 0)
						{
							array = value2;
						}
					}
					else
					{
						if (!(value == "command"))
						{
							throw new InvalidDataException($"Conflicting skill {id}/{tag}");
						}
						array = Array.Empty<PvfToken>();
					}
				}
				fields[value] = array;
			}
			else if (!tag.StartsWith("[/", StringComparison.Ordinal) && hashSet.Contains("[/" + tag.Substring(1)))
			{
				int num5 = Array.FindIndex(tokens, num2, (PvfToken t) => t.Kind == 3 && t.Text == "[/" + tag.Substring(1));
				if (num5 < 0)
				{
					throw new InvalidDataException("Unclosed skill block");
				}
				num2 = num5 + 1;
			}
			num = num2;
			int Value(string key)
			{
				IReadOnlyList<PvfToken> values = rule.Single((PvfSection s) => s.Name == key).Values;
				if (values.Count != 1 || values[0].Kind != 0)
				{
					throw new InvalidDataException("Invalid fixed skill field");
				}
				return values[0].Bits;
			}
		}
		List<byte> list = new List<byte>();
		Dictionary<int, byte> dictionary2 = new Dictionary<int, byte>
		{
			[1] = 0,
			[11] = 1,
			[25] = 2,
			[39] = 3,
			[55] = 4,
			[71] = 5,
			[89] = 6,
			[125] = 8
		};
		PvfToken[] valueOrDefault = fields.GetValueOrDefault("command", Array.Empty<PvfToken>());
		foreach (PvfToken pvfToken in valueOrDefault)
		{
			if (pvfToken.Kind == 5 && dictionary2.TryGetValue(pvfToken.Bits, out var value3))
			{
				list.Add(value3);
			}
			else if (pvfToken.Kind == 7 && pvfToken.Bits == 251394813 && list.Count > 0)
			{
				List<byte> list2 = list;
				list2[list2.Count - 1] += 9;
			}
			else if (pvfToken.Kind != 7 || pvfToken.Bits != 10400865)
			{
				throw new InvalidDataException("Unknown CN115 skill command token");
			}
		}
		PvfToken[] value4;
		return new
		{
			id = id,
			cost = Numbers("cost"),
			requiredLevel = Scalar("requiredLevel", 1),
			levelStep = Scalar("levelStep", 1),
			maximum = Scalar("maximum", 1),
			growthMaximum = Numbers("growthMaximum"),
			awakeningMaximum = Numbers("awakeningMaximum"),
			growths = Numbers("growths"),
			awakenings = Numbers("awakenings"),
			prerequisites = Numbers("prerequisites"),
			passive = (!fields.TryGetValue("type", out value4) || value4[0].Text == "[passive]"),
			expert = fields.ContainsKey("expert"),
			command = Convert.ToBase64String(list.ToArray()),
			fixedLevel = fixedLevelRule,
			comboSet = (fields.ContainsKey("comboSet") ? Numbers("comboSet") : null),
			variation = variation,
			coolTime = dungeonCoolTime ?? coolTime
		};
		static double[] CoolTimeValues(IReadOnlyList<PvfToken> values)
		{
			return values.Select(t => t.Kind switch
			{
				0 => (double)t.Bits,
				2 => t.Single,
				_ => throw new InvalidDataException("Invalid skill cool time token")
			}).ToArray();
		}
		int[] Numbers(string name)
		{
			return Integers(fields.GetValueOrDefault(name, Array.Empty<PvfToken>()));
		}
		int Scalar(string name, int fallback)
		{
			if (!fields.TryGetValue(name, out PvfToken[] value5))
			{
				return fallback;
			}
			return value5[0].Bits;
		}
	}

	private static PvfSkillCatalog.VariationRule? SkillVariation(PvfToken[] tokens)
	{
		PvfSkillCatalog.VariationRule variationRule = null;
		for (int i = 0; i < tokens.Length; i++)
		{
			if (tokens[i].Kind != 3)
			{
				continue;
			}
			string tag = tokens[i].Text;
			bool flag;
			switch (tag)
			{
			case "[pvp]":
			case "[skill option tooltip]":
			case "[variation point]":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (!flag)
			{
				continue;
			}
			int num = Array.FindIndex(tokens, i + 1, (PvfToken t) => t.Kind == 3 && t.Text == "[/" + tag.Substring(1));
			if (num < 0)
			{
				throw new InvalidDataException("Unclosed skill variation scope");
			}
			HashSet<string> tags;
			if (tag == "[variation point]")
			{
				if ((object)variationRule != null)
				{
					throw new InvalidDataException("Duplicate variation point block");
				}
				tags = (from t in tokens[(i + 1)..num]
					where t.Kind == 3
					select t.Text).ToHashSet();
				variationRule = new PvfSkillCatalog.VariationRule(Choices("intension"), Choices("option"));
			}
			i = num;
			int[] Choices(string prefix)
			{
				return new int[2] { 1, 2 }.Where((int n) => tags.Contains($"[{prefix}{n}]")).ToArray();
			}
		}
		return variationRule;
	}

    // [SERVER_POLICY] This pinned, fixed 13-draw box names one party-frame
    // ticket omitted by both lists. Do not infer an ID from arbitrary files or
    // replace a listed item. Keep the authored ticket, quantity and scope.
    private void RegisterPartyFrameTicket()
    {
        const int ticket = 10304527;
        const string path = "stackable/10304001/10304527.stk";
        const string skinPath = "skin/partyframe/lukeraidhard.skn";
        const string animation = "ui/raid/partyframe/10304527.ani";
        if (Items.FindStackable(ticket) != null || Items.FindEquipment(ticket) != null ||
            Documents.Index("stackable_expire").ContainsKey(ticket) || Documents.Index("equipment_expire").ContainsKey(ticket))
            throw new InvalidDataException("Pinned party-frame ticket ID conflict");
        var parent = Items.FindStackable(10307156) ?? throw new InvalidDataException("Missing party-frame box");
        var draws = PvfBoosterTable.Read(parent);
        if (parent.Path != "stackable/10307001/10307156.stk" || draws.Length != 13 ||
            draws.Any(g => g.Draws != 1 || g.Candidates is not [{ Weight: 10000, Quantity: 1 }]) ||
            draws[8].Candidates[0].Item != ticket || draws.Select(g => g.Candidates[0].Item).Distinct().Count() != 13)
            throw new InvalidDataException("Pinned party-frame reward group changed");
        if (!Documents.Index("skin").TryGetValue(20009, out var relative) || Documents.Resolve("skin", relative) != skinPath ||
            !Source.Contains(path) || !Source.Contains(animation))
            throw new InvalidDataException("Missing pinned party-frame assets");
        var skin = PvfDocuments.Sections(Documents.Tokens(skinPath));
        var record = Items.RegisterRuntimeItem("stackable", ticket, path);
        var rule = PvfStackableInventoryRules.Read(record);
        if (rule.Type != "[waste]" || rule.StackLimit != 1 || rule.AccountCommon || rule.AccountInventory ||
            !Field(skin, "[type]", "party frame") || !Field(skin, "[animation data]", animation) ||
            !Field(record.Sections, "[string data]", animation) || !Field(record.Sections, "[action target]", "[character]") ||
            !Field(record.Sections, "[action expiration info]", "[unlimit]") ||
            !record.Sections.TryGetProperty("[action type]", out var action) || action.GetArrayLength() != 1 ||
            action[0].GetArrayLength() != 2 || action[0][0].GetString() != "[add skin storage]" || action[0][1].GetInt32() != 20009)
            throw new InvalidDataException("Pinned party-frame ticket identity changed");

        static bool Field(JsonElement sections, string key, string expected) =>
            sections.TryGetProperty(key, out var rows) && rows.GetArrayLength() == 1 && rows[0].GetArrayLength() == 1 &&
            string.Equals(rows[0][0].GetString(), expected, StringComparison.OrdinalIgnoreCase);
    }


    // [SERVER_POLICY] An authored level-90 selector in the secondary list
    // refers to 37 legacy lotteries (36 secondary, one primary). Resolve only
    // these specific records. This creates neither an offer nor a free grant.
    private void RegisterLegacySelection()
    {
        const int parentId = 490008740;
        var primary = Documents.Index("stackable");
        var secondary = Documents.Index("stackable_expire");
        var equipment = Documents.Index("equipment");
        var secondaryEquipment = Documents.Index("equipment_expire");
        PvfContentRecord ResolveTicket(int id)
        {
            bool listed = id == 490008814;
            var index = listed ? primary : secondary;
            var other = listed ? secondary : primary;
            string path = $"stackable/490008001/chn_{id}.stk";
            if (!index.TryGetValue(id, out string relative) || other.ContainsKey(id) || equipment.ContainsKey(id) ||
                secondaryEquipment.ContainsKey(id) || !string.Equals(path, Documents.Resolve("stackable", relative), StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected legacy selection index: " + id);
            var current = Items.FindStackable(id);
            if (listed != (current != null) || (current != null && current.Path != path))
                throw new InvalidDataException("Conflicting legacy selection item: " + id);
            return current ?? Items.RegisterRuntimeItem("stackable", id, path);
        }
        var parent = ResolveTicket(parentId);
        var rule = PvfConsumableRules.Read(parent, false);
        var table = new PvfSelectionTable(parent);
        if (rule.Type != "[booster selection]" || rule.MinimumLevel != 90 || table.SelectionCount != 1 || table.Categories.Length != 9 ||
            PvfPackageCosts.Read(parent, 1).Length != 0 || PvfPackageMetadata.Unhandled(rule, parent).Length != 0)
            throw new InvalidDataException("Unexpected legacy selection contract");
        var members = new HashSet<int>();
        for (byte category = 0; category < 9; ++category)
        {
            var options = table.Candidates(category, 0);
            if (table.RequiredCount(category, 0) != 1 || options.Length != (category < 5 ? 5 : 4) ||
                (category == 8 && options[2].Item != 490008814))
                throw new InvalidDataException("Legacy selection category changed");
            foreach (var option in options)
            {
                if (option.Item is < 490008779 or > 490008815 || option.Count != 1 || option.Avatar)
                    throw new InvalidDataException("Unexpected legacy selection reward");
                members.Add(checked((int)option.Item));
            }
        }
        if (members.Count != 37) throw new InvalidDataException("Incomplete legacy selection");
        foreach (int id in members)
        {
            var item = ResolveTicket(id);
            var lottery = PvfLotteryTable.Read(item);
            if (PvfStackableInventoryRules.Read(item).Type != PvfLotteryTable.Type || lottery.GoldCost != 10000000 ||
                lottery.Materials.Count != 0 || lottery.Candidates.Any(c => c.Count != 1 || c.Weight <= 0 || !equipment.ContainsKey(c.Item)))
                throw new InvalidDataException("Unexpected legacy lottery pool: " + id);
        }
    }

	public PvfGameContent(PvfContentSource source)
	{
		Source = source;
		Documents = PvfDocuments.ForGameplay(source);
		Items = new PvfContentStore(Documents);
        // [SERVER_POLICY] These two authored event materials are present in the
        // pinned archive but absent from stackable.lst. Restore only these exact
        // archive paths so the authored 490007562 reward can be delivered.
        // No replacement item, external catalog or purchase-material debit.
        if (string.Equals(Source.Fingerprint, Cn115LocalActivityCalendar.Baseline, StringComparison.OrdinalIgnoreCase))
        {
            RegisterPartyFrameTicket();
            RegisterLegacySelection();
            foreach (uint id in new uint[] { 490007534, 490007535 })
            {
                string path = $"stackable/490007001/chn_{id}.stk";
                var record = Items.FindStackable(id) ?? Items.RegisterRuntimeItem("stackable", id, path);
                if (!string.Equals(record.Path, path, StringComparison.OrdinalIgnoreCase)
                    || PvfStackableInventoryRules.Read(record).Type != "[material]")
                    throw new InvalidDataException("Pinned event-material identity changed: " + id);
            }
        }
		subsystems = new Lazy<PvfSubsystemCatalog>(() => PvfSubsystemCatalog.Build(Source), LazyThreadSafetyMode.ExecutionAndPublication);
	}

	private JsonElement Cached(string name, Func<object> build)
	{
		return catalogs.GetOrAdd(name, (string _) => new Lazy<JsonElement>(delegate
		{
			using JsonDocument jsonDocument = JsonDocument.Parse(Source.Derived("cn115-catalog-v2:" + name, () => JsonSerializer.SerializeToUtf8Bytes(build()), delegate(byte[] data)
			{
				try
				{
					using JsonDocument jsonDocument2 = JsonDocument.Parse(data);
					JsonValueKind valueKind = jsonDocument2.RootElement.ValueKind;
					return valueKind - 1 <= JsonValueKind.Object;
				}
				catch (JsonException)
				{
					return false;
				}
			}));
			return jsonDocument.RootElement.Clone();
		})).Value;
	}

	private static JsonElement Element(object value)
	{
		return JsonSerializer.SerializeToElement(value);
	}

	private PvfToken[] Read(string path)
	{
		return Source.Read(path).ToArray();
	}

	private JsonElement Fields(string path)
	{
		return PvfDocuments.Sections(Documents.Tokens(path));
	}

	private static JsonElement[] Values(JsonElement fields, string tag)
	{
		if (!fields.TryGetProperty(tag, out var value) || value.GetArrayLength() <= 0)
		{
			return Array.Empty<JsonElement>();
		}
		return value[0].EnumerateArray().ToArray();
	}

	private static int Number(JsonElement fields, string tag, int fallback = 0)
	{
		JsonElement[] array = Values(fields, tag);
		if (array == null || array.Length <= 0)
		{
			return fallback;
		}
		return array[0].GetInt32();
	}

	private static string Text(JsonElement fields, string tag, string fallback = "")
	{
		JsonElement[] array = Values(fields, tag);
		if (array == null || array.Length <= 0)
		{
			return fallback;
		}
		return array[0].GetString();
	}

	private static IEnumerable<(string Tag, PvfToken[] Values)> Blocks(IReadOnlyList<PvfToken> tokens)
	{
		for (int i = 0; i < tokens.Count; i++)
		{
			if (tokens[i].Kind == 3)
			{
				string text = tokens[i].Text;
				List<PvfToken> list = new List<PvfToken>();
				while (i + 1 < tokens.Count && tokens[i + 1].Kind != 3)
				{
					int num = i + 1;
					i = num;
					list.Add(tokens[num]);
				}
				yield return (Tag: text, Values: list.ToArray());
			}
		}
	}

	private static int[] Integers(IEnumerable<PvfToken> values)
	{
		return (from t in values
			where t.Kind == 0
			select t.Bits).ToArray();
	}

	public bool? MapCanRebirth(uint map)
	{
		if (map > int.MaxValue || !Documents.Index("map").TryGetValue((int)map, out var value))
		{
			return null;
		}
		return !Read(Documents.Resolve("map", value)).Any((PvfToken t) => t.Kind == 3 && t.Text == "[disable rebirth]");
	}

	private JsonElement Scripts(params string[] paths)
	{
		return Documents.Scripts(paths);
	}

	public PvfDiregieCatalog GetPvfDiregieRaid()
	{
		lock (specialContentGate)
		{
			return diregie ?? (diregie = new PvfDiregieCatalog(Source.ReadCompiledTable, (int id) => Documents.Index("dungeon").TryGetValue(id, out var value) && Source.Contains(Documents.Resolve("dungeon", value))));
		}
	}

	/// <summary>Read-only current-CN hard raid object definitions; no wire semantics implied.</summary>
	public PvfDiregieObjectCatalog GetPvfDiregieHardObjects()
	{
		lock (specialContentGate)
		{
			return diregieHardObjects ?? (diregieHardObjects = new PvfDiregieObjectCatalog(Source.ReadCompiledTable));
		}
	}

	/// <summary>Read-only structural catalog for the exact current-CN Heroes object CTP; no business wire semantics implied.</summary>
	public PvfDiregieHeroesObjectCatalog GetPvfDiregieHeroesObjects()
	{
		lock (specialContentGate)
		{
			return diregieHeroesObjects ?? (diregieHeroesObjects = new PvfDiregieHeroesObjectCatalog(Source.ReadCompiledTable));
		}
	}

	private uint RegisteredGroundDrop(int id, string origin, SortedSet<string> gaps)
	{
		if (id == 0)
		{
			return 0u;
		}
		string orAdd = dropReferenceIssues.GetOrAdd(id, delegate(int key)
		{
			if (key <= 0)
			{
				return "invalid-id";
			}
			PvfContentRecord pvfContentRecord = Items.FindEquipment(key);
			if ((object)pvfContentRecord != null)
			{
				if ((object)PvfEquipmentRules.Read(pvfContentRecord) != null)
				{
					return "";
				}
				return "invalid-equipment";
			}
			PvfContentRecord pvfContentRecord2 = Items.FindStackable(key);
			if ((object)pvfContentRecord2 == null)
			{
				return "missing-item";
			}
			try
			{
				PvfStackableInventoryRules.Read(pvfContentRecord2);
				return "";
			}
			catch (InvalidDataException ex)
			{
				return ex.Message;
			}
		});
		if (orAdd.Length == 0)
		{
			return checked((uint)id);
		}
		gaps.Add($"{origin}:item:{id}:{orAdd}");
		return 0u;
	}

	private PvfDungeonDrops.Data DungeonDropSources()
	{
		SortedSet<string> missing = new SortedSet<string>();
		IReadOnlyDictionary<int, string> equipment = Documents.Index("equipment");
		IReadOnlyDictionary<int, string> stackables = Documents.Index("stackable");
		Dictionary<int, PvfDungeonDrops.Group> dictionary = new Dictionary<int, PvfDungeonDrops.Group>();
		foreach (PvfToken[] item4 in EnclosedDropBlocks(Read("etc/dungeondroptablebygroup.etc"), "[table]"))
		{
			(string Tag, PvfToken[] Values)[] source = Blocks(item4).ToArray();
			int id = source.Single(((string Tag, PvfToken[] Values) b) => b.Tag == "[group]").Values.Single().Bits;
			long[][] equipment2 = source.Where(((string Tag, PvfToken[] Values) b) => b.Tag == "[smart drop item]").SelectMany(((string Tag, PvfToken[] Values) b) => Pairs(b.Values, $"group:{id}")).ToArray();
			long[][] materials = source.Where(((string Tag, PvfToken[] Values) b) => b.Tag == "[drop item]").SelectMany(((string Tag, PvfToken[] Values) b) => Pairs(b.Values, $"group:{id}")).ToArray();
			if (dictionary.TryGetValue(id, out var value))
			{
				dictionary[id] = new PvfDungeonDrops.Group(Merge(value.Equipment, equipment2), Merge(value.Materials, materials));
			}
			else
			{
				dictionary.Add(id, new PvfDungeonDrops.Group(equipment2, materials));
			}
			long[][] Merge(long[][] previous, long[][] current)
			{
				if (previous.Length != 0 && current.Length != 0 && !previous.SelectMany((long[] r) => r).SequenceEqual(current.SelectMany((long[] r) => r)))
				{
					throw new InvalidDataException("Conflicting dungeon drop group " + id);
				}
				if (previous.Length == 0)
				{
					return current;
				}
				return previous;
			}
		}
		Dictionary<uint, PvfDungeonDrops.Dungeon> dictionary2 = new Dictionary<uint, PvfDungeonDrops.Dungeon>();
		foreach (var (num2, relative) in Documents.Index("dungeon"))
		{
			string text2 = Documents.Resolve("dungeon", relative);
			PvfToken[] tokens2;
			try
			{
				tokens2 = Read(text2);
			}
			catch (FileNotFoundException)
			{
				missing.Add("dungeon-script:" + text2);
				continue;
			}
			List<PvfDungeonDrops.Profile> list = new List<PvfDungeonDrops.Profile>();
			foreach (PvfToken[] item5 in EnclosedDropBlocks(tokens2, "[difficulty dropitem group list]"))
			{
				List<PvfDungeonDrops.CustomProfile> customProfiles = new List<PvfDungeonDrops.CustomProfile>();
				foreach (PvfToken[] customBlock in EnclosedDropBlocks(item5, "[custom group info]"))
				{
					PvfDungeonDrops.CustomProfile customProfile = PvfDungeonDrops.ParseCustomProfile(customBlock);
					customProfiles.Add(customProfile);
					foreach (string warning in customProfile.Warnings)
					{
						missing.Add($"dungeon:{num2}:difficulty:{list.Count}:custom:{customProfile.Contents}:{warning}");
					}
				}
				foreach (PvfToken[] item6 in EnclosedDropBlocks(item5, "[group info]"))
				{
					(string Tag, PvfToken[] Values)[] source2 = Blocks(item6).ToArray();
					PvfToken[] array = source2.Where(((string Tag, PvfToken[] Values) f) => f.Tag == "[normal group index]").SelectMany(((string Tag, PvfToken[] Values) f) => f.Values).ToArray();
					List<int[]> list2 = new List<int[]>();
					PvfDungeonDrops.GroupIndexParse parsedGroups = PvfDungeonDrops.ParseGroupIndex(array);
					list2.AddRange(parsedGroups.Groups);
					foreach (string warning in parsedGroups.Warnings)
					{
						missing.Add($"dungeon:{num2}:difficulty:{list.Count}:{warning}");
					}
					PvfToken[] icons = source2.Where(((string Tag, PvfToken[] Values) f) => f.Tag == "[item index]").SelectMany(((string Tag, PvfToken[] Values) f) => f.Values).ToArray();
					bool[] materialIcons = list2.Select(delegate(int[] _, int i)
					{
						if (i >= icons.Length)
						{
							return false;
						}
						PvfContentRecord pvfContentRecord2 = Items.FindStackable(icons[i].Bits);
						if ((object)pvfContentRecord2 == null)
						{
							return false;
						}
						JsonElement[] array6 = Values(pvfContentRecord2.Sections, "[icon]");
						return array6.Length == 2 && string.Equals(array6[0].GetString(), "WorldMap/RewardButton.img", StringComparison.OrdinalIgnoreCase) && array6[1].GetInt32() == 6;
					}).ToArray();
					Dictionary<uint, List<int>> dictionary3 = new Dictionary<uint, List<int>>();
					foreach (var item7 in source2.Where(((string Tag, PvfToken[] Values) f) => f.Tag == "[special monster info]"))
					{
						PvfToken[] item = item7.Values;
						if (item.Length < 3 || item.Any((PvfToken t) => t.Kind != 0) || item.Length != item[2].Bits + 3)
						{
							throw new InvalidDataException("Invalid special monster group " + text2);
						}
						uint key = checked((uint)item[1].Bits);
						if (!dictionary3.TryGetValue(key, out var value2))
						{
							dictionary3.Add(key, value2 = new List<int>());
						}
						value2.AddRange(item[3..].Select((PvfToken t) => t.Bits));
					}
					foreach (int item8 in list2.SelectMany((int[] g) => g).Concat(dictionary3.Values.SelectMany((List<int> g) => g)).Concat(customProfiles.SelectMany((PvfDungeonDrops.CustomProfile p) => p.Groups).SelectMany((int[] g) => g)).Where((int g) => g != 0).Distinct())
					{
						if (!dictionary.ContainsKey(item8))
						{
							missing.Add($"dungeon:{num2}:difficulty:{list.Count}:group:{item8}");
						}
					}
					list.Add(new PvfDungeonDrops.Profile(list2.ToArray(), materialIcons, dictionary3.ToDictionary((KeyValuePair<uint, List<int>> p) => p.Key, (KeyValuePair<uint, List<int>> p) => p.Value.Distinct().ToArray()), customProfiles.ToArray()));
				}
			}
			PvfToken[] item2 = Blocks(tokens2).FirstOrDefault<(string, PvfToken[])>(((string Tag, PvfToken[] Values) f) => f.Tag == "[gold control basis level]").Item2;
			dictionary2.Add(checked((uint)num2), new PvfDungeonDrops.Dungeon(list.ToArray(), (byte)((item2 != null && item2.Length == 1) ? checked((byte)item2[0].Bits) : 0)));
		}
		Dictionary<uint, PvfBoosterTable.Group[]> dictionary4 = new Dictionary<uint, PvfBoosterTable.Group[]>();
		checked
		{
			Queue<uint> queue = new Queue<uint>((from r in dictionary.Values.SelectMany((PvfDungeonDrops.Group g) => g.Materials)
				select (uint)r[0] into num8
				where num8 != 0
				select num8).Distinct());
			HashSet<uint> hashSet = new HashSet<uint>();
			while (true)
			{
				if (!queue.TryDequeue(out var id2))
				{
					break;
				}
				if (!hashSet.Add(id2))
				{
					continue;
				}
				PvfContentRecord pvfContentRecord = Items.FindStackable((int)id2);
				if ((object)pvfContentRecord == null)
				{
					continue;
				}
				if (Text(pvfContentRecord.Sections, "[stackable type]") == "[virtual]" && pvfContentRecord.Sections.TryGetProperty("[smart drop group id]", out var _))
				{
					int num6 = Number(pvfContentRecord.Sections, "[smart drop group id]");
					if (!dictionary.TryGetValue(num6, out var value4))
					{
						throw new InvalidDataException($"Missing smart-drop pool {num6} for carrier {id2}");
					}
					PvfBoosterTable.Candidate[] array3 = (from r in value4.Equipment.Concat(value4.Materials)
						select new PvfBoosterTable.Candidate((uint)r[0], (int)r[1], 1u)).ToArray();
					if (array3.Length == 0 || array3.Any((PvfBoosterTable.Candidate c) => c.Item == 0))
					{
						throw new InvalidDataException($"Unresolved smart-drop carrier {id2}");
					}
					dictionary4.Add(id2, new PvfBoosterTable.Group[1]
					{
						new PvfBoosterTable.Group(1, array3)
					});
					PvfBoosterTable.Candidate[] array4 = array3;
					foreach (PvfBoosterTable.Candidate candidate in array4)
					{
						queue.Enqueue(candidate.Item);
					}
				}
				else
				{
					if (Text(pvfContentRecord.Sections, "[stackable type]") != "[booster]")
					{
						continue;
					}
					try
					{
						PvfBoosterTable.Group[] array5 = (from g in PvfBoosterTable.Read(pvfContentRecord)
							select g with
							{
								Candidates = g.Candidates.Select((PvfBoosterTable.Candidate c) => c with
								{
									Item = Registered((int)c.Item, $"bundle:{id2}")
								}).ToArray()
							}).ToArray();
						dictionary4.Add(id2, array5);
						foreach (uint item9 in from c in array5.SelectMany((PvfBoosterTable.Group g) => g.Candidates)
							select c.Item into child
							where child != 0
							select child)
						{
							queue.Enqueue(item9);
						}
					}
					catch (InvalidDataException ex2)
					{
						missing.Add($"physical-booster:{id2}:{ex2.Message}");
					}
				}
			}
			new PvfRewardExpansion(dictionary4);
			return new PvfDungeonDrops.Data(dictionary2, dictionary, dictionary4, missing.ToArray());
		}
		long[][] Pairs(PvfToken[] array6, string origin)
		{
			if (array6.Length % 2 != 0 && array6.All((PvfToken t) => t.Kind == 0 && (equipment.ContainsKey(t.Bits) || stackables.ContainsKey(t.Bits))))
			{
				missing.Add("unweighted:" + origin);
				return Array.Empty<long[]>();
			}
			if (array6.Length % 2 != 0 || array6.Any((PvfToken t) => t.Kind != 0))
			{
				throw new InvalidDataException("Malformed dungeon drop pool " + origin);
			}
			return (from r in array6.Chunk(2)
				where r[1].Bits > 0
				select new long[2]
				{
					Registered(r[0].Bits, origin),
					r[1].Bits
				}).ToArray();
		}
		uint Registered(int id3, string origin)
		{
			return RegisteredGroundDrop(id3, origin, missing);
		}
	}

	private static IEnumerable<PvfToken[]> EnclosedDropBlocks(PvfToken[] tokens, string tag)
	{
		for (int i = 0; i < tokens.Length; i++)
		{
			if (tokens[i].Kind == 3 && tokens[i].Text == tag)
			{
				yield return DropBlockAt(tokens, ref i, tag);
				i--;
			}
		}
	}

	private Node[] Cos(string path, bool allContainers = false)
	{
		string input = Regex.Replace(Source.ReadText(path).TrimStart('\ufeff').TrimEnd('\0'), "//[^\\r\\n]*", "");
		string[] tokens = (from m in Regex.Matches(input, "\\x60[^\\x60]*\\x60|\\[[^\\]]+\\]|<[^>]*>|[^\\s,\\x00]+")
			select m.Value).ToArray();
		HashSet<string> containers = (from t in tokens
			where t.StartsWith("[/", StringComparison.Ordinal)
			select t.Substring(2, t.Length - 1 - 2)).ToHashSet();
		int cursor = 0;
		return Parse();
		Node[] Parse(string? end = null)
		{
			List<Node> list = new List<Node>();
			while (cursor < tokens.Length)
			{
				string text = tokens[cursor++];
				string text2;
				if (text.StartsWith("[/", StringComparison.Ordinal))
				{
					text2 = text;
					if (text2.Substring(2, text2.Length - 1 - 2) != end)
					{
						throw new InvalidDataException($"Mismatched COS closing tag in {path}: {text}/{end}");
					}
					return list.ToArray();
				}
				if (!text.StartsWith('['))
				{
					throw new InvalidDataException("Expected COS field in " + path + ": " + text);
				}
				text2 = text;
				string text3 = text2.Substring(1, text2.Length - 1 - 1);
				List<object> list2 = new List<object>();
				while (cursor < tokens.Length && !tokens[cursor].StartsWith('['))
				{
					string text4 = tokens[cursor++];
					list2.Add(int.TryParse(text4, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? ((object)result) : text4.Trim('`'));
				}
				bool flag = containers.Contains(text3) && (allContainers || list2.Count == 0 || (cursor < tokens.Length && tokens[cursor] == "[/" + text3 + "]"));
				list.Add(new Node(text3, list2.ToArray(), flag ? Parse(text3) : Array.Empty<Node>()));
			}
			if (end != null)
			{
				throw new InvalidDataException("Unclosed COS block " + path + "/" + end);
			}
			return list.ToArray();
		}
	}

	private Dictionary<int, int[]> EquipmentGroups()
	{
		Dictionary<int, int[]> dictionary = new Dictionary<int, int[]>();
		int? num = null;
		foreach (var (text, array) in Blocks(Read("etc/equipmentgrouping.etc")))
		{
			if (text == "[index]")
			{
				num = array.Single().Bits;
			}
			else if (text == "[list]" && num.HasValue)
			{
				int valueOrDefault = num.GetValueOrDefault();
				dictionary.Add(valueOrDefault, Integers(array));
			}
		}
		return dictionary;
	}

	public void Install()
	{
		if (Interlocked.CompareExchange(ref current, this, null) != null)
		{
			throw new InvalidOperationException("A client PVF revision is already installed");
		}
	}

	private T Catalog<T>(string key, JsonElement json, Func<Stream, T> factory) where T : class
	{
		return (T)instances.GetOrAdd(key, delegate
		{
			using MemoryStream arg = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(json));
			return factory(arg);
		});
	}

	public PvfSynopsisCatalog GetPvfSynopses()
	{
		return (PvfSynopsisCatalog)instances.GetOrAdd("synopses", (string _) => new PvfSynopsisCatalog(Source.Read("n_quest/chronology/dnfsynopsis.cos")));
	}

	public PvfCharacterStats GetPvfCharacterStats()
	{
		return Catalog("stats", CharacterStats, (Stream s) => new PvfCharacterStats(s));
	}

	public PvfEquipmentArmory GetPvfEquipmentArmory()
	{
		return Catalog("armory", Armory, (Stream s) => new PvfEquipmentArmory(s));
	}

	public PvfEquipment115 GetPvfEquipment115()
	{
		return Catalog("equipment115", Equipment115, (Stream s) => new PvfEquipment115(s));
	}

	public PvfEquipmentOptions GetPvfEquipmentOptions()
	{
		return (PvfEquipmentOptions)instances.GetOrAdd("options", (string _) => new PvfEquipmentOptions(this));
	}

	public void Dispose()
	{
		Interlocked.CompareExchange(ref current, null, this);
		Source.Dispose();
	}

	public PvfLateLegionCatalog GetPvfLateLegions()
	{
		lock (specialContentGate)
		{
			return lateLegions ?? (lateLegions = new PvfLateLegionCatalog((string path) => Source.Read(path).ToArray(), Source.ReadCompiledTable));
		}
	}

	private static string NormalizeOption(string value)
	{
		return Regex.Replace(value.ToLowerInvariant(), "[\\x60\\[\\](){}<> _\\-]", "");
	}

	private static string NormalizeArchivePath(string path)
	{
		List<string> list = new List<string>();
		string[] array = path.Replace('\\', '/').ToLowerInvariant().Split('/');
		foreach (string text in array)
		{
			if (text == "..")
			{
				if (list.Count == 0)
				{
					throw new InvalidDataException("PVF path escapes archive");
				}
				list.RemoveAt(list.Count - 1);
			}
			else if (((text == null || text.Length != 0) && !(text == ".")) || 1 == 0)
			{
				list.Add(text);
			}
		}
		return string.Join('/', list);
	}

	public PvfMagicSealCatalog.Rule? MagicSealRule(uint item)
	{
		PvfContentRecord pvfContentRecord = Items.FindEquipment(item);
		if ((object)pvfContentRecord == null || Number(pvfContentRecord.Sections, "[random option]") <= 0)
		{
			return null;
		}
		int rarity = Number(pvfContentRecord.Sections, "[rarity]");
		int level = Number(pvfContentRecord.Sections, "[minimum level]");
		string text = NormalizeOption(Text(pvfContentRecord.Sections, "[equipment type]"));
		HashSet<string> hashSet = new HashSet<string> { text };
		Dictionary<string, string> dictionary = new Dictionary<string, string>
		{
			["cloth"] = "cl",
			["leather"] = "lt",
			["larmor"] = "la",
			["harmor"] = "ha",
			["plate"] = "mt"
		};
		Dictionary<string, string> dictionary2 = new Dictionary<string, string>
		{
			["boxglove"] = "bglove",
			["hsword"] = "lswd",
			["beamsword"] = "beamswd",
			["twinsword"] = "twinswd",
			["chakram"] = "chakraweapon"
		};
		string[] array = pvfContentRecord.Path.Split('/');
		for (int i = 0; i < array.Length; i++)
		{
			if (array[i] == "weapon" && i + 1 < array.Length)
			{
				hashSet.Add(NormalizeOption(dictionary2.GetValueOrDefault(array[i + 1], array[i + 1])));
			}
			if (dictionary.TryGetValue(array[i], out var value))
			{
				hashSet.Add(value + text);
			}
		}
		JsonElement magicSeals = MagicSeals;
		int[] array2 = null;
		foreach (string item2 in hashSet.Order<string>(StringComparer.Ordinal))
		{
			if (magicSeals.GetProperty("selection").TryGetProperty($"{rarity}:{item2}", out var value3))
			{
				array2 = (from v in value3.EnumerateArray()
					select v.GetInt32()).ToArray();
				break;
			}
		}
		JsonElement jsonElement = (from r in magicSeals.GetProperty("costs").EnumerateArray()
			where r[0].GetInt32() == rarity && r[2].GetInt32() == 1 && r[1].GetInt32() <= level
			orderby r[1].GetInt32()
			select r).LastOrDefault();
		if (array2 == null || jsonElement.ValueKind != JsonValueKind.Array)
		{
			throw new InvalidDataException($"Missing magic seal rule for {item}");
		}
		return new PvfMagicSealCatalog.Rule(rarity, level, jsonElement[3].GetUInt32(), array2);
	}

	public PvfMichaelaCatalog GetMichaela()
	{
		lock (specialContentGate)
		{
			return michaela ?? (michaela = new PvfMichaelaCatalog(Source.ReadCompiledTable));
		}
	}

	public PvfNoticeLiveContentEventCatalog GetNoticeLiveContentEvent()
	{
		lock (specialContentGate)
		{
			return noticeLiveContentEvent ?? (noticeLiveContentEvent = new PvfNoticeLiveContentEventCatalog(Source.ReadCompiledTable));
		}
	}

	public PvfGoldGameEffectCatalog GetGoldGameEffect()
	{
		lock (specialContentGate)
		{
			return goldGameEffect ?? (goldGameEffect = new PvfGoldGameEffectCatalog(Source.ReadCompiledTable));
		}
	}

	/// <summary>Read-only current-CN gold-game effect/02 structure; no effect or wire semantics implied.</summary>
	public PvfGoldGameEffect02Catalog GetGoldGameEffect02()
	{
		lock (specialContentGate)
		{
			return goldGameEffect02 ??= new PvfGoldGameEffect02Catalog(Source.ReadCompiledTable);
		}
	}

	public PvfDiregieNormalBuffCatalog GetDiregieNormalBuffs()
	{
		lock (specialContentGate)
		{
			return diregieNormalBuffs ?? (diregieNormalBuffs = new PvfDiregieNormalBuffCatalog(Source.ReadCompiledTable));
		}
	}

	/// <summary>Read-only current-CN Diregie match-buff structure; no wire semantics implied.</summary>
	public PvfDiregieMatchBuffCatalog GetDiregieMatchBuffs()
	{
		lock (specialContentGate)
		{
			return diregieMatchBuffs ?? (diregieMatchBuffs = new PvfDiregieMatchBuffCatalog(Source.ReadCompiledTable));
		}
	}

	/// <summary>Read-only current-CN Diregie match-object structure; no object behavior or wire semantics implied.</summary>
	public PvfDiregieMatchObjectCatalog GetDiregieMatchObjects()
	{
		lock (specialContentGate)
		{
			return diregieMatchObjects ?? (diregieMatchObjects = new PvfDiregieMatchObjectCatalog(Source.ReadCompiledTable));
		}
	}

	/// <summary>Read-only current-CN world-minimap warp-point structure; no navigation wire semantics implied.</summary>
	public PvfWorldMinimapWarpPointCatalog GetWorldMinimapWarpPoints()
	{
		lock (specialContentGate)
		{
			return worldMinimapWarpPoints ?? (worldMinimapWarpPoints = new PvfWorldMinimapWarpPointCatalog(Source.ReadCompiledTable));
		}
	}

	public PvfContentsOpenConditionCatalog GetContentsOpenConditions()
	{
		lock (specialContentGate)
		{
			return contentsOpenConditions ??= new PvfContentsOpenConditionCatalog(Source.ReadCompiledTable);
		}
	}

	public PvfBoosterMultiOpenCatalog GetBoosterMultiOpen()
	{
		lock (specialContentGate)
		{
			return boosterMultiOpen ??= new PvfBoosterMultiOpenCatalog(Source.ReadCompiledTable);
		}
	}

	/// <summary>Read-only current-CN New Buff Event UI structure; no event or wire semantics implied.</summary>
	public PvfNewBuffEventUiCatalog GetNewBuffEventUi()
	{
		lock (specialContentGate)
		{
			return newBuffEventUi ??= new PvfNewBuffEventUiCatalog(Source.ReadCompiledTable);
		}
	}

	/// <summary>Read-only current-CN Michaela single-object structure; no raid semantics implied.</summary>
	public PvfMichaelaSingleObjectCatalog GetMichaelaSingleObjects()
	{
		lock (specialContentGate)
		{
			return michaelaSingleObjects ??= new PvfMichaelaSingleObjectCatalog(Source.ReadCompiledTable);
		}
	}

	/// <summary>Read-only current-CN Delezie single-object structure; no raid semantics implied.</summary>
	public PvfDelezieSingleObjectCatalog GetDelezieSingleObjects()
	{
		lock (specialContentGate)
		{
			return delezieSingleObjects ??= new PvfDelezieSingleObjectCatalog(Source.ReadCompiledTable);
		}
	}

	/// <summary>Read-only parsed structure for the pinned current-CN Bleeding Mine reward-script CTP.</summary>
	/// <summary>Read-only current-CN Delezie system-notice CTP; trigger and wire semantics remain unassigned.</summary>
	public PvfDelezieRaidSystemNoticeCatalog GetDelezieRaidSystemNotices()
	{
		lock (specialContentGate)
		{
			return delezieRaidSystemNotices ??= new PvfDelezieRaidSystemNoticeCatalog(Source.ReadCompiledTable);
		}
	}
	public PvfBleedingMineRewardScriptCatalog GetBleedingMineRewardScript()
	{
		lock (specialContentGate)
		{
			return bleedingMineRewardScript ?? (bleedingMineRewardScript = new PvfBleedingMineRewardScriptCatalog(Source.ReadCompiledTable));
		}
	}

	private PvfMonsterDrops.Sources MonsterDropSources()
	{
		Documents.Index("equipment");
		IReadOnlyDictionary<int, string> source = Documents.Index("stackable");
		SortedSet<string> missing = new SortedSet<string>();
		List<long[]> list = new List<long[]>();
		string[] source2 = new string[8] { "cash/", "quest/", "recipe/", "temp/", "event/", "emblem/", "monstercard/", "monster card/" };
		int key;
		string value;
		foreach (KeyValuePair<int, string> item3 in source.OrderBy((KeyValuePair<int, string> p) => p.Key))
		{
			item3.Deconstruct(out key, out value);
			int num = key;
			string text = value;
			string normalized = text.Replace('\\', '/').ToLowerInvariant();
			if (normalized.StartsWith("stackable/", StringComparison.Ordinal))
			{
				normalized = normalized.Substring(10);
			}
			if (source2.Any((string p) => normalized.StartsWith(p, StringComparison.Ordinal)))
			{
				continue;
			}
			JsonElement? jsonElement = Items.FindStackable(num)?.Sections;
			if (jsonElement.HasValue)
			{
				int num2 = Number(jsonElement.Value, "[creation rate]");
				int num3 = Number(jsonElement.Value, "[grade]", Number(jsonElement.Value, "[minimum level]"));
				int num4 = Number(jsonElement.Value, "[rarity]");
				if (num2 > 0 && num3 >= 0 && num3 <= 255 && num4 >= 0 && num4 <= 8 && Registered(num, "generic") != 0)
				{
					list.Add(new long[4] { num, num3, num4, num2 });
				}
			}
		}
		Dictionary<uint, long[][]> dictionary = new Dictionary<uint, long[][]>();
		foreach (KeyValuePair<int, string> item4 in Documents.Index("monster"))
		{
			item4.Deconstruct(out key, out value);
			int num5 = key;
			string relative = value;
			string path = Documents.Resolve("monster", relative);
			PvfToken[] tokens;
			try
			{
				tokens = Read(path);
			}
			catch (FileNotFoundException)
			{
				missing.Add("monster-script:" + path);
				continue;
			}
			long[][] array = (from b in Blocks(tokens)
				where b.Tag == "[item]"
				select b).SelectMany<(string, PvfToken[]), long[]>(((string Tag, PvfToken[] Values) b) => Pairs(b.Values, path)).ToArray();
			if (array.Length != 0)
			{
				dictionary.Add(checked((uint)num5), array);
			}
		}
		Dictionary<int, long[][]> dictionary2 = new Dictionary<int, long[][]>();
		PvfToken[] item = Blocks(Read("etc/worlddrop.etc")).Single<(string, PvfToken[])>(((string Tag, PvfToken[] Values) b) => b.Tag == "[world drop]").Item2;
		int position = 0;
		while (position < item.Length)
		{
			int key2 = ReadDropInteger(item, ref position);
			if (ReadDropInteger(item, ref position) != 0)
			{
				throw new InvalidDataException("Unverified world drop mode");
			}
			List<long[]> list2 = new List<long[]>();
			while (true)
			{
				int num6 = ReadDropInteger(item, ref position);
				if (num6 == -1)
				{
					break;
				}
				int num7 = ReadDropInteger(item, ref position);
				if (num7 > 0)
				{
					list2.Add(new long[2]
					{
						Registered(num6, "worlddrop"),
						num7
					});
				}
			}
			if (list2.Count > 0)
			{
				dictionary2.Add(key2, list2.ToArray());
			}
		}
		Dictionary<uint, List<PvfMonsterDrops.Independent>> dictionary3 = new Dictionary<uint, List<PvfMonsterDrops.Independent>>();
		string[] array2 = new string[2] { "etc/independent_drop.etc", "etc/independent_drop_card.etc" };
		foreach (string text2 in array2)
		{
			PvfToken[] array3 = DropBlock(Read(text2), "[independent drop]");
			int position2 = 0;
			while (position2 < array3.Length)
			{
				int[] array4 = new int[17];
				for (int num8 = 0; num8 < array4.Length; num8++)
				{
					array4[num8] = ReadDropInteger(array3, ref position2);
				}
				int num9 = array4[0];
				bool flag = (uint)num9 <= 1u;
				bool flag2 = !flag;
				if (!flag2)
				{
					int num10 = array4[16];
					bool flag3 = (((uint)num10 <= 1u || (uint)(num10 - 3) <= 2u) ? true : false);
					flag2 = !flag3;
				}
				if (flag2 || array4[3..13].Any((int v) => v < 0))
				{
					throw new InvalidDataException("Unverified independent drop form in " + text2);
				}
				num9 = array4[16];
				flag2 = ((num9 == 1 || (uint)(num9 - 4) <= 1u) ? true : false);
				long[][] pool = (long[][])(flag2 ? ((Array)Pairs(DropBlockAt(array3, ref position2, "[list]"), text2)) : ((Array)Array.Empty<long[]>()));
				List<int> list3 = new List<int>();
				while (position2 < array3.Length && array3[position2].Text == "[replace list]")
				{
					PvfToken[] array5 = DropBlockAt(array3, ref position2, "[replace list]");
					int position3 = 1;
					if (array5.Length < 2 || array5[0].Text != "[dungeon condition]")
					{
						throw new InvalidDataException("Unknown independent replacement condition");
					}
					int num11 = ReadDropInteger(array5, ref position3);
					if (num11 <= 0 || num11 > array5.Length - position3)
					{
						throw new InvalidDataException("Invalid replacement dungeon count");
					}
					for (int num12 = 0; num12 < num11; num12++)
					{
						list3.Add(ReadDropInteger(array5, ref position3));
					}
					missing.Add("challenge-replacement:" + string.Join(',', list3));
				}
				uint item2 = Registered(array4[2], text2);
				uint key3 = checked((uint)array4[1]);
				if (!dictionary3.TryGetValue(key3, out var value2))
				{
					dictionary3.Add(key3, value2 = new List<PvfMonsterDrops.Independent>());
				}
				value2.Add(new PvfMonsterDrops.Independent(array4[0], item2, array4[3..8], array4[8..13], array4[13], array4[14], array4[15], pool, list3.ToArray()));
			}
		}
		return new PvfMonsterDrops.Sources(list.ToArray(), dictionary, dictionary3.ToDictionary((KeyValuePair<uint, List<PvfMonsterDrops.Independent>> p) => p.Key, (KeyValuePair<uint, List<PvfMonsterDrops.Independent>> p) => p.Value.ToArray()), dictionary2, missing.ToArray());
		long[][] Pairs(PvfToken[] array6, string origin)
		{
			if (array6.Length % 2 != 0 || array6.Any((PvfToken t) => t.Kind != 0))
			{
				throw new InvalidDataException("Malformed drop pool: " + origin);
			}
			return (from r in array6.Chunk(2)
				where r[1].Bits > 0
				select new long[2]
				{
					Registered(r[0].Bits, origin),
					r[1].Bits
				}).ToArray();
		}
		uint Registered(int id, string origin)
		{
			return RegisteredGroundDrop(id, origin, missing);
		}
	}

	private static int ReadDropInteger(PvfToken[] tokens, ref int position)
	{
		if (position >= tokens.Length || tokens[position].Kind != 0)
		{
			throw new InvalidDataException("Missing drop integer");
		}
		return tokens[position++].Bits;
	}

	private static PvfToken[] DropBlock(PvfToken[] tokens, string tag)
	{
		int i = Array.FindIndex(tokens, (PvfToken t) => t.Kind == 3 && t.Text == tag);
		if (i < 0)
		{
			throw new InvalidDataException("Missing drop block " + tag);
		}
		return DropBlockAt(tokens, ref i, tag);
	}

	private static PvfToken[] DropBlockAt(PvfToken[] tokens, ref int i, string tag)
	{
		if (i >= tokens.Length || tokens[i++].Text != tag)
		{
			throw new InvalidDataException("Missing drop block " + tag);
		}
		string text = "[/" + tag.Substring(1);
		int num = i;
		while (i < tokens.Length && tokens[i].Text != text)
		{
			i++;
		}
		if (i == tokens.Length)
		{
			throw new InvalidDataException("Unclosed drop block " + tag);
		}
		return tokens[num..i++];
	}

	public PvfOptionSystemsCatalog GetPvfOptionSystems()
	{
		return (PvfOptionSystemsCatalog)instances.GetOrAdd("option-systems", (string _) => new PvfOptionSystemsCatalog(OptionSystems));
	}

	/// <summary>装备变更属性表（changeability）：惰性全量解析，供变更属性 handler 使用。</summary>
	public Cn115ChangeAbilityCatalog GetChangeAbilities()
	{
		return (Cn115ChangeAbilityCatalog)instances.GetOrAdd("changeability", (string _) => Cn115ChangeAbilityCatalog.ParseAll(Source, null));
	}

	public PvfShieldWarehouseCatalog GetShieldWarehouse()
	{
		return shieldWarehouse ?? (shieldWarehouse = new PvfShieldWarehouseCatalog(Source.Read("etc/character/knight/shieldwindownewdata.etc"), (uint id) => (object)Items.FindEquipment(id) != null));
	}

	public PvfAzureMainCatalog GetAzureMain()
	{
		lock (specialContentGate)
		{
			return azureMain ?? (azureMain = new PvfAzureMainCatalog(Source.Read, Documents.Index("dungeon")));
		}
	}

	public PvfAzureMainRewards GetAzureMainRewards()
	{
		lock (specialContentGate)
		{
			return azureMainRewards ?? (azureMainRewards = new PvfAzureMainRewards(Source.Read, (uint id) => Items.FindEquipment(checked((int)id))));
		}
	}

	public PvfAsrahanLibraryRewards GetAsrahanScriptoriumRewards()
	{
		lock (specialContentGate)
		{
			return asrahanScriptoriumRewards ?? (asrahanScriptoriumRewards = new PvfAsrahanLibraryRewards(Source.Read, (uint id) => Items.FindEquipment(id), (uint id) => Items.FindStackable(id), "contents/2024/asrahanscriptorium/dungeon/100003899_asrahanscriptorium.dgn"));
		}
	}

	public PvfAsrahanScriptoriumCatalog GetAsrahanScriptorium()
	{
		lock (specialContentGate)
		{
			return asrahanScriptorium ?? (asrahanScriptorium = new PvfAsrahanScriptoriumCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), Documents.Index("worldmap").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("worldmap", p.Value)), Source.Fingerprint));
		}
	}

	public PvfAsrahanLibraryRewards GetAsrahanLibraryRewards()
	{
		lock (specialContentGate)
		{
			return asrahanLibraryRewards ?? (asrahanLibraryRewards = new PvfAsrahanLibraryRewards(Source.Read, (uint id) => Items.FindEquipment(id), (uint id) => Items.FindStackable(id)));
		}
	}

	public PvfAsrahanLibraryCatalog GetAsrahanLibrary()
	{
		lock (specialContentGate)
		{
			return asrahanLibrary ?? (asrahanLibrary = new PvfAsrahanLibraryCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), Documents.Index("dungeon"), Documents.Index("worldmap").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("worldmap", p.Value)), Source.Fingerprint));
		}
	}

	public PvfAsrahanPreCatalog GetAsrahanPre()
	{
		lock (specialContentGate)
		{
			return asrahanPre ?? (asrahanPre = new PvfAsrahanPreCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), (string value) => new PvfStringTable(Documents).Expand(value), Source.Fingerprint));
		}
	}

	public PvfGraveCatalog GetGrave()
	{
		lock (specialContentGate)
		{
			return grave ?? (grave = new PvfGraveCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), Documents.Index("worldmap").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("worldmap", p.Value)), Source.Fingerprint));
		}
	}

	public PvfDazzlementCatalog GetDazzlement()
	{
		lock (specialContentGate)
		{
			return dazzlement ?? (dazzlement = new PvfDazzlementCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), Documents.Index("map"), Documents.Index("worldmap").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("worldmap", p.Value)), (int id) => (!Documents.Index("equipment").TryGetValue(id, out var value)) ? Documents.Resolve("stackable", Documents.Index("stackable")[id]) : Documents.Resolve("equipment", value), Source.Fingerprint));
		}
	}

	public PvfOriginCatalog GetOrigin()
	{
		lock (specialContentGate)
		{
			return origin ?? (origin = new PvfOriginCatalog(Source.Read, Source.ReadRaw, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), Documents.Index("worldmap").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("worldmap", p.Value)), Source.Fingerprint));
		}
	}

	public PvfInflorescenceCatalog GetInflorescence()
	{
		lock (specialContentGate)
		{
			return inflorescence ?? (inflorescence = new PvfInflorescenceCatalog(Source.Read, Source.ReadRaw, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), Documents.Index("dungeon"), Documents.Index("monster"), Documents.Index("worldmap").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("worldmap", p.Value)), (int id) => Items.FindStackable(id), (int id) => Items.FindEquipment(id), Source.Fingerprint));
		}
	}

	public PvfGriefCatalog GetGrief()
	{
		lock (specialContentGate)
		{
			return grief ?? (grief = new PvfGriefCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), Documents.Index("map"), Documents.Index("worldmap").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("worldmap", p.Value)), Source.Fingerprint));
		}
	}

	public PvfSpiritHeavenCatalog GetSpiritHeaven()
	{
		lock (specialContentGate)
		{
			return spiritHeaven ?? (spiritHeaven = new PvfSpiritHeavenCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), Documents.Index("dungeon"), Documents.Index("worldmap").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("worldmap", p.Value)), Source.Fingerprint));
		}
	}

	public PvfArbitratorRewards GetArbitratorRewards()
	{
		lock (specialContentGate)
		{
			return arbitratorRewards ?? (arbitratorRewards = new PvfArbitratorRewards(GetArbitrator(), Source.Read, (uint id) => Items.FindEquipment(id), (uint id) => Items.FindStackable(id)));
		}
	}

	public PvfArbitratorCatalog GetArbitrator()
	{
		lock (specialContentGate)
		{
			return arbitrator ?? (arbitrator = new PvfArbitratorCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), Documents.Index("dungeon"), Documents.Index("worldmap").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("worldmap", p.Value)), Source.Fingerprint));
		}
	}

	public PvfStormCatalog GetStorm()
	{
		lock (specialContentGate)
		{
			return storm ?? (storm = new PvfStormCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), Documents.Index("dungeon"), Documents.Index("worldmap").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("worldmap", p.Value)), Source.Fingerprint));
		}
	}

	public PvfDungeonTownGates GetStormGates()
	{
		lock (specialContentGate)
		{
			return stormGates ?? (stormGates = new PvfDungeonTownGates(Documents.Index("town").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("town", p.Value)), Source.Read));
		}
	}

	public PvfWatcherCatalog GetWatcher()
	{
		lock (specialContentGate)
		{
			return watcher ?? (watcher = new PvfWatcherCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), Documents.Index("dungeon"), Documents.Index("monster"), Documents.Index("worldmap").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("worldmap", p.Value))));
		}
	}

	public PvfWatcherRewards GetWatcherRewards()
	{
		lock (specialContentGate)
		{
			return watcherRewards ?? (watcherRewards = new PvfWatcherRewards(GetWatcher(), Source.Read("etc/helldropepicitemtable.etc"), (int id) => Documents.Resolve("monster", Documents.Index("monster")[id]), (uint id) => Items.FindEquipment(id), (uint id) => Items.FindStackable(id)));
		}
	}

	public PvfDungeonTownGates GetWatcherGates()
	{
		lock (specialContentGate)
		{
			return watcherGates ?? (watcherGates = new PvfDungeonTownGates(Documents.Index("town").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("town", p.Value)), Source.Read));
		}
	}

	public PvfAssaultCatalog GetAssault()
	{
		lock (specialContentGate)
		{
			return assault ?? (assault = new PvfAssaultCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), Documents.Index("worldmap").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("worldmap", p.Value))));
		}
	}

	public PvfDungeonTownGates GetAssaultGates()
	{
		lock (specialContentGate)
		{
			return assaultGates ?? (assaultGates = new PvfDungeonTownGates(Documents.Index("town").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("town", p.Value)), Source.Read, GetAssault().World));
		}
	}

	public PvfRubyCurseCatalog GetRubyCurse()
	{
		lock (specialContentGate)
		{
			return rubyCurse ?? (rubyCurse = new PvfRubyCurseCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id])));
		}
	}

	public PvfDungeonTownGates GetRubyCurseGates()
	{
		lock (specialContentGate)
		{
			return rubyCurseGates ?? (rubyCurseGates = new PvfDungeonTownGates(Documents.Index("town").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("town", p.Value)), Source.Read, GetRubyCurse().World));
		}
	}

	public PvfDungeonTownGates GetTayberrsGates()
	{
		lock (specialContentGate)
		{
			return tayberrsGates ?? (tayberrsGates = new PvfDungeonTownGates(Documents.Index("town").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("town", p.Value)), Source.Read, GetTayberrs().World));
		}
	}

	public PvfTayberrsCatalog GetTayberrs()
	{
		lock (specialContentGate)
		{
			return tayberrs ?? (tayberrs = new PvfTayberrsCatalog(Source.Read, (int id) => (!Documents.Index("dungeon").TryGetValue(id, out var value) || !Source.Contains(Documents.Resolve("dungeon", value))) ? null : Documents.Resolve("dungeon", value)));
		}
	}

	public PvfBlackPurgatoryCatalog GetBlackPurgatory()
	{
		lock (specialContentGate)
		{
			return blackPurgatory ?? (blackPurgatory = new PvfBlackPurgatoryCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id])));
		}
	}

	public PvfSingleDungeonCatalog GetSingleDungeons()
	{
		lock (specialContentGate)
		{
			return singleDungeons ?? (singleDungeons = new PvfSingleDungeonCatalog(Source.Read("etc/dungeonetc/dungeonincountinfo.etc")));
		}
	}

	public PvfOculusCatalog GetOculus()
	{
		lock (specialContentGate)
		{
			return oculus ?? (oculus = new PvfOculusCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id])));
		}
	}

	public PvfSemiraidCatalog GetEvildomWar()
	{
		lock (specialContentGate)
		{
			return evildomWar ?? (evildomWar = new PvfSemiraidCatalog(PvfSemiraidCatalog.Family.EvildomWar, Source.Read("etc/semiraid/evildomwar/evildomwar.etc")));
		}
	}

	public PvfSemiraidCatalog GetExile()
	{
		lock (specialContentGate)
		{
			return exile ?? (exile = new PvfSemiraidCatalog(PvfSemiraidCatalog.Family.Exile, Source.Read("etc/semiraid/mtrangeofexile/mtrangeofexile.cos")));
		}
	}

	public bool IsRaidGroundDisabled(uint dungeon)
	{
		lock (specialContentGate)
		{
			return (raidGroundDisabledDungeons ?? (raidGroundDisabledDungeons = (from id in (from d in Enum.GetValues<PvfRaidKind>().SelectMany((PvfRaidKind kind) => GetPvfRaid(kind).Variants).SelectMany((RaidRules.Variant v) => v.Phases)
						.SelectMany((RaidRules.Phase p) => p.Dungeons)
					select (uint)d.Id).Concat(from d in GetPvfModernRaids().Entries.Values.SelectMany((PvfModernRaidCatalog.Entry r) => r.Phases.Concat(r.HardPhases)).SelectMany((PvfModernRaidCatalog.Phase p) => p.Dungeons)
					select (uint)d.Index).Concat(from l in GetPvfModernRaids().Entries.Values.SelectMany((PvfModernRaidCatalog.Entry r) => r.Locations.Concat(r.Phases.Concat(r.HardPhases).SelectMany((PvfModernRaidCatalog.Phase p) => p.Locations)))
					select (uint)l.DungeonIndex)
				where id != 0
				select id).ToHashSet())).Contains(dungeon);
		}
	}

	public bool IsContentGroundRecipe(uint item)
	{
		PvfContentRecord pvfContentRecord = Items.FindStackable(checked((int)item));
		bool flag = (object)pvfContentRecord != null;
		if (flag)
		{
			string type = PvfStackableInventoryRules.Read(pvfContentRecord).Type;
			bool flag2 = ((type == "[booster]" || type == "[booster random]") ? true : false);
			flag = flag2;
		}
		return flag;
	}

	public bool HasSpecialGroundDrops(uint dungeon)
	{
		lock (specialContentGate)
		{
			return !IsRaidGroundDisabled(dungeon) && (specialGroundDungeons ?? (specialGroundDungeons = (from i in PvfSpecialFields.Blocks(Source.Read("etc/dungeondropinfo.cos"), "dungeon").SelectMany((IReadOnlyList<PvfToken> b) => PvfSpecialFields.Integers(b, "index"))
				select checked((uint)i)).ToHashSet())).Contains(dungeon);
		}
	}

	public PvfSpecialGroundDrops GetSpecialGroundDrops(uint dungeon, string channel = "dgn_normal")
	{
		lock (specialContentGate)
		{
			if (specialGroundDrops.TryGetValue((dungeon, channel), out PvfSpecialGroundDrops value))
			{
				return value;
			}
			return specialGroundDrops[(dungeon, channel)] = new PvfSpecialGroundDrops(dungeon, Source.Read, IsWeapon, IsNamed, channel);
		}
		bool IsNamed(uint monster)
		{
			lock (specialContentGate)
			{
				if (namedDropMonsters.TryGetValue(monster, out var value2))
				{
					return value2;
				}
				string path = Documents.Resolve("monster", Documents.Index("monster")[checked((int)monster)]);
				return namedDropMonsters[monster] = Source.Read(path).Any((PvfToken t) => t.Kind == 3 && t.Text == "[pseudo boss]");
			}
		}
		bool IsWeapon(uint item)
		{
			return Text((Items.FindEquipment(checked((int)item)) ?? throw new InvalidDataException("Missing special ground equipment: " + item)).Sections, "[equipment type]") == "[weapon]";
		}
	}

	public PvfWhiteCloudCatalog GetWhiteCloud()
	{
		lock (specialContentGate)
		{
			return whiteCloud ?? (whiteCloud = new PvfWhiteCloudCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), GetHigherDungeonAdmission()));
		}
	}

	public PvfSolidarisCatalog GetSolidaris()
	{
		lock (specialContentGate)
		{
			return solidaris ?? (solidaris = new PvfSolidarisCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), GetHigherDungeonAdmission()));
		}
	}

	public PvfNoblesseDuskCatalog GetNoblesseDusk()
	{
		lock (specialContentGate)
		{
			return noblesseDusk ?? (noblesseDusk = new PvfNoblesseDuskCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), GetHigherDungeonAdmission()));
		}
	}

	public PvfNoblesseCodeCatalog GetNoblesseCode()
	{
		lock (specialContentGate)
		{
			return noblesseCode ?? (noblesseCode = new PvfNoblesseCodeCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), GetHigherDungeonAdmission()));
		}
	}

	public PvfCastleCatalog GetDestroyedCastle()
	{
		lock (specialContentGate)
		{
			return destroyedCastle ?? (destroyedCastle = new PvfCastleCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), GetHigherDungeonAdmission()));
		}
	}

	public PvfHigherDungeonAdmission GetHigherDungeonAdmission()
	{
		lock (specialContentGate)
		{
			return higherAdmission ?? (higherAdmission = new PvfHigherDungeonAdmission(Source.Read));
		}
	}

	public PvfMeisterCatalog GetMeister()
	{
		lock (specialContentGate)
		{
			return meister ?? (meister = new PvfMeisterCatalog(Source.Read, (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id]), GetHigherDungeonAdmission()));
		}
	}

	public PvfTotalWarCatalog GetTotalWar()
	{
		lock (specialContentGate)
		{
			return totalWar ?? (totalWar = new PvfTotalWarCatalog((string path) => Source.Read(path), (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id])));
		}
	}

	public PvfRaidAuctionRules GetPvfRaidAuctionRules()
	{
		lock (specialContentGate)
		{
			return raidAuction ?? (raidAuction = new PvfRaidAuctionRules(Source.ReadText("contents/2021/ozma_raid/etc/biddingsystem.cos")));
		}
	}

	public PvfRaidRewardsCatalog GetPvfRaidRewards()
	{
		lock (specialContentGate)
		{
			return raidRewards ?? (raidRewards = new PvfRaidRewardsCatalog((string path) => Source.Read(path).ToArray()));
		}
	}

	public PvfContentRewardPools GetContentRewardPools()
	{
		lock (specialContentGate)
		{
			return rewardPools ?? (rewardPools = new PvfContentRewardPools((uint id) => Items.FindStackable(checked((int)id)), Source.Read));
		}
	}

	public PvfDungeonPotionCatalog GetDungeonPotions()
	{
		lock (specialContentGate)
		{
			return dungeonPotions ?? (dungeonPotions = new PvfDungeonPotionCatalog(Source.Read("etc/stackabledungeonlimit.etc").ToArray()));
		}
	}

	public PvfTournamentRule GetTournamentRule(int dungeon)
	{
		return (PvfTournamentRule)instances.GetOrAdd($"tournament:{dungeon}", _ => PvfTournamentRuleParser.Read(Documents, dungeon));
	}

	public PvfRaidDirectoryCatalog GetPvfRaidDirectory()
	{
		lock (specialContentGate)
		{
			return raidDirectory ?? (raidDirectory = new PvfRaidDirectoryCatalog((string path) => Source.Read(path).ToArray()));
		}
	}

	public PvfModernRaidCatalog GetPvfModernRaids()
	{
		lock (specialContentGate)
		{
			return modernRaids ?? (modernRaids = new PvfModernRaidCatalog((string path) => Source.Read(path).ToArray(), GetPvfRaidDirectory().Entries.Values, () => new PvfBakalNavigation((string path) => Source.Read(path), (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id])), (PvfModernRaidCatalog.Entry entry) => new PvfBakalEncounters(entry, (string path) => Source.Read(path), (string kind, int id) => Documents.Resolve(kind, Documents.Index(kind)[id])), GetPvfRaidRewards().Fingerprint + GetPvfRaidAuctionRules().Fingerprint, GetDungeonPotions(), Source.ReadCompiledTable, () => Source.Paths("contents/2025/inaeduskwar/", ".act"), AuthoredModernRaids()));
		}
	}

	/// <summary>
	/// 不在 etc/raid/raid.lst 里、但客户端以独立内容包发布的现代 raid（2026 米歇尔攻坚战 = 15）。
	/// 数据源是编译表，不能走 PvfModernRaidCatalog 的 token 解析，所以由 PvfMichaelaRaid 直接构造 Entry。
	/// </summary>
	private IEnumerable<PvfModernRaidCatalog.Entry> AuthoredModernRaids()
	{
		PvfMichaelaRaid? raid = GetPvfMichaelaRaid();
		if (raid == null)
		{
			yield break;
		}
		yield return raid.Entry;
	}

	public PvfMichaelaRaid? GetPvfMichaelaRaid()
	{
		lock (specialContentGate)
		{
			if (!michaelaRaidProbed)
			{
				michaelaRaidProbed = true;
				if (Source.Contains(PvfMichaelaRaid.NormalPath))
				{
					try
					{
						michaelaRaid = new PvfMichaelaRaid(Source.ReadCompiledTable);
					}
					catch (InvalidDataException ex)
					{
						Console.Error.WriteLine("[pvf] 米歇尔攻坚战入口表不可用，raid 15 不注册：" + ex.Message);
					}
				}
			}
			return michaelaRaid;
		}
	}

	public PvfLegionCatalog GetPvfLegions()
	{
		lock (specialContentGate)
		{
			return legions ?? (legions = new PvfLegionCatalog((string path) => Source.Read(path).ToArray(), GetPvfLateLegions()));
		}
	}

	public PvfSpecialChannelCatalog GetPvfSpecialChannels()
	{
		lock (specialContentGate)
		{
			return specialChannels ?? (specialChannels = new PvfSpecialChannelCatalog((string path) => Source.Read(path).ToArray()));
		}
	}

	public PvfSpecialChannelRooms GetPvfSpecialChannelRooms()
	{
		PvfSpecialChannelCatalog pvfSpecialChannels = GetPvfSpecialChannels();
		lock (specialContentGate)
		{
			return specialChannelRooms ?? (specialChannelRooms = new PvfSpecialChannelRooms(Source.Read("etc/clientchannelinfo.etc"), pvfSpecialChannels, TownGate));
		}
	}

	public PvfRewardOptionCatalog GetPvfRewardOptions()
	{
		lock (specialContentGate)
		{
			return rewardOptions ?? (rewardOptions = new PvfRewardOptionCatalog((string path) => Source.Read(path).ToArray()));
		}
	}

	public PvfContentRewardRecipe GetContentRewardRecipe(uint id)
	{
		lock (specialContentGate)
		{
			if (contentRewardRecipes.TryGetValue(id, out PvfContentRewardRecipe value))
			{
				return value;
			}
			return contentRewardRecipes[id] = new PvfContentRewardRecipe(Items.FindStackable(checked((int)id)) ?? throw new InvalidDataException("Missing content reward recipe: " + id));
		}
	}

	public PvfRaidCatalog GetPvfRaid(PvfRaidKind kind)
	{
		lock (specialContentGate)
		{
			if (raids.TryGetValue(kind, out PvfRaidCatalog value))
			{
				return value;
			}
			return raids[kind] = new PvfRaidCatalog(kind, (string path) => Source.Read(path).ToArray(), Documents.Index("dungeon").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("dungeon", p.Value)), Documents.Index("map").ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => Documents.Resolve("map", p.Value)), (int id) => Documents.Index("stackable").ContainsKey(id) || Documents.Index("equipment").ContainsKey(id), Source.ReadText);
		}
	}

	// [SERVER_POLICY] Current CN region/arcade_purifymaleficenergy.rgn declares
	// town-list value 201, while list/town.lst omits this runtime event town.
	// Keep the authored town script as an explicitly anchored runtime resource;
	// do not infer other unindexed town IDs from region files.
	private static readonly (int Town, string Relative)[] AnchoredRuntimeTownScripts = new (int, string)[3]
	{
		(194, "town/awakening_2.twn"),
		(195, "town/awakening_3.twn"),
		(201, "town/arcade_purifymaleficenergy.twn")
	};

	private IEnumerable<(int Town, string Relative)> TownScriptPaths()
	{
		IReadOnlyDictionary<int, string> indexed = Documents.Index("town");
		foreach (var (town, relative) in indexed)
		{
			yield return (Town: town, Relative: relative);
		}
		foreach (var (town, relative) in AnchoredRuntimeTownScripts)
		{
			string normalized = NormalizeTownPath(relative);
			if (indexed.TryGetValue(town, out string indexedPath))
			{
				if (NormalizeTownPath(indexedPath) != normalized)
				{
					throw new InvalidDataException($"Conflicting PVF town resource for anchored runtime town {town}");
				}
				continue;
			}
			var pathOwner = indexed.FirstOrDefault((KeyValuePair<int, string> pair) => NormalizeTownPath(pair.Value) == normalized);
			if (pathOwner.Value != null)
			{
				throw new InvalidDataException($"Anchored PVF town resource {relative} is indexed under unexpected town {pathOwner.Key}");
			}
			if (!Source.Contains(normalized))
			{
				throw new FileNotFoundException("Missing anchored runtime town resource " + normalized);
			}
			yield return (Town: town, Relative: normalized);
		}
	}

	private static string NormalizeTownPath(string path)
	{
		return path.Replace('\\', '/').Trim('/').ToLowerInvariant();
	}

	private IEnumerable<(int Town, int Area, PvfToken[] Tokens)> TownAreas()
	{
		foreach (var (town, relative) in TownScriptPaths())
		{
			foreach (var (area, tokens) in TownAreas(Read(Documents.Resolve("town", relative))))
			{
				yield return (Town: town, Area: area, Tokens: tokens);
			}
		}
	}

	private static IEnumerable<(int Area, PvfToken[] Tokens)> TownAreas(PvfToken[] tokens)
	{
		for (int i = 0; i < tokens.Length; i++)
		{
			if (tokens[i].Kind == 3 && tokens[i].Text == "[area]")
			{
				int end = Array.FindIndex(tokens, i + 1, (PvfToken t) => t.Kind == 3 && t.Text == "[/area]");
				if (end < 0)
				{
					throw new InvalidDataException("Unclosed PVF town area");
				}
				if (end > i + 2 && tokens[i + 1].Kind == 0 && tokens[i + 2].Kind == 6)
				{
					yield return (Area: tokens[i + 1].Bits, Tokens: tokens[(i + 1)..end]);
				}
				i = end;
			}
		}
	}

	public (int X, int Y)? TownGate(int town, int area)
	{
		string? relative = TownScriptPaths().Where((ValueTuple<int, string> script) => script.Item1 == town).Select((ValueTuple<int, string> script) => script.Item2).SingleOrDefault();
		if (relative == null)
		{
			return null;
		}
		PvfToken[] block = (from a in TownAreas(Read(Documents.Resolve("town", relative)))
			where a.Area == area
			select a.Tokens).SingleOrDefault();
		if (block == null)
		{
			return null;
		}
		int[] array = Enumerable.Range(0, block.Length).Where(delegate(int i)
		{
			byte kind = block[i].Kind;
			return ((kind == 3 || kind == 6) ? true : false) && block[i].Text == "[gate]";
		}).ToArray();
		if (array.Length == 0)
		{
			return null;
		}
		int num = array[0];
		bool flag = array.Length != 1 || num + 2 >= block.Length || !block[num + 1].IsInteger || !block[num + 2].IsInteger;
		if (!flag)
		{
			int bits = block[num + 1].Bits;
			bool flag2 = ((bits < 0 || bits > 65535) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			int bits = block[num + 2].Bits;
			bool flag2 = ((bits < 0 || bits > 65535) ? true : false);
			flag3 = flag2;
		}
		if (flag3)
		{
			throw new InvalidDataException($"Invalid town gate {town}/{area}");
		}
		return (block[num + 1].Bits, block[num + 2].Bits);
	}

	private static JsonElement Fields(IEnumerable<PvfToken> tokens)
	{
		return PvfDocuments.Sections(Element(tokens.Select((PvfToken t) => new object[2]
		{
			t.Kind,
			PvfDocuments.Value(t)
		})));
	}

	public PvfPassEvents PassEvents(PvfStringTable strings)
	{
		// v2：2763 之外再解析 2764 / 2765 两期（chn_passEventSecond / Third.ctp），三期间只差活动期与奖励表。
		return Cached("pass-events-v4", delegate
		{
			PvfActivityCatalog catalog = Activities(strings);
			IReadOnlyDictionary<int, string> dictionary = new Dictionary<int, string>();
			try
			{
				string text = Path(PvfPassEvents.System);
				if (text != null)
				{
					dictionary = PvfPassEventParser.System(new PvfCtpTable(Source.ReadRaw(text)));
				}
			}
			catch (InvalidDataException)
			{
			}
			catch (FileNotFoundException)
			{
			}
			List<PvfPassEvent> list = new List<PvfPassEvent>();
			foreach (int season in PvfPassEvents.Seasons)
			{
				try
				{
					string text2 = Path(season);
					if (text2 != null)
					{
						list.Add(PvfPassEventParser.Pass(season, text2, new PvfCtpTable(Source.ReadRaw(text2)), dictionary.GetValueOrDefault(season), strings.Find));
					}
				}
				catch (InvalidDataException)
				{
					// 单期损坏不影响其它期：解析器的不变量会在这里拦住，空的 Passes 由调用方按 null 处理。
				}
				catch (FileNotFoundException)
				{
				}
			}
			return new PvfPassEvents(list.ToArray());
		}).Deserialize<PvfPassEvents>(JsonOptions) ?? throw new InvalidDataException("Missing PVF pass events");
		string? Path(int id)
		{
			string text = Activities(strings).FindCn(id)?.Path.ToLowerInvariant();
			if (text == null || !Source.Contains(text))
			{
				return null;
			}
			return text;
		}
	}

	public QuestAdventureProfile WisdomScene(PvfAdventureTemplates templates, int map)
	{
		return new PvfAdventureBuilder(this, templates).WisdomScene(GetWisdom(), map);
	}

	public PvfWisdomCatalog GetWisdom()
	{
		return wisdom ?? (wisdom = new PvfWisdomCatalog(this));
	}
}

