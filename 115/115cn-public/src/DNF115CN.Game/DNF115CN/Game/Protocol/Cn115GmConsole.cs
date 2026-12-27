using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115GmConsole(SqliteGmConsoleStore console, SqliteInventoryStore items, SqliteCharacterStore characters, Cn115Inventory? inventory = null, PvfContentStore? equipmentContent = null, PvfContentStore? stackableContent = null, PvfStringTable? strings = null, PvfItemIndex? index = null, Cn115ShopInventory? delivery = null, NpkIconPack? icons = null)
{
	private static readonly int[] ItemNameTables = new int[2] { 3, 13 };

	private const int RarityTable = 20;

	private readonly ConcurrentDictionary<uint, string> _typeCache = new ConcurrentDictionary<uint, string>();

	private static readonly string[] TextSections = new string[5] { "[basic explain]", "[explain]", "[detail explain]", "[flavor text]", "[level section explain]" };

	public bool HasStrings => strings != null;

	public bool HasContent
	{
		get
		{
			if (equipmentContent == null)
			{
				return stackableContent != null;
			}
			return true;
		}
	}

	public bool HasIndex => index != null;

	public bool HasIcons => icons != null;

	public int StringCount => strings?.Entries ?? 0;

	public int IndexCount => index?.Total ?? 0;

	public int IconSheets => icons?.Sheets ?? 0;

	public byte[]? Icon(uint item)
	{
		if (icons != null)
		{
			ItemIndexRow itemIndexRow = index?.Find(item);
			if ((object)itemIndexRow != null)
			{
				string iconPath = itemIndexRow.IconPath;
				if (iconPath != null)
				{
					int? iconIndex = itemIndexRow.IconIndex;
					if (iconIndex.HasValue)
					{
						int valueOrDefault = iconIndex.GetValueOrDefault();
						return icons.Render(iconPath, valueOrDefault);
					}
				}
			}
		}
		return null;
	}

	public string RarityName(int? rarity)
	{
		string text;
		if (rarity.HasValue)
		{
			int valueOrDefault = rarity.GetValueOrDefault();
			text = strings?.Find(20, $"common_rarity_{valueOrDefault}");
			if (text == null)
			{
				return valueOrDefault.ToString();
			}
		}
		else
		{
			text = string.Empty;
		}
		return text;
	}

	public string AmplifyOptionName(string option)
	{
		string text = option.Trim(new char[2] { '[', ']' }).Replace(' ', '_');
		return strings?.Find(20, "amplify_" + text) ?? option;
	}

	public GmCategoryView Categories()
	{
		if (index == null)
		{
			return new GmCategoryView(Array.Empty<ItemIndexCategory>(), Array.Empty<GmRarityOption>(), Array.Empty<ItemIndexJob>(), 0, 0);
		}
		IReadOnlyList<ItemIndexCategory> categories = index.Categories();
		List<GmRarityOption> list = new List<GmRarityOption>();
		list.AddRange(from value in index.Rarities()
			select new GmRarityOption(value, RarityName(value)));
		return new GmCategoryView(categories, new _003C_003Ez__ReadOnlyList<GmRarityOption>(list), index.Jobs(), index.Total, index.ResolvedNames);
	}

	public GmBrowseRow? Find(uint item)
	{
		ItemIndexRow? row = index?.Find(item);
		return row != null ? Project(row) : null;
	}

	public GmBrowsePage Browse(ItemIndexFilter filter, int limit, int offset)
	{
		if (index == null)
		{
			return new GmBrowsePage(Array.Empty<GmBrowseRow>(), 0, 0, limit);
		}
		ItemIndexPage itemIndexPage = index.Browse(filter, limit, offset);
		List<GmBrowseRow> list = new List<GmBrowseRow>();
		list.AddRange(itemIndexPage.Rows.Select(Project));
		return new GmBrowsePage(new _003C_003Ez__ReadOnlyList<GmBrowseRow>(list), itemIndexPage.Total, itemIndexPage.Offset, itemIndexPage.Limit);
	}

	public GmBrowsePage Set(uint item, int limit, int offset)
	{
		ItemIndexRow itemIndexRow = index?.Find(item);
		if ((object)itemIndexRow != null)
		{
			int? setIndex = itemIndexRow.SetIndex;
			if (setIndex.HasValue)
			{
				int valueOrDefault = setIndex.GetValueOrDefault();
				return Browse(new ItemIndexFilter(null, null, null, null, 0, 0, valueOrDefault, itemIndexRow.Jobs), limit, offset);
			}
		}
		return new GmBrowsePage(Array.Empty<GmBrowseRow>(), 0, 0, limit);
	}

	private GmBrowseRow Project(ItemIndexRow row)
	{
		return new GmBrowseRow(row.Id, row.Name, row.Reference, row.Kind, row.Type, row.Rarity, RarityName(row.Rarity), row.Level, row.Jobs, row.SetIndex, row.StackLimit, row.ImportScript, RejectReason(row), row.IsContainer, row.InPackage);
	}

	public IReadOnlyList<GmPackageGroup> Package(uint container)
	{
		if (index == null)
		{
			return Array.Empty<GmPackageGroup>();
		}
		List<GmPackageGroup> list = new List<GmPackageGroup>();
		list.AddRange(index.Package(container).Select((PackageGroup group) =>
		{
			GmPackageMember[] array = group.Members.Select((PackageMember member) => new GmPackageMember(member.Item, member.Row?.Name ?? member.Item.ToString(), member.Row?.Type ?? "", member.Count, ((object)member.Row == null) ? "索引里没有这件物品" : RejectReason(member.Row))).ToArray();
			string[] array2 = group.Members.Select((PackageMember m) => m.Row?.Jobs ?? "").Distinct().ToArray();
			return new GmPackageGroup(group.Source, group.GroupIndex, (array2.Length == 1) ? array2[0] : string.Empty, array.Count((GmPackageMember m) => m.Reject == null), array);
		}));
		return new _003C_003Ez__ReadOnlyList<GmPackageGroup>(list);
	}

	public GmItemPreview? Preview(uint item)
	{
		ItemIndexRow itemIndexRow = index?.Find(item);
		if ((object)itemIndexRow == null)
		{
			return null;
		}
		PvfContentRecord pvfContentRecord = ((!(itemIndexRow.Kind == "equipment")) ? stackableContent?.FindStackable(item) : equipmentContent?.FindEquipment(item));
		List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>>();
		if ((object)pvfContentRecord != null)
		{
			string[] textSections = TextSections;
			foreach (string text in textSections)
			{
				if (pvfContentRecord.Sections.TryGetProperty(text, out var value) && value.GetArrayLength() != 0)
				{
					string[] array = (from v in value[0].EnumerateArray()
						where v.ValueKind == JsonValueKind.String
						select Display(v.GetString()) into v
						where v.Length != 0
						select v).ToArray();
					if (array.Length != 0)
					{
						list.Add(new KeyValuePair<string, string>(text, string.Join(Environment.NewLine, array)));
					}
				}
			}
		}
		return new GmItemPreview(itemIndexRow.Id, itemIndexRow.Name, itemIndexRow.Reference, itemIndexRow.Kind, itemIndexRow.Type, itemIndexRow.Rarity, RarityName(itemIndexRow.Rarity), itemIndexRow.Level, itemIndexRow.Jobs, itemIndexRow.StackLimit, itemIndexRow.ImportScript, RejectReason(itemIndexRow), list);
	}

	public IReadOnlyList<GmBrowseRow> Containers(uint item)
	{
		if (index != null)
		{
			List<GmBrowseRow> list = new List<GmBrowseRow>();
			list.AddRange(index.Containers(item).Select(Project));
			return new _003C_003Ez__ReadOnlyList<GmBrowseRow>(list);
		}
		return Array.Empty<GmBrowseRow>();
	}

	private string? RejectReason(ItemIndexRow row)
	{
		if (delivery == null)
		{
			return "物品运行时未启用";
		}
		if (row.ImportScript && row.Kind == "equipment" && (object)inventory?.Rule(row.Id) == null)
		{
			return $"装备继承链或基础规则不完整，暂不支持发放 {row.Id}";
		}
		return delivery.Reject(row.Id);
	}

	public IReadOnlyList<GmAccountSummary> Accounts()
	{
		return console.Accounts();
	}

	public IReadOnlyList<GmCharacterSummary> Characters(long accountId)
	{
		return console.Characters(accountId, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
	}

	public GmCharacterSummary? Character(long accountId, long characterId)
	{
		return console.Character(accountId, characterId, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
	}

	public string Display(string? raw)
	{
		if (strings != null)
		{
			return strings.Expand(raw);
		}
		return raw ?? string.Empty;
	}

	public IReadOnlyDictionary<uint, string> Names(IReadOnlyCollection<uint> ids)
	{
		if (index != null)
		{
			Dictionary<uint, string> indexed = index.Names(ids).ToDictionary((ItemIndexRow row) => row.Id, (ItemIndexRow row) => row.Name);
			return ids.Distinct().ToDictionary((uint id) => id, (uint id) => indexed.GetValueOrDefault(id, id.ToString()));
		}
		IReadOnlyDictionary<long, (string Name, string Kind)> raw = Merge(((IEnumerable<uint>)ids).Select((Func<uint, long>)((uint i) => i)).ToArray());
		return ids.Distinct().ToDictionary((uint id) => id, (uint id) => Display(raw.GetValueOrDefault(id, (id.ToString(), "unknown")).Item1));
	}

	public GmInventoryView Inventory(long account, long character)
	{
		IReadOnlyList<InventoryItemRecord> source = items.List(account, character);
		Dictionary<uint, ItemIndexRow> indexed = index?.Names(source.Select((InventoryItemRecord i) => i.Item).ToArray()).ToDictionary((ItemIndexRow row) => row.Id);
		IReadOnlyDictionary<long, (string, string)> readOnlyDictionary;
		if (indexed == null && (equipmentContent != null || stackableContent != null))
		{
			readOnlyDictionary = Merge(((IEnumerable<InventoryItemRecord>)source).Select((Func<InventoryItemRecord, long>)((InventoryItemRecord i) => i.Item)).ToArray());
		}
		else
		{
			IReadOnlyDictionary<long, (string, string)> readOnlyDictionary2 = new Dictionary<long, (string, string)>();
			readOnlyDictionary = readOnlyDictionary2;
		}
		IReadOnlyDictionary<long, (string Name, string Kind)> names = readOnlyDictionary;
		IReadOnlyDictionary<long, long> links = items.AppearanceLinks(account, character);
		Dictionary<long, uint> byInstance = source.ToDictionary((InventoryItemRecord i) => i.Instance, (InventoryItemRecord i) => i.Item);
		List<GmInventoryRow> rows = source.Select((InventoryItemRecord item) =>
		{
			ItemIndexRow itemIndexRow = indexed?.GetValueOrDefault(item.Item);
			string text;
			string text2;
			if ((object)itemIndexRow == null)
			{
				(text, text2) = names.GetValueOrDefault(item.Item, (item.Item.ToString(), "unknown"));
			}
			else
			{
				string name = itemIndexRow.Name;
				string kind = itemIndexRow.Kind;
				text2 = kind;
				text = name;
			}
			string type = itemIndexRow?.Type ?? TypeOf(item.Item, text2);
			uint num = ((item.State.Length >= 10) ? BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6)) : 0u);
			uint expiresAt = ((item.State.Length >= 60) ? BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(56)) : 0u);
			long value;
			uint value2;
			return new GmInventoryRow(item.Instance, item.Address.Space, item.Address.Slot, Category(item.Address.Space, item.Address.Slot, text2, type), item.Item, ((object)itemIndexRow != null) ? text : Display(text), text2, type, (text2 == "stackable") ? num : 0u, (!(text2 == "stackable")) ? num : 0u, (byte)((item.State.Length > 10) ? item.State[10] : 0), expiresAt, (links.TryGetValue(item.Instance, out value) && byInstance.TryGetValue(value, out value2)) ? new long?(value2) : ((long?)null));
		}).ToList();
		IReadOnlyDictionary<uint, uint> shared = items.SharedMaterials(account);
		IReadOnlyDictionary<uint, string> sharedNames = Names(SqliteAccountMaterialStore.ItemIds);
		List<GmSharedMaterial> shared2 = SqliteAccountMaterialStore.ItemIds.Select((uint item, int slot) => new GmSharedMaterial(item, sharedNames.GetValueOrDefault(item, item.ToString()), shared.GetValueOrDefault(item), checked((short)(363 + slot)))).ToList();
		return new GmInventoryView(account, character, items.Gold(account, character), items.Expansion(account, character), rows, shared2);
	}

	public IReadOnlyList<GmQuestRow> Quests(long account, long character)
	{
		IReadOnlyList<QuestRecord> source = characters.ActiveQuests(account, character);
		HashSet<uint> finished = characters.CompletedQuests(account, character).ToHashSet();
		List<long> list = new List<long>();
		list.AddRange(((IEnumerable<QuestRecord>)source).Select((Func<QuestRecord, long>)((QuestRecord q) => q.Id)));
		list.AddRange(((IEnumerable<uint>)finished).Select((Func<uint, long>)((uint q) => q)));
		Dictionary<uint, string> names = QuestNames(new _003C_003Ez__ReadOnlyList<long>(list));
		List<GmQuestRow> list2 = new List<GmQuestRow>();
		list2.AddRange(from q in source
			where !finished.Contains(q.Id)
			select new GmQuestRow(q.Id, Display(names.GetValueOrDefault(q.Id, q.Id.ToString())), (q.Remaining == 0) ? "ready" : "active", q.Remaining));
		list2.AddRange(from q in finished.Order()
			select new GmQuestRow(q, Display(names.GetValueOrDefault(q, q.ToString())), "finished", 0u));
		return new _003C_003Ez__ReadOnlyList<GmQuestRow>(list2);
	}

	private Dictionary<uint, string> QuestNames(IReadOnlyCollection<long> ids)
	{
		Dictionary<uint, string> dictionary = new Dictionary<uint, string>();
		if (equipmentContent == null)
		{
			return dictionary;
		}
		foreach (long item in ids.Distinct())
		{
			PvfContentRecord pvfContentRecord = equipmentContent.FindQuest(item);
			if ((object)pvfContentRecord != null && pvfContentRecord.Sections.TryGetProperty("[name]", out var value) && value.GetArrayLength() != 0 && value[0].GetArrayLength() != 0 && value[0][0].ValueKind == JsonValueKind.String)
			{
				dictionary[(uint)item] = value[0][0].GetString();
			}
		}
		return dictionary;
	}

	public IReadOnlyList<GmItemHit> Search(string query, int limit = 60)
	{
		if (string.IsNullOrWhiteSpace(query) || query.Length > 80)
		{
			return Array.Empty<GmItemHit>();
		}
		query = query.Trim();
		if (index != null)
		{
			List<GmItemHit> list = new List<GmItemHit>();
			list.AddRange(index.Browse(new ItemIndexFilter(query, null, null, null, 0, 0, null), limit, 0).Rows.Select((ItemIndexRow row) => new GmItemHit(row.Id, row.Name, row.Reference, row.Kind, row.Type, row.Level)));
			return new _003C_003Ez__ReadOnlyList<GmItemHit>(list);
		}
		Dictionary<uint, GmItemHit> dictionary = new Dictionary<uint, GmItemHit>();
		PvfContentStore[] array = new PvfContentStore[2] { equipmentContent, stackableContent };
		foreach (PvfContentStore pvfContentStore in array)
		{
			if (pvfContentStore == null)
			{
				continue;
			}
			foreach (var (id, raw) in pvfContentStore.SearchItems(query))
			{
				Add(dictionary, id, raw, limit);
			}
		}
		if (strings != null && dictionary.Count < limit)
		{
			string[] array2 = (from h in strings.FindByValue(query, ItemNameTables, limit * 4)
				select h.Reference).ToArray();
			array = new PvfContentStore[2] { equipmentContent, stackableContent };
			foreach (PvfContentStore pvfContentStore2 in array)
			{
				if (pvfContentStore2 == null || array2.Length == 0)
				{
					continue;
				}
				foreach (var (id2, raw2, _) in pvfContentStore2.FindItemsByNameReference(array2, limit))
				{
					Add(dictionary, id2, raw2, limit);
				}
			}
		}
		return dictionary.Values.OrderBy((GmItemHit h) => h.Id).Take(limit).ToArray();
	}

	private void Add(Dictionary<uint, GmItemHit> hits, long id, string raw, int limit)
	{
		if (hits.Count < limit && id > 0 && id < uint.MaxValue)
		{
			uint num = (uint)id;
			if (!hits.ContainsKey(num))
			{
				string text;
				if ((object)inventory?.Rule(num) != null)
				{
					text = "equipment";
				}
				else
				{
					text = (((object)stackableContent?.FindStackable(num) != null) ? "stackable" : "unknown");
				}
				hits[num] = new GmItemHit(num, Display(raw), raw, text, TypeOf(num, text), (text == "equipment") ? (inventory?.Rule(num)?.MinimumLevel).GetValueOrDefault() : 0);
			}
		}
	}

	private IReadOnlyDictionary<long, (string Name, string Kind)> Merge(IReadOnlyCollection<long> ids)
	{
		Dictionary<long, (string, string)> dictionary = new Dictionary<long, (string, string)>();
		PvfContentStore[] array = new PvfContentStore[2] { equipmentContent, stackableContent };
		foreach (PvfContentStore pvfContentStore in array)
		{
			if (pvfContentStore == null)
			{
				continue;
			}
			foreach (KeyValuePair<long, (string, string)> item in pvfContentStore.ItemNames(ids))
			{
				dictionary.TryAdd(item.Key, item.Value);
			}
		}
		return dictionary;
	}

	private string TypeOf(uint item, string kind)
	{
		return _typeCache.GetOrAdd(item, (uint id) =>
		{
			try
			{
				if (kind == "equipment")
				{
					return inventory?.Rule(id)?.Type ?? "";
				}
				if (kind == "stackable")
				{
					PvfContentRecord pvfContentRecord = stackableContent?.FindStackable(id);
					if ((object)pvfContentRecord != null)
					{
						return PvfStackableInventoryRules.Read(pvfContentRecord).Type;
					}
				}
			}
			catch (InvalidDataException)
			{
			}
			return "";
		});
	}

	public static string Category(byte space, short slot, string kind, string type)
	{
		switch (space)
		{
		case 3:
		{
			string? text = Cn115EquipmentSlots.Type(slot);
			string result;
			if (text != null && text.EndsWith(" avatar]", StringComparison.Ordinal))
			{
				result = "worn-avatar";
			}
			else
			{
				bool flag = (((uint)(slot - 26) <= 3u || slot == 33) ? true : false);
				result = (flag ? "worn-creature" : "worn");
			}
			return result;
		}
		case 1:
			return "bag-avatar";
		case 7:
			return "bag-creature";
		case 36:
			return "shared";
		case 0:
			if (kind == "equipment")
			{
				return "bag-equipment";
			}
			if (type == "[avatar emblem]")
			{
				return "bag-emblem";
			}
			if (slot >= 3 && slot <= 8)
			{
				return "bag-waste";
			}
			if ((type == "[material]" || type == "[recipe]") ? true : false)
			{
				return "bag-material";
			}
			if (type == "[quest]")
			{
				return "bag-quest";
			}
			return "bag-consumable";
		default:
			return "other";
		}
	}
}
