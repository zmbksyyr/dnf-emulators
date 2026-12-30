using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 2791 SurpriseReward / 2938 Special_Delivery_New 的脚本模型与解析器（56.2.17 / 国服 PVF）。
///
/// 证据（PVF 原文，MCP read_file 全文）：
///
/// 2791 `Live/Event/Chn/2026/0423_SurpriseReward/SurpriseReward.cos`：
///   [control panel] `chn_mission_base_event` `integrated`
///   [mail title] `chn_Surprise_Gift_title`
///   [mail message] `chn_Surprise_Gift_mail`
///   [play time tracker] 60
///   [daily mission]  → [mission info] x1  ([type] `Clear Dungeon` [goal] 10 [reward] 490041778 1 [condition] `==` 100005014)
///   [weekly mission] → [mission info] x2  (`Use Fatigue` 100 → 490041776 1 / `Play Time` 30 → 490041777 1)
///   [accum mission]  → [mission info] x3  (`Daily Login` 1/5/15 → 490041771 / 490041779 / 490041780)
///   [xui path] `Live/Event/Chn/2026/0423_SurpriseReward/UI/main.xui`
///   注意：文件里没有 [db table name] / [event period] / [level limit]，所以 edition 由本实现自行铸造
///   （见 Cn115RoutineActivities.Edition），周期与等级下限一律不从脚本杜撰。
///
/// 2938 `Live/Event/Chn/Routine_Event/Special_Delivery_New/SpecialDelivery.cos`（全文 322 字节，2 行）：
///   [main xui path] `Live/Event/Chn/Routine_Event/Special_Delivery_New/main.xui`
///   [confirm xui path] `Live/Event/Chn/Routine_Event/Special_Delivery_New/confirm.xui`
///   **没有任何 mission / reward / mail / period 段** —— 即奖励清单不在这个脚本里（也不在 PVF 任何一处，
///   见交付说明）。因此这里只解析两个 xui 路径，绝不编造奖励。
///
/// 解析器铁律：结构不合规就抛 InvalidDataException（由调用方吞成 null = 「无脚本」），
/// 但**不认识的顶层段**只记录到 Ignored（不静默丢弃、也不因此失败）。
/// </summary>
public sealed record PvfRoutineMission(
	int Group,
	int Id,
	string Type,
	int Goal,
	string Title,
	string Explain,
	string Hint,
	ActivityRewardItem[] Rewards,
	int[] Conditions);

/// <summary>missions 型脚本（2791 这类 [control panel] `chn_mission_base_event` 面板）。</summary>
public sealed record PvfRoutineActivityScript(
	int Event,
	string Edition,
	string Path,
	string Panel,
	string PanelMode,
	string MailTitle,
	string MailMessage,
	int PlayTimeTracker,
	string Xui,
	PvfRoutineMission[] Missions,
	string[] Ignored)
{
	public bool HasMissions => Missions.Length > 0;

	public PvfRoutineMission? Find(int group, int id)
	{
		return Missions.FirstOrDefault((PvfRoutineMission m) => m.Group == group && m.Id == id);
	}

	public PvfRoutineMission[] Group(int group)
	{
		return Missions.Where((PvfRoutineMission m) => m.Group == group).ToArray();
	}
}

/// <summary>xui-only 脚本（2938 这类面板完全由客户端绘制、无服务端数据的活动）。</summary>
public sealed record PvfRoutineDeliveryScript(
	int Event,
	string Edition,
	string Path,
	string MainXui,
	string ConfirmXui)
{
	/// <summary>PVF 里没有奖励段 —— 奖励清单必须由运营配置，不在脚本里。</summary>
	public bool HasRewards => false;

	public string Missing => "PVF 2938 只有 [main xui path] / [confirm xui path]，无 mission/reward/mail/period 段：奖励清单不在 PVF";
}

/// <summary>两个活动的脚本文本集合（任一为 null 表示该活动在本 PVF 里没有可用脚本）。</summary>
public sealed record PvfRoutineActivityScripts(
	PvfRoutineActivityScript? Surprise,
	PvfRoutineDeliveryScript? Delivery)
{
	public const int SurpriseEvent = 2791;

	public const int DeliveryEvent = 2938;

	public static PvfRoutineActivityScripts Empty { get; } = new PvfRoutineActivityScripts(null, null);

	public bool Has(int eventId)
	{
		return eventId switch
		{
			SurpriseEvent => Surprise != null,
			DeliveryEvent => Delivery != null,
			_ => false,
		};
	}
}

public static class PvfRoutineActivityParser
{
	/// <summary>[daily mission] / [weekly mission] / [accum mission] 的组号。</summary>
	public const int DailyGroup = 0;

	public const int WeeklyGroup = 1;

	public const int AccumGroup = 2;

	private const int MaximumSpecId = 254;

	private const int MaximumGoal = 32767;

	/// <summary>解析 2791 这类 mission 面板脚本。</summary>
	public static PvfRoutineActivityScript Missions(int eventId, string edition, string path, IReadOnlyList<PvfToken> tokens, Func<string, string?> findString)
	{
		if (tokens == null || tokens.Count == 0)
		{
			throw new InvalidDataException($"routine event {eventId} script is empty");
		}
		string panel = "";
		string mode = "";
		string mailTitle = "";
		string mailMessage = "";
		int playTimeTracker = 0;
		string xui = "";
		List<PvfRoutineMission> missions = new List<PvfRoutineMission>();
		List<string> ignored = new List<string>();
		int i = 0;
		while (i < tokens.Count)
		{
			string label = tokens[i].Label;
			switch (label)
			{
			case "control panel":
				panel = Text(tokens, i + 1);
				mode = Text(tokens, i + 2);
				i += 3;
				break;
			case "mail title":
				mailTitle = Text(tokens, i + 1);
				i += 2;
				break;
			case "mail message":
				mailMessage = Text(tokens, i + 1);
				i += 2;
				break;
			case "play time tracker":
				playTimeTracker = Integer(tokens, i + 1, "play time tracker");
				i += 2;
				break;
			case "xui path":
				xui = Text(tokens, i + 1);
				i += 2;
				break;
			case "daily mission":
				i = Group(tokens, i, "/daily mission", DailyGroup, missions, findString);
				break;
			case "weekly mission":
				i = Group(tokens, i, "/weekly mission", WeeklyGroup, missions, findString);
				break;
			case "accum mission":
				i = Group(tokens, i, "/accum mission", AccumGroup, missions, findString);
				break;
			case null:
				i++;
				break;
			default:
				// `/xxx` 关闭标签在组内已消费；剩余未知段只登记，不失败。
				if (label == null || !label.StartsWith('/'))
				{
					ignored.Add(label ?? "");
				}
				i++;
				break;
			}
		}
		if (missions.Count == 0)
		{
			throw new InvalidDataException($"routine event {eventId} has no [mission info]");
		}
		if (missions.Select((PvfRoutineMission m) => (m.Group, m.Id)).Distinct().Count() != missions.Count)
		{
			throw new InvalidDataException($"routine event {eventId} repeats a mission id inside one group");
		}
		return new PvfRoutineActivityScript(
			eventId,
			edition,
			path,
			panel,
			mode,
			mailTitle,
			mailMessage,
			playTimeTracker,
			xui,
			missions.OrderBy((PvfRoutineMission m) => m.Group).ThenBy((PvfRoutineMission m) => m.Id).ToArray(),
			ignored.Distinct().ToArray());
	}

	/// <summary>解析 2938 这类只有 xui 路径的脚本。</summary>
	public static PvfRoutineDeliveryScript Delivery(int eventId, string edition, string path, IReadOnlyList<PvfToken> tokens)
	{
		if (tokens == null || tokens.Count == 0)
		{
			throw new InvalidDataException($"routine event {eventId} script is empty");
		}
		string main = "";
		string confirm = "";
		int i = 0;
		while (i < tokens.Count)
		{
			string label = tokens[i].Label;
			switch (label)
			{
			case "main xui path":
				main = Text(tokens, i + 1);
				i += 2;
				break;
			case "confirm xui path":
				confirm = Text(tokens, i + 1);
				i += 2;
				break;
			default:
				i++;
				break;
			}
		}
		if (main.Length == 0 && confirm.Length == 0)
		{
			throw new InvalidDataException($"routine event {eventId} has no xui path");
		}
		return new PvfRoutineDeliveryScript(eventId, edition, path, main, confirm);
	}

	private static int Group(IReadOnlyList<PvfToken> tokens, int open, string close, int group, List<PvfRoutineMission> missions, Func<string, string?> findString)
	{
		int i = open + 1;
		while (i < tokens.Count)
		{
			string label = tokens[i].Label;
			if (label == close)
			{
				return i + 1;
			}
			if (label == "mission info")
			{
				int end = Close(tokens, i, "/mission info");
				missions.Add(Mission(tokens, i + 1, end, group, findString));
				i = end + 1;
				continue;
			}
			i++;
		}
		throw new InvalidDataException("Unclosed routine mission group, expected [" + close + "]");
	}

	private static PvfRoutineMission Mission(IReadOnlyList<PvfToken> tokens, int start, int end, int group, Func<string, string?> findString)
	{
		int id = -1;
		int goal = 0;
		string type = "";
		string title = "";
		string explain = "";
		string hint = "";
		List<ActivityRewardItem> rewards = new List<ActivityRewardItem>();
		List<int> conditions = new List<int>();
		for (int i = start; i < end; i++)
		{
			string label = tokens[i].Label;
			switch (label)
			{
			case "id":
				id = Integer(tokens, i + 1, "mission id");
				break;
			case "type":
				type = Word(tokens, i + 1);
				break;
			case "goal":
				goal = Integer(tokens, i + 1, "mission goal");
				break;
			case "mission title":
				title = String(tokens, i + 1, findString);
				break;
			case "mission explain":
				explain = String(tokens, i + 1, findString);
				break;
			case "mission hint":
				hint = String(tokens, i + 1, findString);
				break;
			case "reward":
				rewards.Add(Reward(tokens, i + 1));
				break;
			case "condition":
				conditions.AddRange(Condition(tokens, i, "/condition"));
				break;
			case null:
				break;
			default:
				break;
			}
		}
		if (id < 0 || id > MaximumSpecId)
		{
			// 客户端面板按 byte 存 spec/任务号（见 SpecEventCn115.Entry 的 (byte) 写入），越界无法表示。
			throw new InvalidDataException($"routine mission {group}:{id} id out of 0..{MaximumSpecId}");
		}
		if (goal <= 0 || goal > MaximumGoal)
		{
			throw new InvalidDataException($"routine mission {group}:{id} goal out of range");
		}
		if (type.Length == 0)
		{
			throw new InvalidDataException($"routine mission {group}:{id} has no [type]");
		}
		if (rewards.Count == 0)
		{
			throw new InvalidDataException($"routine mission {group}:{id} has no [reward]");
		}
		return new PvfRoutineMission(group, id, type, goal, title, explain, hint, rewards.ToArray(), conditions.Distinct().Order().ToArray());
	}

	private static ActivityRewardItem Reward(IReadOnlyList<PvfToken> tokens, int at)
	{
		int item = Integer(tokens, at, "reward item");
		int count = Integer(tokens, at + 1, "reward count");
		if (item <= 0 || count <= 0)
		{
			throw new InvalidDataException("routine reward rows need a positive item and count");
		}
		return new ActivityRewardItem((uint)item, (uint)count);
	}

	private static int[] Condition(IReadOnlyList<PvfToken> tokens, int at, string close)
	{
		List<int> list = new List<int>();
		for (int i = at + 1; i < tokens.Count && tokens[i].Label != close; i++)
		{
			if (tokens[i].Label != null)
			{
				throw new InvalidDataException("Unclosed routine mission condition");
			}
			if (tokens[i].IsInteger)
			{
				list.Add(tokens[i].Bits);
				continue;
			}
			string text = tokens[i].Text?.Trim();
			if (text != "==")
			{
				throw new InvalidDataException("Unsupported routine mission condition operator '" + text + "'");
			}
		}
		return list.ToArray();
	}

	private static int Close(IReadOnlyList<PvfToken> tokens, int open, string close)
	{
		for (int i = open + 1; i < tokens.Count; i++)
		{
			if (tokens[i].Label == close)
			{
				return i;
			}
		}
		throw new InvalidDataException("Unclosed routine mission block, expected [" + close + "]");
	}

	private static string Text(IReadOnlyList<PvfToken> tokens, int at)
	{
		if (at >= tokens.Count)
		{
			return "";
		}
		PvfToken token = tokens[at];
		if (token.Label != null)
		{
			return "";
		}
		if (token.IsInteger)
		{
			return token.Bits.ToString(CultureInfo.InvariantCulture);
		}
		return token.Text?.Trim() ?? "";
	}

	private static string Word(IReadOnlyList<PvfToken> tokens, int at)
	{
		return Text(tokens, at).ToLowerInvariant();
	}

	private static string String(IReadOnlyList<PvfToken> tokens, int at, Func<string, string?> findString)
	{
		string text = Text(tokens, at);
		if (text.Length == 0 || findString == null)
		{
			return "";
		}
		return findString(text) ?? "";
	}

	private static int Integer(IReadOnlyList<PvfToken> tokens, int at, string what)
	{
		if (at >= tokens.Count)
		{
			throw new InvalidDataException("Missing " + what + " value");
		}
		PvfToken token = tokens[at];
		if (token.IsInteger)
		{
			return token.Bits;
		}
		if (token.Label != null)
		{
			throw new InvalidDataException("Missing " + what + " value");
		}
		if (int.TryParse(token.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
		{
			return value;
		}
		throw new InvalidDataException("Invalid " + what + " value '" + token.Text + "'");
	}
}
