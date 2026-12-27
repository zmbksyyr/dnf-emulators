using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed record PvfBoostUpPass(
	int Event,
	string Edition,
	string MailSender,
	uint CertificateItem,
	uint CertificateCommodity,
	ActivityRewardItem PurchaseReward,
	ActivityRewardItem FreeLoginReward,
	ActivityRewardItem PaidLoginReward,
	PvfBoostUpPass.LevelReward[] LevelRewards,
	PvfBoostUpPass.Mission[] Missions,
	PvfBoostUpPass.ExpStep[] ExpTable,
	PvfBoostUpPass.RaidExtraReward[] RaidExtraRewards,
	PvfBoostUpPass.SemiRaidExtraReward[] SemiRaidExtraRewards,
	int VariousBuffIndex)
{
	public sealed record LevelReward(int Level, ActivityRewardItem Free, ActivityRewardItem Paid);

	public sealed record Mission(string Type, int Exp, int[] Targets);

	public sealed record ExpStep(int Level, int RequiredExp);

	public sealed record RaidExtraReward(int RaidId, int Difficulty, ActivityRewardItem Reward);

	public sealed record SemiRaidExtraReward(int ContentId, ActivityRewardItem Reward);

	public int MaxLevel => ExpTable.Length == 0 ? 20 : ExpTable.Max(e => e.Level);

	public LevelReward? FindLevelReward(int level) =>
		LevelRewards.FirstOrDefault(r => r.Level == level);

	public int ExpRequiredFor(int level) =>
		ExpTable.FirstOrDefault(e => e.Level == level)?.RequiredExp ?? 0;

	public int DungeonMissionExp(int dungeonId) =>
		Missions.Where(m => m.Type == "Clear Dungeon" && m.Targets.Contains(dungeonId))
			.Select(m => m.Exp)
			.FirstOrDefault();

	public int ConquestMissionExp() =>
		Missions.Where(m => m.Type == "Clear Joongcheon Higher Dungeon")
			.Select(m => m.Exp)
			.FirstOrDefault();

	public int LegionMissionExp(int legionId) =>
		Missions.Where(m => m.Type == "Clear Legion Dungeon" && (m.Targets.Length == 0 || m.Targets.Contains(legionId)))
			.Select(m => m.Exp)
			.FirstOrDefault();

	public int RaidMissionExp(int raidId) =>
		Missions.Where(m => m.Type == "Clear Raid" && (m.Targets.Length == 0 || m.Targets.Contains(raidId)))
			.Select(m => m.Exp)
			.FirstOrDefault();

	public ActivityRewardItem? FindRaidExtraReward(int raidId, int difficulty) =>
		RaidExtraRewards.FirstOrDefault(r => r.RaidId == raidId && r.Difficulty == difficulty)?.Reward;

	public ActivityRewardItem? FindSemiRaidExtraReward(int contentId) =>
		SemiRaidExtraRewards.FirstOrDefault(r => r.ContentId == contentId)?.Reward;
}

public static class PvfBoostUpPassParser
{
	public static PvfBoostUpPass Parse(int eventId, string edition, IReadOnlyList<PvfToken> tokens, Func<string, string?> findString)
	{
		uint certificateItem = 0;
		uint certificateCommodity = 0;
		ActivityRewardItem? purchaseReward = null;
		ActivityRewardItem? freeLoginReward = null;
		ActivityRewardItem? paidLoginReward = null;
		string mailSender = "";
		int variousBuffIndex = 0;
		var levelRewards = new List<PvfBoostUpPass.LevelReward>();
		var missions = new List<PvfBoostUpPass.Mission>();
		var expTable = new List<PvfBoostUpPass.ExpStep>();
		var raidExtras = new List<PvfBoostUpPass.RaidExtraReward>();
		var semiRaidExtras = new List<PvfBoostUpPass.SemiRaidExtraReward>();

		for (int i = 0; i < tokens.Count; i++)
		{
			switch (tokens[i].Label)
			{
			case "certificate index":
				certificateItem = PositiveUint(tokens, i + 1, "certificate index");
				break;
			case "certificate ipg num":
				certificateCommodity = PositiveUint(tokens, i + 1, "certificate ipg num");
				break;
			case "purchase reward":
				purchaseReward = new ActivityRewardItem(
					PositiveUint(tokens, i + 1, "purchase reward item"),
					PositiveUint(tokens, i + 2, "purchase reward count"));
				break;
			case "purchase reward postal info":
			case "level reward postal info":
				if (mailSender.Length == 0 && i + 1 < tokens.Count && tokens[i + 1].Text is { Length: > 0 } senderKey)
				{
					mailSender = findString(senderKey) ?? "";
				}
				break;
			case "login reward":
			{
				int close = Close(tokens, i, "/login reward");
				for (int j = i + 1; j + 4 < close; j += 5)
				{
					int tier = Int(tokens, j, "login reward tier");
					uint item = PositiveUint(tokens, j + 1, "login reward item");
					uint count = PositiveUint(tokens, j + 2, "login reward count");
					if (mailSender.Length == 0 && tokens[j + 3].Text is { Length: > 0 } loginSenderKey)
					{
						mailSender = findString(loginSenderKey) ?? "";
					}
					var reward = new ActivityRewardItem(item, count);
					if (tier == 0) freeLoginReward = reward;
					else if (tier == 1) paidLoginReward = reward;
				}
				i = close;
				break;
			}
			case "mission":
			{
				int close = Close(tokens, i, "/mission");
				if (i + 3 >= close)
				{
					throw new InvalidDataException("BoostUpPass [mission] section is incomplete");
				}
				string type = tokens[i + 1].Text ?? throw new InvalidDataException("BoostUpPass mission type missing");
				int exp = Int(tokens, i + 2, "mission exp");
				int targetCount = Int(tokens, i + 3, "mission target count");
				var targets = new List<int>(Math.Max(0, targetCount));
				for (int j = i + 4; j < close && targets.Count < targetCount; j++)
				{
					if (tokens[j].Kind is 0 or 2)
					{
						targets.Add(tokens[j].Bits);
					}
				}
				missions.Add(new PvfBoostUpPass.Mission(type, exp, targets.ToArray()));
				i = close;
				break;
			}
			case "level reward":
			{
				int close = Close(tokens, i, "/level reward");
				if (i + 7 >= close)
				{
					throw new InvalidDataException("BoostUpPass [level reward] section is incomplete");
				}
				int level = Int(tokens, i + 1, "level reward level");
				ActivityRewardItem? free = null;
				ActivityRewardItem? paid = null;
				for (int j = i + 2; j + 2 < close; j += 3)
				{
					int tier = Int(tokens, j, "level reward tier");
					var item = new ActivityRewardItem(
						PositiveUint(tokens, j + 1, "level reward item"),
						PositiveUint(tokens, j + 2, "level reward count"));
					if (tier == 0) free = item;
					else if (tier == 1) paid = item;
				}
				if (free == null || paid == null)
				{
					throw new InvalidDataException($"BoostUpPass level {level} is missing free or paid reward");
				}
				levelRewards.Add(new PvfBoostUpPass.LevelReward(level, free, paid));
				i = close;
				break;
			}
			case "exp table":
			{
				int close = Close(tokens, i, "/exp table");
				for (int j = i + 1; j + 1 < close; j += 2)
				{
					expTable.Add(new PvfBoostUpPass.ExpStep(
						Int(tokens, j, "exp table level"),
						Int(tokens, j + 1, "exp table value")));
				}
				i = close;
				break;
			}
			case "raid extra reward":
			{
				int close = Close(tokens, i, "/raid extra reward");
				for (int j = i + 1; j + 5 < close; j += 6)
				{
					int raidId = Int(tokens, j, "raid extra id");
					int difficulty = Int(tokens, j + 1, "raid extra difficulty");
					uint item = PositiveUint(tokens, j + 2, "raid extra item");
					uint count = PositiveUint(tokens, j + 3, "raid extra count");
					raidExtras.Add(new PvfBoostUpPass.RaidExtraReward(raidId, difficulty, new ActivityRewardItem(item, count)));
				}
				i = close;
				break;
			}
			case "semi raid extra reward":
			{
				int close = Close(tokens, i, "/semi raid extra reward");
				for (int j = i + 1; j + 4 < close; j += 5)
				{
					int contentId = Int(tokens, j, "semi raid extra content id");
					uint item = PositiveUint(tokens, j + 1, "semi raid extra item");
					uint count = PositiveUint(tokens, j + 2, "semi raid extra count");
					semiRaidExtras.Add(new PvfBoostUpPass.SemiRaidExtraReward(contentId, new ActivityRewardItem(item, count)));
				}
				i = close;
				break;
			}
			case "various buff index":
				variousBuffIndex = Int(tokens, i + 1, "various buff index");
				break;
			}
		}

		if (certificateItem == 0 || purchaseReward == null || freeLoginReward == null || paidLoginReward == null || levelRewards.Count == 0 || expTable.Count == 0)
		{
			throw new InvalidDataException("BoostUpPass script is missing required sections");
		}
		if (mailSender.Length == 0)
		{
			mailSender = "艾娜";
		}

		return new PvfBoostUpPass(
			eventId,
			edition,
			mailSender,
			certificateItem,
			certificateCommodity,
			purchaseReward,
			freeLoginReward,
			paidLoginReward,
			levelRewards.OrderBy(r => r.Level).ToArray(),
			missions.ToArray(),
			expTable.OrderBy(e => e.Level).ToArray(),
			raidExtras.ToArray(),
			semiRaidExtras.ToArray(),
			variousBuffIndex);
	}

	private static int Close(IReadOnlyList<PvfToken> tokens, int start, string closingTag)
	{
		for (int i = start + 1; i < tokens.Count; i++)
		{
			if (tokens[i].Label == closingTag)
			{
				return i;
			}
		}
		throw new InvalidDataException($"Missing [{closingTag}] in BoostUpPass script");
	}

	private static int Int(IReadOnlyList<PvfToken> tokens, int index, string field)
	{
		if (index >= tokens.Count || tokens[index].Kind is not (0 or 2))
		{
			throw new InvalidDataException($"Expected integer for BoostUpPass {field}");
		}
		return tokens[index].Bits;
	}

	private static uint PositiveUint(IReadOnlyList<PvfToken> tokens, int index, string field)
	{
		int value = Int(tokens, index, field);
		if (value <= 0)
		{
			throw new InvalidDataException($"Expected positive integer for BoostUpPass {field}, got {value}");
		}
		return (uint)value;
	}
}
