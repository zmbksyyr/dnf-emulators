using System;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 特权开关闸门。每个 premium 契约类型一个开关，全部默认 0（关）。
///
/// 语义（用户定）：
///  - 开关只管**效果**（经验/翻牌/图标/技能等级…），不管**已发放的时长**：
///    关掉开关不会缩短 <c>account_premium.until_seconds</c> 或 <c>account_black_diamond.until_seconds</c>，
///    角色下次选角仍会收到同样的 9 字节特权行（时长照发），只是服务端不把该类型的数值加成算进去。
///  - 未在 <see cref="Names"/> 里登记的类型一律按关处理（fail-closed），不会因为漏登记而悄悄生效。
///
/// 开关名与 PVF 证据的对应表见 work\ledger\premium_registry.json。
/// </summary>
public static class Cn115PremiumGate
{
	/// <summary>黑钻（type 56，独立存储 account_black_diamond）。</summary>
	public const string BlackDiamond = "DFO_PREMIUM_BLACKDIAMOND";

	/// <summary>黑钻子开关：通关经验 +5%（PVF etc/premiumlist_new.etc [type] 56 [exp] 5）。</summary>
	public const string BlackDiamondExperience = "DFO_PREMIUM_EXP";

	/// <summary>黑钻子开关：额外翻牌（PVF 本版无配置，见 evidence/premium_family.md §BLOCKED）。</summary>
	public const string BlackDiamondCard = "DFO_PREMIUM_CARD";

	/// <summary>礼遇特权（角色级，独立系统 etc/chn_privilegeservice.etc）。</summary>
	public const string Privilege = "DFO_PREMIUM_PRIVILEGE";

	/// <summary>优享礼遇特权（账号级）。</summary>
	public const string PrivilegeAccount = "DFO_PREMIUM_PRIVILEGE_ACCOUNT";

	/// <summary>礼遇额外翻牌（PVF etc/chn_privilegeservice.etc [add dungeon premium card rate] = 0）。</summary>
	public const string PrivilegeCard = "DFO_PREMIUM_PRIVILEGE_CARD";

	/// <summary>成长契约（Cn115CubeContract）。</summary>
	public const string Cube = "DFO_PREMIUM_CUBE";

	/// <summary>魔王契约（Cn115DevilContracts / etc/chn_characpremium.etc）。</summary>
	public const string Devil = "DFO_PREMIUM_DEVIL";

	/// <summary>type → 开关名。premiumlist_new.etc 的 32 个 [type] 全覆盖。</summary>
	private static readonly string[] Names = new string[256];

	static Cn115PremiumGate()
	{
		Names[56] = BlackDiamond;
		Names[22] = "DFO_PREMIUM_OVERLORD";
		Names[27] = "DFO_PREMIUM_EXPERT";
		Names[29] = "DFO_PREMIUM_TYPE29";
		Names[84] = "DFO_PREMIUM_GROWTH";
		Names[97] = "DFO_PREMIUM_TYPE97";
		for (int i = 0; i < Names.Length; i++)
		{
			if (Names[i] == null && IsDeclaredType((byte)i))
			{
				Names[i] = "DFO_PREMIUM_TYPE" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
			}
		}
	}

	/// <summary>PVF etc/premiumlist_new.etc 里出现的 [type]（32 个，运行期缓存 payload 实测）。</summary>
	private static bool IsDeclaredType(byte type)
	{
		return type switch
		{
			1 or 3 or 5 or 8 or 9 or 10 or 11 or 12 or 13 or 14 or 16 or 29 or 22 or 27
				or 33 or 80 or 84 or 88 or 92 or 97 or 100 or 121 or 56 or 128 or 129 or 130
				or 131 or 134 or 137 or 138 or 139 or 140 => true,
			_ => false
		};
	}

	/// <summary>该 premium 类型的效果是否放行（未登记 ⇒ 关）。</summary>
	public static bool EffectEnabled(byte type)
	{
		string? name = Names[type];
		return name != null && Enabled(name);
	}

	public static string? NameOf(byte type)
	{
		return Names[type];
	}

	/// <summary>读开关。未设置 / 0 / false / no / off ⇒ 关。</summary>
	public static bool Enabled(string name)
	{
		string? raw = Environment.GetEnvironmentVariable(name);
		if (string.IsNullOrWhiteSpace(raw))
		{
			return false;
		}
		return raw.Trim().ToLowerInvariant() switch
		{
			"1" or "true" or "yes" or "on" => true,
			_ => false
		};
	}

	/// <summary>
	/// 黑钻某项效果是否放行 = 主开关 且 子开关。
	/// 两个开关都从环境变量读取，便于按项单独验证（R18：未验证的增强默认关闭）。
	/// </summary>
	public static bool BlackDiamondEffect(string subSwitch)
	{
		return Enabled(BlackDiamond) && Enabled(subSwitch);
	}
}
