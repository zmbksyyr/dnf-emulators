using System.Collections.Immutable;

namespace Serve100.Infrastructure.Resources;

public interface ILocalAradConquestCatalog
{
	ImmutableArray<LocalAradConquestZone> Zones { get; }

	ImmutableDictionary<int, int> EntranceLimits { get; }

	/// <summary>
	/// 讨伐休息（冷却）阶梯，单位秒，对应 PVF `[conquest rest]` 的 5 行；
	/// 解析不到时回退 1200/1800/2400/3000/3600。索引 = 已连战次数 - 1。
	/// </summary>
	ImmutableArray<int> ConquestWait { get; }

	/// <summary>
	/// 讨伐地牢 → 分组（周次数行）id 的映射，来自 PVF `[conquest group]`。
	/// 分组 id 同时是 <see cref="EntranceLimits"/> 的 key；解析不到时为空字典。
	/// </summary>
	ImmutableDictionary<int, int> ConquestGroups { get; }
}
