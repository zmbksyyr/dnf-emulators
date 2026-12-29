using System;
using DNF115CN.Protocol.Game;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Game.Protocol;








































public sealed class Cn115WeiyangAffixes
{
	
	internal const int CompassInstanceSize = 212;

	/// <summary>一条词条：所属属性组 + 选项号 + 权重（权重 0 = 该组此选项在本阶不可出）。</summary>
	public sealed record Affix(int Group, int Option, uint Weight);

	/// <summary>拒绝原因（结构化，宿主映射到 <c>WeiyangCn115.Failure(code)</c> 的 u16 码）。</summary>
	public enum Refusal
	{
		None = 0,
		CountMismatch = 1,
		ForeignGroup = 2,
		DuplicateGroup = 3,
		DuplicateOption = 4,
		UnknownOption = 5,
		AdditionalNotAllowed = 6,
		ZeroWeight = 7,
	}

	/// <summary>
	/// 本阶司南的票型规则：普通属性条数、总条数上限、选项 → 组 的映射、允许的追加属性集合。
	/// 全部由 PVF 的 reward catalog 提供（<c>PvfWeiyangRewardCatalog.Floors[n].Compasses</c>）。
	/// </summary>
	public sealed record FloorRule(
		int OptionCount,
		int MaxTotal,
		IReadOnlyDictionary<int, int> GroupOfOption,
		IReadOnlySet<int> AllowedAdditional);

	
	public sealed record Result(bool Accepted, Refusal Refusal, string Message, Affix[] Normal, int[] Additional)
	{
		public static Result Ok(Affix[] normal, int[] additional)
		{
			return new Result(true, Refusal.None, string.Empty, normal, additional);
		}

		public static Result Bad(Refusal refusal, string message)
		{
			return new Result(false, refusal, message, Array.Empty<Affix>(), Array.Empty<int>());
		}
	}

	
	public const string CountMismatchMessage = "司南属性数量或追加属性不符合当前票型。";

	public const string DifferentGroupMessage = "普通属性必须来自本阶司南的不同属性组。";

	public const string UnknownCompassMessage = "请选择当前可用的司南。";

	public const string EntryFailureMessage = "未央操作未完成，请检查司南、角色等级及已装备玉荣力后重试。未成功入场不会消耗司南。";

	
	public const string InstanceTailMessage = "司南实例模板必须包含八字节尾部。";

	/// <summary>普通属性最多 8 条、追加属性最多 8 条（实例 state 的 128..136 区间是 8 字节）。</summary>
	public const int MaxOptions = 8;

	/// <summary>司南实例尾长度。</summary>
	public const int InstanceTail = 8;

	/// <summary>
	/// 校验一批普通属性 + 追加属性。
	/// 去重口径：**按属性组身份**（<c>Group</c>），同组内不同 option 也算重复；
	/// 不同组即使 option 相同也合法（规格卡「不同属性组即可」）。
	/// </summary>
	public Result Validate(IReadOnlyList<Affix> normal, IReadOnlyList<int> additional, FloorRule rule)
	{
		ArgumentNullException.ThrowIfNull(normal);
		ArgumentNullException.ThrowIfNull(additional);
		ArgumentNullException.ThrowIfNull(rule);
		if (rule.OptionCount <= 0 || rule.OptionCount > MaxOptions || rule.MaxTotal <= 0 || rule.MaxTotal > MaxOptions * 2)
		{
			return Result.Bad(Refusal.CountMismatch, CountMismatchMessage);
		}
		if (normal.Count != rule.OptionCount || normal.Count + additional.Count > rule.MaxTotal)
		{
			return Result.Bad(Refusal.CountMismatch, CountMismatchMessage);
		}
		HashSet<int> groups = new HashSet<int>();
		HashSet<int> options = new HashSet<int>();
		foreach (Affix affix in normal)
		{
			ArgumentNullException.ThrowIfNull(affix);
			if (affix.Group <= 0 || affix.Weight == 0)
			{
				return Result.Bad(Refusal.ZeroWeight, DifferentGroupMessage);
			}
			if (!rule.GroupOfOption.TryGetValue(affix.Option, out int group) || group != affix.Group)
			{
				
				return Result.Bad(Refusal.ForeignGroup, DifferentGroupMessage);
			}
			if (!groups.Add(affix.Group))
			{
				return Result.Bad(Refusal.DuplicateGroup, DifferentGroupMessage);
			}
			if (!options.Add(affix.Option))
			{
				return Result.Bad(Refusal.DuplicateOption, CountMismatchMessage);
			}
		}
		foreach (int option in additional)
		{
			if (option == 0)
			{
				return Result.Bad(Refusal.UnknownOption, CountMismatchMessage);
			}
			if (!rule.AllowedAdditional.Contains(option))
			{
				return Result.Bad(Refusal.AdditionalNotAllowed, CountMismatchMessage);
			}
			if (!options.Add(option))
			{
				return Result.Bad(Refusal.DuplicateOption, CountMismatchMessage);
			}
		}
		return Result.Ok(normal.ToArray(), additional.ToArray());
	}

	



	public static Affix[] Normalize(IEnumerable<Affix> affixes)
	{
		ArgumentNullException.ThrowIfNull(affixes);
		return affixes
			.Where(a => a.Weight > 0 && a.Group > 0 && a.Option > 0)
			.GroupBy(a => a.Group)
			.Select(g => g.OrderByDescending(a => a.Weight).ThenBy(a => a.Option).First())
			.OrderBy(a => a.Group)
			.ToArray();
	}

	/// <summary>把词条写进司南实例 state 的 128..136 区间（普通在前、追加在后，尾部 8 字节不动）。</summary>
	public byte[] Apply(ReadOnlySpan<byte> state, Result result)
	{
		ArgumentNullException.ThrowIfNull(result);
		if (!result.Accepted)
		{
			throw new ArgumentException("被拒的词条不得写入实例", nameof(result));
		}
		if (state.Length != CompassInstanceSize)
		{
			throw new ArgumentException("司南实例必须是 212 字节", nameof(state));
		}
		int count = result.Normal.Length + result.Additional.Length;
		if (count > MaxOptions)
		{
			throw new ArgumentException("词条数超出实例区间", nameof(result));
		}
		byte[] copy = state.ToArray();
		copy.AsSpan(128, MaxOptions).Clear();
		int at = 128;
		foreach (Affix affix in result.Normal)
		{
			copy[at++] = checked((byte)affix.Option);
		}
		foreach (int option in result.Additional)
		{
			copy[at++] = checked((byte)option);
		}
		return copy;
	}
}
