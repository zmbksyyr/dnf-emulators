using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Channels;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Framing;

namespace DNF115CN.Game.Protocol;























































public static class Cn115SocialFamilyRegistration
{
	public const string FamilyVariable = "DFO_SOCIAL_FAMILY";

	public const string GuildVariable = "DFO_GUILD_WIRE";

	public const string RawVariable = "DFO_SOCIAL_RAW";

	public const string OpVariable = "DFO_SOCIAL_OPS";

	public const string FailReplyVariable = "DFO_SOCIAL_FAIL_REPLY";

	/// <summary>一行的装配状态，装配期落 [wire] 日志，同时留作自测/GM 查询。</summary>
	public sealed record FamilyMember(string Name, string Key, ushort OpCode, string State, string Note);

	private sealed record Entry(
		string Name,
		string Key,
		ushort OpCode,
		string State,
		string Note,
		Func<GameConnectionState, ReadOnlyMemory<byte>, CancellationToken, Task>? Handle);

	private static readonly object Gate = new();

	private static readonly ConcurrentDictionary<(byte Category, ushort OpCode), Observation> Observations = new();

	private static readonly Dictionary<ushort, Entry> Claimed = new();

	private static readonly List<object> Instances = new();


	private static IReadOnlyList<FamilyMember> statuses = Array.Empty<FamilyMember>();

	/// <summary>已声明 opcode 的成员（用于 RAW 归因）；key 为 opcode。</summary>
	public static IReadOnlyDictionary<ushort, FamilyMember> ClaimedOpcodes
	{
		get
		{
			lock (Gate)
			{
				return Claimed.ToDictionary(static p => p.Key, static p => new FamilyMember(p.Value.Name, p.Value.Key, p.Value.OpCode, p.Value.State, p.Value.Note));
			}
		}
	}

	/// <summary>本批装配结果（[wire] 日志的同一份数据）。</summary>
	public static IReadOnlyList<FamilyMember> Statuses
	{
		get
		{
			lock (Gate)
			{
				return statuses;
			}
		}
	}

	/// <summary>
	/// 取证已定号但不由本族直接注册的成员；Prey 由唯一的 shared opcode handler 覆盖。
	/// 保留类型清单供接线审计区分“共享分发覆盖”与“未引用死代码”。
	/// </summary>
	public static IReadOnlyList<Type> BlockedMembers { get; } = new Type[1] { typeof(Cn115PreyOrderHandler) };

	private sealed class Observation
	{
		public long Count;
	}

	/// <summary>GameDispatcher 的唯一装配入口（与 Cn115AuctionRegistration.Attach 同形态）。</summary>
	public static IReadOnlyList<IGameMessageHandler> Attach(IProtocolLog log, IEnumerable<IGameMessageHandler> existing)
        => Attach(log, existing, null, null);

    /// <summary>The actual host supplies its prepared main-db service. A supplied
    /// main path may never silently reopen a guessed independent guild.db.</summary>
    public static IReadOnlyList<IGameMessageHandler> Attach(IProtocolLog log, IEnumerable<IGameMessageHandler> existing,
        string? mainDatabasePath, Cn115GuildService? guildService, ICharacterStore? characters = null, ChannelCatalog? channelCatalog = null,
        PvfQuestChain? questChain = null)
    {
        ArgumentNullException.ThrowIfNull(existing);
        bool host = !string.IsNullOrWhiteSpace(mainDatabasePath);
        if (host && Truthy(Environment.GetEnvironmentVariable(FamilyVariable), true)
            && Truthy(Environment.GetEnvironmentVariable(GuildVariable), true))
        {
            if (guildService is not null && !string.Equals(Path.GetFullPath(mainDatabasePath!), Path.GetFullPath(guildService.Store.Schema.Path), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Host guild service database differs from the resolved main database");
        }
		List<IGameMessageHandler> all = new List<IGameMessageHandler>(existing);
		if (log is null)
		{
			return all;
		}
		lock (Gate)
		{
			if (!Truthy(Environment.GetEnvironmentVariable(FamilyVariable), fallback: true))
			{
				log.Write(ProtocolLogLevel.Info, "WIRE", $"{FamilyVariable}=0：社交/公会族不装配（未知帧仍由 SOCIAL-RAW 兜底）", null);
				return all;
			}
			HashSet<(byte, ushort)> used = all.Select(static h => (h.Category, h.OpCode)).ToHashSet();
			List<FamilyMember> rows = new List<FamilyMember>();
			try
			{
				if (host && guildService is null && Truthy(Environment.GetEnvironmentVariable(GuildVariable), true))
				{
					// Missing explicit host authority must not fall into the legacy
					// two-argument ABI's independently writable guild.db branch.
					const string reason = "no unambiguous host realm/main-database binding; no legacy fallback";
					rows.Add(new FamilyMember("公会", "guild", 0, "blocked", reason));
					log.Write(ProtocolLogLevel.Warn, "WIRE", "[wire] 公会 blocked: " + reason, null);
				}
				else
					AttachGuild(log, all, used, rows, guildService);
			}
			catch (Exception ex)
			{
				log.Write(ProtocolLogLevel.Warn, "WIRE", $"公会装配失败（handler 表保持原样）：{ex.GetType().Name}: {ex.Message}", null);
				rows.Add(new FamilyMember("公会", "guild", 0, "failed", $"attach: {ex.GetType().Name}"));
			}
			try
			{
				AttachPendingFamily(log, all, used, rows, mainDatabasePath);
			}
			catch (Exception ex)
			{
				log.Write(ProtocolLogLevel.Warn, "WIRE", $"社交族装配失败（handler 表保持原样）：{ex.GetType().Name}: {ex.Message}", null);
			}
			rows.Add(new FamilyMember("猎手令", "prey", Cn115PreyOrderHandlerOpCode, "covered",
				"op=1635 由 Cn115RaidMapOrderHandler 共享分发；legacy-owned Pvf.IsPrey run 转入 HandlePreyOrderAsync/SetPreyOrder；不重复注册"));
			log.Write(ProtocolLogLevel.Info, "WIRE",
				$"[wire] 猎手令 op={Cn115PreyOrderHandlerOpCode} covered-by-shared-dispatch; legacy Pvf.IsPrey routes to HandlePreyOrderAsync",
				null);
			statuses = rows;
			int ready = rows.Count(static r => r.State == "ready");
			int observe = rows.Count(static r => r.State == "observe");
			int pending = rows.Count(static r => r.State == "pending");
			log.Write(ProtocolLogLevel.Info, "WIRE",
				$"社交/公会族装配完成：ready={ready} observe={observe} pending={pending} blocked={rows.Count(static r => r.State is "blocked" or "failed")} total={rows.Count}",
				null);
			// [wiring 2026-10-27] opcode 缺口族（26 个「有引用未实现」号）：只往表尾追加，
			// 不改 GameDispatcher 的分发逻辑，也不碰 handlers\server103_host.cs。
			// [wiring 2026-11-24] 基线缺口族（baseline 20261124 的 85 个零处理点号）：同样只追加。
			return Cn115BaselineGapRegistration.AttachBaselineOnly(log, Cn115GapProbeRegistration.Attach(log, all, characters, channelCatalog, questChain));
		}
	}

	/// <summary>Cn115PreyOrderHandler.OpCode 的只读镜像（协议层不引用 Handlers 的实例，值 1635 见该文件）。</summary>
	private const ushort Cn115PreyOrderHandlerOpCode = 1635;

	/// <summary>
	/// 本轮（2026-10-27）取证到 opcode、但载荷尚未解析的成员：默认按「只归因 + 收证」注册。
	/// 语义与 <see cref="OpVariable"/> 完全一致（包装只落日志，域 handler 仍以 RequestOpCode=0 拒绝执行），
	/// 区别只是这些号有 RVA 级证据，不需要运维从环境变量喂；环境变量优先级更高，可覆盖。
	/// 证据明细见 work\evidence\opcode_evidence_round2.md。
	/// </summary>
	private static readonly Dictionary<string, (ushort OpCode, string Source, string Note)> Forensicked = new(StringComparer.OrdinalIgnoreCase)
	{
		["friend"] = (1434, "0x1442C1039 / 0x1442C11A9",
			"CommunityWindowVer3::CommunityRequestFriendSlot::proc 的两个 λ 直发（d=0）；shape u8 str；0x59A 全客户端 3 个发送点同形"),
		["social"] = (2391, "0x1442C0979 / 0x1442C8FE1",
			"onEvent@CommunityWindowVer3 λ（d=1）+ groupProc λ（d=2）；shape buf（不透明块）；0x957 全客户端 2 个发送点"),
		["explorer"] = (1437, "0x140DF770E / 0x140DF7557",
			"ChangeAdventurerNameWindow::openConfirmWindow / openForceConfirmWindow 的 λ（d=2）；shape str u16 u16；0x59D 全客户端 2 个发送点"),
	};

	private static void AttachGuild(IProtocolLog log, List<IGameMessageHandler> all, HashSet<(byte, ushort)> used, List<FamilyMember> rows, Cn115GuildService? hostService)
	{
		if (!Truthy(Environment.GetEnvironmentVariable(GuildVariable), fallback: true))
		{
			log.Write(ProtocolLogLevel.Info, "WIRE", $"[wire] 公会 op={Cn115GuildWire.ApplyOpCode} skipped {GuildVariable}=0", null);
			rows.Add(new FamilyMember("公会", "guild", Cn115GuildWire.ApplyOpCode, "skipped", $"{GuildVariable}=0"));
			return;
		}
		Cn115GuildService service;
        string database;
        if (hostService is not null)
        {
            service = hostService;
            database = service.Store.Schema.Path;
        }
        else
        {
            // Preserve the old two-argument component ABI; the real host never takes this branch.
            database = GuildDatabase();
            var schema = new Cn115GuildSchema(database);
            schema.EnsureCreated();
            service = new Cn115GuildService(new Cn115GuildStore(schema), new Cn115LiveGuildHallRules(), TimeProvider.System);
        }
		Instances.Add(service);
		int selectionIndex = all.FindIndex(h => h.Category == 1 && h.OpCode == 4);
		if (selectionIndex >= 0 && all[selectionIndex] is not GuildNoticeSelectionHandler)
			all[selectionIndex] = new GuildNoticeSelectionHandler(all[selectionIndex],
				new Cn115GuildHandler(service, log, Cn115GuildWire.NoticeOpCode), log);
		foreach (ushort opCode in new ushort[] { Cn115GuildBasePreflight.OpCode, Cn115GuildMemberSnapshotWire.RequestOpCode, Cn115GuildWire.NoticeOpCode, Cn115GuildWire.SettingsOpCode, Cn115GuildWire.ApplyOpCode, Cn115GuildWire.HallOpCode })
		{
            if (opCode == Cn115GuildMemberSnapshotWire.RequestOpCode && service.MemberProjection is null)
                continue;
			if (!used.Add((1, opCode)))
			{
				log.Write(ProtocolLogLevel.Warn, "WIRE", $"[wire] 公会 op={opCode} skipped reason=opcode-occupied", null);
				rows.Add(new FamilyMember("公会", "guild", opCode, "skipped", "opcode occupied"));
				continue;
			}
			Cn115GuildHandler inner = new Cn115GuildHandler(service, log, opCode);
			Instances.Add(inner);
			Cn115SocialFamilyHandler wrapper = new Cn115SocialFamilyHandler("公会", "guild", opCode, inner.HandleAsync, log);
			all.Add(wrapper);
			string note = opCode == Cn115GuildBasePreflight.OpCode
                ? "C228 master-only first base; personal honor, carried tickets and wallet checked atomically; native display separate"
                : opCode == Cn115GuildMemberSnapshotWire.RequestOpCode
                ? "C365 read-only current membership, N2 display then complete N70 manager snapshot"
                : opCode == Cn115GuildWire.NoticeOpCode
				? "C154 master-only atomic notice+replay; native ACK and N141 manager update"
				: opCode == Cn115GuildWire.SettingsOpCode
				? "C732 master-only atomic settings+replay; native ACK; manager refresh unproven"
				: opCode == Cn115GuildWire.HallOpCode ? "rules=live PVF; upgrade time unit unresolved" : "body=u32 名长+名字+u32";
			rows.Add(new FamilyMember("公会", "guild", opCode, "ready", note));
			log.Write(ProtocolLogLevel.Info, "WIRE", $"[wire] 公会 op={opCode} ready pack={opCode} note={note} db={database}", null);
		}
	}

	private sealed class GuildNoticeSelectionHandler(IGameMessageHandler inner, Cn115GuildHandler notice,
		IProtocolLog log) : IGameMessageHandler
	{
		public byte Category => inner.Category;
		public ushort OpCode => inner.OpCode;
		public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
		{
			SessionState beforeState = connection.Session.State;
			await inner.HandleAsync(connection, frame, ct).ConfigureAwait(false);
			if (connection.Session.State != SessionState.CharacterSelected
				|| beforeState != SessionState.RosterReady) return;
			try { await notice.RestoreNoticeAsync(connection, ct).ConfigureAwait(false); }
			catch (OperationCanceledException) when (ct.IsCancellationRequested || connection.Disconnected.IsCancellationRequested) { throw; }
			catch (Exception ex)
			{ log.Write(ProtocolLogLevel.Warn, "GUILD", $"N141 selection recovery deferred: {ex.GetType().Name}", connection.ConnectionId); }
		}
	}

	private static void AttachPendingFamily(IProtocolLog log, List<IGameMessageHandler> all, HashSet<(byte, ushort)> used, List<FamilyMember> rows, string? hostMainPath)
	{
		string database = string.IsNullOrWhiteSpace(hostMainPath) ? MainDatabase() : Path.GetFullPath(hostMainPath);
		SqliteConnectionFactory factory = new SqliteConnectionFactory(database);
		SqliteCharacterStore characters = new SqliteCharacterStore(factory);
		Instances.Add(factory);
		Instances.Add(characters);
		Dictionary<string, ushort> declared = ReadOps();

        // These are group metadata routes, not additional social-family members.
        if (!string.IsNullOrWhiteSpace(hostMainPath))
        {
            if (!used.Add((1, Cn115FriendMemberWire.Edit)))
                throw new InvalidOperationException("Friend membership route already assigned");
            all.Add(new Cn115FriendMemberHandler(factory, characters, log));
            var groups = new Cn115FriendGroupStore(factory);
            foreach (ushort op in new ushort[] { Cn115FriendGroupWire.Save, Cn115FriendGroupWire.Read })
            {
                if (!used.Add((1, op)))
                    throw new InvalidOperationException($"Friend group route {op} already assigned");
                all.Add(new Cn115FriendGroupHandler(op, groups, factory, characters, log));
            }
        }

		foreach (Pending member in PendingMembers())
		{
			// A configured number is not a codec. Only the pinned family members may own a route.
			if (!Forensicked.TryGetValue(member.Key, out var fx) || fx.OpCode == 0)
			{
				rows.Add(new FamilyMember(member.Name, member.Key, 0, "pending", "Disabled: no typed native request"));
				log.Write(ProtocolLogLevel.Info, "WIRE", $"[wire] {member.Name} op=0 pending reason=no-evidenced-opcode", null);
				continue;
			}
			ushort declaredOp = fx.OpCode;
			string opSource = "forensicked:" + fx.Source;
			string evidence = fx.Note;
			if (declared.TryGetValue(member.Key, out var configured) && configured != declaredOp)
				log.Write(ProtocolLogLevel.Warn, "WIRE", $"[wire] {member.Name} ignored conflicting opcode override", null);
			if (!used.Add((1, declaredOp)))
			{
				rows.Add(new FamilyMember(member.Name, member.Key, declaredOp, "skipped", "opcode occupied"));
				log.Write(ProtocolLogLevel.Warn, "WIRE", $"[wire] {member.Name} op={declaredOp} skipped reason=opcode-occupied", null);
				continue;
			}
			Func<GameConnectionState, ReadOnlyMemory<byte>, CancellationToken, Task> handle = member.Build(factory, characters, log);
			IGameMessageHandler wrapper = member.Key == "social"
                ? new Cn115SocialQueryObserver(declaredOp, handle)
                : new Cn115SocialFamilyHandler(member.Name, member.Key, declaredOp, handle, log);
			all.Add(wrapper);
			lock (Gate)
			{
				Claimed[declaredOp] = new Entry(member.Name, member.Key, declaredOp, member.Key is "explorer" or "friend" ? "ready" : "observe", member.Key is "explorer" or "friend" ? "56.2.17.0 typed persistent local service" : "C2391 typed two-byte query: observation only", handle);
			}
			string note = "C2391 read-only observation; not a block-list mutation. " + evidence;
			rows.Add(new FamilyMember(member.Name, member.Key, declaredOp, member.Key is "explorer" or "friend" ? "ready" : "observe", member.Key is "explorer" or "friend" ? "56.2.17.0 typed persistent local service" : note));
			log.Write(ProtocolLogLevel.Info, "WIRE",
				$"[wire] {member.Name} op={declaredOp} source={opSource} routed (pinned handler)",
				null);
		}
	}

	private sealed record Pending(
		string Name,
		string Key,
		Func<SqliteConnectionFactory, ICharacterStore, IProtocolLog, Func<GameConnectionState, ReadOnlyMemory<byte>, CancellationToken, Task>> Build);

	private static Pending[] PendingMembers()
	{
		return new Pending[]
		{
			new Pending("社交面板", "social", static (f, c, log) =>
			{
				Cn115Social social = new Cn115Social(new Cn115SocialStore(f), c, log);
				Cn115SocialHandler handler = new Cn115SocialHandler(social, log);
				lock (Gate)
				{
					Instances.Add(social);
					Instances.Add(handler);
				}
				return handler.HandleAsync;
			}),
			new Pending("好友", "friend", static (f, c, log) =>
			{
				Cn115Friend friends = new Cn115Friend(new Cn115FriendStore(f), c, log);
				Cn115FriendHandler handler = new Cn115FriendHandler(friends, c, log);
				lock (Gate)
				{
					Instances.Add(friends);
					Instances.Add(handler);
				}
				return handler.HandleAsync;
			}),
			new Pending("心情", "mood", static (f, c, log) =>
			{
				Cn115Moods moods = new Cn115Moods(new Cn115MoodStore(f), log);
				Cn115MoodHandler handler = new Cn115MoodHandler(moods, c, log);
				lock (Gate)
				{
					Instances.Add(moods);
					Instances.Add(handler);
				}
				return handler.HandleAsync;
			}),
			new Pending("精锐小队", "elite", static (f, c, log) =>
			{
				Cn115EliteCompanions companions = new Cn115EliteCompanions(new Cn115EliteCompanionStore(f), log);
				Cn115EliteCompanionsHandler handler = new Cn115EliteCompanionsHandler(companions, c, log);
				lock (Gate)
				{
					Instances.Add(companions);
					Instances.Add(handler);
				}
				return handler.HandleAsync;
			}),
			new Pending("Endkeeper", "endkeeper", static (f, c, log) =>
			{
				Cn115Endkeeper endkeeper = new Cn115Endkeeper(new Cn115EndkeeperStore(f), log);
				Cn115EndkeeperHandler handler = new Cn115EndkeeperHandler(endkeeper, c, log);
				lock (Gate)
				{
					Instances.Add(endkeeper);
					Instances.Add(handler);
				}
				return handler.HandleAsync;
			}),
			// Repair and personal shops have dedicated typed registrations in the host.
			new Pending("冒险团名", "explorer", static (f, c, log) =>
			{
				Cn115ExplorerNames names = new Cn115ExplorerNames(new Cn115ExplorerNameStore(f), log);
				Cn115ExplorerNamesHandler handler = new Cn115ExplorerNamesHandler(names, log);
				lock (Gate)
				{
					Instances.Add(names);
					Instances.Add(handler);
				}
				return handler.HandleAsync;
			}),
			new Pending("金币携带上限", "gold", static (f, c, log) =>
			{
				Cn115GoldCarry carry = new Cn115GoldCarry(new Cn115GoldCarryStore(f), log);
				Cn115GoldCarryHandler handler = new Cn115GoldCarryHandler(carry, c, log);
				lock (Gate)
				{
					Instances.Add(carry);
					Instances.Add(handler);
				}
				return handler.HandleAsync;
			}),
			new Pending("瞬移光环", "aura", static (f, c, log) =>
			{
				Cn115AuraTeleport teleport = new Cn115AuraTeleport(new Cn115AuraTeleportStore(f), log);
				Cn115AuraTeleportHandler handler = new Cn115AuraTeleportHandler(teleport, c, log);
				lock (Gate)
				{
					Instances.Add(teleport);
					Instances.Add(handler);
				}
				return handler.HandleAsync;
			}),
			new Pending("机器人挂机", "robot", static (f, c, log) =>
			{
				Cn115RobotHandl robots = new Cn115RobotHandl(new Cn115RobotStore(f), log);
				Cn115RobotHandlHandler handler = new Cn115RobotHandlHandler(robots, log);
				lock (Gate)
				{
					Instances.Add(robots);
					Instances.Add(handler);
				}
				return handler.HandleAsync;
			}),
		};
	}

	/// <summary>
	/// 未知帧观测：只读 frame、只写日志、不解析不执行不回包。开关 DFO_SOCIAL_RAW（默认 1）。
	/// 已声明号的帧按名字归因，并尝试用该 opcode 解 body（失败落原文 hex）；
	/// 未声明号的帧落 SOCIAL-RAW，给出「把它写进 DFO_SOCIAL_OPS」的提示。
	/// </summary>
	public static void ObserveUnknown(IProtocolLog log, GameConnectionState? connection, byte category, ushort opcode, ReadOnlySpan<byte> frame)
	{
		if (log is null)
		{
			return;
		}
		try
		{
			if (category != 1)
			{
				return;
			}
			if (!Truthy(Environment.GetEnvironmentVariable(FamilyVariable), fallback: true))
			{
				return;
			}
			if (!Truthy(Environment.GetEnvironmentVariable(RawVariable), fallback: true))
			{
				return;
			}
			Observation observation = Observations.GetOrAdd((category, opcode), static _ => new Observation());
			long count = Interlocked.Increment(ref observation.Count);
			if (count > 3 && count % 100 != 0)
			{
				return;
			}
			long? id = connection?.ConnectionId;
			if (Claimed.TryGetValue(opcode, out Entry? entry))
			{
				(ReadOnlyMemory<byte> body, bool opened) = TryOpenBody(connection, opcode, frame);
				string bodyHex = Hex(body.Span, 64);
				log.Write(ProtocolLogLevel.Info, "WIRE",
					$"{entry.Name} op={opcode} body={body.Length} n={count} opened={(opened ? 1 : 0)} hex={bodyHex}",
					id);
				return;
			}
			string hex = Hex(frame, 64);
			log.Write(ProtocolLogLevel.Info, "SOCIAL-RAW",
				$"cat={category} op={opcode} len={frame.Length} n={count} hex={hex} note=no-evidenced-opcode;{OpVariable}=<key>=<n> 可归因",
				id);
			if (opcode == 1256)
			{
				ObserveModuleEntryReport(log, connection, frame, id);
			}
		}
		catch
		{
			// 观测永远不能影响派发。
		}
	}

	private static (ReadOnlyMemory<byte> Body, bool Opened) TryOpenBody(GameConnectionState? connection, ushort opcode, ReadOnlySpan<byte> frame)
	{
		if (connection is null || frame.Length < 13)
		{
			return (frame.ToArray(), false);
		}
		try
		{
			byte[] body = Cn115AvatarFamilyWire.OpenBody(connection, opcode, frame);
			return (body, true);
		}
		catch
		{
			return (frame.ToArray(), false);
		}
	}

	private static void ObserveModuleEntryReport(IProtocolLog log, GameConnectionState? connection, ReadOnlySpan<byte> frame, long? id)
	{
		GameHeaderC2S header = GameHeaderC2S.Parse(frame);
		if (header.Category != 1 || header.OpCode != 1256 || header.Length != frame.Length || header.BodyLength != 12)
		{
			log.Write(ProtocolLogLevel.Info, "MODULE-ENTRY-RAW", $"op=1256 validFrame=0 frame={frame.Length} body={header.BodyLength}; no reply", id);
			return;
		}
		(ReadOnlyMemory<byte> body, bool opened) = TryOpenBody(connection, header.OpCode, frame);
		if (!opened || body.Length != 12)
		{
			log.Write(ProtocolLogLevel.Info, "MODULE-ENTRY-RAW", $"op=1256 opened={(opened ? 1 : 0)} body={body.Length} expected=12; no parse/reply", id);
			return;
		}
		ReadOnlySpan<byte> span = body.Span;
		uint value0 = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(0, 4));
		uint value1 = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(4, 4));
		uint value2 = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(8, 4));
		log.Write(ProtocolLogLevel.Info, "MODULE-ENTRY-RAW",
			$"op=1256 seq={header.Sequence} body=12 u32_0_unknown={value0} u32_1_unknown={value1} u32_2_unknown={value2} segment0={Hex(span.Slice(0, 4), 4)} segment1={Hex(span.Slice(4, 4), 4)} segment2={Hex(span.Slice(8, 4), 4)} meaning=opaque; observationOnly=1",
			id);
	}
	private static string Hex(ReadOnlySpan<byte> data, int take)
	{
		if (data.Length == 0)
		{
			return string.Empty;
		}
		int length = data.Length > take ? take : data.Length;
		return Convert.ToHexString(data.Slice(0, length));
	}

	private static Dictionary<string, ushort> ReadOps()
	{
		Dictionary<string, ushort> map = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
		string? raw = Environment.GetEnvironmentVariable(OpVariable);
		if (string.IsNullOrWhiteSpace(raw))
		{
			return map;
		}
		foreach (string part in raw.Split(new char[2] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			int eq = part.IndexOf('=');
			if (eq <= 0 || eq == part.Length - 1)
			{
				continue;
			}
			string key = part.Substring(0, eq).Trim();
			string value = part.Substring(eq + 1).Trim();
			if (ushort.TryParse(value, out ushort opcode) && opcode != 0)
			{
				map[key] = opcode;
			}
		}
		return map;
	}

	/// <summary>与拍卖行/称号簿同源的库探测顺序（DFO_MAIN_DB → cwd\data → 二进制目录\data）。</summary>
	private static string MainDatabase()
	{
		string? overridden = Environment.GetEnvironmentVariable("DFO_MAIN_DB");
		if (!string.IsNullOrWhiteSpace(overridden))
		{
			return overridden;
		}
		foreach (string root in new string[2] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
		{
			string candidate = Path.Combine(root, "data", "dnf115cn.db");
			if (File.Exists(candidate))
			{
				return candidate;
			}
		}
		return Path.Combine(Directory.GetCurrentDirectory(), "data", "dnf115cn.db");
	}

	/// <summary>公会独立库（G1）：DFO_GUILD_DB → 主库同目录 guild.db。</summary>
	private static string GuildDatabase()
	{
		string? overridden = Environment.GetEnvironmentVariable("DFO_GUILD_DB");
		if (!string.IsNullOrWhiteSpace(overridden))
		{
			return overridden;
		}
		string main = MainDatabase();
		string? directory = Path.GetDirectoryName(main);
		return Path.Combine(string.IsNullOrEmpty(directory) ? "." : directory, "guild.db");
	}

	/// <summary>异常时是否回结构化失败：S2C 布局零证据，默认不发。</summary>
	internal static bool FailReplyEnabled =>
		Truthy(Environment.GetEnvironmentVariable(FailReplyVariable), fallback: false);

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
/// 族内统一包装：收帧先落「&lt;名称&gt; op=&lt;n&gt; body=&lt;len&gt;」，再交给域 handler；
/// 任何异常都在这里吃掉（fail-closed）：落结构化 WIRE-FAIL 行、不抛、不断线、不踢人。
/// DFO_SOCIAL_FAIL_REPLY=1 时才额外回 3 字节 {0,lo,hi}（Cn115AvatarFamilyWire.Failure），
/// 因为回包布局未取证，默认只记不发。
/// </summary>
public sealed class Cn115SocialFamilyHandler(
	string name,
	string key,
	ushort opcode,
	Func<GameConnectionState, ReadOnlyMemory<byte>, CancellationToken, Task> handle,
	IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public string Name => name;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		int body = frame.Length > 13 ? frame.Length - 13 : 0;
		log.Write(ProtocolLogLevel.Info, "WIRE", $"{name} op={opcode} body={body}", connection.ConnectionId);
		try
		{
			await handle(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			log.Write(ProtocolLogLevel.Warn, "WIRE-FAIL",
				$"{name} op={opcode} status=internal kind={ex.GetType().Name} msg={ex.Message}",
				connection.ConnectionId);
			if (!Cn115SocialFamilyRegistration.FailReplyEnabled)
			{
				return;
			}
			try
			{
				await Cn115AvatarFamilyWire.SendAsync(connection, opcode, Cn115AvatarFamilyWire.Failure(500), $"CN115 {key} op {opcode} failure", ct)
					.ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (OperationCanceledException) when (ct.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception send)
			{
				log.Write(ProtocolLogLevel.Warn, "WIRE-FAIL",
					$"{name} op={opcode} failure reply not sent: {send.GetType().Name}",
					connection.ConnectionId);
			}
		}
	}
}


/// <summary>Keep C2391 in the dispatcher's read-only path. It is not a block-list mutation.</summary>
internal sealed class Cn115SocialQueryObserver(ushort opcode,
    Func<GameConnectionState, ReadOnlyMemory<byte>, CancellationToken, Task> observe) : IObservationOnlyHandler
{
    public byte Category => 1;
    public ushort OpCode => opcode;
    public Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct) => observe(c, frame, ct);
}
