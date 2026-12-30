using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 一条「收集成就 → 称号」记录（etc/titlebook.etc 的 [title collection info] 原始格）。
/// <paramref name="QuestId"/> 是该格要求的收集任务（n_quest/Title/titlebook_*.qst），
/// <paramref name="ItemId"/> 是完成后发给玩家的称号（同 quest 的 [reward int data]）。
/// </summary>
public sealed record TitleCollectionEntryCn115(int Category, int Index, int QuestId, int ItemId);

/// <summary>
/// A wildcard slot reservation held across the title-book database write. Commit keeps the
/// item-to-slot binding; Dispose without Commit releases it so a failed write cannot exhaust
/// the process-local PVF catalog.
/// </summary>
public interface ITitleCollectionSlotReservation : IDisposable
{
	int Category { get; }
	int Index { get; }

	void Commit();
}

/// <summary>
/// 称号收藏表 `etc/titlebook.etc` → 称号 itemId ⇒ (分类下标, 分类内序号)。
///
/// 为什么要这张表：「放入称号展示栏」的 S2C (cat=1, op=404, 16B) 里
/// f2 是称号分类下标（0..4：general/specific/pvp/despair/event），
/// f3 是该分类容器内的序号。客户端执行 MoveItem(展示栏[f1] ← table[f2][f3])，
/// 查不到就弹「该称号不对」。所以服务端必须按这张表把 itemId 翻译成 (f2, f3)。
///
/// 记录形态（逐 token 实测，5 个块全部自洽；见 <see cref="Flush"/>）：
///   index slotType questId n itemId…   ← 该格有称号（slotType=0）
///   index -1                           ← 该格未开启
/// </summary>
public sealed class PvfTitleCollectionCatalog
{
	public const string Script = "etc/titlebook.etc";
	public const int EventCategory = 4;
	private const int EncodedCategorySlots = 0x1000;

	private static readonly string[] CategoryNames = ["general", "specific", "pvp", "despair", "event"];

	private readonly Dictionary<uint, (int Category, int Index)> map = [];

	// Wildcard assignments are shared by concurrent packet handlers. Keep the map,
	// occupied set, and in-flight reservations under one gate so allocation/rollback is atomic.
	private readonly object resolveGate = new();

	private readonly FrozenDictionary<int, int> sizes;

	// Parsed PVF cells are immutable policy. Runtime wildcard reservations below must never
	// redefine which items a cell permits or where a character may manually store a title.
	private readonly FrozenDictionary<(int Category, int Index), CellRule> cells;

	private sealed record CellRule(bool Enabled, bool AllowsAny, FrozenSet<uint> AllowedItems, int QuestId);

	/// <summary>
	/// 「格位 → 收集任务 → 奖励称号」的完整记录。称号发放（成就完成）靠这张表：
	/// etc/titlebook.etc 的每个有主格位都是 `index slotType questId n itemId…`，
	/// 旧解析把 questId 读出来后 `_ = questId` 丢弃，于是「任务完成 → 发称号」根本无从下手。
	/// </summary>
	private readonly List<TitleCollectionEntryCn115> entries = [];

	/// <summary>PVF 明确声明 allowed=-1 的格，用于旧成就目录预留；不是手动收录规则。</summary>
	private readonly List<(int Category, int Index)> wildcards = [];

	/// <summary>已被占用的格（精确格 + 已分配出去的通配格）。</summary>
	private readonly HashSet<(int Category, int Index)> occupied = [];

	private readonly Dictionary<uint, PendingReservation> pendingReservations = [];

	private sealed class PendingReservation((int Category, int Index) slot)
	{
		public (int Category, int Index) Slot { get; } = slot;

		public int References { get; set; } = 1;

		public bool Committed { get; set; }
	}

	private sealed class SlotReservation(PvfTitleCollectionCatalog? owner, uint itemId, (int Category, int Index) slot) : ITitleCollectionSlotReservation
	{
		private PvfTitleCollectionCatalog? catalog = owner;

		public int Category => slot.Category;

		public int Index => slot.Index;

		public void Commit()
		{
			Interlocked.Exchange(ref catalog, null)?.FinishReservation(itemId, commit: true);
		}

		public void Dispose()
		{
			Interlocked.Exchange(ref catalog, null)?.FinishReservation(itemId, commit: false);
		}
	}

	/// <summary>没有该称号条目时返回 false（客户端也查不到，服务端应直接拒绝放入）。</summary>
	public bool TryGet(uint itemId, out int category, out int index)
	{
		lock (resolveGate)
		{
			if ((!pendingReservations.TryGetValue(itemId, out PendingReservation? pending) || pending.Committed)
				&& map.TryGetValue(itemId, out (int Category, int Index) value))
			{
				category = value.Category;
				index = value.Index;
				return true;
			}
			category = -1;
			index = -1;
			return false;
		}
	}

	/// <summary>
	/// Non-mutating capacity check. This is suitable for preflight validation: it never assigns a
	/// wildcard slot, so an invalid title or later DB failure cannot consume catalog capacity.
	/// </summary>
	public bool CanResolve(uint itemId)
	{
		if (itemId == 0)
		{
			return false;
		}
		lock (resolveGate)
		{
			if (map.ContainsKey(itemId))
			{
				return true;
			}
			foreach ((int Category, int Index) candidate in wildcards)
			{
				if (!occupied.Contains(candidate))
				{
					return true;
				}
			}
			return false;
		}
	}

	/// <summary>
	/// Reserve an exact or wildcard slot before a title-book write. The caller must first validate
	/// the item against the PVF equipment catalog ([title name]); this collection table alone does
	/// not establish that an arbitrary item ID is a title.
	/// </summary>
	public ITitleCollectionSlotReservation? TryReserve(uint itemId)
	{
		if (itemId == 0)
		{
			return null;
		}
		lock (resolveGate)
		{
			if (map.ContainsKey(itemId))
			{
				(int Category, int Index) mapped = map[itemId];
				if (pendingReservations.TryGetValue(itemId, out PendingReservation? pending))
				{
					pending.References++;
					return new SlotReservation(this, itemId, mapped);
				}
				return new SlotReservation(null, itemId, mapped);
			}

			foreach ((int Category, int Index) candidate in wildcards)
			{
				if (occupied.Contains(candidate))
				{
					continue;
				}
				occupied.Add(candidate);
				map[itemId] = candidate;
				pendingReservations[itemId] = new PendingReservation(candidate);
				return new SlotReservation(this, itemId, candidate);
			}
			return null;
		}
	}

	/// <summary>
	/// Restore a committed wildcard binding from the authoritative character_item(space=100) row.
	/// Exact PVF bindings are accepted only at their declared coordinate; wildcard bindings are
	/// accepted only when the persisted coordinate is one of the PVF wildcard cells.
	/// </summary>
	public bool TryRestore(uint itemId, int category, int index)
	{
		if (itemId == 0 || category < 0 || index < 0)
		{
			return false;
		}
		lock (resolveGate)
		{
			(int Category, int Index) slot = (category, index);
			if (map.TryGetValue(itemId, out (int Category, int Index) current))
			{
				return current == slot;
			}
			if (!wildcards.Contains(slot) || occupied.Contains(slot))
			{
				return false;
			}
			map[itemId] = slot;
			occupied.Add(slot);
			return true;
		}
	}

	private void FinishReservation(uint itemId, bool commit)
	{
		lock (resolveGate)
		{
			if (!pendingReservations.TryGetValue(itemId, out PendingReservation? pending))
			{
				return;
			}
			if (commit)
			{
				pending.Committed = true;
			}
			pending.References--;
			if (pending.References > 0)
			{
				return;
			}
			pendingReservations.Remove(itemId);
			if (!pending.Committed)
			{
				map.Remove(itemId);
				occupied.Remove(pending.Slot);
			}
		}
	}

	public int Size(int category)
	{
		return sizes.TryGetValue(category, out int value) ? value : 0;
	}

	/// <summary>Manual collection uses the exact requested, enabled event cell; it never reserves another cell.</summary>
	public bool IsManualStorageSlot(uint itemId, int category, int index)
	{
		return category == EventCategory && IsAllowedCell(itemId, category, index, allowWildcard: true);
	}

	/// <summary>
	/// Validate a persisted coordinate without consulting process-wide item-to-slot assignments.
	/// Event cells accept their declared items or wildcard; other categories require an exact achievement cell.
	/// </summary>
	public bool IsCanonicalSlot(uint itemId, int category, int index)
	{
		return IsAllowedCell(itemId, category, index, allowWildcard: category == EventCategory);
	}

	/// <summary>N346 carries this exact PVF cell QuestId, including the event sentinel -1.</summary>
	public bool TryGetCellQuestId(uint itemId, int category, int index, out int questId)
	{
		questId = 0;
		if (!IsCanonicalSlot(itemId, category, index)
			|| !cells.TryGetValue((category, index), out CellRule? cell)) return false;
		questId = cell.QuestId;
		return true;
	}

	private bool IsAllowedCell(uint itemId, int category, int index, bool allowWildcard)
	{
		return itemId != 0 && category >= 0 && category < CategoryNames.Length
			&& index >= 0 && index < EncodedCategorySlots && index < Size(category)
			&& cells.TryGetValue((category, index), out CellRule? cell) && cell.Enabled
			&& (cell.AllowedItems.Contains(itemId) || allowWildcard && cell.AllowsAny);
	}

	public int Count
	{
		get
		{
			lock (resolveGate)
			{
				return map.Count;
			}
		}
	}

	/// <summary>
	/// 全部「收集任务 → 奖励称号」记录（顺序 = etc/titlebook.etc 的物理顺序）。
	/// 只有 slotType ≥ 0 且 questId &gt; 0、itemId &gt; 0 的格才进这张表：
	/// 未开启格（slotType -1）与通配格（itemId -1）没有任务可核对，不能当作成就奖励。
	/// </summary>
	public IReadOnlyList<TitleCollectionEntryCn115> Entries => entries;

	public static PvfTitleCollectionCatalog FromContent(JsonElement content)
	{
		if (content.ValueKind != JsonValueKind.Object
			|| !content.TryGetProperty("scripts", out JsonElement scripts)
			|| scripts.ValueKind != JsonValueKind.Object
			|| !scripts.TryGetProperty(Script, out JsonElement script))
		{
			throw new InvalidDataException("Missing title book script " + Script);
		}
		return new PvfTitleCollectionCatalog(script);
	}

	private PvfTitleCollectionCatalog(JsonElement script)
	{
		Dictionary<int, int> parsedSizes = [];
		Dictionary<(int Category, int Index), CellRule> parsedCells = [];
		IEnumerable<JsonElement> tokens = script.ValueKind == JsonValueKind.Object
			&& script.TryGetProperty("tokens", out JsonElement array)
			&& array.ValueKind == JsonValueKind.Array
				? array.EnumerateArray()
				: [];

		string? section = null;
		int category = -1;
		List<long> numbers = [];

		foreach (JsonElement token in tokens)
		{
			if (token.ValueKind != JsonValueKind.Array || token.GetArrayLength() < 2)
			{
				continue;
			}
			JsonElement value = token[1];
			if (value.ValueKind == JsonValueKind.String)
			{
				string text = value.GetString() ?? string.Empty;
				if (text.StartsWith('['))
				{
					if (section == "title collection info")
					{
						Flush(numbers, category, parsedSizes, parsedCells);
						numbers.Clear();
					}
					section = text[1..^1];
					if (section == "title collection info")
					{
						category = -1;
					}
					continue;
				}
				if (section == "title collection info")
				{
					string name = text.Trim('`').Trim();
					int found = Array.IndexOf(CategoryNames, name);
					category = found >= 0 ? found : -1;
				}
				continue;
			}
			if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long number))
			{
				continue;
			}
			if (section == "title collection info")
			{
				numbers.Add(number);
			}
		}
		if (section == "title collection info" && numbers.Count > 0)
		{
			Flush(numbers, category, parsedSizes, parsedCells);
		}
		sizes = parsedSizes.ToFrozenDictionary();
		cells = parsedCells.ToFrozenDictionary();
	}

	/// <summary>
	/// 解析一个分类块。真实 token 规则（对照 S4A12 `ParseTitleBookEtc`，PVF 实读验证）：
	///   numbers[0]   = 该分类真实容量
	///   之后重复： index, slotType [, questId, itemCount, itemId × itemCount]
	///   slotType &lt; 0 → 该格未开启（没有后续 token）
	///   itemId == -1 → 通配格（任意真实称号可放）
	///
	/// 旧实现按 `0 questId n itemId index` 读，五个分类全部错位，
	/// 结果只有极少数称号能查到格 —— 这就是“分类都在 PVF 里，游戏里却放不进去”的根因。
	/// </summary>
	private void Flush(List<long> numbers, int category, Dictionary<int, int> parsedSizes,
		Dictionary<(int Category, int Index), CellRule> parsedCells)
	{
		if (category < 0 || numbers.Count == 0 || numbers[0] is <= 0 or > EncodedCategorySlots)
		{
			return;
		}
		int capacity = (int)numbers[0];
		if (!parsedSizes.TryAdd(category, capacity))
		{
			throw new InvalidDataException($"Duplicate title collection category {category}");
		}
		int position = 1;
		while (position + 1 < numbers.Count)
		{
			long index = numbers[position];
			long slotType = numbers[position + 1];
			position += 2;
			if (index < 0 || index >= capacity)
			{
				// 不是格首，说明该分类块结束或数据漂移，停止本块。
				break;
			}
			if (slotType < 0)
			{
				AddCell(new CellRule(false, false, Array.Empty<uint>().ToFrozenSet(), -1));
				continue;
			}
			if (position + 1 >= numbers.Count)
			{
				break;
			}
			long questId = numbers[position];
			long count = numbers[position + 1];
			position += 2;
			if (questId is < int.MinValue or > int.MaxValue)
			{
				throw new InvalidDataException("Title collection QuestId exceeds native i32");
			}
			if (count < 0 || count > numbers.Count - position)
			{
				break;
			}
			HashSet<uint> allowedItems = [];
			bool allowsAny = false;
			for (int i = 0; i < (int)count; i++)
			{
				long item = numbers[position + i];
				if (item == -1)
				{
					allowsAny = true;
				}
				else if (item > 0 && item <= uint.MaxValue)
				{
					allowedItems.Add((uint)item);
					if (!map.ContainsKey((uint)item))
					{
						map[(uint)item] = (category, (int)index);
						occupied.Add((category, (int)index));
						if (questId is > 0 and <= int.MaxValue && item <= int.MaxValue)
						{
							entries.Add(new TitleCollectionEntryCn115(category, (int)index, (int)questId, (int)item));
						}
					}
				}
			}
			AddCell(new CellRule(true, allowsAny, allowedItems.ToFrozenSet(), (int)questId));
			if (allowsAny)
			{
				wildcards.Add((category, (int)index));
			}
			position += (int)count;

			void AddCell(CellRule rule)
			{
				if (!parsedCells.TryAdd((category, (int)index), rule))
				{
					throw new InvalidDataException($"Duplicate title collection cell {category}/{index}");
				}
			}
		}
	}

	/// <summary>
	/// 服务端解析「这件称号该放哪一格」：精确命中优先；否则落到该分类第一个通配格
	/// （S4A12 的 `TryResolveTitleBookSlotForItem` 同语义：请求格不允许时按容量顺序找第一个允许的格）。
	/// </summary>
	public bool TryResolve(uint itemId, out int category, out int index)
	{
		if (itemId == 0)
		{
			category = -1;
			index = -1;
			return false;
		}
		lock (resolveGate)
		{
			// Do not expose an uncommitted binding to non-transactional readers. The holder may
			// still roll it back if its SQLite transaction fails.
			if (pendingReservations.TryGetValue(itemId, out PendingReservation? pending) && !pending.Committed)
			{
				category = -1;
				index = -1;
				return false;
			}
			if (map.TryGetValue(itemId, out (int Category, int Index) exact))
			{
				category = exact.Category;
				index = exact.Index;
				return true;
			}
			// 通配格要**逐件分配、互不重叠**：旧实现所有查不到精确格的称号都返回同一个
			// (4,10)，结果它们互相覆盖（日志 dup=4，6 件只排进 2 格）。
			// 这里按顺序取下一个未被占用的通配格，并记住绑定关系，保证同一件称号永远同一格。
			foreach ((int Category, int Index) candidate in wildcards)
			{
				if (occupied.Contains(candidate))
				{
					continue;
				}
				occupied.Add(candidate);
				map[itemId] = candidate;
				category = candidate.Category;
				index = candidate.Index;
				return true;
			}
			category = -1;
			index = -1;
			return false;
		}
	}

}
