using System;
using System.Collections.Generic;
using System.IO;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115DungeonSettlement(SqliteCharacterStore characters, PvfDungeonExperience experience, PvfExplorerClubCatalog explorer, PvfQuestRewards rewards, byte maximumLevel)
{
	public Cn115Inventory? ExperiencePotionInventory { get; set; }

    public Cn115Creatures? Creatures { get; set; }

	public Cn115Premiums? Premiums { get; set; }

	public Func<long, long?>? AccountExperience { get; set; }

	public Cn115Odyssey? Odyssey { get; set; }

	public Action<CharacterRecord, uint, byte, string>? SeasonClear { get; set; }

	public Func<long, int>? GuildDungeonExpBonusPercent { get; set; }

	public uint MonsterExperience(uint basis, QuestAdventureProfile profile, long account)
	{
		if (!profile.DisableExperience)
		{
			return Cn115Premiums.ApplyExperienceBonus(experience.Monster(basis, profile.Difficulty, profile.ExperienceWeight), Premiums?.ExperienceBonusPercent(account) ?? 0);
		}
		return 0u;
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
				int guildExpPercent = GuildDungeonExpBonusPercent?.Invoke(current.Id) ?? 0;
				int clearPercent = checked(premiumPercent + guildExpPercent + (ExperiencePotionInventory?.ExperiencePotionPercent(current, quest:false) ?? 0));
                num = Cn115Premiums.ApplyExperienceBonus(tuple.Item1, clearPercent) + Cn115Premiums.ApplyExperienceBonus(tuple.Item2, premiumPercent);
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
		DungeonExperienceGrant dungeonExperienceGrant = Calculate(current, profile, num, Premiums?.ExperienceBonusPercent(current.AccountId) ?? 0);
		if (dungeonExperienceGrant.Experience != 0)
		{
			return new SpecialDungeonExperience(current.Experience, current.Level, dungeonExperienceGrant.Experience, dungeonExperienceGrant.Level, num);
		}
		return null;
	}

	public DungeonSettlementResult? Complete(CharacterRecord character, QuestAdventureState run, IReadOnlyList<DungeonQuestProgress> quests, Action<CharacterRecord> validate)
	{
		if (!run.Clear || !run.Loaded)
		{
			return null;
		}
		if (run.Profile.IsPractice) return new DungeonSettlementResult(character, 0, !run.Settled);
		if (character.IsOdyssey && Odyssey != null && Odyssey.Catalog.ClearLevels.ContainsKey(run.Profile.Id))
		{
			DungeonSettlementResult? odysseyResult = Odyssey.Complete(character, run, quests, validate);
			if (odysseyResult != null && odysseyResult.Applied && !run.Profile.IsPractice)
			{
				SeasonClear?.Invoke(odysseyResult.Character, run.Profile.Id, run.Profile.Difficulty, run.RunId);
			}
			return odysseyResult;
		}
		int premiumPercent = Premiums?.ExperienceBonusPercent(character.AccountId) ?? 0;
		AdventureCheckpoint adventureCheckpoint = (run.Profile.IsWeiyang ? run.Checkpoint(closed: false, (QuestAdventureState next) =>
		{
			next.Settled = true;
			next.ClearGold = 0u;
		}) : null);
		Func<CharacterRecord, long, DungeonExperienceGrant> calculate = (CharacterRecord current, long accountExperience) =>
		{
			DungeonExperienceGrant dungeonExperienceGrant = Calculate(current, run.Profile, accountExperience, premiumPercent);
			validate(current with
			{
				Experience = current.Experience + dungeonExperienceGrant.Experience,
				Level = dungeonExperienceGrant.Level
			});
			return dungeonExperienceGrant;
		};
		DungeonSettlementResult dungeonSettlementResult = run.Subjugation?.EntryRoster is { Length: > 1 }
			? characters.SettleSubjugationParty(run.OrdinaryClock?.Result, character.AccountId, character.Id,
				run.RunId, run.Profile.Id, calculate, quests, run.Subjugation)
			: characters.SettleTimedDungeon(run.OrdinaryClock?.Result, character.AccountId, character.Id,
				run.RunId, run.Profile.Id, calculate, quests, null /* creature XP is committed with fatigue */,
				adventureCheckpoint, run.Subjugation);
		if ((object)adventureCheckpoint != null && (object)dungeonSettlementResult != null && dungeonSettlementResult.Applied)
		{
			run.Revision++;
		}
		if ((object)dungeonSettlementResult != null && dungeonSettlementResult.Applied && !run.Profile.IsPractice)
		{
			SeasonClear?.Invoke(dungeonSettlementResult.Character, run.Profile.Id, run.Profile.Difficulty, run.RunId);
		}
		return dungeonSettlementResult;
	}
}
