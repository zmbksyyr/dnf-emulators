using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;


























































/// <summary>称号簿一次操作的结果码。与其它 Cn115* 域一致：拒绝走状态码，不抛异常。</summary>
public enum TitleBookStatus
{
	Applied = 1,
	Cleared = 2,
	SlotOutOfRange = 3,
	NotATitle = 4,
	NotOwned = 5,
	InvalidIdentity = 6,
	CatalogUnavailable = 7,
	SameSlot = 8,

	/// <summary>
	/// 称号在 PVF 装备页上是称号，但不在 etc/titlebook.etc 的收藏表里 ⇒ 客户端没有对应格子。
	/// 这种称号放进展示栏也渲染不出来（回包 f2/f3 无解），所以必须在**改库之前**拒绝。
	/// </summary>
	NotInCollection = 10,
	// 装备槽优先：这件称号已经装备在角色面板槽 13（或请求把装备页 space=3 当成「放入来源」）。
	// 事故（玩家把称号拖到角色面板 → 客户端发 (1,404) space=3 slot=13）之后新增的拒绝码，
	// 语义是「这件事不由称号簿管」，不是错误码，所以不写进任何 S2C。
	EquippedSlotAuthoritative = 9
}

/// <summary>
/// 「这个物品是不是称号」的来源抽象。默认实现读 PVF 装备页；
/// 单测/离线可换字典注入（禁猜测：catalog 不可用时一律拒绝，不按 id 段猜）。
/// </summary>
public interface ITitleCatalogCn115
{
	/// <summary>catalog 是否可用（PVF 未加载 / 取不到条目时应返回 false）。</summary>
	bool Available { get; }

	/// <summary>称号定义；不是称号返回 null。</summary>
	TitleDefinitionCn115? Find(int itemId);
}

/// <summary>
/// 称号定义。<paramref name="Animation"/> 来自 PVF [custom animation]，
/// 即客户端「替换称号动画」要播的那条 ani；读不到就为 null（不编默认值）。
/// </summary>
public sealed record TitleDefinitionCn115(int ItemId, string? Animation);

/// <summary>
/// PVF 装备页 → 称号定义。判据逐字来自 equipment/character/common/title/100330003.equ：
/// <code>
/// [equipment type]
///     `[title name]`	1
/// [custom animation]
///     `TitleAnimation/dream_greenplainbear.ani`
/// [/custom animation]
/// </code>
/// </summary>
public sealed class PvfTitleCatalogCn115(Func<int, PvfContentRecord?> equipment) : ITitleCatalogCn115
{
	/// <summary>PVF 段名（逐字，含方括号）。</summary>
	public const string EquipmentTypeSection = "[equipment type]";

	/// <summary>PVF 里称号的 equipment type token（逐字）。</summary>
	public const string TitleTypeToken = "[title name]";

	/// <summary>PVF 段名（逐字）。</summary>
	public const string CustomAnimationSection = "[custom animation]";

	private readonly Dictionary<int, TitleDefinitionCn115?> cache = new();

	private readonly object gate = new();

	public bool Available
	{
		get
		{
			try
			{
				return equipment(PvfProbeItem) is not null;
			}
			catch
			{
				return false;
			}
		}
	}

	/// <summary>
	/// 可用性探针：100330003 = equipment/character/common/title/100330003.equ（实测存在的称号页）。
	/// 探针只用于判断「PVF 读得到」，不参与任何业务判断。
	/// </summary>
	public const int PvfProbeItem = 100330003;

	public TitleDefinitionCn115? Find(int itemId)
	{
		if (itemId <= 0)
		{
			return null;
		}
		lock (gate)
		{
			if (cache.TryGetValue(itemId, out TitleDefinitionCn115? cached))
			{
				return cached;
			}
			TitleDefinitionCn115? definition = Read(itemId);
			cache[itemId] = definition;
			return definition;
		}
	}

	private TitleDefinitionCn115? Read(int itemId)
	{
		PvfContentRecord? page = equipment(itemId);
		if (page is null)
		{
			return null;
		}
		if (!Strings(Section(page.Sections, EquipmentTypeSection))
			.Any(static s => string.Equals(s, TitleTypeToken, StringComparison.Ordinal)))
		{
			return null;
		}
		string? animation = Strings(Section(page.Sections, CustomAnimationSection)).FirstOrDefault();
		return new TitleDefinitionCn115(itemId, string.IsNullOrWhiteSpace(animation) ? null : animation);
	}

	private static JsonElement? Section(JsonElement sections, string name)
	{
		if (sections.ValueKind != JsonValueKind.Object)
		{
			return null;
		}
		if (!sections.TryGetProperty(name, out JsonElement value))
		{
			return null;
		}
		return value;
	}

	/// <summary>
	/// PVF 段值是「数组套数组套字符串」：[[ "[title name]", "1" ], ...]。
	/// 这里做扁平化，取所有字符串 token；数字 token 以 InvariantCulture 渲染成字符串。
	/// </summary>
	private static IEnumerable<string> Strings(JsonElement? section)
	{
		if (section is not JsonElement element)
		{
			yield break;
		}
		switch (element.ValueKind)
		{
			case JsonValueKind.String:
				yield return element.GetString() ?? string.Empty;
				break;
			case JsonValueKind.Number:
				yield return element.GetRawText();
				break;
			case JsonValueKind.Array:
				foreach (JsonElement child in element.EnumerateArray())
				{
					foreach (string text in Strings(child))
					{
						yield return text;
					}
				}
				break;
			default:
				yield return element.GetRawText();
				break;
		}
	}
}

/// <summary>称号簿里的一条「已拥有」记录。</summary>
public sealed record TitleEntryCn115(int ItemId, long ObtainedAt, long Source);

/// <summary>称号展示栏的一个格子。Slot 从 0 起；ItemId = 0 表示空。</summary>
public sealed record TitleSlotCn115(int Slot, int ItemId);

/*
 * ============================================================================
 * 事故背景（2026-10-30，线上真事故）——「称号卡在装备槽 13 拿不下来」
 * ============================================================================
 * 复现：玩家把称号拖到**角色面板**（不是称号簿），客户端发的是同一条 C2S (1,404)，
 *       body 里 space=3 / slot=13（space 3 = 装备页，槽 13 = [title name]，见
 *       Cn115EquipmentSlots.Type(13) 逐字返回 "[title name]"）。
 * 旧代码：Cn115TitleBookHandler 不看 space，一律走 PlaceFromInventory（背包 → 称号簿语义），
 *       于是：
 *         · cn115_character_title_slot 多了一条展示行（同一件称号被记了两份归属）；
 *         · 回包回的是「放入成功」语义，客户端把本地状态也切成「在展示栏」；
 *         · 玩家再点「取出」时，客户端认为称号在簿子里、服务端认为在装备槽，
 *           两边都不认为自己该负责 ⇒ 称号卡在 character_item(space=3, slot=13) 拿不下来。
 * 修复原则（本文件）：
 *   ① space=3 的 (1,404) 一律不进 PlaceFromInventory，只记日志、不回「放入」类 S2C；
 *   ② 同一件称号在 character_item(space=3, slot=13) 与 cn115_character_title_slot 里
 *      只能有一份归属，**装备槽优先**；开服/登录各对账一次（幂等）；
 *   ③ 任何异常路径都不许留下「已装备但拿不下来」：簿子侧修不动就把称号从槽 13
 *      退回背包第一个空位（space=0, slot=9..64，与 Cn115Inventory 的背包格约定一致）。
 * ============================================================================
 */

/// <summary>
/// 称号相关的槽位常量（全部取自既有代码的约定，不是新猜的）：
///   · EquipSpace / TitleSlot：角色面板装备页 = space 3（<see cref="Cn115EquipmentSlots.EquippedSpace"/>），
///     槽 13 = "[title name]"（Cn115EquipmentSlots.Type(13)）。
///   · BagSpace / BagFirstSlot / BagLastSlot：背包 = space 0，装备背包格 9..EquipmentBagLastSlot，
///     与 Cn115Inventory.GrantOnce(..., fallbackSpace:0, firstSlot:9, lastSlot:options.EquipmentBagLastSlot)
///     以及 Cn115BootstrapOptions 的默认值 64 一致。
/// </summary>
public static class Cn115TitleSlots
{
	public const byte EquipSpace = 3;

	public const short TitleSlot = 13;

	public const byte BagSpace = 0;

	public const short BagFirstSlot = 9;

	public const short BagLastSlot = 64;
}

/// <summary>
/// 一次称号对账的结果。<see cref="Key"/> 是幂等键（title-reconcile:{account}:{character}）；
/// Changed=false 表示这一遍一条都没改 —— 重复对账就是这个形状（幂等的自证）。
/// </summary>
public sealed record TitleReconcileReportCn115(
	string Key,
	int Equipped,
	int DuplicateSlots,
	int OrphanSlots,
	int ReturnedToBag,
	int Granted,
	bool Changed);

/// <summary>把称号从装备槽退回背包的结果。Moved=false 时 Reason 说明原因（不在槽 13 就是 not-equipped）。</summary>
public sealed record TitleRelocationCn115(bool Moved, int Slot, string Reason);

/// <summary>
/// 重登时称号幻化的恢复结果。<paramref name="ItemId"/> = 保留的外观称号（0 = 没有）；
/// <paramref name="Cleared"/> = 本次是否因为「幻化指向的称号已不在簿子里」而被清掉。
/// </summary>
public sealed record TitleIllusionRestoreCn115(int ItemId, bool Cleared, string? Reason);


/// <summary>称号簿快照（S2C 一旦取证，直接按这个结构序列化）。</summary>
public sealed record TitleBookViewCn115(
	IReadOnlyList<TitleEntryCn115> Owned,
	IReadOnlyList<TitleSlotCn115> Slots,
	int Animation,
	int Capacity)
{
	public int Occupied => Slots.Count(static s => s.ItemId > 0);
}

/// <summary>一次操作的结果（状态码 + 拒绝原因 + 操作后的快照）。</summary>
public sealed record TitleBookOutcome(TitleBookStatus Status, string? Reason = null, TitleBookViewCn115? View = null)
{
	public bool Ok => Status is TitleBookStatus.Applied or TitleBookStatus.Cleared;
}








public sealed class Cn115TitleBookStore(SqliteConnectionFactory factory, int capacity = Cn115TitleBook.DefaultCapacity)
{
	private readonly object gate = new();

	private bool migrated;

	/// <summary>
	/// 展示栏硬上限，也是本类的写入校验上限。必须等于「客户端能寻址的格子数」：
	/// 回包 f1 被客户端当成展示栏下标直接查表（0x4FB6600），写进第 11 格 = 越界读。
	/// </summary>
	public int Capacity { get; } = Cn115TitleBook.ClampCapacity(capacity);

	/// <summary>上一次 <see cref="EnsureSchema"/> 回收的脏行数（0 = 库干净）。装配点用它落一行日志。</summary>
	public int LastRepairRows { get; private set; }

	public void EnsureSchema()
	{
		lock (gate)
		{
			if (migrated)
			{
				return;
			}
			using SqliteConnection connection = factory.Open();
			using SqliteCommand command = connection.CreateCommand();
			command.CommandText = """
				CREATE TABLE IF NOT EXISTS cn115_character_title_book(
					character_id INTEGER NOT NULL,
					item_id      INTEGER NOT NULL CHECK(item_id > 0),
					obtained_at  INTEGER NOT NULL,
					source       INTEGER NOT NULL DEFAULT 0,
					PRIMARY KEY(character_id, item_id)
				);
				CREATE TABLE IF NOT EXISTS cn115_character_title_slot(
					character_id INTEGER NOT NULL,
					slot_index   INTEGER NOT NULL CHECK(slot_index >= 0),
					item_id      INTEGER NOT NULL CHECK(item_id > 0),
					placed_at    INTEGER NOT NULL,
					PRIMARY KEY(character_id, slot_index),
					UNIQUE(character_id, item_id)
				);
				CREATE TABLE IF NOT EXISTS cn115_character_title_animation(
					character_id INTEGER PRIMARY KEY,
					item_id      INTEGER NOT NULL CHECK(item_id > 0)
				);
				CREATE TABLE IF NOT EXISTS cn115_character_title_illusion(
					character_id INTEGER PRIMARY KEY,
					item_id      INTEGER NOT NULL CHECK(item_id > 0),
					selected_at  INTEGER NOT NULL
				);
				CREATE TABLE IF NOT EXISTS cn115_character_title_reconcile(
					character_id INTEGER PRIMARY KEY,
					last_key     TEXT NOT NULL,
					last_at      INTEGER NOT NULL,
					fixed_count  INTEGER NOT NULL
				);
				""";
			command.ExecuteNonQuery();
			LastRepairRows = Repair(connection);
			migrated = true;
		}
	}

	/// <summary>
	/// 开库一次的不变量修复（幂等，重复跑 changes 恒为 0）。三张表之间的四条不变量在这里落地，
	/// 每条都对应一条真实可复现的「幽灵 / 卡死」路径：
	///   ① 同一称号占多个槽 —— 老库的 cn115_character_title_slot 由更早的 CREATE TABLE IF NOT EXISTS 建出，
	///      那时没有 UNIQUE(character_id,item_id)，而 IF NOT EXISTS 不会给已有表补约束。留着就是
	///      「同一个称号两个格子」，客户端 MoveItem 只搬得动一份，另一份永远点不到也清不掉。
	///   ② 槽号越界（≥ 容量）—— 容量被 DFO_TITLE_CAPACITY 调小过，或由旧实现的 Insert 写进 10..99。
	///      客户端只有 10 格，这些行既渲染不出来、Remove 也会被 SlotOutOfRange 挡掉 = 永久卡死。
	///   ③ 槽里的称号不在「已拥有」表 —— 跨表幽灵：视图说有格子、拥有集合说没有；「取出」会清掉槽
	///      但玩家看不到它，重新放入又会被 SameSlot/UNIQUE 卡住。
	///   ④ 动画指向未拥有的称号 —— 客户端按 item 找 [custom animation]，查不到就是空动作。
	///   ⑤ 幻化指向未拥有的称号 —— 与 ④ 同源，但幻化是「显示成哪个称号」，
	///      悬空时客户端会拿一个查不到的 item 去渲染外观（更新日志 481/486 行把它和动画分开存的原因）。
	/// 顺序有讲究：先 ①（消重）再建唯一索引，否则 CREATE UNIQUE INDEX 会被脏数据顶回来。
	/// </summary>
	private int Repair(SqliteConnection connection)
	{
		try
		{
			// C560 appearance validity belongs to canonical space100 instances and current PVF,
			// not this historical ownership mirror. Its dedicated service reconciles selections.
			using SqliteCommand command = connection.CreateCommand();
			command.CommandText = """
				DELETE FROM cn115_character_title_slot
				WHERE rowid NOT IN (
					SELECT MIN(rowid) FROM cn115_character_title_slot GROUP BY character_id, item_id
				);
				DELETE FROM cn115_character_title_slot
				WHERE slot_index < 0 OR slot_index >= $cap;
				DELETE FROM cn115_character_title_slot
				WHERE NOT EXISTS (
					SELECT 1 FROM cn115_character_title_book b
					WHERE b.character_id = cn115_character_title_slot.character_id
					  AND b.item_id = cn115_character_title_slot.item_id
				);
				DELETE FROM cn115_character_title_illusion
				WHERE NOT EXISTS (
					SELECT 1 FROM cn115_character_title_book b
					WHERE b.character_id = cn115_character_title_illusion.character_id
					  AND b.item_id = cn115_character_title_illusion.item_id
				);
				CREATE UNIQUE INDEX IF NOT EXISTS ux_cn115_character_title_slot_item
				ON cn115_character_title_slot(character_id, item_id);
				""";
			command.Parameters.AddWithValue("$cap", Capacity);
			return command.ExecuteNonQuery();
		}
		catch (SqliteException)
		{
			// 修复失败不许变成启动失败：唯一索引建不出来时，Place 的「先按 item 删再插」仍然是
			// 应用层保证，只是少了 DB 兜底。标记 -1 让装配点记一行，下一次开库再试。
			return -1;
		}
	}

	public IReadOnlyList<TitleEntryCn115> Owned(long character)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			SELECT item_id, obtained_at, source
			FROM cn115_character_title_book
			WHERE character_id=$c
			ORDER BY obtained_at, item_id
			""";
		command.Parameters.AddWithValue("$c", character);
		using SqliteDataReader reader = command.ExecuteReader();
		List<TitleEntryCn115> entries = new();
		while (reader.Read())
		{
			entries.Add(new TitleEntryCn115(reader.GetInt32(0), reader.GetInt64(1), reader.GetInt64(2)));
		}
		return entries;
	}

	public bool Owns(long character, int itemId)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT 1 FROM cn115_character_title_book WHERE character_id=$c AND item_id=$i";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$i", itemId);
		return command.ExecuteScalar() is not null;
	}

	public bool Grant(long character, int itemId, long source, long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_character_title_book(character_id, item_id, obtained_at, source)
			VALUES($c,$i,$now,$s)
			ON CONFLICT(character_id, item_id) DO NOTHING
			""";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$i", itemId);
		command.Parameters.AddWithValue("$now", now);
		command.Parameters.AddWithValue("$s", source);
		return command.ExecuteNonQuery() > 0;
	}

	public IReadOnlyList<TitleSlotCn115> Slots(long character, int capacity)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		return ReadSlots(connection, null, character, Limit(capacity));
	}

	/// <summary>
	/// 一次连接内的快照（拥有集合 + 展示栏 + 动画）。
	/// 以前 <see cref="Cn115TitleBook.Book"/> 用三个连接各读一次：并发写入时会把「刚 grant、还没 place」
	/// 和「place 前读到的槽位表」拼进同一个视图 —— 回包里的 occupied/槽位和库里的真实状态不是一个时刻的。
	/// 读事务（deferred，不拿写锁）让三张表来自同一个快照。
	/// </summary>
	public TitleBookViewCn115 View(long character, int capacity)
	{
		EnsureSchema();
		int limit = Limit(capacity);
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
		List<TitleEntryCn115> owned;
		using (SqliteCommand command = connection.CreateCommand())
		{
			command.Transaction = transaction;
			command.CommandText = """
				SELECT item_id, obtained_at, source
				FROM cn115_character_title_book
				WHERE character_id=$c
				ORDER BY obtained_at, item_id
				""";
			command.Parameters.AddWithValue("$c", character);
			using SqliteDataReader reader = command.ExecuteReader();
			owned = new List<TitleEntryCn115>();
			while (reader.Read())
			{
				owned.Add(new TitleEntryCn115(reader.GetInt32(0), reader.GetInt64(1), reader.GetInt64(2)));
			}
		}
		IReadOnlyList<TitleSlotCn115> slots = ReadSlots(connection, transaction, character, limit);
		int animation;
		using (SqliteCommand command = connection.CreateCommand())
		{
			command.Transaction = transaction;
			command.CommandText = "SELECT item_id FROM cn115_character_title_animation WHERE character_id=$c";
			command.Parameters.AddWithValue("$c", character);
			object? value = command.ExecuteScalar();
			animation = value is null or DBNull ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);
		}
		transaction.Commit();
		return new TitleBookViewCn115(owned, slots, animation, limit);
	}

	/// <summary>
	/// 读展示栏。两个过滤条件是「视图看不见的行 = 幽灵行」的护栏，与 <see cref="Repair"/> 同源：
	///   · 越界槽（≥ 容量）不返回 —— 客户端渲染不出来，返回了只会让 occupied 虚高；
	///   · 槽里的称号必须还在「已拥有」表里（EXISTS 连表）—— 否则就是「格子有、书里没有」的幽灵。
	/// 这两条只影响读数，脏行由 Repair 真正清掉。
	/// </summary>
	private static IReadOnlyList<TitleSlotCn115> ReadSlots(SqliteConnection connection, SqliteTransaction? transaction, long character, int limit)
	{
		Dictionary<int, int> placed = new();
		using (SqliteCommand command = connection.CreateCommand())
		{
			command.Transaction = transaction;
			command.CommandText = """
				SELECT s.slot_index, s.item_id
				FROM cn115_character_title_slot s
				WHERE s.character_id=$c
				  AND s.slot_index >= 0 AND s.slot_index < $cap
				  AND EXISTS(
					SELECT 1 FROM cn115_character_title_book b
					WHERE b.character_id=s.character_id AND b.item_id=s.item_id
				  )
				""";
			command.Parameters.AddWithValue("$c", character);
			command.Parameters.AddWithValue("$cap", limit);
			using SqliteDataReader reader = command.ExecuteReader();
			while (reader.Read())
			{
				placed[reader.GetInt32(0)] = reader.GetInt32(1);
			}
		}
		List<TitleSlotCn115> slots = new List<TitleSlotCn115>(limit);
		for (int slot = 0; slot < limit; slot++)
		{
			slots.Add(new TitleSlotCn115(slot, placed.TryGetValue(slot, out int itemId) ? itemId : 0));
		}
		return slots;
	}

	/// <summary>调用方传进来的容量只能是「本类的上限以内」，超出按上限算（绝不放大）。</summary>
	private int Limit(int capacity)
	{
		return capacity <= 0 ? Capacity : Math.Min(capacity, Capacity);
	}

	/// <summary>
	/// 一次放入的结果。<see cref="Placed"/> = 真的写进槽了；<see cref="Granted"/> = 这一笔顺手在
	/// 「已拥有」表里新建了记录（grantIfMissing 才可能为 true）。拒绝时 <see cref="Reason"/> 给出原因，
	/// 并且**库里一行都没动**（整个方法一个写事务）。
	/// </summary>
	public readonly record struct TitleSlotWrite(bool Placed, bool Granted, string? Reason)
	{
		public static TitleSlotWrite Reject(string reason)
		{
			return new TitleSlotWrite(false, false, reason);
		}
	}

	public TitleSlotWrite Place(long character, int slot, int itemId, long now, bool grantIfMissing = false, long source = 0L)
	{
		return PlaceCore(character, slot, itemId, now, grantIfMissing, source, null);
	}

	public TitleSlotWrite PlaceFromInventory(long character, int slot, int itemId, long now, int sourceSpace, int sourceSlot, long source)
	{
		if (sourceSpace != Cn115TitleSlots.BagSpace || sourceSlot < Cn115TitleSlots.BagFirstSlot)
		{
			return TitleSlotWrite.Reject($"source address ({sourceSpace},{sourceSlot}) is not an ordinary bag slot");
		}
		return PlaceCore(character, slot, itemId, now, grantIfMissing: true, source, (sourceSpace, sourceSlot));
	}

	/// <summary>
	/// 放入（唯一写入口）。同一称号只允许占一个槽（UNIQUE + 显式DELETE item_id），
	/// 目标槽原有称号被顶掉（回到「未放入」，不删拥有记录）。整个过程一个 BEGIN IMMEDIATE 写事务：
	///   · BEGIN IMMEDIATE 先拿写锁 ⇒ 「两个连接同时读到同一空槽再各自插入」这种竞态在锁上串行化，
	///     不会出现后写者把先写者顶掉却又不报错（= 客户端显示 A、库里是 B）；
	///   · 「已拥有」校验放在同一事务内 ⇒ 先 Owns() 再 Place() 之间称号被撤走也不会写出孤立槽行
	///     （旧代码的 TOCTOU：格子有、书里没有）；
	///   · grantIfMissing 让「登记拥有 + 放入」原子化；普通背包入口还在同一事务消费精确来源行，
	///     来源变化、展示槽写入失败或其它异常都不会留下称号簿与背包的分裂状态。
	/// </summary>
	private TitleSlotWrite PlaceCore(long character, int slot, int itemId, long now, bool grantIfMissing, long source, (int Space, int Slot)? inventorySource)
	{
		EnsureSchema();
		if (character <= 0 || itemId <= 0)
		{
			return TitleSlotWrite.Reject($"bad identity character={character} item={itemId}");
		}
		if (slot < 0 || slot >= Capacity)
		{
			return TitleSlotWrite.Reject($"slot {slot} outside 0..{Capacity - 1}");
		}
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		if (inventorySource is { } sourceAddress)
		{
			using SqliteCommand consume = connection.CreateCommand();
			consume.Transaction = transaction;
			consume.CommandText = "DELETE FROM character_item WHERE character_id=$c AND space=$space AND slot=$slot AND item_id=$i";
			consume.Parameters.AddWithValue("$c", character);
			consume.Parameters.AddWithValue("$space", sourceAddress.Space);
			consume.Parameters.AddWithValue("$slot", sourceAddress.Slot);
			consume.Parameters.AddWithValue("$i", itemId);
			if (consume.ExecuteNonQuery() != 1)
			{
				transaction.Rollback();
				return TitleSlotWrite.Reject($"source item {itemId} changed at ({sourceAddress.Space},{sourceAddress.Slot})");
			}
		}
		// 装备槽优先（事故不变量，最后一道闸）：同一件称号不能同时「装备在槽 13」和「放进展示栏」。
		// 检查放在同一个写事务里 ⇒ 与调用方前面的 Owns()/EquippedAtTitleSlot() 之间没有 TOCTOU 窗口：
		// 就算并发把称号穿上了身，这里也会在锁上被串行化掉，不会写出第二份归属。
		using (SqliteCommand equipped = connection.CreateCommand())
		{
			equipped.Transaction = transaction;
			equipped.CommandText = "SELECT EXISTS(SELECT 1 FROM character_item WHERE character_id=$c AND space=3 AND slot=13 AND item_id=$i)";
			equipped.Parameters.AddWithValue("$c", character);
			equipped.Parameters.AddWithValue("$i", itemId);
			if (Convert.ToInt32(equipped.ExecuteScalar(), CultureInfo.InvariantCulture) == 1)
			{
				transaction.Rollback();
				return TitleSlotWrite.Reject($"item {itemId} is equipped at ({Cn115TitleSlots.EquipSpace},{Cn115TitleSlots.TitleSlot}); the equip slot wins");
			}
		}
		bool granted = false;
		if (grantIfMissing)
		{
			using SqliteCommand grant = connection.CreateCommand();
			grant.Transaction = transaction;
			grant.CommandText = """
				INSERT INTO cn115_character_title_book(character_id, item_id, obtained_at, source)
				VALUES($c,$i,$now,$s)
				ON CONFLICT(character_id, item_id) DO NOTHING
				""";
			grant.Parameters.AddWithValue("$c", character);
			grant.Parameters.AddWithValue("$i", itemId);
			grant.Parameters.AddWithValue("$now", now);
			grant.Parameters.AddWithValue("$s", source);
			granted = grant.ExecuteNonQuery() > 0;
		}
		using (SqliteCommand owned = connection.CreateCommand())
		{
			owned.Transaction = transaction;
			owned.CommandText = "SELECT 1 FROM cn115_character_title_book WHERE character_id=$c AND item_id=$i";
			owned.Parameters.AddWithValue("$c", character);
			owned.Parameters.AddWithValue("$i", itemId);
			if (owned.ExecuteScalar() is null)
			{
				transaction.Rollback();
				return TitleSlotWrite.Reject($"item {itemId} not in title book");
			}
		}
		using (SqliteCommand clear = connection.CreateCommand())
		{
			clear.Transaction = transaction;
			clear.CommandText = """
				DELETE FROM cn115_character_title_slot
				WHERE character_id=$c AND (slot_index=$slot OR item_id=$i)
				""";
			clear.Parameters.AddWithValue("$c", character);
			clear.Parameters.AddWithValue("$slot", slot);
			clear.Parameters.AddWithValue("$i", itemId);
			clear.ExecuteNonQuery();
		}
		using (SqliteCommand insert = connection.CreateCommand())
		{
			insert.Transaction = transaction;
			insert.CommandText = """
				INSERT INTO cn115_character_title_slot(character_id, slot_index, item_id, placed_at)
				VALUES($c,$slot,$i,$now)
				""";
			insert.Parameters.AddWithValue("$c", character);
			insert.Parameters.AddWithValue("$slot", slot);
			insert.Parameters.AddWithValue("$i", itemId);
			insert.Parameters.AddWithValue("$now", now);
			insert.ExecuteNonQuery();
		}
		transaction.Commit();
		return new TitleSlotWrite(true, granted, null);
	}

	public bool Clear(long character, int slot)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "DELETE FROM cn115_character_title_slot WHERE character_id=$c AND slot_index=$slot";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$slot", slot);
		return command.ExecuteNonQuery() > 0;
	}

	public int Animation(long character)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT item_id FROM cn115_character_title_animation WHERE character_id=$c";
		command.Parameters.AddWithValue("$c", character);
		object? value = command.ExecuteScalar();
		return value is null or DBNull ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// 设置展示动画。写入条件里带了「这个称号必须已被拥有」——旧实现只依赖调用方先 Owns()，
	/// 于是「查拥有 → 写动画」之间有窗口，而且任何绕过业务层的调用方都能写出
	/// 「动画指向一个没拥有的称号」（客户端按 item 找 [custom animation]，查不到 = 空动作）。
	/// 现在拥有校验和写入是同一条语句，返回 false 表示没落库（不拥有 / 非法 id）。
	/// </summary>
	public bool SetAnimation(long character, int itemId)
	{
		EnsureSchema();
		if (character <= 0 || itemId <= 0)
		{
			return false;
		}
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_character_title_animation(character_id, item_id)
			SELECT $c, $i FROM (SELECT 1)
			WHERE EXISTS(SELECT 1 FROM cn115_character_title_book WHERE character_id=$c AND item_id=$i)
			ON CONFLICT(character_id) DO UPDATE SET item_id=excluded.item_id
			""";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$i", itemId);
		return command.ExecuteNonQuery() > 0;
	}

	






	public int Illusion(long character)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT item_id FROM cn115_character_title_illusion WHERE character_id=$c";
		command.Parameters.AddWithValue("$c", character);
		object? value = command.ExecuteScalar();
		return value is null or DBNull ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// 设置幻化。与 <see cref="SetAnimation"/> 同一条护栏：拥有校验和写入必须同一条语句，
	/// 否则「查拥有 → 写幻化」之间能插进一次移除，留下指向未拥有称号的外观。
	/// 返回 false = 没落库（不拥有 / 非法 id）。
	/// </summary>
	public bool SetIllusion(long character, int itemId, long now)
	{
		EnsureSchema();
		if (character <= 0 || itemId <= 0)
		{
			return false;
		}
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			INSERT INTO cn115_character_title_illusion(character_id, item_id, selected_at)
			SELECT $c, $i, $now FROM (SELECT 1)
			WHERE EXISTS(SELECT 1 FROM cn115_character_title_book WHERE character_id=$c AND item_id=$i)
			ON CONFLICT(character_id) DO UPDATE SET item_id=excluded.item_id, selected_at=excluded.selected_at
			""";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$i", itemId);
		command.Parameters.AddWithValue("$now", now);
		return command.ExecuteNonQuery() > 0;
	}

	/// <summary>解除幻化（回到「显示实际装备的称号」）。返回是否真的删掉了一行。</summary>
	public bool ClearIllusion(long character)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "DELETE FROM cn115_character_title_illusion WHERE character_id=$c";
		command.Parameters.AddWithValue("$c", character);
		return command.ExecuteNonQuery() > 0;
	}

	/// <summary>
	/// 展示栏某个槽当前放的称号（0 = 空）。
	/// 取出前先读它：清掉展示行之后要靠它判断「这件称号是不是还装备在槽 13」。
	/// </summary>
	public int SlotItem(long character, int slot)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT item_id FROM cn115_character_title_slot WHERE character_id=$c AND slot_index=$slot";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$slot", slot);
		object? value = command.ExecuteScalar();
		return value is null or DBNull ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);
	}

	/// <summary>这件称号现在是不是装备在角色面板的称号槽（space=3, slot=13）。</summary>
	public bool EquippedAtTitleSlot(long character, int itemId)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT EXISTS(SELECT 1 FROM character_item WHERE character_id=$c AND space=3 AND slot=13 AND item_id=$i)";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$i", itemId);
		return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
	}

	/// <summary>
	/// 装备槽 13 上的称号 item id（正常最多一条）。
	/// 对账之后用它补「拥有记录」：称号在槽 13 却不在拥有表里时，客户端称号簿里看不到它，
	/// 也就点不到「取出」—— 这同样会变成「已装备但拿不下来」。
	/// </summary>
	public IReadOnlyList<int> EquippedTitleItems(long character)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT item_id FROM character_item WHERE character_id=$c AND space=3 AND slot=13 ORDER BY instance_id";
		command.Parameters.AddWithValue("$c", character);
		using SqliteDataReader reader = command.ExecuteReader();
		List<int> items = new List<int>();
		while (reader.Read())
		{
			items.Add(reader.GetInt32(0));
		}
		return items;
	}

	/// <summary>
	/// 把装备在称号槽（space=3, slot=13）的称号退回背包第一个空位（space=0, slot 9..64）。
	/// 幂等：道具已经不在槽 13 → not-equipped，一行都不改；背包满 → bag-full，同样不改库。
	/// 这是「称号卡在槽 13 拿不下来」的最后一条出路：只要背包还有空格，就一定能把它从装备槽挪走。
	/// </summary>
	public TitleRelocationCn115 ReturnEquippedToBag(long account, long character, int itemId)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		if (!CharacterExists(connection, transaction, account, character))
		{
			return new TitleRelocationCn115(false, -1, "identity");
		}
		List<(long Instance, int Item, byte[] State)> rows = EquippedRows(connection, transaction, character, itemId);
		if (rows.Count == 0)
		{
			return new TitleRelocationCn115(false, -1, "not-equipped");
		}
		(long Instance, int Item, byte[] State) row = rows[0];
		short bagSlot = FirstFreeBagSlot(connection, transaction, character);
		if (bagSlot < 0)
		{
			return new TitleRelocationCn115(false, -1, "bag-full");
		}
		if (!MoveToBag(connection, transaction, character, row.Instance, row.Item, row.State, bagSlot))
		{
			return new TitleRelocationCn115(false, -1, "relocation-race");
		}
		transaction.Commit();
		return new TitleRelocationCn115(true, bagSlot, "moved");
	}

	/// <summary>
	/// 对账（幂等）。同一份数据重复跑，第二遍的 DuplicateSlots / OrphanSlots / ReturnedToBag 全是 0。
	/// 规则（顺序即优先级，逐条对应事故）：
	///   ① 装备槽(space=3, slot=13)优先：展示栏里凡是与装备槽同一件称号的行，删掉展示行
	///      （只删展示行，不动「已拥有」记录 —— 收集进度不能因为修数据而丢）；
	///   ② 展示栏里指向「角色身上和账号仓库都没有这件道具」的行是死链，删掉；
	///   ③ ① 里万一精确删没命中、而展示栏仍然认领这件称号（DB 异常/并发写回），
	///      就把称号从槽 13 退回背包第一个空位 —— 客户端于是能从背包侧重新操作，不会卡死；
	///   ④ 背包也满（找不到可写回的位置）时同样不改库，只留日志，下一次登录继续试。
	/// 整段一个事务：要么全改，要么全不改。
	/// </summary>
	public TitleReconcileReportCn115 Reconcile(long account, long character, string key, long now)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(key);
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		if (!CharacterExists(connection, transaction, account, character))
		{
			// 账号对不上角色：一行都不改。对账绝不能跨账号修数据。
			return new TitleReconcileReportCn115(key, 0, 0, 0, 0, 0, false);
		}
		List<(long Instance, int Item, byte[] State)> equipped = EquippedRows(connection, transaction, character, null);
		List<(int Slot, int Item)> slots = BookSlotRows(connection, transaction, character);
		int duplicates = 0;
		int orphans = 0;
		int returned = 0;
		foreach ((int slot, int item) in slots)
		{
			bool alsoEquipped = equipped.Exists(row => row.Item == item);
			if (!alsoEquipped)
			{
				// ② 死链：展示栏指向一件角色和账号仓库都没有的道具。
				if (!HeldAnywhere(connection, transaction, account, character, item)
					&& DeleteBookSlot(connection, transaction, character, slot, item) > 0)
				{
					orphans++;
				}
				continue;
			}
			// ① 重复归属 ⇒ 装备槽优先，删展示行。
			int removed = DeleteBookSlot(connection, transaction, character, slot, item);
			if (removed == 0)
			{
				// 精确删没命中：可能是这一行被并发挪到了别的槽，按道具维度再删一次。
				removed = DeleteBookSlotByItem(connection, transaction, character, item);
			}
			if (removed > 0)
			{
				duplicates++;
				continue;
			}
			// ③ 展示栏仍然认领这件称号，却一行都删不掉 ⇒ 把称号退回背包第一个空位。
			if (!BookClaimsItem(connection, transaction, character, item))
			{
				continue;
			}
			foreach ((long instance, int itemId, byte[] state) in equipped.FindAll(row => row.Item == item))
			{
				short bagSlot = FirstFreeBagSlot(connection, transaction, character);
				if (bagSlot >= 0 && MoveToBag(connection, transaction, character, instance, itemId, state, bagSlot))
				{
					returned++;
				}
			}
		}
		bool changed = duplicates > 0 || orphans > 0 || returned > 0;
		// 无论改没改都记一行：last_key 就是本次的幂等键，fixed_count=0 同样是有意义的审计结论
		// （「这一遍跑过、一条都没改」）。修数据本身幂等，所以这张表只记录、不参与判断。
		MarkReconciled(connection, transaction, character, key, duplicates + orphans + returned, now);
		transaction.Commit();
		return new TitleReconcileReportCn115(key, equipped.Count, duplicates, orphans, returned, 0, changed);
	}

	/// <summary>角色是否属于该账号（对账/搬道具前的归属校验）。</summary>
	private static bool CharacterExists(SqliteConnection connection, SqliteTransaction transaction, long account, long character)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$c AND account_id=$a)";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$a", account);
		return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
	}

	/// <summary>装备槽 13 上的行（itemId = null 表示全部，正常最多一条）。</summary>
	private static List<(long Instance, int Item, byte[] State)> EquippedRows(
		SqliteConnection connection,
		SqliteTransaction transaction,
		long character,
		int? itemId)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = itemId is null
			? "SELECT instance_id, item_id, state FROM character_item WHERE character_id=$c AND space=3 AND slot=13 ORDER BY instance_id"
			: "SELECT instance_id, item_id, state FROM character_item WHERE character_id=$c AND space=3 AND slot=13 AND item_id=$i ORDER BY instance_id";
		command.Parameters.AddWithValue("$c", character);
		if (itemId is int filter)
		{
			command.Parameters.AddWithValue("$i", filter);
		}
		using SqliteDataReader reader = command.ExecuteReader();
		List<(long Instance, int Item, byte[] State)> rows = new List<(long, int, byte[])>();
		while (reader.Read())
		{
			rows.Add((reader.GetInt64(0), reader.GetInt32(1), (byte[])reader[2]));
		}
		return rows;
	}

	/// <summary>称号簿展示栏的所有行（slot_index, item_id）。</summary>
	private static List<(int Slot, int Item)> BookSlotRows(SqliteConnection connection, SqliteTransaction transaction, long character)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT slot_index, item_id FROM cn115_character_title_slot WHERE character_id=$c ORDER BY slot_index";
		command.Parameters.AddWithValue("$c", character);
		using SqliteDataReader reader = command.ExecuteReader();
		List<(int Slot, int Item)> rows = new List<(int, int)>();
		while (reader.Read())
		{
			rows.Add((reader.GetInt32(0), reader.GetInt32(1)));
		}
		return rows;
	}

	/// <summary>这件道具还在角色身上任意格子、或在这个账号的仓库里吗（用于判定展示栏死链）。</summary>
	private static bool HeldAnywhere(SqliteConnection connection, SqliteTransaction transaction, long account, long character, int itemId)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = """
			SELECT EXISTS(SELECT 1 FROM character_item WHERE character_id=$c AND item_id=$i)
			    OR EXISTS(SELECT 1 FROM account_storage_item WHERE account_id=$a AND item_id=$i)
			""";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$a", account);
		command.Parameters.AddWithValue("$i", itemId);
		return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
	}

	/// <summary>展示栏现在还有没有认领这件称号的槽。</summary>
	private static bool BookClaimsItem(SqliteConnection connection, SqliteTransaction transaction, long character, int itemId)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT EXISTS(SELECT 1 FROM cn115_character_title_slot WHERE character_id=$c AND item_id=$i)";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$i", itemId);
		return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
	}

	/// <summary>按 (槽位, 道具) 精确删展示行；返回受影响行数。</summary>
	private static int DeleteBookSlot(SqliteConnection connection, SqliteTransaction transaction, long character, int slot, int itemId)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "DELETE FROM cn115_character_title_slot WHERE character_id=$c AND slot_index=$slot AND item_id=$i";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$slot", slot);
		command.Parameters.AddWithValue("$i", itemId);
		return command.ExecuteNonQuery();
	}

	/// <summary>按道具删展示行（覆盖「同一称号被写进了别的槽」的形态）；返回受影响行数。</summary>
	private static int DeleteBookSlotByItem(SqliteConnection connection, SqliteTransaction transaction, long character, int itemId)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "DELETE FROM cn115_character_title_slot WHERE character_id=$c AND item_id=$i";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$i", itemId);
		return command.ExecuteNonQuery();
	}

	/// <summary>背包第一个空位（space=0，格 9..64）；找不到返回 -1。</summary>
	private static short FirstFreeBagSlot(SqliteConnection connection, SqliteTransaction transaction, long character)
	{
		HashSet<int> used = new HashSet<int>();
		using (SqliteCommand query = connection.CreateCommand())
		{
			query.Transaction = transaction;
			query.CommandText = "SELECT slot FROM character_item WHERE character_id=$c AND space=0";
			query.Parameters.AddWithValue("$c", character);
			using SqliteDataReader reader = query.ExecuteReader();
			while (reader.Read())
			{
				used.Add(reader.GetInt32(0));
			}
		}
		for (int slot = Cn115TitleSlots.BagFirstSlot; slot <= Cn115TitleSlots.BagLastSlot; slot++)
		{
			if (!used.Contains(slot))
			{
				return (short)slot;
			}
		}
		return -1;
	}

	/// <summary>
	/// 把一行从装备槽搬到背包格：state 第 0..1 字节就是 slot（int16 小端），
	/// 与 SqliteInventoryStore.Relocate 的写法一致，不能只改 slot 列而漏掉 state。
	/// </summary>
	private static bool MoveToBag(
		SqliteConnection connection,
		SqliteTransaction transaction,
		long character,
		long instance,
		int itemId,
		byte[] state,
		short bagSlot)
	{
		if (state.Length < 2)
		{
			return false;
		}
		byte[] next = state.ToArray();
		BinaryPrimitives.WriteInt16LittleEndian(next, bagSlot);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = """
			UPDATE character_item SET space=$bag, slot=$slot, state=$next
			WHERE character_id=$c AND instance_id=$instance AND item_id=$item
			  AND space=3 AND slot=13 AND state=$old
			  AND NOT EXISTS(SELECT 1 FROM character_item WHERE character_id=$c AND space=$bag AND slot=$slot)
			""";
		command.Parameters.AddWithValue("$bag", Cn115TitleSlots.BagSpace);
		command.Parameters.AddWithValue("$slot", (int)bagSlot);
		command.Parameters.AddWithValue("$next", next);
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$instance", instance);
		command.Parameters.AddWithValue("$item", itemId);
		command.Parameters.AddWithValue("$old", state);
		return command.ExecuteNonQuery() == 1;
	}

	/// <summary>记一行对账凭据（幂等键 + 修了几条）。只用于审计，不参与任何判断。</summary>
	private static void MarkReconciled(SqliteConnection connection, SqliteTransaction transaction, long character, string key, int fixedCount, long now)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = """
			INSERT INTO cn115_character_title_reconcile(character_id, last_key, last_at, fixed_count)
			VALUES($c, $key, $now, $fixed)
			ON CONFLICT(character_id) DO UPDATE SET
				last_key=excluded.last_key, last_at=excluded.last_at, fixed_count=excluded.fixed_count
			""";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$key", key);
		command.Parameters.AddWithValue("$now", now);
		command.Parameters.AddWithValue("$fixed", fixedCount);
		command.ExecuteNonQuery();
	}
}

/// <summary>
/// 称号簿业务层：拥有集合 + 展示栏 + 称号动画。
/// 所有拒绝都返回状态码（派发器隔离层不需要兜异常）；只有 catalog / DB 层错误才可能抛。
/// </summary>
public sealed class Cn115TitleBook(
	Cn115TitleBookStore store,
	IProtocolLog log,
	ITitleCatalogCn115? catalog = null,
	int capacity = Cn115TitleBook.DefaultCapacity,
	Cn115TitleMoveCandidateStore? moveCandidateStore = null,
	Cn115TitleAppearanceStore? appearances = null)
{
	/// <summary>展示栏格子数。客户端证据 = 玩家截图「称号展示栏 0/10」；PVF 无此字段，故可注入。</summary>
	public const int DefaultCapacity = 10;   // PVF ui/titlebook 展示栏就是 10 格（"称号展示栏 0/10"），100 是成就档

	/// <summary>
	/// 展示栏硬上限 = 客户端能寻址的格子数。回包第 1 个 u32 被客户端当展示栏下标直接查表
	/// （0x4FB6600 → 0x4FB6817 的 MoveItem(展示栏, f1, …)），f1 ≥ 10 就是越界读。
	/// 旧代码允许 capacity ≤ 100，于是 Insert(slot:57) 服务端成功、客户端越界 —— 槽 10..99 是永远
	/// 渲染不出来也点不到的「幽灵格」，只能靠容量钳制消除。
	/// </summary>
	public const int MaxCapacity = 10;

	/// <summary>容量钳制（唯一入口）：≤0 或超上限一律退回默认 10，绝不把非法值透给存储层。</summary>
	public static int ClampCapacity(int capacity)
	{
		return capacity is > 0 and <= MaxCapacity ? capacity : DefaultCapacity;
	}

	public int Capacity { get; } = ClampCapacity(capacity);

	public Func<long> Clock { get; init; } = static () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	private ITitleCatalogCn115? Catalog => catalog;

	/// <summary>当前快照。OP 未取证前也可以给 GM/自测用。</summary>
	public TitleBookViewCn115 Book(long character)
	{
		// 三张表必须在同一个读快照里取：以前用三个连接各读一次，并发写入时会把
		// 「刚 grant 未 place」和「place 前的槽位表」拼成同一个视图，回包就和库对不上。
		return store.View(character, Capacity);
	}

	/// <summary>
	/// 「拥有记录是补写来的」标记：source=13 表示这件称号当时正装备在角色面板槽 13，
	/// 不是从背包放进簿子的（见下方 Reconcile）。
	/// </summary>
	public const long EquippedSlotSource = 13L;

	/// <summary>
	/// 进程内幂等键：同一角色在本进程里只自动对账一次。
	/// 跨进程重启会重跑，但 <see cref="Reconcile"/> 本身幂等（数据干净时一条都不改），所以没有副作用。
	/// </summary>
	private static readonly ConcurrentDictionary<long, byte> ReconciledCharacters = new();

	/// <summary>对账幂等键。既落日志，也写进 cn115_character_title_reconcile.last_key 作为审计凭据。</summary>
	public static string ReconcileKey(long account, long character)
	{
		return FormattableString.Invariant($"title-reconcile:{account}:{character}");
	}

	/// <summary>
	/// 登录后第一次动称号簿时调用：本进程内同一角色只跑一次（幂等键见 <see cref="ReconcileKey"/>）。
	/// 开服那一次由装配点（Cn115TitleCollectWiring）对全库角色跑 <see cref="Reconcile"/>。
	/// 失败时撤回幂等键，让下一帧还能重试 —— 一次 DB 抖动不应该让角色永久失去修复机会。
	/// </summary>
	public TitleReconcileReportCn115 ReconcileOnce(long account, long character, long? connectionId = null)
	{
		string key = ReconcileKey(account, character);
		if (account <= 0 || character <= 0)
		{
			return new TitleReconcileReportCn115(key, 0, 0, 0, 0, 0, false);
		}
		if (!ReconciledCharacters.TryAdd(character, 0))
		{
			return new TitleReconcileReportCn115(key, 0, 0, 0, 0, 0, false);
		}
		try
		{
			return Reconcile(account, character, connectionId);
		}
		catch
		{
			ReconciledCharacters.TryRemove(character, out _);
			throw;
		}
	}

	/// <summary>
	/// 装备槽 ↔ 称号簿 对账（幂等；事故说明见 Cn115TitleSlots 上方的注释块）：
	///   · 同一件称号既在 character_item(space=3, slot=13) 又在 cn115_character_title_slot
	///     ⇒ **以装备槽为准**，删掉展示行（只删展示行，「已拥有」记录保留，收集进度不能丢）；
	///   · 展示栏死链（道具已不在角色身上、也不在账号仓库）⇒ 删展示行；
	///   · 簿子侧修不动（展示行删不掉）⇒ 把称号从槽 13 退回背包第一个空位，保证一定取得下来；
	///   · 槽 13 上的称号不在「已拥有」表 ⇒ 补一条拥有记录，否则客户端称号簿里根本看不到它。
	/// </summary>
	public TitleReconcileReportCn115 Reconcile(long account, long character, long? connectionId = null)
	{
		string key = ReconcileKey(account, character);
		if (account <= 0 || character <= 0)
		{
			return new TitleReconcileReportCn115(key, 0, 0, 0, 0, 0, false);
		}
		long now = Clock();
		TitleReconcileReportCn115 report = store.Reconcile(account, character, key, now);
		int granted = 0;
		if (Catalog is { Available: true } source)
		{
			// catalog 不可用时不补拥有记录（不按 id 段猜「这到底是不是称号」）。
			foreach (int itemId in store.EquippedTitleItems(character))
			{
				if (source.Find(itemId) is null || store.Owns(character, itemId))
				{
					continue;
				}
				if (store.Grant(character, itemId, EquippedSlotSource, now))
				{
					granted++;
				}
			}
		}
		bool changed = report.Changed || granted > 0;
		if (changed)
		{
			log.Write(
				ProtocolLogLevel.Info,
				"TITLE-RECONCILE",
				$"key={key} equipped={report.Equipped} duplicate={report.DuplicateSlots} orphan={report.OrphanSlots} toBag={report.ReturnedToBag} granted={granted}",
				connectionId);
		}
		return report with { Granted = granted, Changed = changed };
	}

	/// <summary>
	/// 把装备在称号槽（space=3, slot=13）的称号退回背包第一个空位。
	/// 幂等：不在槽 13 就是 not-equipped；背包满就是 bag-full 且一行不改。
	/// 用在两处：① 对账时簿子侧修不动的兜底；② 运维/GM 手工解卡（「已装备但拿不下来」）。
	/// </summary>
	public TitleRelocationCn115 ReturnEquippedToBag(long account, long character, int itemId, long? connectionId = null)
	{
		TitleRelocationCn115 relocation = store.ReturnEquippedToBag(account, character, itemId);
		log.Write(
			relocation.Moved ? ProtocolLogLevel.Warn : ProtocolLogLevel.Info,
			"TITLE-RECONCILE",
			$"character={character} item={itemId} return-to-bag moved={relocation.Moved} slot={relocation.Slot} reason={relocation.Reason}",
			connectionId);
		return relocation;
	}

	/// <summary>
	/// 把背包里的称号同步进簿子。调用方传「角色当前持有的、PVF 判定为称号的 item id」。
	/// catalog 不可用时**不做任何推断**（不按 id 段猜），直接返回 0 并记日志。
	/// </summary>
	public int Sync(long account, long character, IEnumerable<int> ownedItemIds)
	{
		if (account <= 0 || character <= 0)
		{
			return 0;
		}
		if (Catalog is not { Available: true } source)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE", $"character={character} sync skipped: PVF title catalog unavailable", 0L);
			return 0;
		}
		long now = Clock();
		int added = 0;
		foreach (int itemId in ownedItemIds.Distinct())
		{
			if (source.Find(itemId) is null)
			{
				continue;
			}
			if (store.Grant(character, itemId, 0L, now))
			{
				added++;
			}
		}
		if (added > 0)
		{
			log.Write(ProtocolLogLevel.Info, "TITLE", $"character={character} synced={added}", 0L);
		}
		return added;
	}

	/// <summary>发放一个称号（成就奖励 / GM / 礼包都走这里，不直接写背包）。</summary>
	public TitleBookOutcome Grant(
		long account,
		long character,
		int itemId,
		long source = 0L,
		ITitleCollectionSlotReservation? reservation = null)
	{
		if (account <= 0 || character <= 0)
		{
			return new TitleBookOutcome(TitleBookStatus.InvalidIdentity, "identity");
		}
		if (Catalog is not { Available: true } sourceCatalog)
		{
			return new TitleBookOutcome(TitleBookStatus.CatalogUnavailable, "pvf title catalog unavailable");
		}
		if (sourceCatalog.Find(itemId) is null)
		{
			return new TitleBookOutcome(TitleBookStatus.NotATitle, $"item {itemId} is not [title name]");
		}
		if (moveCandidateStore is not null)
		{
			if (reservation is null)
			{
				return new TitleBookOutcome(TitleBookStatus.NotInCollection, "PVF title-book slot reservation unavailable");
			}
			Cn115TitleMoveOutcomeCandidate canonical = moveCandidateStore.Grant(
				account,
				character,
				itemId,
				reservation.Category,
				reservation.Index,
				source,
				Clock());
			if (!canonical.Applied)
			{
				return new TitleBookOutcome(TitleBookStatus.NotInCollection, canonical.Reason);
			}
			reservation.Commit();
			bool addedCanonical = string.Equals(canonical.Reason, "granted", StringComparison.Ordinal);
			log.Write(ProtocolLogLevel.Info, "TITLE", $"character={character} canonical-grant={itemId} slot=({reservation.Category},{reservation.Index}) added={addedCanonical}", 0L);
			return new TitleBookOutcome(TitleBookStatus.Applied, addedCanonical ? null : "already owned", Book(character));
		}
		bool added = store.Grant(character, itemId, source, Clock());
		log.Write(ProtocolLogLevel.Info, "TITLE", $"character={character} grant={itemId} added={added}", 0L);
		return new TitleBookOutcome(TitleBookStatus.Applied, added ? null : "already owned", Book(character));
	}

	/// <summary>称号幻化：当前选择的外观称号（0 = 未选择）。</summary>
	public int Illusion(long character)
	{
		return store.Illusion(character);
	}

	/// <summary>
	/// 选择幻化外观（更新日志 481 行「称号幻化的选择」）。
	/// 规则只有两条，都是可核对的：必须是 PVF 认定的称号（[equipment type] = [title name]）、
	/// 必须已经在称号簿里（拥有记录 = cn115_character_title_book）。
	/// <para>
	/// 存哪：独立表 cn115_character_title_illusion。**不**写 character_item(space=3, slot=13)
	/// ——那是实际装备的称号，幻化只改外观，实际属性和它必须分开（481 行「实际称号属性和幻化外观分别处理」）；
	/// 也**不**碰 state[212] 外观段，免得和名称装饰（装备槽 30）抢同一段角色外观（486 行）。
	/// </para>
	/// </summary>
	public TitleBookOutcome SelectIllusion(long account, long character, int itemId)
	{
		if (account <= 0 || character <= 0)
		{
			return new TitleBookOutcome(TitleBookStatus.InvalidIdentity, "identity");
		}
		if (Catalog is not { Available: true } sourceCatalog)
		{
			return new TitleBookOutcome(TitleBookStatus.CatalogUnavailable, "pvf title catalog unavailable");
		}
		if (sourceCatalog.Find(itemId) is null)
		{
			return new TitleBookOutcome(TitleBookStatus.NotATitle, $"item {itemId} is not [title name]");
		}
		if (!store.Owns(character, itemId))
		{
			return new TitleBookOutcome(TitleBookStatus.NotOwned, $"item {itemId} not in title book");
		}
		bool written = store.SetIllusion(character, itemId, Clock());
		log.Write(
			ProtocolLogLevel.Info,
			"TITLE-ILLUSION",
			$"character={character} select item={itemId} written={written}",
			0L);
		return written
			? new TitleBookOutcome(TitleBookStatus.Applied, null, Book(character))
			: new TitleBookOutcome(TitleBookStatus.NotOwned, $"item {itemId} vanished before the write");
	}

	/// <summary>
	/// 解除幻化（更新日志 481 行「解除」）。回到「显示实际装备的称号」，实际称号一件不动。
	/// </summary>
	public TitleBookOutcome ClearIllusion(long account, long character)
	{
		if (account <= 0 || character <= 0)
		{
			return new TitleBookOutcome(TitleBookStatus.InvalidIdentity, "identity");
		}
		bool removed = store.ClearIllusion(character);
		log.Write(
			ProtocolLogLevel.Info,
			"TITLE-ILLUSION",
			$"character={character} clear removed={removed}",
			0L);
		return new TitleBookOutcome(TitleBookStatus.Cleared, null, Book(character));
	}

	/// <summary>
	/// 重登恢复（更新日志 481 行「持久恢复，重新登录后保留已选择外观」）。
	/// 登录时读一次并核对：幻化指向的称号已经不在簿子里（被移除/旧库残留）⇒ 当场清掉并留痕，
	/// 绝不让客户端拿一个查不到的 item 去渲染外观。返回被保留的 item（0 = 没有幻化）。
	/// </summary>
	public TitleIllusionRestoreCn115 RestoreIllusion(long account, long character, long? connectionId = null)
	{
		if (account <= 0 || character <= 0)
		{
			return new TitleIllusionRestoreCn115(0, false, "identity");
		}
		int itemId = store.Illusion(character);
		if (itemId <= 0)
		{
			return new TitleIllusionRestoreCn115(0, false, "none");
		}
		bool owned = store.Owns(character, itemId)
			&& (Catalog is not { Available: true } catalog || catalog.Find(itemId) is not null);
		if (!owned)
		{
			store.ClearIllusion(character);
			log.Write(
				ProtocolLogLevel.Warn,
				"TITLE-ILLUSION",
				$"character={character} restore dropped item={itemId}: no longer owned or not a title",
				connectionId);
			return new TitleIllusionRestoreCn115(0, true, "dangling");
		}
		log.Write(
			ProtocolLogLevel.Info,
			"TITLE-ILLUSION",
			$"character={character} restore item={itemId}",
			connectionId);
		return new TitleIllusionRestoreCn115(itemId, false, null);
	}


	/// <summary>
	/// 放入（客户端 Insert 按钮）。
	/// 规则（客户端语义 + 自洽约束，逐条对应 PVF/UI 证据，没有证据的地方一律拒绝而不是猜）：
	///   · slot ∈ [0, Capacity)
	///   · item 必须是 PVF 认定的称号（[equipment type] = [title name]）
	///   · 必须已拥有（在 cn115_character_title_book 里；背包里的称号先 Sync）
	///   · 同一称号只占一个槽；目标槽被占则顶替（旧称号回未放入）
	/// </summary>
	public TitleBookOutcome Insert(long account, long character, int slot, int itemId)
	{
		if (account <= 0 || character <= 0)
		{
			return new TitleBookOutcome(TitleBookStatus.InvalidIdentity, "identity");
		}
		if (slot < 0 || slot >= Capacity)
		{
			return new TitleBookOutcome(TitleBookStatus.SlotOutOfRange, $"slot {slot} outside 0..{Capacity - 1}");
		}
		if (Catalog is not { Available: true } sourceCatalog)
		{
			return new TitleBookOutcome(TitleBookStatus.CatalogUnavailable, "pvf title catalog unavailable");
		}
		if (sourceCatalog.Find(itemId) is null)
		{
			return new TitleBookOutcome(TitleBookStatus.NotATitle, $"item {itemId} is not [title name]");
		}
		if (!store.Owns(character, itemId))
		{
			return new TitleBookOutcome(TitleBookStatus.NotOwned, $"item {itemId} not in title book");
		}
		// 装备槽优先：同一件称号已经装备在槽 13 时，展示栏不许再记第二份归属
		// （本次事故「称号卡在槽 13 拿不下来」就是双份归属导致的）。
		if (store.EquippedAtTitleSlot(character, itemId))
		{
			log.Write(
				ProtocolLogLevel.Warn,
				"TITLE",
				$"character={character} item={itemId} insert refused: already equipped at ({Cn115TitleSlots.EquipSpace},{Cn115TitleSlots.TitleSlot}), the equip slot wins",
				0L);
			return new TitleBookOutcome(TitleBookStatus.EquippedSlotAuthoritative, $"item {itemId} is equipped at slot {Cn115TitleSlots.TitleSlot}");
		}
		// 先预留分类槽，再写数据库。PVF 中的通配格只在确认是称号后分配；SQLite 写失败时
		// reservation.Dispose() 会回滚临时占用，不能把内存目录永久耗尽。
		if (!TryReserveDisplayableItem(itemId, enforceDisplayable: true, out ITitleCollectionSlotReservation? reservation))
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE", $"character={character} item={itemId} insert refused: no resolvable etc/titlebook.etc slot, nothing written", 0L);
			return new TitleBookOutcome(TitleBookStatus.NotInCollection, $"item {itemId} has no available etc/titlebook.etc slot");
		}
		using (reservation)
		{
			Cn115TitleBookStore.TitleSlotWrite write = store.Place(character, slot, itemId, Clock());
			if (!write.Placed)
			{
				// 拥有记录在 Place 的同一个事务里复核过：走到这里说明查拥有→写槽之间被改了，
				// 或者 store 的容量比业务层更小。两种都是拒绝，且库里一行没动。
				log.Write(ProtocolLogLevel.Warn, "TITLE", $"character={character} insert slot={slot} item={itemId} refused: {write.Reason}", 0L);
				return new TitleBookOutcome(slot < 0 || slot >= Capacity ? TitleBookStatus.SlotOutOfRange : TitleBookStatus.NotOwned, write.Reason);
			}
			reservation?.Commit();
			TitleBookViewCn115 view = Book(character);
			log.Write(ProtocolLogLevel.Info, "TITLE", $"character={character} insert slot={slot} item={itemId} occupied={view.Occupied}/{Capacity}", 0L);
			return new TitleBookOutcome(TitleBookStatus.Applied, null, view);
		}
	}

	/// <summary>
	/// 可选：背包位置校验（space, slot, itemId → 真的在那个格子里）。
	/// 未注入 ⇒ 只记日志不拦截（本地单机口径）；接真实背包时传 IInventoryStore 的查询即可。
	/// </summary>
	public Func<int, int, int, bool>? OwnsAt { get; init; }

	/// <summary>
	/// 带角色身份的背包校验（account, character, space, slot, itemId）。
	/// 与 <see cref="OwnsAt"/> 的区别：能按 (account, character) 真查一遍背包，
	/// 不依赖客户端自报。装配点注入的是 SqliteInventoryStore.List 的实现。
	/// </summary>
	public Func<long, long, int, int, int, bool>? InventoryContains { get; init; }

	/// <summary>
	/// 可选：这个称号在客户端收藏表（etc/titlebook.etc）里有没有格子。未注入 = 不检查。
	/// 注入后「放进展示栏」必须先命中：收藏表里没有的称号客户端没有格子可画，回包 f2/f3 无解，
	/// 只能不发 S2C —— 那正是「服务端已改库、客户端点了没反应」。所以拒绝点必须挪到写库之前。
	/// </summary>
	public Func<int, bool>? Displayable { get; init; }

	/// <summary>
	/// Optional transaction-aware collection-slot allocator. A reservation is committed only after
	/// the SQLite title-book write succeeds; disposing it before commit releases the wildcard slot.
	/// </summary>
	public Func<int, ITitleCollectionSlotReservation?>? ReserveDisplayable { get; init; }

	/// <summary>Ordinary manual collection may target only its exact enabled PVF event cell.</summary>
	public Func<uint, int, int, bool>? ManualStorageSlot { get; init; }

	private bool DisplayableItem(int itemId)
	{
		return Displayable is not { } displayable || displayable(itemId);
	}

	private bool TryReserveDisplayableItem(int itemId, bool enforceDisplayable, out ITitleCollectionSlotReservation? reservation)
	{
		if (ReserveDisplayable is { } reserve)
		{
			reservation = reserve(itemId);
			return reservation is not null;
		}
		reservation = null;
		return !enforceDisplayable || DisplayableItem(itemId);
	}

	/// <summary>
	/// 「放入」的线上入口（C2S (1,404) 已取证的三个字段：space / slot / itemId）。
	/// 与 <see cref="Insert"/> 的区别：这里的「拥有」来源是**客户端指向的背包格子**，
	/// 所以先把该称号登记进簿子再放展示栏（新号簿子是空的，直接 Insert 会 NotOwned）。
	/// </summary>
	public TitleBookOutcome PlaceFromInventory(long account, long character, int space, int sourceSlot, int itemId, bool trustClientCategory = false, int categoryHint = -1, int indexHint = -1)
	{
		if (account <= 0 || character <= 0)
		{
			return new TitleBookOutcome(TitleBookStatus.InvalidIdentity, "identity");
		}
		// ── 事故防线（第一道）──────────────────────────────────────────────
		// space=3 是角色面板装备页，不是背包。旧代码不看 space，把「玩家把称号拖到角色面板」
		// 那条 (1,404)（space=3, slot=13）当成「放入称号簿」，于是同一件称号被记了两份归属，
		// 玩家之后点「取出」无效 —— 称号卡在 character_item(space=3, slot=13) 拿不下来。
		// 这里无条件挡住：任何调用方把装备页当成放入来源都不写库。
		if (space == Cn115TitleSlots.EquipSpace)
		{
			log.Write(
				ProtocolLogLevel.Warn,
				"TITLE",
				$"character={character} item={itemId} refused: space={space} is the equipment page (slot {sourceSlot}), not a title-book insert source",
				0L);
			return new TitleBookOutcome(TitleBookStatus.EquippedSlotAuthoritative, $"space={space} is the equip page, not an insert source");
		}
		if (space != Cn115TitleSlots.BagSpace || sourceSlot < Cn115TitleSlots.BagFirstSlot)
		{
			return new TitleBookOutcome(TitleBookStatus.NotOwned, $"space={space} slot={sourceSlot} is not an ordinary bag source");
		}
		if (Catalog is not { Available: true } sourceCatalog)
		{
			return new TitleBookOutcome(TitleBookStatus.CatalogUnavailable, "pvf title catalog unavailable");
		}
		if (sourceCatalog.Find(itemId) is null)
		{
			return new TitleBookOutcome(TitleBookStatus.NotATitle, $"item {itemId} is not [title name]");
		}
		// ── 事故防线（第二道）──────────────────────────────────────────────
		// 这件称号此刻已经装备在槽 13 上：以装备槽为准，拒绝再往展示栏写第二份。
		if (store.EquippedAtTitleSlot(character, itemId))
		{
			log.Write(
				ProtocolLogLevel.Warn,
				"TITLE",
				$"character={character} item={itemId} refused: already equipped at ({Cn115TitleSlots.EquipSpace},{Cn115TitleSlots.TitleSlot}), the equip slot wins",
				0L);
			return new TitleBookOutcome(TitleBookStatus.EquippedSlotAuthoritative, $"item {itemId} is equipped at slot {Cn115TitleSlots.TitleSlot}");
		}
		if (OwnsAt is { } ownsAt && !ownsAt(space, sourceSlot, itemId))
		{
			log.Write(
				ProtocolLogLevel.Warn,
				"TITLE",
				$"character={character} item={itemId} claimed at space={space} slot={sourceSlot} but the inventory check says no",
				0L);
			return new TitleBookOutcome(TitleBookStatus.NotOwned, $"item {itemId} not at space={space} slot={sourceSlot}");
		}
		if (InventoryContains is { } contains && !contains(account, character, space, sourceSlot, itemId))
		{
			log.Write(
				ProtocolLogLevel.Warn,
				"TITLE",
				$"character={character} item={itemId} claimed at space={space} slot={sourceSlot} but the inventory row does not match",
				0L);
			return new TitleBookOutcome(TitleBookStatus.NotOwned, $"item {itemId} not at space={space} slot={sourceSlot}");
		}
		if (space < 0 || sourceSlot < 0)
		{
			// 负值会污染 source=((space<<16)|slot)，而且不可能是任何背包格；直接拒绝，不写库。
			return new TitleBookOutcome(TitleBookStatus.NotOwned, $"space={space} slot={sourceSlot} is not an inventory address");
		}
		// Manual C404 never reserves an achievement/general wildcard or chooses a
		// different cell. A client hint alone is not a storage authorization.
		if (itemId <= 0 || ManualStorageSlot is not { } manualSlot || !manualSlot((uint)itemId, categoryHint, indexHint))
		{
			return new TitleBookOutcome(TitleBookStatus.NotInCollection, "manual collection requires the exact enabled PVF event cell");
		}
		TitleBookViewCn115 current = Book(character);
		if (current.Slots.Any(s => s.ItemId == itemId))
		{
			log.Write(ProtocolLogLevel.Info, "TITLE", $"character={character} item={itemId} already on display", 0L);
			return new TitleBookOutcome(TitleBookStatus.SameSlot, "already on display", current);
		}
		TitleSlotCn115? free = current.Slots.FirstOrDefault(static s => s.ItemId == 0);
		if (free is null)
		{
			// 满栏必须在 Grant 之前拦：旧实现先登记「已拥有」再发现没格子，于是
			// 玩家看到「点了没反应」，库里却多了一条拥有记录 —— 正是「书里有、格子没有」。
			log.Write(ProtocolLogLevel.Warn, "TITLE", $"character={character} item={itemId} book full ({Capacity}); nothing written", 0L);
			return new TitleBookOutcome(TitleBookStatus.SlotOutOfRange, $"all {Capacity} display slots are taken", current);
		}
		long now = Clock();
		long source = ((long)space << 16) | (uint)(sourceSlot & 0xFFFF);
		// 「登记拥有 + 放入」在 store 的同一个写事务里：要么两件都成，要么都不成。
		Cn115TitleBookStore.TitleSlotWrite write = space == Cn115TitleSlots.BagSpace
			? store.PlaceFromInventory(character, free.Slot, itemId, now, space, sourceSlot, source)
			: store.Place(character, free.Slot, itemId, now, true, source);
		if (!write.Placed)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE", $"character={character} item={itemId} place refused: {write.Reason}", 0L);
			return new TitleBookOutcome(TitleBookStatus.NotOwned, write.Reason, current);
		}
		TitleBookViewCn115 view = Book(character);
		log.Write(
			ProtocolLogLevel.Info,
			"TITLE",
			$"character={character} place item={itemId} from space={space} slot={sourceSlot} -> display={free.Slot} fresh={write.Granted} occupied={view.Occupied}/{Capacity}",
			0L);
		return new TitleBookOutcome(TitleBookStatus.Applied, null, view);
	}

	/// <summary>取出（客户端 Release 按钮）：清空指定槽，不动拥有记录。</summary>
	public TitleBookOutcome Remove(long account, long character, int slot)
	{
		if (account <= 0 || character <= 0)
		{
			return new TitleBookOutcome(TitleBookStatus.InvalidIdentity, "identity");
		}
		if (slot < 0 || slot >= Capacity)
		{
			return new TitleBookOutcome(TitleBookStatus.SlotOutOfRange, $"slot {slot} outside 0..{Capacity - 1}");
		}
		bool removed = store.Clear(character, slot);
		TitleBookViewCn115 view = Book(character);
		log.Write(ProtocolLogLevel.Info, "TITLE", $"character={character} remove slot={slot} removed={removed} occupied={view.Occupied}/{Capacity}", 0L);
		return new TitleBookOutcome(TitleBookStatus.Cleared, removed ? null : "slot already empty", view);
	}

	/// <summary>Compatibility API for the proved C560 independent appearance selection.</summary>
	public TitleBookOutcome EquipAnimation(long account, long character, int itemId)
	{
		if (appearances is null || itemId < 0)
		{
			return new TitleBookOutcome(TitleBookStatus.CatalogUnavailable, "canonical title appearance service unavailable");
		}
		Cn115TitleAppearanceOutcome result = appearances.Select(account, character, (uint)itemId);
		TitleBookStatus status = result.Status switch
		{
			Cn115TitleAppearanceStatus.Applied => TitleBookStatus.Applied,
			Cn115TitleAppearanceStatus.InvalidIdentity => TitleBookStatus.InvalidIdentity,
			Cn115TitleAppearanceStatus.InvalidTitle => TitleBookStatus.NotATitle,
			Cn115TitleAppearanceStatus.MissingBookItem => TitleBookStatus.NotOwned,
			_ => TitleBookStatus.CatalogUnavailable
		};
		return new TitleBookOutcome(status, result.Reason, result.Applied ? Book(character) : null);
	}

	/// <summary>
	/// Selects the legacy Title Book custom animation state used by the current C2S 847
	/// Equip action. This remains distinct from the C560 appearance/illusion route.
	/// A bag item can be imported into the owned-title ledger only when the caller
	/// supplies its verified current-inventory source from TitleInventorySnapshot.
	/// </summary>
	public TitleBookOutcome SelectAnimation(long account, long character, int itemId, long? sourceFromInventory = null)
	{
		if (account <= 0 || character <= 0)
		{
			return new TitleBookOutcome(TitleBookStatus.InvalidIdentity, "identity");
		}
		if (itemId <= 0)
		{
			return new TitleBookOutcome(TitleBookStatus.NotATitle, "invalid item id");
		}
		if (Catalog is not { Available: true } sourceCatalog)
		{
			return new TitleBookOutcome(TitleBookStatus.CatalogUnavailable, "pvf title catalog unavailable");
		}
		TitleDefinitionCn115? definition = sourceCatalog.Find(itemId);
		if (definition is null || string.IsNullOrWhiteSpace(definition.Animation))
		{
			return new TitleBookOutcome(TitleBookStatus.NotATitle, "item has no current PVF custom animation");
		}
		if (!store.Owns(character, itemId))
		{
			if (sourceFromInventory is not long source)
			{
				return new TitleBookOutcome(TitleBookStatus.NotOwned, $"item {itemId} not in title book or verified current inventory");
			}
			store.Grant(character, itemId, source, Clock());
		}
		if (!store.SetAnimation(character, itemId))
		{
			return new TitleBookOutcome(TitleBookStatus.NotOwned, $"item {itemId} ownership changed before animation write");
		}
		log.Write(ProtocolLogLevel.Info, "TITLE-ANIMATION", $"character={character} select item={itemId}", 0L);
		return new TitleBookOutcome(TitleBookStatus.Applied, null, Book(character));
	}

}

/// <summary>
/// 称号簿的运行时开关。默认**只观测不落库**：先证明解析对得上（日志 TITLE-404），
/// 再把 <c>DFO_TITLE_APPLY=1</c> 打开写表。这一档与主线其它缺口的纪律一致：
/// 「算不出的不发、没实证的不写」。
/// </summary>
public sealed class Cn115TitleBookOptions
{
	/// <summary><c>DFO_TITLE_APPLY=1</c> 才真的写 cn115_character_title_* 三张表。</summary>
	public const string ApplyVariable = "DFO_TITLE_APPLY";

	/// <summary>展示栏格子数覆盖（默认 10，见 Cn115TitleBook.DefaultCapacity）。</summary>
	public const string CapacityVariable = "DFO_TITLE_CAPACITY";

	/// <summary>
	/// 回包档位：A=不发（基线，客户端可能自己重读）；B=cat1 4×u32（客户端 0x4FB6600 形状）；
	/// C=cat0 u8+u16（客户端 0x5001510 形状）。一次只改一档，每档都由 TITLE-REPLY 日志留证。
	/// </summary>
	public const string ReplyVariable = "DFO_TITLE_REPLY";

	/// <summary>未知帧 TITLE-RAW 观测（默认关；查「取出/替换动画」的真实 opcode 时只点那个按钮再开）。</summary>
	public const string RawVariable = "DFO_TITLE_RAW";

	/// <summary>取出（Release）的 opcode，未取证 ⇒ 默认空。</summary>
	public const string ReleaseOpVariable = "DFO_TITLE_RELEASE_OP";

	/// <summary>替换称号动画（Equip）的 opcode，未取证 ⇒ 默认空。</summary>
	public const string EquipOpVariable = "DFO_TITLE_EQUIP_OP";

	/// <summary>称号幻化·选择（u32@0 = 外观称号 item）的 opcode，未取证 ⇒ 默认空。</summary>
	public const string IllusionOpVariable = "DFO_TITLE_ILLUSION_OP";

	/// <summary>称号幻化·解除（无 body）的 opcode，未取证 ⇒ 默认空。</summary>
	public const string IllusionClearOpVariable = "DFO_TITLE_ILLUSION_CLEAR_OP";

	public bool Apply { get; init; }

	public int Capacity { get; init; } = Cn115TitleBook.DefaultCapacity;

	/// <summary>回包档位（默认 A）。</summary>
	public Cn115TitleReplyMode Reply { get; init; }

	/// <summary>TITLE-RAW 观测开关（默认 0）。</summary>
	public bool Raw { get; init; }

	/// <summary>取出 opcode（null = 未取证，不注册）。</summary>
	public ushort? ReleaseOp { get; init; }

	/// <summary>替换动画 opcode（null = 未取证，不注册）。</summary>
	public ushort? EquipOp { get; init; }

	/// <summary>称号幻化·选择 opcode（null = 未取证，不注册）。</summary>
	public ushort? IllusionOp { get; init; }

	/// <summary>称号幻化·解除 opcode（null = 未取证，不注册）。</summary>
	public ushort? IllusionClearOp { get; init; }

	public static Cn115TitleBookOptions FromEnvironment() => FromEnvironment(forBagMoves: false);

    // The isolated manual profile scopes the existing opt-in to bag moves only.
    // Keep appearance selection, cleanup on reads and legacy handlers in observation mode.
    internal static Cn115TitleBookOptions FromEnvironment(bool forBagMoves)
	{
		return new Cn115TitleBookOptions
		{
			Apply = Truthy(Environment.GetEnvironmentVariable(ApplyVariable))
                && (forBagMoves || !Cn115TitleMoveCandidateOptions.EnabledFromEnvironment()),
			// 环境变量是外部输入：这里必须和 Cn115TitleBook 用同一个钳制入口，
			// 否则日志里印的容量（比如 100）和真正生效的上限（10）会分叉。
			Capacity = Cn115TitleBook.ClampCapacity(ReadInt(Environment.GetEnvironmentVariable(CapacityVariable), Cn115TitleBook.DefaultCapacity)),
			Reply = ReadReply(Environment.GetEnvironmentVariable(ReplyVariable)),
			Raw = Truthy(Environment.GetEnvironmentVariable(RawVariable)),
			ReleaseOp = ReadOpCode(Environment.GetEnvironmentVariable(ReleaseOpVariable)),
			EquipOp = ReadOpCode(Environment.GetEnvironmentVariable(EquipOpVariable)),
			IllusionOp = ReadOpCode(Environment.GetEnvironmentVariable(IllusionOpVariable)),
			IllusionClearOp = ReadOpCode(Environment.GetEnvironmentVariable(IllusionClearOpVariable))
		};
	}

	/// <summary>DFO_TITLE_REPLY 的取值就是 A/B/C（大小写不敏感）；非法值退回 A 并保持静默。</summary>
	private static Cn115TitleReplyMode ReadReply(string? value)
	{
		string text = (value ?? string.Empty).Trim();
		if (text.Equals("B", StringComparison.OrdinalIgnoreCase))
		{
			return Cn115TitleReplyMode.AltFourWords;
		}
		if (text.Equals("C", StringComparison.OrdinalIgnoreCase))
		{
			return Cn115TitleReplyMode.Cat0Tagged;
		}
		if (text.Equals("D", StringComparison.OrdinalIgnoreCase))
		{
			return Cn115TitleReplyMode.Echo;
		}
		if (text.Equals("B1", StringComparison.OrdinalIgnoreCase))
		{
			return Cn115TitleReplyMode.AltFourWordsStatusOne;
		}
		if (text.Equals("B2", StringComparison.OrdinalIgnoreCase))
		{
			return Cn115TitleReplyMode.AltFourWordsSwapped;
		}
		return Cn115TitleReplyMode.None;
	}

	private static ushort? ReadOpCode(string? value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return null;
		}
		return ushort.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort opcode) && opcode != 0 ? opcode : null;
	}

	private static bool Truthy(string? value)
	{
		return value is not null && (value.Equals("1", StringComparison.Ordinal) || value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("on", StringComparison.OrdinalIgnoreCase));
	}

	private static int ReadInt(string? value, int fallback)
	{
		return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : fallback;
	}
}






















public sealed class Cn115TitleBookHandler(
	Cn115TitleBook book,
	ICharacterStore characters,
	IProtocolLog log,
	Cn115TitleBookOptions? options = null,
	Cn115TitleMoveCandidateStore? moveCandidate = null,
	Cn115TitleInventoryProjection? inventoryProjection = null) : IGameMessageHandler
{
	
	public const byte CategoryValue = 1;

	/// <summary>C2S「称号簿·放入」。(1,404)，证据见类型注释 ①②。</summary>
	public const ushort OpCodeValue = 404;

	/// <summary>实测帧体长度（vb11.log 的 404 帧 body=32）。</summary>
	public const int RequestBodyBytes = 32;

	/// <summary>观测上限：只写前 96 字节，避免刷日志（单次会话日志已 576KB）。</summary>
	public const int RawLogBytes = 96;

	public byte Category => CategoryValue;

	public ushort OpCode => OpCodeValue;

	/// <summary>已解析的请求。Unknown3/Unknown4 是同一帧里未被证实的两个字段。</summary>
	public readonly record struct TitleRequest(int Space, int Slot, int ItemId, int Unknown3, int Unknown4);

	private Cn115TitleBookOptions? cachedOptions;

	/// <summary>
	/// 环境变量只读一次：一条请求里 Options 会被取 3~5 次（apply / reply / equip op），
	/// 每次重读环境会让「同一条请求里档位前后不一致」成为可能（进程环境被改的那一刻）。
	/// </summary>
	private Cn115TitleBookOptions Options => cachedOptions ??= options ?? Cn115TitleBookOptions.FromEnvironment();

	/// <summary>按取证到的 5×u32 形状解包；长度不符直接拒绝（不猜）。</summary>
	public static TitleRequest Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != RequestBodyBytes)
		{
			throw new InvalidDataException($"Title request body is {body.Length}B, expected {RequestBodyBytes}B");
		}
		return new TitleRequest(
			(int)BitConverter.ToUInt32(body[..4]),
			(int)BitConverter.ToUInt32(body.Slice(4, 4)),
			(int)BitConverter.ToUInt32(body.Slice(8, 4)),
			(int)BitConverter.ToUInt32(body.Slice(12, 4)),
			(int)BitConverter.ToUInt32(body.Slice(16, 4)));
	}

	/// <summary>
	/// TITLE-RAW：把 (cat,op) 与 body 前 96 字节原样记下来。
	/// 用途：取出（Release）与「替换称号动画」（Equip）的 opcode 还没取证，实测时由桥的未处理包兜底调用，
	/// 按形状对号。不解析、不回包、不落库。
	/// </summary>
	public void Observe(byte category, ushort opcode, ReadOnlySpan<byte> body, long? connectionId)
	{
		log.Write(
			ProtocolLogLevel.Info,
			"TITLE-RAW",
			$"(cat={category},op={opcode}) len={body.Length} hex={Convert.ToHexString(body.Length > RawLogBytes ? body[..RawLogBytes].ToArray() : body.ToArray())}",
			connectionId);
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Disconnected.IsCancellationRequested || connection.Session.State < SessionState.CharacterSelected)
		{
			// 不回包也不写库，但必须留痕：否则「客户端连点、日志里一条都没有」会被当成丢包。
			log.Write(ProtocolLogLevel.Warn, "TITLE", $"C2S 404 dropped: session state={connection.Session.State}, character not selected", connection.ConnectionId);
			return;
		}
		if (connection.Session.AccountId is not long accountId || connection.Session.SelectedCharacterId is not long characterId)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE", "C2S 404 dropped: session has no account/character identity", connection.ConnectionId);
			return;
		}
		if (characters.Find(accountId, characterId) is null)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE", $"C2S 404 dropped: character={characterId} not found for account={accountId}", connection.ConnectionId);
			return;
		}
		// Capture before the fallback login sync: its first send may Reset/reselect the same role.
		Cn115TitleOperationSelection? operation = moveCandidate is not null && Cn115TitleMoveCandidateOptions.EnabledFromEnvironment()
			? Cn115TitleOperationSelection.Capture(connection, accountId, characterId) : null;
		operation?.EnsureCurrent(ct);
		// [title-sync 兜底] 登录同步本该在选角完成时就排上（Cn115SelectCharacterHandler → Cn115TitleSync）。
		// 走到这里还没排过，说明选角路径被绕过（或 DFO_TITLE_SYNC=0 被显式关掉）：
		//   ① 落一行 TITLE-SYNC MISS —— 玩家报「拖不动」时，这条日志就是「到底灌没灌容器」的判据；
		//   ② 补排一次 —— 本轮 346 会紧跟着这个请求发出去，后面再拖同一件称号就走得通。
		// 只加观测/补排，不改本条请求的语义（下面的解析、写库、回包一个字都没动）。
		if (!Cn115TitleSync.WasScheduled(connection, characterId))
		{
			log.Write(
				ProtocolLogLevel.Warn,
				Cn115TitleSync.LogTag,
				$"character={characterId} 首次称号簿请求之前没有登录同步（选角路径未排程或 DFO_TITLE_SYNC=0），尝试补排一次",
				connection.ConnectionId);
			Cn115TitleSync.TrySchedule(connection, accountId, characterId, log, "c2s-404");
		}
		operation?.EnsureCurrent(ct);
		// 登录后第一次动称号簿之前先对账一次（幂等键 title-reconcile:{account}:{character}）：
		// 把旧版本留下的「同一件称号既装备在槽 13、又挂在展示栏」修掉（以装备槽为准）。
		// 对账是修复，不是前置条件 —— 它失败也绝不能拦住这条正常请求。
		try
		{
			book.ReconcileOnce(accountId, characterId, connection.ConnectionId);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			log.Write(
				ProtocolLogLevel.Warn,
				"TITLE-RECONCILE",
				$"character={characterId} 对账失败（本条请求继续处理）: {ex.GetType().Name}: {ex.Message}",
				connection.ConnectionId);
		}
		operation?.EnsureCurrent(ct);
		byte[] body;
		try
		{
			body = Cn115AvatarFamilyWire.OpenBody(connection, OpCodeValue, frame.Span);
		}
		catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE", "C2S 404 body could not be opened: " + ex.Message, connection.ConnectionId);
			return;
		}
		// ── unverified candidate 规格路径（DFO_TITLE_MOVE_CANDIDATE，默认 1）────────────────────────────
		// 反汇编实证：404 的唯一执行体 0x112b160 读 5 个 u32 = space / slot / owner / category / index
		// （+0x08/+0x0C/+0x10/+0x14/+0x18），把 (space,slot) 那一行搬进 character_item(space=100,
		// slot=cat*0x1000+idx)（0x112b130 算槽、0x112bb20 搬、0x1611360 落库），成功后回
		// 「op 回显 + 源/目标四元组」（0x112b1f6 写 op，0x112b712 覆写 +0x0C，+0x10..+0x17 放四元组）。
		// 与下面旧路径**互斥**：开关关掉时这一段一行都不执行，旧行为逐字不变。
		if (Cn115TitleMoveCandidateOptions.EnabledFromEnvironment())
		{
			if (moveCandidate is null)
			{
				// 装配点没注入存储（只可能出现在自己 new 出来的实例上）：退回旧路径，绝不半套执行。
				log.Write(ProtocolLogLevel.Warn, "TITLE-CANDIDATE", "wire-110 enabled but no Cn115TitleMoveCandidateStore injected; falling back to the legacy 404 path", connection.ConnectionId);
			}
			else
			{
				await Cn115TitleMoveCandidate
					.HandleAsync(OpCodeValue, connection, accountId, characterId, body, moveCandidate, log, ct, inventoryProjection, operation,
						requestSequence: frame.Length >= 13 ? System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11, 2)) : null)
					.ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
		}
		if (body.Length != RequestBodyBytes)
		{
			Observe(CategoryValue, OpCodeValue, body, connection.ConnectionId);
			log.Write(
				ProtocolLogLevel.Warn,
				"TITLE",
				$"C2S 404 body is {body.Length}B, the proven shape is {RequestBodyBytes}B; recorded as TITLE-RAW, not applied",
				connection.ConnectionId);
			return;
		}
		TitleRequest request;
		try
		{
			request = Parse(body);
		}
		catch (InvalidDataException ex)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE", ex.Message, connection.ConnectionId);
			return;
		}
		bool apply = Options.Apply;
		log.Write(
			ProtocolLogLevel.Info,
			"TITLE",
			$"C2S 404 character={characterId} space={request.Space} slot={request.Slot} item={request.ItemId} unk3={request.Unknown3} unk4={request.Unknown4} apply={apply}",
			connection.ConnectionId);
		// ── 事故分流（2026-10-30）──────────────────────────────────────────
		// space=3 = 角色面板装备页，槽 13 = 称号槽（Cn115EquipmentSlots.Type(13) = "[title name]"）。
		// 玩家把称号拖到角色面板时，客户端发的就是这一条 (1,404)（space=3, slot=13）。
		// 它**不是**「放入称号簿」：
		//   · 旧代码照样走 PlaceFromInventory ⇒ cn115_character_title_slot 多一条 + 回「放入」语义
		//     ⇒ 玩家再点「取出」无效，称号卡在槽 13 拿不下来（本次事故）。
		//   · 这里只记日志：不写库、不发任何 S2C。回包布局未证实（喂错 = 0xC0000005），
		//     而客户端下一次背包/装备同步会拿到对账后的真实状态，所以「不回」就是无害刷新。
		if (request.Space == Cn115TitleSlots.EquipSpace)
		{
			log.Write(
				ProtocolLogLevel.Warn,
				"TITLE-EQUIP",
				$"character={characterId} (1,404) space={Cn115TitleSlots.EquipSpace} slot={request.Slot} item={request.ItemId} 是角色面板称号槽（装备语义），不是放入称号簿：不写 cn115_character_title_slot、不回包",
				connection.ConnectionId);
			log.Write(
				ProtocolLogLevel.Info,
				"TITLE-REPLY",
				"mode=- cat=- op=404 sent=0 reason=equip-slot-not-an-insert",
				connection.ConnectionId);
			return;
		}
		if (!apply)
		{
			// 只观测档：解析结果已经落日志，等操作员确认 (space,slot,item) 与背包一致后
			// 再设 DFO_TITLE_APPLY=1。这一档不写库，避免把「未证实语义的帧」写进存档。
			log.Write(
				ProtocolLogLevel.Info,
				"TITLE-INSERT",
				$"space={request.Space} slot={request.Slot} item={request.ItemId} -> observed-only(apply=0)",
				connection.ConnectionId);
			return;
		}
		// 写库前先回答「这一帧到底发不发得出去」：发不出去就别改库。
		// 旧顺序是「先改库、再试着回包」；回包被拒（无密钥 / 称号不在 etc/titlebook.etc / 2s 超时）时
		// 客户端什么都没收到、存档却已经变了 —— 玩家只能重开面板才发现自己「莫名多了一个称号」。
		// 能事先判定的两类（密钥、收藏表）挪到这里；只剩 send 超时/断开由 TITLE-STATE-NOREPLY 留痕。
		if (Cn115TitleReplies.WriteBlockedReason(connection, Options.Reply, request.ItemId, request.Unknown3, request.Unknown4) is { } blocked)
		{
			log.Write(
				ProtocolLogLevel.Warn,
				"TITLE",
				$"character={characterId} item={request.ItemId} not applied: reply-unavailable ({blocked}); nothing written",
				connection.ConnectionId);
			log.Write(
				ProtocolLogLevel.Info,
				"TITLE-INSERT",
				$"space={request.Space} slot={request.Slot} item={request.ItemId} -> precheck:{blocked} not-applied",
				connection.ConnectionId);
			return;
		}
		TitleBookOutcome outcome;
		try
		{
			outcome = book.PlaceFromInventory(accountId, characterId, request.Space, request.Slot, request.ItemId, trustClientCategory: false, categoryHint: request.Unknown3, indexHint: request.Unknown4);
		}
		catch (Exception ex) when (ex is SqliteException or InvalidDataException or ArgumentException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE", "C2S 404 not applied: " + ex.Message, connection.ConnectionId);
			log.Write(
				ProtocolLogLevel.Info,
				"TITLE-INSERT",
				$"space={request.Space} slot={request.Slot} item={request.ItemId} -> error:{ex.GetType().Name}",
				connection.ConnectionId);
			return;
		}
		log.Write(
			ProtocolLogLevel.Info,
			"TITLE-INSERT",
			$"space={request.Space} slot={request.Slot} item={request.ItemId} -> {outcome.Status}{(outcome.Reason is null ? string.Empty : " (" + outcome.Reason + ")")} occupied={outcome.View?.Occupied}/{outcome.View?.Capacity}",
			connection.ConnectionId);
		// 回包：形状未证实 ⇒ 只能按 A→B→C 逐档试（DFO_TITLE_REPLY），每档都落 TITLE-REPLY。
		// B=cat1 4×u32（客户端 0x4FB6600）、C=cat0 u8+u16（客户端 0x5001510）；
		// 拒绝结果不发（拒绝编码未取证，不编码值）。
		if (outcome.Ok && Options.Reply != Cn115TitleReplyMode.None)
		{
			// This request was authorized for this exact PVF event cell. Do not send it
			// through the achievement allocator or substitute a compatibility display slot.
			byte[] reply = new byte[16];
			BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(0), request.Space);
			BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(4), request.Slot);
			BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(8), request.Unknown3);
			BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(12), request.Unknown4);
			await Cn115TitleReplies.SendAsync(connection, OpCodeValue, reply, "TITLE-MANUAL-404", log, ct).ConfigureAwait(false);
			Cn115TitleDragSync.AfterPlacement(connection, request.Unknown3, request.Unknown4, request.ItemId, request.Slot, outcome.View, log, ct);
		}
		return;
	}

	




	public static IReadOnlyList<IGameMessageHandler> Attach(
		IProtocolLog log,
		IEnumerable<IGameMessageHandler> existing,
		Cn115TitleBookHandler handler)
	{
		ArgumentNullException.ThrowIfNull(log);
		ArgumentNullException.ThrowIfNull(existing);
		ArgumentNullException.ThrowIfNull(handler);
		List<IGameMessageHandler> all = new List<IGameMessageHandler>(existing);
		HashSet<(byte, ushort)> used = all.Select(static h => (h.Category, h.OpCode)).ToHashSet();
		if (used.Add((handler.Category, handler.OpCode)))
		{
			all.Add(handler);
			log.Write(ProtocolLogLevel.Info, "TITLE", $"registered C2S (1,{handler.OpCode}) -> Cn115TitleBookHandler", 0L);
		}
		else
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE", $"opcode (1,{handler.OpCode}) already taken; title book not registered", 0L);
		}
		return all;
	}
}
