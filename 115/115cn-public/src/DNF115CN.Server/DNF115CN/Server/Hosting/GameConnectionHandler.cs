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

public sealed class GameConnectionHandler(ServerLog log, GameDispatcher dispatcher, LogicalSessionStore sessions, bool dumpRawReads, bool authenticatePerConnection = false, Func<IPEndPoint, IPEndPoint, GmNativeRuntime.PotionDisplayMonitor.Binding>? potionDisplay = null) : IConnectionHandler
{
	public ListenerRole Role => ListenerRole.Game;

	public async Task OnConnectedAsync(Connection connection, SocketFrameWriter writer, CancellationToken ct)
	{
		LogicalSession logicalSession = sessions.Attach(authenticatePerConnection ? null : LogicalSessionStore.KeyForRemote(connection.RemoteAddress));
		GameConnectionState gameConnectionState = new GameConnectionState(connection.Id, connection.LocalPort, writer, logicalSession)
		{
			PeerAddress = (connection.Remote as IPEndPoint)?.Address.MapToIPv6(),
			LocalPeer = (connection.Remote is IPEndPoint iPEndPoint && IPAddress.IsLoopback(iPEndPoint.Address.IsIPv4MappedToIPv6 ? iPEndPoint.Address.MapToIPv4() : iPEndPoint.Address)),
			CloseTransport = () =>
			{
				connection.CloseRequested = true;
				try
				{
					connection.Socket.Shutdown(SocketShutdown.Both);
				}
				catch (Exception ex) when ((ex is SocketException || ex is ObjectDisposedException) ? true : false)
				{
				}
			}
		};
		if (connection.Remote is IPEndPoint arg && connection.Socket.LocalEndPoint is IPEndPoint arg2 && potionDisplay != null)
		{
			GmNativeRuntime.PotionDisplayMonitor.Binding binding = potionDisplay(arg, arg2);
			gameConnectionState.GmPotionDisplayReady = binding.Read;
			gameConnectionState.GmPotionDisplayRelease = binding.Release;
		}
		connection.State = gameConnectionState;
		await dispatcher.SendFirstPacketAsync(gameConnectionState, ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	public async Task OnDataAsync(Connection connection, ReadOnlyMemory<byte> data, SocketFrameWriter writer, CancellationToken ct)
	{
		long latencyReadStarted = System.Diagnostics.Stopwatch.GetTimestamp();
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
            var latencyHeader = GameHeaderC2S.Parse(item);
            using var latency = log.Latency.Begin(connection.Id, connection.LocalPort, latencyHeader.Category,
                latencyHeader.OpCode, latencyHeader.Sequence, latencyReadStarted);
            try
            {
                log.Dump(connection.Id, "C2S", "game", $"frame {latencyHeader}", item);
                await dispatcher.DispatchAsync(state, item, ct).ConfigureAwait(continueOnCapturedContext: false);
            }
            catch (Exception error) { latency?.Failed(error); throw; }
		}
	}

	public async Task OnDisconnectedAsync(Connection connection)
	{
		object state = connection.State;
		if (!(state is GameConnectionState state2))
		{
			return;
		}
		state2.CancelPendingOperations();
		byte[] array = state2.Splitter.TakePending();
		if (array.Length != 0)
		{
			log.Dump(connection.Id, "C2S", "game", "pending-at-close", array);
		}
		string seen = string.Join(", ", state2.Seen);
		if (state2.SeenOmitted > 0)
		{
			seen += $", ... (+{state2.SeenOmitted} more)";
		}
		log.Write(LogLevel.Info, "GAME", $"连接结束 seen=[{seen}] packets={state2.SeenTotal} {state2.Session}", connection.Id);
		try
		{
			await dispatcher.DisconnectAsync(state2).ConfigureAwait(continueOnCapturedContext: false);
		}
		finally
		{
			state2.GmPotionDisplayRelease?.Invoke();
			state2.GmPotionDisplayRelease = null;
			state2.Session.Detach();
			sessions.RemoveIfDetached(state2.Session);
		}
	}
}
