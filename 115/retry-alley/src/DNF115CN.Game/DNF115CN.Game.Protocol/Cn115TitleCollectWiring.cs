using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/*
 * ============================================================================
 * 称号簿 / 收集箱的「装配点」——把两个原本没人调用的子系统接进派发链
 * ============================================================================
 * 为什么是这个文件：
 *   宿主分发壳只读，装配只能落在可编译的 handler 数组（本文件）
 *   ② rebuild\bridge 的 Harmony。本文件走 ①，与 Cn115AuctionRegistration 同一模式：
 *   GameDispatcher.cs 里只多一行 Attach 链 + 一行未知帧观测，不新增别的改动。
 *
 * 装配事实（改前审计）：Gn115TitleBook / Cn115CollectBoxes 全仓被引用数 = 0，
 *   即「编译 0 error、类能跑、玩家点了没反应」的典型孤儿。
 *
 * 回包策略（铁律：形状未证实不拍死，A→B→C 一次只改一个变量）：
 *   客户端对 S2C (1,404) 有两条注册（rebuild\client_s2c\evidence\reg_sites_v2.json）：
 *     cat0 表 handler = 0x5001510（cat 0 = 通知表）
 *     alt  表 handler = 0x4FB6600（alt 表 = cat 1 = 应答表）
 *   本次用 capstone 逐条复核（tools\handler_dump.py）：
 *     0x4FB6600：test dl,dl → 非零时连读 4 个 U32（0x40/0x48/0x68/0x44）；
 *                [0x40]==0 走「按 [0x68] 作下标取槽表 + 写 [0x48]/[0x44]」的成功支；
 *                [0x40]==3 走另一条同样的表下标支；其余落到 0x4FB6848 的通用支。
 *                ⇒ B 形状 = 4×u32（code, item, slot, extra），category 必须是 1。
 *     0x5001510：先读 U8 + U16，随后两条支路都要 U16 命中一个进程内全局配置值，
 *                否则直接 ret。⇒ C 形状 = u8+u16(+u32)，category 必须是 0，
 *                静态看「U16 对不上就什么也不做」——留作最后一档验证，不作为主路。
 *   三档由 DFO_TITLE_REPLY=A|B|C 切换，默认 A（不发），每次发送都落 TITLE-REPLY 行。
 *
 * 收集箱：当前没有锁定 C2S opcode 的 CN115 客户端证据，因此默认不注册收集箱 handler。
 *   DFO_COLLECT_RAW=1（默认 1）只观察未识别 C2S 帧；不存在默认/临时 opcode 号段。
 *   只有后续经客户端、PVF 与服务端证据锁定后，才允许通过 DFO_COLLECT_OPS 明确配置号。
 *   DFO_COLLECT_FIELDS=... 仅在 opcode 与帧体布局完成锁定后使用。
 *   S2C 一律不发（收集箱回包布局零证据），日志写 COLLECT-NOREPLY 说明原因，
 *   宁可面板空着也不发一个可能 0xC0000005 的帧。
 * ============================================================================
 */

/// <summary>称号簿回包档位。A=不发（基线）／B=cat1 4×u32（0x4FB6600 形状）／C=cat0 u8+u16（0x5001510 形状）。</summary>
public enum Cn115TitleReplyMode
{
	None = 0,
	AltFourWords = 1,
	Cat0Tagged = 2,
	// D 档：把客户端发来的 C2S body 原样回显（category 1 / op 404）。
	// 理由是 DNF 里不少「对话式」操作就是 echo-ack；A/B/C 三档客户端分别表现为
	// 无反应 / 弹「未知错误」/ 无反应，说明它要的形状不在前三档。
	Echo = 3,
	// B1/B2：B 档结构基本对（客户端会弹窗），只是首字状态值或 item/slot 顺序不对。
	// B1 把首字从 0 改成 1；B2 把 item/slot 顺序对调。
	AltFourWordsStatusOne = 4,
	AltFourWordsSwapped = 5
}

/// <summary>
/// S2C (1,404) 的三档回包。所有形状断言都在这里，逐字对应客户端两个处理器读的字段，
/// 发送前把 body 完整写进日志，一次实测就能分辨哪档是对的。
/// </summary>
public static class Cn115TitleReplies
{
	private static PvfTitleCollectionCatalog? collection;

	private static readonly LazyPvfTitleCatalogCn115 titleItems = new();

	private static PvfGameContent? collectionBound;

	private static readonly object CollectionGate = new();

	/// <summary>称号收藏表（etc/titlebook.etc）的懒加载；加载失败不影响主流程，只是发不出放入包。</summary>
	private static PvfTitleCollectionCatalog? Collection()
	{
		PvfGameContent? content = PvfGameContent.Current;
		if (content is null)
		{
			return null;
		}
		lock (CollectionGate)
		{
			// 绑定到具体的 PvfGameContent 实例：PVF 热重载后旧表必须重建，
			// 否则「第一个请求把旧内容缓存死」—— 与 LazyPvfTitleCatalogCn115 被写出来的原因同源。
			if (collection is not null && ReferenceEquals(collectionBound, content))
			{
				return collection;
			}
			try
			{
				collection = PvfTitleCollectionCatalog.FromContent(content.TitleBook);
				collectionBound = content;
			}
			catch (Exception)
			{
				collection = null;
				collectionBound = null;
				return null;
			}
			return collection;
		}
	}

	/// <summary>
	/// 客户端有没有这个称号的格子（etc/titlebook.etc 命中）。收藏表拿不到 ⇒ 一律 false：
	/// 没有表的服务端算不出回包 f2/f3，放进去也只是一条客户端看不见的展示行。
	/// </summary>
	public static bool IsDisplayableItem(int itemId)
		=> IsDisplayableItem(itemId, titleItems, Collection());

	/// <summary>Injectable form used by offline regression fixtures; title validity remains PVF-based.</summary>
	public static bool IsDisplayableItem(int itemId, ITitleCatalogCn115? itemCatalog, PvfTitleCollectionCatalog? collectionCatalog)
	{
		if (itemId <= 0 || itemCatalog is not { Available: true } || itemCatalog.Find(itemId) is null)
		{
			return false;
		}
		// titlebook.etc wildcard cells mean "any valid title", not "any positive item ID".
		// Validate the equipment page first, then perform a non-mutating capacity check.
		return collectionCatalog is not null && collectionCatalog.CanResolve((uint)itemId);
	}

	/// <summary>
	/// Reserve a title-book slot for a PVF-verified title. The book layer commits this reservation
	/// only after its SQLite write; invalid item IDs and failed writes cannot consume wildcard slots.
	/// </summary>
	public static ITitleCollectionSlotReservation? TryReserveDisplayableItem(int itemId)
	{
		Cn115TitleCollectWiring.RestoreTitleCatalogMappings();
		return TryReserveDisplayableItem(itemId, titleItems, Collection());
	}

	/// <summary>Injectable form used by offline regression fixtures; the caller commits after DB success.</summary>
	public static ITitleCollectionSlotReservation? TryReserveDisplayableItem(int itemId, ITitleCatalogCn115? itemCatalog, PvfTitleCollectionCatalog? collectionCatalog)
	{
		if (itemId <= 0 || itemCatalog is not { Available: true } || itemCatalog.Find(itemId) is null)
		{
			return null;
		}
		return collectionCatalog?.TryReserve((uint)itemId);
	}

	/// <summary>
	/// 收藏表是否已就绪。登录同步用它区分「这个角色真的没有称号」和「PVF 没挂上/读不到」——
	/// 后者一条 346 都不能发（算不出分类/序号，发过去只会弹「该称号不对」）。
	/// </summary>
	public static bool CatalogReady => Collection() is not null;

	/// <summary>
	/// 只读访问收藏表本体（etc/titlebook.etc 解析结果，PVF 未挂上时为 null）。
	/// 给成就发放器等装配点复用：它们要的不是「有没有这一格」，而是整张表。
	/// </summary>
	public static PvfTitleCollectionCatalog? Catalog => Collection();

	/// <summary>
	/// itemId → (分类 0..4, 分类内序号)。与 <see cref="Entry"/> / <see cref="Placement"/> 的
	/// f1/f2 同源（etc/titlebook.etc），登录同步按它逐个灌客户端分类容器。
	/// 查不到 = 客户端也没有这个格子，调用方必须跳过而不是猜一个下标。
	/// </summary>
	public static bool TryDescribe(int itemId, out int category, out int index)
	{
		Cn115TitleCollectWiring.RestoreTitleCatalogMappings();
		category = -1;
		index = -1;
		if (itemId <= 0 || titleItems.Find(itemId) is null)
		{
			return false;
		}
		PvfTitleCollectionCatalog? catalog = Collection();
		return catalog is not null && catalog.TryResolve((uint)itemId, out category, out index);
	}

	/// <summary>
	/// Read only an already-committed PVF title-book mapping. Unlike TryDescribe, this never
	/// allocates a wildcard cell; callers must hold a reservation if they need to create one.
	/// </summary>
	public static bool TryDescribeExisting(int itemId, out int category, out int index)
	{
		Cn115TitleCollectWiring.RestoreTitleCatalogMappings();
		return TryDescribeExisting(itemId, titleItems, Collection(), out category, out index);
	}

	/// <summary>Injectable read-only form for regressions; wildcard allocation is deliberately excluded.</summary>
	public static bool TryDescribeExisting(int itemId, ITitleCatalogCn115? itemCatalog, PvfTitleCollectionCatalog? collectionCatalog, out int category, out int index)
	{
		category = -1;
		index = -1;
		if (itemId <= 0 || itemCatalog is not { Available: true } || itemCatalog.Find(itemId) is null)
		{
			return false;
		}
		return collectionCatalog is not null && collectionCatalog.TryGet((uint)itemId, out category, out index);
	}

	/// <summary>
	/// 写入之前的「这一帧发不发得出去」判据；返回非 null = 现在别改库。
	/// 顺序上必须在校验之后、PlaceFromInventory 之前调用：所有确定性失败都挪到写库前，
	/// 只剩下 send 超时/断开这种真正不可预知的失败（那种由 TITLE-STATE-NOREPLY 留痕）。
	/// </summary>
	public static string? WriteBlockedReason(GameConnectionState connection, Cn115TitleReplyMode mode, int itemId, int categoryHint = -1, int indexHint = -1)
	{
		// 客户端在 C2S 404 里会把「它自己认的分类/序号」放在 unk3/unk4（实测 400330061 → 4/11），
		// 这份来自客户端自己的容器，比我们的 etc/titlebook.etc 更权威：活动类称号在 etc 里是 -1 占位，
		// 按 etc 查会一律判「不在收藏表」→ 玩家看到的就是「拖了没反应」。
		bool hintValid = categoryHint is >= 0 and <= 4 && indexHint >= 0;
		if (mode == Cn115TitleReplyMode.None)
		{
			// A 档本来就不发（基线档），这是操作员的显式选择，不算「发不出去」。
			// 它的「库改了但没回包」由 SendAsync 里的 TITLE-STATE-NOREPLY 单独留痕。
			return null;
		}
		if (connection.Cn115KeyMaterial is not { Length: 334 })
		{
			return "no-cn115-key-material";
		}
		if (mode == Cn115TitleReplyMode.Cat0Tagged)
		{
			// C 档不回传称号本体（u8+u16+slot），不依赖收藏表。
			return null;
		}
		if (itemId > 0 && !hintValid && !IsDisplayableItem(itemId))
		{
			// itemId<=0 是「取出/装备语义」，没有收藏表条目可查，不能拿这张表当门槛。
			return "not-in-title-collection";
		}
		return null;
	}

	/// <summary>与本请求同号（客户端 cat1/alt 表 + cat0 表都在 404 上有注册）。</summary>
	public const ushort OpCodeValue = Cn115TitleBookHandler.OpCodeValue;

	/// <summary>
	/// B 档 4×u32。字段来源 = 0x4FB6600 的四个局部（0x40/0x48/0x68/0x44）：
	/// [0]=结果码（0 走成功支）、[1]=item、[2]=槽位（客户端拿它当表下标）、[3]=附加数（放入后占用数）。
	/// </summary>
	public static byte[] AltFourWords(int itemId, int slot, int occupied)
	{
		byte[] body = new byte[16];
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), 0);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4, 4), itemId);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8, 4), slot);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12, 4), occupied);
		return body;
	}

	/// <summary>
	/// 已证实的「放入展示栏」S2C：(cat=1, op=404, 16B) = f0/f1/f2/f3。
	/// 反汇编依据（客户端 0x4FB6600 执行分支 0x4FB6817）：
	///   MoveItem(GetByKind(0)=展示栏, f1, 1, table[f2]=分类容器, f3, 0)
	/// 即 f1=展示栏槽位(0..9)、f2=称号分类(0..4)、f3=该分类内序号。
	/// 以前把 itemId 放进 f1、把槽位放进 f2 是错的，客户端查表越界才会报「该称号不对」。
	/// </summary>
	/// <summary>
	/// S2C 404 的第一个 u32 = 目标容器 id（客户端 GetContainer(f0)）。
	/// 0 = space0（背包容器，容量 250）；称号展示栏是 10 格，不能往背包搬，
	/// 所以默认取 29(0x1D)，可用 DFO_TITLE_S2C_F0 覆盖试 36(0x24)。
	/// </summary>
	// 反汇编实证：只有 f0==0 才走 `test eax,eax; je 0x4FB6817` 的 MoveItem 分支；
	/// f0=29 会落到 0x4FB6848 只做一次 UI 刷新（空转）。0 与 0x1D 在 0x6A50720 里返回同一个容器。
	public static int PlacementContainer => int.TryParse(Environment.GetEnvironmentVariable("DFO_TITLE_S2C_F0"), out int v) ? v : 0;

	public static byte[] Placement(int slot, int category, int index)
	{
		byte[] body = new byte[16];
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), PlacementContainer);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4, 4), slot);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8, 4), category);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12, 4), index);
		return body;
	}

	/// <summary>
	/// 404 的 f1（展示栏目标槽）覆盖开关：<c>bag</c> = 退回「f1 = C2S 背包槽」的旧行为，
	/// 其余（含未设置）= 用 <see cref="DisplaySlotFor"/> 算出来的 0..9 展示栏下标。
	/// 旧行为只在回归对比时用：背包槽实测常见 36..64，塞进 10 格展示栏的下标里就是越界。
	/// </summary>
	public const string DisplaySlotVariable = "DFO_TITLE_S2C_SLOT";

	/// <summary>
	/// 展示栏目标槽（404 的 f1，客户端 MoveItem 的 dst slot，必须 0..9）：
	///   · 这件称号已经在展示栏里 ⇒ 用它当前占据的那个槽（重复发 404 是幂等搬运，不会顶掉别人）；
	///   · 否则取第一个空格 —— 沿用旧槽号会顶掉玩家已经放好的称号（实测：放第二件时用了 slot 0，
	///     把「消灭南瓜勇士」顶没了）；
	///   · 快照缺失（outcome.View=null）⇒ 沿用 bookSlot（调用方给的槽位），至少不比旧行为更差。
	/// </summary>
	private static int DisplaySlotFor(TitleBookViewCn115? view, int itemId, int bookSlot)
	{
		if (string.Equals(Environment.GetEnvironmentVariable(DisplaySlotVariable), "bag", StringComparison.OrdinalIgnoreCase))
		{
			return bookSlot;
		}
		if (view is null || itemId <= 0)
		{
			return bookSlot;
		}
		TitleSlotCn115? current = view.Slots.FirstOrDefault(s => s.ItemId == itemId);
		if (current is not null)
		{
			return current.Slot;
		}
		HashSet<int> taken = view.Slots.Where(static s => s.ItemId != 0).Select(static s => s.Slot).ToHashSet();
		for (int candidate = 0; candidate < 10; candidate++)
		{
			if (!taken.Contains(candidate))
			{
				return candidate;
			}
		}
		return bookSlot;
	}

	/// <summary>
	/// 「往称号分类容器里插一条」的 S2C（客户端 op=0x15A/346，handler 0x4FE6FF0）。
	/// 反汇编：读 u32 mode / u32 分类(&lt;5) / u32 分类内序号 / u32 称号itemId / u16，
	/// 然后 container[分类].Insert(序号, itemId)。
	/// **这是展示栏能有东西的前置**：op=404 只是把已有条目在「分类容器 ↔ 展示栏」之间搬运，
	/// 容器空的时候发多少次 404 都搬不动（这正是之前「该称号不对 / 放不进去」的真因）。
	/// </summary>
	public const ushort EntryOpCodeValue = 346;

	/// <summary>
	/// 每个 S2C op 的**接收 cat**（反汇编 0x4FC31E0 / 0x4F57C60 两张注册表）：
	///   346(0x15A) 只登记在 0x10431530（cat=0）；cat=1 那张表里 346 指向单条 `ret`，
	///             发过去会被静默吞掉 —— 这是「服务端说发了、客户端完全没反应」的真因。
	///   404(0x194)/405 登记在 0x10431528（cat=1）。
	/// 注意：这跟客户端 C2S 帧统一用 cat=1 是两回事，别拿 C2S 的 cat 推 S2C。
	/// </summary>
	public const byte EntryCategory = 0;

	public const byte PlacementCategory = 1;

	/// <summary>
	/// op=0x158(344)：**整页装载**（等价 S4A12 的 0x0166 列表包）。
	/// handler 0x500C7B0 先 0x33193B0 清空该分类容器，再逐条 0x331C520 插入；
	/// 每条 = u16 index | u32 itemId | u32 | u8 | u16 | u8 | u32 | u8 | u8 | u16 | u32 blobLen(+blob) | u32 | u8 = 31B。
	/// 客户端之所以能拖，是**服务端先告诉它「第 index 格是哪个 itemId」**——这才是缺的那一环。
	/// </summary>
	public const ushort BatchOpCodeValue = 344;

	/// <summary>
	/// 客户端有两组分类容器：`bank`(wire +1,u16) == 0 → `0x104C91F0[5]`（表 A），!= 0 → `0x104C9218[5]`（表 B）。
	/// 反汇编 0x500C819 `cmp word [rsp+0x34],0` / 0x500C81F `cmovne r15,[0x104C9218]`。
	/// **两组都要灌**：起拖门 0x71C3379 把 GetItem 的表 A 写死（`lea r8,[0x104C91F0]`），
	/// 而 RefreshPanel 0x71CCD73 `mov rax,[0x104C9240]` 用的是**当前活动表**指针重算
	/// 每格 +0x24（0x71CCD81 GetItem → 0x71CCD96 setne → 0x71CCEAA/0x71CCEB0 SetState）。
	/// 只灌 A 时，页签一旦把活动表切成 B（0x71C39FA/0x71C3A01），346 里的 RefreshPanel
	/// 立刻把刚置 1 的 +0x24 重算回 0 ⇒ 0x71C3335 `sub r9d,1` / 0x71C333F `jne 0x71C35EB`
	/// 静默返回 false：不起拖、无 C2S 404、也没有 0xBC32 文本。
	/// </summary>
	public static byte[] Batch(int category, IReadOnlyList<(int Index, uint Item)> entries, int bank = 0)
	{
		byte[] body = new byte[11 + entries.Count * 31];
		body[0] = 0;                                  // mode
		BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1, 2), (ushort)(bank == 0 ? 0 : 1)); // bank=0 -> 0x104C91F0(A), !=0 -> 0x104C9218(B)
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(3, 4), category);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(7, 4), entries.Count);
		int at = 11;
		foreach ((int index, uint item) in entries)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(at, 2), (ushort)index);
			BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(at + 2, 4), unchecked((int)item));
			// 其余字段（f2..f12 与 blob）保持 0：客户端只按 index/itemId 建格。
			at += 31;
		}
		return body;
	}

    /// <summary>R38-proven instance projection. No DB attachments or guessed tail/extension are serialized.</summary>
    public static byte[] OwnedBatch(int category, IReadOnlyList<Cn115OwnedTitleEntryCandidate> entries, int bank = 0)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (category is < 0 or > Cn115TitleMoveCandidate.MaxCategory || entries.Count > 4096)
            throw new ArgumentException("Invalid owned title category/count");
        HashSet<int> slots = new();
        byte[] body = new byte[checked(11 + entries.Count * 31)];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), (ushort)(bank == 0 ? 0 : 1));
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(3), category);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(7), entries.Count);
        int at = 11;
        foreach (var entry in entries)
        {
            if (entry is null || entry.Category != category || !slots.Add(entry.Slot)
                || entry.State.Length != 212 || entry.Instance <= 0
                || BinaryPrimitives.ReadUInt32LittleEndian(entry.State.Slice(2)) != entry.ItemId)
                throw new ArgumentException("Invalid owned title snapshot");
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(at), checked((ushort)entry.Index));
            entry.State.Slice(2, 20).CopyTo(body.AsSpan(at + 2));
            entry.State.Slice(56, 4).CopyTo(body.AsSpan(at + 26));
            // extension length=0 and opaque tail=0 are explicit unknown/default values, never DB attachments.
            at += 31;
        }
        return body;
    }

	/// <summary>
	/// N346 first word is the exact titlebook cell QuestId, not a mode or container bank.
	/// The legacy mode argument remains source-compatible but never overrides the PVF identity.
	/// </summary>
	public static byte[] Entry(int category, int index, uint itemId, int mode = 0)
		=> Entry(Collection() ?? throw new InvalidDataException("N346 requires the PVF title collection catalog"), category, index, itemId);

	/// <summary>Explicit catalog form; no mutation or invented QuestId for invalid coordinates.</summary>
	public static byte[] Entry(PvfTitleCollectionCatalog catalog, int category, int index, uint itemId)
	{
		ArgumentNullException.ThrowIfNull(catalog);
		if (!catalog.TryGetCellQuestId(itemId, category, index, out int questId) || questId <= 0)
			throw new InvalidDataException("N346 requires a positive achievement QuestId at the exact PVF item coordinate");
		byte[] body = new byte[18];
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), questId);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4, 4), category);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8, 4), index);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12, 4), unchecked((int)itemId));
		BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(16, 2), 0);
		return body;
	}

	/// <summary>Event sentinels and invalid cells have no achievement announcement.</summary>
	public static bool HasEntryNotification(int category, int index, uint itemId)
		=> Collection() is { } catalog
			&& catalog.TryGetCellQuestId(itemId, category, index, out int questId) && questId > 0;

	/// <summary>Check the existing N346 gate before resolving a PVF cell or building its body.</summary>
	public static async Task SendEntryAsync(GameConnectionState connection, int category, int index,
		uint itemId, string tag, IProtocolLog log, CancellationToken ct, Func<bool>? isCurrent = null)
	{
		if (!Cn115P0Switches.Read("DFO_TITLE_SYNC_346")) return;
		byte[] body;
		try { body = Entry(category, index, itemId); }
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
		{
			log.Write(ProtocolLogLevel.Warn, tag,
				$"sent=0 reason=invalid-pvf-title-cell category={category} index={index} item={itemId}: {ex.Message}", connection.ConnectionId);
			return;
		}
		await SendAsync(connection, EntryOpCodeValue, body, tag, log, ct, EntryCategory, isCurrent).ConfigureAwait(false);
	}

	public static async Task SendAsync(GameConnectionState connection, ushort op, byte[] body, string tag, IProtocolLog log, CancellationToken ct, byte category = 1, Func<bool>? isCurrent = null)
	{
		_ = await TrySendAsync(connection, op, body, tag, log, ct, category, isCurrent).ConfigureAwait(false);
	}

	/// <summary>Report actual transport success to selection synchronization without changing legacy callers.</summary>
	public static async Task<bool> TrySendAsync(GameConnectionState connection, ushort op, byte[] body, string tag, IProtocolLog log, CancellationToken ct, byte category = 1, Func<bool>? isCurrent = null)
	{
		// 【统一闸】此发送入口的346均由DFO_TITLE_SYNC_346控制（不只登录调用方）。
		// 原生346会设置「刚获得」标志；MoveCandidate普通404使用344B→404，无需绕过此门禁。
		if (op == EntryOpCodeValue && !Cn115P0Switches.Read("DFO_TITLE_SYNC_346"))
		{
			return false;
		}

        return await TrySendCoreAsync(connection, op, body, tag, log, ct, category, isCurrent).ConfigureAwait(false);
    }

    // Only the committed-entry publisher can bypass the historical/bulk N346 gate.
    internal static Task<bool> TrySendCommittedEntryAsync(GameConnectionState connection,
        int category, int index, uint item, IProtocolLog log, CancellationToken ct, Func<bool> isCurrent)
        => TrySendCoreAsync(connection, EntryOpCodeValue, Entry(category, index, item),
            "TITLE-NEW-ACHIEVEMENT", log, ct, EntryCategory, isCurrent);

    private static async Task<bool> TrySendCoreAsync(GameConnectionState connection, ushort op, byte[] body,
        string tag, IProtocolLog log, CancellationToken ct, byte category, Func<bool>? isCurrent)
    {
		if (connection.Cn115KeyMaterial is not { Length: 334 } keys)
		{
			log.Write(ProtocolLogLevel.Warn, tag, "sent=0 reason=no-cn115-key-material", connection.ConnectionId);
			return false;
		}
		try
		{
			byte[] sealedPacket = GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(keys, op, body, encrypt: true));
			using CancellationTokenSource sendCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
			sendCts.CancelAfter(TimeSpan.FromSeconds(2));
			if (isCurrent is not null && connection.Sink is IGuardedPacketSink guarded)
            {
                if (!await guarded.SendGuardedAsync(sealedPacket, $"CN115 {tag} op={op}", isCurrent, sendCts.Token).ConfigureAwait(false))
                {
                    log.Write(ProtocolLogLevel.Info, tag, $"op={op} sent=0 reason=selection-invalidated", connection.ConnectionId);
                    return false;
                }
            }
            else
            {
                // Immediate legacy/fixture sinks have no transport queue. Production writer and
                // projection wrappers implement IGuardedPacketSink and recheck inside their gate.
                sendCts.Token.ThrowIfCancellationRequested();
                if (isCurrent?.Invoke() == false) return false;
                await connection.Sink.SendAsync(sealedPacket, $"CN115 {tag} op={op}", sendCts.Token).ConfigureAwait(false);
            }
			log.Write(ProtocolLogLevel.Info, tag, $"op={op} cat={category} sent=1 bytes={body.Length} hex={Convert.ToHexString(body)}", connection.ConnectionId);
			return true;
		}
        catch (OperationCanceledException) when (ct.IsCancellationRequested || isCurrent?.Invoke() == false)
        {
            log.Write(ProtocolLogLevel.Info, tag, $"op={op} sent=0 reason=cancelled-or-selection-invalidated", connection.ConnectionId);
        }
		catch (OperationCanceledException)
		{
			log.Write(ProtocolLogLevel.Warn, tag, $"op={op} sent=0 reason=send-timeout(2s)", connection.ConnectionId);
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, tag, $"op={op} sent=0 error={ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
		}
		return false;
	}

	/// <summary>B 的同序变体，只换结果码（0 → status）。用于验证首字是不是“0 才是失败”。</summary>
	public static byte[] AltFourWords(int itemId, int slot, int occupied, int status)
	{
		byte[] body = AltFourWords(itemId, slot, occupied);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), status);
		return body;
	}

	/// <summary>B 的顺序变体：[0]=结果码、[1]=槽位、[2]=item、[3]=附加数。</summary>
	public static byte[] AltFourWordsSwapped(int itemId, int slot, int occupied)
	{
		byte[] body = new byte[16];
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0, 4), 0);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4, 4), slot);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8, 4), itemId);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12, 4), occupied);
		return body;
	}

	/// <summary>
	/// C 档 u8+u16(+u32 补零)。0x5001510 先 ReadU8 再 ReadU16，两条支路都要 U16 命中
	/// 一个进程内全局配置值才继续；补 4 字节零保证它后续若走到 U32 读取也不会越界。
	/// </summary>
	public static byte[] Cat0Tagged(int itemId, int slot)
	{
		byte[] body = new byte[7];
		body[0] = 1;
		BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1, 2), 0);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(3, 4), slot);
		return body;
	}

	public static byte[] Body(Cn115TitleReplyMode mode, int itemId, int slot, int occupied)
	{
		return mode switch
		{
			Cn115TitleReplyMode.AltFourWords => AltFourWords(itemId, slot, occupied),
			Cn115TitleReplyMode.AltFourWordsStatusOne => AltFourWords(itemId, slot, occupied, status: 1),
			Cn115TitleReplyMode.AltFourWordsSwapped => AltFourWordsSwapped(itemId, slot, occupied),
			Cn115TitleReplyMode.Cat0Tagged => Cat0Tagged(itemId, slot),
			_ => Array.Empty<byte>()
		};
	}

	/// <summary>档位字母（日志用，和 DFO_TITLE_REPLY 的取值完全一致）。</summary>
	public static string Letter(Cn115TitleReplyMode mode)
	{
		return mode switch
		{
			Cn115TitleReplyMode.AltFourWords => "B",
			Cn115TitleReplyMode.AltFourWordsStatusOne => "B1",
			Cn115TitleReplyMode.AltFourWordsSwapped => "B2",
			Cn115TitleReplyMode.Cat0Tagged => "C",
			Cn115TitleReplyMode.Echo => "D",
			_ => "A"
		};
	}

	/// <summary>cat：B 档必须走 alt 表（cat=1 应答表），C 档必须走 cat0 表。喂错就是 0xC0000005。</summary>
	public static byte Category(Cn115TitleReplyMode mode)
	{
		return mode switch
		{
			Cn115TitleReplyMode.AltFourWords => 1,
			Cn115TitleReplyMode.AltFourWordsStatusOne => 1,
			Cn115TitleReplyMode.AltFourWordsSwapped => 1,
			Cn115TitleReplyMode.Echo => 1,
			_ => 0
		};
	}

	/// <summary>
	/// 发送并落日志。失败一律结构化返回（不抛）：派发器的隔离层不需要为回包兜异常。
	/// 拒绝结果不发——客户端拒绝编码未取证，宁可不发也不编一个码值。
	/// </summary>
	public static async Task SendAsync(
		GameConnectionState connection,
		Cn115TitleReplyMode mode,
		TitleBookOutcome? outcome,
		int slot,
		int itemId,
		IProtocolLog log,
		CancellationToken ct,
		byte[]? echo = null,
		int categoryHint = -1,
		int indexHint = -1)
	{
		string letter = Letter(mode);
		if (mode == Cn115TitleReplyMode.None)
		{
			log.Write(ProtocolLogLevel.Info, "TITLE-REPLY", "mode=A cat=- op=404 sent=0 reason=baseline(no-s2c)", connection.ConnectionId);
			// A 档是显式基线：库照常改、客户端什么也收不到。把「库已提交」写成一条独立日志，
			// 才能事后回答「玩家说点了没反应，那到底改没改库」——否则只能靠猜。
			Diverged(log, connection, letter, "baseline-a(no-s2c-by-config)", outcome, itemId, slot, ProtocolLogLevel.Info);
			return;
		}
		if (false && outcome is not null && outcome.Status == TitleBookStatus.SameSlot)
		{
			// 旧逻辑：已在称号簿就吞掉回包。实测这会变成「拖了没反应」——
			// 客户端仍要收到 404 才会把背包那一格搬进页签（幂等搬运，重复发无害）。
			// 已经在展示栏里了：再发一次 404 会让客户端弹「无法放入」模态框，
			// 而模态框会挡住之后所有拖拽（玩家表现为「放完一个以后别的都放不进去」）。
			// 这种情况只需刷新，不再发包。
			log.Write(ProtocolLogLevel.Info, "TITLE-REPLY", $"mode={letter} op=404 sent=0 reason=already-on-display item={itemId}", connection.ConnectionId);
			return;
		}
		if (outcome is null || !outcome.Ok)
		{
			log.Write(
				ProtocolLogLevel.Info,
				"TITLE-REPLY",
				$"mode={letter} cat=- op=404 sent=0 reason=refused status={(outcome is null ? "n/a" : outcome.Status.ToString())}",
				connection.ConnectionId);
			return;
		}
		if (connection.Cn115KeyMaterial is not { Length: 334 } keys)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-REPLY", $"mode={letter} sent=0 reason=no-cn115-key-material", connection.ConnectionId);
			// 密钥缺失 = 这条连接根本发不出包；库却已经改了。正常路径上 WriteBlockedReason 会先拦，
			// 这里兜的是「会话中途密钥被丢」的极少数情况。
			Diverged(log, connection, letter, "no-cn115-key-material", outcome, itemId, slot);
			return;
		}
		int occupied = outcome.View?.Occupied ?? 0;
		// B 档的 [1] 客户端拿去当展示栏下标直接查表，所以必须是**簿内槽位**，不是背包槽位。
		// 只认「视图里真的有这个 item 的槽」：
		//   · itemId<=0（取出/装备语义）时绝不能去匹配空槽 —— FirstOrDefault(s => s.ItemId == 0)
		//     命中的是第一个**空格**，回包会告诉客户端「这个空格就是刚操作的那个」；
		//   · 也不按 occupied-1 编槽号 —— 编出来的号可能正指着别人的格子，客户端 MoveItem 会把别人的称号搬走。
		int bookSlot = slot;
		if (itemId > 0 && outcome.View is not null)
		{
			TitleSlotCn115? placed = outcome.View.Slots.FirstOrDefault(s => s.ItemId == itemId);
			if (placed is not null)
			{
				bookSlot = placed.Slot;
			}
		}
		// 404 的 f1 是**展示栏目标槽（0..9）**，不是背包槽。反汇编 0x4FB6600 → 0x4FB6817：
		//   MoveItem(GetByKind(0)=展示栏, f1, 1, table[f2]=分类容器, f3, 0)
		// 背包槽实测常见 36..64（space=0/slot=36 的称号），直接塞进 f1 就是在 10 格展示栏里越界寻址 ——
		// 玩家看到的是「放不进去 / 该称号不对」。这是展示槽与背包槽混用导致的形状错误：
		//   DFO_TITLE_S2C_SLOT=bag 可退回旧值（只用于回归对比）。
		int displaySlot = DisplaySlotFor(outcome.View, itemId, bookSlot);
		// 本次 404 真正用的 (分类, 分类内序号)。拖拽后置同步（404 → 346）要靠它把同一格重插回去，
		// 所以必须在**构造 body 的同一处**取值，不能事后靠 C2S 的 unk3/unk4 反推（那不是分类/序号）。
		int placedCategory = -1;
		int placedIndex = -1;
		// D 档（Echo）不用固定形状，直接把调用方给的原始 C2S body 回显出去。
		byte[] body = mode == Cn115TitleReplyMode.Echo ? (echo ?? Array.Empty<byte>()) : Body(mode, itemId, bookSlot, occupied);
		// 已证实的放入包优先：按 etc/titlebook.etc 把 itemId 翻成 (分类, 分类内序号)。
		// 查不到的称号客户端也查不到，发出去只会弹「该称号不对」，所以这里不发并留痕。
		// itemId<=0（取出）没有「分类内序号」可算，跳过这张表，按固定形状发。
				// 【已证伪】曾以为 C2S 404 的 unk3/unk4 是「分类/分类内序号」，拿它直接灌 346。
		// 实测反证：100330006（普通）与 400330061（活动）报的都是 unk3=4 unk4=10 ——
		// 两个不同分类的称号不可能同槽，说明这两个字段是「全局称号表下标 / UI 下标」，
		// 不是分类与序号。照它灌包会把普通称号塞进 event 分类并顶掉原有展示槽。
		// 分类只能来自 etc/titlebook.etc（PvfTitleCollectionCatalog），这里恒为 false。
		// 客户端 unk4 对所有称号恒为 10（实测 400330061 与 100330006 都是 4/10），
		// 它不是分类内序号；真正的序号由**服务端**在 346 里定义，404 必须用同一个下标。
		// 所以这里不用 hint，走 etc 目录；目录查不到的走 else 分支由服务端分配下标。
		bool usedHint = false;
		if (usedHint)
		{
			// C2S 404 的 unk3/unk4 = 客户端自己认的 (分类, 分类内序号)，直接照抄：
			// 先 346 保证容器里有这条（客户端容器与我们的 etc 可能不一致，覆盖写入是幂等的），
			// 再 404 把 table[分类][序号] 搬进展示栏槽 bookSlot。
			// 346 是必需的（展示栏搬的是分类容器里的条目），但**必须让客户端先把条目建好**再发 404，
			// 否则它会在搬不到源条目时弹「出现未知错误」。实测：去掉 346 → 不弹窗但也放不进去。
			await SendEntryAsync(connection, categoryHint, indexHint, (uint)itemId, "TITLE-ENTRY", log, ct).ConfigureAwait(continueOnCapturedContext: false);

			// 旧注释（已作废）：不再补发 346：客户端拖得动就说明它的容器里已经有这一格了，
			// 再插一次会让容器条目错位，随后刷页签时报「出现未知错误，该称号无法放入称号簿内」。
			// （截图证据：展示栏其实已经放进去了 1/10，弹窗是放完之后才出现的。）
			// 展示栏槽位由上面的 DisplaySlotFor 统一算（已经在栏里 ⇒ 用现有槽；否则第一个空格）。
			body = Placement(displaySlot, categoryHint, indexHint);
			placedCategory = categoryHint;
			placedIndex = indexHint;
			log.Write(ProtocolLogLevel.Info, "TITLE-PLACE", $"item={itemId} slot={bookSlot} displaySlot={displaySlot} category={categoryHint} index={indexHint} source=c2s-hint", connection.ConnectionId);
		}
		else if (itemId > 0 && mode is Cn115TitleReplyMode.AltFourWords or Cn115TitleReplyMode.AltFourWordsStatusOne or Cn115TitleReplyMode.AltFourWordsSwapped)
		{
			PvfTitleCollectionCatalog? catalog = Collection();
			if (catalog is null)
			{
				// 正常路径上 WriteBlockedReason 已经先拦过；走到这里说明两次调用之间 PVF 被换掉/卸载。
				Diverged(log, connection, letter, "title-collection-unavailable", outcome, itemId, bookSlot);
				return;
			}
			if (titleItems.Find(itemId) is not null && catalog.TryResolve((uint)itemId, out int titleCategory, out int titleIndex))
			{
				// 先灌分类容器，再搬展示栏：客户端 container[分类].Insert(序号, itemId) 之后，
				// op=404 的 MoveItem(展示栏[f1] ← table[f2][f3]) 才有东西可搬。
				await SendEntryAsync(connection, titleCategory, titleIndex, (uint)itemId, "TITLE-ENTRY", log, ct).ConfigureAwait(continueOnCapturedContext: false);
				body = Placement(displaySlot, titleCategory, titleIndex);
				placedCategory = titleCategory;
				placedIndex = titleIndex;
				log.Write(ProtocolLogLevel.Info, "TITLE-PLACE", $"item={itemId} slot={bookSlot} displaySlot={displaySlot} category={titleCategory} index={titleIndex}", connection.ConnectionId);
			}
			else if (itemId > 0 && titleItems.Find(itemId) is not null)
			{
				// 目录里没有这件称号：由服务端分配「分类=0、序号=150+itemId%50」，
				// 先 346 在客户端容器里建好这一格，再用同一个下标发 404 搬进展示栏。
				// 这样客户端和服务端对「第几格」的认知完全一致，不会搬空、不会弹错。
				int spillCategory = 0;
				int spillIndex = 150 + (int)((uint)itemId % 50u);
				await SendEntryAsync(connection, spillCategory, spillIndex, (uint)itemId, "TITLE-ENTRY", log, ct).ConfigureAwait(continueOnCapturedContext: false);

				body = Placement(displaySlot, spillCategory, spillIndex);
				placedCategory = spillCategory;
				placedIndex = spillIndex;
				log.Write(ProtocolLogLevel.Info, "TITLE-PLACE", $"item={itemId} slot={bookSlot} displaySlot={displaySlot} category={spillCategory} index={spillIndex} source=server-assigned", connection.ConnectionId);
			}
			else if (itemId > 0)
			{
				Diverged(log, connection, letter, "item-is-not-a-pvf-title", outcome, itemId, bookSlot);
				return;
			}
			else
			{
				log.Write(ProtocolLogLevel.Warn, "TITLE-REPLY", $"sent=0 reason=not-in-title-collection item={itemId}（该称号不在 etc/titlebook.etc，客户端无对应格子）", connection.ConnectionId);
				Diverged(log, connection, letter, "not-in-title-collection", outcome, itemId, bookSlot);
				return;
			}
		}
		if (body.Length == 0)
		{
			log.Write(ProtocolLogLevel.Info, "TITLE-REPLY", $"mode={letter} sent=0 reason=empty-echo-body", connection.ConnectionId);
			return;
		}
		// 调参通道：DFO_TITLE_REPLY_HEX 直接给定回包字节（十六进制，不含包头）。
		// 这样试 4 个 u32 的各种组合时只需要重启，不必每次重编译发布。
		string? hexOverride = Environment.GetEnvironmentVariable("DFO_TITLE_REPLY_HEX");
		if (!string.IsNullOrWhiteSpace(hexOverride))
		{
			// 模板占位符：{item}/{slot}/{occ} 会被替换成对应 u32 的小端 hex，
			// 这样同一套二进制能覆盖「槽位随放入变化」的所有组合。
			string template = hexOverride
				.Replace("{item}", Convert.ToHexString(BitConverter.GetBytes(itemId)))
				.Replace("{slot}", Convert.ToHexString(BitConverter.GetBytes(bookSlot)))
				.Replace("{occ}", Convert.ToHexString(BitConverter.GetBytes(occupied)))
				.Replace(" ", string.Empty)
				.Trim();
			try
			{
				body = Convert.FromHexString(template);
			}
			catch (FormatException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "TITLE-REPLY", "DFO_TITLE_REPLY_HEX 解析失败: " + ex.Message, connection.ConnectionId);
				return;
			}
		}
		// 【决定性修复】op 404 在两张接收表里是两个完全不同的东西（反汇编实证）：
		//   表A cat=1 → 0x4FB6600  = 真正的「搬到展示栏」
		//   表B cat=0 → 0x5001510  = 读 u8/u16/u32 后渲染资源串 0xAD5B → **弹消息框**
		// 之前按 mode 取 cat（会得到 0），于是我们每发一次 404 客户端就弹一次
		// 「出现未知错误，该称号无法放入称号簿内」，而搬运一次都没执行。
		// 放置回包必须无条件走 cat=1。
		byte category = PlacementCategory;
		try
		{
			byte[] sealedPacket = GamePacketCn115.Seal(category, OpCodeValue, Cn115PacketCipher.Transform(keys, OpCodeValue, body, encrypt: true));
			// 客户端弹「该称号无法放入」的模态框时不再读 socket：这条回包会把内核发送缓冲塞满，
			// 而 Sink 的发送是在全服唯一的 OperationGate 里做的 —— 一旦这里阻塞，整个服务端卡死
			// （玩家实测：放称号失败 → 全服无响应）。所以这里必须用**自己的短超时**，
			// 并且超时后只记日志、不抛给派发层。
			using CancellationTokenSource sendCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
			sendCts.CancelAfter(TimeSpan.FromSeconds(2));
			await connection.Sink.SendAsync(sealedPacket, $"CN115 title reply {letter} cat={category} op={OpCodeValue}", sendCts.Token).ConfigureAwait(continueOnCapturedContext: false);
			log.Write(
				ProtocolLogLevel.Info,
				"TITLE-REPLY",
				$"mode={letter} cat={category} op={OpCodeValue} sent=1 bytes={body.Length} displaySlot={displaySlot} hex={Convert.ToHexString(body)}",
				connection.ConnectionId);
			// 【1.11 拖拽闭环】404 已经把客户端那条条目搬进展示栏，而 404 本身**不写**格子状态 +0x24；
			// 搬运后 346 尾部那次 RefreshPanel 会按「容器里还有没有这一条」重算整页，把刚搬走的格子算回 0
			// ⇒ 起拖门 0x71C3330 拒绝（不起拖、无 C2S）。所以这里在 404 成功之后，把同一
			// (分类, 分类内序号, itemId) 的 346 再发一次，让 0x71CC4B0 → 0x71CC582 把 +0x24 抬回 1。
			// 细节/开关/fallback 全在 Cn115TitleDragSync；DFO_TITLE_DRAG_SYNC=0 时不发送后置帧。
			if (itemId > 0 && placedCategory >= 0 && placedIndex >= 0)
			{
				Cn115TitleDragSync.AfterPlacement(connection, placedCategory, placedIndex, itemId, displaySlot, outcome.View, log, ct);
			}
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
			throw;
		}
		catch (OperationCanceledException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-REPLY", $"mode={letter} cat={category} sent=0 reason=send-timeout(2s, 客户端未读)", connection.ConnectionId);
			Diverged(log, connection, letter, "send-timeout(2s)", outcome, itemId, bookSlot);
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-REPLY", $"mode={letter} cat={category} sent=0 error={ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			Diverged(log, connection, letter, "send-error:" + ex.GetType().Name, outcome, itemId, bookSlot);
		}
	}

	/// <summary>
	/// 「库已提交、客户端没收到」的显式留痕（TITLE-STATE-NOREPLY）。
	/// 以前这些分支只写一句 sent=0，事后无法判断存档到底改没改 —— 玩家报「点了没反应」时
	/// 运维只能猜。这里把 status/槽位/占用数一次写全，并说明自愈方式：
	/// 同一称号再放一次是幂等的（Place 先按 item/slot 删再插），客户端重开面板会重读服务端状态。
	/// 只有 outcome.Ok（真写了库）才落这一行，拒绝路径不产生噪音。
	/// </summary>
	private static void Diverged(
		IProtocolLog log,
		GameConnectionState connection,
		string letter,
		string reason,
		TitleBookOutcome? outcome,
		int itemId,
		int slot,
		ProtocolLogLevel level = ProtocolLogLevel.Warn)
	{
		if (outcome is not { Ok: true })
		{
			return;
		}
		log.Write(
			level,
			"TITLE-STATE-NOREPLY",
			$"mode={letter} op={OpCodeValue} item={itemId} slot={slot} occupied={outcome.View?.Occupied ?? 0}/{outcome.View?.Capacity ?? 0} status={outcome.Status} reason={reason} -> 库已提交、客户端未收到；同称号重放幂等，重开面板重读",
			connection.ConnectionId);
	}
}

/// <summary>
/// 懒解析的称号 catalog：<see cref="PvfGameContent.Current"/> 在装配时刻可能还没挂上，
/// 而 PvfTitleCatalogCn115 会把 null 结果永久缓存 ⇒ 这里按内容实例重新绑定，
/// 避免「第一个请求把『不是称号』缓存死」这类静默失败。
/// </summary>
internal sealed class LazyPvfTitleCatalogCn115 : ITitleCatalogCn115
{
	private readonly object gate = new();

	private PvfGameContent? bound;

	private PvfTitleCatalogCn115? inner;

	public bool Available
	{
		get
		{
			PvfGameContent? content = PvfGameContent.Current;
			if (content is null)
			{
				return false;
			}
			try
			{
				return content.Items.FindEquipment(PvfTitleCatalogCn115.PvfProbeItem) is not null;
			}
			catch
			{
				return false;
			}
		}
	}

	public TitleDefinitionCn115? Find(int itemId)
	{
		PvfGameContent? content = PvfGameContent.Current;
		if (content is null)
		{
			return null;
		}
		lock (gate)
		{
			if (!ReferenceEquals(bound, content))
			{
				bound = content;
				inner = new PvfTitleCatalogCn115(static id => PvfGameContent.Current?.Items.FindEquipment(id));
			}
			return inner!.Find(itemId);
		}
	}
}

/// <summary>收集箱的一次操作（与 Cn115CollectBoxes 的四个方法一一对应）。</summary>
public enum Cn115CollectBoxCommand
{
	Open = 0,
	Extend = 1,
	Place = 2,
	Take = 3
}

/// <summary>
/// 收集箱处理器。opcode 与帧体字段顺序都由环境变量给出（未取证的东西不写死）：
///   DFO_COLLECT_OPS=open=…;extend=…;place=…;take=…
///   DFO_COLLECT_FIELDS=open=box;place=box,position,item,quantity;take=box,position;extend=box,item,seconds
///   DFO_COLLECT_APPLY=1 才真的开箱/放入/取回；关闭时只解析并落 COLLECT-DRY。
/// 每次触发先落 COLLECT-RAW（原始 body），再落 COLLECT-&lt;命令&gt; 结构化结果。
/// </summary>
public sealed class Cn115CollectBoxHandler(
	Func<Cn115CollectBoxes?> service,
	ICharacterStore characters,
	IProtocolLog log,
	Cn115CollectBoxCommand command,
	ushort opcode,
	IReadOnlyList<string> fields,
	bool apply) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public Cn115CollectBoxCommand Command => command;

	public IReadOnlyList<string> Fields => fields;

	public bool Apply => apply;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		if (connection.Session.AccountId is not long accountId || connection.Session.SelectedCharacterId is not long characterId)
		{
			return;
		}
		if (characters.Find(accountId, characterId) is null)
		{
			return;
		}
		byte[] body;
		try
		{
			body = Cn115AvatarFamilyWire.OpenBody(connection, opcode, frame.Span);
		}
		catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
		{
			log.Write(ProtocolLogLevel.Warn, "COLLECT", $"op={opcode} body could not be opened: {ex.Message}", connection.ConnectionId);
			return;
		}
		// 观测优先：不管解析得对不对，原始 body 先落地（这就是「拿到真实 opcode/形状」的证据）。
		log.Write(
			ProtocolLogLevel.Info,
			"COLLECT-RAW",
			$"op={opcode} cmd={command.ToString().ToLowerInvariant()} len={body.Length} hex={Convert.ToHexString(body.Length > 96 ? body[..96] : body)}",
			connection.ConnectionId);
		Cn115CollectBoxes? boxes = service();
		if (boxes is null)
		{
			log.Write(ProtocolLogLevel.Warn, "COLLECT", $"op={opcode} skipped: catalog unavailable (PVF collectboxinfo.etc not readable)", connection.ConnectionId);
			return;
		}
		int box = Word(body, fields, "box");
		int position = Word(body, fields, "position");
		uint item = (uint)Word(body, fields, "item");
		uint quantity = (uint)Word(body, fields, "quantity");
		int seconds = Word(body, fields, "seconds");
		if (!apply)
		{
			// 未启用应用时只预演：字段顺序仍需证据锁定，错误字段会写脏 cn115_collect_box。
			// 这一行同时是把「opcode ↔ 字段顺序」钉死所需的证据（box/position/item/qty/seconds 全打印）。
			log.Write(
				ProtocolLogLevel.Info,
				"COLLECT-DRY",
				$"op={opcode} cmd={command.ToString().ToLowerInvariant()} character={characterId} box={box} position={position} item={item} qty={quantity} seconds={seconds} applied=0 reason=apply-disabled",
				connection.ConnectionId);
			return;
		}
		try
		{
			switch (command)
			{
			case Cn115CollectBoxCommand.Open:
			{
				Cn115CollectBoxResult result = boxes.Open(characterId, box, OperationKey(connection, opcode));
				log.Write(
					ProtocolLogLevel.Info,
					"COLLECT-OPEN",
					$"character={characterId} box={box} -> {result.Status} reason={result.Reason ?? "-"} expires={result.ExpiresAt?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) ?? "-"}",
					connection.ConnectionId);
				break;
			}
			case Cn115CollectBoxCommand.Extend:
			{
				Cn115CollectBoxResult result = boxes.Extend(characterId, box, item, seconds, out DateTimeOffset expiresAt);
				log.Write(
					ProtocolLogLevel.Info,
					"COLLECT-EXTEND",
					$"character={characterId} box={box} item={item} seconds={seconds} -> {result.Status} reason={result.Reason ?? "-"} expires={expiresAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)}",
					connection.ConnectionId);
				break;
			}
			case Cn115CollectBoxCommand.Place:
			{
				Cn115CollectBoxResult result = boxes.Place(characterId, box, position, item, quantity);
				log.Write(
					ProtocolLogLevel.Info,
					"COLLECT-PLACE",
					$"character={characterId} box={box} position={position} item={item} qty={quantity} -> {result.Status} reason={result.Reason ?? "-"}",
					connection.ConnectionId);
				break;
			}
			case Cn115CollectBoxCommand.Take:
			{
				Cn115CollectBoxResult result = boxes.Take(characterId, box, position, out Cn115CollectBoxSlot? slot);
				log.Write(
					ProtocolLogLevel.Info,
					"COLLECT-TAKE",
					$"character={characterId} box={box} position={position} -> {result.Status} reason={result.Reason ?? "-"} item={slot?.Item ?? 0} qty={slot?.Quantity ?? 0}",
					connection.ConnectionId);
				break;
			}
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			log.Write(ProtocolLogLevel.Warn, "COLLECT", $"op={opcode} cmd={command} failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			return;
		}
		// S2C 一律不发：收集箱回包布局零证据（客户端 cat0/alt 两表都没有对得上本族的读体记录），
		// 喂错 = 0xC0000005。这一行就是「为什么面板还空着」的可查证据。
		log.Write(ProtocolLogLevel.Info, "COLLECT-NOREPLY", $"op={opcode} cmd={command.ToString().ToLowerInvariant()} sent=0 reason=s2c-shape-unproven", connection.ConnectionId);
		await Task.CompletedTask.ConfigureAwait(false);
	}

	private static string OperationKey(GameConnectionState connection, ushort opcode)
	{
		return FormattableString.Invariant($"collect-open:{connection.ConnectionId}:{opcode}:{connection.Session.SelectedCharacterId}");
	}

	private static int Word(ReadOnlySpan<byte> body, IReadOnlyList<string> fields, string name)
	{
		int index = -1;
		for (int i = 0; i < fields.Count; i++)
		{
			if (string.Equals(fields[i], name, StringComparison.Ordinal))
			{
				index = i;
				break;
			}
		}
		if (index < 0 || (index + 1) * 4 > body.Length)
		{
			return 0;
		}
		return BinaryPrimitives.ReadInt32LittleEndian(body.Slice(index * 4, 4));
	}
}

/// <summary>
/// 收集箱 opcode / 字段顺序的解析。
/// 当前 CN115 客户端 opcode 尚未锁定；不生成默认号段，也不注册未配置的 handler。
/// DFO_COLLECT_OPS 只接受后续三侧证据完成锁定后的显式映射。
/// DFO_COLLECT_APPLY：显式配置映射时默认 1；未配置时保持零 handler。
/// </summary>
public sealed class Cn115CollectBoxOps
{
	public const string OpsVariable = "DFO_COLLECT_OPS";

	public const string FieldsVariable = "DFO_COLLECT_FIELDS";

	public const string RawVariable = "DFO_COLLECT_RAW";

	public const string WireVariable = "DFO_COLLECT_WIRE";

	public const string ApplyVariable = "DFO_COLLECT_APPLY";

	private static readonly IReadOnlyDictionary<Cn115CollectBoxCommand, string> DefaultFields = new Dictionary<Cn115CollectBoxCommand, string>
	{
		[Cn115CollectBoxCommand.Open] = "box",
		[Cn115CollectBoxCommand.Extend] = "box,item,seconds",
		[Cn115CollectBoxCommand.Place] = "box,position,item,quantity",
		[Cn115CollectBoxCommand.Take] = "box,position"
	};

	public IReadOnlyDictionary<Cn115CollectBoxCommand, ushort> OpCodes { get; init; } = new Dictionary<Cn115CollectBoxCommand, ushort>();

	public IReadOnlyDictionary<Cn115CollectBoxCommand, IReadOnlyList<string>> Fields { get; init; } = DefaultFields.ToDictionary(static p => p.Key, static p => (IReadOnlyList<string>)p.Value.Split(','));

	/// <summary>true 才真的动 cn115_collect_box / _slot；false = 只解析 + 落 COLLECT-DRY。</summary>
	public bool Apply { get; init; }

	public static Cn115CollectBoxOps FromEnvironment(IProtocolLog? log = null)
	{
		Dictionary<Cn115CollectBoxCommand, ushort> opCodes = new Dictionary<Cn115CollectBoxCommand, ushort>();
		Dictionary<Cn115CollectBoxCommand, IReadOnlyList<string>> fields = DefaultFields.ToDictionary(static p => p.Key, static p => (IReadOnlyList<string>)p.Value.Split(','));
		foreach (string pair in Split(Environment.GetEnvironmentVariable(OpsVariable)))
		{
			int eq = pair.IndexOf('=');
			if (eq <= 0)
			{
				continue;
			}
			string name = pair[..eq].Trim();
			string value = pair[(eq + 1)..].Trim();
			if (!Enum.TryParse(name, ignoreCase: true, out Cn115CollectBoxCommand command))
			{
				continue;
			}
			if (!ushort.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort opcode) || opcode == 0)
			{
				continue;
			}
			opCodes[command] = opcode;
		}
		foreach (string pair in Split(Environment.GetEnvironmentVariable(FieldsVariable)))
		{
			int eq = pair.IndexOf('=');
			if (eq <= 0)
			{
				continue;
			}
			if (!Enum.TryParse(pair[..eq].Trim(), ignoreCase: true, out Cn115CollectBoxCommand command))
			{
				continue;
			}
			fields[command] = pair[(eq + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		}
		bool explicitOps = opCodes.Count != 0;
		string? applyRaw = Environment.GetEnvironmentVariable(ApplyVariable);
		bool apply = string.IsNullOrWhiteSpace(applyRaw)
			? explicitOps
			: Truthy(applyRaw, fallback: false);
		Cn115CollectBoxOps ops = new Cn115CollectBoxOps
		{
			OpCodes = opCodes,
			Fields = fields,
			Apply = apply
		};
		if (ops.OpCodes.Count == 0)
		{
			log?.Write(
				ProtocolLogLevel.Info,
				"COLLECT",
				$"{OpsVariable} 未配置：缺少已锁定的 CN115 opcode，收集箱 handler 不注册；未知帧只观察",
				null);
		}
		else
		{
			log?.Write(ProtocolLogLevel.Info, "COLLECT", $"使用显式 opcode 映射 count={ops.OpCodes.Count} apply={(ops.Apply ? 1 : 0)}", null);
		}
		return ops;
	}

	private static bool Truthy(string? value, bool fallback)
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

	internal static IEnumerable<string> Split(string? value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			yield break;
		}
		foreach (string part in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			yield return part;
		}
	}
}

/// <summary>
/// 装配 + 未知帧观测。Attach 在 GameDispatcher 的字段初始化里调用，
/// 因此**任何异常都必须吞掉并保留原 handler 表**（这里抛 = 服务端起不来）。
/// </summary>
public static class Cn115TitleCollectWiring
{
	public const string TitleWireVariable = "DFO_TITLE_WIRE";

	/// <summary>
	/// 开服对账开关（默认开）。=0 时只保留「登录后第一次动称号簿」的单角色对账，
	/// 不扫全库 —— 库很大、只想先看日志时才关。
	/// </summary>
	public const string TitleReconcileVariable = "DFO_TITLE_RECONCILE";

	private static readonly object Gate = new();

	private static readonly ConcurrentDictionary<(byte Category, ushort OpCode), Observation> Observations = new();

	private static readonly object TitleCatalogRestoreGate = new();

	private static Cn115TitleBook? titleBook;

    private static Cn115TitleInitializationSnapshot? titleInitialization;

	private static Cn115TitleMoveCandidateStore? titleMoveCandidateStore;

	private static Cn115TitleAppearanceStore? titleAppearances;

	private static PvfTitleCollectionCatalog? restoredTitleCollection;

	/// <summary>
	/// 称号簿成就发放器（懒建：装配时刻 PVF 可能还没挂上，见 LazyPvfTitleCatalogCn115 同源原因）。
	/// 绑定当前的 PvfGameContent 实例，PVF 热重载后重建。
	/// </summary>
	private static Func<Cn115TitleAchievements?>? achievementsFactory;



	private static Func<Cn115CollectBoxes?>? collectBoxes;

	private static Cn115CollectBoxCatalog? collectCatalog;

	private static Cn115CollectBoxBuffCatalog? collectBuffs;

	private sealed class Observation
	{
		public long Count;

		public int LastLength;
	}

	public static Cn115TitleBook? TitleBook => Volatile.Read(ref titleBook);

    public static Cn115TitleInitializationSnapshot? TitleInitialization => Volatile.Read(ref titleInitialization);

	/// <summary>The space=100 authority used by the Wire-110 title-book path and title synchronization.</summary>
	public static Cn115TitleMoveCandidateStore? TitleMoveCandidateStore => Volatile.Read(ref titleMoveCandidateStore);

	public static Cn115TitleAppearanceStore? TitleAppearances => Volatile.Read(ref titleAppearances);

	public static Cn115CollectBoxCatalog? CollectCatalog => Volatile.Read(ref collectCatalog);

	/// <summary>称号簿成就发放器（首次调用时按当前 PVF 建表；PVF 不可用返回 null）。GM/自测入口。</summary>
	public static Cn115TitleAchievements? Achievements()
	{
		Func<Cn115TitleAchievements?>? factory = Volatile.Read(ref achievementsFactory);
		return factory?.Invoke();
	}

	/// <summary>
	/// 登录后的持久状态恢复（后台任务里调用，绝不抛）：
	///   ① 由服务端存档核对可精确判定的称号簿成就；
	///   ② 称号幻化重载恢复（更新日志 481 行「重新登录后保留已选择外观」）。
	/// 成就补发只处理 PVF + 存档已能证明的条件；canonical Wire-110 会原子迁移唯一的背包实例或创建缺失实例，
	/// 不会覆盖/复制装备页(space=3)、仓库或多实例物品。
	/// </summary>
	public static void OnLogin(long account, long character, long? connectionId, IProtocolLog? log)
	{
		if (log is null || account <= 0 || character <= 0)
		{
			return;
		}
		// Restore PVF slot bindings and canonicalize legacy owner rows before evaluating rewards.
		RestoreTitleCatalogMappings(log);
		Cn115TitleBook? book = TitleBook;
		if (book is null)
		{
			return;
		}
		try
		{
			book.RestoreIllusion(account, character, connectionId);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-ILLUSION", $"character={character} restore failed: {ex.GetType().Name}: {ex.Message}", connectionId);
		}
		try
		{
			// Reconcile facts already persisted during an older login/session. Report is idempotent;
			// the regular title sync runs afterward and reads the committed canonical rows.
			Achievements()?.Report(account, character, connectionId);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-ACHIEVEMENT", $"character={character} report failed: {ex.GetType().Name}: {ex.Message}", connectionId);
		}
	}

	/// <summary>
	/// 交任务成功后的定向核对（更新日志 447 行「完成后的称号发放」）。只处理把 <paramref name="quest"/>
	/// 写成前置 [clear quest] 的收集任务，或收集任务本身就是它 —— 不做全量扫描。
	/// </summary>
	public static TitleGrantReportCn115 OnQuestFinished(long account, long character, int quest, long? connectionId, IProtocolLog? log)
	{
		TitleGrantReportCn115 empty = new(0, 0, 0, 0, 0, 0);
		if (log is null || account <= 0 || character <= 0 || quest <= 0)
		{
			return empty;
		}
		try
		{
			RestoreTitleCatalogMappings(log);
			TitleGrantReportCn115 report = Achievements()?.ReportAfterQuest(account, character, quest, connectionId)
				?? new TitleGrantReportCn115(0, 0, 0, 0, 0, 0);
			if (report.Granted > 0)
			{
				log.Write(
					ProtocolLogLevel.Info,
					"TITLE-ACHIEVEMENT",
					$"character={character} quest={quest} granted={report.Granted}",
					connectionId);
			}
			return report;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-ACHIEVEMENT", $"character={character} quest={quest} grant failed: {ex.GetType().Name}: {ex.Message}", connectionId);
			return empty;
		}
	}

	/// <summary>After the successful C34 response, refresh only canonical categories touched by its report.</summary>
	public static Task SyncQuestFinishedAsync(
		GameConnectionState connection, long account, long character, TitleGrantReportCn115 report,
		IProtocolLog log, CancellationToken ct)
		=> SyncQuestFinishedForSelectionAsync(connection, account, character, report, log, ct,
			Cn115TitleSync.CaptureSelection(connection));

	public static Task SyncQuestFinishedForSelectionAsync(
		GameConnectionState connection, long account, long character, TitleGrantReportCn115 report,
		IProtocolLog log, CancellationToken ct, Cn115TitleSync.SelectionToken selection)
		=> SyncQuestFinishedForSelectionAsync(connection, account, character, report, log, ct, selection, null);

    /// <summary>Stage actual new grants before the handler's first postcommit transport.</summary>
    public static void StageCommittedEntries(GameConnectionState connection, long account, long character,
        TitleGrantReportCn115 report, Cn115TitleSync.SelectionToken selection, Func<bool>? isCurrent = null,
        IProtocolLog? log = null)
    {
        try
        {
            Cn115TitleIncremental.Stage(connection, account, character,
                report.GrantedEntries.Select(entry => (entry.Category, entry.Index, checked((uint)entry.ItemId))),
                selection, isCurrent);
        }
        catch (Exception ex)
        {
            // A best-effort visual queue must not convert an already committed reward into an error.
            log?.Write(ProtocolLogLevel.Warn, "TITLE-INCREMENTAL", $"character={character} committed=1 stage failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
        }
    }

    public static async Task SyncQuestFinishedForSelectionAsync(
        GameConnectionState connection, long account, long character, TitleGrantReportCn115 report,
        IProtocolLog log, CancellationToken ct, Cn115TitleSync.SelectionToken selection, Func<bool>? isCurrent)
    {
        Cn115TitleMoveCandidateStore? store = TitleMoveCandidateStore;
        if (store is null || account <= 0 || character <= 0) return;
        try
        {
            StageCommittedEntries(connection, account, character, report, selection, isCurrent, log);
            var ownedSnapshot = Cn115TitleSync.CanonicalOwnedEntries(store, account, character);
            var canonical = ownedSnapshot.Select(entry => (entry.Category, entry.Index, Item: entry.ItemId)).ToHashSet();
            int[] categories = report.AffectedEntries
                .Where(entry => canonical.Contains((entry.Category, entry.Index, checked((uint)entry.ItemId))))
                .Select(entry => entry.Category).Distinct().Order().ToArray();
            await Cn115TitleIncremental.PublishAsync(connection, store, account, character,
                categories, log, ct, selection, isCurrent).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Authority has committed. A transport/projection failure is not a grant failure.
            log.Write(ProtocolLogLevel.Warn, "TITLE-SYNC", $"origin=quest-finish character={character} committed=1 refresh failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
        }
    }

	/// <summary>
	/// Restore dynamic wildcard title coordinates from the authoritative space=100 rows once per
	/// PVF collection catalog instance. This runs before 344 projection and before fresh reservations.
	/// </summary>
	public static int RestoreTitleCatalogMappings(IProtocolLog? log = null)
	{
		Cn115TitleMoveCandidateStore? store = Volatile.Read(ref titleMoveCandidateStore);
		PvfTitleCollectionCatalog? collection = Cn115TitleReplies.Catalog;
		if (store is null || collection is null)
		{
			return 0;
		}
		lock (TitleCatalogRestoreGate)
		{
			if (ReferenceEquals(restoredTitleCollection, collection))
			{
				return 0;
			}
			int restored = store.RestoreCatalogMappings(collection);
			int repaired = store.RepairMissingAchievementItems(collection, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
			restoredTitleCollection = collection;
			log?.Write(ProtocolLogLevel.Info, "TITLE-CANDIDATE", $"restored persistent PVF title slot bindings={restored} repairedLegacyAchievementRows={repaired}", null);
			return restored + repaired;
		}
	}

	/// <summary>收集箱域服务（首次调用时从 PVF 建表；PVF 不可用返回 null）。自测/GM 用。</summary>
	public static Cn115CollectBoxes? CollectBoxes()
	{
		Func<Cn115CollectBoxes?>? factory = Volatile.Read(ref collectBoxes);
		return factory?.Invoke();
	}

	/// <summary>GameDispatcher 的唯一装配入口（与 Cn115AuctionRegistration.Attach 同形态）。</summary>
	public static IReadOnlyList<IGameMessageHandler> Attach(
		IProtocolLog log,
		IEnumerable<IGameMessageHandler> existing,
		Func<uint, byte[]>? titleItemStateFactory = null,
		string? authoritativeMainDatabasePath = null,
		Cn115Inventory? titleInventory = null,
		Cn115TitleUseRuntime? titleUseRuntime = null)
	{
		ArgumentNullException.ThrowIfNull(existing);
		List<IGameMessageHandler> all = new List<IGameMessageHandler>(existing);
		if (log is null)
		{
			return all;
		}
		lock (Gate)
		{
			HashSet<(byte, ushort)> used = all.Select(static h => (h.Category, h.OpCode)).ToHashSet();
			try
			{
				AttachTitleBook(log, all, used, titleItemStateFactory, authoritativeMainDatabasePath, titleInventory, titleUseRuntime);
			}
			catch (Exception ex)
			{
				log.Write(ProtocolLogLevel.Warn, "TITLE", $"称号簿装配失败（handler 表保持原样）：{ex.GetType().Name}: {ex.Message}", null);
				if (titleUseRuntime is not null) throw new InvalidOperationException("Enabled title use requires successful canonical title wiring", ex);
			}
			try
			{
				AttachCollectBoxes(log, all, used, authoritativeMainDatabasePath);
			}
			catch (Exception ex)
			{
				log.Write(ProtocolLogLevel.Warn, "COLLECT", $"收集箱装配失败（handler 表保持原样）：{ex.GetType().Name}: {ex.Message}", null);
			}
			return all;
		}
	}

	private static void AttachTitleBook(
		IProtocolLog log,
		List<IGameMessageHandler> all,
		HashSet<(byte, ushort)> used,
		Func<uint, byte[]>? titleItemStateFactory,
		string? authoritativeMainDatabasePath,
		Cn115Inventory? titleInventory,
		Cn115TitleUseRuntime? titleUseRuntime)
	{
		if (!Truthy(Environment.GetEnvironmentVariable(TitleWireVariable), fallback: true))
		{
			log.Write(ProtocolLogLevel.Info, "TITLE", $"{TitleWireVariable}=0：称号簿不装配（C2S (1,404) 仍由未知帧观测兜底）", null);
			return;
		}
		Cn115TitleBookOptions options = Cn115TitleBookOptions.FromEnvironment();
		// GameDispatcher is assembled with the same ServerConfig/SqliteConnectionFactory
		// that booted the authoritative store. Prefer that exact path: config may have
		// been supplied via --config while cwd and executable-relative discovery point
		// elsewhere. Never create a sidecar DB on fallback when an authoritative path
		// was supplied but is invalid.
		string? database = string.IsNullOrWhiteSpace(authoritativeMainDatabasePath)
			? MainDatabase()
			: MainDatabaseLocator.ResolveConfiguredDatabase(authoritativeMainDatabasePath);
		if (database is null)
		{
			// 不新建空库：库路径解析不出来（server.json 的 dataDirectory 与 DFO_MAIN_DB 都没命中，
			// 且老布局也没有现存库）时整体跳过，C2S (1,404) 退回未知帧观测。
			log.Write(ProtocolLogLevel.Warn, "TITLE", string.IsNullOrWhiteSpace(authoritativeMainDatabasePath)
				? "找不到主库（DFO_MAIN_DB / server.json 的 dataDirectory 均未命中）：称号簿不装配，不新建空库"
				: $"ServerConfig 主库路径不存在或无 character 表：{authoritativeMainDatabasePath}；称号簿不装配，不新建空库", null);
			return;
		}
		SqliteConnectionFactory factory = new SqliteConnectionFactory(database);
		// 存储层的容量 = 业务层的容量（同一个钳制入口），否则「业务层放行 slot 9、存储层只认 0..4」这种
		// 分叉会让 Place 抛/拒，而调用方已经在别处校验过了。
		Cn115TitleBookStore store = new Cn115TitleBookStore(factory, options.Capacity);
		store.EnsureSchema();
		if (store.LastRepairRows > 0)
		{
			// 开库时回收了脏行：越界槽 / 同称号多槽 / 槽里的称号不在拥有表 / 动画指向未拥有。
			// 这些正是「书里有、格子没有」和「格子永远清不掉」的来源，落一行便于对账。
			log.Write(ProtocolLogLevel.Warn, "TITLE", $"开库修复：回收 {store.LastRepairRows} 行脏数据（越界槽/重复槽/跨表幽灵/动画悬空），capacity={store.Capacity}", null);
		}
		else if (store.LastRepairRows < 0)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE", $"开库修复失败（唯一索引/消重未完成，本次靠 Place 的先删后插保证），capacity={store.Capacity}", null);
		}
		IGameMessageHandler? occupiedAppearance = all.FirstOrDefault(static h => h.Category == 1 && h.OpCode == TitleAppearanceCn115.OpCode);
		if (occupiedAppearance is not null)
		{
			throw new InvalidOperationException($"Required C560 title appearance route is already occupied by {occupiedAppearance.GetType().FullName}");
		}
		LazyPvfTitleCatalogCn115 catalog = new LazyPvfTitleCatalogCn115();
		// PVF may be installed after dispatcher assembly. Each operation captures
		// one current catalog object; a missing object closes writes without permanently
		// freezing a later valid installation or invalidating a persisted choice.
		Func<uint, int, int, bool> manualStoragePolicy = static (item, category, index) =>
		{
			PvfTitleCollectionCatalog? current = Cn115TitleReplies.Catalog;
			return current?.IsManualStorageSlot(item, category, index) == true;
		};
		Func<Func<uint, int, int, bool>?> canonicalSlotProvider = static () =>
		{
			PvfTitleCollectionCatalog? current = Cn115TitleReplies.Catalog;
			return current is null ? null : current.IsCanonicalSlot;
		};
		Cn115TitleAppearanceStore appearances = new(factory, catalog, titleInventory?.ItemsNeverExpire ?? false,
			canonicalSlotProvider: canonicalSlotProvider, retireInvalidOnRead: options.Apply);
		appearances.EnsureSchema();
		Volatile.Write(ref titleAppearances, appearances);
		Cn115TitleMoveCandidateStore moveCandidate = new Cn115TitleMoveCandidateStore(factory, options.Capacity, catalog, titleItemStateFactory, manualStoragePolicy, appearances.ReconcileSelection)
		{ NeverExpire = titleInventory?.ItemsNeverExpire ?? false, CanonicalSlot = (item, category, index) => canonicalSlotProvider()?.Invoke(item, category, index) == true };
		moveCandidate.EnsureSchema();
		if (titleUseRuntime is not null)
		{
			if (!used.Add((1, TitleProgressCn115.ProgressOpCode)))
				throw new InvalidOperationException("Required title use C409 route is occupied");
			PvfGameContent pinned = PvfGameContent.Current ?? throw new InvalidOperationException("Enabled title use requires PVF");
			PvfTitleCollectionCatalog collection = Cn115TitleReplies.Catalog ?? throw new InvalidOperationException("Enabled title use requires title catalog");
			titleUseRuntime.Bind(factory, moveCandidate, collection, pinned);
			all.Add(new Cn115TitleProgressHandler(titleUseRuntime, log));
		}
		else if (PvfGameContent.Current is { } progressContent && Cn115TitleReplies.Catalog is { } progressCatalog)
		{
			if (!used.Add((1, TitleProgressCn115.ProgressOpCode)))
				throw new InvalidOperationException("Required title completion C409 route is occupied");
			all.Add(new Cn115TitleProgressHandler(factory, progressContent.Items, progressCatalog, log));
		}
        Volatile.Write(ref titleInitialization, PvfGameContent.Current is { } initContent && Cn115TitleReplies.Catalog is { } initCatalog
            ? new Cn115TitleInitializationSnapshot(factory, initContent, initCatalog, titleUseRuntime) : null);
		Volatile.Write(ref titleMoveCandidateStore, moveCandidate);
		Cn115TitleBook book = new Cn115TitleBook(store, log, catalog, options.Capacity, moveCandidate, appearances)
		{
			InventoryContains = InventoryContains(factory, log),
			// 收藏表里没有的称号，客户端没有格子可画 ⇒ 放入必须在写库之前拒绝（否则只能不发回包）。
			ReserveDisplayable = Cn115TitleReplies.TryReserveDisplayableItem,
			ManualStorageSlot = manualStoragePolicy
		};
		Volatile.Write(ref titleBook, book);
		if (titleInventory is not null) titleInventory.TitleAppearances = appearances;
		all.Add(new Cn115TitleAppearanceHandler(appearances, log, options));
		used.Add((1, TitleAppearanceCn115.OpCode));
		log.Write(ProtocolLogLevel.Info, "TITLE", $"registered C2S (1,560) -> Cn115TitleAppearanceHandler apply={(options.Apply ? 1 : 0)}", null);
		SqliteCharacterStore characters = new SqliteCharacterStore(factory);
		if (!used.Add((1, Cn115TitleWire847Handler.OpCode847)))
		{
			throw new InvalidOperationException("Required current-client title action C847 route is already occupied");
		}
		all.Add(new Cn115TitleWire847Handler(book, store, characters, new SqliteInventoryStore(factory), log));
		log.Write(ProtocolLogLevel.Info, "TITLE847", "registered current-client C2S(1,847) animation/release handler with TitleInventorySnapshot validation", null);
		Cn115TitleInventoryProjection? inventoryProjection = titleInventory is null ? null : new Cn115TitleInventoryProjection(titleInventory, characters, log);
		Cn115TitleBookHandler handler = new Cn115TitleBookHandler(book, characters, log, options, moveCandidate, inventoryProjection);
		IReadOnlyList<IGameMessageHandler> list = Cn115TitleBookHandler.Attach(log, all, handler);
		all.Clear();
		all.AddRange(list);
		foreach (IGameMessageHandler added in list)
		{
			used.Add((added.Category, added.OpCode));
		}
		log.Write(
			ProtocolLogLevel.Info,
			"TITLE",
			$"称号簿已装配: apply={(options.Apply ? 1 : 0)} reply={Cn115TitleReplies.Letter(options.Reply)} capacity={options.Capacity} db={database} opcodes=C404{(options.ReleaseOp is ushort r ? $" C{r}" : string.Empty)}{(options.EquipOp is ushort e ? $" C{e}" : string.Empty)}",
			null);
		// 404/405 的 unverified candidate 规格路径（space=100 存储 + 回显四元组）。405 在这里注册；
		// DFO_TITLE_MOVE_CANDIDATE=0 时整体不注册 ⇒ 取出回到「必须显式给 DFO_TITLE_RELEASE_OP」的旧行为。
		AttachTitleMoveCandidate(log, all, used, moveCandidate, characters, options, inventoryProjection);
		// 拖拽后置同步（404 → 346）的开关状态：运维不必等到第一次拖拽才知道打没打开。
		Cn115TitleDragSync.LogConfiguration(log);
		AttachTitleRelease(log, all, used, book, characters, options);
		AttachTitleAchievements(log, book, characters, factory);
		// 开服对账（一次性）：旧版本把「玩家把称号拖到角色面板」那条 (space=3, slot=13) 的 (1,404)
		// 当成「放入称号簿」，库里因此留下「同一件称号既装备在槽 13、又挂在展示栏」的脏数据 ——
		// 玩家点「取出」无效，称号卡在槽 13 拿不下来。装配完成后对库里角色各修一次。
		ReconcileTitles(log, book, factory);
	}

	/// <summary>
	/// 开服对账：对库里的角色各跑一次幂等对账（幂等键 title-reconcile:{account}:{character}）。
	/// 只扫 GmCharacters() 返回的前 1000 个角色；账号更多的部分由「登录后第一次动称号簿」
	/// 的 ReconcileOnce 兜住 —— 两处调的是同一个幂等方法，重复跑一条都不会改。
	/// DFO_TITLE_RECONCILE=0 可整体关掉（默认开）；任何异常都只落日志，不影响装配。
	/// </summary>
	private static void ReconcileTitles(IProtocolLog log, Cn115TitleBook book, SqliteConnectionFactory factory)
	{
		if (!Truthy(Environment.GetEnvironmentVariable(TitleReconcileVariable), fallback: true))
		{
			log.Write(ProtocolLogLevel.Info, "TITLE-RECONCILE", $"{TitleReconcileVariable}=0：开服对账关闭（登录时的单角色对账仍然生效）", null);
			return;
		}
		try
		{
			SqliteInventoryStore inventory = new SqliteInventoryStore(factory);
			int scanned = 0;
			int repaired = 0;
			foreach (GmCharacter row in inventory.GmCharacters())
			{
				TitleReconcileReportCn115 report = book.Reconcile(row.AccountId, row.CharacterId);
				scanned++;
				if (report.Changed)
				{
					repaired++;
				}
			}
			log.Write(ProtocolLogLevel.Info, "TITLE-RECONCILE", $"开服对账完成: scanned={scanned} repaired={repaired}", null);
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-RECONCILE", $"开服对账失败（不影响称号簿装配）: {ex.GetType().Name}: {ex.Message}", null);
		}
	}

	/// <summary>
	/// unverified candidate 规格路径的挂载点（只加 405；404 由 Cn115TitleBookHandler 内部按同一个开关分流）。
	/// DFO_TITLE_MOVE_CANDIDATE=0 ⇒ 完全不注册，取出回到旧行为（必须显式 DFO_TITLE_RELEASE_OP 才有 405）。
	/// 装配失败绝不能让服务端起不来：本方法只被 try/catch 包住的 AttachTitleBook 调用。
	/// </summary>
	private static void AttachTitleMoveCandidate(
		IProtocolLog log,
		List<IGameMessageHandler> all,
		HashSet<(byte, ushort)> used,
		Cn115TitleMoveCandidateStore store,
		ICharacterStore characters,
		Cn115TitleBookOptions options,
		Cn115TitleInventoryProjection? inventoryProjection)
	{
		Cn115TitleMoveCandidateOptions wire = Cn115TitleMoveCandidateOptions.FromEnvironment();
		if (!wire.Enabled)
		{
			log.Write(
				ProtocolLogLevel.Info,
				"TITLE-CANDIDATE",
				$"{Cn115TitleMoveCandidateOptions.EnableVariable}=0：404 走旧路径（PlaceFromInventory + DFO_TITLE_REPLY），405 不注册（旧行为）",
				null);
			return;
		}
		if (options.ReleaseOp == Cn115TitleMoveCandidate.OutOfBookOp)
		{
			log.Write(
				ProtocolLogLevel.Warn,
				"TITLE-CANDIDATE",
				$"{Cn115TitleBookOptions.ReleaseOpVariable}={Cn115TitleMoveCandidate.OutOfBookOp} 与规格路径重复：405 交给 TITLE-CANDIDATE，旧的 Cn115TitleReleaseHandler 不再注册",
				null);
		}
		if (used.Add((Cn115TitleMoveCandidate.Category, Cn115TitleMoveCandidate.OutOfBookOp)))
		{
			all.Add(new Cn115TitleMoveCandidateHandler(store, characters, log, Cn115TitleMoveCandidate.OutOfBookOp, inventoryProjection));
			log.Write(
				ProtocolLogLevel.Info,
				"TITLE-CANDIDATE",
				$"registered C{Cn115TitleMoveCandidate.OutOfBookOp} and C404 profile=bag56 category=4 equip=0 apply={(Cn115TitleBookOptions.FromEnvironment(forBagMoves: true).Apply ? 1 : 0)}",
				null);
		}
		else
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-CANDIDATE", $"C{Cn115TitleMoveCandidate.OutOfBookOp} 已被占用：规格取出不注册（放入仍走 TITLE-CANDIDATE）", null);
		}
	}

	private static void AttachTitleRelease(
		IProtocolLog log,
		List<IGameMessageHandler> all,
		HashSet<(byte, ushort)> used,
		Cn115TitleBook book,
		ICharacterStore characters,
		Cn115TitleBookOptions options)
	{
		if (options.ReleaseOp is ushort releaseOp && releaseOp != 0)
		{
			if (used.Add((1, releaseOp)))
			{
				all.Add(new Cn115TitleReleaseHandler(book, characters, log, options, releaseOp));
				log.Write(ProtocolLogLevel.Info, "TITLE", $"取出已注册 C{releaseOp}（帧体按 u32@0=slot 读，先落 TITLE-RAW 再执行）", null);
			}
			else
			{
				log.Write(ProtocolLogLevel.Warn, "TITLE", $"取出 opcode C{releaseOp} 已被占用，不注册", null);
			}
		}
		else
		{
			log.Write(ProtocolLogLevel.Info, "TITLE", "C405 release opcode 未配置；C847 current-client animation/release route is active", null);
		}
		if (options.EquipOp == Cn115TitleWire847Handler.OpCode847)
		{
			log.Write(ProtocolLogLevel.Info, "TITLE", "DFO_TITLE_EQUIP_OP=847 matches the fixed current-client animation route", null);
		}
		else if (options.EquipOp is ushort equipOp && equipOp != TitleAppearanceCn115.OpCode)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE", $"DFO_TITLE_EQUIP_OP={equipOp} ignored: independent title appearance has fixed C560 routing", null);
		}
	if (options.IllusionOp is ushort illusionOp && illusionOp != 0)
	{
		if (used.Add((1, illusionOp)))
		{
			all.Add(new Cn115TitleIllusionHandler(book, characters, log, illusionOp, clear: false));
			log.Write(ProtocolLogLevel.Info, "TITLE-ILLUSION", $"幻化·选择已注册 C{illusionOp}（帧体按 u32@0=item 读；写库需 DFO_TITLE_APPLY=1）", null);
		}
		else
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-ILLUSION", $"幻化·选择 opcode C{illusionOp} 已被占用，不注册", null);
		}
	}
	if (options.IllusionClearOp is ushort illusionClearOp && illusionClearOp != 0)
	{
		if (used.Add((1, illusionClearOp)))
		{
			all.Add(new Cn115TitleIllusionHandler(book, characters, log, illusionClearOp, clear: true));
			log.Write(ProtocolLogLevel.Info, "TITLE-ILLUSION", $"幻化·解除已注册 C{illusionClearOp}（不看 body）", null);
		}
		else
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-ILLUSION", $"幻化·解除 opcode C{illusionClearOp} 已被占用，不注册", null);
		}
	}
}

/// <summary>
/// 称号簿成就发放器装配：只注册一个懒工厂（PVF 可能在 Attach 之后才挂上）。
/// 依赖三样东西，缺一样就不发：① etc/titlebook.etc 的（任务→称号）表；② 当前 PvfContentStore
/// （用 FindQuest 读收集任务条件）；③ 主库（character_finished_quest / character_item）。
/// </summary>
	private static void AttachTitleAchievements(IProtocolLog log, Cn115TitleBook book, SqliteCharacterStore characters, SqliteConnectionFactory factory)
{
	SqliteInventoryStore inventory = new SqliteInventoryStore(factory);
	Cn115TitleAchievements? built = null;
	PvfGameContent? bound = null;
	object gate = new object();
	Func<Cn115TitleAchievements?> factoryFunc = delegate
	{
		PvfGameContent? content = PvfGameContent.Current;
		if (content is null)
		{
			return null;
		}
		lock (gate)
		{
			if (built is not null && ReferenceEquals(bound, content))
			{
				return built;
			}
			try
			{
				PvfTitleCollectionCatalog? collection = Cn115TitleReplies.Catalog;
				if (collection is null)
				{
					return null;
				}
				built = new Cn115TitleAchievements(
					collection,
					content.Items,
					characters,
					book,
					log,
					(account, character) => characters.CompletedQuests(account, character))
				{
					CarriedItemQuantities = (account, character) =>
					{
						var snapshot = inventory.ReadTitleInventorySnapshot(account, character);
						return Cn115TitleItemQuantities.Build(snapshot.Items, snapshot.SharedMaterials,
							snapshot.PendingSharedMaterialItems, content.Items);
					}
				};
				bound = content;
				log.Write(
					ProtocolLogLevel.Info,
					"TITLE-ACHIEVEMENT",
					$"catalog ready entries={collection.Entries.Count}（etc/titlebook.etc 的「收集任务→称号」格）",
					null);
				return built;
			}
			catch (Exception ex)
			{
				log.Write(ProtocolLogLevel.Warn, "TITLE-ACHIEVEMENT", $"catalog build failed: {ex.GetType().Name}: {ex.Message}", null);
				return null;
			}
		}
	};
	Volatile.Write(ref achievementsFactory, factoryFunc);
}

	private static void AttachCollectBoxes(IProtocolLog log, List<IGameMessageHandler> all, HashSet<(byte, ushort)> used, string? authoritativeMainDatabasePath)
	{
		if (!Truthy(Environment.GetEnvironmentVariable(Cn115CollectBoxOps.WireVariable), fallback: true))
		{
			log.Write(ProtocolLogLevel.Info, "COLLECT", $"{Cn115CollectBoxOps.WireVariable}=0：收集箱不装配", null);
			return;
		}
		string? collectDatabase = string.IsNullOrWhiteSpace(authoritativeMainDatabasePath)
			? MainDatabase()
			: MainDatabaseLocator.ResolveConfiguredDatabase(authoritativeMainDatabasePath);
		if (collectDatabase is null)
		{
			log.Write(ProtocolLogLevel.Warn, "COLLECT", string.IsNullOrWhiteSpace(authoritativeMainDatabasePath)
				? "找不到主库（DFO_MAIN_DB / server.json 的 dataDirectory 均未命中）：收集箱不装配，不新建空库"
				: $"ServerConfig 主库路径不存在或无 character 表：{authoritativeMainDatabasePath}；收集箱不装配，不新建空库", null);
			return;
		}
		SqliteConnectionFactory factory = new SqliteConnectionFactory(collectDatabase);
		SqliteCharacterStore characters = new SqliteCharacterStore(factory);
		Func<Cn115CollectBoxes?> service = BuildCollectBoxService(factory, log);
		Volatile.Write(ref collectBoxes, service);
		Cn115CollectBoxOps ops = Cn115CollectBoxOps.FromEnvironment(log);
		if (ops.OpCodes.Count == 0)
		{
			log.Write(
				ProtocolLogLevel.Info,
				"COLLECT",
				$"{Cn115CollectBoxOps.OpsVariable} 未配置：缺少已锁定的 CN115 opcode；处理器不注册，原始帧观测保持开启",
				null);
			return;
		}
		foreach (KeyValuePair<Cn115CollectBoxCommand, ushort> pair in ops.OpCodes.OrderBy(static p => p.Value))
		{
			if (!used.Add((1, pair.Value)))
			{
				log.Write(ProtocolLogLevel.Warn, "COLLECT", $"opcode C{pair.Value}（{pair.Key}）已被占用，收集箱不注册该号", null);
				continue;
			}
			all.Add(new Cn115CollectBoxHandler(service, characters, log, pair.Key, pair.Value, ops.Fields[pair.Key], ops.Apply));
			log.Write(ProtocolLogLevel.Info, "COLLECT", $"收集箱已注册 C{pair.Value} -> {pair.Key} fields={string.Join(',', ops.Fields[pair.Key])} apply={(ops.Apply ? 1 : 0)}", null);
		}
	}

	/// <summary>
	/// 收集箱 catalog 懒建：PVF 可能还没挂上/或读不到，一次失败不能把服务钉死。
	/// 建表失败只记日志并返回 null（handler 里再判一次）。
	/// </summary>
	private static Func<Cn115CollectBoxes?> BuildCollectBoxService(SqliteConnectionFactory factory, IProtocolLog log)
	{
		Cn115CollectBoxStore store = new Cn115CollectBoxStore(factory);
		Cn115CollectBoxes? built = null;
		PvfGameContent? bound = null;
		object gate = new object();
		return delegate
		{
			PvfGameContent? content = PvfGameContent.Current;
			if (content is null)
			{
				return null;
			}
			lock (gate)
			{
				if (built is not null && ReferenceEquals(bound, content))
				{
					return built;
				}
				try
				{
					Cn115CollectBoxCatalog catalog = new Cn115CollectBoxCatalog(ScriptElement(content, Cn115CollectBoxCatalog.Script));
					Cn115CollectBoxBuffCatalog buffs = new Cn115CollectBoxBuffCatalog(ScriptElement(content, Cn115CollectBoxBuffCatalog.Script));
					Volatile.Write(ref collectCatalog, catalog);
					Volatile.Write(ref collectBuffs, buffs);
					int verified = catalog.Boxes.Count(static b => b.PositionLayoutVerified);
					log.Write(
						ProtocolLogLevel.Info,
						"COLLECT",
						$"catalog ready boxes={catalog.Boxes.Count} positionsVerified={verified} buffBoxes={buffs.Boxes.Count} source={catalog.SourceHash}",
						null);
					store.EnsureSchema();
					built = new Cn115CollectBoxes(catalog, buffs, store);
					bound = content;
					return built;
				}
				catch (Exception ex)
				{
					log.Write(ProtocolLogLevel.Warn, "COLLECT", $"catalog build failed: {ex.GetType().Name}: {ex.Message}", null);
					return null;
				}
			}
		};
	}

	/// <summary>
	/// PVF 脚本 → catalog 期望的 JsonElement。
	/// 形状必须是 <c>{"tokens": [[kind, value], …], "sha256": "…"}</c> ——
	/// Cn115CollectBoxCatalog/Cn115CollectBoxBuffCatalog 的构造器只认 <c>script.tokens</c>；
	/// 旧实现直接返回裸数组 <c>[[kind,value],…]</c>，于是 <c>TryGetProperty("tokens")</c> 永远 false，
	/// catalog 恒为 0 箱（每个收集箱请求都回「无效收集箱」）。这是接线前就存在的静默空表 bug。
	/// sha256 用 UTF-16 原文算，只作日志对账字段（catalog.SourceHash）。
	/// 与 PvfGameContent.Fields 同构造：PvfDocuments.Value 决定数字/字符串类型。
	/// </summary>
	internal static JsonElement ScriptElement(PvfGameContent content, string path)
	{
		IReadOnlyList<PvfToken> tokens = content.Source.Read(path);
		object?[][] rows = new object?[tokens.Count][];
		for (int i = 0; i < tokens.Count; i++)
		{
			rows[i] = new object?[2] { tokens[i].Kind, PvfDocuments.Value(tokens[i]) };
		}
		string text = content.Source.ReadText(path);
		string sha256 = Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(text))).ToLowerInvariant();
		return JsonSerializer.SerializeToElement(new Dictionary<string, object?>
		{
			["tokens"] = rows,
			["sha256"] = sha256
		});
	}

	/// <summary>
	/// 「客户端指向的背包格子真的持有这件称号」——不注入就退化为只记日志（本地单机口径）。
	/// 查询异常一律返回 false（fail-closed）：旧实现 catch 后 return true，
	/// 于是一次 DB 抖动就把客户端自报的 item 当成真的持有，直接写进「已拥有」表（幽灵称号）。
	/// 宁可这一下放进失败（玩家重点一次即可），也不能凭一条查不动的语句给账号加称号。
	/// </summary>
	private static Func<long, long, int, int, int, bool> InventoryContains(SqliteConnectionFactory factory, IProtocolLog log)
	{
		SqliteInventoryStore inventory = new SqliteInventoryStore(factory);
		return delegate (long account, long character, int space, int slot, int itemId)
		{
			try
			{
				foreach (InventoryItemRecord record in inventory.List(account, character))
				{
					if (record.Address.Space == space && record.Address.Slot == slot)
					{
						return record.Item == (uint)itemId;
					}
				}
				return false;
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				log.Write(
					ProtocolLogLevel.Warn,
					"TITLE",
					$"character={character} inventory check failed at space={space} slot={slot} item={itemId}: {ex.GetType().Name}: {ex.Message}（按「不在背包」处理，不写库）",
					0L);
				return false;
			}
		};
	}

	/// <summary>
	/// 未被任何 handler 接住的 C2S 帧：落 COLLECT-RAW（默认开）与 TITLE-RAW（默认关，只点取出时开）。
	/// 去重：同一 (cat,op) 前 3 帧写全 hex，之后每 100 帧写一行计数，避免刷爆日志。
	/// 绝不抛、绝不回包。
	/// </summary>
	public static void ObserveUnknown(IProtocolLog log, GameConnectionState? connection, byte category, ushort opcode, ReadOnlySpan<byte> frame)
	{
		if (log is null)
		{
			return;
		}
		try
		{
			bool collectRaw = Truthy(Environment.GetEnvironmentVariable(Cn115CollectBoxOps.RawVariable), fallback: true);
			bool titleRaw = Truthy(Environment.GetEnvironmentVariable(Cn115TitleBookOptions.RawVariable), fallback: false);
			if (!collectRaw && !titleRaw)
			{
				return;
			}
			Observation observation = Observations.GetOrAdd((category, opcode), static _ => new Observation());
			long count = Interlocked.Increment(ref observation.Count);
			observation.LastLength = frame.Length;
			if (count > 3 && count % 100 != 0)
			{
				return;
			}
			int length = frame.Length > 96 ? 96 : frame.Length;
			string hex = Convert.ToHexString(frame.Slice(0, length).ToArray());
			long? id = connection?.ConnectionId;
			if (collectRaw)
			{
				log.Write(ProtocolLogLevel.Info, "COLLECT-RAW", $"cat={category} op={opcode} len={frame.Length} n={count} body={hex}", id);
			}
			if (titleRaw)
			{
				log.Write(ProtocolLogLevel.Info, "TITLE-RAW", $"(cat={category},op={opcode}) len={frame.Length} n={count} hex={hex}", id);
			}
		}
		catch
		{
			// 观测永远不能影响派发。
		}
	}

	/// <summary>
	/// 主库路径：统一走 <see cref="MainDatabaseLocator"/>（DFO_MAIN_DB → server.json 的
	/// dataDirectory/databaseFile → 老布局 cwd\data）。解析不出来返回 null。
	/// 旧实现自己按 cwd 优先探库并在探不到时回落 cwd 路径，配 ReadWriteCreate 会在发布目录
	/// 新建空库 —— 称号簿因此抛 "no such table: character"，已废弃。
	/// </summary>
	public static string? MainDatabase()
	{
		return MainDatabaseLocator.Resolve();
	}

	private static bool Truthy(string? value, bool fallback)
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
/// 取出（客户端 Release 按钮）。opcode 未取证 ⇒ 只有 DFO_TITLE_RELEASE_OP 显式给出才注册；
/// 帧体形状也未取证 ⇒ 先落 TITLE-RAW（原始 body），再按 u32@0 = slot 读。
/// 这个「按 u32@0 读」是显式声明的临时契约，实测出真形状后改这里即可。
/// </summary>
public sealed class Cn115TitleReleaseHandler(
	Cn115TitleBook book,
	ICharacterStore characters,
	IProtocolLog log,
	Cn115TitleBookOptions options,
	ushort opcode) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		if (connection.Session.AccountId is not long accountId || connection.Session.SelectedCharacterId is not long characterId)
		{
			return;
		}
		if (characters.Find(accountId, characterId) is null)
		{
			return;
		}
		// 取出前先对账一次（幂等）：如果这件称号正处在「既装备在槽 13、又被展示栏认领」的旧污染里，
		// 先按装备槽优先把它修成单一归属，再执行取出 —— 否则取出会清掉一条不存在的展示行，
		// 玩家看到的就是「点取出没反应、称号卡在槽 13」。
		try
		{
			book.ReconcileOnce(accountId, characterId, connection.ConnectionId);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-RECONCILE", $"character={characterId} 取出前对账失败（继续执行取出）: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
		}
		byte[] body;
		try
		{
			body = Cn115AvatarFamilyWire.OpenBody(connection, opcode, frame.Span);
		}
		catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE", $"C2S {opcode} body could not be opened: {ex.Message}", connection.ConnectionId);
			return;
		}
		log.Write(ProtocolLogLevel.Info, "TITLE-RAW", $"(cat=1,op={opcode}) release len={body.Length} hex={Convert.ToHexString(body.Length > 96 ? body[..96] : body)}", connection.ConnectionId);
		if (body.Length < 4)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE", $"release body is {body.Length}B, needs >=4B for u32 slot; recorded only", connection.ConnectionId);
			return;
		}
		int slot = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(0, 4));
		TitleBookOutcome outcome;
		try
		{
			outcome = book.Remove(accountId, characterId, slot);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE", $"release slot={slot} failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			return;
		}
		log.Write(
			ProtocolLogLevel.Info,
			"TITLE-REMOVE",
			$"character={characterId} slot={slot} -> {outcome.Status} reason={outcome.Reason ?? "-"} occupied={outcome.View?.Occupied}/{outcome.View?.Capacity}",
			connection.ConnectionId);
		await Cn115TitleReplies.SendAsync(connection, options.Reply, outcome, slot, 0, log, ct).ConfigureAwait(continueOnCapturedContext: false);
	}
}

/// <summary>
/// 称号幻化（选择 / 解除）。opcode 未取证 ⇒ 只有运营商显式给号才注册：
///   DFO_TITLE_ILLUSION_OP       = 选择（body u32@0 = 外观称号 item）
///   DFO_TITLE_ILLUSION_CLEAR_OP = 解除（不看 body）
/// 与取出（Release）/替换动画（Equip）同一条规矩：先落 TITLE-RAW 再执行，号是猜的不写库就靠 apply 挡。
/// 写的是独立表 cn115_character_title_illusion —— 不碰 character_item(space=3, slot=13)
/// 的装备称号，也不碰 state[212]，名称装饰（装备槽 30）的 NameTagStats/NameTagEntity 完全不受影响。
/// </summary>
public sealed class Cn115TitleIllusionHandler(
	Cn115TitleBook book,
	ICharacterStore characters,
	IProtocolLog log,
	ushort opcode,
	bool clear) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		if (connection.Session.AccountId is not long accountId || connection.Session.SelectedCharacterId is not long characterId)
		{
			return;
		}
		if (characters.Find(accountId, characterId) is null)
		{
			return;
		}
		byte[] body;
		try
		{
			body = Cn115AvatarFamilyWire.OpenBody(connection, opcode, frame.Span);
		}
		catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE", $"C2S {opcode} body could not be opened: {ex.Message}", connection.ConnectionId);
			return;
		}
		log.Write(
			ProtocolLogLevel.Info,
			"TITLE-RAW",
			$"(cat=1,op={opcode}) illusion-{(clear ? "clear" : "select")} len={body.Length} hex={Convert.ToHexString(body.Length > 96 ? body[..96] : body)}",
			connection.ConnectionId);
		int itemId = 0;
		if (!clear)
		{
			if (body.Length < 4)
			{
				log.Write(ProtocolLogLevel.Warn, "TITLE", $"illusion body is {body.Length}B, needs >=4B for u32 item; recorded only", connection.ConnectionId);
				return;
			}
			itemId = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(0, 4));
		}
		if (!Cn115TitleBookOptions.FromEnvironment().Apply)
		{
			// 号是猜的：只观测。开启写库要显式 DFO_TITLE_APPLY=1（与 404 的写权限一刀切同源）。
			log.Write(ProtocolLogLevel.Info, "TITLE-ILLUSION", $"character={characterId} {(clear ? "clear" : "select item=" + itemId)} -> observed-only(apply=0)", connection.ConnectionId);
			return;
		}
		TitleBookOutcome outcome;
		try
		{
			outcome = clear
				? book.ClearIllusion(accountId, characterId)
				: book.SelectIllusion(accountId, characterId, itemId);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			log.Write(ProtocolLogLevel.Warn, "TITLE-ILLUSION", $"character={characterId} illusion failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			return;
		}
		log.Write(
			ProtocolLogLevel.Info,
			"TITLE-ILLUSION",
			$"character={characterId} {(clear ? "clear" : "select item=" + itemId)} -> {outcome.Status} reason={outcome.Reason ?? "-"}",
			connection.ConnectionId);
		await Cn115TitleReplies.SendAsync(connection, Cn115TitleBookOptions.FromEnvironment().Reply, outcome, 0, itemId, log, ct).ConfigureAwait(continueOnCapturedContext: false);
	}
}

/// <summary>
/// Volatile new-achievement delivery, scoped to one connection/selection and exact token/key references.
/// Only committed new entries are staged. Failed sends retry on the next same-selection title event;
/// disconnect/reselection drops animation debt while normal N344/N345 recovers authoritative ownership.
/// This is deliberately not durable or cross-restart exactly-once; ambiguous postwrite failures can
/// repeat a visual notification, never an inventory transaction or reward grant.
/// </summary>
internal static class Cn115TitleIncremental
{
    private sealed class Scope
    {
        public long Account, Character;
        public Cn115TitleSync.SelectionToken Selection;
        public byte[]? Keys;
        public string? Token;
        public long Generation;
        public readonly HashSet<(int Category, int Index, uint Item)> Pending = new();
        public readonly HashSet<(int Category, int Index, uint Item)> Delivered = new();
        public readonly SemaphoreSlim Publisher = new(1, 1);
    }
    private static readonly ConditionalWeakTable<GameConnectionState, Scope> Scopes = new();
    // Committed ownership is display state. It does not authorize inventory/book moves.
    private static bool Enabled() => Cn115TitleSync.SyncEnabled;
    private static Scope? Capture(GameConnectionState connection, long account, long character,
        Cn115TitleSync.SelectionToken selection, Func<bool>? isCurrent)
    {
        if (!Enabled() || connection.Cn115KeyMaterial is not { Length: 334 } keys
            || !Cn115TitleSync.IsCurrentSelection(connection, account, character, selection)
            || isCurrent?.Invoke() == false) return null;
        string? capturedToken = connection.Session.Token;
        Scope scope = Scopes.GetOrCreateValue(connection);
        lock (scope)
        {
            // Do not let a caller that became stale while waiting replace a newer scope's queue.
            if (!Cn115TitleSync.IsCurrentSelection(connection, account, character, selection)
                || !ReferenceEquals(keys, connection.Cn115KeyMaterial)
                || !ReferenceEquals(capturedToken, connection.Session.Token) || isCurrent?.Invoke() == false) return null;
            if (scope.Account != account || scope.Character != character || scope.Selection != selection
                || !ReferenceEquals(scope.Keys, keys) || !ReferenceEquals(scope.Token, connection.Session.Token))
            {
                scope.Account = account; scope.Character = character; scope.Selection = selection;
                scope.Keys = keys; scope.Token = connection.Session.Token; scope.Generation++;
                scope.Pending.Clear(); scope.Delivered.Clear();
            }
        }
        return scope;
    }
    internal static void Stage(GameConnectionState connection, long account, long character,
        IEnumerable<(int Category, int Index, uint Item)> entries, Cn115TitleSync.SelectionToken selection,
        Func<bool>? isCurrent)
    {
        Scope? scope = Capture(connection, account, character, selection, isCurrent);
        var store = Cn115TitleCollectWiring.TitleMoveCandidateStore;
        if (scope is null || store is null) return;
        long generation; lock (scope) generation = scope.Generation;
        var canonical = Cn115TitleSync.CanonicalOwnedEntries(store, account, character)
            .Select(entry => (entry.Category, entry.Index, Item: entry.ItemId)).ToHashSet();
        lock (scope)
        {
            if (scope.Generation != generation || scope.Selection != selection || scope.Account != account
                || scope.Character != character || !ReferenceEquals(scope.Keys, connection.Cn115KeyMaterial)
                || !ReferenceEquals(scope.Token, connection.Session.Token)
                || !Cn115TitleSync.IsCurrentSelection(connection, account, character, selection) || isCurrent?.Invoke() == false) return;
            foreach (var entry in entries)
                if (canonical.Contains(entry) && Cn115TitleReplies.HasEntryNotification(entry.Category, entry.Index, entry.Item)
                    && !scope.Delivered.Contains(entry)) scope.Pending.Add(entry);
        }
    }
    internal static async Task PublishAsync(GameConnectionState connection, Cn115TitleMoveCandidateStore store,
        long account, long character, IEnumerable<int> affectedCategories, IProtocolLog log, CancellationToken ct,
        Cn115TitleSync.SelectionToken selection, Func<bool>? isCurrent, IReadOnlySet<uint>? projectedProgress = null)
    {
        Scope? scope = Capture(connection, account, character, selection, isCurrent);
        if (scope is null) return;
        long generation; byte[]? keys; string? sessionToken;
        lock (scope) { generation = scope.Generation; keys = scope.Keys; sessionToken = scope.Token; }
        IReadOnlyList<Cn115OwnedTitleEntryCandidate>? ownedSnapshot = null;
        bool Current()
        {
            if (!Cn115TitleSync.IsCurrentSelection(connection, account, character, selection)
                || !ReferenceEquals(keys, connection.Cn115KeyMaterial)
                || !ReferenceEquals(sessionToken, connection.Session.Token))
            {
                lock (scope) if (scope.Generation == generation)
                {
                    scope.Pending.Clear(); scope.Delivered.Clear(); scope.Generation++;
                }
                return false;
            }
            if (ct.IsCancellationRequested || !Enabled() || isCurrent?.Invoke() == false
                || (ownedSnapshot is not null && !Cn115TitleSync.OwnedSnapshotCurrent(store, account, character, -1, ownedSnapshot))) return false;
            lock (scope) return scope.Generation == generation;
        }
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, connection.Disconnected);
        await scope.Publisher.WaitAsync(lifetime.Token).ConfigureAwait(false);
        try
        {
            if (!Current()) return;
            ownedSnapshot = Cn115TitleSync.CanonicalOwnedEntries(store, account, character);
            var canonical = ownedSnapshot.Select(entry => (entry.Category, entry.Index, Item: entry.ItemId)).ToHashSet();
            int[] categories;
            lock (scope)
            {
                scope.Pending.RemoveWhere(entry => !canonical.Contains(entry));
                categories = affectedCategories.Concat(scope.Pending.Select(entry => entry.Category)).Distinct().Order().ToArray();
            }
            {
                (int Category, int Index, uint Item)[] pendingProgress;
                lock (scope) pendingProgress = scope.Pending.OrderBy(entry => entry.Category).ThenBy(entry => entry.Index).ToArray();
                foreach (var entry in pendingProgress)
                {
                    if (!Current()) return;
                    byte[] announcement = Cn115TitleReplies.Entry(entry.Category, entry.Index, entry.Item);
                    uint quest = BinaryPrimitives.ReadUInt32LittleEndian(announcement);
                    if (projectedProgress?.Contains(quest) == true) continue;
                    bool sent = await Cn115TitleReplies.TrySendAsync(connection, TitleProgressCn115.ProgressOpCode,
                        TitleProgressCn115.BuildSuccess(new TitleProgressCn115.State(quest, 0, true)),
                        "TITLE-INCREMENTAL-COMPLETE", log, lifetime.Token, 1, Current).ConfigureAwait(false);
                    if (!sent || !Current()) return;
                }
            }
            foreach (int category in categories)
            {
                var entries = ownedSnapshot.Where(entry => entry.Category == category).OrderBy(entry => entry.Index).ToArray();
                foreach (int bank in new[] { 0, 1 })
                {
                    if (!Current()) return;
                    bool sent = await Cn115TitleReplies.TrySendAsync(connection, Cn115TitleReplies.BatchOpCodeValue,
                        Cn115TitleReplies.OwnedBatch(category, entries, bank), "TITLE-INCREMENTAL-BATCH", log, lifetime.Token,
                        Cn115TitleReplies.EntryCategory, Current).ConfigureAwait(false);
                    if (!sent || !Current()) return; // N346 never precedes either required canonical bank.
                }
                (int Category, int Index, uint Item)[] pending;
                lock (scope) pending = scope.Pending.Where(entry => entry.Category == category).OrderBy(entry => entry.Index).ToArray();
                foreach (var entry in pending)
                {
                    if (!Current()) return;
                    // The optional acquisition animation is independent of completion and both ownership banks.
                    if (Cn115P0Switches.Read("DFO_TITLE_SYNC_346"))
                    {
                        bool sent = await Cn115TitleReplies.TrySendCommittedEntryAsync(connection, entry.Category,
                            entry.Index, entry.Item, log, lifetime.Token, Current).ConfigureAwait(false);
                        if (!sent || !Current()) return;
                    }
                    lock (scope) { scope.Pending.Remove(entry); scope.Delivered.Add(entry); }
                }
            }
        }
        finally { scope.Publisher.Release(); }
    }
}
