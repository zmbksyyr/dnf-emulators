using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

/*
 * Legacy drag post-sync compatibility path, gated by DFO_TITLE_DRAG_SYNC and
 * the common DFO_TITLE_SYNC_346 send gate. MoveCandidate no longer calls this path.
 *
 * Fixed DNF.exe native execution corrected the former assumptions:
 * - Ordinary404 moves the source bag slot f1 into tableA[category]/index.
 * - 404 calls UI refresh0x71CCB20, which reaches setter0x71CC582 with acquired=0.
 * - 346 can reach that setter with acquired=1; it is not the only caller.
 * - Canonical344 bankB(mode0) before404 lets either active bank remain owned.
 * MoveCandidate therefore uses commit→344B→404→inventory projection, without post404
 * 346/344 resets. Keep the legacy path/configuration for explicitly selected
 * old reply modes; its historical order does not establish a native contract.
 *
 * Existing switches: DFO_TITLE_DRAG_SYNC, _ORDER, _GAP_MS, _FALLBACK, _BANKS,
 * _ENTRY_MODE and _BUDGET_MS. No runtime default is changed here.
 */

/// <summary>
/// 「404 搬运之后再补 346」的拖拽后置同步。只在 404 真的发出去（cat=1，成功）
/// 之后才被 <see cref="Cn115TitleReplies.SendAsync(GameConnectionState, Cn115TitleReplyMode, TitleBookOutcome?, int, int, IProtocolLog, CancellationToken, byte[]?, int, int)"/>
/// 调用：那时客户端已经收到搬运指令，补 346 才有意义。
/// </summary>
public static class Cn115TitleDragSync
{
	/// <summary>总开关（默认 1）。=0 ⇒ 不发任何后置帧。</summary>
	public const string EnableVariable = "DFO_TITLE_DRAG_SYNC";

	/// <summary>帧序：<c>404-&gt;346</c>（默认，搬运后补 346）或 <c>346-&gt;404</c>（= 不做后置，旧行为）。</summary>
	public const string OrderVariable = "DFO_TITLE_DRAG_SYNC_ORDER";

	/// <summary>404 与后置帧之间的间隔（毫秒，默认 50）。0 = 不主动等。</summary>
	public const string GapVariable = "DFO_TITLE_DRAG_SYNC_GAP_MS";

	/// <summary>fallback：<c>off</c>（默认）/ <c>resync</c>（每次都整页重同步该分类）/ <c>auto</c>（同称号重复拖拽才升级）。</summary>
	public const string FallbackVariable = "DFO_TITLE_DRAG_SYNC_FALLBACK";

	/// <summary>resync 时 344 要灌的容器组（默认 <c>0,1</c>：表 A + 表 B，理由见 Cn115TitleSync）。</summary>
	public const string BanksVariable = "DFO_TITLE_DRAG_SYNC_BANKS";

	/// <summary>Legacy configuration key retained for compatibility; N346 identity comes only from PVF.</summary>
	public const string EntryModeVariable = "DFO_TITLE_DRAG_SYNC_ENTRY_MODE";

	/// <summary>单个后置任务的总预算（毫秒，默认 10000）。超了就地停，绝不拖着连接不放。</summary>
	public const string BudgetVariable = "DFO_TITLE_DRAG_SYNC_BUDGET_MS";

	/// <summary>日志标签：每个后置任务一行 plan + 一行 done，每帧一行。</summary>
	public const string LogTag = "TITLE-DRAG";

	/// <summary>404 与 346 的先后（只有这两种，别的取值一律回落默认）。</summary>
	public enum FrameOrder
	{
		/// <summary>先 404（搬运）再 346（重置状态）—— 本文件要补的那一步。</summary>
		PlacementThenEntry = 0,

		/// <summary>只在 404 之前发 346：后置同步整体关闭。</summary>
		EntryThenPlacement = 1
	}

	/// <summary>第 ③ 步不生效时的升级策略。</summary>
	public enum FallbackMode
	{
		/// <summary>只补一条 346（默认）。</summary>
		Off = 0,

		/// <summary>每次都做「346 单条 + 344 整页 + 346 逐条」。</summary>
		Resync = 1,

		/// <summary>同一件称号在本连接里第 2 次被拖拽时才升级成 <see cref="Resync"/>。</summary>
		Auto = 2
	}

	/// <summary>一次解析出来的配置（每条 404 都重读：环境变量改了不必重启，代价只有几次字典查找）。</summary>
	public readonly record struct Settings(
		bool Enabled,
		FrameOrder Order,
		int GapMs,
		FallbackMode Fallback,
		int[] Banks,
		int EntryMode,
		int BudgetMs)
	{
		public static Settings FromEnvironment()
		{
			return new Settings(
				Enabled: Truthy(Environment.GetEnvironmentVariable(EnableVariable), fallback: true),
				Order: ReadOrder(Environment.GetEnvironmentVariable(OrderVariable)),
				GapMs: ReadInt(Environment.GetEnvironmentVariable(GapVariable), 0, 0, 2000),
				Fallback: ReadFallback(Environment.GetEnvironmentVariable(FallbackVariable)),
				Banks: ReadBanks(Environment.GetEnvironmentVariable(BanksVariable)),
				EntryMode: ReadInt(Environment.GetEnvironmentVariable(EntryModeVariable), 0, 0, 1),
				BudgetMs: ReadInt(Environment.GetEnvironmentVariable(BudgetVariable), 10000, 200, 120000));
		}

		public string FallbackText => Fallback switch
		{
			FallbackMode.Resync => "resync",
			FallbackMode.Auto => "auto",
			_ => "off"
		};

		public string OrderText => Order == FrameOrder.EntryThenPlacement ? "346->404" : "404->346";
	}

	/// <summary>同一连接里「同一件称号被拖了几次」。weak table：连接对象回收后计数一起走，不会漏水。</summary>
	private static readonly ConditionalWeakTable<GameConnectionState, ConcurrentDictionary<int, int>> RepeatDrags = new();

	/// <summary>
	/// 404 已经发成功之后调用。它只做决策 + 排一个后台任务，**绝不抛**：
	/// 后置同步是锦上添花，任何异常都不许冒到派发层（那会让一条正常请求变成 500）。
	/// </summary>
	/// <param name="category">404 里 f2 用到的分类（0..4）。&lt;0 ⇒ 这次没有分类可用（C/D 档），直接跳过。</param>
	/// <param name="index">404 里 f3 用到的分类内序号。</param>
	/// <param name="itemId">刚放进展示栏的称号。</param>
	/// <param name="displaySlot">404 的 f1（展示栏槽位），只用于日志对账。</param>
	/// <param name="view">搬完之后的快照；resync 用它算出「这个分类还有哪些称号」。</param>
	public static void AfterPlacement(
		GameConnectionState? connection,
		int category,
		int index,
		int itemId,
		int displaySlot,
		TitleBookViewCn115? view,
		IProtocolLog log,
		CancellationToken ct)
	{
		if (connection is null || log is null)
		{
			return;
		}
		try
		{
			Settings settings = Settings.FromEnvironment();
			if (!settings.Enabled)
			{
				log.Write(ProtocolLogLevel.Info, LogTag, $"sent=0 reason={EnableVariable}=0(disabled) item={itemId}", connection.ConnectionId);
				return;
			}
			if (settings.Order == FrameOrder.EntryThenPlacement)
			{
				// 旧行为：种子 346 已经在 404 之前发过，这里什么也不做（可选回归档）。
				log.Write(ProtocolLogLevel.Info, LogTag, $"sent=0 reason=order-346->404(legacy) item={itemId} slot={displaySlot}", connection.ConnectionId);
				return;
			}
			if (category is < 0 or > 4 || index < 0)
			{
				// C/D 档回包没有分类语义：算不出该重插哪一格，宁可不发也不猜（猜错 = 顶掉别的称号）。
				log.Write(ProtocolLogLevel.Warn, LogTag, $"sent=0 reason=no-category category={category} index={index} item={itemId}", connection.ConnectionId);
				return;
			}
			if (itemId <= 0)
			{
				log.Write(ProtocolLogLevel.Info, LogTag, $"sent=0 reason=no-item(remove-semantics) category={category} index={index}", connection.ConnectionId);
				return;
			}
			if (connection.Cn115KeyMaterial is not { Length: 334 })
			{
				log.Write(ProtocolLogLevel.Warn, LogTag, $"sent=0 reason=no-cn115-key-material item={itemId}", connection.ConnectionId);
				return;
			}
			FallbackMode fallback = settings.Fallback;
			int repeat = BumpRepeat(connection, itemId);
			if (fallback == FallbackMode.Auto)
			{
				// 同称号第 2 次被拖 = 上一次的 346 没把状态抬起来；这时才升级成整页重同步。
				fallback = repeat >= 2 ? FallbackMode.Resync : FallbackMode.Off;
				log.Write(
					ProtocolLogLevel.Info,
					LogTag,
					$"fallback=auto repeat={repeat} -> {(fallback == FallbackMode.Resync ? "resync" : "single-346")} item={itemId}",
					connection.ConnectionId);
			}
			Schedule(connection, settings, fallback, repeat, category, index, itemId, displaySlot, view, log);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// 配置解析/排队失败：只留痕。404 已经发了，客户端那一步不受影响。
			log.Write(ProtocolLogLevel.Warn, LogTag, $"skipped reason=scheduling-failed {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
		}
	}

	/// <summary>
	/// 把后置帧排成后台任务。不用调用方的 <paramref name="ct"/>：那条 token 属于「本次请求」，
	/// handler 一返回就会被取消，而我们要在 50ms 之后才发第一帧。
	/// 生命周期只跟连接走（connection.Disconnected）+ 自己的预算硬上限。
	/// </summary>
	private static void Schedule(
		GameConnectionState connection,
		Settings settings,
		FallbackMode fallback,
		int repeat,
		int category,
		int index,
		int itemId,
		int displaySlot,
		TitleBookViewCn115? view,
		IProtocolLog log)
	{
		(List<(int Index, uint Item)> entries, bool complete) = EntriesForCategory(view, category);
		if (fallback == FallbackMode.Resync && !entries.Any(e => e.Item == (uint)itemId))
		{
			// 快照里没有这件（比如 outcome.View 为空）：把它自己补进去，否则整页重同步会漏掉刚放进去的那一条。
			entries.Add((index, (uint)itemId));
			entries.Sort(static (left, right) => left.Index.CompareTo(right.Index));
			complete = false;
		}
        long account = connection.Session.AccountId ?? 0, character = connection.Session.SelectedCharacterId ?? 0;
        var operation = Cn115TitleOperationSelection.Capture(connection, account, character);
        IReadOnlyList<Cn115OwnedTitleEntryCandidate>? ownedSnapshot = null;
        if (Cn115TitleMoveCandidateOptions.EnabledFromEnvironment())
        {
            var store = Cn115TitleCollectWiring.TitleMoveCandidateStore;
            if (store is null) return;
            ownedSnapshot = Cn115TitleSync.CanonicalOwnedEntries(store, account, character).Where(entry => entry.Category == category).ToArray();
            if (!ownedSnapshot.Any(entry => entry.Index == index && entry.ItemId == (uint)itemId)) return;
            entries = ownedSnapshot.Select(entry => (entry.Index, entry.ItemId)).ToList(); complete = true;
        }
        bool Current() => operation.IsCurrent() && (ownedSnapshot is null
            || (Cn115TitleCollectWiring.TitleMoveCandidateStore is { } currentStore
                && Cn115TitleSync.OwnedSnapshotCurrent(currentStore, account, character, category, ownedSnapshot)));
        _ = Task.Run(() => RunAsync(connection, settings, fallback, repeat, category, index, itemId, displaySlot, entries, complete, log, operation, ownedSnapshot, Current));
	}

	private static async Task RunAsync(
		GameConnectionState connection,
		Settings settings,
		FallbackMode fallback,
		int repeat,
		int category,
		int index,
		int itemId,
		int displaySlot,
		List<(int Index, uint Item)> entries,
        bool entriesComplete,
        IProtocolLog log,
        Cn115TitleOperationSelection operation,
        IReadOnlyList<Cn115OwnedTitleEntryCandidate>? ownedSnapshot, Func<bool> current)
    {
        long started = Environment.TickCount64;
		int sent = 0;
		try
		{
			using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(connection.Disconnected);
			cts.CancelAfter(TimeSpan.FromMilliseconds(settings.BudgetMs + 2000L));
            CancellationToken ct = cts.Token;
            operation.EnsureCurrent(ct);
			log.Write(
				ProtocolLogLevel.Info,
				LogTag,
				$"plan order=404->346 fallback={settings.FallbackText} category={category} index={index} item={itemId} displaySlot={displaySlot} repeat={repeat} gapMs={settings.GapMs} banks={string.Join(',', settings.Banks)} entryMode={settings.EntryMode} entriesInCategory={entries.Count}",
				connection.ConnectionId);
			// ① 404 已经由 Cn115TitleReplies 同步发完；这里先让客户端把 MoveItem + 一帧 UI 刷新做完。
			if (settings.GapMs > 0)
			{
				await Task.Delay(settings.GapMs, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			// ② 单条 346：把刚搬走的那一格重新插回分类容器 ⇒ 0x71CC4B0 → 0x71CC582 写 +0x24 = 1。
            operation.EnsureCurrent(ct);
			await SendEntryAsync(connection, category, index, itemId, settings, log, ct, current).ConfigureAwait(continueOnCapturedContext: false);
			sent++;
			if (fallback == FallbackMode.Resync)
			{
				sent += await ResyncAsync(connection, settings, category, index, itemId, entries, entriesComplete, log, ct, operation, ownedSnapshot, current).ConfigureAwait(continueOnCapturedContext: false);
			}
			log.Write(
				ProtocolLogLevel.Info,
				LogTag,
				$"done category={category} index={index} item={itemId} sent={sent} fallback={settings.FallbackText} elapsedMs={Environment.TickCount64 - started}",
				connection.ConnectionId);
		}
		catch (OperationCanceledException) when (connection.Disconnected.IsCancellationRequested)
		{
			log.Write(ProtocolLogLevel.Info, LogTag, $"stopped=disconnected category={category} index={index} sent={sent}", connection.ConnectionId);
		}
		catch (OperationCanceledException)
		{
			log.Write(ProtocolLogLevel.Info, LogTag, $"stopped=budget({settings.BudgetMs}ms) category={category} index={index} sent={sent}", connection.ConnectionId);
		}
		catch (Exception ex)
		{
			// 后置同步是补丁，不许把连接搞挂。
			log.Write(ProtocolLogLevel.Warn, LogTag, $"failed category={category} index={index} sent={sent} {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
		}
	}

	/// <summary>
	/// 整页重同步（只针对被操作的分类）：344 整页 × 每组容器 → 346 逐条 → 最后再补一条被操作的那一格。
	/// 344 的 handler 0x500C7B0 会先清空该分类容器再逐条插入，所以它能修掉「前几次拖拽把容器搬空」
	/// 留下的坑；346 逐条把 +0x24 抬到 1；最后一条保证「刚放进展示栏的那一格」是最后一次写入。
	/// </summary>
	private static async Task<int> ResyncAsync(
		GameConnectionState connection,
		Settings settings,
		int category,
		int index,
		int itemId,
		List<(int Index, uint Item)> entries,
		bool entriesComplete,
        IProtocolLog log,
        CancellationToken ct,
        Cn115TitleOperationSelection operation,
        IReadOnlyList<Cn115OwnedTitleEntryCandidate>? ownedSnapshot, Func<bool> current)
    {
        int sent = 0;
		(int Index, uint Item)[] payload = entries.Select(static e => (e.Index, e.Item)).ToArray();
		foreach (int bank in settings.Banks)
		{
			ct.ThrowIfCancellationRequested();
			await Cn115TitleReplies
				.SendAsync(
					connection,
					Cn115TitleReplies.BatchOpCodeValue,
					ownedSnapshot is not null ? Cn115TitleReplies.OwnedBatch(category, ownedSnapshot, bank) : Cn115TitleReplies.Batch(category, payload, bank),
					bank == 0 ? "TITLE-DRAG-BATCH" : "TITLE-DRAG-BATCH-B",
					log,
					ct,
                    Cn115TitleReplies.EntryCategory, current)
                .ConfigureAwait(continueOnCapturedContext: false);
			sent++;
			await GapAsync(settings, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		foreach ((int entryIndex, uint entryItem) in entries)
		{
			ct.ThrowIfCancellationRequested();
			await SendEntryAsync(connection, category, entryIndex, (int)entryItem, settings, log, ct, current).ConfigureAwait(continueOnCapturedContext: false);
			sent++;
			await GapAsync(settings, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		// 被操作的那一格最后再写一次：即使 entries 里已经有它，多一次 346 是幂等的（Insert 同下标同 item）。
		await SendEntryAsync(connection, category, index, itemId, settings, log, ct, current).ConfigureAwait(continueOnCapturedContext: false);
		sent++;
		log.Write(
			ProtocolLogLevel.Info,
			LogTag,
			$"resync category={category} entries={entries.Count} complete={(entriesComplete ? 1 : 0)} banks={string.Join(',', settings.Banks)}",
			connection.ConnectionId);
		return sent;
	}

	private static Task SendEntryAsync(
		GameConnectionState connection,
		int category,
		int index,
		int itemId,
		Settings settings,
		IProtocolLog log,
		CancellationToken ct, Func<bool> current)
	{
		return Cn115TitleReplies.SendEntryAsync(connection, category, index, (uint)itemId,
			"TITLE-DRAG-ENTRY", log, ct, current);
	}

	private static Task GapAsync(Settings settings, CancellationToken ct)
	{
		return settings.GapMs > 0 ? Task.Delay(settings.GapMs, ct) : Task.CompletedTask;
	}

	/// <summary>
	/// 这个分类里「已拥有」的全部条目（分类内序号, itemId），按序号升序。
	/// 分类/序号与登录取同一个来源（etc/titlebook.etc，PvfTitleCollectionCatalog）：查不到的
	/// 用 404 路径里同一套「服务端分配」公式（150 + itemId % 50），保证两边对「第几格」认知一致。
	/// 返回的 complete=false 表示快照不可用（outcome.View 为空）—— 此时只有刚操作的那一条，
	/// 344 会把该分类清空后只建这一格，所以调用方必须在日志里能看见这个降级。
	/// </summary>
	private static (List<(int Index, uint Item)> Entries, bool Complete) EntriesForCategory(TitleBookViewCn115? view, int category)
	{
		List<(int Index, uint Item)> list = new();
		if (view is null)
		{
			return (list, false);
		}
		HashSet<(int Category, int Index)> taken = new();
		foreach (TitleEntryCn115 owned in view.Owned)
		{
			if (owned.ItemId <= 0)
			{
				continue;
			}
			int itemCategory;
			int itemIndex;
			if (!Cn115TitleReplies.TryDescribe(owned.ItemId, out itemCategory, out itemIndex))
			{
				itemCategory = 0;
				itemIndex = SpillIndex(owned.ItemId);
			}
			if (itemCategory != category)
			{
				continue;
			}
			if (!taken.Add((itemCategory, itemIndex)))
			{
				continue;
			}
			list.Add((itemIndex, (uint)owned.ItemId));
		}
		list.Sort(static (left, right) => left.Index.CompareTo(right.Index));
		return (list, true);
	}

	/// <summary>与 Cn115TitleReplies 的「服务端分配下标」同一公式（etc 查不到时的落位）。</summary>
	private static int SpillIndex(int itemId)
	{
		return 150 + (int)((uint)itemId % 50u);
	}

	private static int BumpRepeat(GameConnectionState connection, int itemId)
	{
		try
		{
			ConcurrentDictionary<int, int> counter = RepeatDrags.GetOrCreateValue(connection);
			return counter.AddOrUpdate(itemId, 1, static (_, current) => current + 1);
		}
		catch
		{
			// 计数只服务 auto 档；拿不到就按第一次算（最保守：只发单条 346）。
			return 1;
		}
	}

	/// <summary>装配时落一行当前配置，避免「打了开关但不知道有没有生效」。</summary>
	public static void LogConfiguration(IProtocolLog? log)
	{
		if (log is null)
		{
			return;
		}
		try
		{
			Settings settings = Settings.FromEnvironment();
			log.Write(
				ProtocolLogLevel.Info,
				LogTag,
				$"config enabled={(settings.Enabled ? 1 : 0)} order={settings.OrderText} gapMs={settings.GapMs} fallback={settings.FallbackText} banks={string.Join(',', settings.Banks)} entryMode={settings.EntryMode} budgetMs={settings.BudgetMs}（{EnableVariable}=0 关闭后置帧）",
				null);
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, LogTag, $"config unreadable: {ex.GetType().Name}: {ex.Message}", null);
		}
	}

	private static FrameOrder ReadOrder(string? value)
	{
		string text = (value ?? string.Empty).Trim().Replace(" ", string.Empty, StringComparison.Ordinal);
		if (text.Equals("346->404", StringComparison.Ordinal) || text.Equals("346-404", StringComparison.Ordinal) || text.Equals("entry-first", StringComparison.OrdinalIgnoreCase))
		{
			return FrameOrder.EntryThenPlacement;
		}
		return FrameOrder.PlacementThenEntry;
	}

	private static FallbackMode ReadFallback(string? value)
	{
		string text = (value ?? string.Empty).Trim();
		if (text.Equals("resync", StringComparison.OrdinalIgnoreCase) || text.Equals("full", StringComparison.OrdinalIgnoreCase) || text.Equals("1", StringComparison.Ordinal))
		{
			return FallbackMode.Resync;
		}
		if (text.Equals("auto", StringComparison.OrdinalIgnoreCase))
		{
			return FallbackMode.Auto;
		}
		return FallbackMode.Off;
	}

	private static int[] ReadBanks(string? value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return [0, 1];
		}
		List<int> banks = [];
		foreach (string part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bank) && bank is >= 0 and <= 1 && !banks.Contains(bank))
			{
				banks.Add(bank);
			}
		}
		return banks.Count == 0 ? [0, 1] : [.. banks];
	}

	private static int ReadInt(string? value, int fallback, int minimum, int maximum)
	{
		if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
		{
			return fallback;
		}
		return parsed < minimum ? minimum : (parsed > maximum ? maximum : parsed);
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
