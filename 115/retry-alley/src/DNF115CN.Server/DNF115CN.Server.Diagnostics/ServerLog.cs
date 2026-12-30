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

	private readonly Timer _flush;
	private bool _dirty;
	private bool _disposed;
	private StreamWriter? _main;

	private void FlushPending(object? _)
	{
		using (_gate.EnterScope())
		{
			if (_disposed || !_dirty) return;
			try
			{
				_main?.Flush();
				_packets?.Flush();
				_dirty = false;
			}
			catch (IOException error) { Console.Error.WriteLine(error.Message); }
		}
	}

	private StreamWriter? _packets;

	private string _day = string.Empty;

	public WireCapture? Capture { get; }

	public ConcurrentQueue<string> Recent { get; } = new ConcurrentQueue<string>();

	public ServerLog(string directory, int dumpMaxBytes, bool captureWire = false, string clientProfile = "unspecified")
	{
		_directory = directory;
		_dumpMaxBytes = dumpMaxBytes;
		Directory.CreateDirectory(directory);
		if (captureWire)
		{
			Capture = new WireCapture(directory, clientProfile);
		}
		_flush = new Timer(FlushPending, null, 100, 100);
	}

	public void Write(LogLevel level, string tag, string message, long? connectionId = null)
	{
		string text = $"[{DateTime.Now:HH:mm:ss.fff}] {level.ToString().ToUpperInvariant(),-5} {tag,-14} {((!connectionId.HasValue) ? "" : $"c{connectionId} ")}{message}";
		using (_gate.EnterScope())
		{
			if (_disposed) return;
			EnsureWriters();
			// Keep per-frame detail in the log without synchronously painting each packet.
			if (tag != "PACKET" || level is LogLevel.Warn or LogLevel.Error) Console.WriteLine(text);
			_main!.WriteLine(text);
			_dirty = true;
			if (level is LogLevel.Error or LogLevel.Warn) _main.Flush();
		}
		Recent.Enqueue(text);
		string result;
		while (Recent.Count > 200 && Recent.TryDequeue(out result))
		{
		}
	}

	public void Dump(long connectionId, string direction, string protocol, string description, ReadOnlySpan<byte> data)
	{
		string message = $"{direction} {protocol} {description} {data.Length}B hex={Hex.Of((data.Length <= 48) ? data : data.Slice(0, 48))}{((data.Length > 48) ? "..." : "")}";
		Write(LogLevel.Info, "PACKET", message, connectionId);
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
			if (_disposed) return;
			EnsureWriters();
			_packets!.WriteLine(stringBuilder2.ToString());
			_dirty = true;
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
		_flush.Dispose();
		using (_gate.EnterScope())
		{
			if (_disposed) return;
			_disposed = true;
			_main?.Dispose();
			_packets?.Dispose();
			Capture?.Dispose();
		}
	}
}
