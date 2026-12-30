using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Framing;
using DNF115CN.Server.Diagnostics;

namespace DNF115CN.Server.Hosting;

public sealed class GameConnectionHandler(ServerLog log, GameDispatcher dispatcher, LogicalSessionStore sessions, bool dumpRawReads, bool authenticatePerConnection = false, Func<IPEndPoint, IPEndPoint, Func<bool>>? potionDisplay = null, Func<IPEndPoint, IPEndPoint, Func<DNF115CN.Persistence.Model.LoginSessionRecord?>>? nativeLogin = null) : IConnectionHandler
{
	public ListenerRole Role => ListenerRole.Game;

	public async Task OnConnectedAsync(Connection connection, SocketFrameWriter writer, CancellationToken ct)
	{
		LogicalSession logicalSession = (authenticatePerConnection ? sessions.CreateConnectionSession() : sessions.GetOrCreate(LogicalSessionStore.KeyForRemote(connection.RemoteAddress)));
		logicalSession.Attach();
		GameConnectionState gameConnectionState = new GameConnectionState(connection.Id, connection.LocalPort, writer, logicalSession)
		{
			NativeLogin = nativeLogin == null ? null : (connection.Remote is IPEndPoint peer && connection.Socket.LocalEndPoint is IPEndPoint local ? nativeLogin(peer, local) : (() => null)),
			LocalPeer = (connection.Remote is IPEndPoint iPEndPoint && IPAddress.IsLoopback(iPEndPoint.Address.IsIPv4MappedToIPv6 ? iPEndPoint.Address.MapToIPv4() : iPEndPoint.Address)),
			CloseTransport = delegate
			{
				connection.CloseRequested = true;
				try
				{
					connection.Socket.Shutdown(SocketShutdown.Both);
				}
				catch (Exception ex) when (((ex is SocketException || ex is ObjectDisposedException) ? 1 : 0) != 0)
				{
				}
			}
		};
		if (connection.Remote is IPEndPoint arg && connection.Socket.LocalEndPoint is IPEndPoint arg2)
		{
			gameConnectionState.GmPotionDisplayReady = potionDisplay?.Invoke(arg, arg2);
		}
		connection.State = gameConnectionState;
		await dispatcher.SendFirstPacketAsync(gameConnectionState, ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	public async Task OnDataAsync(Connection connection, ReadOnlyMemory<byte> data, SocketFrameWriter writer, CancellationToken ct)
	{
		GameConnectionState state = (GameConnectionState)connection.State;
		if (dumpRawReads || state.StreamBroken)
		{
			log.Dump(connection.Id, "C2S", "game", "raw-read", data.Span);
		}
		if (state.StreamBroken)
		{
			return;
		}
		IReadOnlyList<byte[]> readOnlyList;
		try
		{
			readOnlyList = state.Splitter.Feed(data.Span);
		}
		catch (FrameDecodeException ex)
		{
			state.StreamBroken = true;
			log.Write(LogLevel.Warn, "GAME", "按 13 字节头分帧失败：" + ex.Message + "；此后只转储原始字节", connection.Id);
			log.Dump(connection.Id, "C2S", "game", "undecodable", ex.Raw);
			return;
		}
		foreach (byte[] item in readOnlyList)
		{
			log.Dump(connection.Id, "C2S", "game", $"frame {GameHeaderC2S.Parse(item)}", item);
			await dispatcher.DispatchAsync(state, item, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	public async Task OnDisconnectedAsync(Connection connection)
	{
		object state = connection.State;
		if (!(state is GameConnectionState state2))
		{
			return;
		}
		// Dispatcher publishes cancellation before gate-protected cleanup. Complete synchronous durable Commit uses both participant lifetime monitors.
		byte[] array = state2.Splitter.TakePending();
		if (array.Length != 0)
		{
			log.Dump(connection.Id, "C2S", "game", "pending-at-close", array);
		}
		log.Write(LogLevel.Info, "GAME", $"连接结束 seen=[{string.Join(", ", state2.Seen)}] {state2.Session}", connection.Id);
		try
		{
			await dispatcher.DisconnectAsync(state2).ConfigureAwait(continueOnCapturedContext: false);
		}
		finally
		{
			state2.Session.Detach();
		}
	}
}
