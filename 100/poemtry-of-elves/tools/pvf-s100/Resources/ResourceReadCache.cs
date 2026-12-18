using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Serve100.GameWorld.Resources;

internal sealed class ResourceReadCache<TKey, TValue> : IDisposable where TKey : notnull
{
	private sealed class Flight
	{
		public Lazy<TValue> Result;
	}

	private readonly object sync = new object();

	private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value, long Size)>> entries;

	private readonly Dictionary<TKey, Flight> flights;

	private readonly LinkedList<(TKey Key, TValue Value, long Size)> lru = new LinkedList<(TKey, TValue, long)>();

	private readonly long budget;

	private readonly long maximumItem;

	private readonly int maximumEntries;

	private readonly int maximumLoads;

	private readonly Func<TValue, long> measure;

	private long retained;

	private long loads;

	private long hits;

	private int waiting;

	private bool closed;

	public ResourceReadCacheInfo Info
	{
		get
		{
			lock (sync)
			{
				return new ResourceReadCacheInfo(loads, hits, entries.Count, retained, flights.Count, waiting, closed);
			}
		}
	}

	public ResourceReadCache(long budget, int maximumEntries, int maximumLoads, Func<TValue, long> measure, long? maximumItem = null, IEqualityComparer<TKey>? comparer = null)
	{
		if (budget < 0 || maximumEntries < 1 || maximumLoads < 1 || maximumItem < 0)
		{
			throw new ArgumentOutOfRangeException("budget");
		}
		this.budget = budget;
		this.maximumEntries = maximumEntries;
		this.maximumLoads = maximumLoads;
		this.measure = measure;
		this.maximumItem = Math.Min(budget, maximumItem ?? budget);
		entries = new Dictionary<TKey, LinkedListNode<(TKey, TValue, long)>>(comparer);
		flights = new Dictionary<TKey, Flight>(comparer);
	}

	public TValue Get(TKey key, Func<TValue> load)
	{
		Flight flight;
		lock (sync)
		{
			while (true)
			{
				ObjectDisposedException.ThrowIf(closed, this);
				if (entries.TryGetValue(key, out LinkedListNode<(TKey, TValue, long)> value))
				{
					lru.Remove(value);
					lru.AddLast(value);
					hits++;
					return value.Value.Item2;
				}
				if (flights.TryGetValue(key, out flight))
				{
					hits++;
					break;
				}
				if (flights.Count < maximumLoads)
				{
					flight = new Flight();
					flight.Result = new Lazy<TValue>(() => Load(key, flight, load), LazyThreadSafetyMode.ExecutionAndPublication);
					flights.Add(key, flight);
					break;
				}
				waiting++;
				try
				{
					Monitor.Wait(sync);
				}
				finally
				{
					waiting--;
				}
			}
		}
		return flight.Result.Value;
	}

	private TValue Load(TKey key, Flight flight, Func<TValue> load)
	{
		try
		{
			lock (sync)
			{
				ObjectDisposedException.ThrowIf(closed, this);
				loads++;
			}
			TValue val = load();
			long num = measure(val);
			if (num < 0)
			{
				throw new InvalidDataException("资源缓存大小不能为负数。");
			}
			lock (sync)
			{
				if (!closed && budget > 0 && num <= maximumItem)
				{
					while (num > budget - retained || entries.Count >= maximumEntries)
					{
						LinkedListNode<(TKey, TValue, long)> first = lru.First;
						retained -= first.Value.Item3;
						entries.Remove(first.Value.Item1);
						lru.RemoveFirst();
					}
					entries.Add(key, lru.AddLast((key, val, num)));
					retained += num;
				}
			}
			return val;
		}
		finally
		{
			lock (sync)
			{
				if (flights.TryGetValue(key, out Flight value) && value == flight)
				{
					flights.Remove(key);
				}
				Monitor.PulseAll(sync);
			}
		}
	}

	public void Dispose()
	{
		lock (sync)
		{
			closed = true;
			Monitor.PulseAll(sync);
			while (flights.Count != 0)
			{
				Monitor.Wait(sync);
			}
			entries.Clear();
			lru.Clear();
			retained = 0L;
		}
	}
}
