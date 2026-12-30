using System;
using System.Collections.Concurrent;

namespace DNF115CN.Game.Protocol;

























public static class Cn115PracticeRuns
{
	/// <summary>一局练习入场的登记项。</summary>
	public readonly record struct Entry(uint Dungeon, ushort Quest, byte Marker, int Offset, DateTimeOffset BoundAt);

	/// <summary>登记上限，避免无结算的旧局无限堆积。</summary>
	public const int Capacity = 4096;

	private static readonly ConcurrentDictionary<string, Entry> runs = new ConcurrentDictionary<string, Entry>(StringComparer.Ordinal);

	/// <summary>True when this run was entered as a practice (练习) run.</summary>
	public static bool IsPractice(string? runId)
	{
		return !string.IsNullOrEmpty(runId) && runs.ContainsKey(runId);
	}

	public static bool TryGet(string? runId, out Entry entry)
	{
		if (!string.IsNullOrEmpty(runId))
		{
			return runs.TryGetValue(runId, out entry);
		}
		entry = default(Entry);
		return false;
	}

	/// <summary>Bind the practice marker to the run that the entry produced.</summary>
	public static bool Bind(string? runId, uint dungeon, ushort quest, byte marker, int offset)
	{
		if (string.IsNullOrEmpty(runId) || marker == 0)
		{
			return false;
		}
		if (runs.Count >= Capacity && !runs.ContainsKey(runId))
		{
			Trim();
		}
		runs[runId] = new Entry(dungeon, quest, marker, offset, DateTimeOffset.UtcNow);
		return true;
	}

	/// <summary>Drop the registration once the run has settled or been abandoned.</summary>
	public static void Release(string? runId)
	{
		if (!string.IsNullOrEmpty(runId))
		{
			runs.TryRemove(runId, out Entry _);
		}
	}

	/// <summary>
	/// 练习局结算策略：不写通关奖励、不写成绩。三个分支都放在这里，供结算点逐条引用，
	/// 这样"练习局到底跳过了什么"只有一处可读。
	/// </summary>
	public static bool SuppressClearReward => true;

	/// <summary>成绩 = 通关记录/排行/progress 写入（passes.RecordDungeonAsync、specEvents "clear dungeon"）。</summary>
	public static bool SuppressRecord => true;

	/// <summary>翻牌与结算金币属于通关奖励的一部分。</summary>
	public static bool SuppressCards => true;

	/// <summary>经验属于通关奖励的一部分；练习局不写经验、不升级。</summary>
	public static bool SuppressExperience => true;

	private static void Trim()
	{
		DateTimeOffset cutoff = DateTimeOffset.UtcNow.AddHours(-1.0);
		foreach (System.Collections.Generic.KeyValuePair<string, Entry> run in runs)
		{
			if (run.Value.BoundAt < cutoff)
			{
				runs.TryRemove(run.Key, out Entry _);
			}
		}
	}
}
