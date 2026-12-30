using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/*
 * ============================================================================
 * 称号簿 unverified candidate 规格路径（放入 404 / 取出 405）—— 与旧路径并存，开关切换
 * ============================================================================
 * 规格来源（反汇编实证，不是猜）：
 *   archived-candidate-spec.md 与 candidate-data.json
 *   目标二进制：unverified-binary-source（真函数表在文件偏移 0x3013aa0）
 *
 * 逐条对应：
 *   ① 唯一 404/405 执行体 = 0x112b160-0x112ba82（`0x112b1b7 lea ecx,[r14-0x194]; cmp ecx,1`）；
 *      唯一 async 驱动器 = 0x1536250-0x153721f（0x153673f 同一区间判定）。
 *   ② 入参 5 个 u32（记录对象偏移，§2.1）：
 *        +0x08 space(∈{0,3}) / +0x0C slot / +0x10 owner(回显) / +0x14 category / +0x18 index
 *   ③ 目标槽由**服务端**算（§2.2，0x112b130）：
 *        slot = category*0x1000 + index，并带 (space=100) → 摘要 `(0x64 | key<<16)`
 *      ⇒ 称号簿行 = character_item(space=100, slot=cat*4096+idx)（§5，sqlite_master + 触发器实证）。
 *   ④ 方向（§2.3）：
 *        404 (0x194)： (space,slot) → (100, cat*4096+idx)
 *        405 (0x195)： (100, cat*4096+idx) → (space,slot)
 *   ⑤ 硬校验（§2.4，失败一律抛、不回包）：
 *        space ∉ {0,3} → 0x112b250..0x112b25b；
 *        slot > 0x7fff → 0x112b334；
 *        space==0 且 slot < 9 → 0x112b347；
 *        space==0 且 slot > 背包容量 → 0x112b354（unverified candidate 读 [char+0x560]；本服 = 格 9..64，
 *        与 Cn115BootstrapOptions.EquipmentBagLastSlot=64 / Cn115TitleSlots.BagLastSlot 同源）；
 *        space==3 且 slot ≠ 13 → 0x112b365（槽 13 = 身上已装备的称号位）。
	 *   ⑥ 原始 unverified candidate 回包（§2.6）：
 *        · op 本身被回显（0x112b1f6 `mov word ptr [rcx],dx`）；
 *        · 记录里 +0x0C 被覆写成**服务端解析后的 slot**（0x112b712/0x112b716）；
 *        · 四元组在 +0x10..+0x17：`u8 space` / `u16 slot` / `u8 space2` / `u16 slot2`
 *          （404 与 405 两段恰好互换 —— 0x112b37a / 0x112b3a0 两处 `cmp r14d,0x194`）。
	 *      ⇒ Body() 保留两种原始规格编码（u32×4 / 24B record），但不能把“字段宽度像四元组”
		 *         当作“客户端语义相同”。固定 DNF.exe 的 404 普通收录回包是
		 *         (源背包容器, 源背包槽位, 目标分类, 分类内序号)；space=3 分支则从书中装备。
		 *         固定 DNF.exe 的 405 consumer
	 *         RVA0x4FB6220 同样读取 4×u32：(目标容器, 目标槽位, 源分类, 分类内序号)。
	 *         实际 HandleAsync 对 404/405 均使用 ClientReplyBody() 输出客户端命令格式。
 *   ⑦ 落库：0x112bb20 的搬运 + 0x1611360 的仓储写（2 个绑定参数、ExecuteNonQuery），
 *      写失败**不回落包**（0x112b6d6 `shr rcx,0x20; jne 0x112ba7c`）⇒ 本实现的顺序也必须是
 *      「先在同一事务里把行搬走，成功能才回包」。
 *
 * 与旧路径的边界（两套不得互相污染）：
 *   · DFO_TITLE_MOVE_CANDIDATE=1（默认）：404/405 走本文件；旧的 PlaceFromInventory / 旧回包档位
 *     （DFO_TITLE_REPLY=A/B/C/D）**完全不参与**。
 *   · DFO_TITLE_MOVE_CANDIDATE=0：本文件一行代码都不执行，行为与改动前逐字一致（404 旧路径 +
 *     取出只在 DFO_TITLE_RELEASE_OP 显式给号时才注册）。
 *   · 兼容表照旧维护：cn115_character_title_book（拥有：成就/幻化/344-346 同步都靠它）与
 *     cn115_character_title_slot（10 格展示栏视图）。它们是**旧路径的读模型**，
 *     unverified candidate 的权威存储是 character_item(space=100) —— 两者在同一个事务里一起写，不会分叉。
 *
 * 不做的事（明确标注，不猜）：
 *   · 405 且 space==0 且 slot==-1 的哨兵解析（§2.7 未闭合：Substring([char+0x560],len-8,9) +
 *     0x1adb290 + 0x280bc80）—— 收到就拒，不照抄。
 *   · space=255 的第二类称号空间（只在触发器里出现），不放不取。
 *   · 0x112bb20 / 0x1611360 的具体 SQL 文本未解出（资源 id 0x683a4），本实现按「行搬家 +
 *     同事务删源」写，不假装是那条 SQL。
 * ============================================================================
 */

/// <summary>unverified candidate 回包形状。<see cref="Echo4"/> = 4×u32（本服客户端 0x4FB6600 读法）；<see cref="Record"/> = unverified candidate 记录原样。</summary>
public enum Cn115TitleReplyShapeCandidate
{
	/// <summary>u32 ×4：(srcSpace, srcSlot, dstSpace, dstSlot)。默认。</summary>
	Echo4 = 0,

	/// <summary>u16 op@0 + u8/u16/u8/u16@0x10（§2.6 的记录布局）。未在本服客户端验证。</summary>
	Record = 1
}

/// <summary>目标槽的取值来源（§2.2 规定由服务端算；客户端那两个字段只在能对上时采用）。</summary>
public enum Cn115TitleSlotSourceCandidate
{
	/// <summary>
	/// 严格照规格：只用请求里的 category/index。目标槽已被别的称号占住 ⇒ 整笔拒绝、不回包。
	/// 默认选它，因为「悄悄换一格」会让之后的 405（客户端仍按它自己那两个字段来取）**取错称号**，
	/// 静默搬错人比「这一次没反应」糟得多。
	/// </summary>
	Client = 0,

	/// <summary>保留旧配置值；手动存入仍只使用请求的活动格，不再回退目录。</summary>
	Auto = 1,

	/// <summary>保留旧配置值；不再让目录覆盖手动请求坐标。</summary>
	CatalogFirst = 2
}

/// <summary>
/// unverified candidate 称号簿的开关。
///   DFO_TITLE_MOVE_CANDIDATE=1|0        总闸，默认 1（走规格路径）；0 = 完全回到旧 404/405 行为
///   DFO_TITLE_MOVE_CANDIDATE_SHAPE=u32|record   回包形状，默认 u32
///   DFO_TITLE_MOVE_CANDIDATE_SLOT=client|auto|catalog 保留旧配置值；三者均只使用请求坐标
///   DFO_TITLE_MOVE_CANDIDATE_EQUIP_SOURCE=1|0    404 是否允许 space=3 当来源，默认 0（见下）
/// 写权限仍由 DFO_TITLE_APPLY 控制（与旧路径同一个安全闸）：apply=0 时本路径只落 TITLE-CANDIDATE 日志。
/// </summary>
public sealed class Cn115TitleMoveCandidateOptions
{
	public const string EnableVariable = "DFO_TITLE_MOVE_CANDIDATE";

	public const string ShapeVariable = "DFO_TITLE_MOVE_CANDIDATE_SHAPE";

	public const string SlotSourceVariable = "DFO_TITLE_MOVE_CANDIDATE_SLOT";

	public const string EquipSourceVariable = "DFO_TITLE_MOVE_CANDIDATE_EQUIP_SOURCE";

	public bool Enabled { get; init; }

	public Cn115TitleReplyShapeCandidate Shape { get; init; }

	public Cn115TitleSlotSourceCandidate SlotSource { get; init; }

	/// <summary>
	/// 旧存储 API 的装备来源兼容选项。固定客户端 C404 space=3/slot=13 是书→装备，
	/// HandleAsync 始终按该原生方向处理，不会使用本选项开启反向收录。
	/// </summary>
	public bool AllowEquipSource { get; init; }

	public static Cn115TitleMoveCandidateOptions FromEnvironment()
	{
		string slotSource = (Environment.GetEnvironmentVariable(SlotSourceVariable) ?? string.Empty).Trim();
		return new Cn115TitleMoveCandidateOptions
		{
			Enabled = EnabledFromEnvironment(),
			Shape = string.Equals((Environment.GetEnvironmentVariable(ShapeVariable) ?? string.Empty).Trim(), "record", StringComparison.OrdinalIgnoreCase)
				? Cn115TitleReplyShapeCandidate.Record
				: Cn115TitleReplyShapeCandidate.Echo4,
			SlotSource = slotSource.Equals("catalog", StringComparison.OrdinalIgnoreCase)
				? Cn115TitleSlotSourceCandidate.CatalogFirst
				: slotSource.Equals("auto", StringComparison.OrdinalIgnoreCase)
					? Cn115TitleSlotSourceCandidate.Auto
					: Cn115TitleSlotSourceCandidate.Client,
			AllowEquipSource = Truthy(Environment.GetEnvironmentVariable(EquipSourceVariable), fallback: false)
		};
	}

	/// <summary>热路径只问「开没开」——只读一个环境变量，不做整套解析。</summary>
	public static bool EnabledFromEnvironment()
	{
		// 56.2.17.0 manual event cells only. Old candidate switches (including 1) stay inert.
        // The separate write switch is required inside HandleAsync even for this exact profile.
        return string.Equals(Environment.GetEnvironmentVariable(EnableVariable), "bag56", StringComparison.Ordinal);
	}

	internal static bool Truthy(string? value, bool fallback)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return fallback;
		}
		return value.Equals("1", StringComparison.Ordinal)
			|| value.Equals("true", StringComparison.OrdinalIgnoreCase)
			|| value.Equals("on", StringComparison.OrdinalIgnoreCase)
			|| value.Equals("yes", StringComparison.OrdinalIgnoreCase);
	}
}

/// <summary>
/// 一次 404/405 请求（§2.1 的 5 个 u32）。字段名就是 unverified candidate 记录里的语义：
/// 第 3 个 u32 是 owner/角色号回显（不是 itemId），第 4/5 个是 category/index。
/// 本服客户端普通收录在第 3 格放源 itemId；C404 space=3/13 则放目标装备槽当前 itemId（空槽为0），
/// 由固定 EXE 0x3305AE5..0x3305B61 的分支与序列化参数执行确认。
/// </summary>
public readonly record struct Cn115TitleMoveRequestCandidate(ushort Op, int Space, int Slot, int Owner, int Category, int Index);

/// <summary>A durable title-book item read from the authoritative character_item(space=100) rows.</summary>
public readonly record struct Cn115CanonicalTitleEntryCandidate(int Slot, uint ItemId);

/// <summary>Detached immutable snapshot of one authoritative owned instance; no mutable store arrays escape.</summary>
public sealed class Cn115OwnedTitleEntryCandidate
{
    private readonly byte[] state;
    internal Cn115OwnedTitleEntryCandidate(long instance, int slot, uint item, byte[] source)
    { Instance = instance; Slot = slot; ItemId = item; state = (byte[])source.Clone(); }
    public long Instance { get; }
    public int Slot { get; }
    public uint ItemId { get; }
    public int Category => Slot / Cn115TitleMoveCandidateStore.CategoryStride;
    public int Index => Slot % Cn115TitleMoveCandidateStore.CategoryStride;
    internal ReadOnlySpan<byte> State => state;
}


/// <summary>一次搬运的结果。<see cref="SlotOccupied"/> 为 true 时调用方可以用另一个候选槽重试（那一笔已整体回滚，库里没动）。</summary>
public sealed record Cn115TitleMoveOutcomeCandidate(
	bool Applied,
	string? Reason,
	bool SlotOccupied,
	int ItemId,
	int SourceSpace,
	int SourceSlot,
	int DestinationSpace,
	int DestinationSlot,
	int DisplaySlot)
{
    /// <summary>Exact moved instance required by the owned preseed path; no ItemId-only substitute.</summary>
    public long OwnedInstance { get; init; }
	public static Cn115TitleMoveOutcomeCandidate Reject(string reason, bool slotOccupied = false)
	{
		return new Cn115TitleMoveOutcomeCandidate(false, reason, slotOccupied, 0, 0, 0, 0, 0, -1);
	}
}

/// <summary>
/// unverified candidate 存储层：character_item(space=100, slot=cat*4096+idx) 是**权威**存储（spec §5），
/// cn115_character_title_book / _slot 是**兼容读模型**（旧路径、成就、幻化、344/346 同步用）。
/// 一次搬运 = 一个 BEGIN IMMEDIATE 事务：搬家 + 兼容表维护 + （取出时）清展示行，要么全成要么全不成。
/// </summary>
public sealed class Cn115TitleMoveCandidateStore(
	SqliteConnectionFactory factory,
	int capacity = Cn115TitleBook.DefaultCapacity,
	ITitleCatalogCn115? titleCatalog = null,
	Func<uint, byte[]>? itemStateFactory = null,
	Func<uint, int, int, bool>? manualStorageSlot = null,
	Action<SqliteConnection, SqliteTransaction, long>? reconcileAppearance = null)
{
	/// <summary>spec §5：称号簿 = character_item 里 space=100 的行（space=255 是第二类，另有触发器）。</summary>
	public const byte BookSpace = 100;

	/// <summary>spec §2.2 / 0x112b130：slot = category*0x1000 + index（imul 0x1000）。</summary>
	public const int CategoryStride = 0x1000;

	/// <summary>spec §2.4 / 0x112b334：slot 上限 0x7fff（character_item.slot 也是 0..32767）。</summary>
	public const int MaxSlot = 0x7fff;

	private readonly object gate = new();

	private bool migrated;

	/// <summary>10 格展示栏（兼容读模型）的上限；与 Cn115TitleBookStore 同一个钳制入口。</summary>
	public int Capacity { get; } = Cn115TitleBook.ClampCapacity(capacity);

	public bool NeverExpire { get; init; }

	public TimeProvider? Clock { get; init; }

	private DateTimeOffset CurrentTime => (Clock ?? TimeProvider.System).GetUtcNow();

	public Func<uint, int, int, bool>? CanonicalSlot { get; init; }

	private readonly ITitleCatalogCn115? titleCatalog = titleCatalog;

	private readonly Func<uint, byte[]>? itemStateFactory = itemStateFactory;

	private readonly Func<uint, int, int, bool>? manualStorageSlot = manualStorageSlot;

	private readonly Action<SqliteConnection, SqliteTransaction, long>? reconcileAppearance = reconcileAppearance;

	/// <summary>spec §2.2 的槽号计算（唯一入口）。超出 int16 正区间返回 -1。</summary>
	public static int BookSlot(int category, int index)
	{
		if (category < 0 || index < 0 || index >= CategoryStride)
		{
			return -1;
		}
		long slot = (long)category * CategoryStride + index;
		return slot is >= 0 and <= MaxSlot ? (int)slot : -1;
	}

	/// <summary>
	/// 兼容表建表（幂等）。与 Cn115TitleBookStore.EnsureSchema 的 DDL 逐字一致 —— 两边都
	/// CREATE TABLE IF NOT EXISTS，谁先跑都不会把对方的表改形状。
	/// </summary>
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
				""";
			command.ExecuteNonQuery();
			command.CommandText = "CREATE TABLE IF NOT EXISTS cn115_title_move_receipt(character_id INTEGER NOT NULL,operation_key TEXT NOT NULL,request_hash BLOB NOT NULL CHECK(length(request_hash)=32),outcome TEXT NOT NULL,PRIMARY KEY(character_id,operation_key))";
			command.ExecuteNonQuery();
			migrated = true;
		}
	}

	/// <summary>
	/// Returns the canonical title-book rows for a character. The compatibility owner table is
	/// intentionally not used here: 405 moves an item out of space=100 while ownership metadata may
	/// remain for animation/achievement compatibility.
	/// </summary>
	public IReadOnlyList<Cn115CanonicalTitleEntryCandidate> CanonicalBookEntries(long character)
	{
		EnsureSchema();
		if (character <= 0)
		{
			return Array.Empty<Cn115CanonicalTitleEntryCandidate>();
		}
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT slot,item_id FROM character_item WHERE character_id=$c AND space=$space ORDER BY slot,item_id";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$space", BookSpace);
		using SqliteDataReader reader = command.ExecuteReader();
		List<Cn115CanonicalTitleEntryCandidate> entries = new();
		while (reader.Read())
		{
			int slot = reader.GetInt32(0);
			long item = reader.GetInt64(1);
			if (slot >= 0 && slot <= MaxSlot && item > 0 && item <= uint.MaxValue)
			{
				entries.Add(new Cn115CanonicalTitleEntryCandidate(slot, (uint)item));
			}
		}
		return entries;
	}

    /// <summary>One account-bound read transaction, retaining exact instance/slot/state. Invalid or ambiguous rows are never invented.</summary>
    public IReadOnlyList<Cn115OwnedTitleEntryCandidate> OwnedBookEntries(long account, long character)
    {
        if (account <= 0 || character <= 0) return [];
        EnsureSchema();
        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        if (!CharacterExists(connection, transaction, account, character)) return [];
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT instance_id,slot,item_id,state FROM character_item WHERE character_id=$c AND space=$space ORDER BY slot,instance_id";
        command.Parameters.AddWithValue("$c", character);
        command.Parameters.AddWithValue("$space", BookSpace);
        using SqliteDataReader reader = command.ExecuteReader();
        List<Cn115OwnedTitleEntryCandidate> rows = new();
        HashSet<int> seen = new(), ambiguous = new();
        DateTimeOffset now = CurrentTime;
        while (reader.Read())
        {
            long instance = reader.GetInt64(0), slotValue = reader.GetInt64(1), item = reader.GetInt64(2);
            if (slotValue < 0 || slotValue > MaxSlot) continue;
            int slot = (int)slotValue;
            if (!seen.Add(slot)) ambiguous.Add(slot);
            if (instance <= 0 || item <= 0 || item > int.MaxValue || reader.GetValue(3) is not byte[] state
                || state.Length != 212 || BinaryPrimitives.ReadUInt16LittleEndian(state) != slot
                || BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(2)) != item
                || Cn115ItemExpiration.IsExpired(state, null, now, NeverExpire)) continue;
            rows.Add(new Cn115OwnedTitleEntryCandidate(instance, slot, (uint)item, state));
        }
        return rows.Where(row => !ambiguous.Contains(row.Slot)).ToArray();
    }

	/// <summary>
	/// Rebuild process-local PVF wildcard assignments from committed title rows. This must run
	/// before 344 synchronization or a new wildcard reservation after restart.
	/// </summary>
	public int RestoreCatalogMappings(PvfTitleCollectionCatalog catalog)
	{
		ArgumentNullException.ThrowIfNull(catalog);
		EnsureSchema();
		int restored = 0;
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = "SELECT item_id,slot FROM character_item WHERE space=$space ORDER BY slot,item_id";
		command.Parameters.AddWithValue("$space", BookSpace);
		using SqliteDataReader reader = command.ExecuteReader();
		while (reader.Read())
		{
			int item = reader.GetInt32(0);
			int slot = reader.GetInt32(1);
			if (item > 0 && catalog.TryRestore((uint)item, slot / CategoryStride, slot % CategoryStride))
			{
				restored++;
			}
		}
		return restored;
	}

	/// <summary>
	/// Repair legacy achievement-owner rows created before space=100 became authoritative.
	/// Only a title with a title-achievement source and no character_item instance in any space is
	/// materialized; a title already in the book, bag, equipment, or another valid container is left
	/// untouched. Each repaired item uses the PVF reservation and the same atomic Grant transaction.
	/// </summary>
	public int RepairMissingAchievementItems(PvfTitleCollectionCatalog catalog, long now)
	{
		ArgumentNullException.ThrowIfNull(catalog);
		EnsureSchema();
		List<(long Account, long Character, int Item, long Source)> missing = new();
		using (SqliteConnection connection = factory.Open())
		using (SqliteCommand command = connection.CreateCommand())
		{
			command.CommandText = "SELECT c.account_id,b.character_id,b.item_id,b.source FROM cn115_character_title_book b JOIN character c ON c.character_id=b.character_id WHERE b.source BETWEEN 1000001 AND 3147483647 ORDER BY b.character_id,b.item_id";
			using SqliteDataReader reader = command.ExecuteReader();
			while (reader.Read())
			{
				missing.Add((reader.GetInt64(0), reader.GetInt64(1), reader.GetInt32(2), reader.GetInt64(3)));
			}
		}

		int repaired = 0;
		foreach ((long account, long character, int item, long source) in missing)
		{
			using (SqliteConnection connection = factory.Open())
			using (SqliteCommand command = connection.CreateCommand())
			{
				command.CommandText = "SELECT EXISTS(SELECT 1 FROM character_item WHERE character_id=$c AND item_id=$i)";
				command.Parameters.AddWithValue("$c", character);
				command.Parameters.AddWithValue("$i", item);
				if (Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
				{
					continue;
				}
			}

			using ITitleCollectionSlotReservation? reservation = catalog.TryReserve((uint)item);
			if (reservation is null)
			{
				continue;
			}
			Cn115TitleMoveOutcomeCandidate outcome = Grant(account, character, item, reservation.Category, reservation.Index, source, now);
			if (outcome.Applied)
			{
				reservation.Commit();
				repaired++;
			}
		}
		return repaired;
	}

	/// <summary>
	/// Award a PVF title into the authoritative unverified candidate container and mirror ownership/display state
	/// in the same main-database transaction. The state factory is the server's PVF-backed
	/// Cn115Inventory.NewItemState path; the first two bytes are then rewritten to the destination
	/// slot exactly as RelocateRow does for a moved instance.
	/// </summary>
	public Cn115TitleMoveOutcomeCandidate Grant(
		long account,
		long character,
		int itemId,
		int category,
		int index,
		long source,
		long now)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		Cn115TitleMoveOutcomeCandidate outcome = GrantInTransaction(connection, transaction,
			account, character, itemId, category, index, source, now);
		if (outcome.Applied) transaction.Commit();
		return outcome;
	}

	/// <summary>
	/// Reuses the caller's main-database transaction. The caller owns schema readiness,
	/// commit and rollback, and must abort its operation when Applied is false.
	/// No connection, transaction or process-local catalog reservation is created here.
	/// </summary>
	internal Cn115TitleMoveOutcomeCandidate GrantInTransaction(
		SqliteConnection connection, SqliteTransaction transaction,
		long account, long character, int itemId, int category, int index, long source, long now)
	{
		ArgumentNullException.ThrowIfNull(connection);
		ArgumentNullException.ThrowIfNull(transaction);
		if (!ReferenceEquals(transaction.Connection, connection)
			|| !string.Equals(Path.GetFullPath(connection.DataSource), factory.DatabasePath, StringComparison.OrdinalIgnoreCase))
		{
			throw new ArgumentException("Title grant requires the caller's authoritative main-database transaction");
		}
		int destinationSlot = BookSlot(category, index);
		if (itemId <= 0 || destinationSlot < 0)
		{
			return Cn115TitleMoveOutcomeCandidate.Reject("invalid title identity or PVF slot");
		}
		if (!IsTitleSource(itemId, out string titleReason))
		{
			return Cn115TitleMoveOutcomeCandidate.Reject(titleReason);
		}
		if (itemStateFactory is null)
		{
			return Cn115TitleMoveOutcomeCandidate.Reject("PVF-backed equipment state factory unavailable");
		}

		if (!CharacterExists(connection, transaction, account, character))
		{
			return Cn115TitleMoveOutcomeCandidate.Reject("identity");
		}

		Row? canonical = ReadBookItem(connection, transaction, character, itemId);
		Row? destination = ReadRow(connection, transaction, character, BookSpace, destinationSlot);
		if (destination is not null && destination.Value.Item != itemId)
		{
			return Cn115TitleMoveOutcomeCandidate.Reject(
				$"PVF title slot {destinationSlot} already holds item {destination.Value.Item}",
				slotOccupied: true);
		}
		if (destination is Row atDestination && atDestination.Item == itemId)
		{
			canonical = atDestination;
		}

		if (canonical is Row existing)
		{
			if (existing.Slot != destinationSlot)
			{
				if (RelocateRow(connection, transaction, character, existing, BookSpace, destinationSlot) != 1)
				{
					return Cn115TitleMoveOutcomeCandidate.Reject("canonical title slot relocation race");
				}
			}
		}
		else
		{
			// An eligible title may already exist in the character's ordinary bag (for
			// example, a legacy task reward). Move that real instance into the canonical
			// title-book slot instead of creating a second instance with the same item id.
			// Never import from equipment, vault, or an unknown space: those are separate
			// ownership locations and must not be silently rewritten by an achievement scan.
			int nonCanonicalInstances = CountNonCanonicalItems(connection, transaction, character, itemId);
			Row? carried = ReadBagItem(connection, transaction, character, itemId);
			if (carried is Row carriedRow)
			{
				if (nonCanonicalInstances != 1
					|| carriedRow.State.Length != 212
					|| BinaryPrimitives.ReadUInt32LittleEndian(carriedRow.State.AsSpan(2)) != (uint)itemId
					|| RelocateRow(connection, transaction, character, carriedRow, BookSpace, destinationSlot) != 1)
				{
					return Cn115TitleMoveOutcomeCandidate.Reject("existing bag title could not be moved into its canonical PVF slot");
				}
				canonical = ReadBookItem(connection, transaction, character, itemId);
			}
			else
			{
				// Do not duplicate an item already in another container. Only one unique
				// ordinary-bag instance has a supported, unambiguous relocation path above.
				if (nonCanonicalInstances != 0)
				{
					return Cn115TitleMoveOutcomeCandidate.Reject("title item exists outside the ordinary bag or has multiple instances; refusing to duplicate or relocate it");
				}
				byte[] state = itemStateFactory((uint)itemId);
				if (state.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(2)) != (uint)itemId)
				{
					return Cn115TitleMoveOutcomeCandidate.Reject("PVF equipment state factory returned an invalid title instance");
				}
				BinaryPrimitives.WriteInt16LittleEndian(state, checked((short)destinationSlot));
				using SqliteCommand insert = connection.CreateCommand();
				insert.Transaction = transaction;
				insert.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary) VALUES($c,$grant,$i,$space,$slot,$state,X'',X'')";
				insert.Parameters.AddWithValue("$c", character);
				insert.Parameters.AddWithValue("$grant", $"title-achievement:{itemId}");
				insert.Parameters.AddWithValue("$i", itemId);
				insert.Parameters.AddWithValue("$space", BookSpace);
				insert.Parameters.AddWithValue("$slot", destinationSlot);
				insert.Parameters.AddWithValue("$state", state);
				insert.ExecuteNonQuery();
			}
		}

		int granted;
		using (SqliteCommand owner = connection.CreateCommand())
		{
			owner.Transaction = transaction;
			owner.CommandText = "INSERT INTO cn115_character_title_book(character_id,item_id,obtained_at,source) VALUES($c,$i,$now,$source) ON CONFLICT(character_id,item_id) DO NOTHING";
			owner.Parameters.AddWithValue("$c", character);
			owner.Parameters.AddWithValue("$i", itemId);
			owner.Parameters.AddWithValue("$now", now);
			owner.Parameters.AddWithValue("$source", source);
			granted = owner.ExecuteNonQuery();
		}

		int displaySlot = CompatDisplaySlot(connection, transaction, character, itemId);
		if (displaySlot >= 0)
		{
			using SqliteCommand clear = connection.CreateCommand();
			clear.Transaction = transaction;
			clear.CommandText = "DELETE FROM cn115_character_title_slot WHERE character_id=$c AND (slot_index=$slot OR item_id=$i)";
			clear.Parameters.AddWithValue("$c", character);
			clear.Parameters.AddWithValue("$slot", displaySlot);
			clear.Parameters.AddWithValue("$i", itemId);
			clear.ExecuteNonQuery();
			using SqliteCommand display = connection.CreateCommand();
			display.Transaction = transaction;
			display.CommandText = "INSERT INTO cn115_character_title_slot(character_id,slot_index,item_id,placed_at) VALUES($c,$slot,$i,$now)";
			display.Parameters.AddWithValue("$c", character);
			display.Parameters.AddWithValue("$slot", displaySlot);
			display.Parameters.AddWithValue("$i", itemId);
			display.Parameters.AddWithValue("$now", now);
			display.ExecuteNonQuery();
		}

		return new Cn115TitleMoveOutcomeCandidate(
			Applied: true,
			Reason: granted > 0 ? "granted" : "already-owned",
			SlotOccupied: false,
			ItemId: itemId,
			SourceSpace: 0,
			SourceSlot: 0,
			DestinationSpace: BookSpace,
			DestinationSlot: destinationSlot,
			DisplaySlot: displaySlot);
	}

	private static Row? ReadBookItem(SqliteConnection connection, SqliteTransaction transaction, long character, int itemId)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT instance_id,slot,state FROM character_item WHERE character_id=$c AND space=$space AND item_id=$i ORDER BY instance_id LIMIT 1";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$space", BookSpace);
		command.Parameters.AddWithValue("$i", itemId);
		using SqliteDataReader reader = command.ExecuteReader();
		return reader.Read()
			? new Row(reader.GetInt64(0), itemId, BookSpace, reader.GetInt32(1), (byte[])reader.GetValue(2))
			: null;
	}

	private static Row? ReadBagItem(SqliteConnection connection, SqliteTransaction transaction, long character, int itemId)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT instance_id,slot,state FROM character_item WHERE character_id=$c AND space=0 AND item_id=$i ORDER BY instance_id LIMIT 1";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$i", itemId);
		using SqliteDataReader reader = command.ExecuteReader();
		return reader.Read()
			? new Row(reader.GetInt64(0), itemId, 0, reader.GetInt32(1), (byte[])reader.GetValue(2))
			: null;
	}

	private static int CountNonCanonicalItems(SqliteConnection connection, SqliteTransaction transaction, long character, int itemId)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT COUNT(*) FROM character_item WHERE character_id=$c AND item_id=$i AND space<>$bookSpace";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$i", itemId);
		command.Parameters.AddWithValue("$bookSpace", BookSpace);
		return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// 源格上到底是哪件道具。只用于「选目标槽」时的 catalog 反查；真正的搬运仍在事务里重新读行，
	/// 读完对不上就整笔拒掉（不按预读结果动库）。
	/// </summary>
	public int PeekSourceItem(long account, long character, int space, int slot)
	{
		EnsureSchema();
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
		if (!CharacterExists(connection, transaction, account, character))
		{
			return 0;
		}
		Row? row = ReadRow(connection, transaction, character, space, slot);
		return row?.Item ?? 0;
	}

	/// <summary>
	/// 404：把 (space,slot) 那一行搬进称号簿（100, cat*4096+idx），同事务删源行（= 搬家，不是复制），
	/// 并在同一事务里维护兼容读模型（拥有 + 展示槽）。失败不改库、不回包（spec §2.5：写失败不回落包）。
	/// </summary>
	public Cn115TitleMoveOutcomeCandidate IntoBook(long account, long character, int space, int slot, int category, int index, long now,
		bool allowEquipSource, int? expectedSourceItemId = null)
        => IntoBook(account, character, space, slot, category, index, now, allowEquipSource, expectedSourceItemId, null);

    public Cn115TitleMoveOutcomeCandidate IntoBook(long account, long character, int space, int slot, int category, int index, long now,
        bool allowEquipSource, int? expectedSourceItemId, Action? ensureCurrentSelection)
	{
		EnsureSchema();
		int destinationSlot = BookSlot(category, index);
		if (destinationSlot < 0)
		{
			return Cn115TitleMoveOutcomeCandidate.Reject($"book slot for category={category} index={index} is outside 0..{MaxSlot}");
		}
		if (!allowEquipSource && space == Cn115TitleSlots.EquipSpace)
		{
			// 事故防线：本服客户端「把称号拖到角色面板」也发 (1,404) space=3 slot=13。
			// 规格允许它当来源，但在这里等价于「把身上的称号塞进簿子」= 玩家看到的却是装备动作。
			return Cn115TitleMoveOutcomeCandidate.Reject($"space={space} accepted by spec §2.3 but disabled here ({Cn115TitleMoveCandidateOptions.EquipSourceVariable}=0)");
		}
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		if (!CharacterExists(connection, transaction, account, character))
		{
			transaction.Rollback();
			return Cn115TitleMoveOutcomeCandidate.Reject("identity");
		}
		// spec §2.4 / 0x112b414：实例查不到 ⇒ 抛（不回包）。源行就是「实例」。
		Row? source = ReadRow(connection, transaction, character, space, slot);
		if (source is null)
		{
			transaction.Rollback();
			return Cn115TitleMoveOutcomeCandidate.Reject($"no character_item row at space={space} slot={slot}");
		}
		if (expectedSourceItemId is { } expected && source.Value.Item != expected)
		{
			transaction.Rollback();
			return Cn115TitleMoveOutcomeCandidate.Reject("source-item-changed");
		}
        ensureCurrentSelection?.Invoke();
        if (source.Value.Instance <= 0 || !ValidExchangeInstance(source.Value)
            || Cn115ItemExpiration.IsExpired(source.Value.State, null, CurrentTime, NeverExpire))
            return Cn115TitleMoveOutcomeCandidate.Reject("invalid or expired collection source");
		// 404 只能把 PVF 判定为称号的道具搬进 space=100。验证放在同一个
		// BEGIN IMMEDIATE 内、所有写操作之前；PVF 不可用或解析异常一律拒绝，
		// 避免普通物品被伪装成称号，也避免验证失败留下半条搬运记录。
		if (!IsTitleSource(source.Value.Item, out string titleReason))
		{
			transaction.Rollback();
			return Cn115TitleMoveOutcomeCandidate.Reject(titleReason);
		}
		// Use the real source item under the same BEGIN IMMEDIATE as the move. The immutable
		// PVF cell policy is independent of global achievement/wildcard allocation mappings.
		if (!IsManualStorageSource(source.Value.Item, category, index, out string slotReason))
		{
			transaction.Rollback();
			return Cn115TitleMoveOutcomeCandidate.Reject(slotReason);
		}
		Row? occupant = ReadRow(connection, transaction, character, BookSpace, destinationSlot);
		if (occupant is not null && occupant.Value.Instance != source.Value.Instance)
		{
			// An occupied requested cell rejects the entire move; no different target is selected.
			transaction.Rollback();
			return Cn115TitleMoveOutcomeCandidate.Reject(
				$"book slot {destinationSlot} (category={category} index={index}) already holds item {occupant.Value.Item}",
				slotOccupied: true);
		}
		bool moved = occupant is null;
		if (moved)
		{
			// 「移入」= UPDATE space/slot（instance_id 不变，state[0..1] 同步成新 slot）：
			// 同事务里源行已经不存在，等价于「删源行 + 建目标行」，但不丢实例身份（外观链/引用靠 instance_id）。
			if (RelocateRow(connection, transaction, character, source.Value, BookSpace, destinationSlot) != 1)
			{
				transaction.Rollback();
				return Cn115TitleMoveOutcomeCandidate.Reject("relocation-race");
			}
		}
		// 兼容读模型 ①：拥有（成就/幻化/344-346 同步/旧路径都读它）。
		// source 字段沿用旧编码 ((space<<16)|slot)，便于事后对账是哪一格进来的。
		long sourceTag = ((long)(uint)space << 16) | (uint)(slot & 0xFFFF);
		int granted;
		using (SqliteCommand grant = connection.CreateCommand())
		{
			grant.Transaction = transaction;
			grant.CommandText = """
				INSERT INTO cn115_character_title_book(character_id, item_id, obtained_at, source)
				VALUES($c,$i,$now,$s)
				ON CONFLICT(character_id, item_id) DO NOTHING
				""";
			grant.Parameters.AddWithValue("$c", character);
			grant.Parameters.AddWithValue("$i", source.Value.Item);
			grant.Parameters.AddWithValue("$now", now);
			grant.Parameters.AddWithValue("$s", sourceTag);
			granted = grant.ExecuteNonQuery();
		}
		// 兼容读模型 ②：10 格展示栏。已有行沿用，否则第一个空槽；满栏就只保留拥有记录（不删簿内行）。
		int displaySlot = CompatDisplaySlot(connection, transaction, character, source.Value.Item);
		if (displaySlot >= 0)
		{
			using (SqliteCommand clear = connection.CreateCommand())
			{
				clear.Transaction = transaction;
				clear.CommandText = "DELETE FROM cn115_character_title_slot WHERE character_id=$c AND (slot_index=$slot OR item_id=$i)";
				clear.Parameters.AddWithValue("$c", character);
				clear.Parameters.AddWithValue("$slot", displaySlot);
				clear.Parameters.AddWithValue("$i", source.Value.Item);
				clear.ExecuteNonQuery();
			}
			using (SqliteCommand insert = connection.CreateCommand())
			{
				insert.Transaction = transaction;
				insert.CommandText = "INSERT INTO cn115_character_title_slot(character_id, slot_index, item_id, placed_at) VALUES($c,$slot,$i,$now)";
				insert.Parameters.AddWithValue("$c", character);
				insert.Parameters.AddWithValue("$slot", displaySlot);
				insert.Parameters.AddWithValue("$i", source.Value.Item);
				insert.Parameters.AddWithValue("$now", now);
				insert.ExecuteNonQuery();
			}
		}
        ensureCurrentSelection?.Invoke();
        if (Cn115ItemExpiration.IsExpired(source.Value.State, null, CurrentTime, NeverExpire))
            return Cn115TitleMoveOutcomeCandidate.Reject("collection source expired before commit");
		transaction.Commit();
		return new Cn115TitleMoveOutcomeCandidate(
			Applied: true,
			Reason: granted > 0 ? "moved+granted" : "moved",
			SlotOccupied: false,
			ItemId: source.Value.Item,
			SourceSpace: space,
			SourceSlot: slot,
			DestinationSpace: BookSpace,
			DestinationSlot: destinationSlot,
			DisplaySlot: displaySlot) { OwnedInstance = source.Value.Instance };
	}

	/// <summary>
	/// 405：把 (100, cat*4096+idx) 那一行搬回 (space,slot)，同事务删源行；兼容展示行清掉。
	/// 拥有记录保留（旧 Remove 的语义就是「清展示槽、不动拥有」），幻化/成就因此不会掉。
	/// </summary>
	public Cn115TitleMoveOutcomeCandidate OutOfBook(long account, long character, int space, int slot, int category, int index, long now, int? expectedDestinationItemId = null)
		=> OutOfBook(account, character, space, slot, category, index, now, expectedDestinationItemId, allowEquipmentSwap: false);

	/// <summary>
	/// Original56 C404 space3/13 exchanges the equipped instance into the same source cell.
	/// C405 keeps its non-overwrite behavior. Only PVF-permitted activity cells may receive
	/// an unrelated old title; fixed achievement-cell exchange semantics remain separate.
	/// </summary>
	public Cn115TitleMoveOutcomeCandidate OutOfBook(long account, long character, int space, int slot, int category, int index, long now,
		int? expectedDestinationItemId, bool allowEquipmentSwap, Action? ensureCurrentSelection = null,
		string? operationKey = null, byte[]? requestIdentity = null, int? expectedManualItem = null)
	{
		EnsureSchema();
		int sourceSlot = BookSlot(category, index);
		if (sourceSlot < 0)
		{
			return Cn115TitleMoveOutcomeCandidate.Reject($"book slot for category={category} index={index} is outside 0..{MaxSlot}");
		}
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		ensureCurrentSelection?.Invoke();
		if (!CharacterExists(connection, transaction, account, character))
		{
			transaction.Rollback();
			return Cn115TitleMoveOutcomeCandidate.Reject("identity");
		}
		byte[]? requestHash = null;
		if (allowEquipmentSwap)
		{
			if (string.IsNullOrWhiteSpace(operationKey) || operationKey.Length > 256 || requestIdentity is not { Length: > 0 and <= 4096 })
				return Cn115TitleMoveOutcomeCandidate.Reject("equipment exchange requires bounded request identity");
			requestHash = SHA256.HashData(requestIdentity);
			using SqliteCommand receipt = connection.CreateCommand();
			receipt.Transaction = transaction;
			receipt.CommandText = "SELECT request_hash,outcome FROM cn115_title_move_receipt WHERE character_id=$c AND operation_key=$k";
			receipt.Parameters.AddWithValue("$c", character);
			receipt.Parameters.AddWithValue("$k", operationKey);
			using SqliteDataReader saved = receipt.ExecuteReader();
			if (saved.Read())
			{
				if (!requestHash.AsSpan().SequenceEqual((byte[])saved.GetValue(0)))
					return Cn115TitleMoveOutcomeCandidate.Reject("equipment exchange request conflict");
				Cn115TitleMoveOutcomeCandidate replay = JsonSerializer.Deserialize<Cn115TitleMoveOutcomeCandidate>(saved.GetString(1))
					?? throw new InvalidDataException("Invalid title exchange receipt");
				ensureCurrentSelection?.Invoke();
				return replay with { Reason = "replayed-equipment" };
			}
		}
		Row? source = ReadRow(connection, transaction, character, BookSpace, sourceSlot);
		if (source is null)
		{
			transaction.Rollback();
			return Cn115TitleMoveOutcomeCandidate.Reject($"no book row at space={BookSpace} slot={sourceSlot}");
		}
        // Compare the source echoed by the bag builder under the same lock as the move.
        // A later title in the same cell must not be withdrawn by a stale request.
        if (expectedManualItem is int manualItem && (allowEquipmentSwap || space != Cn115TitleSlots.BagSpace
            || manualItem <= 0 || source.Value.Item != manualItem || source.Value.Instance <= 0
            || !ValidExchangeInstance(source.Value) || !IsTitleSource(manualItem, out _)
            || !IsManualStorageSource(manualItem, category, index, out _)
            || Cn115ItemExpiration.IsExpired(source.Value.State, null, CurrentTime, NeverExpire)))
            return Cn115TitleMoveOutcomeCandidate.Reject("stale or invalid manual title source");
		if (allowEquipmentSwap && (space != Cn115TitleSlots.EquipSpace || slot != Cn115TitleSlots.TitleSlot
			|| expectedDestinationItemId is null || !ValidExchangeInstance(source.Value)
			|| !IsTitleSource(source.Value.Item, out _)
			|| CanonicalSlot?.Invoke((uint)source.Value.Item, category, index) != true
			|| Cn115ItemExpiration.IsExpired(source.Value.State, null, CurrentTime, NeverExpire)))
			return Cn115TitleMoveOutcomeCandidate.Reject("invalid or expired equipment exchange source");
		int destinationSlot = slot;
		if (space == Cn115TitleSlots.BagSpace)
		{
			int bagLastSlot = EffectiveBagLastSlot(connection, transaction, character);
			if (destinationSlot > bagLastSlot)
			{
				destinationSlot = FirstEmptyBagSlot(connection, transaction, character, bagLastSlot);
				if (destinationSlot < Cn115TitleSlots.BagFirstSlot)
				{
					transaction.Rollback();
					return Cn115TitleMoveOutcomeCandidate.Reject($"requested bag slot={slot} exceeds capacity {bagLastSlot} and no valid bag slot is free");
				}
			}
		}
		Row? occupant = ReadRow(connection, transaction, character, space, destinationSlot);
		// C404 book→equipment echoes the existing destination item, not the source title.
		// Compare inside this same write transaction; a stale request must not move anything.
		if (expectedDestinationItemId is { } expected && expected != (occupant?.Item ?? 0))
		{
			transaction.Rollback();
			return Cn115TitleMoveOutcomeCandidate.Reject($"destination owner={expected} does not match current item={occupant?.Item ?? 0}");
		}
		bool exchanged = false;
		if (occupant is not null)
		{
			if (!allowEquipmentSwap || space != Cn115TitleSlots.EquipSpace || destinationSlot != Cn115TitleSlots.TitleSlot
				|| expectedDestinationItemId is null)
			{
				transaction.Rollback();
				return Cn115TitleMoveOutcomeCandidate.Reject(
					$"destination space={space} slot={destinationSlot} already holds item {occupant.Value.Item}", slotOccupied: true);
			}
			if (!IsManualStorageSource(source.Value.Item, category, index, out string sourceCellReason)
				|| !IsManualStorageSource(occupant.Value.Item, category, index, out sourceCellReason)
				|| !ValidExchangeInstance(source.Value) || !ValidExchangeInstance(occupant.Value)
				|| !IsTitleSource(source.Value.Item, out sourceCellReason)
				|| !IsTitleSource(occupant.Value.Item, out sourceCellReason))
			{
				transaction.Rollback();
				return Cn115TitleMoveOutcomeCandidate.Reject($"invalid title exchange: {sourceCellReason}");
			}
			// No DELETE/INSERT: preserve instance identity, all extension columns and FK references.
			// A transient address inside this immediate transaction avoids the unique slot constraint.
			int temporarySlot = EmptyTemporaryBookSlot(connection, transaction, character);
			if (temporarySlot < 0)
			{
				transaction.Rollback();
				return Cn115TitleMoveOutcomeCandidate.Reject("no temporary title exchange address");
			}
			Row old = occupant.Value;
			byte[] temporaryState = (byte[])old.State.Clone();
			BinaryPrimitives.WriteInt16LittleEndian(temporaryState, (short)temporarySlot);
			Row temporary = old with { Space = BookSpace, Slot = temporarySlot, State = temporaryState };
			if (RelocateRow(connection, transaction, character, old, BookSpace, temporarySlot) != 1
				|| RelocateRow(connection, transaction, character, source.Value, space, destinationSlot) != 1
				|| RelocateRow(connection, transaction, character, temporary, BookSpace, sourceSlot) != 1)
			{
				transaction.Rollback();
				return Cn115TitleMoveOutcomeCandidate.Reject("exchange-relocation-race");
			}
			exchanged = true;
			using SqliteCommand grant = connection.CreateCommand();
			grant.Transaction = transaction;
			grant.CommandText = "INSERT INTO cn115_character_title_book(character_id,item_id,obtained_at,source) VALUES($c,$i,$now,$s) ON CONFLICT(character_id,item_id) DO NOTHING";
			grant.Parameters.AddWithValue("$c", character);
			grant.Parameters.AddWithValue("$i", old.Item);
			grant.Parameters.AddWithValue("$now", now);
			grant.Parameters.AddWithValue("$s", ((long)space << 16) | (uint)destinationSlot);
			grant.ExecuteNonQuery();
		}
		if (!exchanged && RelocateRow(connection, transaction, character, source.Value, space, destinationSlot) != 1)
		{
			transaction.Rollback();
			return Cn115TitleMoveOutcomeCandidate.Reject("relocation-race");
		}
		// 兼容读模型：展示行跟着消失（unverified candidate 里已经没有簿内行，展示栏不该再画它）。
		using (SqliteCommand clear = connection.CreateCommand())
		{
			clear.Transaction = transaction;
			clear.CommandText = "DELETE FROM cn115_character_title_slot WHERE character_id=$c AND item_id=$i AND NOT EXISTS(SELECT 1 FROM character_item WHERE character_id=$c AND space=100 AND item_id=$i)";
			clear.Parameters.AddWithValue("$c", character);
			clear.Parameters.AddWithValue("$i", source.Value.Item);
			clear.ExecuteNonQuery();
		}
		if (exchanged)
		{
			int oldDisplay = CompatDisplaySlot(connection, transaction, character, occupant!.Value.Item);
			if (oldDisplay >= 0)
			{
				using SqliteCommand display = connection.CreateCommand();
				display.Transaction = transaction;
				display.CommandText = "INSERT INTO cn115_character_title_slot(character_id,slot_index,item_id,placed_at) VALUES($c,$slot,$i,$now) ON CONFLICT(character_id,slot_index) DO UPDATE SET item_id=excluded.item_id,placed_at=excluded.placed_at";
				display.Parameters.AddWithValue("$c", character);
				display.Parameters.AddWithValue("$slot", oldDisplay);
				display.Parameters.AddWithValue("$i", occupant.Value.Item);
				display.Parameters.AddWithValue("$now", now);
				display.ExecuteNonQuery();
			}
		}
		// C405 and book-to-equipment C404 share this transaction. A selected appearance
		// cannot survive removal of its last valid canonical instance.
		reconcileAppearance?.Invoke(connection, transaction, character);
		var outcome = new Cn115TitleMoveOutcomeCandidate(
			Applied: true,
			Reason: exchanged ? "exchanged-equipment" : "moved-out",
			SlotOccupied: false,
			ItemId: source.Value.Item,
			SourceSpace: BookSpace,
			SourceSlot: sourceSlot,
			DestinationSpace: space,
			DestinationSlot: destinationSlot,
			DisplaySlot: -1);
		if (allowEquipmentSwap)
		{
			using SqliteCommand receipt = connection.CreateCommand();
			receipt.Transaction = transaction;
			receipt.CommandText = "INSERT INTO cn115_title_move_receipt(character_id,operation_key,request_hash,outcome) VALUES($c,$k,$h,$o)";
			receipt.Parameters.AddWithValue("$c", character);
			receipt.Parameters.AddWithValue("$k", operationKey!);
			receipt.Parameters.AddWithValue("$h", requestHash!);
			receipt.Parameters.AddWithValue("$o", JsonSerializer.Serialize(outcome));
			receipt.ExecuteNonQuery();
		}
		ensureCurrentSelection?.Invoke();
		if ((allowEquipmentSwap || expectedManualItem.HasValue) && Cn115ItemExpiration.IsExpired(source.Value.State, null, CurrentTime, NeverExpire))
			return Cn115TitleMoveOutcomeCandidate.Reject("equipment source expired before commit");
		transaction.Commit();
		return outcome;
	}


	private static bool ValidExchangeInstance(Row row) => row.State.Length == 212
		&& BinaryPrimitives.ReadUInt16LittleEndian(row.State) == row.Slot
		&& BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(2)) == (uint)row.Item;

	private static int EmptyTemporaryBookSlot(SqliteConnection connection, SqliteTransaction transaction, long character)
	{
		using SqliteCommand query = connection.CreateCommand();
		query.Transaction = transaction;
		query.CommandText = "SELECT slot FROM character_item WHERE character_id=$c AND space=100 ORDER BY slot DESC";
		query.Parameters.AddWithValue("$c", character);
		using SqliteDataReader reader = query.ExecuteReader();
		int candidate = MaxSlot;
		while (reader.Read())
		{
			int occupied = reader.GetInt32(0);
			if (occupied < candidate) return candidate;
			if (occupied == candidate) candidate--;
		}
		return candidate;
	}

	/// <summary>
	/// The CN115 client can retain an old destination index above the active equipment-bag capacity.
	/// Do not create an invisible item row there: when a 405 asks for such a destination, select the
	/// first empty slot inside this character's actual configured bag range and echo that committed
	/// destination in the reply. Expansion is character-specific and is the same 0/8/16/24 value
	/// sent in the space-0 inventory snapshot.
	/// </summary>
	private static int EffectiveBagLastSlot(SqliteConnection connection, SqliteTransaction transaction, long character)
	{
		using SqliteCommand query = connection.CreateCommand();
		query.Transaction = transaction;
		query.CommandText = "SELECT COALESCE((SELECT expansion FROM character_inventory_capacity WHERE character_id=$c),0), COALESCE((SELECT MAX(slot) FROM character_item WHERE character_id=$c AND space=$s),0)";
		query.Parameters.AddWithValue("$c", character);
		query.Parameters.AddWithValue("$s", Cn115TitleSlots.BagSpace);
		using SqliteDataReader reader = query.ExecuteReader();
		if (!reader.Read())
		{
			return Cn115TitleSlots.BagLastSlot;
		}
		int expansion = Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture);
		int highestStoredBagSlot = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
		if (expansion < 0 || expansion > 24 || expansion % 8 != 0)
		{
			expansion = 0;
		}
		int purchasedLastSlot = Cn115TitleSlots.BagLastSlot + expansion;
		// V10 character inventories already contain persisted space-0 rows beyond the nominal
		// 64-slot base range (e.g. reserved/legacy inventory rows at 121+). Those occupied rows
		// are evidence that the client/server has previously used the higher range, so a valid
		// empty stale destination like slot 81 must remain 81 instead of being silently moved to
		// slot 11. Never permit values outside the protocol's int16 book/inventory ceiling.
		return Math.Min(Cn115TitleMoveCandidateStore.MaxSlot, Math.Max(purchasedLastSlot, highestStoredBagSlot));
	}

	private static int FirstEmptyBagSlot(SqliteConnection connection, SqliteTransaction transaction, long character, int bagLastSlot)
	{
		HashSet<int> occupied = new();
		using (SqliteCommand query = connection.CreateCommand())
		{
			query.Transaction = transaction;
			query.CommandText = "SELECT slot FROM character_item WHERE character_id=$c AND space=$s AND slot BETWEEN $first AND $last";
			query.Parameters.AddWithValue("$c", character);
			query.Parameters.AddWithValue("$s", Cn115TitleSlots.BagSpace);
			query.Parameters.AddWithValue("$first", Cn115TitleSlots.BagFirstSlot);
			query.Parameters.AddWithValue("$last", bagLastSlot);
			using SqliteDataReader reader = query.ExecuteReader();
			while (reader.Read())
			{
				occupied.Add(reader.GetInt32(0));
			}
		}
		for (int candidate = Cn115TitleSlots.BagFirstSlot; candidate <= bagLastSlot; candidate++)
		{
			if (!occupied.Contains(candidate))
			{
				return candidate;
			}
		}
		return -1;
	}

	private bool IsTitleSource(int itemId, out string reason)
	{
		try
		{
			if (titleCatalog is not { Available: true })
			{
				reason = "title catalog unavailable; source item not applied";
				return false;
			}
			if (titleCatalog.Find(itemId) is null)
			{
				reason = $"source item {itemId} is not a PVF title";
				return false;
			}
			reason = string.Empty;
			return true;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			reason = $"title catalog unavailable: {ex.GetType().Name}";
			return false;
		}
	}

	private bool IsManualStorageSource(int itemId, int category, int index, out string reason)
	{
		try
		{
			if (itemId > 0 && category == PvfTitleCollectionCatalog.EventCategory
				&& manualStorageSlot?.Invoke((uint)itemId, category, index) == true)
			{
				reason = string.Empty;
				return true;
			}
			reason = $"manual title cell rejected item={itemId} category={category} index={index}";
			return false;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			reason = $"manual title cell policy unavailable: {ex.GetType().Name}";
			return false;
		}
	}

	/// <summary>兼容展示栏：已有行沿用（不顶掉玩家摆好的位置），否则第一个空槽（0..Capacity-1）；满栏 -1。</summary>
	private int CompatDisplaySlot(SqliteConnection connection, SqliteTransaction transaction, long character, int itemId)
	{
		HashSet<int> used = new();
		using (SqliteCommand query = connection.CreateCommand())
		{
			query.Transaction = transaction;
			query.CommandText = "SELECT slot_index, item_id FROM cn115_character_title_slot WHERE character_id=$c";
			query.Parameters.AddWithValue("$c", character);
			using SqliteDataReader reader = query.ExecuteReader();
			while (reader.Read())
			{
				int slot = reader.GetInt32(0);
				if (reader.GetInt32(1) == itemId && slot >= 0 && slot < Capacity)
				{
					return slot;
				}
				used.Add(slot);
			}
		}
		for (int candidate = 0; candidate < Capacity; candidate++)
		{
			if (!used.Contains(candidate))
			{
				return candidate;
			}
		}
		return -1;
	}

	private readonly record struct Row(long Instance, int Item, int Space, int Slot, byte[] State);

	private static Row? ReadRow(SqliteConnection connection, SqliteTransaction transaction, long character, int space, int slot)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT instance_id, item_id, state FROM character_item WHERE character_id=$c AND space=$space AND slot=$slot";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$space", space);
		command.Parameters.AddWithValue("$slot", slot);
		using SqliteDataReader reader = command.ExecuteReader();
		if (!reader.Read())
		{
			return null;
		}
		return new Row(reader.GetInt64(0), reader.GetInt32(1), space, slot, (byte[])reader.GetValue(2));
	}

	/// <summary>
	/// 行搬家。与 SqliteInventoryStore.Relocate / Cn115TitleBookStore.MoveToBag 同一写法：
	///   · state 第 0..1 字节就是 slot（int16 小端），改了 slot 列就必须同时改 state（否则客户端按 state 摆格）；
	///   · WHERE 带旧 (space,slot,state) + NOT EXISTS(目标格) ⇒ 并发下要么搬成、要么 0 行（绝不写出两行同格）。
	/// </summary>
	private static int RelocateRow(SqliteConnection connection, SqliteTransaction transaction, long character, Row row, int space, int slot)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		if (row.State.Length >= 2)
		{
			byte[] next = (byte[])row.State.Clone();
			BinaryPrimitives.WriteInt16LittleEndian(next, (short)slot);
			command.CommandText = """
				UPDATE character_item SET space=$space, slot=$slot, state=$next
				WHERE character_id=$c AND instance_id=$instance AND item_id=$item
				  AND space=$oldSpace AND slot=$oldSlot AND state=$old
				  AND NOT EXISTS(SELECT 1 FROM character_item WHERE character_id=$c AND space=$space AND slot=$slot)
				""";
			command.Parameters.AddWithValue("$next", next);
			command.Parameters.AddWithValue("$old", row.State);
		}
		else
		{
			// state 短于 2 字节：只改列，不去补一个客户端语义未证的 state。
			command.CommandText = """
				UPDATE character_item SET space=$space, slot=$slot
				WHERE character_id=$c AND instance_id=$instance AND item_id=$item
				  AND space=$oldSpace AND slot=$oldSlot
				  AND NOT EXISTS(SELECT 1 FROM character_item WHERE character_id=$c AND space=$space AND slot=$slot)
				""";
		}
		command.Parameters.AddWithValue("$space", space);
		command.Parameters.AddWithValue("$slot", slot);
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$instance", row.Instance);
		command.Parameters.AddWithValue("$item", row.Item);
		command.Parameters.AddWithValue("$oldSpace", row.Space);
		command.Parameters.AddWithValue("$oldSlot", row.Slot);
		return command.ExecuteNonQuery();
	}

	private static bool CharacterExists(SqliteConnection connection, SqliteTransaction transaction, long account, long character)
	{
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$c AND account_id=$a)";
		command.Parameters.AddWithValue("$c", character);
		command.Parameters.AddWithValue("$a", account);
		return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
	}
}

/// <summary>
/// 404/405 的 unverified candidate 执行体（对应 0x112b160-0x112ba82）：解析 5 个 u32 → 硬校验 → 搬家 → 回显四元组。
/// 失败一律「只记日志、不回包」（spec §2.4：unverified candidate 用 throw，客户端什么也收不到）。
/// </summary>
public static class Cn115TitleMoveCandidate
{
	private readonly record struct SlotCandidate(int Category, int Index, string Source, ITitleCollectionSlotReservation? Reservation = null);

	
	public const byte Category = 1;

	/// <summary>放进称号簿（spec §2.3）。</summary>
	public const ushort IntoBookOp = 404;

	/// <summary>从称号簿取出（spec §2.3）。</summary>
	public const ushort OutOfBookOp = 405;

	/// <summary>5 个 u32 = 20B 就能解；实测帧体 32B（后面 3 个 u32 是 0），多的字节不参与判断。</summary>
	public const int MinimumBodyBytes = 20;

	/// <summary>分类数 = 5（etc/titlebook.etc 的 general/specific/pvp/despair/event），spec §3 的 0x112bc4e 硬校验。</summary>
	public const int MaxCategory = 4;

	public const string LogTag = "TITLE-CANDIDATE";

	/// <summary>spec §2.1：5 个 u32 依次是 space / slot / owner / category / index。</summary>
	public static Cn115TitleMoveRequestCandidate Parse(ReadOnlySpan<byte> body, ushort op)
	{
		if (body.Length < MinimumBodyBytes)
		{
			throw new InvalidDataException($"title wire-110 body is {body.Length}B, needs >= {MinimumBodyBytes}B (5 x u32)");
		}
		return new Cn115TitleMoveRequestCandidate(
			op,
			BinaryPrimitives.ReadInt32LittleEndian(body.Slice(0, 4)),
			BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4, 4)),
			BinaryPrimitives.ReadInt32LittleEndian(body.Slice(8, 4)),
			BinaryPrimitives.ReadInt32LittleEndian(body.Slice(12, 4)),
			BinaryPrimitives.ReadInt32LittleEndian(body.Slice(16, 4)));
	}

	/// <summary>
	/// spec §2.4 的硬校验（逐条带地址）。返回非 null = 拒绝（unverified candidate 里这一支是 throw，不回包）。
	/// </summary>
	public static string? Validate(Cn115TitleMoveRequestCandidate request)
	{
		if (request.Op is not (IntoBookOp or OutOfBookOp))
		{
			// 0x112b1b7：op ∉ {404,405}。本类只被这两个号调到，留着是给宿主写错时的兜底。
			return $"op {request.Op} is not 404/405";
		}
		if (request.Space is not (Cn115TitleSlots.BagSpace or Cn115TitleSlots.EquipSpace))
		{
			// 0x112b250..0x112b25b `cmp ecx,3`：space 只允许 0 或 3。
			return $"space={request.Space} not in {{0,3}}";
		}
		if (request.Slot < 0 || request.Slot > Cn115TitleMoveCandidateStore.MaxSlot)
		{
			// 0x112b334 `cmp eax,0x7fff; ja`。
			return $"slot={request.Slot} outside 0..{Cn115TitleMoveCandidateStore.MaxSlot}";
		}
		if (request.Space == Cn115TitleSlots.BagSpace && request.Slot < Cn115TitleSlots.BagFirstSlot)
		{
			// 0x112b347 `cmp eax,9; jl`：0..8 不是普通背包格。
			return $"bag slot={request.Slot} < {Cn115TitleSlots.BagFirstSlot}";
		}
		if (request.Op == IntoBookOp && request.Space == Cn115TitleSlots.BagSpace && request.Slot > Cn115TitleSlots.BagLastSlot)
		{
			// 404 must name an owned source slot inside the current equipment-bag range.
			// For 405, OutOfBook remaps a stale/high destination to an empty in-range bag slot.
			return $"bag slot={request.Slot} > capacity {Cn115TitleSlots.BagLastSlot}";
		}
		if (request.Space == Cn115TitleSlots.EquipSpace && request.Slot != Cn115TitleSlots.TitleSlot)
		{
			// 0x112b365 `cmp eax,0xd; jne`：space=3 只有槽 13（身上已装备的称号位）。
			return $"equip space slot={request.Slot} must be {Cn115TitleSlots.TitleSlot}";
		}
		if (request.Category < 0 || request.Category > MaxCategory)
		{
			// 0x112bc4e（分类数硬校验的同源规则）：本服 5 个分类。
			return $"category={request.Category} outside 0..{MaxCategory}";
		}
		if (Cn115TitleMoveCandidateStore.BookSlot(request.Category, request.Index) < 0)
		{
			// 0x112b130 之后：cat*4096+idx 必须落进 int16 正区间（≤0x7fff）。
			return $"index={request.Index} makes book slot outside 0..{Cn115TitleMoveCandidateStore.MaxSlot}";
		}
		if (request.Op == IntoBookOp && request.Space == Cn115TitleSlots.BagSpace
			&& request.Category != PvfTitleCollectionCatalog.EventCategory)
		{
			return $"manual title collection requires event category={PvfTitleCollectionCatalog.EventCategory}";
		}
		return null;
	}

	




	public static string? ValidateOwner(int owner, long character, int itemId)
	{
		if (owner == 0 || owner == character || (itemId > 0 && owner == itemId))
		{
			return null;
		}
		return $"owner={owner} is neither the character ({character}) nor the item ({itemId})";
	}

	/// <summary>
	/// 回包 body。Echo4（默认）= 4×u32 四元组（本服客户端 0x4FB6600 读法，16B）；
	/// Record = unverified candidate 记录原样 24B（u16 op@0 + u8/u16/u8/u16@0x10，见 spec §2.6）。
	/// 两个形状里「源(space,slot) + 目标(space,slot)」的顺序都不变，404/405 靠方向区分。
	/// </summary>
	public static byte[] Body(Cn115TitleReplyShapeCandidate shape, ushort op, Cn115TitleMoveOutcomeCandidate outcome)
	{
		if (shape == Cn115TitleReplyShapeCandidate.Record)
		{
			byte[] record = new byte[24];
			BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(0, 2), op);
			record[16] = (byte)outcome.SourceSpace;
			BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(18, 2), (ushort)outcome.SourceSlot);
			record[20] = (byte)outcome.DestinationSpace;
			BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(22, 2), (ushort)outcome.DestinationSlot);
			return record;
		}
		byte[] body = new byte[16];
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), outcome.SourceSpace);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4, 4), outcome.SourceSlot);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8, 4), outcome.DestinationSpace);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12, 4), outcome.DestinationSlot);
		return body;
	}

	/// <summary>
	/// Ordinary404 consumes (source container, source slot, destination category/index).
	/// Book→equipment404 and405 consume (destination container/slot, source category/index).
	/// Canonical space=100 and its compound slot are storage-only coordinates;
	/// they are never the source/destination echo expected by the client.
	/// </summary>
	public static byte[] ClientReplyBody(Cn115TitleReplyShapeCandidate shape, ushort op, Cn115TitleMoveRequestCandidate request, Cn115TitleMoveOutcomeCandidate outcome)
	{
		bool equippedWithdrawal = op == IntoBookOp
			&& outcome.SourceSpace == Cn115TitleMoveCandidateStore.BookSpace
			&& outcome.DestinationSpace == Cn115TitleSlots.EquipSpace;
		if (op == IntoBookOp && !equippedWithdrawal)
		{
			int category = outcome.DestinationSlot / Cn115TitleMoveCandidateStore.CategoryStride;
			int index = outcome.DestinationSlot % Cn115TitleMoveCandidateStore.CategoryStride;
			if (outcome.DestinationSpace != Cn115TitleMoveCandidateStore.BookSpace
				|| outcome.SourceSpace != Cn115TitleSlots.BagSpace || outcome.SourceSlot < Cn115TitleSlots.BagFirstSlot
				|| category != PvfTitleCollectionCatalog.EventCategory || index < 0
				|| category != request.Category || index != request.Index)
			{
				throw new InvalidDataException("Invalid title placement reply fields");
			}
			byte[] reply = new byte[16];
			BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(0, 4), outcome.SourceSpace);
			BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(4, 4), outcome.SourceSlot);
			BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(8, 4), category);
			BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(12, 4), index);
			return reply;
		}
		if (op == OutOfBookOp || equippedWithdrawal)
		{
			int category = outcome.SourceSlot / Cn115TitleMoveCandidateStore.CategoryStride;
			int index = outcome.SourceSlot % Cn115TitleMoveCandidateStore.CategoryStride;
			if (outcome.SourceSpace != Cn115TitleMoveCandidateStore.BookSpace
				|| category is < 0 or > MaxCategory || index < 0
				|| outcome.DestinationSpace is not (Cn115TitleSlots.BagSpace or Cn115TitleSlots.EquipSpace)
				|| outcome.DestinationSlot < 0 || outcome.DestinationSlot > Cn115TitleMoveCandidateStore.MaxSlot)
			{
				throw new InvalidDataException("Invalid title withdrawal reply fields");
			}
			byte[] reply = new byte[16];
			BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(0, 4), outcome.DestinationSpace);
			BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(4, 4), outcome.DestinationSlot);
			BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(8, 4), category);
			BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(12, 4), index);
			return reply;
		}
		return Body(shape, op, outcome);
	}

	/// <summary>
	/// 404/405 的统一入口（body 已用会话密钥解开）。两个宿主：Cn115TitleBookHandler（404）与
	/// <see cref="Cn115TitleMoveCandidateHandler"/>（405）。
	/// </summary>
	public static async Task HandleAsync(
		ushort op,
		GameConnectionState connection,
		long accountId,
		long characterId,
		byte[] body,
		Cn115TitleMoveCandidateStore store,
		IProtocolLog log,
		CancellationToken ct,
		Cn115TitleInventoryProjection? inventoryProjection = null,
		Cn115TitleOperationSelection? operation = null,
		ushort? requestSequence = null)
	{
		operation ??= Cn115TitleOperationSelection.Capture(connection, accountId, characterId);
		using CancellationTokenSource selection = CancellationTokenSource.CreateLinkedTokenSource(ct, connection.Disconnected, operation.Selection.Cancellation);
		ct = selection.Token;
		operation.EnsureCurrent(ct);
		Cn115TitleMoveCandidateOptions options = Cn115TitleMoveCandidateOptions.FromEnvironment();
		if (body.Length < MinimumBodyBytes)
		{
			log.Write(ProtocolLogLevel.Warn, LogTag, $"op={op} body={body.Length}B < {MinimumBodyBytes}B (5 x u32); not applied", connection.ConnectionId);
			return;
		}
		Cn115TitleMoveRequestCandidate request = Parse(body, op);
        // 56.2.17.0 builder 0x14330CCD0, writes 0x14330D2B7..0x14330D32A:
        // bag=0, bag slot, source template, bank category, cell. Other branches stay disabled.
        if (options.Enabled && (body.Length is not (MinimumBodyBytes or 24 or 32)
            || body.AsSpan(MinimumBodyBytes).IndexOfAnyExcept((byte)0) >= 0
            || request.Space != Cn115TitleSlots.BagSpace || request.Owner <= 0
            || request.Category != PvfTitleCollectionCatalog.EventCategory
            || request.Slot > Cn115TitleSlots.BagLastSlot || inventoryProjection is null
            || Cn115TitleReplies.Catalog?.IsManualStorageSlot((uint)request.Owner, request.Category, request.Index) != true))
        {
            log.Write(ProtocolLogLevel.Warn, LogTag, $"op={op} rejected outside manual bag profile", connection.ConnectionId);
            return;
        }
		bool equippedWithdrawal = op == IntoBookOp && request.Space == Cn115TitleSlots.EquipSpace && request.Slot == Cn115TitleSlots.TitleSlot;
		bool intoBook = op == IntoBookOp && !equippedWithdrawal;
		string direction = intoBook ? "into-book" : equippedWithdrawal ? "book-to-equipment" : "out-of-book";
		log.Write(
			ProtocolLogLevel.Info,
			LogTag,
			$"op={op} dir={direction} character={characterId} space={request.Space} slot={request.Slot} owner={request.Owner} category={request.Category} index={request.Index} shape={options.Shape} slotSource={options.SlotSource} body={body.Length}B",
			connection.ConnectionId);
		if (Validate(request) is { } invalid)
		{
			// spec §2.4：失败 throw、不回包。这里只留痕 —— 回一个猜测的错误码比不回更糟。
			log.Write(ProtocolLogLevel.Warn, LogTag, $"op={op} rejected: {invalid}; no reply (spec §2.4 throws)", connection.ConnectionId);
			return;
		}
		// 写权限仍是 DFO_TITLE_APPLY（与旧路径同一个安全闸）。apply=0 时只解析、只落日志。
		if (!Cn115TitleBookOptions.FromEnvironment(forBagMoves: options.Enabled).Apply)
		{
			log.Write(ProtocolLogLevel.Info, LogTag, $"op={op} observed-only({Cn115TitleBookOptions.ApplyVariable}=0); nothing written", connection.ConnectionId);
			return;
		}
		if (connection.Cn115KeyMaterial is not { Length: 334 })
		{
			// 发不出去就别改库（旧路径同一条铁律：库改了客户端没收到 = 玩家「点了没反应」而存档已变）。
			log.Write(ProtocolLogLevel.Warn, LogTag, $"op={op} not applied: no-cn115-key-material (reply would be undeliverable)", connection.ConnectionId);
			return;
		}
		operation.EnsureCurrent(ct);
		long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		int itemId = intoBook ? store.PeekSourceItem(accountId, characterId, request.Space, request.Slot) : 0;
        if (options.Enabled && intoBook && itemId != request.Owner) return;
		if (intoBook && ValidateOwner(request.Owner, characterId, itemId) is { } ownerInvalid)
		{
			log.Write(ProtocolLogLevel.Warn, LogTag, $"op={op} rejected: {ownerInvalid}; nothing written", connection.ConnectionId);
			return;
		}
		Cn115TitleMoveOutcomeCandidate outcome = Cn115TitleMoveOutcomeCandidate.Reject("no-candidate");
		foreach (SlotCandidate candidate in Candidates(request, itemId, intoBook ? options.SlotSource : Cn115TitleSlotSourceCandidate.Client))
		{
			using (candidate.Reservation)
			{
				operation.EnsureCurrent(ct);
				outcome = intoBook
					? store.IntoBook(accountId, characterId, request.Space, request.Slot, candidate.Category, candidate.Index, now,
						allowEquipSource: false, expectedSourceItemId: itemId, ensureCurrentSelection: () => operation.EnsureCurrent(ct))
					: store.OutOfBook(accountId, characterId, request.Space, request.Slot, candidate.Category, candidate.Index, now,
						expectedDestinationItemId: equippedWithdrawal ? request.Owner : null,
						allowEquipmentSwap: equippedWithdrawal, ensureCurrentSelection: () => operation.EnsureCurrent(ct),
						operationKey: equippedWithdrawal && requestSequence is { } seq ? operation.RequestKey(seq) : null,
						requestIdentity: equippedWithdrawal ? body.AsSpan(0, MinimumBodyBytes).ToArray() : null,
                        expectedManualItem: options.Enabled ? request.Owner : null);
				if (outcome.Applied)
				{
					candidate.Reservation?.Commit();
					log.Write(
						ProtocolLogLevel.Info,
						LogTag,
						$"op={op} applied slotSource={candidate.Source} category={candidate.Category} index={candidate.Index} item={outcome.ItemId} src=({outcome.SourceSpace},{outcome.SourceSlot}) dst=({outcome.DestinationSpace},{outcome.DestinationSlot}) display={outcome.DisplaySlot} reason={outcome.Reason}",
						connection.ConnectionId);
					break;
				}
				log.Write(
					ProtocolLogLevel.Warn,
					LogTag,
					$"op={op} candidate rejected slotSource={candidate.Source} category={candidate.Category} index={candidate.Index}: {outcome.Reason}",
					connection.ConnectionId);
				if (!outcome.SlotOccupied)
				{
					break;
				}
			}
		}
		if (!outcome.Applied)
		{
			// spec §2.5：写失败不回落包。客户端这次操作等于没发生（库里也一行没动）。
			log.Write(ProtocolLogLevel.Warn, LogTag, $"op={op} sent=0 reason=not-applied ({outcome.Reason})", connection.ConnectionId);
			return;
		}
		try
		{
			byte[] reply = ClientReplyBody(options.Shape, op, request, outcome);
            Func<bool> projectionCurrent = operation.IsCurrent;
			operation.EnsureCurrent(ct);
			if (intoBook)
			{
				// Actual344 bankB(mode0)→404 refreshes either active bank to owned state, without346.
				// Do not preseed A:404 must move the original bag instance into an empty A destination.
				int category = outcome.DestinationSlot / Cn115TitleMoveCandidateStore.CategoryStride;
                var entries = Cn115TitleSync.CanonicalOwnedEntries(store, accountId, characterId)
                    .Where(entry => entry.Category == category).ToArray();
                if (outcome.OwnedInstance <= 0 || !entries.Any(entry => entry.Instance == outcome.OwnedInstance
                    && entry.Slot == outcome.DestinationSlot && entry.ItemId == (uint)outcome.ItemId))
                {
                    log.Write(ProtocolLogLevel.Warn, LogTag, "committed=1 preseed=0 reason=missing-exact-owned-instance", connection.ConnectionId);
                    return;
                }
                projectionCurrent = () => !ct.IsCancellationRequested && operation.IsCurrent()
                    && Cn115TitleSync.OwnedSnapshotCurrent(store, accountId, characterId, category, entries);
				operation.EnsureCurrent(ct);
				bool preseedSent = await Cn115TitleReplies.TrySendAsync(connection, Cn115TitleReplies.BatchOpCodeValue,
					Cn115TitleReplies.OwnedBatch(category, entries, bank: 1), "TITLE-CANDIDATE-PRESEED-BATCH-B", log, ct,
					Cn115TitleReplies.EntryCategory, projectionCurrent).ConfigureAwait(false);
                if (!preseedSent) return; // Never send native404 without its required current bankB projection.
            }
			operation.EnsureCurrent(ct);
			// C404's native consumer performs a swap, not an idempotent assignment. Never repeat
			// that command on a receipt replay (especially equal-item distinct instances).
			// Rebuild authoritative equipment/category projections instead, including ACK-loss retry.
			if (outcome.Reason != "replayed-equipment")
            {
                bool replySent = await Cn115TitleReplies.TrySendAsync(connection, op, reply, "TITLE-CANDIDATE-REPLY", log, ct, Category, projectionCurrent).ConfigureAwait(false);
                if (intoBook && !replySent) return;
            }
			operation.EnsureCurrent(ct);
			if (inventoryProjection is not null)
			{
				await inventoryProjection.SendAsync(connection, accountId, characterId,
					outcome.SourceSpace == Cn115TitleSlots.EquipSpace || outcome.DestinationSpace == Cn115TitleSlots.EquipSpace, ct, operation)
					.ConfigureAwait(false);
			}
			operation.EnsureCurrent(ct);
			if (!intoBook)
			{
				// 405 commits a move out of canonical space=100. Refresh this category from the
				// post-commit canonical rows so the moved item is no longer projected in the page.
				int category = outcome.SourceSlot / Cn115TitleMoveCandidateStore.CategoryStride;
				await Cn115TitleSync.RefreshCanonicalCategoryAsync(connection, store, characterId, category, log, ct, selection: operation.Selection, isCurrent: operation.IsCurrent)
					.ConfigureAwait(false);
			}
			operation.EnsureCurrent(ct);
		}
		catch (OperationCanceledException) when (!operation.IsCurrent())
		{
			log.Write(ProtocolLogLevel.Info, LogTag, $"op={op} character={characterId} committed=1 projection=stopped reason=stale-selection", connection.ConnectionId);
		}
	}

	/// <summary>
	/// The request names the only candidate. Legacy Auto/CatalogFirst settings must not move
	/// a manually collected title into an achievement cell or silently change an occupied target.
	/// Withdrawals also keep their requested source coordinate.
	/// </summary>
	private static IEnumerable<SlotCandidate> Candidates(Cn115TitleMoveRequestCandidate request, int itemId, Cn115TitleSlotSourceCandidate slotSource)
	{
		yield return new SlotCandidate(request.Category, request.Index, "client");
	}

}

/// <summary>Binds one title operation to its original authenticated character selection.</summary>
public sealed class Cn115TitleOperationSelection
{
	private readonly GameConnectionState connection;
	private readonly long account;
	private readonly long character;
	private readonly string? sessionToken;
	private readonly byte[]? keys;
	public Cn115TitleSync.SelectionToken Selection { get; }
	private sealed class RequestNamespace
	{
		public readonly object Gate = new();
		public long Epoch;
		public object? Token;
		public object? Keys;
		public string Namespace = Guid.NewGuid().ToString("N");
	}
	private static readonly ConditionalWeakTable<GameConnectionState, RequestNamespace> RequestNamespaces = new();

	/// <summary>
	/// A reused u16 in the same selection is a replay/conflict, never an unqualified new exchange.
	/// Full-cycle sequence reuse remains a protocol-generation follow-up; it cannot flip same-ID instances.
	/// </summary>
	public string RequestKey(ushort sequence)
	{
		var current = RequestNamespaces.GetValue(connection, _ => new RequestNamespace());
		lock (current.Gate)
		{
			if (current.Epoch != Selection.Epoch || !ReferenceEquals(current.Token, sessionToken) || !ReferenceEquals(current.Keys, keys))
			{
				current.Epoch = Selection.Epoch; current.Token = sessionToken; current.Keys = keys;
				current.Namespace = Guid.NewGuid().ToString("N");
			}
			return $"title404:{current.Namespace}:{sequence}";
		}
	}

	private Cn115TitleOperationSelection(GameConnectionState connection, long account, long character)
	{
		this.connection = connection;
		this.account = account;
		this.character = character;
		sessionToken = connection.Session.Token;
		keys = connection.Cn115KeyMaterial;
		Selection = Cn115TitleSync.CaptureSelection(connection);
	}

	public static Cn115TitleOperationSelection Capture(GameConnectionState connection, long account, long character)
		=> new(connection, account, character);

	public bool IsCurrent() => keys is { Length: 334 }
		&& ReferenceEquals(keys, connection.Cn115KeyMaterial)
		&& ReferenceEquals(sessionToken, connection.Session.Token)
		&& Cn115TitleSync.IsCurrentSelection(connection, account, character, Selection);

	/// <summary>Recheck this operation at the actual serialized writer boundary.</summary>
	public async Task SendAsync(ReadOnlyMemory<byte> packet, string label, CancellationToken ct)
	{
		EnsureCurrent(ct);
		if (connection.Sink is IGuardedPacketSink guarded)
		{
			if (!await guarded.SendGuardedAsync(packet, label, IsCurrent, ct).ConfigureAwait(false))
				throw new OperationCanceledException("Title operation invalidated before serialized send", Selection.Cancellation);
		}
		else
		{
			await connection.Sink.SendAsync(packet, label, ct).ConfigureAwait(false);
		}
		EnsureCurrent(ct);
	}

	public void EnsureCurrent(CancellationToken ct)
	{
		ct.ThrowIfCancellationRequested();
		if (!IsCurrent()) throw new OperationCanceledException("Title operation selection is no longer current", Selection.Cancellation);
	}
}

/// <summary>
/// 405（取出）处理器。unverified candidate 里 404/405 是同一个执行体（0x112b160）、同一个 async 驱动器
/// （0x1536250），所以这里只做「帧解开 → 交给 Cn115TitleMoveCandidate.HandleAsync」。
/// 固定基线仅在 DFO_TITLE_MOVE_CANDIDATE=bag56 时注册，写入另受 DFO_TITLE_APPLY 控制。
/// </summary>
public sealed class Cn115TitleMoveCandidateHandler(
	Cn115TitleMoveCandidateStore store,
	ICharacterStore characters,
	IProtocolLog log,
	ushort opcode,
	Cn115TitleInventoryProjection? inventoryProjection = null) : IGameMessageHandler
{
	public byte Category => Cn115TitleMoveCandidate.Category;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Disconnected.IsCancellationRequested || connection.Session.State < SessionState.CharacterSelected)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-CANDIDATE", $"op={opcode} dropped: session state={connection.Session.State}, character not selected", connection.ConnectionId);
			return;
		}
		if (connection.Session.AccountId is not long accountId || connection.Session.SelectedCharacterId is not long characterId)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-CANDIDATE", $"op={opcode} dropped: session has no account/character identity", connection.ConnectionId);
			return;
		}
		Cn115TitleOperationSelection operation = Cn115TitleOperationSelection.Capture(connection, accountId, characterId);
		operation.EnsureCurrent(ct);
		if (characters.Find(accountId, characterId) is null)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-CANDIDATE", $"op={opcode} dropped: character={characterId} not found for account={accountId}", connection.ConnectionId);
			return;
		}
		byte[] body;
		try
		{
			body = Cn115AvatarFamilyWire.OpenBody(connection, opcode, frame.Span);
		}
		catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-CANDIDATE", $"op={opcode} body could not be opened: {ex.Message}", connection.ConnectionId);
			return;
		}
		operation.EnsureCurrent(ct);
		await Cn115TitleMoveCandidate.HandleAsync(opcode, connection, accountId, characterId, body, store, log, ct, inventoryProjection, operation).ConfigureAwait(continueOnCapturedContext: false);
	}
}
