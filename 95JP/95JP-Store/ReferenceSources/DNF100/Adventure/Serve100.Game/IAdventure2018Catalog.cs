namespace Serve100.Game;

public interface IAdventure2018Catalog
{
	byte MaximumLevel { get; }

	float ExperienceRate { get; }

	ulong ThresholdAfter(byte level);

	bool IsValid(byte level, ulong experience);

	// ---- 荣誉等级（etc/honorlevel.etc，角色卡"熟练度"的真实来源）----
	// 用默认实现保证其它实现方（含测试 fake）不需要跟着改。

	/// <summary>荣誉等级上限（本 PVF 为 59）。</summary>
	byte HonorMaximumLevel => 1;

	/// <summary>荣誉经验硬上限（`[maxexp on maxlevel]`，本 PVF 为 589999999）。0 = 未解析。</summary>
	ulong HonorMaximumExperience => 0UL;

	/// <summary>到达 level 所需的累计荣誉经验（本 PVF：1 级=0，2 级=10000000，每级 +10000000）。0 = 未解析。</summary>
	ulong HonorThresholdFor(byte level) => 0UL;
}
