using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// [expert town potion] —— 城镇药水（土罐的移动速度药水 490711012 / 490711260 等）。
///
/// PVF 依据（E3，原文见 work/evidence/claypot/）：
///   stackable/cash/chn_490711012.stk / chn_490711260.stk
///     [stackable type] `[expert town potion]` 0
///     [action usable place] `[village]` `[seria room]` `[dont use assult]`
///     [cooltime group] 490711012 / 490711260     [cooltime maintenance] 1 1 1
///   这两件道具没有 [action type]、没有 [package data]、没有 [stat change]、
///   没有 [hp recovery]/[mp recovery]/[active status recovery]，也没有 [usable period]。
///   同型对照 stackable/10092001/10092885.stk（[遗]远古精灵的秘药）同样是"零效果段"。
///
/// 结论：这一类的移动速度/城镇增益由客户端按 [stackable type] 本地施加，
///   服务端没有可执行的效果数据，也不存在服务端 buff 通道（DB 的 character_buff_item 无代码引用且为空表）。
///   因此本类只做"允许 + 校验 + 交给既有扣减流水线"，效果由客户端 PVF 自行表现。
///   这与既有 [stat change] 药水路径一致（Cn115StackableUseHandler 日志原文 "client PVF effect acknowledged"）。
///
/// 只接受"窄形状"：任何需要额外语义的段（[action type] 疲劳药水、[package data] 礼包、
///   [total usable count] 每日次数、[need material] 购买、[stat change] 属性药水）都返回 false，
///   由原流程继续按旧行为拒绝，不猜测语义。
/// </summary>
public static class Cn115TownMovePotion
{
	public const string Type = "[expert town potion]";

	public const string Village = "[village]";

	public const string SeriaRoom = "[seria room]";

	public const string Dungeon = "[dungeon]";

	public const string NoAssault = "[dont use assult]";

	/// <summary>本类替宿主消化的段（宿主 UnhandledSections 白名单钩子）。</summary>
	private static readonly HashSet<string> Tags = new HashSet<string>(StringComparer.Ordinal) { "[cooltime maintenance]" };

	/// <summary>
	/// 允许出现的段全集 —— 必须逐段命中，任何多出来的段都返回 false（交回原流程按旧行为拒绝）。
	/// 这份清单是 490711012 / 490711260 的实测段全集（PVF 缓存原文），
	/// 目的是**不误吃**同型的其它语义道具：
	///   冒险家名望指导书（10015071）带 [cool time]/[stack limit]/[item category]/[item group name]，
	///   其名望是服务端按 item id 硬编码的数值，若被当成 ConsumeOnly 会"扣了不给"；
	///   [遗]远古精灵的秘药（10092885）带 [usable period]/[need material]/[maximum level]。
	/// 这些一律落到 false。
	/// </summary>
	private static readonly HashSet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
	{
		"[name]", "[explain]", "[flavor text]", "[grade]", "[rarity]", "[usable job]", "[attach type]", "[minimum level]",
		"[icon]", "[field image]", "[stackable type]", "[move wav]", "[cooltime group]", "[cooltime maintenance]",
		"[action usable place]", "[cerashop detail info template]", "[expiration date]"
	};

	private static readonly HashSet<string> Places = new HashSet<string>(StringComparer.Ordinal) { Village, SeriaRoom, Dungeon, NoAssault };

	public static bool Handles(string tag)
	{
		return Tags.Contains(tag);
	}

	/// <summary>
	/// 判定是否属于"只需扣减 + 客户端表现"的城镇药水。形状不符返回 false（原流程照旧拒绝）。
	/// 语法有歧义时抛 InvalidDataException（由宿主 catch 转失败帧，物品不扣）。
	/// </summary>
	public static bool IsConsumeOnly(PvfContentRecord item, PvfConsumableRules.Rule rule)
	{
		if (rule.Type != Type)
		{
			return false;
		}
		if (rule.Package.Length != 0 || (object)rule.Hp != null || (object)rule.Mp != null || (object)rule.Cure != null || (object)rule.Sanity != null || rule.Dungeons.Length != 0)
		{
			return false;
		}
		foreach (string name in item.Sections.EnumerateObject().Select((JsonProperty p) => p.Name))
		{
			if (!Allowed.Contains(name))
			{
				return false;
			}
		}
		foreach (string place in Strings(item, "[action usable place]"))
		{
			if (!Places.Contains(place))
			{
				throw new InvalidDataException("Unverified town potion usable place: " + place);
			}
		}
		// [cooltime maintenance] 1 1 1 的语义无据，本类只当作"已消化"的元数据，不解析、不据此设服务端冷却。
		return true;
	}

	/// <summary>
	/// 使用前的场景校验。任何一条不满足都抛 InvalidDataException（宿主转失败帧，物品不扣）。
	/// 场景 [village]/[seria room] 的主体判定由宿主既有的 [action usable place] 分支完成，这里只补
	/// 宿主未覆盖的 [dont use assult]（突袭战禁用）。
	/// [maximum level] 上限目前由 Allowed 白名单挡在门外（带该段的道具直接 false），
	/// 这里的等级判断是白名单万一放宽时的兜底。
	/// </summary>
	public static void Enforce(GameConnectionState connection, CharacterRecord character, PvfContentRecord item)
	{
		string[] places = Strings(item, "[action usable place]");
		if (places.Contains(NoAssault) && connection.QuestAdventure?.Assault != null)
		{
			throw new InvalidDataException("Town potion cannot be used in an assault battle");
		}
		int maximumLevel = Number(item, "[maximum level]", 0);
		if (maximumLevel != 0 && character.Level > maximumLevel)
		{
			throw new InvalidDataException("Town potion maximum level " + maximumLevel + " exceeded");
		}
	}

	private static string[] Strings(PvfContentRecord item, string tag)
	{
		if (!item.Sections.TryGetProperty(tag, out JsonElement value))
		{
			return Array.Empty<string>();
		}
		if (value.ValueKind != JsonValueKind.Array)
		{
			throw new InvalidDataException("Invalid town potion section: " + tag);
		}
		return value.EnumerateArray().SelectMany((JsonElement group) => group.EnumerateArray()).Select(delegate(JsonElement v)
		{
			if (v.ValueKind != JsonValueKind.String)
			{
				throw new InvalidDataException("Invalid town potion value: " + tag);
			}
			return v.GetString();
		}).ToArray();
	}

	private static int Number(PvfContentRecord item, string tag, int fallback)
	{
		if (!item.Sections.TryGetProperty(tag, out JsonElement value))
		{
			return fallback;
		}
		if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 1 || value[0].ValueKind != JsonValueKind.Array)
		{
			throw new InvalidDataException("Ambiguous town potion " + tag);
		}
		JsonElement[] array = value[0].EnumerateArray().ToArray();
		if (array.Length == 0)
		{
			return fallback;
		}
		if (array.Length != 1 || array[0].ValueKind != JsonValueKind.Number || !array[0].TryGetInt32(out var parsed) || parsed < 0)
		{
			throw new InvalidDataException("Invalid town potion " + tag);
		}
		return parsed;
	}
}
