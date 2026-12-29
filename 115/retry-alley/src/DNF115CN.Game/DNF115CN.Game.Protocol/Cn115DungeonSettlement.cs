using System;
using System.Collections.Generic;
using System.IO;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// D4 结算状态机的阶段：结算 Complete → 翻牌 Cards → 退城 Exited。
/// 掉落归属不单列阶段，而是记在 <see cref="Cn115SettlementSession.Drops"/> 账本上，
/// 只收「本次结算领取者」名下的地面掉落键（归属绑定到领取者）。
/// </summary>
public enum Cn115SettlementPhase
{
	None = 0,
	Complete = 1,
	Cards = 2,
	Exited = 3
}

/// <summary>
/// 一次副本结算的账本。<see cref="Claimant"/> 是发起结算并领取翻牌/掉落归属的角色；
/// <see cref="Drops"/> 是绑定到该领取者的地面掉落键；<see cref="Result"/> 是结算结果缓存，
/// 用来让重发的清图包复用同一份结算（不二次加经验，也不再重复压 0/34、0/35）。
/// 阶段置 Exited 之后账本视为已收口（退城标记已清）。
/// </summary>
public sealed class Cn115SettlementSession(string runId, uint dungeon, long claimant)
{
	public string RunId { get; } = runId;

	public uint Dungeon { get; } = dungeon;

	public long Claimant { get; } = claimant;

	public Cn115SettlementPhase Phase { get; set; } = Cn115SettlementPhase.Complete;

	public HashSet<uint> Drops { get; } = new HashSet<uint>();

	public DungeonSettlementResult? Result { get; set; }
}

public sealed class Cn115DungeonSettlement(SqliteCharacterStore characters, PvfDungeonExperience experience, PvfExplorerClubCatalog explorer, PvfQuestRewards rewards, byte maximumLevel)
{
    // Only the ordinary-run eligibility belongs here. The attached PVF route table is the single
    // authority for map, difficulty and shared counters. Zero is a valid Gent difficulty.
    public static byte? WeeklySpecialDifficulty(QuestAdventureProfile profile) =>
        profile.Ordinary && !profile.QuestOnlyEntry && (!profile.DisableDrop ||
            profile is {Id:9650,Difficulty:1,DisableCardReward:true,DungeonType:"dark dimension",ClearMap:653513,StartFatigue:8}) && !profile.IsTrainingRoom &&
        !profile.IsBoostUpTraining && !profile.IsOdyssey ? profile.Difficulty : null;

	private const int SettlementHistory = 8;

	private readonly Dictionary<string, Cn115SettlementSession> settlements = new Dictionary<string, Cn115SettlementSession>();

	public Cn115Creatures? Creatures { get; init; }

	public Cn115Premiums? Premiums { get; init; }

	public Func<long, long?>? AccountExperience { get; init; }

	public Cn115Odyssey? Odyssey { get; init; }

	public Cn115PassActivities? PassActivities { get; init; }

	public Cn115P0AActivityServices? P0AActivities { get; init; }

	public Action<long, string, QuestAdventureProfile>? WeeklyAttendanceClear { get; init; }

	public uint MonsterExperience(uint basis, QuestAdventureProfile profile, long account)
	{
		if (!profile.DisableExperience)
		{
			return Cn115Premiums.ApplyExperienceBonus(experience.Monster(basis, profile.Difficulty, profile.ExperienceWeight), PremiumPercent(account));
		}
		return 0u;
	}

	/// <summary>
	/// 结算用经验百分比 = max(既有 premium 契约加成, PVF [exp] 行加成, 黑钻 +5%)。
	/// 黑钻那一项来自 etc/premiumlist_new.etc [type] 56 [exp] 5，且受 DFO_PREMIUM_BLACKDIAMOND + DFO_PREMIUM_EXP 双开关控制（默认关）。
	/// </summary>
	private int PremiumPercent(long account)
	{
		int contract = Premiums?.ExperienceBonusPercent(account) ?? 0;
		int pvfDiamondRows = Premiums?.BlackDiamondExperiencePercent(account) ?? 0;
		return Cn115BlackDiamondPremium.ExperiencePercent(account, Math.Max(contract, pvfDiamondRows), DateTimeOffset.UtcNow);
	}

	private DungeonExperienceGrant Calculate(CharacterRecord current, QuestAdventureProfile profile, long accountExperience, int premiumPercent)
	{
		uint num = 0u;
		checked
		{
			if (current.Level < maximumLevel && !profile.DisableExperience && !profile.IsWeiyang && (profile.CinematicScene <= 0 || !profile.CinematicAutoExit))
			{
				int key = (int)explorer.Project(accountExperience).Level;
				(uint, uint) tuple = experience.Calculate(profile.BasisLevel, profile.Difficulty, profile.ExperienceWeight, explorer.Benefits.Levels[key].ClearExperiencePercent);
				num = Cn115Premiums.ApplyExperienceBonus(tuple.Item1, premiumPercent) + Cn115Premiums.ApplyExperienceBonus(tuple.Item2, premiumPercent);
			}
			num = (uint)Math.Min(num, Math.Max(0L, rewards.MaximumExperience(maximumLevel) - current.Experience));
			return new DungeonExperienceGrant(num, (num == 0) ? current.Level : rewards.Level(current.Experience + num));
		}
	}

	public SpecialDungeonExperience? PrepareSpecial(CharacterRecord current, QuestAdventureProfile profile)
	{
		if (profile.DisableExperience || current.Level >= maximumLevel)
		{
			return null;
		}
		long num = AccountExperience?.Invoke(current.AccountId) ?? throw new InvalidDataException("Missing special dungeon account experience");
		DungeonExperienceGrant dungeonExperienceGrant = Calculate(current, profile, num, PremiumPercent(current.AccountId));
		if (dungeonExperienceGrant.Experience != 0)
		{
			return new SpecialDungeonExperience(current.Experience, current.Level, dungeonExperienceGrant.Experience, dungeonExperienceGrant.Level, num);
		}
		return null;
	}

	








	public DungeonSettlementResult? Complete(CharacterRecord character, QuestAdventureState run, IReadOnlyList<DungeonQuestProgress> quests, Action<CharacterRecord> validate, byte serverGroup = 0)
	{
		if (!run.Clear)
		{
			return null;
		}
		Cn115SettlementSession? settled = Session(run.RunId);
		if (settled != null && settled.Result != null)
		{
			CreditWeeklyAttendance(character, run, settled.Result);
			return settled.Result;
		}
		if (character.IsOdyssey && Odyssey != null && Odyssey.Catalog.ClearLevels.ContainsKey(run.Profile.Id))
		{
			IReadOnlyList<ActivityStateGrant> odysseyProgress = BuildActivityProgress(character, run);
			DungeonSettlementResult? odysseyResult = Odyssey.Complete(character, run, quests, validate, odysseyProgress, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
			CreditWeeklyAttendance(character, run, odysseyResult);
			return odysseyResult;
		}
		int premiumPercent = PremiumPercent(character.AccountId);
		AdventureCheckpoint adventureCheckpoint = (run.Profile.IsWeiyang ? run.Checkpoint(closed: false, delegate(QuestAdventureState next)
		{
			next.Settled = true;
			next.ClearGold = 0u;
		}) : null);
        // Endkeeper has no post-clear card selection. Commit its last open revision with the clear.
        bool closeEndkeeper = run.Abyss != null && run.Profile.Id == PvfEndkeeperEntryCatalog.NormalId && run.Revision >= 0;
        // Only these cardless weekly profiles end without a subsequent card selection.
        bool weeklyCardless = run.Profile.Ordinary && run.Profile.DisableCardReward && (run.Profile.Id switch
        {
            PvfTuningBoundary.Epic => PvfTuningBoundary.Matches(run.Profile),
            400000900 or 400000901 => run.Profile.NoFatigue && run.Profile.Difficulty == 4,
            100000531 => !run.Profile.NoFatigue && run.Profile.StartFatigue == 30 && run.Profile.Difficulty == 2,
            >= 100000532 and <= 100000539 => run.Profile.NoFatigue && run.Profile.Difficulty == 2,
            400000096 => run.Profile.NoFatigue && run.Profile.Difficulty == 1,
            9650 => !run.Profile.NoFatigue && run.Profile.StartFatigue == 8 && run.Profile.Difficulty == 1,
            100000199 => !run.Profile.NoFatigue && run.Profile.StartFatigue == 8 && run.Profile.Difficulty == 0,
            8523 => !run.Profile.NoFatigue && run.Profile.StartFatigue == 4 && run.Profile.Difficulty == 2,
            100000003 => !run.Profile.NoFatigue && run.Profile.StartFatigue == 8 && run.Profile.Difficulty == 4,
            _ => false
        });
        if (weeklyCardless && (!run.CanPersistActiveOrdinary || run.Revision < 0)) return null;
        if (closeEndkeeper || weeklyCardless) adventureCheckpoint = run.Checkpoint();
		IReadOnlyList<ActivityStateGrant> activityProgress = BuildActivityProgress(character, run);
		DungeonSettlementResult? result = Settle(character, run, quests, validate, premiumPercent, adventureCheckpoint, serverGroup, activityProgress);
		if (result == null)
		{
			// 任务进度行被并发改过时 SettleDungeon 会返回 null（SqliteCharacterStore.cs:1250-1257）。
			// 丢任务进度好过丢掉整次结算：退成空进度再结算一次，保证 34/35 与 run.Settled 一定落地。
			result = Settle(character, run, Array.Empty<DungeonQuestProgress>(), validate, premiumPercent, adventureCheckpoint, serverGroup, activityProgress);
		}
        // A revision conflict must not become an apparent successful clear or a second reward.
        if ((closeEndkeeper || weeklyCardless) && result == null) return null;
		if (result == null)
		{
			// 仍然失败（角色行消失 / Creature 记账冲突等）：给零收益结算，让客户端能走完翻牌与退城。
			result = new DungeonSettlementResult(character, 0u, Applied: false);
		}
		if ((object)adventureCheckpoint != null && result.Applied)
		{
			run.Revision++;
		}
		CreditWeeklyAttendance(character, run, result);
		Bind(character, run, result);
		return result;
	}

	private void CreditWeeklyAttendance(CharacterRecord character, QuestAdventureState run, DungeonSettlementResult? result)
	{
		if (result?.Applied == true)
		{
			WeeklyAttendanceClear?.Invoke(character.AccountId, run.RunId, run.Profile);
		}
	}

	private IReadOnlyList<ActivityStateGrant> BuildActivityProgress(CharacterRecord character, QuestAdventureState run)
	{
		string recordKey = "dungeon-clear:" + run.RunId;
		string sourceFingerprint = $"dungeon={run.Profile.Id}|run={run.RunId}";
		List<ActivityStateGrant> grants = new List<ActivityStateGrant>();
		if (PassActivities is not null)
		{
			grants.AddRange(PassActivities.DungeonClearProgressGrants(character, run.Profile, recordKey, sourceFingerprint));
			grants.AddRange(PassActivities.BoostUpDungeonProgressGrants(character, run.Profile.Id, recordKey, sourceFingerprint));
			grants.AddRange(PassActivities.SurferDungeonProgressGrants(character, run, recordKey, sourceFingerprint));
		}
		if (run.Profile.Ordinary && Cn115MainMissionBusiness.Proper(run.Profile)
			&& P0AActivities?.BuildMiracleProperDungeonGrant(character.AccountId, character.Id, run.RunId,
				run.Profile.Id, DateTimeOffset.UtcNow) is ActivityStateGrant miracleGrant)
			grants.Add(miracleGrant);
		return grants;
	}

	private DungeonSettlementResult? Settle(CharacterRecord character, QuestAdventureState run, IReadOnlyList<DungeonQuestProgress> quests, Action<CharacterRecord> validate, int premiumPercent, AdventureCheckpoint? adventureCheckpoint, byte serverGroup, IReadOnlyList<ActivityStateGrant> activityProgress)
	{
		return characters.SettleDungeon(character.AccountId, character.Id, run.RunId, run.Profile.Id, delegate(CharacterRecord current, long accountExperience)
		{
			DungeonExperienceGrant dungeonExperienceGrant = Calculate(current, run.Profile, accountExperience, premiumPercent);
			validate(current with
			{
				Experience = current.Experience + dungeonExperienceGrant.Experience,
				Level = dungeonExperienceGrant.Level
			});
			return dungeonExperienceGrant;
		}, quests, Creatures?.Prepare(character, run), adventureCheckpoint, serverGroup, activityProgress, DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            guildCoinEligible: run.Profile.Ordinary && !run.Profile.QuestOnlyEntry && !run.Profile.DisableExperience
                && !run.Profile.DisableDrop && !run.Profile.IsTrainingRoom && !run.Profile.IsBoostUpTraining,
            weeklySpecialDifficulty: WeeklySpecialDifficulty(run.Profile));
	}

	/// <summary>
	/// 掉落归属 + 退城收口。地面掉落键全部记到本次结算的领取者名下；
	/// 同时把上一条没走完退城的结算置为 Exited —— 这就是 D4 里「退城清 settlement 标记」的自愈收口：
	/// 下一次结算（或下一次重登后的结算）开始时，旧的结算页状态不会再被当成活的。
	/// </summary>
	private void Bind(CharacterRecord character, QuestAdventureState run, DungeonSettlementResult result)
	{
		Cn115SettlementSession session = new Cn115SettlementSession(run.RunId, run.Profile.Id, character.Id)
		{
			Phase = Cn115SettlementPhase.Complete,
			Result = result
		};
		foreach (uint key in run.Drops.Keys)
		{
			session.Drops.Add(key);
		}
		lock (settlements)
		{
			foreach (Cn115SettlementSession previous in settlements.Values)
			{
				previous.Phase = Cn115SettlementPhase.Exited;
			}
			settlements[run.RunId] = session;
			if (settlements.Count > SettlementHistory)
			{
				List<string> order = new List<string>(settlements.Keys);
				for (int i = 0; i < order.Count - SettlementHistory; i++)
				{
					settlements.Remove(order[i]);
				}
			}
		}
	}

	public Cn115SettlementSession? Session(string runId)
	{
		if (runId == null)
		{
			return null;
		}
		lock (settlements)
		{
			return settlements.TryGetValue(runId, out Cn115SettlementSession? session) ? session : null;
		}
	}
}
