using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Protocol.Channel;
using DNF115CN.Protocol.Framing;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class GameDispatcher(GameServices services, params IGameMessageHandler[] handlers)
{
	private sealed class RequestSequenceState
	{
		public bool Initialized;
		public ushort Wire;
		public long Expanded;
	}

	// The TCP host dispatches every split frame in order. Observe all packets,
	// not just C44: a consumable may be unused throughout an entire wire cycle.
	// One high-water mark per live connection is enough; no per-packet cache grows.
	private static readonly ConditionalWeakTable<GameConnectionState, RequestSequenceState> RequestSequences = new();

	internal static long ObserveRequestSequence(GameConnectionState connection, ushort wire)
	{
		RequestSequenceState state = RequestSequences.GetOrCreateValue(connection);
		lock (state)
		{
			if (!state.Initialized)
			{
				state.Initialized = true;
				state.Wire = wire;
				return state.Expanded = wire;
			}
			int forward = unchecked((ushort)(wire - state.Wire));
			if (forward == 0) return state.Expanded;
			if (forward < 32768)
			{
				state.Expanded = checked(state.Expanded + forward);
				state.Wire = wire;
				return state.Expanded;
			}
			// A nearby delayed retry belongs to the prior serial, including
			// 65535 retried just after 0. It must not move the high-water mark.
			return checked(state.Expanded - (65536 - forward));
		}
	}

	private sealed class ReconcileObservation
	{
		public long CompletedAt;

		public object? Identity;
	}

	// [wiring 2026-10-27] 称号簿 + 收集箱装配点（与拍卖行同一模式：Attach 链，函数内部自己 try/catch，
	
	// [wiring 2026-10-27] 社交/公会族（12 个 handler）同一形态挂在链尾：已定号的（公会 737/1763）真的进表，
	// 未取证 opcode 的在 Cn115SocialFamilyRegistration 里只建实例 + RAW 观测，绝不猜号。
	// [wiring 2026-10-27] 角色/外观族（染色/预设/时装选项/合成/职业转换/独占/改名/角色栏/满提示/快捷语）
	// 同形态插在社交族内层，见 Cn115CharacterFamilyRegistration。
	private readonly Dictionary<(byte Category, ushort OpCode), IGameMessageHandler> _handlers = Cn115MainMissionRegistration.Attach(services.Log, Cn115GuildCreateRegistration.Attach(services.Log, services.GuildCreation, Cn115SocialFamilyRegistration.Attach(services.Log, Cn115CharacterFamilyRegistration.Attach(services.Log, Cn115TitleCollectWiring.Attach(services.Log, Cn115AuctionRegistration.Attach(services.Log, handlers, services.MainDatabasePath, services.AuctionInventory, services.AuctionCharacters, services.AuctionBundleCatalog), services.TitleItemStateFactory, services.MainDatabasePath, services.AuctionInventory, services.TitleUseRuntime), services.MainDatabasePath), services.Options.FirstPacket == FirstPacketMode.Cn115 ? services.MainDatabasePath : null, services.GuildRuntime?.Service, services.AuctionCharacters, services.Catalog, services.QuestChain)), services.MainMissions).ToDictionary((IGameMessageHandler h) => (Category: h.Category, OpCode: h.OpCode));

	private readonly ConditionalWeakTable<GameConnectionState, ReconcileObservation> observations = new ConditionalWeakTable<GameConnectionState, ReconcileObservation>();

	public SemaphoreSlim? OperationGate { get; init; }

	public Cn115GmDungeonUsage? GmUsage { get; init; }

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public TimeSpan UnknownReconcileInterval { get; init; }

	public IReadOnlyCollection<(byte Category, ushort OpCode)> RegisteredOpCodes => _handlers.Keys;

	public IReadOnlyDictionary<(byte Category, ushort OpCode), string> RegisteredHandlerTypes
		=> _handlers.ToDictionary(kv => kv.Key, kv => kv.Value.GetType().Name);

	public IReadOnlyDictionary<(byte Category, ushort OpCode), bool> RegisteredObservationOnlyHandlers
		=> _handlers.ToDictionary(kv => kv.Key, kv => kv.Value is IObservationOnlyHandler);

	public Func<GameConnectionState, ReadOnlyMemory<byte>, CancellationToken, Task>? BeforeDispatch { get; init; }

	public Func<GameConnectionState, ReadOnlyMemory<byte>, CancellationToken, Task>? AfterDispatch { get; init; }

	public Func<GameConnectionState, Task>? AfterDisconnect { get; init; }

	private static object ObservationIdentity(GameConnectionState c)
	{
		return (c.Session.AccountId, c.Session.SelectedCharacterId, c.Session.State, c.Cn115ServerNo, c.Cn115ChannelNo, (c.QuestTownId, c.QuestTownArea, c.QuestAdventure, c.SceneEntrySent, c.TutorialReturnSent, c.QuestDungeonMenu, c.Disconnected.IsCancellationRequested));
	}

	public async Task DisconnectAsync(GameConnectionState connection)
	{
		// Cancellation must release in-flight requests before waiting for the host gate.
		connection.CancelPendingOperations();
		if (OperationGate != null)
		{
			await OperationGate.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
			try
			{
				if (AfterDisconnect != null)
					await AfterDisconnect(connection).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			finally
			{
				OperationGate.Release();
			}
		}
		if (AfterDisconnect != null)
			await AfterDisconnect(connection).ConfigureAwait(continueOnCapturedContext: false);
	}

	public async Task<bool> SendFirstPacketAsync(GameConnectionState connection, CancellationToken ct)
	{
		(ChannelServer, ChannelEndpoint)? tuple = services.Catalog.FindByGamePort(connection.LocalPort);
		services.Log.Write(ProtocolLogLevel.Info, "GAME", (!tuple.HasValue) ? $"游戏端口 {connection.LocalPort} 不在频道目录中" : $"游戏端口 {connection.LocalPort} 对应 server={tuple.Value.Item1.ServerId} channel={tuple.Value.Item2.ChannelNo}", connection.ConnectionId);
		switch (services.Options.FirstPacket)
		{
		case FirstPacketMode.Cn115:
		{
			if (!tuple.HasValue)
			{
				throw new InvalidOperationException("Game endpoint has no directory identity");
			}
			byte[] array3 = (connection.Cn115KeyMaterial = RandomNumberGenerator.GetBytes(334));
			if (Environment.GetEnvironmentVariable("DFO_KEY_DUMP") == "1")
			{
				try
				{
					System.IO.File.AppendAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "key_dump.txt"),
						$"{DateTime.UtcNow:O} conn={connection.ConnectionId} {System.Convert.ToHexString(array3)}{Environment.NewLine}");
				}
				catch
				{
				}
			}
			checked
			{
				connection.Cn115ServerNo = (byte)tuple.Value.Item1.ServerId;
				connection.Cn115ChannelNo = (byte)tuple.Value.Item2.ChannelNo;
			}
			byte[] array4 = ChannelInfoCn115.BuildPlaintext(array3, services.Options.AdvertiseHost, (uint)tuple.Value.Item1.ServerId, (uint)tuple.Value.Item2.ChannelNo, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), services.Options.Cn115Field5, (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue), services.Options.Cn115UdpPort1, services.Options.Cn115UdpPort2);
			await connection.Sink.SendAsync(ChannelInfoCn115.BuildPacket(array4), $"CHANNELINFO(cn115) plain={array4.Length}B", ct).ConfigureAwait(continueOnCapturedContext: false);
			return true;
		}
		case FirstPacketMode.Us110:
		{
			byte[] keyBlob = services.Options.KeyBlob;
			if (keyBlob != null)
			{
				uint serverNo = (uint)(tuple?.Item1.ServerId ?? 1);
				uint num = (uint)(tuple?.Item2.ChannelNo ?? 11);
				byte[] array = ChannelInfoFirstPacket.BuildUs110Plaintext(keyBlob, services.Options.AdvertiseHost, $"ch.{num}", serverNo, num, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
				byte[] array2 = connection.Writer.BuildChannelInfoPacket(array);
				await connection.Sink.SendAsync(array2, $"CHANNELINFO(us110 实验) plain={array.Length}B", ct).ConfigureAwait(continueOnCapturedContext: false);
				return true;
			}
			services.Log.Write(ProtocolLogLevel.Warn, "GAME", "firstPacket=us110 但密钥材料缺失，改为只观察", connection.ConnectionId);
			return false;
		}
		case FirstPacketMode.HexFile:
		{
			byte[] hexFilePacket = services.Options.HexFilePacket;
			if (hexFilePacket != null)
			{
				await connection.Sink.SendAsync(hexFilePacket, $"首包(hexFile 实验) {hexFilePacket.Length}B", ct).ConfigureAwait(continueOnCapturedContext: false);
				return true;
			}
			services.Log.Write(ProtocolLogLevel.Warn, "GAME", "firstPacket=hexFile 但文件缺失，改为只观察", connection.ConnectionId);
			return false;
		}
		default:
			services.Log.Write(ProtocolLogLevel.Info, "GAME", "firstPacket=none：不主动发包，等待并记录客户端字节", connection.ConnectionId);
			return false;
		}
	}

	// QA may time every dispatch without changing frame handling or the operation gate.
    private static readonly bool ProfileLocal = Environment.GetEnvironmentVariable("CN115_LOCAL_PROFILE") == "1";
    public async Task<bool> DispatchAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length >= 13 && frame.Span[0] == 1 && (ProfileLocal || (frame.Span[1] == 39 && frame.Span[2] == 0)))
		{
			return await DispatchTimedAsync(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		if (OperationGate == null)
		{
			return await DispatchCore(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		await OperationGate.WaitAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			return await DispatchCore(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		finally
		{
			OperationGate.Release();
		}
	}

	private async Task<bool> DispatchTimedAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		long started = Clock.GetTimestamp();
		double gate = -1.0;
		double before = -1.0;
		double handled = -1.0;
		bool acquired = false;
		try
		{
			if (OperationGate != null)
			{
				await OperationGate.WaitAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
				acquired = true;
			}
			gate = Clock.GetElapsedTime(started).TotalMilliseconds;
			return await DispatchCore(connection, frame, ct, Mark).ConfigureAwait(continueOnCapturedContext: false);
		}
		finally
		{
			if (acquired)
			{
				OperationGate.Release();
			}
			double totalMilliseconds = Clock.GetElapsedTime(started).TotalMilliseconds;
			if (ProfileLocal || totalMilliseconds >= 250.0)
			{
				services.Log.Write(ProtocolLogLevel.Info, ProfileLocal ? "LOCAL-TIMING" : "DEATH-LATENCY", FormattableString.Invariant($"C{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1))} seq={BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))} checkpoints(ms) gate={gate:F1} before={before:F1} handled={handled:F1} total={totalMilliseconds:F1}"), connection.ConnectionId);
			}
		}
		void Mark(string stage)
		{
			double totalMilliseconds2 = Clock.GetElapsedTime(started).TotalMilliseconds;
			if (stage == "before")
			{
				before = totalMilliseconds2;
			}
			else if (stage == "handled")
			{
				handled = totalMilliseconds2;
			}
		}
	}

	private async Task<bool> DispatchCore(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct, Action<string>? trace = null)
	{
		if (connection.GmUsage == null)
		{
			connection.GmUsage = GmUsage;
		}
		connection.MainMissions ??= services.MainMissions;
		GameHeaderC2S value = GameHeaderC2S.Parse(frame.Span);
		if (value.Length == frame.Length) ObserveRequestSequence(connection, value.Sequence);
		connection.Seen.Add($"({value.Category},{value.OpCode})");
		bool found = _handlers.TryGetValue((value.Category, value.OpCode), out IGameMessageHandler handler);
		if (!found || handler is IObservationOnlyHandler)
		{
			// [P0-4] 观察器（BASEGAP / MAINMISSION 等只记录不回包）不得改变「未知帧」语义：
			// 先隔离执行观察逻辑，再原样走未知分支，不进入已实现 handler 的 Before/After 路径。
			if (handler is IObservationOnlyHandler observer)
			{
				try
				{
					await observer.HandleAsync(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
				catch (OperationCanceledException) when (ct.IsCancellationRequested)
				{
					throw;
				}
				catch (Exception ex)
				{
					services.Log.Write(ProtocolLogLevel.Warn, "OBSERVE-ISOLATED", $"{value} {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
				}
			}
			// [wiring 2026-10-27] 未知帧观测：COLLECT-RAW（收集箱 opcode 取证）与 TITLE-RAW（取出/动画取证）。
			// 只读 frame.Span、只写日志、不解析不回包；开关 DFO_COLLECT_RAW / DFO_TITLE_RAW，默认 1/0。
			Cn115TitleCollectWiring.ObserveUnknown(services.Log, connection, value.Category, value.OpCode, frame.Span);
			// [wiring 2026-10-27] 社交/公会族未知帧观测：SOCIAL-RAW（未声明号）与「<名称> op=<n> body=<len>」
			// （DFO_SOCIAL_OPS 里声明过的号）。同样只读、只记、不猜语义；开关 DFO_SOCIAL_RAW，默认 1。
			Cn115SocialFamilyRegistration.ObserveUnknown(services.Log, connection, value.Category, value.OpCode, frame.Span);
			services.Log.Write(ProtocolLogLevel.Info, "GAME", $"收到 {value}，尚无处理器，只记录", connection.ConnectionId);
			await ReconcileAsync(connection, frame, observationOnly: true, ct).ConfigureAwait(continueOnCapturedContext: false);
			return false;
		}
        if (Cn115DivineProtection.BlocksOutcome(connection,services,value.Category,value.OpCode,Clock))
        {
            services.Log.Write(ProtocolLogLevel.Info,"DIVINE-PROTECTION",$"C{value.OpCode} outcome suppressed during durable three-second protection",connection.ConnectionId);
            trace?.Invoke("handled");
            return true;
        }
		if (BeforeDispatch != null)
		{
			try
			{
				await BeforeDispatch(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (OperationCanceledException) when (ct.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex)
			{
				services.Log.Write(ProtocolLogLevel.Warn, "BEFORE-ISOLATED", $"{value} {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			}
		}
		trace?.Invoke("before");
		try
		{
			await handler.HandleAsync(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			services.Log.Write(ProtocolLogLevel.Warn, "HANDLER-ISOLATED", $"{value} len={frame.Length} {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			trace?.Invoke("handled");
			return false;
		}
		trace?.Invoke("handled");
		if (!OriginFastPath.SkipPostDispatch(value.Category, value.OpCode))
		{
			try
			{
				await ReconcileAsync(connection, frame, observationOnly: false, ct).ConfigureAwait(continueOnCapturedContext: false);
				if (connection.GmUsage != null)
				{
					await connection.GmUsage.NotifyAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
				}
			}
			catch (OperationCanceledException) when (ct.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex)
			{
				services.Log.Write(ProtocolLogLevel.Warn, "POST-ISOLATED", $"{value} {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			}
		}
		return true;
	}

	private async Task ReconcileAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, bool observationOnly, CancellationToken ct)
	{
		if (AfterDispatch == null)
		{
			return;
		}
		if (UnknownReconcileInterval <= TimeSpan.Zero)
		{
			await AfterDispatch(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
			return;
		}
		ReconcileObservation view = observations.GetOrCreateValue(connection);
		if (!observationOnly || !object.Equals(view.Identity, ObservationIdentity(connection)) || !(Clock.GetElapsedTime(view.CompletedAt) < UnknownReconcileInterval))
		{
			view.Identity = null;
			await AfterDispatch(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
			view.CompletedAt = Clock.GetTimestamp();
			view.Identity = ObservationIdentity(connection);
		}
	}
}
