using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 通关类 spec（510 <c>[raid clear reward]</c>）的判定闸：把 PVF <c>[multi raid check]</c> 声明的
/// <b>(raid 区域, 难度)</b> 对，和“这一次结算实际是什么难度”比对。
///
/// <para>
/// 纯函数、无 IO，方便离线断言直接调用（<c>work/spec510_count_check</c>）。
/// </para>
///
/// <para>
/// 术语与依据：
/// · <c>[multi raid check] &lt;N&gt; (&lt;area&gt; &lt;difficulty&gt;)*N</c> —— 三份 PVF 原文互证，见
///   <see cref="PvfSpecEventScriptParser"/> 里 <c>RaidCheck</c> 的注释。
/// · “实际难度”= <see cref="QuestAdventureProfile.Difficulty"/>，入场帧第 5 字节经
///   <c>QuestAdventureProfile.SelectDifficulty</c> 落到 profile（<c>Cn115QuestAdventure.cs:4689/4705</c>），
///   所以结算时它就是玩家选的那一档，不是 dgn 里写死的值。
/// · <paramref name="enforced"/> 非空 ⇒ 硬闸（台账 <c>raidClearDifficulties</c>）；
///   为空 ⇒ 只判定“能不能算出难度”，把结论交回调用方打日志（理由见
///   <see cref="Cn115WaveSwitches.RaidClearDifficulties"/>）。
/// </para>
/// </summary>
public static class Cn115RaidClearGate
{
	/// <summary>该 spec 是否声明了 <c>[multi raid check]</c>。</summary>
	public static bool Declares(PvfSpec spec)
	{
		return spec.RaidCheckPairs.Length != 0;
	}

	/// <summary>spec 声明里出现过的所有 raid 区域号。</summary>
	public static int[] Areas(PvfSpec spec)
	{
		return spec.RaidCheckPairs.Select((int[] p) => p[0]).Distinct().OrderBy((int a) => a).ToArray();
	}

	/// <summary>spec 声明里出现过的所有难度槽。</summary>
	public static int[] Difficulties(PvfSpec spec)
	{
		return spec.RaidCheckPairs.Select((int[] p) => p[1]).Distinct().OrderBy((int d) => d).ToArray();
	}

	/// <summary>
	/// 任一 spec 放行即算通关（同一 script 里的多条 spec 是并列任务）。
	/// 未声明 <c>[multi raid check]</c> 的 spec 沿用旧行为（只看副本白名单），不会被本闸拦住。
	/// </summary>
	public static bool Allows(IEnumerable<PvfSpec> specs, int difficulty, IReadOnlyList<int> enforced, out string reason)
	{
		reason = "";
		if (specs == null)
		{
			return false;
		}
		bool declaredAny = false;
		string lastReason = "";
		foreach (PvfSpec spec in specs)
		{
			int[][] pairs = spec.RaidCheckPairs;
			if (pairs.Length == 0)
			{
				return true;
			}
			declaredAny = true;
			if (difficulty < 0)
			{
				// 走不到 QuestAdventure 结算（拿不到入场帧）⇒ 无从比对。
				if (enforced == null || enforced.Count == 0)
				{
					return true;
				}
				lastReason = "difficulty unknown";
				continue;
			}
			int[] declared = Difficulties(spec);
			if (Array.IndexOf(declared, difficulty) >= 0)
			{
				if (enforced == null || enforced.Count == 0 || enforced.Contains(difficulty))
				{
					return true;
				}
				lastReason = string.Create(CultureInfo.InvariantCulture, $"difficulty {difficulty} excluded by ledger");
				continue;
			}
			// 硬闸：声明集合不含实测难度 ⇒ 直接拒。
			if (enforced != null && enforced.Count > 0)
			{
				lastReason = string.Create(CultureInfo.InvariantCulture, $"difficulty {difficulty} not in [{string.Join(',', declared)}]");
				continue;
			}
			// 软模式：只留痕，不拦（area 15 难度 4 今天进不来，硬校会让 510 奖励全灭）。
			reason = string.Create(CultureInfo.InvariantCulture, $"difficulty {difficulty} not in [{string.Join(',', declared)}] (soft)");
			return true;
		}
		if (!declaredAny)
		{
			return true;
		}
		reason = (lastReason.Length == 0) ? "no raid check spec matched" : lastReason;
		return false;
	}
}
