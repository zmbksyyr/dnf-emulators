#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace DNF115CN.Server.Diagnostics;

public sealed class EconomyEventLog : IDisposable
{
	private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
	};

	public sealed record Entry(
		DateTimeOffset Timestamp,
		string EventType,
		long AccountId,
		long? CharacterId,
		string OperationKey,
		string Outcome,
		object? Before = null,
		object? After = null,
		string? Detail = null);

	private readonly Channel<string> _queue;
	private readonly string _directory;
	private readonly object _startGate = new object();
	private Task? _consumer;
	private long _written;
	private long _dropped;
	private int _disabled;

	public long WrittenCount => Interlocked.Read(ref _written);

	public long DroppedCount => Interlocked.Read(ref _dropped);

	public bool IsDisabled => Volatile.Read(ref _disabled) != 0;

	public EconomyEventLog(string directory, int capacity = 4096)
	{
		if (string.IsNullOrWhiteSpace(directory))
		{
			throw new ArgumentException("Economy event log directory must not be empty.", nameof(directory));
		}
		_directory = directory;
		_queue = Channel.CreateBounded<string>(new BoundedChannelOptions(Math.Max(1, capacity))
		{
			SingleReader = true,
			FullMode = BoundedChannelFullMode.Wait
		});
	}

	public bool Record(
		string eventType,
		long accountId,
		long? characterId,
		string operationKey,
		string outcome,
		object? before = null,
		object? after = null,
		string? detail = null)
	{
		return Record(new Entry(
			DateTimeOffset.Now,
			eventType,
			accountId,
			characterId,
			operationKey,
			outcome,
			before,
			after,
			detail));
	}

	public bool Record(Entry entry)
	{
		if (Volatile.Read(ref _disabled) != 0)
		{
			return false;
		}
		EnsureStarted();
		string line = JsonSerializer.Serialize(new
		{
			timestamp = entry.Timestamp,
			eventType = entry.EventType,
			accountId = entry.AccountId,
			characterId = entry.CharacterId,
			operationKey = entry.OperationKey,
			outcome = entry.Outcome,
			before = entry.Before,
			after = entry.After,
			detail = entry.Detail,
			droppedEvents = Interlocked.Read(ref _dropped)
		}, JsonOptions);
		if (!_queue.Writer.TryWrite(line))
		{
			Interlocked.Increment(ref _dropped);
			return false;
		}
		return true;
	}

	private void EnsureStarted()
	{
		if (_consumer != null)
		{
			return;
		}
		lock (_startGate)
		{
			if (_consumer == null && Volatile.Read(ref _disabled) == 0)
			{
				_consumer = Task.Run(DrainAsync);
			}
		}
	}

	private async Task DrainAsync()
	{
		StreamWriter? writer = null;
		string currentDay = string.Empty;
		try
		{
			Directory.CreateDirectory(_directory);
			while (await _queue.Reader.WaitToReadAsync().ConfigureAwait(false))
			{
				while (_queue.Reader.TryRead(out string? line))
				{
					string day = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
					if (writer == null || !string.Equals(currentDay, day, StringComparison.Ordinal))
					{
						writer?.Dispose();
						currentDay = day;
						string path = Path.Combine(_directory, "economy-events-" + day + ".jsonl");
						writer = new StreamWriter(path, append: true, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 65536);
					}
					writer.WriteLine(line);
					Interlocked.Increment(ref _written);
				}
				writer?.Flush();
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			Interlocked.Exchange(ref _disabled, 1);
		}
		finally
		{
			writer?.Dispose();
		}
	}

	public void Dispose()
	{
		Interlocked.Exchange(ref _disabled, 1);
		_queue.Writer.TryComplete();
		Task? consumer;
		lock (_startGate)
		{
			consumer = _consumer;
		}
		try
		{
			consumer?.Wait(TimeSpan.FromSeconds(3));
		}
		catch (AggregateException)
		{
		}
	}
}
