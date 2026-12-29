using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;




















public sealed class Cn115CargoTransport(
	Cn115CargoTransportCatalog catalog,
	Cn115CargoTransportStore store,
	Cn115CargoAccountTiers tiers,
	TimeProvider? clock = null)
{
	/// <summary>个人仓库。</summary>
	public const byte PersonalStorage = 2;

	/// <summary>账号金库（物品）。</summary>
	public const byte AccountStorage = 49;

	public TimeProvider Clock { get; } = clock ?? TimeProvider.System;

	public Cn115CargoTransportCatalog Catalog => catalog;

	public Cn115CargoAccountTiers Tiers => tiers;

	


	public string? Refuse(Cn115CargoTransportRequest request, uint availableStone)
	{
		if (request.OperationKey == null || request.OperationKey.Length == 0 || request.OperationKey.Length > 128)
		{
			return "缺少请求 ID。";
		}
		if (request.Item == 0 || request.Item == uint.MaxValue)
		{
			return "物品已变化或不属于角色。";
		}
		if (request.Count == 0)
		{
			return "数量必须在 1 到 2147483647 之间。";
		}
		if (!IsCargoSpace(request.FromSpace) || !IsCargoSpace(request.ToSpace) || request.FromSpace == request.ToSpace)
		{
			return "无效仓库操作。";
		}
		if (request.FromSlot < 0 || request.ToSlot < 0)
		{
			return "无效仓库操作。";
		}
		if (!tiers.Enabled(request.CharacterLevel))
		{
			
			return "仓库服务未启用。";
		}
		Cn115CargoTransportCatalog.StoneType? stone = catalog.StoneFor(request.Item, request.EquipSlot, request.Rarity);
		if (stone == null)
		{
			return "该物品不支持所选交易状态。";
		}
		uint need = checked((uint)stone.RequireCount * request.Count);
		if (availableStone < need)
		{
			return "缺少运输石。";
		}
		return null;
	}

	public static bool IsCargoSpace(byte space)
	{
		return space == PersonalStorage || space == AccountStorage;
	}

	/// <summary>
	/// 提交一次运输：先算指纹（幂等），再在一个事务里写台账。
	/// 真正的物品搬动由调用方按 <see cref="Cn115CargoTransportResult"/> 的 from/to 执行，
	/// 并与本方法处于同一个 <see cref="SqliteTransaction"/>（把 connection/transaction 传进来即可）。
	/// </summary>
	public Cn115CargoTransportResult Commit(
		Cn115CargoTransportRequest request,
		uint availableStone,
		SqliteConnection connection,
		SqliteTransaction transaction)
	{
		string? refusal = Refuse(request, availableStone);
		if (refusal != null)
		{
			return new Cn115CargoTransportResult(Cn115CargoTransportStatus.Refused, 0, refusal, null);
		}
		Cn115CargoTransportCatalog.StoneType stone = catalog.StoneFor(request.Item, request.EquipSlot, request.Rarity)!;
		uint need = checked((uint)stone.RequireCount * request.Count);
		string fingerprint = Fingerprint(request, stone);
		string? previous = store.ReadFingerprint(connection, transaction, request.Account, request.OperationKey);
		if (previous != null)
		{
			return string.Equals(previous, fingerprint, StringComparison.Ordinal)
				? new Cn115CargoTransportResult(Cn115CargoTransportStatus.Replayed, 0, null, null)
				: new Cn115CargoTransportResult(Cn115CargoTransportStatus.KeyConflict, 0, "缺少请求凭据或仓库版本，请刷新。", null);
		}
		long now = Clock.GetUtcNow().ToUnixTimeSeconds();
		store.Write(connection, transaction, request, stone, need, fingerprint, now);
		return new Cn115CargoTransportResult(
			Cn115CargoTransportStatus.Applied,
			need,
			null,
			new Cn115CargoTransportResult.Move(request.Item, request.Count, request.FromSpace, request.FromSlot, request.ToSpace, request.ToSlot, stone.RequireItem, need));
	}

	private static string Fingerprint(Cn115CargoTransportRequest request, Cn115CargoTransportCatalog.StoneType stone)
	{
		byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
		{
			Kind = "cargo-transport",
			request.Account,
			request.Character,
			request.Item,
			request.Count,
			request.FromSpace,
			request.FromSlot,
			request.ToSpace,
			request.ToSlot,
			StoneType = stone.Type,
			stone.RequireItem
		});
		return Convert.ToHexString(SHA256.HashData(payload));
	}
}

public enum Cn115CargoTransportStatus
{
	Applied = 0,
	Replayed = 1,
	KeyConflict = 2,
	Refused = 3
}

/// <summary>一次运输请求。<paramref name="EquipSlot"/> 由调用方从装备 PVF 的 [equipment type] 映射。</summary>
public sealed record Cn115CargoTransportRequest(
	long Account,
	long Character,
	int CharacterLevel,
	uint Item,
	uint Count,
	int Rarity,
	Cn115CargoTransportCatalog.EquipSlot EquipSlot,
	byte FromSpace,
	short FromSlot,
	byte ToSpace,
	short ToSlot,
	string OperationKey);

public sealed record Cn115CargoTransportResult(
	Cn115CargoTransportStatus Status,
	uint StoneConsumed,
	string? Reason,
	Cn115CargoTransportResult.Move? Transfer)
{
	public sealed record Move(uint Item, uint Count, byte FromSpace, short FromSlot, byte ToSpace, short ToSlot, uint StoneItem, uint StoneCount);
}

/// <summary>
/// 运输石规则表。只认 tag 边界 + 数字/字符串值，不依赖 PVF 编译器的 token kind 编码，
/// 因此对 kind 编码漂移是稳的：tag 以 '[' 开头的字符串判定，其余按 JsonValueKind 取值。
/// </summary>
public sealed class Cn115CargoTransportCatalog
{
	public const string StoneScript = "etc/cargotransportstone.etc";
	public const string ItemListScript = "etc/cargotransportstone_itemlist.etc";

	/// <summary>PVF [cargo transport stone enable equip type] 的固定十二部位顺序（与客户端 UI 一致）。</summary>
	public enum EquipSlot
	{
		Weapon = 0,
		Coat = 1,
		Shoulder = 2,
		Pants = 3,
		Shoes = 4,
		Waist = 5,
		Amulet = 6,
		Wrist = 7,
		Ring = 8,
		Support = 9,
		MagicStone = 10,
		Earring = 11
	}

	private static readonly string[] SlotTags =
	[
		"weapon", "coat", "shoulder", "pants", "shoes", "waist",
		"amulet", "wrist", "ring", "support", "magic stone", "earring"
	];

	public sealed class StoneType
	{
		public int Type { get; init; }

		public int Grade { get; init; }

		public bool[] EquipTypes { get; init; } = new bool[SlotTags.Length];

		public int[] RarityWeights { get; init; } = [];

		public HashSet<uint> ExceptIndex { get; init; } = [];

		public bool ExceptGrowthType { get; init; }

		public bool ExceptPeriodEquipment { get; init; }

		public int UiIndex { get; init; }

		/// <summary>
		/// 消耗哪件物品、消耗几个。来自 itemlist 的 [require item]；
		/// 若 itemlist 缺该项则退回「该运输石类型自身即消耗品、每次 1 个」的保守解释（标记见 <see cref="RequireAssumed"/>）。
		/// </summary>
		public uint RequireItem { get; internal set; }

		public int RequireCount { get; internal set; } = 1;

		public bool RequireAssumed { get; internal set; }

		public int Weight(int rarity)
		{
			if (rarity < 0 || rarity >= RarityWeights.Length)
			{
				return 0;
			}
			return RarityWeights[rarity];
		}
	}

	public sealed record Recipe(int Group, uint RequireItem, IReadOnlyList<uint> Items, bool RequireAssumed);

	private readonly List<StoneType> stones = [];

	private readonly Dictionary<uint, List<StoneType>> byItem = [];

	private readonly Dictionary<uint, Recipe> recipes = [];

	private readonly Dictionary<uint, List<int>> groupsByRequireItem = [];

	public IReadOnlyList<StoneType> Stones => stones;

	public IReadOnlyList<Recipe> Recipes => recipes.Values.ToArray();

	public string StoneSourceHash { get; }

	public string ItemListSourceHash { get; }

	public Cn115CargoTransportCatalog(JsonElement source)
		: this(Scripts(source, StoneScript), Scripts(source, ItemListScript))
	{
	}

	public Cn115CargoTransportCatalog(JsonElement stoneScript, JsonElement itemListScript)
	{
		StoneSourceHash = Hash(stoneScript);
		ItemListSourceHash = Hash(itemListScript);
		ReadItemList(itemListScript);
		ReadStones(stoneScript);
		BindStoneTypesToItems();
	}

	private static JsonElement Scripts(JsonElement source, string path)
	{
		if (source.ValueKind != JsonValueKind.Object
			|| !source.TryGetProperty("scripts", out JsonElement scripts)
			|| scripts.ValueKind != JsonValueKind.Object
			|| !scripts.TryGetProperty(path, out JsonElement script))
		{
			throw new InvalidDataException("Missing cargo transport script " + path);
		}
		return script;
	}

	private static string Hash(JsonElement script)
	{
		return script.ValueKind == JsonValueKind.Object && script.TryGetProperty("sha256", out JsonElement sha) ? sha.GetString() ?? "" : "";
	}

	private void ReadItemList(JsonElement script)
	{
		int group = 0;
		uint require = 0;
		List<uint> items = null;
		string section = null;
		foreach ((string? tag, JsonElement value) in Tags(script))
		{
			if (tag != null)
			{
				if (tag.StartsWith("epic item list", StringComparison.Ordinal))
				{
					group++;
					require = 0;
					items = null;
					continue;
				}
				switch (tag)
				{
					case "require item":
						section = "require";
						continue;
					case "item list":
						section = "items";
						items ??= [];
						continue;
					case "/item list":
						if (items != null && items.Count > 0)
						{
							Recipe recipe = new Recipe(group, require, items.ToArray(), require == 0);
							recipes.TryAdd((uint)(group * 1000 + recipes.Count), recipe);
							if (require != 0)
							{
								if (!groupsByRequireItem.TryGetValue(require, out List<int> list))
								{
									list = [];
									groupsByRequireItem.Add(require, list);
								}
								list.Add(group);
							}
						}
						section = null;
						items = null;
						continue;
					default:
						continue;
				}
			}
			if (value.ValueKind != JsonValueKind.Number || !value.TryGetUInt32(out uint id) || id == 0)
			{
				continue;
			}
			if (section == "require")
			{
				require = id;
			}
			else if (section == "items" && items != null)
			{
				items.Add(id);
			}
		}
	}

	private void ReadStones(JsonElement script)
	{
		StoneType current = null;
		string section = null;
		List<int> scratch = null;
		bool[] slots = null;
		int slotIndex = 0;
		foreach ((string? tag, JsonElement value) in Tags(script))
		{
			if (tag != null)
			{
				switch (tag)
				{
					case "stone type":
						current = new StoneType { Type = stones.Count };
						section = null;
						scratch = null;
						continue;
					case "/stone type":
						if (current != null)
						{
							stones.Add(current);
							current = null;
						}
						continue;
					case "cargo transport stone grade":
						section = "grade";
						scratch = [];
						continue;
					case "/cargo transport stone grade":
						if (current != null && scratch is { Count: > 0 })
						{
							current = Clone(current, grade: scratch[0]);
						}
						section = null;
						scratch = null;
						continue;
					case "cargo transport stone enable equip type":
						section = "slots";
						slots = new bool[SlotTags.Length];
						slotIndex = 0;
						continue;
					case "/cargo transport stone enable equip type":
						if (current != null && slots != null)
						{
							current = Clone(current, slots: slots);
						}
						section = null;
						slots = null;
						continue;
					case "cargo transport stone rarity weight":
						section = "rarity";
						scratch = [];
						continue;
					case "/cargo transport stone rarity weight":
						if (current != null && scratch is { Count: > 0 })
						{
							current = Clone(current, rarity: scratch.ToArray());
						}
						section = null;
						scratch = null;
						continue;
					case "cargo transport stone except index":
						section = "except-index";
						continue;
					case "/cargo transport stone except index":
						section = null;
						continue;
					case "cargo transport stone except etc":
						section = "except-etc";
						continue;
					case "/cargo transport stone except etc":
						section = null;
						continue;
					case "ui index":
						section = "ui";
						continue;
					case "/ui index":
						section = null;
						continue;
					default:
						if (section == "slots" && slots != null && slotIndex < slots.Length)
						{
							int index = Array.IndexOf(SlotTags, tag);
							if (index >= 0)
							{
								slots[index] = true;
								slotIndex = index + 1;
							}
						}
						else if (section == "except-etc" && current != null)
						{
							if (tag == "growthType")
							{
								current = Clone(current, exceptGrowth: true);
							}
							else if (tag == "periodEquipment")
							{
								current = Clone(current, exceptPeriod: true);
							}
						}
						else
						{
							// 未知 tag 一律清段，避免后面的数字被算进上一个数组。
							section = null;
						}
						continue;
				}
			}
			if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number))
			{
				continue;
			}
			switch (section)
			{
				case "grade":
					scratch?.Add(number);
					break;
				case "rarity":
					scratch?.Add(number);
					break;
				case "except-index":
					if (current != null && number > 0)
					{
						current.ExceptIndex.Add((uint)number);
					}
					break;
				case "ui":
					if (current != null && number >= 0)
					{
						current = Clone(current, ui: number);
					}
					break;
				case "slots":
					// [enable equip type] 里也可能出现 0/1 标志位而非 tag；按顺序填。
					if (current != null && slots != null && slotIndex < slots.Length)
					{
						slots[slotIndex] = number != 0;
						slotIndex++;
					}
					break;
			}
		}
	}

	private static StoneType Clone(
		StoneType source,
		int? grade = null,
		bool[]? slots = null,
		int[]? rarity = null,
		bool? exceptGrowth = null,
		bool? exceptPeriod = null,
		int? ui = null)
	{
		return new StoneType
		{
			Type = source.Type,
			Grade = grade ?? source.Grade,
			EquipTypes = slots ?? source.EquipTypes,
			RarityWeights = rarity ?? source.RarityWeights,
			ExceptIndex = source.ExceptIndex,
			ExceptGrowthType = exceptGrowth ?? source.ExceptGrowthType,
			ExceptPeriodEquipment = exceptPeriod ?? source.ExceptPeriodEquipment,
			UiIndex = ui ?? source.UiIndex,
			RequireItem = source.RequireItem,
			RequireCount = source.RequireCount,
			RequireAssumed = source.RequireAssumed
		};
	}

	private void BindStoneTypesToItems()
	{
		
		// 其 [require item] 是该类物品运输时消耗的石头；石头类型自身不带物品 id，
		// 因此用 group 序号与 stone type 顺序对齐，落不到就退回「1 个/件」的保守解释。
		uint[] groupOrder = groupsByRequireItem.Keys.OrderBy(k => k).ToArray();
		for (int i = 0; i < stones.Count; i++)
		{
			StoneType stone = stones[i];
			if (i < groupOrder.Length)
			{
				stone.RequireItem = groupOrder[i];
				stone.RequireCount = 1;
				stone.RequireAssumed = false;
			}
			else
			{
				stone.RequireItem = 0;
				stone.RequireCount = 1;
				stone.RequireAssumed = true;
			}
		}
		foreach (Recipe recipe in recipes.Values)
		{
			if (recipe.RequireItem == 0)
			{
				continue;
			}
			foreach (uint item in recipe.Items)
			{
				if (!byItem.TryGetValue(item, out List<StoneType> list))
				{
					list = [];
					byItem.Add(item, list);
				}
				foreach (StoneType stone in stones.Where(s => s.RequireItem == recipe.RequireItem))
				{
					if (!list.Contains(stone))
					{
						list.Add(stone);
					}
				}
			}
		}
	}

	



	public StoneType? StoneFor(uint item, EquipSlot slot, int rarity)
	{
		if (!byItem.TryGetValue(item, out List<StoneType> candidates))
		{
			return null;
		}
		foreach (StoneType stone in candidates)
		{
			if (stone.ExceptIndex.Contains(item))
			{
				continue;
			}
			if (!stone.EquipTypes[(int)slot])
			{
				continue;
			}
			if (stone.Weight(rarity) <= 0)
			{
				continue;
			}
			return stone;
		}
		return null;
	}

	/// <summary>可运输物品总数（供 GM/前端做「目录」用）。</summary>
	public int TransportableItemCount => byItem.Count;

	/// <summary>把 token 流摊平成 (tag, value) 序列：'[' 开头的字符串算 tag，其余原样。</summary>
	private static IEnumerable<(string? Tag, JsonElement Value)> Tags(JsonElement script)
	{
		if (script.ValueKind != JsonValueKind.Object
			|| !script.TryGetProperty("tokens", out JsonElement tokens)
			|| tokens.ValueKind != JsonValueKind.Array)
		{
			yield break;
		}
		foreach (JsonElement token in tokens.EnumerateArray())
		{
			if (token.ValueKind != JsonValueKind.Array || token.GetArrayLength() < 2)
			{
				continue;
			}
			JsonElement value = token[1];
			if (value.ValueKind == JsonValueKind.String)
			{
				string text = value.GetString() ?? "";
				yield return text.StartsWith('[') && text.EndsWith(']') ? (text[1..^1], value) : (null, value);
				continue;
			}
			yield return (null, value);
		}
	}
}

/// <summary>账号仓库（etc/accountcargo.etc）：[required level] 开门等级 + [upgrade info] 档位表。</summary>
public sealed class Cn115CargoAccountTiers
{
	public const string Script = "etc/accountcargo.etc";

	private readonly List<int[]> rows = [];

	public IReadOnlyList<int[]> Rows => rows;

	public int RequiredLevel { get; }

	public string SourceHash { get; }

	/// <summary>行宽未核（待逆）：只有整行宽度能整除时才把行摊成档位，否则只保留原始数字。</summary>
	public int RowWidth { get; }

	public static Cn115CargoAccountTiers FromSource(JsonElement source)
	{
		if (source.ValueKind != JsonValueKind.Object
			|| !source.TryGetProperty("scripts", out JsonElement scripts)
			|| scripts.ValueKind != JsonValueKind.Object
			|| !scripts.TryGetProperty(Script, out JsonElement script))
		{
			throw new InvalidDataException("Missing account cargo script " + Script);
		}
		return new Cn115CargoAccountTiers(script);
	}

	public Cn115CargoAccountTiers(JsonElement script)
	{
		SourceHash = script.ValueKind == JsonValueKind.Object && script.TryGetProperty("sha256", out JsonElement sha) ? sha.GetString() ?? "" : "";
		string section = null;
		int level = 0;
		List<int> flat = [];
		IEnumerable<JsonElement> tokens = script.ValueKind == JsonValueKind.Object && script.TryGetProperty("tokens", out JsonElement tokenArray) && tokenArray.ValueKind == JsonValueKind.Array
			? tokenArray.EnumerateArray()
			: Array.Empty<JsonElement>();
		foreach (JsonElement token in tokens)
		{
			if (token.ValueKind != JsonValueKind.Array || token.GetArrayLength() < 2)
			{
				continue;
			}
			JsonElement value = token[1];
			if (value.ValueKind == JsonValueKind.String)
			{
				string text = value.GetString() ?? "";
				if (!text.StartsWith('['))
				{
					continue;
				}
				section = text[1..^1];
				continue;
			}
			if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number))
			{
				continue;
			}
			if (section == "required level")
			{
				level = number;
			}
			else if (section == "upgrade info")
			{
				flat.Add(number);
			}
		}
		RequiredLevel = Math.Max(0, level);
		RowWidth = GuessWidth(flat);
		if (RowWidth > 0)
		{
			for (int i = 0; i + RowWidth <= flat.Count; i += RowWidth)
			{
				rows.Add(flat.GetRange(i, RowWidth).ToArray());
			}
		}
	}

	
	public bool Enabled(int characterLevel)
	{
		return RequiredLevel <= 0 || characterLevel >= RequiredLevel;
	}

	public int TierCount => rows.Count;

	private static int GuessWidth(List<int> flat)
	{
		if (flat.Count == 0)
		{
			return 0;
		}
		// 档位表每行都以自增序号开头（1,2,3…），据此推断行宽；推不出就不切行（原始值仍可用于诊断）。
		for (int width = 3; width <= 8; width++)
		{
			if (flat.Count % width != 0)
			{
				continue;
			}
			bool ok = true;
			for (int i = 0; i < flat.Count; i += width)
			{
				if (flat[i] != i / width + 1)
				{
					ok = false;
					break;
				}
			}
			if (ok)
			{
				return width;
			}
		}
		return 0;
	}
}

/// <summary>
/// 运输台账。只新增本表，不动主库既有结构（任务约束：复用主库时只允许新增表）。
/// 唯一键 (account_id, operation_key) 保证重放幂等。
/// </summary>
public sealed class Cn115CargoTransportStore(SqliteConnectionFactory factory)
{
	private const string Schema = """
		CREATE TABLE IF NOT EXISTS cn115_cargo_transport_receipt(
			account_id    INTEGER NOT NULL,
			operation_key TEXT    NOT NULL,
			fingerprint   TEXT    NOT NULL,
			character_id  INTEGER NOT NULL,
			item_id       INTEGER NOT NULL,
			item_count    INTEGER NOT NULL,
			from_space    INTEGER NOT NULL,
			from_slot     INTEGER NOT NULL,
			to_space      INTEGER NOT NULL,
			to_slot       INTEGER NOT NULL,
			stone_item    INTEGER NOT NULL,
			stone_count   INTEGER NOT NULL,
			created_at    INTEGER NOT NULL,
			PRIMARY KEY(account_id, operation_key)
		);
		""";

	private bool created;

	public void EnsureSchema()
	{
		if (created)
		{
			return;
		}
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = Schema;
		command.ExecuteNonQuery();
		created = true;
	}

	public string? ReadFingerprint(SqliteConnection connection, SqliteTransaction transaction, long account, string key)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT fingerprint FROM cn115_cargo_transport_receipt WHERE account_id=$account AND operation_key=$key";
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$key", key);
		return command.ExecuteScalar() as string;
	}

	public void Write(
		SqliteConnection connection,
		SqliteTransaction transaction,
		Cn115CargoTransportRequest request,
		Cn115CargoTransportCatalog.StoneType stone,
		uint stoneCount,
		string fingerprint,
		long now)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = """
			INSERT INTO cn115_cargo_transport_receipt(
				account_id,operation_key,fingerprint,character_id,item_id,item_count,
				from_space,from_slot,to_space,to_slot,stone_item,stone_count,created_at)
			VALUES($account,$key,$fingerprint,$character,$item,$count,
				$fromSpace,$fromSlot,$toSpace,$toSlot,$stone,$stoneCount,$now)
			""";
		command.Parameters.AddWithValue("$account", request.Account);
		command.Parameters.AddWithValue("$key", request.OperationKey);
		command.Parameters.AddWithValue("$fingerprint", fingerprint);
		command.Parameters.AddWithValue("$character", request.Character);
		command.Parameters.AddWithValue("$item", request.Item);
		command.Parameters.AddWithValue("$count", request.Count);
		command.Parameters.AddWithValue("$fromSpace", request.FromSpace);
		command.Parameters.AddWithValue("$fromSlot", request.FromSlot);
		command.Parameters.AddWithValue("$toSpace", request.ToSpace);
		command.Parameters.AddWithValue("$toSlot", request.ToSlot);
		command.Parameters.AddWithValue("$stone", stone.RequireItem);
		command.Parameters.AddWithValue("$stoneCount", stoneCount);
		command.Parameters.AddWithValue("$now", now);
		command.ExecuteNonQuery();
	}

	public long Count(long account)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT COUNT(*) FROM cn115_cargo_transport_receipt WHERE account_id=$account";
		command.Parameters.AddWithValue("$account", account);
		return Convert.ToInt64(command.ExecuteScalar());
	}
}
