using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/*
 * ============================================================================
 * 登录期称号同步：把「已拥有称号」在玩家打开称号簿之前灌进客户端分类容器
 * ============================================================================
 * 症状（玩家原话：「称号拖不起来」）：
 *   客户端在**本地**就把拖拽拒了 —— 它允许把称号放进展示栏的前置是「分类容器里已经有这一条」，
 *   容器为空时它连包都不发（所以服务端日志里一条 C2S 都没有，看着像服务端没实现）。
 *   旧逻辑只在收到 C2S (1,404) 之后才补发 346 + 404，顺序上永远晚于「客户端判断能不能拖」
 *   这一步 ⇒ 玩家看到的就是「拖不动、也没反应」。真因不是回包形状，是**容器是空的**。
 *
 * 修法：选角完成时按三步灌（顺序不可换）——
 *   ① op=344（Batch，11B 头 + 31B×N）按分类把「第 index 格是哪个 itemId」灌进分类容器，
 *      空分类也要发 count=0（客户端靠它建页签）；**每组容器各发一帧**
 *      （bank=0 → 0x104C91F0(A)，bank=1 → 0x104C9218(B)，见下）。
 *   ② op=346（Entry，18B）是既有受 DFO_TITLE_SYNC_346 门禁控制的状态同步路径；
 *      它会设置 newly-acquired 标志。0x71CC582 也由普通 UI 刷新调用，并非346专属。
 *      普通404已验证使用344B→404触发刷新；登录期门禁保持既有配置，不据此全局开启346。
 *   ③ op=404（Placement，16B）登录期**不发**：404 的语义是「把背包槽 f1 搬进页签」，
 *      登录时背包里没有这些称号，重放只会弹「未知错误」。页签内容由 ① 负责。
 *
 * 为什么 ① 要发两组（A/B）：起拖门 0x71C3372..0x71C338A 的 GetItem 把表 A 写死
 *   （`lea r8,[0x104C91F0]`），而 346 handler 末尾的 RefreshPanel
 *   （0x4FE71E2 call 0x71CCB20 → 0x71CCD73 `mov rax,[0x104C9240]` 活动表 →
 *   0x71CCD81 GetItem → 0x71CCD96 setne → 0x71CCEAA/0x71CCEB0 SetState）会按
 *   **活动表**把每格 +0x24 重算成「这一格容器里有东西吗」。页签切表时
 *   （0x71C3C46→A / 0x71C39FA→B）若另一组是空的，刚置 1 的状态立刻归 0，
 *   起拖门 0x71C3335 `sub r9d,1` / 0x71C333F `jne 0x71C35EB` 静默返回 false
 *   ⇒ 玩家看到的就是「能看见称号、拖不起来、一条 C2S 404 都没有」。
 *   Wire-110 分类/序号来自本角色 space=100 的持久坐标，并由 etc/titlebook.etc 原始格规则验证；
 *   活动格不受其他角色或成就的全局 item→单槽映射影响，非活动格只接受 PVF 精确奖励条目。
 *   未启用、越界或非称号行不投影，不从拥有记录推造物品。
 *
 * 接入点：Cn115SelectCharacterHandler 在 `connection.Session.SelectCharacter(...)` 之后一行
 *   `Cn115TitleSync.TrySchedule(...)`（外加 C2S (1,404) 处理器里的兜底排程）。
 *   不改 handler 表、不改协议语义、不阻塞登录：整段是后台任务，失败只落 TITLE-SYNC 日志。
 *
 * 保护（全部可用环境变量改，不必重编译）：
 *   DFO_TITLE_SYNC=0|1              总开关，默认 1
 *   DFO_TITLE_SYNC_GAP_MS=5         每帧间隔（默认 5ms：几百条称号一次灌完不能刷爆写缓冲）
 *   DFO_TITLE_SYNC_DELAY_MS=1000    排程后延迟多久开始（让选角回包/进城先发完）
 *   DFO_TITLE_SYNC_MAX=2000         最多灌多少条（titlebook 全表 770 条，默认即「全部」）
 *   DFO_TITLE_SYNC_BUDGET_MS=20000  总预算，超了就地停下并记 truncated=1（登录不被拖住）
 *   DFO_TITLE_SYNC_REPEAT=0|1       同一次选角完成后是否允许重复灌包，默认 0；真正重选始终重新同步
 * 每帧都走 Cn115TitleReplies.SendAsync：它自带 2s 发送超时，失败只记日志不抛。
 * ============================================================================
 */

/// <summary>
/// 每次选角同步称号。线程模型：每个连接一个 <see cref="SlotState"/>，
/// 同一次选角只跑一份；返回选角会取消旧作业并使它的完成状态失效。
/// </summary>
public static class Cn115TitleSync
{
	/// <summary>总开关（默认 1）。=0 时一条 346/404 都不发，只落一行日志。</summary>
	public const string EnableVariable = "DFO_TITLE_SYNC";
	internal static bool SyncEnabled => Truthy(Environment.GetEnvironmentVariable(EnableVariable), fallback: true);

	/// <summary>每帧之间的间隔（毫秒，默认 0）。0 = 不主动等（连接侧仍有 writeGap 兜底）。</summary>
	public const string GapVariable = "DFO_TITLE_SYNC_GAP_MS";

	/// <summary>排程后延迟开始（毫秒，默认 0）。让选角回包与进图包先走完，别和登录抢写缓冲。</summary>
	public const string DelayVariable = "DFO_TITLE_SYNC_DELAY_MS";

	/// <summary>最多灌多少条称号（默认 2000 ≈ 全部；etc/titlebook.etc 全表 770 条）。</summary>
	public const string LimitVariable = "DFO_TITLE_SYNC_MAX";

	/// <summary>整段总预算（毫秒，默认 20000）。超预算立刻停，只记 truncated=1，不影响登录。</summary>
	public const string BudgetVariable = "DFO_TITLE_SYNC_BUDGET_MS";

	/// <summary>同一次选角完成后是否允许显式重灌；真正返回选角后始终开启新一轮同步。</summary>
	public const string RepeatVariable = "DFO_TITLE_SYNC_REPEAT";

    // Enabled only for the proven successful S7 -> genuine C4 generation; startup/reconnect remain ineligible.
    // Set to 0 for an explicit rollout override; it cannot revive a consumed generation.
    public const string NativeInitializationVariable = "DFO_TITLE_SYNC_345_AFTER_S7";

	/// <summary>
	/// 344 要灌哪几组分类容器（默认 `0,1` = 表 A + 表 B，两组都灌）。
	/// 客户端 bank==0 → 0x104C91F0[5]，bank!=0 → 0x104C9218[5]（0x500C819/0x500C81F）。
	/// 起拖门 0x71C3379 的 GetItem 写死表 A，而 346 里的 RefreshPanel 0x71CCD73 用
	/// [0x104C9240]（活动表）重算每格 +0x24 ⇒ 只灌一组时，页签切到另一组就会把
	/// 状态重算回 0（0x71C3335/0x71C333F 静默拒绝：不起拖、无 404）。留开关便于 A/B：
	/// `DFO_TITLE_SYNC_BANKS=0` 回到只灌 A 的旧行为。
	/// </summary>
	public const string BanksVariable = "DFO_TITLE_SYNC_BANKS";

	/// <summary>日志标签（一行 summary + 每帧一行 TITLE-SYNC-ENTRY / TITLE-SYNC-PLACE）。</summary>
	public const string LogTag = "TITLE-SYNC";

	/// <summary>每连接的状态。GetOrCreateValue 要求无参构造（与 GameDispatcher 的 observation 同形）。</summary>
	private sealed class SlotState
	{
		public long Account;

		public long Character;

		public bool Running;

		public bool Completed;

		public bool Faulted;

		public long Epoch;

		public CancellationTokenSource? Cancellation;

		public long SelectionEpoch;

		public CancellationTokenSource? SelectionCancellation;

		public bool ReturnPending;
        public long NativeResetGeneration;
        public long NativePendingGeneration;
        public long NativeBoundGeneration;
        public long NativeBoundSelectionEpoch;
        public long NativeAccount;
        public long NativeCharacter;
        public string? NativeSessionToken;
        public byte[]? NativeKeys;
	}

	private static readonly ConditionalWeakTable<GameConnectionState, SlotState> States = new();

	private static readonly ITitleCatalogCn115 CanonicalTitles = new LazyPvfTitleCatalogCn115();

	/// <summary>Captured at request entry; Reset invalidates even a same-character reselection.</summary>
	public readonly record struct SelectionToken(long Epoch, CancellationToken Cancellation);

	public static SelectionToken CaptureSelection(GameConnectionState connection)
	{
		SlotState state = States.GetOrCreateValue(connection);
		lock (state)
		{
            // No caller may acquire a fresh valid generation while S7 is still queued.
            if (state.ReturnPending) return new SelectionToken(state.SelectionEpoch, new CancellationToken(true));
			state.SelectionCancellation ??= CancellationTokenSource.CreateLinkedTokenSource(connection.Disconnected);
			return new SelectionToken(state.SelectionEpoch, state.SelectionCancellation.Token);
		}
	}

	public static bool IsCurrentSelection(GameConnectionState connection, long account, long character, SelectionToken token)
	{
		if (token.Cancellation.IsCancellationRequested || connection.Disconnected.IsCancellationRequested
			|| connection.Session.AccountId != account || connection.Session.SelectedCharacterId != character
			|| connection.Session.State < SessionState.CharacterSelected || !States.TryGetValue(connection, out SlotState? state)) return false;
		lock (state) return !state.ReturnPending && state.SelectionEpoch == token.Epoch && !token.Cancellation.IsCancellationRequested;
	}

    /// <summary>Block fresh title work as well as cancelling old work until S7 has completed.</summary>
    public static void BeginReturnSelection(GameConnectionState connection)
    {
        SlotState state = States.GetOrCreateValue(connection);
        lock (state)
        {
            if (state.ReturnPending) return;
            state.ReturnPending = true;
            Reset(connection);
            state.NativeAccount = connection.Session.AccountId ?? 0;
            state.NativeSessionToken = connection.Session.Token;
            state.NativeKeys = connection.Cn115KeyMaterial;
        }
    }

    /// <summary>Called only after S7 and the roster state transition have succeeded.</summary>
    public static void CompleteReturnSelection(GameConnectionState connection)
    {
        if (!States.TryGetValue(connection, out SlotState? state)) return;
        lock (state)
        {
            if (!state.ReturnPending) return; // S7 replay is never another reset.
            state.ReturnPending = false;
            if (!connection.Disconnected.IsCancellationRequested
                && connection.Session.State == SessionState.RosterReady
                && connection.Session.SelectedCharacterId is null
                && state.NativeAccount == connection.Session.AccountId
                && ReferenceEquals(state.NativeSessionToken, connection.Session.Token)
                && state.NativeKeys is { Length: 334 } && ReferenceEquals(state.NativeKeys, connection.Cn115KeyMaterial))
                state.NativePendingGeneration = ++state.NativeResetGeneration;
        }
    }

	/// <summary>Invalidate only this connection's title work when its character state is reset.</summary>
	public static void Reset(GameConnectionState connection)
	{
		if (!States.TryGetValue(connection, out SlotState? state))
		{
			return;
		}
		lock (state)
		{
			state.Epoch++;
			state.SelectionEpoch++;
            state.NativePendingGeneration = 0;
            state.NativeBoundGeneration = 0;
            state.NativeCharacter = 0;
			state.SelectionCancellation?.Cancel();
			state.SelectionCancellation = null;
			state.Account = 0;
			state.Character = 0;
			state.Running = false;
			state.Completed = false;
			state.Faulted = false;
			CancellationTokenSource? previous = state.Cancellation;
			state.Cancellation = null;
			previous?.Cancel();
		}
	}

    /// <summary>Only the actual successful select handler binds the next character to a proven S7 reset.</summary>
    public static void OnCharacterSelected(GameConnectionState connection, long account, long character)
    {
        if (!States.TryGetValue(connection, out SlotState? state)) return;
        lock (state)
        {
            long generation = state.NativePendingGeneration;
            state.NativePendingGeneration = 0; // next genuine selection consumes it, even if rollout is closed
            if (generation == 0 || !Truthy(Environment.GetEnvironmentVariable(NativeInitializationVariable), fallback: true)
                || state.ReturnPending || !StillOn(connection, account, character)
                || state.NativeAccount != account || !ReferenceEquals(state.NativeSessionToken, connection.Session.Token)
                || state.NativeKeys is not { Length: 334 } || !ReferenceEquals(state.NativeKeys, connection.Cn115KeyMaterial)) return;
            state.NativeBoundGeneration = generation;
            state.NativeBoundSelectionEpoch = state.SelectionEpoch;
            state.NativeCharacter = character;
        }
    }

    private static long ClaimNativeInitialization(GameConnectionState connection, long account, long character, long epoch)
    {
        if (!States.TryGetValue(connection, out SlotState? state)) return 0;
        lock (state)
        {
            long generation = state.NativeBoundGeneration;
            if (generation == 0 || state.NativeBoundSelectionEpoch != state.SelectionEpoch
                || state.NativeAccount != account || state.NativeCharacter != character
                || !StillOn(connection, account, character, epoch)) return 0;
            state.NativeBoundGeneration = 0; // claim before authority read/encryption/send; no same-generation retry
            if (!ReferenceEquals(state.NativeSessionToken, connection.Session.Token)
                || !ReferenceEquals(state.NativeKeys, connection.Cn115KeyMaterial)) return 0;
            return generation;
        }
    }

	/// <summary>
	/// Produces the client list from the authoritative canonical inventory rows. A 405 move can leave
	/// the compatibility owner record behind, but such a title is no longer in the title-book page.
	/// </summary>
	public static IReadOnlyList<(int Category, int Index, uint Item)> CanonicalEntries(Cn115TitleMoveCandidateStore store, long characterId)
		=> CanonicalEntries(store, characterId, Cn115TitleReplies.Catalog, CanonicalTitles);

	/// <summary>
	/// Validates each character's persisted coordinate against the original PVF cell rules. Event
	/// placements are independent of achievement mappings and other characters' wildcard bindings.
	/// This overload accepts the same PVF catalogs explicitly for offline regression fixtures.
	/// </summary>
	public static IReadOnlyList<(int Category, int Index, uint Item)> CanonicalEntries(
		Cn115TitleMoveCandidateStore store,
		long characterId,
		PvfTitleCollectionCatalog? collectionCatalog,
		ITitleCatalogCn115? titleCatalog)
	{
		ArgumentNullException.ThrowIfNull(store);
		if (characterId <= 0 || collectionCatalog is null || titleCatalog is not { Available: true })
		{
			return [];
		}
		return store.CanonicalBookEntries(characterId)
			.Select(static entry => (Category: entry.Slot / Cn115TitleMoveCandidateStore.CategoryStride,
				Index: entry.Slot % Cn115TitleMoveCandidateStore.CategoryStride,
				Item: entry.ItemId))
			.Where(entry => entry.Item is > 0 and <= int.MaxValue
				&& entry.Category is >= 0 and <= Cn115TitleMoveCandidate.MaxCategory
				&& entry.Index >= 0
				&& titleCatalog.Find(checked((int)entry.Item)) is not null
				&& collectionCatalog.IsCanonicalSlot(entry.Item, entry.Category, entry.Index))
			.ToArray();
	}

    /// <summary>All live owned snapshots are account-bound and use the persisted coordinate, never an ItemId lookup.</summary>
    public static IReadOnlyList<Cn115OwnedTitleEntryCandidate> CanonicalOwnedEntries(Cn115TitleMoveCandidateStore store, long account, long character,
        PvfTitleCollectionCatalog? collection = null, ITitleCatalogCn115? titles = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        collection ??= Cn115TitleReplies.Catalog;
        titles ??= CanonicalTitles;
        if (collection is null || titles is not { Available: true }) return [];
        return store.OwnedBookEntries(account, character)
            .Where(entry => entry.Category is >= 0 and <= Cn115TitleMoveCandidate.MaxCategory
                && titles.Find((int)entry.ItemId) is not null
                && collection.IsCanonicalSlot(entry.ItemId, entry.Category, entry.Index)).ToArray();
    }

    internal static bool OwnedSnapshotCurrent(Cn115TitleMoveCandidateStore store, long account, long character, int category,
        IReadOnlyList<Cn115OwnedTitleEntryCandidate> expected)
    {
        var current = CanonicalOwnedEntries(store, account, character).Where(entry => category < 0 || entry.Category == category).ToArray();
        if (current.Length != expected.Count) return false;
        for (int i = 0; i < current.Length; i++)
            if (current[i].Instance != expected[i].Instance || current[i].Slot != expected[i].Slot
                || current[i].ItemId != expected[i].ItemId || !current[i].State.SequenceEqual(expected[i].State)) return false;
        return true;
    }

	/// <summary>Refreshes one canonical title category after a committed move or achievement grant.</summary>
	public static async Task RefreshCanonicalCategoryAsync(
		GameConnectionState connection,
		Cn115TitleMoveCandidateStore store,
		long characterId,
		int category,
		IProtocolLog log,
		CancellationToken ct,
		string origin = "moveCandidate-405",
		bool emitEntryAnnouncements = true,
		SelectionToken? selection = null,
		Func<bool>? isCurrent = null)
	{
		if (connection is null || store is null || log is null || characterId <= 0 || category is < 0 or > Cn115TitleMoveCandidate.MaxCategory)
		{
			return;
		}
		if (!Cn115TitleMoveCandidateOptions.EnabledFromEnvironment())
		{
			return;
		}
		long accountId = connection.Session.AccountId ?? 0;
		SelectionToken selected = selection ?? CaptureSelection(connection);
        IReadOnlyList<Cn115OwnedTitleEntryCandidate>? ownedEntries = null;
        byte[]? capturedKeys = connection.Cn115KeyMaterial;
        string? capturedSessionToken = connection.Session.Token;
        bool CurrentSelection() => !ct.IsCancellationRequested && IsCurrentSelection(connection, accountId, characterId, selected) && isCurrent?.Invoke() != false
            && ReferenceEquals(capturedKeys, connection.Cn115KeyMaterial) && ReferenceEquals(capturedSessionToken, connection.Session.Token)
            && (ownedEntries is null || OwnedSnapshotCurrent(store, accountId, characterId, category, ownedEntries));
		if (!IsCurrentSelection(connection, accountId, characterId, selected) || isCurrent?.Invoke() == false) return;
		if (!Cn115TitleReplies.CatalogReady)
		{
			log.Write(ProtocolLogLevel.Warn, LogTag,
				$"category={category} refresh skipped reason=canonical-store-or-PVF-catalog-unavailable",
				connection.ConnectionId);
			return;
		}
		if (connection.Cn115KeyMaterial is not { Length: 334 })
		{
			log.Write(ProtocolLogLevel.Warn, LogTag,
				$"category={category} refresh skipped reason=no-cn115-key-material",
				connection.ConnectionId);
			return;
		}

		int gap = ReadInt(GapVariable, 0, 0, 1000);
		int[] banks = ReadBanks();
		int budget = ReadInt(BudgetVariable, 20000, 200, 300000);
        ownedEntries = CanonicalOwnedEntries(store, accountId, characterId).Where(entry => entry.Category == category).ToArray();
        (int Index, uint Item)[] entries = ownedEntries.Select(entry => (entry.Index, entry.ItemId)).ToArray();
		long started = Environment.TickCount64;
		int sent = 0;
		try
		{
			using CancellationTokenSource refresh = CancellationTokenSource.CreateLinkedTokenSource(ct, connection.Disconnected, selected.Cancellation);
			refresh.CancelAfter(TimeSpan.FromMilliseconds(budget));
			CancellationToken token = refresh.Token;
			log.Write(ProtocolLogLevel.Info, LogTag,
				$"origin={origin} character={characterId} category={category} refresh start entries={entries.Length} banks={string.Join(',', banks)}",
				connection.ConnectionId);
			foreach (int bank in banks)
			{
				token.ThrowIfCancellationRequested();
				if (!IsCurrentSelection(connection, accountId, characterId, selected) || isCurrent?.Invoke() == false) return;
				bool sentBatch = await Cn115TitleReplies.TrySendAsync(
					connection,
					Cn115TitleReplies.BatchOpCodeValue,
					Cn115TitleReplies.OwnedBatch(category, ownedEntries, bank),
					bank == 0 ? "TITLE-CANDIDATE-REFRESH-BATCH" : "TITLE-CANDIDATE-REFRESH-BATCH-B",
					log,
					token,
					Cn115TitleReplies.EntryCategory, CurrentSelection).ConfigureAwait(false);
				if (!IsCurrentSelection(connection, accountId, characterId, selected) || isCurrent?.Invoke() == false) return;
				if (!sentBatch) throw new IOException($"Required canonical title category {category} bank {bank} was not sent");
				sent++;
				if (gap > 0)
				{
					await Task.Delay(gap, token).ConfigureAwait(false);
				}
			}
			foreach ((int index, uint item) in emitEntryAnnouncements ? entries : Array.Empty<(int Index, uint Item)>())
			{
				token.ThrowIfCancellationRequested();
				if (!IsCurrentSelection(connection, accountId, characterId, selected) || isCurrent?.Invoke() == false) return;
				await Cn115TitleReplies.SendEntryAsync(connection, category, index, item,
					"TITLE-CANDIDATE-REFRESH-ENTRY", log, token, CurrentSelection).ConfigureAwait(false);
				if (!IsCurrentSelection(connection, accountId, characterId, selected) || isCurrent?.Invoke() == false) return;
				sent++;
				if (gap > 0)
				{
					await Task.Delay(gap, token).ConfigureAwait(false);
				}
			}
			log.Write(ProtocolLogLevel.Info, LogTag,
				$"origin={origin} character={characterId} category={category} refresh done sent={sent} elapsedMs={Environment.TickCount64 - started}",
				connection.ConnectionId);
		}
		catch (OperationCanceledException)
		{
			log.Write(ProtocolLogLevel.Info, LogTag,
				$"origin={origin} character={characterId} category={category} refresh stopped sent={sent}",
				connection.ConnectionId);
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, LogTag,
				$"origin={origin} character={characterId} category={category} refresh failed sent={sent} {ex.GetType().Name}: {ex.Message}",
				connection.ConnectionId);
		}
	}

	/// <summary>
	/// 排一次「称号灌容器」。返回 true = 本次真的排上了（用于 C2S 侧的 MISS 判定）。
	/// 任何情况下都不抛：排不起来只写一行日志。
	/// </summary>
	/// <param name="origin">排程来源（select / c2s-404），只出现在日志里。</param>
	public static bool TrySchedule(GameConnectionState connection, long accountId, long characterId, IProtocolLog log, string origin)
	{
		if (connection is null)
		{
			return false;
		}
		if (accountId <= 0 || characterId <= 0)
		{
			log?.Write(
				ProtocolLogLevel.Warn,
				LogTag,
				FormattableString.Invariant($"origin={origin} sent=0 reason=no-identity account={accountId} character={characterId}"),
				connection.ConnectionId);
			return false;
		}
		if (!SyncEnabled)
		{
			log?.Write(
				ProtocolLogLevel.Info,
				LogTag,
				FormattableString.Invariant($"origin={origin} character={characterId} sent=0 reason={EnableVariable}=0(disabled)"),
				connection.ConnectionId);
			return false;
		}
		bool repeat = Truthy(Environment.GetEnvironmentVariable(RepeatVariable), fallback: false);
		if (!StillOn(connection, accountId, characterId))
		{
			return false;
		}
		SlotState state = States.GetOrCreateValue(connection);
		long epoch;
		CancellationTokenSource cancellation;
		lock (state)
		{
			if (state.ReturnPending) return false;
			if (state.Account == accountId && state.Character == characterId)
			{
				if (state.Running || state.Faulted)
				{
					// 同一角色的灌包正在进行：重复排程只会让客户端收到两份 346（容器里出现重复条目）。
					return false;
				}
				if (state.Completed && !repeat)
				{
					// Only deduplicate within the current selection; Reset starts a new epoch.
					return false;
				}
			}
			epoch = ++state.Epoch;
			state.Cancellation?.Cancel();
			cancellation = CancellationTokenSource.CreateLinkedTokenSource(connection.Disconnected);
			state.Cancellation = cancellation;
			state.Account = accountId;
			state.Character = characterId;
			state.Running = true;
			state.Completed = false;
		}
		// fire-and-forget：异常在 RunAsync 内部全部吞掉并落日志，绝不冒泡到派发层。
        var operation = Cn115TitleOperationSelection.Capture(connection, accountId, characterId);
		_ = RunAsync(connection, accountId, characterId, log, origin, epoch, cancellation, operation, connection.Session.Token);
		return true;
	}

	/// <summary>
	/// 只查「本连接这个角色灌过没有」，不排程。给 C2S (1,404) 写 MISS 行用：
	/// 玩家报「拖不动」时，先看这条日志就能分清「没同步」还是「同步了但形状不对」。
	/// </summary>
	public static bool WasScheduled(GameConnectionState connection, long characterId)
	{
		if (connection is null || !States.TryGetValue(connection, out SlotState? state))
		{
			return false;
		}
		lock (state)
		{
			return state.Account == connection.Session.AccountId && state.Character == characterId && (state.Running || state.Completed);
		}
	}

	private static async Task RunAsync(GameConnectionState connection, long accountId, long characterId, IProtocolLog log, string origin,
		long epoch, CancellationTokenSource cancellation, Cn115TitleOperationSelection operation, string? sessionToken)
	{
		using CancellationTokenSource cts = cancellation;
		int gap = ReadInt(GapVariable, 0, 0, 1000);
		int delay = ReadInt(DelayVariable, 0, 0, 60000);
		int limit = ReadInt(LimitVariable, 2000, 1, 20000);
		int budget = ReadInt(BudgetVariable, 20000, 200, 300000);
		int[] banks = ReadBanks();
		long started = Environment.TickCount64;
		int ownedCount = 0;
		int entriesAttempted = 0;
		int entriesPlanned = 0;
		int placedAttempted = 0;
		int placedPlanned = 0;
		int unmapped = 0;
		int duplicates = 0;
		bool truncated = false;
		bool catalogMissing = false;
		bool completed = false;
        CancellationToken ct = cts.Token;
        IReadOnlyList<Cn115OwnedTitleEntryCandidate>? ownedSnapshot = null;
        Cn115TitleMoveCandidateStore? ownedStore = null;
        async Task SendAsync(ushort op, byte[] body, string tag, byte category)
		{
			EnsureCurrent(connection, accountId, characterId, epoch, ct);
			// A deliberately closed 346 gate is not a failed required list frame.
			if (op == Cn115TitleReplies.EntryOpCodeValue && !Cn115P0Switches.Read("DFO_TITLE_SYNC_346"))
			{
				return;
			}
			bool sent = await Cn115TitleReplies.TrySendAsync(connection, op, body, tag, log, ct, category,
                () => !ct.IsCancellationRequested && operation.IsCurrent() && ReferenceEquals(sessionToken, connection.Session.Token) && StillOn(connection, accountId, characterId, epoch)
                    && (ownedSnapshot is null || (ownedStore is not null && OwnedSnapshotCurrent(ownedStore, accountId, characterId, -1, ownedSnapshot)))).ConfigureAwait(false);
			EnsureCurrent(connection, accountId, characterId, epoch, ct);
			if (!sent)
			{
				throw new IOException($"Required title selection frame op={op} was not sent");
			}
		}
		try
		{
			EnsureCurrent(connection, accountId, characterId, epoch, ct);
			// A zero-gap socket can complete synchronously. Yield once before the catalog scan,
            // otherwise the supposedly scheduled sync blocks the C15 dispatch queue.
            await Task.Yield();
            EnsureCurrent(connection, accountId, characterId, epoch, ct);
            // Restoration is confined to the still-current selection, before its canonical snapshot.
			Cn115TitleCollectWiring.OnLogin(accountId, characterId, connection.ConnectionId, log);
			// 硬上限：预算之外只多留 5s 收尾，保证这条后台任务一定会退出（断线时由 Disconnected 取消）。
			cts.CancelAfter(TimeSpan.FromMilliseconds(budget + 5000L));
			log.Write(
				ProtocolLogLevel.Info,
				LogTag,
				FormattableString.Invariant($"origin={origin} character={characterId} epoch={epoch} scheduled delayMs={delay} gapMs={gap} limit={limit} budgetMs={budget} banks={string.Join(',', banks)}"),
				connection.ConnectionId);
			if (delay > 0)
			{
				await Task.Delay(delay, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			if (!StillOn(connection, accountId, characterId, epoch))
			{
				log.Write(
					ProtocolLogLevel.Info,
					LogTag,
					FormattableString.Invariant($"character={characterId} sent=0 reason=session-moved-before-start"),
					connection.ConnectionId);
				return;
			}
			// 密钥材料缺失（非 CN115 首包模式 / 尚未下发）时一帧都发不出去；先判一次，
			// 免得每件称号都落一行 no-cn115-key-material 把日志刷满。
			if (connection.Cn115KeyMaterial is not { Length: 334 })
			{
				log.Write(
					ProtocolLogLevel.Warn,
					LogTag,
					FormattableString.Invariant($"character={characterId} sent=0 reason=no-cn115-key-material"),
					connection.ConnectionId);
				return;
			}
			Cn115TitleBook? book = Cn115TitleCollectWiring.TitleBook;
			if (book is null)
			{
				// DFO_TITLE_WIRE=0 / 主库没解析出来 ⇒ 称号簿根本没装配。不阻断登录，只说明原因。
				log.Write(
					ProtocolLogLevel.Warn,
					LogTag,
					FormattableString.Invariant($"character={characterId} sent=0 reason=title-book-unavailable（DFO_TITLE_WIRE=0 或主库未解析）"),
					connection.ConnectionId);
				return;
			}
			TitleBookViewCn115 view;
			try
			{
				// 一次读快照（拥有集合 + 展示栏 + 动画同事务），避免灌到一半表被别人改了。
				view = book.Book(characterId);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				log.Write(
					ProtocolLogLevel.Warn,
					LogTag,
					FormattableString.Invariant($"character={characterId} sent=0 reason=read-failed {ex.GetType().Name}: {ex.Message}"),
					connection.ConnectionId);
				return;
			}
			if (!Cn115TitleReplies.CatalogReady)
			{
				// 收藏表读不到 = 算不出 (分类, 序号)。发出去只能弹「该称号不对」，所以一条都不发。
				catalogMissing = true;
				log.Write(
					ProtocolLogLevel.Warn,
					LogTag,
					FormattableString.Invariant($"character={characterId} sent=0 reason=title-collection-unavailable（etc/titlebook.etc 读不到）"),
					connection.ConnectionId);
				return;
			}
			// ── ① 分类容器：按 (分类, 序号) 升序 —— 客户端是 Insert(序号, item)，
			//    从 0 往上插才保证每一步都在已有长度内；重复的 (分类, 序号) 只发第一条。
			List<(int Category, int Index, uint Item)> entries = new();
			if (Cn115TitleMoveCandidateOptions.EnabledFromEnvironment())
			{
				Cn115TitleMoveCandidateStore? canonicalStore = Cn115TitleCollectWiring.TitleMoveCandidateStore;
				if (canonicalStore is null)
				{
					log.Write(ProtocolLogLevel.Warn, LogTag,
						$"character={characterId} sent=0 reason=canonical-title-store-unavailable",
						connection.ConnectionId);
					return;
				}
                ownedStore = canonicalStore;
                ownedSnapshot = CanonicalOwnedEntries(canonicalStore, accountId, characterId);
                entries.AddRange(ownedSnapshot.Select(entry => (entry.Category, entry.Index, entry.ItemId)));
			}
			else
			{
				// Legacy compatibility mode retains its pre-Wire-110 owner-table projection.
				int spill = 150;
				HashSet<(int Category, int Index)> taken = new();
				foreach (TitleEntryCn115 owned in view.Owned)
				{
					if (owned.ItemId <= 0)
					{
						continue;
					}
					if (!Cn115TitleReplies.TryDescribe(owned.ItemId, out int category, out int index))
					{
						// Legacy behavior only: Wire-110 must use the persisted space=100 slot, not invent one.
						category = 0;
						index = spill++;
						unmapped++;
					}
					if (!taken.Add((category, index)))
					{
						duplicates++;
						continue;
					}
					entries.Add((category, index, (uint)owned.ItemId));
				}
			}
			ownedCount = entries.Count;
			entries.Sort(static (left, right) => left.Category != right.Category
				? left.Category.CompareTo(right.Category)
				: left.Index.CompareTo(right.Index));
			entriesPlanned = entries.Count;
			HashSet<uint> inserted = new HashSet<uint>();
			// ── ① 整页装载（op=344）：按分类各发一包，把「第 index 格是什么」告诉客户端。
			//    没有这一步，客户端容器是空的，玩家根本拖不动（也会把 unk3/unk4 猜错）。
			// S4A12 的列表包是「每个分类各一帧」，**空分类也要发 count=0**，客户端靠它建页签。
			// 每组容器（A/B）都要发一帧：起拖门 0x71C3379 的 GetItem 写死表 A，
			// 而 346 里的 RefreshPanel 0x71CCD73 按活动表 [0x104C9240] 重算每格 +0x24，
			// 只灌 A 时页签一旦切到 B，状态就被重算回 0（0x71C3335/0x71C333F 静默拒绝）。
			for (int cat = 0; cat <= 4; cat++)
			{
				int thisCat = cat;
				var group = entries.Where(e => e.Category == thisCat).ToArray();
				(int Index, uint Item)[] payload = group.Select(static e => (e.Index, e.Item)).ToArray();
				foreach (int bank in banks)
				{
					await SendAsync(Cn115TitleReplies.BatchOpCodeValue,
							ownedSnapshot is not null
                                ? Cn115TitleReplies.OwnedBatch(thisCat, ownedSnapshot.Where(entry => entry.Category == thisCat).ToArray(), bank)
                                : Cn115TitleReplies.Batch(thisCat, payload, bank),
							bank == 0 ? "TITLE-SYNC-BATCH" : "TITLE-SYNC-BATCH-B",
							Cn115TitleReplies.EntryCategory)
						.ConfigureAwait(continueOnCapturedContext: false);
					if (gap > 0)
					{
						await Task.Delay(gap, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
				}
				if (group.Length == 0)
				{
					continue;
				}
				// 344 自身不刷新 UI 状态；既有登录346路径仍由发送函数中的门禁控制。
				// setter0x71CC582也可经404→0x71CCB20普通刷新抵达，不能据此宣称只有346能起拖。
				foreach ((int cat2, int idx2, uint item) in group)
				{
					ct.ThrowIfCancellationRequested();
					if (Cn115P0Switches.Read("DFO_TITLE_SYNC_346") && Cn115TitleReplies.HasEntryNotification(cat2, idx2, item))
						await SendAsync(Cn115TitleReplies.EntryOpCodeValue,
							Cn115TitleReplies.Entry(cat2, idx2, item), "TITLE-SYNC-ENTRY", Cn115TitleReplies.EntryCategory)
							.ConfigureAwait(continueOnCapturedContext: false);
					inserted.Add(item);
					entriesAttempted++;
					if (gap > 0)
					{
						await Task.Delay(gap, ct).ConfigureAwait(continueOnCapturedContext: false);
					}
				}
				if (gap > 0)
				{
					await Task.Delay(gap, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
			foreach (IGrouping<int, (int Category, int Index, uint Item)> group in entries.GroupBy(static e => e.Category).Take(0))
			{
				ct.ThrowIfCancellationRequested();
				await SendAsync(Cn115TitleReplies.BatchOpCodeValue,
                        ownedSnapshot is not null
                            ? Cn115TitleReplies.OwnedBatch(group.Key, ownedSnapshot.Where(entry => entry.Category == group.Key).ToArray())
                            : Cn115TitleReplies.Batch(group.Key, group.Select(static e => (e.Index, e.Item)).ToArray()),
                        "TITLE-SYNC-BATCH", Cn115TitleReplies.EntryCategory)
					.ConfigureAwait(continueOnCapturedContext: false);
				foreach ((int _c, int _i, uint item) in group)
				{
					inserted.Add(item);
					entriesAttempted++;
				}
				if (gap > 0)
				{
					await Task.Delay(gap, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
			// 346 单条补发保留给「增量」场景；整页装载已覆盖全部分类，这里不再逐条发。
			for (int i = 0; i < 0; i++)
			{
				if (entriesAttempted >= limit)
				{
					truncated = true;
					break;
				}
				if (Environment.TickCount64 - started >= budget)
				{
					truncated = true;
					break;
				}
				ct.ThrowIfCancellationRequested();
				// 【登录不发 346】346 属于 404/幻化链，不在登录同步里；登录只发 344 列表。
				if (!Cn115P0Switches.Read("DFO_TITLE_SYNC_346"))
				{
					continue;
				}
				(int category, int index, uint item) = entries[i];
				await SendAsync(Cn115TitleReplies.EntryOpCodeValue, Cn115TitleReplies.Entry(category, index, item), "TITLE-SYNC-ENTRY", Cn115TitleReplies.EntryCategory)
					.ConfigureAwait(continueOnCapturedContext: false);
				entriesAttempted++;
				inserted.Add(item);
				if (gap > 0 && i + 1 < entries.Count)
				{
					await Task.Delay(gap, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
			// ── ② 展示栏重放：必须在 ① 之后（客户端 MoveItem 搬的是容器里的条目）。
			//    只重放「这一轮真的插进去过的」称号 —— 被截断/查不到的那几条搬不动，发 404 只会再弹一次错。
			if (!StillOn(connection, accountId, characterId, epoch))
			{
				log.Write(
					ProtocolLogLevel.Info,
					LogTag,
					FormattableString.Invariant($"character={characterId} placed=0 reason=session-moved-before-place"),
					connection.ConnectionId);
				return;
			}
            if (Truthy(Environment.GetEnvironmentVariable(NativeInitializationVariable), fallback: true))
            {
                long resetGeneration = ClaimNativeInitialization(connection, accountId, characterId, epoch);
                if (resetGeneration != 0)
                {
                    operation.EnsureCurrent(ct);
                    if (connection.Sink is not IGuardedPacketSink)
                        throw new InvalidOperationException("Native title initialization requires a final guarded serialized writer");
                    var authority = Cn115TitleCollectWiring.TitleInitialization
                        ?? throw new InvalidOperationException("Title initialization authority is unavailable");
                    byte[] initialization = authority.Build(accountId, characterId);
                    operation.EnsureCurrent(ct);
                    await SendAsync(TitleProgressCn115.InitializationOpCode, initialization,
                        "TITLE-SYNC-N345-AFTER-S7", 0).ConfigureAwait(false);
                    log.Write(ProtocolLogLevel.Info, LogTag,
                        $"character={characterId} nativeResetGeneration={resetGeneration} N345=sent", connection.ConnectionId);
                }
            }
			foreach (TitleSlotCn115 slot in view.Slots)
			{
				if (slot.ItemId <= 0)
				{
					continue;
				}
				if (!inserted.Contains((uint)slot.ItemId))
				{
					continue;
				}
				if (!Cn115TitleReplies.TryDescribe(slot.ItemId, out int category, out int index))
				{
					continue;
				}
				placedPlanned++;
				ct.ThrowIfCancellationRequested();
				// 【禁止重放 404】404 的语义已由反汇编闭合为「把**背包槽 f1** 里的物品搬到页签」：
				//   0x3302A70/0x3302A77 —— MoveItem 用 f1 去背包容器取物品
				// 登录时背包里并没有这些称号，重放必然取不到源物品，客户端直接弹「未知错误」。
				// 页签内容由上面的 344 列表包负责，这里只记账不发包。
				log.Write(ProtocolLogLevel.Info, "TITLE-SYNC-PLACE",
					$"skip replay-404 slot={slot.Slot} category={category} index={index} reason=needs-bag-source",
					connection.ConnectionId);
				placedAttempted++;
				if (gap > 0)
				{
					await Task.Delay(gap, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
			EnsureCurrent(connection, accountId, characterId, epoch, ct);
			completed = !truncated;
		}
		catch (OperationCanceledException) when (connection.Disconnected.IsCancellationRequested)
		{
			log.Write(
				ProtocolLogLevel.Info,
				LogTag,
				FormattableString.Invariant($"character={characterId} sent=0 reason=disconnected entries={entriesAttempted}/{entriesPlanned}"),
				connection.ConnectionId);
		}
		catch (OperationCanceledException)
		{
			// 预算/硬上限到点：这不是错误，是保护生效。summary 里的 truncated/elapsed 已经说明停在哪。
			log.Write(
				ProtocolLogLevel.Info,
				LogTag,
				FormattableString.Invariant($"character={characterId} epoch={epoch} stopped=cancelled-or-budget entries={entriesAttempted}/{entriesPlanned}"),
				connection.ConnectionId);
		}
		catch (Exception ex)
		{
			// 同步异常不向派发层传播；若传输已写入半帧，writer 必须关闭该流以免后续帧串位。
			log.Write(
				ProtocolLogLevel.Warn,
				LogTag,
				FormattableString.Invariant($"character={characterId} sent=0 reason=sync-failed {ex.GetType().Name}: {ex.Message}"),
				connection.ConnectionId);
		}
		finally
		{
			Complete(connection, accountId, characterId, epoch, completed);
			log.Write(
				ProtocolLogLevel.Info,
				LogTag,
				FormattableString.Invariant(
					$"account={accountId} character={characterId} epoch={epoch} completed={(completed ? 1 : 0)} owned={ownedCount} entries={entriesAttempted}/{entriesPlanned} placed={placedAttempted}/{placedPlanned} unmapped={unmapped} dup={duplicates} catalogMissing={(catalogMissing ? 1 : 0)} truncated={(truncated ? 1 : 0)} elapsedMs={Environment.TickCount64 - started}"),
				connection.ConnectionId);
		}
	}

	/// <summary>
	/// 还是同一个角色的游戏内会话吗（灌包跨越多帧，中途可能切角色/掉线）。
	/// 用 &gt;= CharacterSelected 而不是 ==：进图链以后可能把状态推进到 TownInitializing/InTown
	/// （见 Cn115CompletedQuestProjection 的同类说明），那不算「换角色」；
	/// 而回选角界面会 TryAdvance(RosterReady) 并清空 SelectedCharacterId，这里就会正确判定为已离开。
	/// </summary>
	private static bool StillOn(GameConnectionState connection, long accountId, long characterId)
	{
		return !connection.Disconnected.IsCancellationRequested
			&& connection.Session.State >= SessionState.CharacterSelected
			&& connection.Session.AccountId == accountId
			&& connection.Session.SelectedCharacterId == characterId;
	}

	private static bool StillOn(GameConnectionState connection, long accountId, long characterId, long epoch)
	{
		if (!StillOn(connection, accountId, characterId) || !States.TryGetValue(connection, out SlotState? state))
		{
			return false;
		}
		lock (state)
		{
			return !state.ReturnPending && state.Account == accountId && state.Character == characterId && state.Epoch == epoch && state.Running;
		}
	}

	private static void EnsureCurrent(GameConnectionState connection, long accountId, long characterId, long epoch, CancellationToken ct)
	{
		ct.ThrowIfCancellationRequested();
		if (!StillOn(connection, accountId, characterId, epoch))
		{
			throw new OperationCanceledException("Title selection changed", ct);
		}
	}

	private static void Complete(GameConnectionState connection, long accountId, long characterId, long epoch, bool completed)
	{
		if (!States.TryGetValue(connection, out SlotState? state))
		{
			return;
		}
		lock (state)
		{
			if (state.Account == accountId && state.Character == characterId && state.Epoch == epoch)
			{
				state.Running = false;
				state.Completed = completed;
				// A failed/cancelled generation cannot silently restart a partial snapshot.
				state.Faulted = !completed;
				state.Cancellation = null;
			}
		}
	}

	/// <summary>
	/// 解析 <see cref="BanksVariable"/>：`0,1`（默认，两组都灌）/ `0`（只灌表 A，旧行为）/ `1`。
	/// 非法值一律回落默认，绝不让一个环境变量把登录同步整段停掉。
	/// </summary>
	private static int[] ReadBanks()
	{
		string? raw = Environment.GetEnvironmentVariable(BanksVariable);
		if (string.IsNullOrWhiteSpace(raw))
		{
			return [0, 1];
		}
		List<int> banks = [];
		foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bank) && bank is >= 0 and <= 1 && !banks.Contains(bank))
			{
				banks.Add(bank);
			}
		}
		return banks.Count == 0 ? [0, 1] : [.. banks];
	}

	private static int ReadInt(string name, int fallback, int minimum, int maximum)
	{
		string? raw = Environment.GetEnvironmentVariable(name);
		if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
		{
			return fallback;
		}
		return value < minimum ? minimum : (value > maximum ? maximum : value);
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
