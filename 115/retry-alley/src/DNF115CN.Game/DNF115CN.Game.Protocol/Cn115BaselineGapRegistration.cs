#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/*
 * ============================================================================
 * 基线缺口族 · baseline 20261124（功能域_PVF_客户端对比_20261124.csv）
 * ============================================================================
 * 来源：1,060 个功能域里 190 个带已确认 opcode，去重 137 个；
 *       与 174 个服务端 handler 的 (Category, OpCode) 表交叉后，
 *       85 个号在服务端源码里【零处理点】（既无 OpCode 声明，也无 opcode==N / case N 分发）。
 *
 * 本文件只做一件事：把这 85 个号注册成**具名观察处理器**——
 *   ① 按会话密钥解体（与 GAP26 同一条 Cn115PacketCipher 路径）
 *   ② 按客户端发送点形状（sendpoints3.all.jsonl，3,709 个 SetOpcode 点）核对 body 长度
 *   ③ 落一行 BASEGAP 日志：op / category / len / shape / body hex / 影响的功能域
 *
 * 铁律（与全仓同一口径）：
 *   · 不回包。这 85 个号没有任何一条真服 S2C 明文样本，发帧就是猜帧。
 *   · 只有 17 个号的形状能推出确定 body 长度，其余含 str/buf 变长，只告警不丢帧。
 *   · 装配只往表尾追加，不改 GameDispatcher 分发逻辑。
 *
 * 环境变量：
 *   DFO_BASEGAP=0      整族不装配（默认 1）
 *   DFO_BASEGAP_RAW=0  关掉 body hex（默认 1，每号前 3 帧）
 *   DFO_BASEGAP_ALL=1  连同 category 0/2 也注册（默认 1：客户端 category 未取证，
 *                      三档都占住才能保证路由命中；日志会写出真实 category）
 * ============================================================================
 */

/// <summary>一个基线缺口的全部已知事实。</summary>
public sealed record Cn115BaseGapSpec(
	ushort OpCode,
	string Name,
	int[] BodyLens,
	string Shape,
	string[] Domains);

public static class Cn115BaseGapSpecs
{
	/// <summary>85 个零处理点号（顺序：影响域数降序，同数按号升序）。</summary>
	public static readonly Cn115BaseGapSpec[] All = new Cn115BaseGapSpec[]
	{
		new(2153, "AzureMainManager", new int[] { 36, 40 }, "raw:u8 raw:u32 raw:u8 raw:fixed30", new string[] { "AzureMainManager", "CNRDSemiRaidManager", "CodeNameGaeBolgManager", "+3" }),
		new(2212, "AzureMainManager", new int[] { 40 }, "raw:u8 raw:u32 raw:u32 raw:u8 raw:fixed30", new string[] { "AzureMainManager", "CNRDSemiRaidManager", "CodeNameGaeBolgManager", "+3" }),
		new(271, "EmacncipateEnchantWindow", Array.Empty<int>(), "u16 u32 u16 u32 u8 u16 u32 buf", new string[] { "EmacncipateEnchantWindow", "EmacncipateNewWindow" }),
		new(826, "GuildInsigniaAuraInfoWindow", new int[] { 8 }, "raw:u32 raw:u32", new string[] { "GuildInsigniaAuraInfoWindow", "GuildSettingWindow" }),
		new(840, "ReplayZoneFavoritePlayerListWindow", Array.Empty<int>(), "u8 u8 str str", new string[] { "ReplayZoneFavoritePlayerListWindow", "ReplayZonePopupMenuUserSearchWindow" }),
		new(874, "ItemResealWindow", new int[] { 10, 16 }, "u8 u16 u32 u16 u8", new string[] { "ItemResealWindow", "TransAndReselUsingSoulWindow" }),
		new(1476, "MajorityBGMEventWindow", new int[] { 4, 8 }, "u32", new string[] { "MajorityBGMEventWindow", "MinorityEventWindow" }),
		new(2484, "CNRDMyPartyInfoWindow", new int[] { 51, 56 }, "u32 fixed17 fixed30", new string[] { "CNRDMyPartyInfoWindow", "RaidMemberWindow" }),
		new(118, "UnitedServerFriendManager", Array.Empty<int>(), "str u8 str", new string[] { "UnitedServerFriendManager" }),
		new(119, "UnitedServerFriendManager", Array.Empty<int>(), "str u8 str", new string[] { "UnitedServerFriendManager" }),
		new(137, "ReportConfirmWindow", Array.Empty<int>(), "u32 u8 str u16", new string[] { "ReportConfirmWindow" }),
		new(163, "BoostUpModeManager", new int[] { 0, 8 }, "empty", new string[] { "BoostUpModeManager" }),
		new(239, "CNRDExpertjobAbandonConfirmWindow", Array.Empty<int>(), "?", new string[] { "CNRDExpertjobAbandonConfirmWindow" }),
		new(310, "ItemBuyConfirmWindow", new int[] { 5, 8, 16 }, "u8 u32", new string[] { "ItemBuyConfirmWindow" }),
		new(332, "ClassChangeInfoWindow", new int[] { 0 }, "empty", new string[] { "ClassChangeInfoWindow" }),
		new(451, "AvatarOptionChangeWindow", new int[] { 15, 16 }, "u16 u32 u16 u16 u32 u8", new string[] { "AvatarOptionChangeWindow" }),
		new(456, "ItemBuyConfirmWindow", new int[] { 8 }, "u32 u32", new string[] { "ItemBuyConfirmWindow" }),
		new(485, "PcBangBenefitWindow", Array.Empty<int>(), "u8 count:u8 (u8 u8)*", new string[] { "PcBangBenefitWindow" }),
		new(503, "GiveGrowCreatureEventPopupWindow", new int[] { 0 }, "empty", new string[] { "GiveGrowCreatureEventPopupWindow" }),
		new(595, "MonstercardUpgradeWindow", Array.Empty<int>(), "u8 u16 count:u8 (u8 u16)*", new string[] { "MonstercardUpgradeWindow" }),
		new(777, "ClassChangeInfoWindow", new int[] { 3, 8 }, "raw:u8 raw:u8 variant:u8", new string[] { "ClassChangeInfoWindow" }),
		new(778, "SelectAutoSkillWindow", new int[] { 16 }, "raw:u8 u32 u32 bool:u8 u32 zero:u16", new string[] { "SelectAutoSkillWindow" }),
		new(785, "DevelopersNotePopupWindow", Array.Empty<int>(), "length:u32 bytes", new string[] { "DevelopersNotePopupWindow" }),
		new(815, "ResponsePeerWindow", Array.Empty<int>(), "raw:u8 u16 raw:u8 length:u32 bytes", new string[] { "ResponsePeerWindow" }),
		new(842, "ScenePlayerWindow", Array.Empty<int>(), "length:u32 bytes raw:u8", new string[] { "ScenePlayerWindow" }),
		new(1028, "WeddingMoneyGiftPopupWindow", Array.Empty<int>(), "raw:u32 raw:u32 length:u32 bytes", new string[] { "WeddingMoneyGiftPopupWindow" }),
		new(1040, "CNRDInterfaceManager", new int[] { 15, 16 }, "raw:u8 raw:u8 raw:u16 raw:u32 raw:u8 raw:u16 raw:u32", new string[] { "CNRDInterfaceManager" }),
		new(1097, "PairPuzzleEventPopupWindow", new int[] { 3, 8 }, "raw:u8 raw:u16", new string[] { "PairPuzzleEventPopupWindow" }),
		new(1125, "NewYear2015BoxWindow", new int[] { 9, 16 }, "raw:u8 raw:u32 raw:u32", new string[] { "NewYear2015BoxWindow" }),
		new(1286, "JoustInfoWindow", new int[] { 10, 16 }, "raw:u8 raw:u8 raw:u32 raw:u32", new string[] { "JoustInfoWindow" }),
		new(1288, "EventDailyAttendanceWindow", new int[] { 10, 16 }, "raw:u8 raw:u32 raw:u32 raw:u8", new string[] { "EventDailyAttendanceWindow" }),
		new(1318, "DNFWithFriendEventManager", new int[] { 1, 16 }, "raw:u8", new string[] { "DNFWithFriendEventManager" }),
		new(1322, "AradDetectiveOfficeWindow", new int[] { 13, 16 }, "raw:u8 raw:u32 raw:u32 raw:u32", new string[] { "AradDetectiveOfficeWindow" }),
		new(1394, "OptionWindow", new int[] { 1 }, "u8", new string[] { "OptionWindow" }),
		new(1396, "EvildomWarExitConfirmWindow", new int[] { 49, 52, 93, 96, 106, 108 }, "raw49|raw49+57|packed36+57", new string[] { "EvildomWarExitConfirmWindow" }),
		new(1461, "BleedingMineRevivalConfirmWindow", new int[] { 1, 8 }, "raw:u8", new string[] { "BleedingMineRevivalConfirmWindow" }),
		new(1488, "AvatarFittingRoomWindow", new int[] { 105, 112 }, "raw:u8 raw:u32 raw:u32 raw:u8 raw:u32 raw:u32 raw:u32 raw:u8 raw:u32 raw:u32 raw:u32 raw:u8 raw:u32 raw:u32 raw:u32 raw:u8 raw:u32 raw:u32 raw:u32 raw:u8 raw:u32 raw:u32 raw:u32 raw:u8 raw:u32 raw:u32 raw:u32 raw:u8 raw:u32 raw:u32 raw:u32 raw:u8 raw:u32", new string[] { "AvatarFittingRoomWindow" }),
		new(1496, "RaidShopWindow", new int[] { 2, 16 }, "raw:u8 raw:u8", new string[] { "RaidShopWindow" }),
		new(1504, "CheeryBlossomSightseeingEventWindow", new int[] { 9, 16 }, "raw:u8 raw:u32 raw:u32", new string[] { "CheeryBlossomSightseeingEventWindow" }),
		new(1632, "ForestOfPredationWindow", new int[] { 9, 16 }, "raw:u8 raw:u32 raw:u32", new string[] { "ForestOfPredationWindow" }),
		new(1645, "EvildomWarManager", new int[] { 0 }, "empty", new string[] { "EvildomWarManager" }),
		new(1708, "PCRoomNewRentWindow", new int[] { 4, 8 }, "raw:u8 raw:u8 raw:u8 raw:u8", new string[] { "PCRoomNewRentWindow" }),
		new(1726, "AirshipFlagSettingWindow", new int[] { 8, 16 }, "raw:u8 raw:u8 raw:u16 raw:u32", new string[] { "AirshipFlagSettingWindow" }),
		new(1750, "DnfaosShopWindow", new int[] { 10, 16 }, "raw:u8 raw:u8 raw:u32 raw:u32", new string[] { "DnfaosShopWindow" }),
		new(1757, "DnfaosMainWindow", new int[] { 2, 8 }, "raw:u8 raw:u8", new string[] { "DnfaosMainWindow" }),
		new(1769, "BattlePassWindow", new int[] { 7, 8 }, "raw:u8 raw:u8 raw:u8 raw:u32", new string[] { "BattlePassWindow" }),
		new(1770, "PrivilegeServiceEquipRentWindow", new int[] { 5, 8 }, "raw:u8 raw:u8 raw:u8 raw:u8 raw:u8", new string[] { "PrivilegeServiceEquipRentWindow" }),
		new(1793, "RentalEquipmentEventVer2Window", new int[] { 5, 8 }, "raw:u8 raw:u8 raw:u8 raw:u8 raw:u8", new string[] { "RentalEquipmentEventVer2Window" }),
		new(1809, "ApostleMarketWindow", new int[] { 0 }, "empty", new string[] { "ApostleMarketWindow" }),
		new(1817, "MTRangeOfExileManager", new int[] { 0 }, "empty", new string[] { "MTRangeOfExileManager" }),
		new(1829, "DNFMarbleWindow", new int[] { 15, 16 }, "raw:u8 raw:u8 raw:u8 raw:u32 raw:u32 raw:u32", new string[] { "DNFMarbleWindow" }),
		new(1839, "AuctionFavoritesAddWindow", new int[] { 4, 8 }, "raw:u32", new string[] { "AuctionFavoritesAddWindow" }),
		new(1844, "AuctionBundleBuyWindow", new int[] { 13, 16 }, "raw:u32 raw:u8 raw:u32 raw:u32", new string[] { "AuctionBundleBuyWindow" }),
		new(1850, "CeraItemChoiceWindow", new int[] { 4, 16 }, "raw:u32", new string[] { "CeraItemChoiceWindow" }),
		new(1873, "ChnAvatarChangeWindow", new int[] { 33, 40 }, "raw:u8 raw:u32 raw:u8 raw:u16 raw:u16 raw:u16 raw:u16 raw:u16 raw:u16 raw:u16 raw:u16 raw:u8 raw:u8 raw:u8 raw:u8 raw:u8 raw:u8 raw:u8 raw:u8 raw:u8 raw:u8 raw:u8", new string[] { "ChnAvatarChangeWindow" }),
		new(1881, "ClassChangeInfoWindow", new int[] { 2, 8 }, "raw:u8 raw:u8", new string[] { "ClassChangeInfoWindow" }),
		new(1892, "MDPEnterDungeonWindow", new int[] { 5, 16 }, "raw:u8 raw:u32", new string[] { "MDPEnterDungeonWindow" }),
		new(1903, "OzmaDedicatedOptionItemConverterWindow", new int[] { 13, 16 }, "raw:u8 raw:u16 raw:u16 raw:u16 raw:u32 raw:u16", new string[] { "OzmaDedicatedOptionItemConverterWindow" }),
		new(1904, "BakalWeaponOptionListWindow", new int[] { 335, 336 }, "raw:335B", new string[] { "BakalWeaponOptionListWindow" }),
		new(1906, "EpicFarmingEventCalendarWindow", new int[] { 9, 16 }, "raw:u8 raw:u32 raw:u32", new string[] { "EpicFarmingEventCalendarWindow" }),
		new(1907, "EpicCollectEventWindow", Array.Empty<int>(), "buf", new string[] { "EpicCollectEventWindow" }),
		new(1929, "CNRDItemEnchantOptionConfirmWindow", new int[] { 24 }, "raw:u32 raw:u32 raw:u32 raw:u32 raw:u32 raw:u32", new string[] { "CNRDItemEnchantOptionConfirmWindow" }),
		new(1938, "WishEpicEventWindow", new int[] { 5, 8 }, "raw:u8 raw:u32", new string[] { "WishEpicEventWindow" }),
		new(1965, "ValentineDay2022EventWindow", new int[] { 6, 8 }, "raw:u8 raw:u32 raw:u8", new string[] { "ValentineDay2022EventWindow" }),
		new(1966, "NeoDimensionOfCrackUserInfoWindow", new int[] { 3, 8 }, "raw:u8 raw:u8 raw:u8", new string[] { "NeoDimensionOfCrackUserInfoWindow" }),
		new(1978, "StampTourRewardEventWindow", new int[] { 7, 16 }, "raw:u8 raw:u32 raw:u8 raw:u8", new string[] { "StampTourRewardEventWindow" }),
		new(1979, "TransformWeaponCloneAvatarWindow", new int[] { 24 }, "raw:u8 raw:u32 raw:u8 raw:u16 raw:u32 raw:u8 raw:u32 raw:u8 raw:u16 raw:u32", new string[] { "TransformWeaponCloneAvatarWindow" }),
		new(1982, "MainMissionSystemWindow", Array.Empty<int>(), "buf", new string[] { "MainMissionSystemWindow" }),
		new(2012, "AuctionPresetWindow", Array.Empty<int>(), "buf", new string[] { "AuctionPresetWindow" }),
		new(2084, "NoblesseCodeSemiRaidManager", Array.Empty<int>(), "?", new string[] { "NoblesseCodeSemiRaidManager" }),
		new(2093, "BakalWeaponOptionCubeWindow", new int[] { 8 }, "raw:u8 raw:u16 raw:u32 raw:u8", new string[] { "BakalWeaponOptionCubeWindow" }),
		new(2097, "NightMareCloisterMainWindow", new int[] { 33, 40 }, "raw:33B", new string[] { "NightMareCloisterMainWindow" }),
		new(2101, "ExchangePaymentWindow", new int[] { 41, 48 }, "raw:41B", new string[] { "ExchangePaymentWindow" }),
		new(2157, "TencentUserReportWindow", Array.Empty<int>(), "buf", new string[] { "TencentUserReportWindow" }),
		new(2163, "TransformSkinCloneAvatarWindow", new int[] { 24 }, "raw:u8 raw:u32 raw:u8 raw:u16 raw:u32 raw:u8 raw:u32 raw:u8 raw:u16 raw:u32", new string[] { "TransformSkinCloneAvatarWindow" }),
		new(2282, "MemoryOfFeatManager", new int[] { 0 }, "empty", new string[] { "MemoryOfFeatManager" }),
		new(2285, "WorldBossContagionManager", new int[] { 8, 16 }, "raw:u32 raw:u32", new string[] { "WorldBossContagionManager" }),
		new(2328, "BleedingMineRevivalConfirmWindow", new int[] { 0 }, "empty", new string[] { "BleedingMineRevivalConfirmWindow" }),
		new(2332, "BestHonorCharacSettingWindow", new int[] { 12, 16 }, "raw:u8 raw:u8 raw:u8 raw:u8 raw:u32 raw:u32", new string[] { "BestHonorCharacSettingWindow" }),
		new(2363, "ExchangeDelezieWeaponMaterialWindow", new int[] { 12, 16 }, "raw:u32 raw:u32 raw:u32", new string[] { "ExchangeDelezieWeaponMaterialWindow" }),
		new(2387, "RepresentCharacterSettingWindow", new int[] { 3, 8 }, "raw:u8 raw:u8 raw:u8", new string[] { "RepresentCharacterSettingWindow" }),
		new(2403, "BufferRentalPartyEmployListWindow", new int[] { 9, 16 }, "raw:u8 raw:u64", new string[] { "BufferRentalPartyEmployListWindow" }),
		new(2422, "TheFinalTrialMainWindow", new int[] { 9, 16 }, "raw:u8 raw:u32 raw:u32", new string[] { "TheFinalTrialMainWindow" }),
		new(2425, "SkyOfThousandSeasExplorationWindow", new int[] { 2, 16 }, "raw:u8 raw:u8", new string[] { "SkyOfThousandSeasExplorationWindow" }),
		new(2481, "CNRDRaidManager", new int[] { 14, 16 }, "raw:u8 raw:u16 raw:u16 raw:u8 raw:u32 raw:u32", new string[] { "CNRDRaidManager" }),
	};

	/// <summary>按号取规格。</summary>
	public static Cn115BaseGapSpec? Find(ushort opCode)
	{
		foreach (Cn115BaseGapSpec spec in All)
		{
			if (spec.OpCode == opCode)
			{
				return spec;
			}
		}
		return null;
	}
}


/// <summary>只观察、不回包的处理器：不得把「未知帧」伪装成「已实现」。</summary>
public interface IObservationOnlyHandler : IGameMessageHandler
{
}

/// <summary>基线缺口观察器：解体 → 长度核对 → 具名归因日志（不回包）。</summary>
public sealed class Cn115BaseGapHandler(Cn115BaseGapSpec spec, byte category, IProtocolLog log) : IObservationOnlyHandler
{
	private const int HexFrames = 3;

	private const int EveryNFrames = 100;

	/// <summary>全服累计：key = (category, opcode)。</summary>
	private static readonly ConcurrentDictionary<(byte, ushort), int> Counts = new();

	/// <summary>出现过的 body 长度（按号去重，用于发现形状漂移）。</summary>
	private static readonly ConcurrentDictionary<(byte, ushort), HashSet<int>> Lenses = new();

	public byte Category => category;

	public ushort OpCode => spec.OpCode;

	public Cn115BaseGapSpec Spec => spec;

	public string EntryName => spec.Name;

	public static IReadOnlyDictionary<(byte, ushort), int> Snapshot() => Counts;

	public static IReadOnlyDictionary<(byte, ushort), HashSet<int>> LengthSnapshot() => Lenses;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		try
		{
			if (frame.Length < 13)
			{
				log.Write(ProtocolLogLevel.Warn, "BASEGAP", $"op={OpCode} cat={Category} 帧短于 13B 头 len={frame.Length}", connection.ConnectionId);
				return Task.CompletedTask;
			}
			byte[]? body = null;
			string decode = "ok";
			ReadOnlySpan<byte> wire = frame.Span.Slice(13);
			if (wire.IsEmpty)
			{
				body = Array.Empty<byte>();
				decode = "empty";
			}
			else if (connection.Cn115KeyMaterial is { Length: 334 } keys)
			{
				try
				{
					body = Cn115PacketCipher.Transform(keys, OpCode, wire, encrypt: false);
				}
				catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is System.IO.InvalidDataException)
				{
					decode = ex.GetType().Name;
				}
			}
			else
			{
				decode = "no-session-key";
			}

			int n = Counts.AddOrUpdate((Category, OpCode), 1, static (_, v) => v + 1);
			bool novelLength = false;
			if (body is not null)
			{
				HashSet<int> seen = Lenses.GetOrAdd((Category, OpCode), static _ => new HashSet<int>());
				lock (seen)
				{
					novelLength = seen.Add(body.Length);
				}
				if (novelLength && spec.BodyLens.Length > 0 && Array.IndexOf(spec.BodyLens, body.Length) < 0)
				{
					log.Write(ProtocolLogLevel.Warn, "BASEGAP",
						$"op={OpCode} cat={Category} len={body.Length} 与形状推导长度 [{string.Join("/", spec.BodyLens)}] 不符（只记录）",
						connection.ConnectionId);
				}
			}

			string? typedFields = body is not null && (OpCode == 271 || OpCode == 874 || OpCode == 1476 || OpCode == 2484 || OpCode == 118 || OpCode == 119 || OpCode == 137 || OpCode == 163 || OpCode == 310 || OpCode == 332 || OpCode == 451 || OpCode == 456 || OpCode == 485 || OpCode == 503 || OpCode == 595 || OpCode == 777 || OpCode == 778 || OpCode == 785 || OpCode == 815 || OpCode == 842 || OpCode == 1028 || OpCode == 1040 || OpCode == 1097 || OpCode == 1125 || OpCode == 1286 || OpCode == 1288 || OpCode == 1318 || OpCode == 1322 || OpCode == 1396 || OpCode == 1461 || OpCode == 1488 || OpCode == 1496 || OpCode == 1504 || OpCode == 1632 || OpCode == 1645 || OpCode == 1708 || OpCode == 1726 || OpCode == 1750 || OpCode == 1757 || OpCode == 1769 || OpCode == 1770 || OpCode == 1793 || OpCode == 1809 || OpCode == 1817 || OpCode == 1829 || OpCode == 1839 || OpCode == 1844 || OpCode == 1850 || OpCode == 1873 || OpCode == 1881 || OpCode == 1892 || OpCode == 1903 || OpCode == 1904 || OpCode == 1906 || OpCode == 1929 || OpCode == 1938 || OpCode == 1965 || OpCode == 1966 || OpCode == 1978 || OpCode == 1979 || OpCode == 2093 || OpCode == 2097 || OpCode == 2101 || OpCode == 2163 || OpCode == 2285 || OpCode == 2332 || OpCode == 2363 || OpCode == 2387 || OpCode == 2403 || OpCode == 2422 || OpCode == 2425 || OpCode == 2481 || OpCode == 2153 || OpCode == 2212 || OpCode == 826) ? DescribeRequest(body, spec.Shape, OpCode) : null;
            if (OpCode == 874 && !ItemResealCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1476 && !BgmEventCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 2484 && !RaidPartyInfoCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if ((OpCode == 118 || OpCode == 119) && !UnitedServerFriendCn115.IsValidRequestFrame(frame.Span, OpCode))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 163 && !ModeRequest163Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 310 && !ItemBuyConfirm310Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 332 && !ClassChangeInfo332Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 451 && !AvatarOptionChange451Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 456 && !ItemBuyConfirm456Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 485 && !SelectionList485Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 503 && !GrowCreatureEvent503Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 595 && !CardUpgrade595Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 777 && !ClassChange777Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 778 && !AutoSkill778Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 785 && !DevelopersNote785Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 815 && !ResponsePeer815Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 842 && !ScenePlayer842Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1028 && !WeddingGift1028Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1040 && !CnrdInterface1040Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1097 && !PairPuzzle1097Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1125 && !NewYearBox1125Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1286 && !JoustInfo1286Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1288 && !DailyAttendance1288Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1318 && !WithFriendEvent1318Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1322 && !DetectiveOffice1322Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1396 && !RawTransfer1396Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1461 && !RawTransfer1461Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1488 && !RawTransfer1488Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1496 && !RawTransfer1496Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1504 && !RawTransfer1504Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1632 && !RawTransfer1632Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1645 && !EmptyTransfer1645Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1708 && !RawTransfer1708Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1726 && !RawTransfer1726Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1750 && !RawTransfer1750Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1757 && !RawTransfer1757Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1769 && !RawTransfer1769Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1770 && !RawTransfer1770Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1793 && !RawTransfer1793Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1809 && !EmptyTransfer1809Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1817 && !EmptyTransfer1817Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1829 && !RawTransfer1829Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1839 && !RawTransfer1839Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1844 && !RawTransfer1844Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1850 && !RawTransfer1850Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1873 && !RawTransfer1873Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1881 && !RawTransfer1881Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1892 && !RawTransfer1892Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1903 && !RawTransfer1903Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1904 && !RawBuffer1904Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1906 && !RawTransfer1906Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1929 && !RawTransfer1929Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1938 && !RawTransfer1938Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1965 && !RawTransfer1965Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1966 && !RawTransfer1966Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1978 && !RawTransfer1978Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 1979 && !RawTransfer1979Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 2093 && !BakalWeaponOptionCubeRequestCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 2097 && !NightMareCloisterRequestCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 2101 && !ExchangePaymentRequestCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 2163 && !SkinCloneTransferRequestCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 2285 && !SpecialContentStartRequestCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 2332 && !BestHonorCharacterSettingRequestCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 2363 && !DelezieWeaponMaterialExchangeCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 2387 && !RepresentCharacterSettingCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 2403 && !BufferRentalPartyEmployListCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 2422 && !FinalTrialStartCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 2425 && !ThousandSeasExplorationCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 2481 && !CnrdRaidEntryCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 2153 && !SpecialContentRegistrationCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 2212 && !ContentRequest2212Cn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 826 && !GuildDisplaySelectionCn115.IsValidRequestFrame(frame.Span))
                typedFields = "parse=REJECTED,reason=frame-geometry,business=OPEN";
            if (OpCode == 2282)
                typedFields = MemoryOfFeatRequestCn115.TryReadFrame(frame.Span)
                    ? "parse=ACCEPTED,body=empty,business=OPEN"
                    : "parse=REJECTED,reason=frame-geometry-or-body,business=OPEN";
            if (OpCode == 2328)
                typedFields = BleedingMineRevivalRequestCn115.TryReadFrame(frame.Span)
                    ? "parse=ACCEPTED,body=empty,business=OPEN"
                    : "parse=REJECTED,reason=frame-geometry-or-body,business=OPEN";
			bool hex = Truthy(Environment.GetEnvironmentVariable("DFO_BASEGAP_RAW"), fallback: true);
			if (n <= HexFrames || n % EveryNFrames == 0)
			{
				string raw = body is not null && hex
					? Convert.ToHexString(body.AsSpan(0, Math.Min(body.Length, 64)))
					: decode;
				log.Write(ProtocolLogLevel.Info, "FUNCTION-ENTRY",
					$"entry={spec.Name} op={OpCode} cat={Category} n={n} len={frame.Length - 13} shape={spec.Shape} " +
					$"fields={(body is null ? decode : (typedFields ?? DescribeFields(body, spec.Shape)))} decode={decode} body={raw} domains={string.Join("/", spec.Domains)}",
					connection.ConnectionId);
			}
			return Task.CompletedTask;
		}
		catch (Exception ex)
		{
			// 观察器绝不允许把连接打断。
			log.Write(ProtocolLogLevel.Warn, "BASEGAP", $"op={OpCode} cat={Category} 处理异常（已吞）：{ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			return Task.CompletedTask;
		}
	}

	/// <summary>
	/// Decode only the fields that the desktop send-point shape actually declares.
	/// A "?" shape or a variable str/buf stays opaque; this method never guesses
	/// a field that is absent from the evidence.
	/// </summary>
	private static string DescribeRequest(ReadOnlySpan<byte> body, string shape, ushort opCode)
	{
        if (opCode == 826)



        {



            if (!GuildDisplaySelectionCn115.TryRead(body, out var request) || request is null)



                return "parse=REJECTED,reason=length-or-padding,business=OPEN";



            return $"parse=ACCEPTED,rawWord0={request.RawWord0},rawWord4={request.RawWord4},business=OPEN";



        }



        if (opCode == 2212)



        {



            if (!ContentRequest2212Cn115.TryRead(body, out var request) || request is null)



                return "parse=REJECTED,reason=length-or-padding,business=OPEN";



            return $"parse=ACCEPTED,rawByte0={request.RawByte0},rawWord1={request.RawWord1},rawWord5={request.RawWord5},rawByte9={request.RawByte9},rawTail30={Convert.ToHexString(request.RawTail30)},business=OPEN";



        }



        if (opCode == 2153)



        {



            if (!SpecialContentRegistrationCn115.TryRead(body, out var request) || request is null)



                return "parse=REJECTED,reason=length-or-padding,business=OPEN";



            return $"parse=ACCEPTED,rawByte0={request.RawByte0},rawWord1={request.RawWord1},rawByte5={request.RawByte5},rawTail30={Convert.ToHexString(request.RawTail30)},business=OPEN";



        }



        if (opCode == 2481)


        {


            if (!CnrdRaidEntryCn115.TryRead(body, out var request) || request is null)


                return "parse=REJECTED,reason=length-or-padding,business=OPEN";


            return $"parse=ACCEPTED,rawByte0={request.RawByte0},rawWord1={request.RawWord1},rawWord3={request.RawWord3},rawByte5={request.RawByte5},rawWord6={request.RawWord6},rawWord10={request.RawWord10},business=OPEN";


        }


        if (opCode == 2425)


        {


            if (!ThousandSeasExplorationCn115.TryRead(body, out var request) || request is null)


                return "parse=REJECTED,reason=length-or-padding,business=OPEN";


            return $"parse=ACCEPTED,rawByte0={request.RawByte0},rawByte1={request.RawByte1},business=OPEN";


        }


        if (opCode == 2422)


        {


            if (!FinalTrialStartCn115.TryRead(body, out var request) || request is null)


                return "parse=REJECTED,reason=length-or-padding,business=OPEN";


            return $"parse=ACCEPTED,rawByte0={request.RawByte0},rawIndexBits={request.RawIndexBits},rawValueBits={request.RawValueBits},business=OPEN";


        }


        if (opCode == 2403)


        {


            if (!BufferRentalPartyEmployListCn115.TryRead(body, out var request) || request is null)


                return "parse=REJECTED,reason=length-or-padding,business=OPEN";


            return $"parse=ACCEPTED,rawByte0={request.RawByte0},rawWord1={request.RawWord1},business=OPEN";


        }


        if (opCode == 2387)

        {

            if (!RepresentCharacterSettingCn115.TryRead(body, out var request) || request is null)

                return "parse=REJECTED,reason=length-or-padding,business=OPEN";

            return $"parse=ACCEPTED,rawByte0={request.RawByte0},rawByte1={request.RawByte1},rawByte2={request.RawByte2},business=OPEN";

        }

        if (opCode == 2363)

        {

            if (!DelezieWeaponMaterialExchangeCn115.TryRead(body, out var request) || request is null)

                return "parse=REJECTED,reason=length-or-padding,business=OPEN";

            return $"parse=ACCEPTED,rawWord0={request.RawWord0},rawWord1={request.RawWord1},rawWord2={request.RawWord2},business=OPEN";

        }

        if (opCode == 2332)

        {

            if (!BestHonorCharacterSettingRequestCn115.TryRead(body, out var request) || request is null)

                return "parse=REJECTED,reason=length-or-padding,business=OPEN";

            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw2={request.Raw2},raw3={request.Raw3},raw4={request.Raw4},raw8={request.Raw8},business=OPEN";

        }

        if (opCode == 2285)

        {

            if (!SpecialContentStartRequestCn115.TryRead(body, out var request) || request is null)

                return "parse=REJECTED,reason=length-or-padding,business=OPEN";

            return $"parse=ACCEPTED,raw0={request.Raw0},raw4={request.Raw4},business=OPEN";

        }

        if (opCode == 2163)

        {

            if (!SkinCloneTransferRequestCn115.TryRead(body, out var request) || request is null)

                return "parse=REJECTED,reason=length-or-padding,business=OPEN";

            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw5={request.Raw5},raw6={request.Raw6},raw8={request.Raw8},raw12={request.Raw12},raw13={request.Raw13},raw17={request.Raw17},raw18={request.Raw18},raw20={request.Raw20},business=OPEN";

        }

        if (opCode == 2101)
        {
            if (!ExchangePaymentRequestCn115.TryRead(body, out var raw) || raw is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,logicalLength=41,rawSha256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw))},business=OPEN";
        }
        if (opCode == 2097)
        {
            if (!NightMareCloisterRequestCn115.TryRead(body, out var raw) || raw is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,logicalLength=33,rawSha256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw))},business=OPEN";
        }
        if (opCode == 2093)

        {

            if (!BakalWeaponOptionCubeRequestCn115.TryRead(body, out var request) || request is null)

                return "parse=REJECTED,reason=length-or-padding,business=OPEN";

            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw3={request.Raw3},raw7={request.Raw7},business=OPEN";

        }

        if (opCode == 1979)

        {

            if (!RawTransfer1979Cn115.TryRead(body, out var request) || request is null)

                return "parse=REJECTED,reason=length-or-padding,business=OPEN";

            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw5={request.Raw5},raw6={request.Raw6},raw8={request.Raw8},raw12={request.Raw12},raw13={request.Raw13},raw17={request.Raw17},raw18={request.Raw18},raw20={request.Raw20},business=OPEN";

        }

        if (opCode == 1978)

        {

            if (!RawTransfer1978Cn115.TryRead(body, out var request) || request is null)

                return "parse=REJECTED,reason=length-or-padding,business=OPEN";

            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw5={request.Raw5},raw6={request.Raw6},business=OPEN";

        }

        if (opCode == 1966)

        {

            if (!RawTransfer1966Cn115.TryRead(body, out var request) || request is null)

                return "parse=REJECTED,reason=length-or-padding,business=OPEN";

            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw2={request.Raw2},business=OPEN";

        }

        if (opCode == 1965)

        {

            if (!RawTransfer1965Cn115.TryRead(body, out var request) || request is null)

                return "parse=REJECTED,reason=length-or-padding,business=OPEN";

            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw5={request.Raw5},business=OPEN";

        }

        if (opCode == 1938)

        {

            if (!RawTransfer1938Cn115.TryRead(body, out var request) || request is null)

                return "parse=REJECTED,reason=length-or-padding,business=OPEN";

            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},business=OPEN";

        }

        if (opCode == 1929)

        {

            if (!RawTransfer1929Cn115.TryRead(body, out var request) || request is null)

                return "parse=REJECTED,reason=length-or-padding,business=OPEN";

            return $"parse=ACCEPTED,raw0={request.Raw0},raw4={request.Raw4},raw8={request.Raw8},raw12={request.Raw12},raw16={request.Raw16},raw20={request.Raw20},business=OPEN";

        }

        if (opCode == 1906)
        {
            if (!RawTransfer1906Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw5={request.Raw5},business=OPEN";
        }
        if (opCode == 1904)
        {
            if (!RawBuffer1904Cn115.TryRead(body, out var raw) || raw is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,logicalLength=335,rawSha256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw))},business=OPEN";
        }
        if (opCode == 1903)
        {
            if (!RawTransfer1903Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw3={request.Raw3},raw5={request.Raw5},raw7={request.Raw7},raw11={request.Raw11},business=OPEN";
        }
        if (opCode == 1892)
        {
            if (!RawTransfer1892Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},business=OPEN";
        }
        if (opCode == 1881)
        {
            if (!RawTransfer1881Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},business=OPEN";
        }
        if (opCode == 1873)
        {
            if (!RawTransfer1873Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw5={request.Raw5},raw6={request.Raw6},raw8={request.Raw8},raw10={request.Raw10},raw12={request.Raw12},raw14={request.Raw14},raw16={request.Raw16},raw18={request.Raw18},raw20={request.Raw20},raw22={request.Raw22},raw23={request.Raw23},raw24={request.Raw24},raw25={request.Raw25},raw26={request.Raw26},raw27={request.Raw27},raw28={request.Raw28},raw29={request.Raw29},raw30={request.Raw30},raw31={request.Raw31},raw32={request.Raw32},business=OPEN";
        }
        if (opCode == 1850)
        {
            if (!RawTransfer1850Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},business=OPEN";
        }
        if (opCode == 1844)
        {
            if (!RawTransfer1844Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw4={request.Raw4},raw5={request.Raw5},raw9={request.Raw9},business=OPEN";
        }
        if (opCode == 1839)
        {
            if (!RawTransfer1839Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},business=OPEN";
        }
        if (opCode == 1829)
        {
            if (!RawTransfer1829Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw2={request.Raw2},raw3={request.Raw3},raw7={request.Raw7},raw11={request.Raw11},business=OPEN";
        }
        if (opCode == 1817)
            return EmptyTransfer1817Cn115.TryRead(body)
                ? "parse=ACCEPTED,logicalLength=0,business=OPEN"
                : "parse=REJECTED,reason=nonempty-body,business=OPEN";
        if (opCode == 1809)
            return EmptyTransfer1809Cn115.TryRead(body)
                ? "parse=ACCEPTED,logicalLength=0,business=OPEN"
                : "parse=REJECTED,reason=nonempty-body,business=OPEN";
        if (opCode == 1793)
        {
            if (!RawTransfer1793Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw2={request.Raw2},raw3={request.Raw3},raw4={request.Raw4},business=OPEN";
        }
        if (opCode == 1770)
        {
            if (!RawTransfer1770Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw2={request.Raw2},raw3={request.Raw3},raw4={request.Raw4},business=OPEN";
        }
        if (opCode == 1769)
        {
            if (!RawTransfer1769Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw2={request.Raw2},raw3={request.Raw3},business=OPEN";
        }
        if (opCode == 1757)
        {
            if (!RawTransfer1757Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},business=OPEN";
        }
        if (opCode == 1750)
        {
            if (!RawTransfer1750Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw2={request.Raw2},raw6={request.Raw6},business=OPEN";
        }
        if (opCode == 1726)
        {
            if (!RawTransfer1726Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw2={request.Raw2},raw4={request.Raw4},business=OPEN";
        }
        if (opCode == 1708)
        {
            if (!RawTransfer1708Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw2={request.Raw2},raw3={request.Raw3},business=OPEN";
        }
        if (opCode == 1645)
            return EmptyTransfer1645Cn115.TryRead(body)
                ? "parse=ACCEPTED,logicalLength=0,business=OPEN"
                : "parse=REJECTED,reason=nonempty-body,business=OPEN";
        if (opCode == 1632)
        {
            if (!RawTransfer1632Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw5={request.Raw5},business=OPEN";
        }
        if (opCode == 1504)
        {
            if (!RawTransfer1504Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},raw5={request.Raw5},business=OPEN";
        }
        if (opCode == 1496)
        {
            if (!RawTransfer1496Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},raw1={request.Raw1},business=OPEN";
        }
        if (opCode == 1488)
        {
            if (!RawTransfer1488Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,prefixRawU8={request.PrefixRawU8},slot0RawU32At0={request.Slot0RawU32At0},slot0RawU32At4={request.Slot0RawU32At4},slot0RawU8At8={request.Slot0RawU8At8},slot0RawTail9={request.Slot0RawTail9},slot1RawU32At0={request.Slot1RawU32At0},slot1RawU32At4={request.Slot1RawU32At4},slot1RawU8At8={request.Slot1RawU8At8},slot1RawTail9={request.Slot1RawTail9},slot2RawU32At0={request.Slot2RawU32At0},slot2RawU32At4={request.Slot2RawU32At4},slot2RawU8At8={request.Slot2RawU8At8},slot2RawTail9={request.Slot2RawTail9},slot3RawU32At0={request.Slot3RawU32At0},slot3RawU32At4={request.Slot3RawU32At4},slot3RawU8At8={request.Slot3RawU8At8},slot3RawTail9={request.Slot3RawTail9},slot4RawU32At0={request.Slot4RawU32At0},slot4RawU32At4={request.Slot4RawU32At4},slot4RawU8At8={request.Slot4RawU8At8},slot4RawTail9={request.Slot4RawTail9},slot5RawU32At0={request.Slot5RawU32At0},slot5RawU32At4={request.Slot5RawU32At4},slot5RawU8At8={request.Slot5RawU8At8},slot5RawTail9={request.Slot5RawTail9},slot6RawU32At0={request.Slot6RawU32At0},slot6RawU32At4={request.Slot6RawU32At4},slot6RawU8At8={request.Slot6RawU8At8},slot6RawTail9={request.Slot6RawTail9},slot7RawU32At0={request.Slot7RawU32At0},slot7RawU32At4={request.Slot7RawU32At4},slot7RawU8At8={request.Slot7RawU8At8},slot7RawTail9={request.Slot7RawTail9},business=OPEN";
        }
        if (opCode == 1461)
        {
            if (!RawTransfer1461Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,raw0={request.Raw0},business=OPEN";
        }
        if (opCode == 1396)
        {
            if (!RawTransfer1396Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,logicalLength={request.LogicalLength},leadingBytes={request.LeadingRawBytes.Length},firstU16={request.FirstU16},selectorU8={request.SelectorU8},dwords={string.Join("/", request.RawDwords)},field31U16={request.Field31U16},field33U16={request.Field33U16},tailU8={request.TailU8},extensionBytes={request.ExtensionRawBytes.Length},business=OPEN";
        }
        if (opCode == 1322)
        {
            if (!DetectiveOffice1322Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,byte0={request.Byte0},dword1={request.Dword1},dword5={request.Dword5},dword9={request.Dword9},business=OPEN";
        }
        if (opCode == 1318)
        {
            if (!WithFriendEvent1318Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,byte0={request.Byte0},business=OPEN";
        }
        if (opCode == 1288)
        {
            if (!DailyAttendance1288Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,byte0={request.Byte0},dword1={request.Dword1},dword5={request.Dword5},byte9={request.Byte9},business=OPEN";
        }
        if (opCode == 1286)
        {
            if (!JoustInfo1286Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,byte0={request.Byte0},byte1={request.Byte1},dword2={request.Dword2},dword6={request.Dword6},business=OPEN";
        }
        if (opCode == 1125)
        {
            if (!NewYearBox1125Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,byte0={request.Byte0},dword1={request.Dword1},dword5={request.Dword5},business=OPEN";
        }
		if (opCode == 271)
		{
			var request = EmancipateEnchantCn115.ParseRequest(body);
			return $"sourceSlot={request.SourceSlot},sourceItem={request.SourceItem},targetSlot={request.TargetSlot},targetItem={request.TargetItem},mode={request.Mode},tailWord={request.TailWord},tailDword={request.TailDword},tailBuffer={request.TailBuffer},business=OPEN";
		}
		if (opCode == 874)
		{
			if (!ItemResealCn115.TryRead(body, out var request) || request is null)
				return "parse=REJECTED,reason=length-or-padding,business=OPEN";
			return $"parse=ACCEPTED,inventorySpace={request.InventorySpace},inventorySlot={request.InventorySlot},itemId={request.ItemId},materialSlot={request.MaterialSlot},tail={request.TailByte},defaultMaterialMode={request.IsDefaultMaterialMode},business=OPEN";
		}
		if (opCode == 1476)
		{
			if (!BgmEventCn115.TryRead(body, out var request) || request is null)
				return "parse=REJECTED,reason=length-or-padding,business=OPEN";
			return $"parse=ACCEPTED,voteValue={request.VoteValue},business=OPEN";
		}
        if (opCode == 1097)
        {
            if (!PairPuzzle1097Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,byte0={request.Byte0},word1={request.Word1},business=OPEN";
        }
        if (opCode == 1040)
        {
            if (!CnrdInterface1040Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,byte0={request.Byte0},byte1={request.Byte1},word2={request.Word2},dword4={request.Dword4},byte8={request.Byte8},word9={request.Word9},dword11={request.Dword11},business=OPEN";
        }
        if (opCode == 1028)
        {
            if (!WeddingGift1028Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=string-length-nul-or-padding,business=OPEN";
            return $"parse=ACCEPTED,dword0={request.Dword0},dword4={request.Dword4},textBytes={request.TextByteLength},business=OPEN";
        }
        if (opCode == 842)
        {
            if (!ScenePlayer842Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=string-length-nul-or-padding,business=OPEN";
            return $"parse=ACCEPTED,textBytes={request.TextByteLength},trailing={request.TrailingValue},business=OPEN";
        }
        if (opCode == 815)
        {
            if (!ResponsePeer815Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=string-length-nul-or-padding,business=OPEN";
            return $"parse=ACCEPTED,byte0={request.Byte0},word1={request.Word1},byte3={request.Byte3},textBytes={request.TextByteLength},business=OPEN";
        }
        if (opCode == 785)
        {
            if (!DevelopersNote785Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=string-length-nul-or-padding,business=OPEN";
            return $"parse=ACCEPTED,textBytes={request.ByteLength},business=OPEN";
        }
		if (opCode == 778)
        {
            if (!AutoSkill778Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-flag-or-reserved,business=OPEN";
            return $"parse=ACCEPTED,byte0={request.RawByte0},dword1={request.Dword1},dword5={request.Dword5},flag9={request.Flag9},dword10={request.Dword10},business=OPEN";
        }
		if (opCode == 777)
        {
            if (!ClassChange777Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-variant-or-padding,business=OPEN";
            return $"parse=ACCEPTED,byte0={request.RawByte0},byte1={request.RawByte1},variant={request.Variant},business=OPEN";
        }
		if (opCode == 595)
        {
            if (!CardUpgrade595Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=mode-count-reserved-length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,targetWord={request.TargetWord},count={request.Count},materialWords={string.Join("/", request.MaterialWords)},business=OPEN";
        }
		if (opCode == 503)
		{
			return GrowCreatureEvent503Cn115.IsValidRequest(body)
				? "parse=ACCEPTED,logicalLength=0,business=OPEN"
				: "parse=REJECTED,reason=nonempty-body,business=OPEN";
		}
		if (opCode == 485)
        {
            if (!SelectionList485Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=header-count-reserved-length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,mode={request.Mode},count={request.Count},values={Convert.ToHexString(request.RawValues)},business=OPEN";
        }
		if (opCode == 456)
        {
            if (!ItemBuyConfirm456Cn115.TryRead(body, out var request) || request is null)
                return "parse=REJECTED,reason=length-or-padding,business=OPEN";
            return $"parse=ACCEPTED,dword0={request.Dword0},dword4={request.Dword4},business=OPEN";
        }
		if (opCode == 451)
		{
			if (!AvatarOptionChange451Cn115.TryRead(body, out var request) || request is null)
				return "parse=REJECTED,reason=length-or-padding,business=OPEN";
			return $"parse=ACCEPTED,word0={request.Word0},dword2={request.Dword2},word6={request.Word6},word8={request.Word8},dword10={request.Dword10},byte14={request.Byte14},business=OPEN";
		}
		if (opCode == 332)
		{
			return ClassChangeInfo332Cn115.IsValidRequest(body)
				? "parse=ACCEPTED,logicalLength=0,business=OPEN"
				: "parse=REJECTED,reason=nonempty-body,business=OPEN";
		}
		if (opCode == 310)
		{
			if (!ItemBuyConfirm310Cn115.TryRead(body, out var request) || request is null)
				return "parse=REJECTED,reason=length-or-padding,business=OPEN";
			return $"parse=ACCEPTED,rawSelector={request.RawSelector},rawValue={request.RawValue},business=OPEN";
		}
		if (opCode == 163)
		{
			return ModeRequest163Cn115.IsValidEmptyRequest(body)
				? "parse=ACCEPTED,logicalLength=0,business=OPEN"
				: "parse=REJECTED,reason=nonempty-or-padding,business=OPEN";
		}
		if (opCode == 137)
		{
			if (!ReportConfirmCn115.TryRead(body, out var request) || request is null)
				return "parse=REJECTED,reason=sender-layout-or-padding,business=OPEN";
			return $"parse=ACCEPTED,rawType={request.RawType},selector={request.RawSelector},candidates={request.Candidates.Length},business=OPEN";
		}
		if (opCode == 118 || opCode == 119)
		{
			if (!UnitedServerFriendCn115.TryRead(body, out var request) || request is null)
				return "parse=REJECTED,reason=length-or-padding,business=OPEN";
			return $"parse=ACCEPTED,firstStringBytes={request.FirstStringBytes.Length},selector={request.Selector},secondStringBytes={request.SecondStringBytes.Length},business=OPEN";
		}
		if (opCode == 2484)
		{
			if (!RaidPartyInfoCn115.TryRead(body, out var request) || request is null)
				return "parse=REJECTED,reason=length-or-padding,business=OPEN";
			return $"parse=ACCEPTED,rawPrefix={request.RawPrefix},block17={Convert.ToHexString(request.Block17)},block30={Convert.ToHexString(request.Block30)},business=OPEN";
		}
		return DescribeFields(body, shape);
	}
	private static string DescribeFields(ReadOnlySpan<byte> body, string shape)
	{
		string[] tokens = shape.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		var text = new List<string>(tokens.Length);
		int offset = 0;
		foreach (string token in tokens)
		{
			switch (token)
			{
				case "u8" when offset + 1 <= body.Length:
					text.Add("u8=" + body[offset]);
					offset += 1;
					break;
				case "u16" when offset + 2 <= body.Length:
					text.Add("u16=" + BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(offset, 2)));
					offset += 2;
					break;
				case "u32" when offset + 4 <= body.Length:
					text.Add("u32=" + BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset, 4)));
					offset += 4;
					break;
				case "u64" when offset + 8 <= body.Length:
					text.Add("u64=" + BinaryPrimitives.ReadUInt64LittleEndian(body.Slice(offset, 8)));
					offset += 8;
					break;
				case "str":
					text.Add("str@" + offset + "+" + (body.Length - offset));
					offset = body.Length;
					break;
				case "buf":
					text.Add("buf@" + offset + "+" + (body.Length - offset));
					offset = body.Length;
					break;
				case "?":
					text.Add("?@" + offset + "+" + (body.Length - offset));
					offset = body.Length;
					break;
				default:
					text.Add(token + "@" + offset);
					offset = body.Length;
					break;
			}
		}
		return text.Count == 0 ? "empty" : string.Join(",", text);
	}

	internal static bool Truthy(string? value, bool fallback)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return fallback;
		}
		return value.Trim().ToLowerInvariant() switch
		{
			"0" or "false" or "no" or "off" => false,
			_ => true
		};
	}
}

/// <summary>基线缺口族的装配点：由 Cn115SocialFamilyRegistration.Attach 尾部追加。</summary>
public static class Cn115BaselineGapRegistration
{
	private const string FamilyVariable = "DFO_BASEGAP";

	private static readonly object Gate = new object();

	/// <summary>已装配的处理器（自测/GM 读；每代覆盖）。</summary>
	public static IReadOnlyList<Cn115BaseGapHandler> Handlers { get; private set; } = Array.Empty<Cn115BaseGapHandler>();

	public static IReadOnlyList<IGameMessageHandler> AttachBaselineOnly(IProtocolLog? log, IEnumerable<IGameMessageHandler> existing)
	{
		ArgumentNullException.ThrowIfNull(existing);
		List<IGameMessageHandler> all = new List<IGameMessageHandler>(existing);
		if (log is null)
		{
			return all;
		}
		lock (Gate)
		{
			if (!Cn115BaseGapHandler.Truthy(Environment.GetEnvironmentVariable(FamilyVariable), fallback: true))
			{
				log.Write(ProtocolLogLevel.Info, "BASEGAP", $"{FamilyVariable}=0：基线缺口族不装配", null);
				return all;
			}
			// category 0/2 尚无取证，不再默认预占；研究时可显式打开 DFO_BASEGAP_ALL。
			bool allCategories = Cn115BaseGapHandler.Truthy(Environment.GetEnvironmentVariable("DFO_BASEGAP_ALL"), fallback: false);
			byte[] categories = allCategories ? new byte[] { 1, 0, 2 } : new byte[] { 1 };
			HashSet<(byte, ushort)> used = all.Select(static h => (h.Category, h.OpCode)).ToHashSet();
			List<Cn115BaseGapHandler> built = new List<Cn115BaseGapHandler>();
			int skipped = 0;
			foreach (Cn115BaseGapSpec spec in Cn115BaseGapSpecs.All)
			{
				bool any = false;
				foreach (byte cat in categories)
				{
					if (!used.Add((cat, spec.OpCode)))
					{
						continue;
					}
					Cn115BaseGapHandler handler = new Cn115BaseGapHandler(spec, cat, log);
					all.Add(handler);
					built.Add(handler);
					any = true;
				}
				if (!any)
				{
					skipped++;
					log.Write(ProtocolLogLevel.Warn, "BASEGAP", $"[wire] op={spec.OpCode} skipped reason=opcode-occupied", null);
				}
			}
			if (built.Count > 0)
			{
				Handlers = built;
			}
			log.Write(ProtocolLogLevel.Info, "FUNCTION-ENTRY",
				$"85 号功能入口解析器装配完成：opcodes={Cn115BaseGapSpecs.All.Length} handlers={built.Count} skipped={skipped} " +
				$"categories={(allCategories ? "1,0,2" : "1")} response=无（形状来自发送点，业务语义未取证）",
				null);
			return all;
		}
	}

	/// <summary>兼容组合入口：基线观察族 + mainmission 族（两者开关互不影响）。</summary>
	public static IReadOnlyList<IGameMessageHandler> Attach(IProtocolLog? log, IEnumerable<IGameMessageHandler> existing)
		=> Cn115MainMissionRegistration.Attach(log, AttachBaselineOnly(log, existing));
}


