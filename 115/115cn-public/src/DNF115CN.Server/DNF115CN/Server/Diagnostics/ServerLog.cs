using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Protocol;

namespace DNF115CN.Server.Diagnostics;

public sealed class ServerLog : IProtocolLog, IDisposable
{
	private readonly string _directory;

	private readonly Lock _gate = new Lock();

	private readonly int _dumpMaxBytes;

	private readonly bool _logPackets;

	private StreamWriter? _main;

	private StreamWriter? _packets;

	private string _day = string.Empty;

	private long _lastFlushTimestamp;

	public WireCapture? Capture { get; }

	public RequestLatency Latency { get; }

	public ConcurrentQueue<string> Recent { get; } = new ConcurrentQueue<string>();

	public ServerLog(string directory, int dumpMaxBytes, bool captureWire = false, string clientProfile = "unspecified", bool logPackets = false)
	{
		_directory = directory;
		Latency = new RequestLatency(directory);
		_dumpMaxBytes = dumpMaxBytes;
		_logPackets = logPackets;
		Directory.CreateDirectory(directory);
		if (captureWire)
		{
			Capture = new WireCapture(directory, clientProfile);
		}
	}

	public void Write(LogLevel level, string tag, string message, long? connectionId = null)
	{
		using var latencyWrite = RequestLatency.Measure(RequestLatency.Cost.Log);
		string text = $"[{DateTime.Now:HH:mm:ss.fff}] {level.ToString().ToUpperInvariant(),-5} {tag,-14} {((!connectionId.HasValue) ? "" : $"c{connectionId} ")}{message}";
		using (_gate.EnterScope())
		{
			EnsureWriters();
			if (!Console.IsOutputRedirected)
			{
				Console.ForegroundColor = level switch
				{
					LogLevel.Error => ConsoleColor.Red, 
					LogLevel.Warn => ConsoleColor.Yellow, 
					LogLevel.Debug => ConsoleColor.DarkGray, 
					_ => ConsoleColor.Gray, 
				};
				Console.WriteLine(text);
				Console.ResetColor();
			}
			else if (level >= LogLevel.Info)
			{
				Console.WriteLine(text);
			}
			_main!.WriteLine(text);
			long now = System.Diagnostics.Stopwatch.GetTimestamp();
			if (level >= LogLevel.Warn || System.Diagnostics.Stopwatch.GetElapsedTime(_lastFlushTimestamp, now).TotalMilliseconds >= 250.0)
			{
				_main.Flush();
				_lastFlushTimestamp = now;
			}
		}
		Recent.Enqueue(text);
		string result;
		while (Recent.Count > 200 && Recent.TryDequeue(out result))
		{
		}
	}

	public void Dump(long connectionId, string direction, string protocol, string description, ReadOnlySpan<byte> data)
	{
		if (!_logPackets)
		{
			return;
		}
		string message = $"{direction} {protocol} {description} {data.Length}B hex={Hex.Of((data.Length <= 48) ? data : data.Slice(0, 48))}{((data.Length > 48) ? "..." : "")}";
		Write(LogLevel.Info, "PACKET", message, connectionId);
		using var latencyDump = RequestLatency.Measure(RequestLatency.Cost.Log);
		StringBuilder stringBuilder = new StringBuilder();
		StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(9, 6, stringBuilder);
		handler.AppendLiteral("[");
		handler.AppendFormatted(DateTime.Now, "HH:mm:ss.fff");
		handler.AppendLiteral("] c");
		handler.AppendFormatted(connectionId);
		handler.AppendLiteral(" ");
		handler.AppendFormatted(direction);
		handler.AppendLiteral(" ");
		handler.AppendFormatted(protocol);
		handler.AppendLiteral(" ");
		handler.AppendFormatted(description);
		handler.AppendLiteral(" ");
		handler.AppendFormatted(data.Length);
		handler.AppendLiteral("B");
		StringBuilder stringBuilder2 = stringBuilder.AppendLine(ref handler).Append(Hex.Dump(data, _dumpMaxBytes));
		using (_gate.EnterScope())
		{
			EnsureWriters();
			_packets!.WriteLine(stringBuilder2.ToString());
			long now = System.Diagnostics.Stopwatch.GetTimestamp();
			if (System.Diagnostics.Stopwatch.GetElapsedTime(_lastFlushTimestamp, now).TotalMilliseconds >= 250.0)
			{
				_packets.Flush();
				_lastFlushTimestamp = now;
			}
		}
	}

	private void EnsureWriters()
	{
		string text = DateTime.Now.ToString("yyyyMMdd");
		if (!(text == _day) || _main == null)
		{
			_main?.Dispose();
			_packets?.Dispose();
			_day = text;
			_main = new StreamWriter(Path.Combine(_directory, "server-" + text + ".log"), append: true, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			_packets = new StreamWriter(Path.Combine(_directory, "packets-" + text + ".log"), append: true, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
		}
	}

	public void Write(ProtocolLogLevel level, string tag, string message, long? connectionId = null)
	{
		Write(level switch
		{
			ProtocolLogLevel.Debug => LogLevel.Debug, 
			ProtocolLogLevel.Warn => LogLevel.Warn, 
			ProtocolLogLevel.Error => LogLevel.Error, 
			_ => LogLevel.Info, 
		}, tag, message, connectionId);
	}

	public void Dispose()
	{
		Latency.Dispose();
		using (_gate.EnterScope())
		{
			_main?.Dispose();
			_packets?.Dispose();
			Capture?.Dispose();
		}
	}
}
