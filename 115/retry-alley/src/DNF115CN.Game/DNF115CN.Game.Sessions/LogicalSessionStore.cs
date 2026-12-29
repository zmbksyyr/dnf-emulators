using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Game.Sessions;

public sealed class LogicalSessionStore(TimeSpan idleLifetime)
{
	private readonly ConcurrentDictionary<string, LogicalSession> _sessions = new ConcurrentDictionary<string, LogicalSession>(StringComparer.Ordinal);

	public int Count => _sessions.Count;

	public LogicalSessionStore()
		: this(TimeSpan.FromMinutes(10L))
	{
	}

	public LogicalSession CreateConnectionSession()
	{
		return GetOrCreate("cn115-game:" + Guid.NewGuid().ToString("N"));
	}

	public static string KeyForRemote(string? remoteAddress)
	{
		if (!string.IsNullOrWhiteSpace(remoteAddress))
		{
			return remoteAddress;
		}
		return "unknown";
	}

	public LogicalSession GetOrCreate(string key)
	{
		LogicalSession orAdd = _sessions.GetOrAdd(key, (string k) => new LogicalSession(k));
		orAdd.Touch();
		return orAdd;
	}

	public LogicalSession? Find(string key)
	{
		if (!_sessions.TryGetValue(key, out LogicalSession value))
		{
			return null;
		}
		return value;
	}

	public IReadOnlyList<LogicalSession> All()
	{
		return _sessions.Values.ToArray();
	}

	public int Collect(DateTimeOffset now)
	{
		int num = 0;
		foreach (LogicalSession value2 in _sessions.Values)
		{
			if (value2.AttachedConnections <= 0 && !(now - value2.LastSeenAt < idleLifetime) && _sessions.TryRemove(value2.Key, out LogicalSession _))
			{
				num++;
			}
		}
		return num;
	}
}
