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
	private sealed class ReconcileObservation
	{
		public long CompletedAt;

		public object? Identity;
	}

	private readonly Dictionary<(byte Category, ushort OpCode), IGameMessageHandler> _handlers = handlers.ToDictionary((IGameMessageHandler h) => (Category: h.Category, OpCode: h.OpCode));

	private readonly ConditionalWeakTable<GameConnectionState, ReconcileObservation> observations = new ConditionalWeakTable<GameConnectionState, ReconcileObservation>();

	public SemaphoreSlim? OperationGate { get; set; }

	public Func<IDisposable>? OpenRequestCache { get; set; }

	public Action<string, string?>? RequestTiming { get; set; }

	public Cn115GmDungeonUsage? GmUsage { get; set; }

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public TimeSpan UnknownReconcileInterval { get; set; }

	public IReadOnlyCollection<(byte Category, ushort OpCode)> RegisteredOpCodes => _handlers.Keys;

	public Func<GameConnectionState, ReadOnlyMemory<byte>, CancellationToken, Task>? BeforeDispatch { get; set; }

	public Func<GameConnectionState, ReadOnlyMemory<byte>, CancellationToken, Task>? AfterDispatch { get; set; }

	public Func<GameConnectionState, Task>? AfterDisconnect { get; set; }

	private static object ObservationIdentity(GameConnectionState c)
	{
		return (c.Session.AccountId, c.Session.SelectedCharacterId, c.Session.State, c.Cn115ServerNo, c.Cn115ChannelNo, (c.QuestTownId, c.QuestTownArea, c.QuestAdventure, c.SceneEntrySent, c.TutorialReturnSent, c.QuestDungeonMenu, c.Disconnected.IsCancellationRequested));
	}

	public async Task DisconnectAsync(GameConnectionState connection)
	{
		if (AfterDisconnect == null)
		{
			return;
		}
		if (OperationGate != null)
		{
			await OperationGate.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
			try
			{
				await AfterDisconnect(connection).ConfigureAwait(continueOnCapturedContext: false);
				return;
			}
			finally
			{
				OperationGate.Release();
			}
		}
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
			checked
			{
				connection.Cn115ServerNo = (byte)(services.SpecialChannelIdentity?.Resolve(tuple.Value.Item1.ServerId, connection.LocalPort) ?? tuple.Value.Item1.ServerId);
				connection.Cn115ChannelNo = (byte)tuple.Value.Item2.ChannelNo;
			}
			byte[] array4 = ChannelInfoCn115.BuildPlaintext(array3, services.Options.AdvertiseHost, connection.Cn115ServerNo, connection.Cn115ChannelNo, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), services.Options.Cn115Field5, (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue), services.Options.Cn115UdpPort1, services.Options.Cn115UdpPort2);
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

	public async Task<bool> DispatchAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length >= 13 && frame.Span[0] == 1 && frame.Span[1] == 39 && frame.Span[2] == 0)
		{
			return await DispatchDeathAsync(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		if (OperationGate == null)
		{
			return await DispatchCore(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		RequestTiming?.Invoke("gate", null);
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

	private async Task<bool> DispatchDeathAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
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
				RequestTiming?.Invoke("gate", null);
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
			if (totalMilliseconds >= 250.0)
			{
				services.Log.Write(ProtocolLogLevel.Info, "DEATH-LATENCY", FormattableString.Invariant($"C39 seq={BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))} checkpoints(ms) gate={gate:F1} before={before:F1} handled={handled:F1} total={totalMilliseconds:F1}"), connection.ConnectionId);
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
		RequestTiming?.Invoke("prepare", null);
		if (connection.GmUsage == null)
		{
			connection.GmUsage = GmUsage;
		}
		GameHeaderC2S value = GameHeaderC2S.Parse(frame.Span);
		connection.Seen.Add($"({value.Category},{value.OpCode})");
		if (!_handlers.TryGetValue((value.Category, value.OpCode), out IGameMessageHandler handler))
		{
			services.Log.Write(ProtocolLogLevel.Info, "GAME", $"收到 {value}，尚无处理器，只记录", connection.ConnectionId);
			await ReconcileAsync(connection, frame, observationOnly: true, ct).ConfigureAwait(continueOnCapturedContext: false);
			return false;
		}
		// The idle connection keeps SQLite's shared page cache alive without holding a transaction.
		bool useRequestCache = handler is Handlers.Cn115QuestAdventureHandler
			|| (handler is Handlers.Cn115MoveItemHandler && frame.Length == 45)
			|| (handler is Handlers.Cn110ItemSpaceSyncHandler && frame.Length is 21 or 29);
		using var cache = useRequestCache && connection.Session.State == DNF115CN.Game.Sessions.SessionState.CharacterSelected
			? OpenRequestCache?.Invoke() : null;
		if (BeforeDispatch != null)
		{
			await BeforeDispatch(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		trace?.Invoke("before");
		RequestTiming?.Invoke("handler", handler.GetType().Name);
		await handler.HandleAsync(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
		RequestTiming?.Invoke("reconcile", null);
		trace?.Invoke("handled");
		try
		{
			await ReconcileAsync(connection, frame, observationOnly: false, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (ArgumentException ex) when (value.Category == 1 && value.OpCode == 2089 &&
			string.Equals(ex.Message, "Invalid special dungeon request", StringComparison.Ordinal))
		{
			// C2089 validation already rejected the request. A derived reconcile module can inspect
			// the same incomplete identity; that must not turn a normal rejection into a disconnect.
			services.Log.Write(ProtocolLogLevel.Warn, "RAID",
				"C2089 post-rejection reconcile skipped: " + ex, connection.ConnectionId);
		}
		if (connection.GmUsage != null)
		{
			await connection.GmUsage.NotifyAsync(connection, ct).ConfigureAwait(continueOnCapturedContext: false);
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
