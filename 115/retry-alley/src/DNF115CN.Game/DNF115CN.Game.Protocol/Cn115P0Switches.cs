using System;
using System.Collections.Generic;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// P0 挂接项的进程级开关。商城限购与未央词条校验默认开启，严格限购默认关闭。
/// <list type="bullet">
/// <item><c>DFO_CASHSHOP_LIMITS</c>：商城 <c>[buy restrict item]</c> 限购引擎。默认开启，显式关闭时使用既有周期码 0/1 校验。</item>
/// <item><c>DFO_CASHSHOP_LIMITS_STRICT</c>：限购严格口径。开 = 只放行周期码 0/1，其余按「未核验」拒绝。</item>
/// <item><c>DFO_WEIYANG_AFFIX</c>：未央司南词条校验（<c>Cn115WeiyangAffixes</c> 挂进合成/合并链路）。</item>
/// </list>
/// 每个开关在装配时刻（handler/service 构造）打一行当前值，且整进程只打一次。
/// 取值为 <c>1/true/on/yes</c> 时开启，其他非空值关闭。未设置或空白时使用各开关的默认值。
/// </summary>
public static class Cn115P0Switches
{
	private static readonly HashSet<string> announced = [];

	public static bool CashShopLimits { get; } = Read("DFO_CASHSHOP_LIMITS", defaultValue: true);

	public static bool CashShopLimitsStrict { get; } = Read("DFO_CASHSHOP_LIMITS_STRICT");

	public static bool WeiyangAffix { get; } = Read("DFO_WEIYANG_AFFIX", defaultValue: true);

	public static bool Read(string name, bool defaultValue = false)
	{
		string value = Environment.GetEnvironmentVariable(name);
		if (string.IsNullOrWhiteSpace(value))
		{
			return defaultValue;
		}
		return value.Trim().ToLowerInvariant() switch
		{
			"1" => true,
			"true" => true,
			"on" => true,
			"yes" => true,
			_ => false,
		};
	}

	/// <summary>装配时刻打一行：<c>SWITCH DFO_CASHSHOP_LIMITS=1 (rules=147 unsupported=0)</c>。返回是否实际打印。</summary>
	public static bool Announce(IProtocolLog log, string name, bool enabled, string detail)
	{
		if (log == null)
		{
			return false;
		}
		lock (announced)
		{
			if (!announced.Add(name))
			{
				return false;
			}
		}
		log.Write(ProtocolLogLevel.Info, "SWITCH", $"{name}={(enabled ? 1 : 0)} ({detail})", null);
		return true;
	}
}
