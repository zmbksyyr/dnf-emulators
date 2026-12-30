using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 「角色/外观」族处理器的一行装配入口（与 <c>Cn115AuctionRegistration.Attach</c> 同形态）。
///
/// 为什么装配点只能在这里：宿主分发壳只读，
/// 处理器表唯一的可写装配点是 <c>GameDispatcher</c> 的字段初始化式。
///
/// 依赖来源（三条，按优先级）：
///   ① 活体单例探测：host 在构造 dispatcher 之前已经建好了 Cn115Inventory / ICharacterStore /
///      PvfContentStore / Cn115CashShopCatalog，并作为主构造参数塞进已注册的 handler 实例里
///      （C# 12 主构造参数被成员使用后编译成 <c>&lt;param&gt;P</c> 私有字段）。本类沿 handler 数组
///      做一次只读反射遍历把它们捞出来 —— 不新建第二份，避免 state 缓存与实际背包脱节。
///      探测不到（版本/包装器变化）⇒ 对应处理器按缺少依赖跳过，不注册空处理器。
///   ② 落库口径：SqliteConnectionFactory 直接指向主库 data/dnf115cn.db（<c>DFO_MAIN_DB</c> 可覆盖），
///      与 Cn115AuctionRegistration / Cn115TitleCollectWiring 同一探测顺序；主库不存在就整体不装配，
///      绝不新建空库。
///   ③ PVF：equipment 与 stackables 都用 live.Items —— host 在 live PVF 可用时也是把同一个
///      live.Items 同时传给 equipment 与 stackables（同一 CN115 PVF 实例）。
///
/// opcode 纪律（铁律：不猜）：
///   - 数值只取各 Handler 文件里已取证的那一条（rebuild\guild\evidence\opcode_attribution.json，
///     逐条置信度见下），本文件不产生任何新号；
///   - 未取证（PendingOpCode=0）⇒ 不构造、不注册；配置值不能代替请求实现。
///   - 号被既有处理器占用 ⇒ 不抢占，日志 <c>held</c>；
///   - 运维手里有更强证据时可用 <c>DFO_CHAR_FAMILY_OPS=dye=490;slots=658</c> 显式绑定（默认空）。
///
/// 环境变量：
///   DFO_CHAR_FAMILY     = 0 关闭整族装配（默认 1）
///   DFO_CHAR_FAMILY_OPS = name=opcode[;name=opcode] 显式绑号（默认空 = 只用取证值）
///   DFO_MAIN_DB         = 主库路径覆盖
/// </summary>
public static class Cn115CharacterFamilyRegistration
{
	public const string WireVariable = "DFO_CHAR_FAMILY";

	public const string OpsVariable = "DFO_CHAR_FAMILY_OPS";

	private const string Tag = "WIRE-CHAR";

	/// <summary>当前游戏侧时钟/游戏帧请求使用 cat=1。</summary>
	private const byte Category = 1;

	private static readonly object Gate = new object();


	/// <summary>构造成功但没进派发表的处理器（opcode 待逆 / 被占用）。只做可观测留存，不参与派发。</summary>
	private static readonly List<object> held = new List<object>();

	/// <summary>上一轮装配结果摘要，自测/日志用。</summary>
	public static (int Registered, int Held) LastRun { get; private set; }

	/// <summary>GameDispatcher 的唯一装配入口。</summary>
	public static IReadOnlyList<IGameMessageHandler> Attach(IProtocolLog log, IEnumerable<IGameMessageHandler> existing, string? authoritativeMainDatabasePath = null)
	{
		ArgumentNullException.ThrowIfNull(existing);
		List<IGameMessageHandler> all = new List<IGameMessageHandler>(existing);
		if (log is null)
		{
			return all;
		}
		// 启动期把四个回包开关的当前档位各打一行（默认全 0 也要打）。
		// 放在 DFO_CHAR_FAMILY 闸之前：即便整族关掉，运维也能在日志里看到「回包为什么没发」。
		// fail-safe：日志实现抛异常也绝不能把 dispatcher 的字段初始化打断（服务端起不来）。
		try
		{
			Cn115AvatarReplySender.LogStartupStatus(log);
		}
		catch (Exception ex)
		{
			Console.Error.WriteLine("AVATAR-REPLY switch status could not be logged: " + ex.Message);
		}
		lock (Gate)
		{
			try
			{
				AttachCore(log, all, authoritativeMainDatabasePath);
			}
			catch (Exception ex)
			{
				// fail-closed：装配炸了也必须把原表原样交回去，绝不让 host 起不来。
				log.Write(ProtocolLogLevel.Warn, Tag, $"角色/外观族装配失败（handler 表保持原样）：{ex.GetType().Name}: {ex.Message}", null);
			}
			return all;
		}
	}

	private static void AttachCore(IProtocolLog log, List<IGameMessageHandler> all, string? authoritativeMainDatabasePath)
	{
		if (!Truthy(Environment.GetEnvironmentVariable(WireVariable), fallback: true))
		{
			log.Write(ProtocolLogLevel.Info, Tag, $"{WireVariable}=0：角色/外观族不装配", null);
			return;
		}
		HashSet<(byte, ushort)> used = all.Select(static h => (h.Category, h.OpCode)).ToHashSet();
		// A missing optional owner does not change the meaning of its command.
		// Keep the numbers reserved even when host PVF or the raid module is off.
		used.Add((Category, AvatarRecastCn115.OpCode));
		foreach (ushort route in Handlers.Cn115RaidRecruitmentHandler.RequestOpCodes)
			used.Add((Category, route));
		FamilyDependencies deps = Probe(all);
		string? database = string.IsNullOrWhiteSpace(authoritativeMainDatabasePath)
			? MainDatabase()
			: MainDatabaseLocator.ResolveConfiguredDatabase(authoritativeMainDatabasePath);
		if (database is null)
		{
			log.Write(ProtocolLogLevel.Warn, Tag, string.IsNullOrWhiteSpace(authoritativeMainDatabasePath)
				? "找不到主库 data/dnf115cn.db（可用 DFO_MAIN_DB 指定）：角色/外观族整体跳过，不新建空库"
				: $"ServerConfig 主库路径不存在或无 character 表：{authoritativeMainDatabasePath}；角色/外观族整体跳过，不新建空库", null);
			return;
		}
		SqliteConnectionFactory factory = new SqliteConnectionFactory(database);
		ICharacterStore? characters = deps.Characters;
		if (characters is null)
		{
			characters = new SqliteCharacterStore(factory);
			log.Write(ProtocolLogLevel.Info, Tag, "ICharacterStore 未在活体 handler 里探到：改用同库 SqliteCharacterStore（只读口径）", null);
		}
		PvfContentStore? equipment = deps.Equipment ?? PvfGameContent.Current?.Items;
		Cn115CashShopCatalog? shop = deps.Shop ?? BuildShop(log);
		Cn115Inventory? inventory = deps.Inventory;
		log.Write(
			ProtocolLogLevel.Info,
			Tag,
			$"deps inventory={(inventory is null ? "missing" : "live")} characters={(deps.Characters is null ? "self" : "live")} pvf={(equipment is null ? "missing" : "live")} shop={(shop is null ? "missing" : "live")} db={database}",
			null);

		int before = all.Count;

		// ── 时装染色 C490 ─────────────────────────────────────────────────────────
		// 取证：0x0DFBC07 ChangeAvatarColorWindow@AvatarVariation::selectDye，shape u16 u16，置信度 A。
		TryBind<Cn115AvatarDyeHandler>(
			log, all, used, "Cn115AvatarDyeHandler", Cn115AvatarDyeHandler.RequestOpCode,
			delegate
			{
				Cn115Inventory inv = Need(inventory, "Cn115Inventory");
				PvfContentStore pvf = Need(equipment, "PvfContentStore(live.Items)");
				Cn115AvatarDye dye = new Cn115AvatarDye(new Cn115AvatarDyeStore(factory), pvf, pvf, log);
				return new Cn115AvatarDyeHandler(dye, inv, characters, log);
			},
			static (h, c, f, t) => h.HandleAsync(c, f, t));

		// ── 外观预设 C1586 ────────────────────────────────────────────────────────
		// 取证：0x089C68E / 0x089C886 / 0x08B5642（应用/重置/预览），shape buf[3]，置信度 A。
		TryBind<Cn115AvatarPresetsHandler>(
			log, all, used, "Cn115AvatarPresetsHandler", Cn115AvatarPresetsHandler.RequestOpCode,
			delegate
			{
				Cn115Inventory inv = Need(inventory, "Cn115Inventory");
				PvfContentStore pvf = Need(equipment, "PvfContentStore(live.Items)");
				Cn115AvatarPresetStore store = new Cn115AvatarPresetStore(factory);
				store.EnsureSchema();
				return new Cn115AvatarPresetsHandler(new Cn115AvatarPresets(store, inv, pvf, log), characters, log);
			},
			static (h, c, f, t) => h.HandleAsync(c, f, t));

		// ── 时装选项 C1450 ────────────────────────────────────────────────────────
		// 取证：0x08BC3B7 时装选项 sendResult，shape u8 u8 u32 u32，置信度 A。
		TryBind<Cn115AvatarOptionChangesHandler>(
			log, all, used, "Cn115AvatarOptionChangesHandler", Cn115AvatarOptionChangesHandler.RequestOpCode,
			delegate
			{
				Cn115Inventory inv = Need(inventory, "Cn115Inventory");
				PvfContentStore pvf = Need(equipment, "PvfContentStore(live.Items)");
				Cn115AvatarOptionChanges service = new Cn115AvatarOptionChanges(pvf, pvf, factory, shop?.AvatarAbilities, log);
				return new Cn115AvatarOptionChangesHandler(service, inv, characters, log);
			},
			static (h, c, f, t) => h.HandleAsync(c, f, t));

        // C99 is registered by ServerComposition with the active PVF content and delivery planner.

		// C795 belongs to Cn115AvatarRecastHandler. Cn115ClassAvatar is a
		// local eligibility helper, not a second decoder for that request.

		// Equipped form selection is owned by Cn115ArtifactAvatarHandler.
		// No separate upgrade request or material rule has been established.

		// 56.2.17.0 C135 character rename, common result on 1/135.
		// 取证：0x0DFDB7F ChangeCharacterNameWindow::openConfirmWindow，shape u8 str str u8 u16，置信度 A。
		TryBind<Cn115CharacterRenameHandler>(
			log, all, used, "Cn115CharacterRenameHandler", Cn115CharacterRenameHandler.RequestOpCode,
			delegate
			{
				Cn115CharacterRenameStore store = new Cn115CharacterRenameStore(factory);
				store.EnsureSchema();
				return new Cn115CharacterRenameHandler(new Cn115CharacterRename(store, log), characters, log) { Inventory = inventory };
			},
			static (h, c, f, t) => h.HandleAsync(c, f, t),
			Cn115CharacterRenameHandler.RequestOpCode,
			static () => Cn115CharacterRenameHandler.BuildRefusal(RenameStatus.UnsupportedState));

		// RaidCommandCn115.Leave (657) is never a slot grant. Do not turn a
		// pending notice into a request, or open a mutating route on a partial host.
		// C5 already returns the configured creation refusal for a full roster.

		// ── 聊天快捷语（opcode 待逆）─────────────────────────────────────────────
		TryBind<Cn115ChatShortcutsHandler>(
			log, all, used, "Cn115ChatShortcutsHandler", Cn115ChatShortcutsHandler.RequestOpCode,
			delegate
			{
				Cn115ChatShortcutStore store = new Cn115ChatShortcutStore(factory);
				store.EnsureSchema();
				return new Cn115ChatShortcutsHandler(new Cn115ChatShortcuts(store, log), characters, log);
			},
			static (h, c, f, t) => h.HandleAsync(c, f, t));

		LastRun = (all.Count - before, held.Count);
		log.Write(ProtocolLogLevel.Info, Tag, $"[wire] character family done registered={all.Count - before} held={held.Count}", null);
	}

	/// <summary>
	/// 建 service → 定号 → （号有效且未被占用才）进派发表。
	/// 任何一步失败都只记日志并保持原表，绝不抛给 host。
	/// </summary>
	private static void TryBind<THandler>(
		IProtocolLog log,
		List<IGameMessageHandler> all,
		HashSet<(byte, ushort)> used,
		string name,
		ushort forensicked,
		Func<THandler> build,
		Func<THandler, GameConnectionState, ReadOnlyMemory<byte>, CancellationToken, Task> handle,
		ushort? failureOpcode = null,
		Func<byte[]>? failureBody = null)
		where THandler : class
	{
		// Do not let a numeric override turn an unimplemented request into a live route.
		if (Cn115AvatarFamilyWire.IsPending(forensicked))
		{
			log.Write(ProtocolLogLevel.Info, Tag, $"[wire] {name} disabled: no typed request", null);
			return;
		}
		THandler handler;
		try
		{
			handler = build();
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, Tag, $"[wire] {name} skipped: dependency unavailable: {ex.GetType().Name}: {ex.Message}", null);
			return;
		}
		ushort opcode = forensicked;
		if (Overrides().TryGetValue(name, out ushort given))
		{
			opcode = given;
			log.Write(ProtocolLogLevel.Info, Tag, $"[wire] {name} op={opcode} via {OpsVariable}", null);
		}
		if (Cn115AvatarFamilyWire.IsPending(opcode))
		{
			held.Add(handler);
			log.Write(ProtocolLogLevel.Info, Tag, $"[wire] {name} disabled: no route selected", null);
			return;
		}
		if (!used.Add((Category, opcode)))
		{
			held.Add(handler);
			log.Write(ProtocolLogLevel.Warn, Tag, $"[wire] {name} op={opcode} held: 该号已由宿主保留或被其它处理器占用", null);
			return;
		}
		all.Add(new Cn115CharacterFamilyHandler(name, opcode, log, (c, f, t) => handle(handler, c, f, t), failureOpcode, failureBody));
		log.Write(ProtocolLogLevel.Info, Tag, $"[wire] {name} op={opcode} ready", null);
	}

	private static T Need<T>(T? value, string what) where T : class
	{
		return value ?? throw new InvalidOperationException($"needs {what}");
	}

	private static Dictionary<string, ushort> Overrides()
	{
		Dictionary<string, ushort> map = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
		string? raw = Environment.GetEnvironmentVariable(OpsVariable);
		if (string.IsNullOrWhiteSpace(raw))
		{
			return map;
		}
		foreach (string part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			int at = part.IndexOf('=');
			if (at <= 0 || !ushort.TryParse(part.AsSpan(at + 1), out ushort value))
			{
				continue;
			}
			map[part.Substring(0, at).Trim()] = value;
		}
		return map;
	}

	/// <summary>与拍卖行/称号同一探测顺序（cwd 优先，其次二进制目录）；只在文件真实存在时返回。</summary>
	public static string? MainDatabase()
	{
		string? overridden = Environment.GetEnvironmentVariable("DFO_MAIN_DB");
		if (!string.IsNullOrWhiteSpace(overridden))
		{
			return File.Exists(overridden) ? overridden : null;
		}
		foreach (string root in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
		{
			string candidate = Path.Combine(root, "data", "dnf115cn.db");
			if (File.Exists(candidate))
			{
				return candidate;
			}
		}
		return null;
	}

	private static Cn115CashShopCatalog? BuildShop(IProtocolLog log)
	{
		try
		{
			PvfGameContent? live = PvfGameContent.Current;
			if (live is null)
			{
				return null;
			}
			return new Cn115CashShopCatalog(live.Shop);
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Info, Tag, $"商城目录不可建（时装选项退化为无技能过滤）：{ex.GetType().Name}: {ex.Message}", null);
			return null;
		}
	}

	private sealed class FamilyDependencies
	{
		public Cn115Inventory? Inventory;

		public ICharacterStore? Characters;

		public PvfContentStore? Equipment;

		public Cn115CashShopCatalog? Shop;
	}

	/// <summary>
	/// 从已注册 handler 实例里捞 host 建的活体单例（只读反射，不调用任何成员）。
	/// 主构造参数被成员引用后编译成私有字段 <c>&lt;param&gt;P</c>，所以遍历字段即可；
	/// 包装器（raidModules.WrapHandlers）可能再套一层，故按 handler 类型递归到 4 层。
	/// </summary>
	private static FamilyDependencies Probe(List<IGameMessageHandler> handlers)
	{
		FamilyDependencies deps = new FamilyDependencies();
		HashSet<object> visited = new HashSet<object>(ReferenceComparer.Instance);
		foreach (IGameMessageHandler handler in handlers)
		{
			try
			{
				Walk(handler, 0, visited, deps);
			}
			catch
			{
				// 探测永远不能影响装配。
			}
		}
		return deps;
	}

	private static void Walk(object? node, int depth, HashSet<object> visited, FamilyDependencies deps)
	{
		if (node is null || depth > 4 || !visited.Add(node))
		{
			return;
		}
		Capture(node, deps);
		FieldInfo[] fields;
		try
		{
			fields = node.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
		}
		catch
		{
			return;
		}
		foreach (FieldInfo field in fields)
		{
			object? value;
			try
			{
				value = field.GetValue(node);
			}
			catch
			{
				continue;
			}
			if (value is null)
			{
				continue;
			}
			Capture(value, deps);
			if (value is IGameMessageHandler)
			{
				Walk(value, depth + 1, visited, deps);
			}
			else if (value is Array array)
			{
				foreach (object? item in array)
				{
					if (item is IGameMessageHandler)
					{
						Walk(item, depth + 1, visited, deps);
					}
				}
			}
			else if (value is IList list)
			{
				foreach (object? item in list)
				{
					if (item is IGameMessageHandler)
					{
						Walk(item, depth + 1, visited, deps);
					}
				}
			}
		}
	}

	private static void Capture(object node, FamilyDependencies deps)
	{
		if (deps.Inventory is null && node is Cn115Inventory inventory)
		{
			deps.Inventory = inventory;
		}
		if (deps.Characters is null && node is ICharacterStore characters)
		{
			deps.Characters = characters;
		}
		if (deps.Equipment is null && node is PvfContentStore equipment)
		{
			deps.Equipment = equipment;
		}
		if (deps.Shop is null && node is Cn115CashShopCatalog shop)
		{
			deps.Shop = shop;
		}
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

	private sealed class ReferenceComparer : IEqualityComparer<object>
	{
		public static readonly ReferenceComparer Instance = new ReferenceComparer();

		public new bool Equals(object? x, object? y)
		{
			return ReferenceEquals(x, y);
		}

		public int GetHashCode(object obj)
		{
			return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
		}
	}
}

/// <summary>
/// 派发壳：把「角色/外观」族处理器接进 <see cref="IGameMessageHandler"/> 表，只做两件事——
///   ① 每帧一行可观测日志 <c>[wire] &lt;名称&gt; op=&lt;n&gt; body=&lt;len&gt;</c>（len = 去掉 13 字节 CN115 头后的体长）；
///   ② 兜底 fail-closed：处理器内部任何异常都在这里收口，回结构化失败（本族约定 {0, lo, hi}），
///      不向 dispatcher 抛、不踢连接。取消仍按 dispatcher 的约定原样上抛。
/// </summary>
public sealed class Cn115CharacterFamilyHandler(
	string name,
	ushort opcode,
	IProtocolLog log,
	Func<GameConnectionState, ReadOnlyMemory<byte>, CancellationToken, Task> inner,
	ushort? failureOpcode = null,
	Func<byte[]>? failureBody = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		int length = frame.Length >= 13 ? frame.Length - 13 : frame.Length;
		log.Write(ProtocolLogLevel.Info, "WIRE-CHAR", $"[wire] {name} op={opcode} body={length}", connection.ConnectionId);
		try
		{
			await inner(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, "WIRE-CHAR", $"[wire] {name} op={opcode} failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			ushort reply = failureOpcode ?? opcode;
			try
			{
				byte[] body = failureBody?.Invoke() ?? Cn115AvatarFamilyWire.Failure(ushort.MaxValue);
				await Cn115AvatarFamilyWire.SendAsync(connection, reply, body, $"[wire] {name} failure reply", ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (Exception sendError)
			{
				log.Write(ProtocolLogLevel.Warn, "WIRE-CHAR", $"[wire] {name} op={opcode} failure reply could not be sent: {sendError.GetType().Name}: {sendError.Message}", connection.ConnectionId);
			}
		}
	}
}
