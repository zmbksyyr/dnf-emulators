using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 未央词条被拒（结构化）。基类用 <see cref="ArgumentException"/>：
/// <c>System.IO.InvalidDataException</c> 是 sealed、无法派生，而既有 handler 的
/// <c>catch (… ex is ArgumentException …)</c> 分支已经覆盖该类型 ⇒ 只回
/// <c>WeiyangCraftCn115.Failure(code)</c>，不抛到连接层、不踢人、不提交任何状态。
/// </summary>
public sealed class Cn115WeiyangAffixRefusal(Cn115WeiyangAffixes.Refusal refusal, string message)
	: ArgumentException($"Weiyang affix rejected ({refusal}): {message}")
{
	public Cn115WeiyangAffixes.Refusal Refusal { get; } = refusal;
}



















public static class Cn115WeiyangAffixRules
{
	/// <summary>
	/// 建本阶规则。<paramref name="party"/> = true 取组队追加池，false 取单人池
	/// （与 <c>Cn115WeiyangCraftRequests.Fuse</c> 里 <c>PartyLimit == 1</c> 的判定同源）。
	/// </summary>
	public static Cn115WeiyangAffixes.FloorRule FromPvf(
		PvfWeiyangCatalog.Floor floor,
		PvfWeiyangRewardCatalog.Floor rewards,
		PvfWeiyangFusionCatalog fusion,
		bool party)
	{
		ArgumentNullException.ThrowIfNull(floor);
		ArgumentNullException.ThrowIfNull(rewards);
		ArgumentNullException.ThrowIfNull(fusion);
		if (floor.OptionCount <= 0 || floor.OptionCount > Cn115WeiyangAffixes.MaxOptions)
		{
			throw new InvalidDataException($"Weiyang affix: PVF floor {floor.Number} option count {floor.OptionCount} is outside 1..{Cn115WeiyangAffixes.MaxOptions}");
		}
		Dictionary<int, int> groupOfOption = [];
		HashSet<int> ambiguous = [];
		int group = 0;
		foreach (PvfWeiyangRewardCatalog.CompassGroup compass in rewards.Compasses)
		{
			if (compass.RawWeight <= 0)
			{
				continue;
			}
			group++;
			foreach (PvfWeiyangRewardCatalog.CompassChoice choice in compass.Choices)
			{
				int option = choice.Option;
				if (option <= 0)
				{
					throw new InvalidDataException($"Weiyang affix: PVF floor {floor.Number} has a non-positive compass option");
				}
				if (groupOfOption.TryGetValue(option, out int existing) && existing != group)
				{
					// 同一 option 落在两个组：组身份歧义 ⇒ 该 option 一律判为越组（拒绝而不是猜）。
					ambiguous.Add(option);
					continue;
				}
				groupOfOption[option] = group;
			}
		}
		foreach (int option in ambiguous)
		{
			groupOfOption.Remove(option);
		}
		if (groupOfOption.Count == 0)
		{
			throw new InvalidDataException($"Weiyang affix: PVF floor {floor.Number} has no positive-weight compass group");
		}
		byte[] additionalRaw = party ? fusion.PartyAdditionalOptions : fusion.SingleAdditionalOptions;
		HashSet<int> additional = additionalRaw.Select((byte b) => (int)b).ToHashSet();
		return new Cn115WeiyangAffixes.FloorRule(floor.OptionCount, Cn115WeiyangAffixes.MaxOptions, groupOfOption, additional);
	}

	/// <summary>
	/// 校验一个司南实例（212B）的 <c>state[128..136]</c> 词条。
	/// 分类按**值**：命中追加池 ⇒ 追加属性；否则按普通属性查组（查不到 ⇒ 越组拒绝）。
	/// </summary>
	public static Cn115WeiyangAffixes.Result Check(ReadOnlySpan<byte> core, Cn115WeiyangAffixes.FloorRule rule)
	{
		ArgumentNullException.ThrowIfNull(rule);
		if (core.Length != 212)
		{
			throw new ArgumentException("司南实例必须是 212 字节", nameof(core));
		}
		List<Cn115WeiyangAffixes.Affix> normal = [];
		List<int> additional = [];
		for (int i = 0; i < Cn115WeiyangAffixes.MaxOptions; i++)
		{
			int option = core[128 + i];
			if (option == 0)
			{
				continue;
			}
			if (rule.AllowedAdditional.Contains(option))
			{
				additional.Add(option);
				continue;
			}
			if (!rule.GroupOfOption.TryGetValue(option, out int group) || group <= 0)
			{
				
				return Cn115WeiyangAffixes.Result.Bad(Cn115WeiyangAffixes.Refusal.ForeignGroup, Cn115WeiyangAffixes.DifferentGroupMessage);
			}
			normal.Add(new Cn115WeiyangAffixes.Affix(group, option, 1u));
		}
		return new Cn115WeiyangAffixes().Validate(normal, additional, rule);
	}

	/// <summary>校验并在拒绝时抛 <see cref="Cn115WeiyangAffixRefusal"/>（handler 会转成协议失败码）。</summary>
	public static void Require(ReadOnlySpan<byte> core, PvfWeiyangCatalog.Floor floor, PvfWeiyangRewardCatalog.Floor rewards, PvfWeiyangFusionCatalog fusion, bool party)
	{
		Cn115WeiyangAffixes.FloorRule rule = FromPvf(floor, rewards, fusion, party);
		Cn115WeiyangAffixes.Result result = Check(core, rule);
		if (!result.Accepted)
		{
			throw new Cn115WeiyangAffixRefusal(result.Refusal, result.Message);
		}
	}
}
