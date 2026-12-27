using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Server.Diagnostics;

namespace DNF115CN.Server.Hosting;

public sealed class TcpListenerHost(IPAddress bind, ServerLog log) : IAsyncDisposable
{
	private const int ReceiveBufferSize = 16384;

	private readonly List<TcpListener> _listeners = new List<TcpListener>();

	private readonly List<Task> _loops = new List<Task>();

	private readonly ConcurrentDictionary<long, Task> _handlers = new ConcurrentDictionary<long, Task>();

	private readonly CancellationTokenSource _stopping = new CancellationTokenSource();

	private long _nextHandlerKey;

	private long _nextConnectionId;

	private int _active;

	public int ActiveConnections => Volatile.Read(in _active);

	public void Start(IReadOnlyList<ListenerDefinition> definitions)
	{
		List<(TcpListener, ListenerDefinition)> list = new List<(TcpListener, ListenerDefinition)>();
		try
		{
			foreach (ListenerDefinition definition2 in definitions)
			{
				IPAddress iPAddress = definition2.BindAddress ?? bind;
				TcpListener tcpListener = new TcpListener(iPAddress, definition2.Port);
				tcpListener.Start();
				list.Add((tcpListener, definition2));
				log.Write(LogLevel.Info, "LISTEN", $"{definition2.Handler.Role.ToString().ToLowerInvariant()} 监听 {iPAddress}:{definition2.Port}");
			}
		}
		catch (SocketException ex)
		{
			foreach (var item2 in list)
			{
				TcpListener item = item2.Item1;
				item.Stop();
			}
			throw new IOException($"绑定 {bind} 失败：{ex.Message}（端口被占用？）", ex);
		}
		foreach (var (tcpListener2, definition) in list)
		{
			_listeners.Add(tcpListener2);
			_loops.Add(AcceptLoopAsync(tcpListener2, definition, _stopping.Token));
		}
	}

	public Task RunAsync()
	{
		return Task.WhenAll(_loops);
	}

	private async Task AcceptLoopAsync(TcpListener listener, ListenerDefinition definition, CancellationToken ct)
	{
		while (!ct.IsCancellationRequested)
		{
			Socket socket;
			try
			{
				socket = await listener.AcceptSocketAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (OperationCanceledException)
			{
				break;
			}
			catch (ObjectDisposedException)
			{
				break;
			}
			catch (SocketException ex3)
			{
				log.Write(LogLevel.Warn, "ACCEPT", $"端口 {definition.Port} accept 失败：{ex3.SocketErrorCode}");
				continue;
			}
			long key = Interlocked.Increment(ref _nextHandlerKey);
			Task task = HandleAsync(socket, definition, ct);
			_handlers[key] = task;
			_ = task.ContinueWith((Task _) => _handlers.TryRemove(key, out Task _), TaskScheduler.Default);
		}
	}

	private async Task HandleAsync(Socket socket, ListenerDefinition definition, CancellationToken ct)
	{
		long id = Interlocked.Increment(ref _nextConnectionId);
		Interlocked.Increment(ref _active);
		EndPoint endPoint = null;
		try
		{
			endPoint = socket.RemoteEndPoint;
		}
		catch (SocketException)
		{
		}
		Connection connection = new Connection
		{
			Id = id,
			Role = definition.Handler.Role,
			LocalPort = definition.Port,
			Remote = endPoint,
			Socket = socket
		};
		log.Write(LogLevel.Info, "CONNECT", $"{connection.Protocol}:{definition.Port} 来自 {endPoint}", id);
		SocketFrameWriter writer = new SocketFrameWriter(connection, log, definition.WriteGap);
		try
		{
			_ = 2;
			try
			{
				socket.NoDelay = true;
				await definition.Handler.OnConnectedAsync(connection, writer, ct).ConfigureAwait(continueOnCapturedContext: false);
				byte[] buffer = new byte[16384];
				while (!ct.IsCancellationRequested && !connection.CloseRequested)
				{
					using (CancellationTokenSource idle = CancellationTokenSource.CreateLinkedTokenSource(ct))
					{
						idle.CancelAfter(definition.IdleTimeout);
						int num;
						try
						{
							num = await socket.ReceiveAsync(buffer, SocketFlags.None, idle.Token).ConfigureAwait(continueOnCapturedContext: false);
						}
						catch (OperationCanceledException) when (!ct.IsCancellationRequested)
						{
							log.Write(LogLevel.Info, "DISCONNECT", $"空闲 {definition.IdleTimeout.TotalSeconds:F0}s 无数据，服务端关闭", id);
							goto end_IL_0210;
						}
						if (num == 0)
						{
							log.Write(LogLevel.Info, "DISCONNECT", "对端关闭连接", id);
							break;
						}
						log.Capture?.Record(connection.Id, connection.Protocol, "C2S", connection.BytesReceived, socket.LocalEndPoint?.ToString() ?? "", connection.Remote?.ToString() ?? "", buffer.AsSpan(0, num));
						connection.BytesReceived += num;
						connection.Reads++;
						await definition.Handler.OnDataAsync(connection, buffer.AsMemory(0, num), writer, ct).ConfigureAwait(continueOnCapturedContext: false);
						continue;
						end_IL_0210:;
					}
					break;
				}
			}
			catch (OperationCanceledException)
			{
				log.Write(LogLevel.Info, "DISCONNECT", "服务端停止", id);
			}
			catch (SocketException ex4)
			{
				log.Write(LogLevel.Info, "DISCONNECT", $"socket 错误 {ex4.SocketErrorCode}", id);
			}
			catch (IOException ex5)
			{
				log.Write(LogLevel.Info, "DISCONNECT", "io 错误：" + ex5.Message, id);
			}
			catch (Exception ex6)
			{
				log.Write(LogLevel.Error, "HANDLER", $"未处理异常 {ex6.GetType().Name}: {ex6.Message}\n{ex6}", id);
			}
		}
		finally
		{
			try
			{
				await definition.Handler.OnDisconnectedAsync(connection).ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (Exception ex7)
			{
				log.Write(LogLevel.Warn, "HANDLER", "断开钩子异常：" + ex7.Message, id);
			}
			TimeSpan timeSpan = DateTimeOffset.Now - connection.AcceptedAt;
			log.Write(LogLevel.Info, "DISCONNECT", $"持续 {timeSpan.TotalSeconds:F1}s rx={connection.BytesReceived}B tx={connection.BytesSent}B reads={connection.Reads}", id);
			try
			{
				socket.Shutdown(SocketShutdown.Both);
			}
			catch (SocketException)
			{
			}
			socket.Dispose();
			Interlocked.Decrement(ref _active);
		}
	}

	public async ValueTask DisposeAsync()
	{
		await _stopping.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
		foreach (TcpListener listener in _listeners)
		{
			listener.Stop();
		}
		try
		{
			await Task.WhenAll(_loops).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (OperationCanceledException)
		{
		}
		try
		{
			await Task.WhenAll(_handlers.Values).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (OperationCanceledException)
		{
		}
		_stopping.Dispose();
	}
}
