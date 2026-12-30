using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Wisdom(PvfGameContent content, PvfAdventureTemplates templates, SqliteInventoryStore store, SqliteCharacterStore characters, Cn115Inventory inventory, Cn115BootstrapOptions options)
{
	public sealed record Prepared(QuestAdventureProfile Profile, WisdomRun Run, Cn115EquipmentPayment.Plan Payment, CharacterFatigueConsumption Fatigue);

	private readonly ConcurrentDictionary<int, QuestAdventureProfile> scenes = new ConcurrentDictionary<int, QuestAdventureProfile>();

	public PvfWisdomCatalog Catalog { get; } = content.GetWisdom();

	public PvfDungeonTownGates Gates { get; } = new PvfDungeonTownGates(content.Documents.Index("town").ToDictionary<KeyValuePair<int, string>, int, string>((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => content.Documents.Resolve("town", p.Value)), content.Source.Read);

	public Cn115GmDropRules? GmDrops { get; init; }

	public SqliteWishStore? Wishes { get; init; }

	public QuestAdventureProfile Scene(int map)
	{
		return scenes.GetOrAdd(map, (int m) => content.WisdomScene(templates, m));
	}

	public Prepared Prepare(GameConnectionState connection, CharacterRecord player, byte difficulty, Cn115Fatigue fatigue, Random random, DateTimeOffset now)
	{
		options.Wisdom.Validate();
		if (!player.TutorialCompleted || player.Level < Catalog.Level || !Catalog.Difficulties.Contains(difficulty))
		{
			throw Bad("level/difficulty");
		}
		IReadOnlyList<uint> completed = characters.CompletedQuests(player.AccountId, player.Id);
		if (!Catalog.Gates.Any((PvfWisdomCatalog.Gate g) => g.Quests.All((int q) => completed.Contains((uint)q)) && Gates.Allows(g.World, connection.QuestTownId ?? player.TownId, connection.QuestTownId.HasValue ? connection.QuestTownArea : player.AreaId, player.Level, completed)))
		{
			throw Bad("town/prerequisites");
		}
		DropRateState dropRateState = GmDrops?.Read();
		Cn115EquipmentPayment.Plan payment = Payment(player, dropRateState?.Access.FreeEntryMaterials ?? false, now);
		CharacterFatigueConsumption fatigue2 = checked(fatigue.QuoteMinimum(player.AccountId, player.Id, (ushort)Catalog.Fatigue, (ushort)Catalog.MinimumFatigue, now)) ?? throw Bad("fatigue");
		DungeonDropProfile dungeonDropProfile = dropRateState?.Profile((uint)Catalog.Dungeon, difficulty);
		WisdomRewardRates wisdomRewardRates;
		if ((object)dungeonDropProfile != null && dungeonDropProfile.Custom)
		{
			WisdomRewardRates wisdom = dungeonDropProfile.Wisdom;
			if ((object)wisdom != null)
			{
				wisdomRewardRates = wisdom;
				goto IL_0185;
			}
		}
		wisdomRewardRates = options.Wisdom.Rewards;
		goto IL_0185;
		IL_0185:
		WisdomRewardRates wisdomRewardRates2 = Cn115StampTourEffects.Wisdom(wisdomRewardRates, Cn115StampTourEffects.Active(connection, 1341, Catalog.Dungeon));
		wisdomRewardRates2.Validate();
		Dictionary<int, decimal> configured = (((object)dungeonDropProfile != null && dungeonDropProfile.Custom) ? dungeonDropProfile.GroundEquipmentItems : null);
		long num = random.NextInt64(100000000L);
		byte b = (byte)(((decimal)num < wisdomRewardRates2.MythicPercent * 1000000m) ? 7 : (((decimal)num < (wisdomRewardRates2.MythicPercent + wisdomRewardRates2.EpicPercent) * 1000000m) ? 4 : 0));
		long[][] pool = Cn115GmDropRules.ItemPool((b == 7) ? Catalog.Mythic : Catalog.Epic, configured);
		uint num2 = b switch
		{
			7 => PvfMonsterDrops.Choose(pool, random), 
			0 => 0u, 
			_ => ChooseEpic(pool, Wishes?.Read(player.AccountId, player.Id).SelectMany((uint[] g) => g).ToArray() ?? Array.Empty<uint>(), wisdomRewardRates2.WishEpicPercent, random), 
		};
		if (num2 == 0)
		{
			b = 0;
		}
		List<byte[]> list = new List<byte[]>();
		if (num2 != 0)
		{
			list.Add(inventory.NewGroundState(num2, 1u, random));
		}
		foreach (PvfContentRewardRecipe.Selection item in Cn115GmDropRules.Materials(wisdomRewardRates2.Materials, random))
		{
			if ((object)content.Items.FindStackable(item.Item) == null)
			{
				throw Bad("material policy");
			}
			for (uint num3 = 0u; num3 < item.Count; num3++)
			{
				list.Add(inventory.NewGroundState(item.Item, 1u, random));
			}
		}
		int map = Catalog.Maps[random.Next(Catalog.Maps.Length)];
		LegacyHellRun legacyHellRun = new LegacyHellRun(new PvfLegacyHellCatalog.Route(Catalog.Dungeon, map, Catalog.X, Catalog.Y, Catalog.Cost, LocalCost: false), Catalog.Waves(map, b == 7, random), 0);
		QuestAdventureProfile profile = legacyHellRun.Populate(Scene(map).SelectDifficulty(difficulty));
		byte rarity = b switch
		{
			4 => 3, 
			7 => 6, 
			_ => 0, 
		};
		return new Prepared(profile, new WisdomRun(legacyHellRun, (uint)Catalog.ClearActor, rarity, list.ToArray(), ArbitratorCn115.PreparedDrop(rarity, Convert.FromHexString(options.Wisdom.PreviewReservedHex))), payment, fatigue2);
	}

	private Cn115EquipmentPayment.Plan Payment(CharacterRecord player, bool free, DateTimeOffset now)
	{
		if (free)
		{
			return new Cn115EquipmentPayment.Plan(checked((uint)store.Gold(player.AccountId, player.Id)), 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>());
		}
		IReadOnlyList<InventoryItemRecord> readOnlyList = store.ListWithAccountCommonItems(player.AccountId, player.Id);
		int[][] passes = Catalog.Passes;
		foreach (int[] pass in passes)
		{
			if (readOnlyList.Any((InventoryItemRecord r) => r.Item == pass[0]))
			{
				try
				{
					return Cn115EquipmentPayment.Quote(store, player, content.Items, readOnlyList, new Dictionary<uint, uint> { [(uint)pass[0]] = (uint)pass[1] }, options.LocalPermanentItems, now);
				}
				catch (InvalidDataException)
				{
				}
			}
		}
		int num = Catalog.Cost;
		Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
		IReadOnlyDictionary<uint, uint> dictionary2 = store.SharedMaterials(player.AccountId);
		int[] stones = Catalog.Stones;
		foreach (int num2 in stones)
		{
			uint item = (uint)num2;
			uint num3 = 0u;
			if (SqliteAccountMaterialStore.Contains(item))
			{
				num3 = dictionary2.GetValueOrDefault(item);
			}
			else
			{
				PvfContentRecord pvfContentRecord = content.Items.FindStackable(item);
				if ((object)pvfContentRecord != null)
				{
					PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(pvfContentRecord);
					foreach (InventoryItemRecord item2 in readOnlyList.Where((InventoryItemRecord r) => r.Item == item && Cn115MaterialInventory.CanConsume(r, rule)))
					{
						if (item2.State.Length == 212 && item2.Sockets.Length == 0 && item2.Auxiliary.Length == 0 && BinaryPrimitives.ReadUInt32LittleEndian(item2.State.AsSpan(2)) == item && !Cn115ItemExpiration.IsExpired(item2.State, rule.ExpirationLocal, now, options.LocalPermanentItems))
						{
							num3 = checked(num3 + BinaryPrimitives.ReadUInt32LittleEndian(item2.State.AsSpan(6)));
						}
					}
				}
			}
			uint num4 = Math.Min((uint)num, num3);
			if (num4 != 0)
			{
				dictionary[item] = num4;
				num -= (int)num4;
				if (num == 0)
				{
					break;
				}
			}
		}
		if (num != 0)
		{
			throw Bad("stones/pass");
		}
		return Cn115EquipmentPayment.Quote(store, player, content.Items, readOnlyList, dictionary, options.LocalPermanentItems, now);
	}

	public bool Pay(CharacterRecord player, Prepared prepared, string runId)
	{
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = player.AccountId;
		long id = player.Id;
		string key = "wisdom:" + runId + ":entry";
		byte[] identity = Convert.FromHexString(prepared.Profile.RequestHex);
		EquipmentMaterialConsumption[] materials = prepared.Payment.Materials;
		uint goldBefore = prepared.Payment.GoldBefore;
		EquipmentSharedConsumption[] shared = prepared.Payment.Shared;
		byte[] response = new byte[1] { 1 };
		CharacterFatigueConsumption fatigue = prepared.Fatigue;
		return (object)sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, null, null, materials, goldBefore, 0u, shared, response, null, null, null, null, null, null, null, null, null, null, null, returnDestroyedFusion: false, null, fatigue) != null;
	}

	public static uint ChooseEpic(long[][] pool, IReadOnlyList<uint> wishes, decimal conditionalPercent, Random random)
	{
		if ((conditionalPercent < 0m || conditionalPercent > 100m) ? true : false)
		{
			throw new ArgumentOutOfRangeException("conditionalPercent");
		}
		uint[] eligible = wishes.Where((uint i) => i != 0 && pool.Any((long[] row) => row[0] == i && row[1] > 0)).Distinct().ToArray();
		if (eligible.Length == 0)
		{
			return PvfMonsterDrops.Choose(pool, random);
		}
		if ((decimal)random.NextInt64(100000000L) < conditionalPercent * 1000000m)
		{
			return eligible[random.Next(eligible.Length)];
		}
		long[][] array = pool.Where((long[] row) => !eligible.Contains((uint)row[0])).ToArray();
		return PvfMonsterDrops.Choose((long[][])(array.Any((long[] row) => row[1] > 0) ? ((Array)array) : ((Array)pool)), random);
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Wisdom admission rejected: " + reason);
	}
}
