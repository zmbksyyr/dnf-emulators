using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 黑钻（premium type 56）除疲劳以外的特权族实现。疲劳 +32 由
/// <see cref="Cn115Fatigue"/> + <see cref="Cn115FatigueOptions.BlackDiamondBonus"/> 负责，本类不重复计算。
///
/// <para><b>数值出处（PVF 原文，逐项）</b>——<c>etc/premiumlist_new.etc</c>，运行期缓存 payload 实测：</para>
/// <code>
/// [type]
///     56
/// [target item]
///     0
/// [attr]
///     `[bonus]`
/// [term]
///     1
/// [fatigue]
///     21
/// [exp]
///     5
/// </code>
/// <list type="bullet">
/// <item><c>[fatigue] 21</c> —— PVF 语义「黑钻疲劳额外增加倍数，100 是 1 倍」（见 evidence/premium_family.md §1.3），
/// 即 <c>156 * 21 / 100 = 32.76 → 32</c>，与代码常量 <see cref="Cn115FatigueOptions.BlackDiamondBonus"/>=32 逐位吻合。</item>
/// <item><c>[exp] 5</c> —— PVF 语义「黑钻额外经验加成率 / 黑钻经验 +xx%」⇒ 通关经验 +5%。本类唯一实现的效果。</item>
/// </list>
/// <para>本表**没有**任何翻牌/掉率字段（<c>[gold bonus]</c>、<c>[quest item drop rate]</c>、<c>[independent drop rate]</c>
/// 都出现在别的 type 上，56 一个都没有），所以「黑钻翻牌多一张」在本版 PVF 无配置 ⇒ 见 <see cref="ExtraFreeCards"/> 的 BLOCKED 说明。</para>
/// </summary>
public static class Cn115BlackDiamondPremium
{
	/// <summary>premium 类型号 = 黑钻（与 BlackDiamondCn115.PremiumType 同值）。</summary>
	public const byte PremiumType = 56;

	/// <summary>PVF [type] 56 [fatigue] 原值（千分比：100 = 1 倍）。</summary>
	public const int FatiguePerMille = 21;

	/// <summary>PVF [type] 56 [exp] 原值，单位 %。</summary>
	public const int ExperienceBonusPercentFromPvf = 5;

	/// <summary>PVF 语义里 [fatigue] 的基数（Cn115FatigueOptions.DailyLimit 默认 156）。</summary>
	public const int BaseFatigueLimit = 156;

	/// <summary>未被任何调用方绑定过时为空，Effect 一律按「不在期」处理（fail-closed）。</summary>
	private static Cn115BlackDiamond? bound;

	/// <summary>由选角处理器在 <see cref="Cn115BlackDiamond"/> 可用的最早时刻绑定一次。</summary>
	public static void Bind(Cn115BlackDiamond? diamond)
	{
		if (diamond != null)
		{
			bound = diamond;
		}
	}

	public static Cn115BlackDiamond? Bound => bound;

	// ---------------------------------------------------------------- 纯函数（离线可断言）

	/// <summary>
	/// <c>[fatigue]</c> 千分比 → 实际疲劳加成。100 = 1 倍基数 ⇒ 21/100*156 = 32。
	/// 这是「32」的出处，用来对账代码里写死的常量。
	/// </summary>
	public static int FatigueBonus(int perMille, int baseLimit)
	{
		if (perMille < 0 || baseLimit < 0)
		{
			throw new ArgumentOutOfRangeException(nameof(perMille));
		}
		return (int)((long)baseLimit * perMille / 100);
	}

	/// <summary>通关经验百分比：在期 且 开关放行时才给 5%，否则 0。</summary>
	public static int ExperiencePercentFor(bool active, bool enabled)
	{
		return (active && enabled) ? ExperienceBonusPercentFromPvf : 0;
	}

	/// <summary>
	/// 额外翻牌张数。**BLOCKED**：本版 PVF 的两个特权表里都没有黑钻翻牌配置
	/// （premiumlist_new.etc [type] 56 只有 fatigue/exp；chn_privilegeservice.etc [add dungeon premium card rate] = 0）。
	/// 代码只为「有配置的版本」预留能力，默认 0 张；只有 DFO_PREMIUM_BLACKDIAMOND=1 且 DFO_PREMIUM_CARD=1 才返回 1。
	/// </summary>
	public static int ExtraFreeCardsFor(bool active, bool enabled)
	{
		return (active && enabled) ? 1 : 0;
	}

	/// <summary>选角回包里 9 字节特权行：<c>{type, remainingSeconds(i64 LE)}</c>（与 BlackDiamondCn115.SelectionPrivileges 同形）。</summary>
	public static byte[] PrivilegeRow(long remainingSeconds)
	{
		if (remainingSeconds < 0)
		{
			throw new ArgumentOutOfRangeException(nameof(remainingSeconds));
		}
		byte[] row = new byte[9];
		row[0] = PremiumType;
		BinaryPrimitives.WriteInt64LittleEndian(row.AsSpan(1), remainingSeconds);
		return row;
	}

	/// <summary>0/66 服务期下发体（16B）：<c>{u16 2, type, remainingSeconds(i64 LE)}</c>，与 PremiumContractCn115.Build 同形。</summary>
	public static byte[] IconBody(long remainingSeconds)
	{
		if (remainingSeconds < 0)
		{
			throw new ArgumentOutOfRangeException(nameof(remainingSeconds));
		}
		byte[] body = new byte[16];
		BinaryPrimitives.WriteUInt16LittleEndian(body, 2);
		body[2] = PremiumType;
		BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(3), remainingSeconds);
		return body;
	}

	// ---------------------------------------------------------------- 运行期接线

	/// <summary>剩余秒数（不在期 ⇒ 0）。</summary>
	public static long RemainingSeconds(long account, DateTimeOffset now, Cn115BlackDiamond? diamond = null)
	{
		Cn115BlackDiamond? source = diamond ?? bound;
		if (source == null)
		{
			return 0L;
		}
		long until = source.Until(account);
		long remaining = until - now.ToUnixTimeSeconds();
		return remaining > 0 ? remaining : 0L;
	}

	/// <summary>黑钻是否对**该账号**在期（开关不参与，开关只管效果）。</summary>
	public static bool Active(long account, DateTimeOffset now, Cn115BlackDiamond? diamond = null)
	{
		return RemainingSeconds(account, now, diamond) > 0;
	}

	/// <summary>
	/// 结算用的经验百分比：<paramref name="existingPercent"/> 是原有的 premium 契约加成
	/// （<see cref="Cn115Premiums.ExperienceBonusPercent"/>，来自 [bonus exp]），取其与本项黑钻加成的较大值。
	/// </summary>
	public static int ExperiencePercent(long account, int existingPercent, DateTimeOffset now, Cn115BlackDiamond? diamond = null)
	{
		bool active = Active(account, now, diamond);
		int diamondPercent = ExperiencePercentFor(active, Cn115PremiumGate.BlackDiamondEffect(Cn115PremiumGate.BlackDiamondExperience));
		return Math.Max(existingPercent, diamondPercent);
	}

	/// <summary>额外翻牌张数（BLOCKED 项，默认 0）。</summary>
	public static int ExtraFreeCards(long account, DateTimeOffset now, Cn115BlackDiamond? diamond = null)
	{
		bool active = Active(account, now, diamond);
		return ExtraFreeCardsFor(active, Cn115PremiumGate.BlackDiamondEffect(Cn115PremiumGate.BlackDiamondCard));
	}

	/// <summary>
	/// 特权图标下发：0/66 = <see cref="IconBody"/>。参考实现在选角路径对每条未过期 premium 都发这条
	/// （Cn115Premiums.SendAsync:88-91），黑钻因为存在独立表 <c>account_black_diamond</c> 而漏发，这里补上。
	/// 提示默认开启；显式关闭仍保留。
	/// </summary>
	public static async Task<bool> SendIconAsync(GameConnectionState connection, long account, IProtocolLog? log, CancellationToken ct, Cn115BlackDiamond? diamond = null)
	{
		Cn115BlackDiamond? source = diamond ?? bound;
		long remaining = RemainingSeconds(account, (source?.Clock ?? TimeProvider.System).GetUtcNow(), source);
		if (remaining <= 0)
		{
			return false;
		}
		byte[]? keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return false;
		}
		// Show an existing, unexpired subscription by default; this does not enable any bonus.
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Cn115PremiumGate.BlackDiamond))
            && !Cn115PremiumGate.Enabled(Cn115PremiumGate.BlackDiamond))
		{
			log?.Write(ProtocolLogLevel.Info, "PREMIUM", $"black diamond icon suppressed switch={Cn115PremiumGate.BlackDiamond} type={PremiumType} remaining={remaining}", connection.ConnectionId);
			return false;
		}
		await connection.Sink.SendAsync(
			GamePacketCn115.Seal(0, 66, Cn115PacketCipher.Transform(keys, 66, IconBody(remaining), encrypt: true)),
			"CN115 black diamond service duration",
			ct).ConfigureAwait(continueOnCapturedContext: false);
		log?.Write(ProtocolLogLevel.Info, "PREMIUM", $"black diamond icon op=0/66 type={PremiumType} remaining={remaining}", connection.ConnectionId);
		return true;
	}
}
