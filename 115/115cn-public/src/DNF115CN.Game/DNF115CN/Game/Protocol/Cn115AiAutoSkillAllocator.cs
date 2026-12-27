using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record AiSkillAllocationReport(
    CharacterRecord Character,
    byte PreviousAwakening,
    byte NewAwakening,
    int LearnedSkillCount,
    int QuickbarSkillCount,
    ushort RemainingSp,
    int ActiveEnhancements,
    int ActiveEvolutions,
    bool Changed);

public sealed partial class Cn115Skills
{
    internal byte[] ConfiguredAwakeningLevels => awakeningLevels;

    /// <summary>
    /// Automatically advances awakening stages (1A/2A/3A) and allocates SP, quickbar slots (0..13),
    /// Dark Knight combo chains, Creator series &amp; passive VP skills, and VP skill customization
    /// (Enhancement + Evolution) for an AI companion character, without modifying inventory or equipment.
    /// </summary>
    public AiSkillAllocationReport OptimizeForAiCompanion(
        long accountId,
        long characterId,
        bool autoAwaken = true,
        bool autoAllocateSkills = true,
        bool forceReallocate = false)
    {
        CharacterRecord current = Owned(accountId, characterId);
        byte initialAwakening = current.Awakening;
        bool anyChange = false;

        if (autoAwaken)
        {
            PvfSkillCatalog.Profession profession = catalog.For(current.Job);
            while (current.Awakening < 3)
            {
                byte nextStage = (byte)(current.Awakening + 1);
                if (current.Level < awakeningLevels[nextStage - 1]
                    || !profession.SupportsAwakening(current.Growth, nextStage))
                {
                    break;
                }
                CharacterSkillsRecord awakened = store.ChangeCharacter(
                    accountId,
                    characterId,
                    Initialize,
                    (CharacterRecord row, SkillPageRecord[] pages) =>
                    {
                        if (row.Awakening >= nextStage)
                        {
                            return (row.Awakening, Reconcile(row, pages));
                        }
                        if (row.Level < awakeningLevels[nextStage - 1]
                            || !catalog.For(row.Job).SupportsAwakening(row.Growth, nextStage))
                        {
                            return (row.Awakening, Reconcile(row, pages));
                        }
                        CharacterRecord promoted = row with { Awakening = nextStage };
                        return (nextStage, Reconcile(promoted, pages));
                    },
                    firstAwakeningQuest: null);
                if (awakened.Character.Awakening > current.Awakening)
                {
                    anyChange = true;
                }
                current = awakened.Character;
            }
        }

        SkillPageRecord finalPage;
        if (autoAllocateSkills)
        {
            bool skillMutated = false;
            CharacterSkillsRecord updated = store.ChangeCharacter(
                accountId,
                characterId,
                Initialize,
                (CharacterRecord row, SkillPageRecord[] pages) =>
                {
                    SkillPageRecord[] reconciled = Reconcile(row, pages);
                    byte pageIndex = SelectPreferredSkillPageIndex(row, reconciled);
                    SkillPageRecord active = reconciled[pageIndex];

                    if (!forceReallocate && ShouldPreserveManualMaxLevelPage(row, active))
                    {
                        return (row.Awakening, reconciled);
                    }

                    bool isSupportBuild = ResolveIsSupportBuild(row, active);
                    SkillPageRecord optimized = BuildAutoAllocatedPage(row, active, isSupportBuild);
                    if (!SkillPagesEqual(active, optimized))
                    {
                        skillMutated = true;
                    }
                    reconciled[pageIndex] = optimized;
                    return (row.Awakening, reconciled);
                },
                firstAwakeningQuest: null);
            current = updated.Character;
            byte preferredIdx = SelectPreferredSkillPageIndex(current, updated.Pages);
            finalPage = VisiblePage(current, updated.Pages[preferredIdx]);
            anyChange |= skillMutated;
        }
        else
        {
            SkillPageRecord[] pages = ReadReadOnly(current);
            byte preferredIdx = SelectPreferredSkillPageIndex(current, pages);
            finalPage = pages[preferredIdx];
        }

        int quickCount = finalPage.Skills.Count(s => s.Slot < 14);
        int enhCount = CountActiveOptions(finalPage.Enhancement, 7);
        int evoCount = ActiveEvolutions(finalPage.Evolution);
        ushort remSp = RemainingSp(current, finalPage);

        return new AiSkillAllocationReport(
            current,
            initialAwakening,
            current.Awakening,
            finalPage.Skills.Length,
            quickCount,
            remSp,
            enhCount,
            evoCount,
            anyChange);
    }

    private bool ShouldPreserveManualMaxLevelPage(CharacterRecord row, SkillPageRecord page)
    {
        if (row.Level < 115)
        {
            return false;
        }
        // Compute true spent SP independent of GM bonus SP (fixes bug where GM SP bonus caused manual builds to be wiped).
        int spent = SpentSp(row, page);
        if (spent <= 0)
        {
            return false;
        }
        int quickCount = page.Skills.Count(s => s.Slot < 14);
        if (quickCount < 6)
        {
            return false;
        }
        // If this character clearly has an old broken auto-build (e.g. a real 1A exists in PVF, awakening>=1,
        // and slot 12 was wrongly filled with a non-1A skill AND zero Lv60+ non-awakening skills sit in slots 0..11),
        // allow seamless repair on legacy AI alts; otherwise respect the player's manual max-level build.
        PvfSkillCatalog.Profession prof = catalog.For(row.Job);
        IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> byId = prof.ById;
        bool hasHighTierInQuickbar = page.Skills.Any(s =>
            s.Slot < 12
            && byId.TryGetValue(s.Id, out var sk)
            && !sk.Passive
            && sk.RequiredLevel >= 60);
        bool hasEligibleHighTier = prof.Skills.Any(s =>
            !s.Passive
            && !s.Expert
            && s.ComboSet == null
            && s.RequiredLevel >= 60
            && Cn115AiProfessionProfiles.GetAwakeningUltimateTier(row.Job, row.Growth, s) == 0
            && (s.Growths.Length == 0 || s.Growths.Contains(row.Growth)));
        int totalSp = catalog.TotalSp(row.Level);
        bool looksBrokenLegacyAuto = hasEligibleHighTier
            && !hasHighTierInQuickbar
            && row.Job is not (9 or 10)
            && spent < totalSp * 95 / 100
            && page.Skills.Any(s => s.Slot == 12 && byId.TryGetValue(s.Id, out var s12) && Cn115AiProfessionProfiles.GetAwakeningUltimateTier(row.Job, row.Growth, s12) != 1);

        return !looksBrokenLegacyAuto;
    }

    private static bool ResolveIsSupportBuild(CharacterRecord row, SkillPageRecord existing)
    {
        if (!Cn115AiProfessionProfiles.IsOfficialBuffer(row.Job, row.Growth))
        {
            return false;
        }
        if (row.Job == 4 && row.Growth == 1)
        {
            HashSet<ushort> existingIds = existing.Skills.Select(s => s.Id).ToHashSet();
            if (Cn115AiProfessionProfiles.IsMaleCrusaderJudgeSpec(row.Job, row.Growth, existingIds))
            {
                return false;
            }
        }
        return true;
    }

    private SkillPageRecord BuildAutoAllocatedPage(CharacterRecord character, SkillPageRecord existing, bool isSupportBuild)
    {
        PvfSkillCatalog.Profession profession = catalog.For(character.Job);
        IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> byId = profession.ById;
        int bonus = Bonus(character);
        Dictionary<ushort, byte> free = catalog.FreeSkills(character, character.Awakening, bonus);
        int spBudget = catalog.TotalSp(character.Level) + store.GmBonus(character.AccountId, character.Id).Sp;

        // Start strictly from guaranteed free/fixed grants.
        var levels = new Dictionary<ushort, byte>(free);
        int remainingSp = spBudget;

        // Remove any free mutex-conflicting skills only from candidate purchase, never removing required free grants.
        List<PvfSkillCatalog.Skill> candidates = profession.Skills
            .Where(s => !s.Expert
                && s.FixedLevel == null
                && s.Cost.Length > 0
                && !IsNonCombatUtilitySkill(character.Job, character.Growth, s.Id, isSupportBuild)
                && s.Limit(character.Growth, character.Awakening, character.Level, bonus) > 0)
            .OrderByDescending(s => ScoreSkillForAllocation(s, character, isSupportBuild))
            .ThenByDescending(s => s.RequiredLevel)
            .ThenBy(s => s.Id)
            .ToList();

        // Pass 1 (Kit Unlock): For leveling/low-level characters (< 115), unlock Lv.1 of every eligible
        // active combat skill & core buff first so low-level companions (e.g. Lv.5-45) have a rich rotation.
        if (character.Level < 115)
        {
            List<PvfSkillCatalog.Skill> activeUnlocks = candidates
                .Where(s => !s.Passive && !IsNonCombatUtilitySkill(character.Job, character.Growth, s.Id, isSupportBuild))
                .OrderByDescending(s => IsLikelyCoreBuff(character.Job, s, character.Growth, isSupportBuild) ? 2 : (s.Growths.Contains(character.Growth) ? 1 : 0))
                .ThenByDescending(s => s.RequiredLevel)
                .ThenBy(s => s.Id)
                .ToList();

            foreach (PvfSkillCatalog.Skill skill in activeUnlocks)
            {
                if (remainingSp <= 0)
                {
                    break;
                }
                if (levels.GetValueOrDefault(skill.Id) >= 1)
                {
                    continue;
                }
                if (Cn115AiProfessionProfiles.HasMutexConflict(character.Job, skill.Id, levels.Keys, character.Growth, isSupportBuild))
                {
                    continue;
                }
                var scratch = new Dictionary<ushort, byte>(levels);
                int scratchSp = remainingSp;
                var visiting = new HashSet<ushort>();
                if (!TrySatisfyPrerequisites(skill, character, bonus, byId, free, scratch, ref scratchSp, visiting, isSupportBuild))
                {
                    continue;
                }
                if (scratch.GetValueOrDefault(skill.Id) < 1)
                {
                    int cost = free.GetValueOrDefault(skill.Id) >= 1 ? 0 : skill.CostAt(1);
                    if (cost > scratchSp)
                    {
                        continue;
                    }
                    scratchSp -= cost;
                    scratch[skill.Id] = 1;
                }
                levels = scratch;
                remainingSp = scratchSp;
            }
        }

        // Pass 2 (Priority Max-Out): Invest remaining SP in priority order while honoring mutex rules.
        foreach (PvfSkillCatalog.Skill skill in candidates)
        {
            if (remainingSp <= 0)
            {
                break;
            }
            if (Cn115AiProfessionProfiles.HasMutexConflict(character.Job, skill.Id, levels.Keys, character.Growth, isSupportBuild))
            {
                continue;
            }
            int cap = skill.Limit(character.Growth, character.Awakening, character.Level, bonus);
            byte currentLv = levels.GetValueOrDefault(skill.Id);
            if (currentLv >= cap)
            {
                continue;
            }

            var scratch = new Dictionary<ushort, byte>(levels);
            int scratchSp = remainingSp;
            var visiting = new HashSet<ushort>();
            if (!TrySatisfyPrerequisites(skill, character, bonus, byId, free, scratch, ref scratchSp, visiting, isSupportBuild))
            {
                continue;
            }

            byte startLv = scratch.GetValueOrDefault(skill.Id);
            int targetLv = startLv;
            for (int lv = startLv + 1; lv <= cap; lv++)
            {
                int cost = lv <= free.GetValueOrDefault(skill.Id) ? 0 : skill.CostAt(lv);
                if (cost > scratchSp)
                {
                    break;
                }
                scratchSp -= cost;
                targetLv = lv;
            }

            if (targetLv > startLv)
            {
                scratch[skill.Id] = checked((byte)targetLv);
                levels = scratch;
                remainingSp = scratchSp;
            }
        }

        // Assign slots: quickbar 0..11 best combat actives (incl. Lv60/70/75/80/95!) + buffs/heals,
        // slot 12 = real 1A, slot 13 = real 2A, reserve 14..127 compact (strictly < 128 for DLL cache limit!).
        LearnedSkillRecord[] slotted = BuildSmartSkillSlots(character, levels, byId, isSupportBuild, out Dictionary<ushort, ushort[]>? combos);

        // Configure VP customization (Enhancement + Evolution) when unlocked.
        byte[] enhancement = CanCustomize(character) ? EmptyOptions(7) : new byte[21];
        byte[] evolution = CanCustomize(character) ? EmptyOptions(8) : new byte[40];
        if (CanCustomize(character))
        {
            FillAutoCustomizations(character, slotted, byId, isSupportBuild, enhancement, evolution);
        }

        SkillPageRecord page = existing with
        {
            Skills = slotted,
            Enhancement = enhancement,
            Evolution = evolution,
            Points = Points(character, evolution),
            Combos = combos ?? existing.Combos
        };

        if (CanCustomize(character))
        {
            ValidateOptions(character, page.Enhancement, 7, page.Skills);
            ValidateOptions(character, page.Evolution, 8, page.Skills);
        }
        RemainingSp(character, page);
        return page;
    }

    private static bool TrySatisfyPrerequisites(
        PvfSkillCatalog.Skill skill,
        CharacterRecord character,
        int bonus,
        IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> byId,
        Dictionary<ushort, byte> free,
        Dictionary<ushort, byte> levels,
        ref int remainingSp,
        HashSet<ushort> visiting,
        bool isSupportBuild)
    {
        if (skill.Prerequisites.Length == 0)
        {
            return true;
        }
        if (!visiting.Add(skill.Id))
        {
            return false;
        }
        try
        {
            for (int i = 0; i + 1 < skill.Prerequisites.Length; i += 2)
            {
                ushort reqId = checked((ushort)skill.Prerequisites[i]);
                int reqLv = skill.Prerequisites[i + 1];
                if (reqLv <= 0)
                {
                    continue;
                }
                if (Cn115AiProfessionProfiles.HasMutexConflict(character.Job, reqId, levels.Keys, character.Growth, isSupportBuild))
                {
                    return false;
                }
                byte have = levels.GetValueOrDefault(reqId);
                if (have >= reqLv)
                {
                    continue;
                }
                if (!byId.TryGetValue(reqId, out PvfSkillCatalog.Skill? reqSkill))
                {
                    return false;
                }
                int reqCap = Math.Max(free.GetValueOrDefault(reqId), reqSkill.Limit(character.Growth, character.Awakening, character.Level, bonus));
                if (reqCap < reqLv)
                {
                    return false;
                }
                if (!TrySatisfyPrerequisites(reqSkill, character, bonus, byId, free, levels, ref remainingSp, visiting, isSupportBuild))
                {
                    return false;
                }
                byte now = levels.GetValueOrDefault(reqId);
                for (int lv = now + 1; lv <= reqLv; lv++)
                {
                    if (lv <= free.GetValueOrDefault(reqId))
                    {
                        continue;
                    }
                    if (reqSkill.Cost.Length == 0)
                    {
                        return false;
                    }
                    int cost = reqSkill.CostAt(lv);
                    if (cost > remainingSp)
                    {
                        return false;
                    }
                    remainingSp -= cost;
                }
                levels[reqId] = checked((byte)Math.Max(now, reqLv));
            }
            return true;
        }
        finally
        {
            visiting.Remove(skill.Id);
        }
    }

    /// <summary>
    /// Universal non-combat utility skills across DNF 115 professions.
    /// </summary>
    internal static bool IsNonCombatUtilitySkill(ushort skillId)
        => skillId is 169 or 175 or 190 or 452 or 504 or 505;

    internal static bool IsNonCombatUtilitySkill(byte job, byte growth, ushort skillId, bool isSupportBuild = true)
        => Cn115AiProfessionProfiles.IsBlacklistedForAi(job, growth, skillId, isSupportBuild);

    internal static bool IsLikelyCoreBuff(PvfSkillCatalog.Skill skill, byte growth)
    {
        if (skill.Passive || skill.ComboSet != null || skill.Expert || IsNonCombatUtilitySkill(skill.Id))
        {
            return false;
        }
        bool matchesBranch = skill.Growths.Length == 0 || skill.Growths.Contains(growth);
        if (!matchesBranch)
        {
            return false;
        }
        int effectiveCap = (growth < skill.GrowthMaximum.Length && skill.GrowthMaximum[growth] > 0)
            ? Math.Min(skill.Maximum, skill.GrowthMaximum[growth])
            : skill.Maximum;
        return skill.RequiredLevel is >= 15 and <= 35
            && effectiveCap is > 0 and <= 20
            && skill.LevelStep >= 2
            && skill.Awakenings.Length == 0;
    }

    internal static bool IsLikelyCoreBuff(byte job, PvfSkillCatalog.Skill skill, byte growth, bool isSupportBuild = true)
    {
        if (skill.Passive || skill.ComboSet != null || skill.Expert || IsNonCombatUtilitySkill(job, growth, skill.Id, isSupportBuild))
        {
            return false;
        }
        AiBranchProfile branch = Cn115AiProfessionProfiles.GetBranch(job, growth);
        // If this job/growth is in the verified PVF catalog (all 71 formal subclasses), trust the authoritative table exclusively
        // so zero false positives (unsummon, dismount, self-harm, muse note mode) ever leak into buffs.
        if (branch.MainBuffs.Length > 0 || branch.SubBuffs.Length > 0)
        {
            return Cn115AiProfessionProfiles.IsAuthoritativeBuff(job, growth, skill.Id, isSupportBuild);
        }
        return IsLikelyCoreBuff(skill, growth);
    }

    private static int ScoreSkillForAllocation(PvfSkillCatalog.Skill skill, CharacterRecord character, bool isSupportBuild)
    {
        if (IsNonCombatUtilitySkill(character.Job, character.Growth, skill.Id, isSupportBuild))
        {
            return -500;
        }
        AiBranchProfile branch = Cn115AiProfessionProfiles.GetBranch(character.Job, character.Growth);
        bool ownBranch = character.Growth > 0 && skill.Growths.Contains(character.Growth);
        bool generic = skill.Growths.Length == 0;
        int branchBonus = ownBranch ? 140 : (generic ? 20 : -220);

        // 0. Buffer core kit (main blessing, sub-buffs, heals, shields, revives, suns) takes top priority!
        if (isSupportBuild && branch.IsBuffer)
        {
            if (branch.MainBuffs.Contains(skill.Id)) return 2600;
            if (branch.Awaken1Id == skill.Id || branch.Awaken3Id == skill.Id) return 2550;
            if (branch.SubBuffs.Contains(skill.Id)) return 2450;
            if (branch.Revives.Contains(skill.Id)) return 2400;
            if (branch.Heals.Contains(skill.Id) || branch.Shields.Contains(skill.Id)) return 2350;
            // Male Crusader pure buffer passive #98 Guardian's Grace
            if (character.Job == 4 && character.Growth == 1 && skill.Id == 98) return 2500;
        }

        // 1. Authoritative main/sub buffs
        if (IsLikelyCoreBuff(character.Job, skill, character.Growth, isSupportBuild))
        {
            return 2200 + skill.RequiredLevel + branchBonus;
        }

        // 2. Real Awakening Ultimates (3A > 2A > 1A) and awakening passives
        byte ultTier = Cn115AiProfessionProfiles.GetAwakeningUltimateTier(character.Job, character.Growth, skill);
        if (ultTier > 0)
        {
            return 1900 + ultTier * 90 + skill.RequiredLevel + branchBonus;
        }
        if (skill.Passive && skill.Awakenings.Length > 0)
        {
            return 1850 + skill.Awakenings.Max() * 80 + skill.RequiredLevel + branchBonus;
        }

        // 3. Core growth passives (weapon mastery, class passives, crit #186, Creator passive VP damage skills)
        if (skill.Passive)
        {
            if (character.Job == 10 && skill.RequiredLevel >= 15)
            {
                return 1700 + skill.RequiredLevel * 4;
            }
            if (ownBranch || skill.RequiredLevel >= 15 || skill.Id == 186)
            {
                return 1600 + skill.RequiredLevel * 3 + branchBonus;
            }
            return 450 + skill.RequiredLevel * 2;
        }

        // 4. High-tier cube / burst active skills (Lv60..95 now properly scored as core DPS skills!)
        if (skill.RequiredLevel >= 60)
        {
            return 1400 + skill.RequiredLevel * 6 + branchBonus;
        }

        // 5. Mid-high cube active skills (Lv35..59)
        if (skill.RequiredLevel >= 35)
        {
            return 1000 + skill.RequiredLevel * 5 + branchBonus;
        }

        // 6. Mid-tier active skills (Lv15..34)
        if (skill.RequiredLevel >= 15)
        {
            return 600 + skill.RequiredLevel * 4 + branchBonus;
        }

        // 7. Base Lv1..14 active skills
        return 200 + skill.RequiredLevel * 5 + branchBonus;
    }

    private static LearnedSkillRecord[] BuildSmartSkillSlots(
        CharacterRecord character,
        Dictionary<ushort, byte> levels,
        IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> byId,
        bool isSupportBuild,
        out Dictionary<ushort, ushort[]>? combos)
    {
        combos = null;
        var rows = new List<LearnedSkillRecord>(levels.Count);
        var usedSlots = new HashSet<byte>();
        var slottedIds = new HashSet<ushort>();

        // Identify real 1A and 2A ultimate actives (strictly by tier, never Lv70 normal skill!).
        KeyValuePair<ushort, byte>? awak1 = levels
            .Where(kv => byId.TryGetValue(kv.Key, out var sk)
                && Cn115AiProfessionProfiles.GetAwakeningUltimateTier(character.Job, character.Growth, sk) == 1)
            .OrderByDescending(kv => Cn115AiProfessionProfiles.GetBranch(character.Job, character.Growth).Awaken1Id == kv.Key ? 1 : 0)
            .ThenBy(kv => kv.Key)
            .Select(kv => (KeyValuePair<ushort, byte>?)kv)
            .FirstOrDefault();

        KeyValuePair<ushort, byte>? awak2 = levels
            .Where(kv => byId.TryGetValue(kv.Key, out var sk)
                && Cn115AiProfessionProfiles.GetAwakeningUltimateTier(character.Job, character.Growth, sk) == 2
                && (awak1 == null || kv.Key != awak1.Value.Key))
            .OrderByDescending(kv => Cn115AiProfessionProfiles.GetBranch(character.Job, character.Growth).Awaken2Id == kv.Key ? 1 : 0)
            .ThenBy(kv => kv.Key)
            .Select(kv => (KeyValuePair<ushort, byte>?)kv)
            .FirstOrDefault();

        // Dark Knight combo-set support:
        //   Slots 0..5: ComboSet holders with proper ascending-to-burst chain (steps 1..4 short CD low-tier -> step 5 heavy cube burst for 200% stage bonus!)
        //   Slots 6..11: #262 Dark Release buff + standalone Lv60..95 heavy burst actives
        //   Slots 12..13: 1A (#250) and 2A (#255)
        List<ushort> comboHolders = levels.Keys
            .Where(id => byId.TryGetValue(id, out var sk) && sk.ComboSet != null)
            .OrderBy(id => id)
            .ToList();

        if (comboHolders.Count > 0)
        {
            byte slot = 0;
            foreach (ushort holderId in comboHolders)
            {
                byte assigned = slot < 6 ? slot++ : AllocateReserveCompact(usedSlots);
                usedSlots.Add(assigned);
                slottedIds.Add(holderId);
                rows.Add(new LearnedSkillRecord(assigned, holderId, levels[holderId]));
            }

            List<ushort> dkEligible = levels.Keys
                .Where(id => byId.TryGetValue(id, out var sk)
                    && !sk.Passive
                    && !sk.Expert
                    && sk.ComboSet == null
                    && !IsNonCombatUtilitySkill(character.Job, character.Growth, id, isSupportBuild)
                    && !IsLikelyCoreBuff(character.Job, sk, character.Growth, isSupportBuild)
                    && Cn115AiProfessionProfiles.GetAwakeningUltimateTier(character.Job, character.Growth, sk) == 0)
                .ToList();

            // Separate finishers (Lv45..95) from fast starters (Lv1..44) so step 5 always gets the 200% damage multiplier.
            List<ushort> finishers = dkEligible
                .Where(id => byId[id].RequiredLevel >= 45)
                .OrderByDescending(id => byId[id].RequiredLevel)
                .ThenByDescending(id => levels[id])
                .ThenBy(id => id)
                .ToList();
            List<ushort> starters = dkEligible
                .Where(id => byId[id].RequiredLevel < 45)
                .OrderBy(id => byId[id].RequiredLevel)
                .ThenBy(id => id)
                .ToList();

            combos = new Dictionary<ushort, ushort[]>();
            var assignedInCombo = new HashSet<ushort>();
            int finisherIdx = 0;
            int starterIdx = 0;
            foreach (ushort holderId in comboHolders)
            {
                var chain = new List<ushort>(5);
                while (chain.Count < 4 && starterIdx < starters.Count)
                {
                    ushort st = starters[starterIdx++];
                    if (assignedInCombo.Add(st))
                    {
                        chain.Add(st);
                    }
                }
                if (finisherIdx < finishers.Count)
                {
                    ushort fin = finishers[finisherIdx++];
                    if (assignedInCombo.Add(fin))
                    {
                        chain.Add(fin);
                    }
                }
                while (chain.Count < 5 && starterIdx < starters.Count)
                {
                    ushort st = starters[starterIdx++];
                    if (assignedInCombo.Add(st))
                    {
                        chain.Add(st);
                    }
                }
                if (chain.Count > 0)
                {
                    combos[holderId] = chain.ToArray();
                }
            }

            // Slots 6..11: Buff #262 first, then leftover high-tier burst skills (e.g. Lv60..95)
            List<ushort> dkStandalone = levels.Keys
                .Where(id => !slottedIds.Contains(id)
                    && !assignedInCombo.Contains(id)
                    && byId.TryGetValue(id, out var sk)
                    && !sk.Passive
                    && !sk.Expert
                    && sk.ComboSet == null
                    && !IsNonCombatUtilitySkill(character.Job, character.Growth, id, isSupportBuild)
                    && Cn115AiProfessionProfiles.GetAwakeningUltimateTier(character.Job, character.Growth, sk) == 0)
                .OrderByDescending(id => IsLikelyCoreBuff(character.Job, byId[id], character.Growth, isSupportBuild) ? 10000 : ScoreQuickbarSkill(byId[id], character, isSupportBuild))
                .ThenBy(id => id)
                .ToList();

            byte extSlot = 6;
            foreach (ushort id in dkStandalone)
            {
                if (extSlot >= 12)
                {
                    break;
                }
                usedSlots.Add(extSlot);
                slottedIds.Add(id);
                rows.Add(new LearnedSkillRecord(extSlot++, id, levels[id]));
            }

            if (awak1 is { } dkA1)
            {
                usedSlots.Add(12);
                slottedIds.Add(dkA1.Key);
                rows.Add(new LearnedSkillRecord(12, dkA1.Key, dkA1.Value));
            }
            if (awak2 is { } dkA2)
            {
                usedSlots.Add(13);
                slottedIds.Add(dkA2.Key);
                rows.Add(new LearnedSkillRecord(13, dkA2.Key, dkA2.Value));
            }

            PlaceRemainingCompact(levels, byId, slottedIds, usedSlots, rows, character, isSupportBuild);
            return rows.OrderBy(r => r.Slot).ToArray();
        }

        // Standard professions (all 70 non-DK branches incl. Creator & all 5 official Buffers):
        //   Slots 0..11 (a..y): 12 highest-value non-ultimate active skills (main buff, sub-buffs, heals/shields,
        //                       Lv95/80/75/70/60/45 cube bursts, AND any skillId > 511 forced into quickbar!).
        //   Slot 12 (awaken1): Real 1st Awakening active skill (50lv ultimate / buffer sun 1A).
        //   Slot 13 (awaken2): Real 2nd Awakening active skill (85lv ultimate).
        //   Slots 14..127: 3A, passives, overflow actives, utilities (kept strictly < 128 for DLL cache limit).
        List<KeyValuePair<ushort, byte>> combatActives = levels
            .Where(kv => byId.TryGetValue(kv.Key, out var sk)
                && !sk.Passive
                && !sk.Expert
                && sk.ComboSet == null
                && Cn115AiProfessionProfiles.GetAwakeningUltimateTier(character.Job, character.Growth, sk) == 0
                && !IsNonCombatUtilitySkill(character.Job, character.Growth, kv.Key, isSupportBuild))
            .OrderByDescending(kv => ScoreQuickbarSkill(byId[kv.Key], character, isSupportBuild))
            .ThenByDescending(kv => kv.Value)
            .ThenByDescending(kv => byId[kv.Key].RequiredLevel)
            .ThenBy(kv => kv.Key)
            .ToList();

        byte quickSlot = 0;
        foreach (KeyValuePair<ushort, byte> kv in combatActives)
        {
            if (quickSlot >= 12)
            {
                break;
            }
            usedSlots.Add(quickSlot);
            slottedIds.Add(kv.Key);
            rows.Add(new LearnedSkillRecord(quickSlot++, kv.Key, kv.Value));
        }

        if (awak1 is { } a1)
        {
            usedSlots.Add(12);
            slottedIds.Add(a1.Key);
            rows.Add(new LearnedSkillRecord(12, a1.Key, a1.Value));
        }

        if (awak2 is { } a2)
        {
            usedSlots.Add(13);
            slottedIds.Add(a2.Key);
            rows.Add(new LearnedSkillRecord(13, a2.Key, a2.Value));
        }

        PlaceRemainingCompact(levels, byId, slottedIds, usedSlots, rows, character, isSupportBuild);
        return rows.OrderBy(r => r.Slot).ToArray();
    }

    private static void PlaceRemainingCompact(
        Dictionary<ushort, byte> levels,
        IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> byId,
        HashSet<ushort> slottedIds,
        HashSet<byte> usedSlots,
        List<LearnedSkillRecord> rows,
        CharacterRecord character,
        bool isSupportBuild)
    {
        // Order remaining so 3A, overflow combat actives, and passives ALWAYS sit in slots 14..127 (before DLL 128-slot cap),
        // while blacklisted utility grants fall to the end.
        IEnumerable<KeyValuePair<ushort, byte>> ordered = levels
            .Where(kv => !slottedIds.Contains(kv.Key))
            .OrderByDescending(kv =>
            {
                if (!byId.TryGetValue(kv.Key, out var sk)) return 0;
                if (Cn115AiProfessionProfiles.GetAwakeningUltimateTier(character.Job, character.Growth, sk) == 3) return 400;
                if (!sk.Passive && !IsNonCombatUtilitySkill(character.Job, character.Growth, kv.Key, isSupportBuild)) return 300 + sk.RequiredLevel;
                if (sk.Passive) return 200 + sk.RequiredLevel;
                return 10;
            })
            .ThenBy(kv => kv.Key);

        foreach (KeyValuePair<ushort, byte> kv in ordered)
        {
            byte res = AllocateReserveCompact(usedSlots);
            usedSlots.Add(res);
            rows.Add(new LearnedSkillRecord(res, kv.Key, kv.Value));
        }
    }

    private static int ScoreQuickbarSkill(PvfSkillCatalog.Skill skill, CharacterRecord character, bool isSupportBuild)
    {
        AiBranchProfile branch = Cn115AiProfessionProfiles.GetBranch(character.Job, character.Growth);
        bool ownBranch = character.Growth > 0 && skill.Growths.Contains(character.Growth);
        int branchBonus = ownBranch ? 180 : 0;

        // DLL hard constraint: any active skill with id > 511 CANNOT be queried/bound outside slots 0..13!
        int highIdBonus = skill.Id > 511 ? 3000 : 0;

        // Authoritative main buff MUST occupy slot 0..11
        if (branch.MainBuffs.Contains(skill.Id) || (character.Job == 4 && character.Growth == 1 && !isSupportBuild && skill.Id == 258))
        {
            return 5000 + highIdBonus;
        }
        // Buffer critical kit: sub-buffs, heals, shields, revives MUST occupy slots 0..11
        if (isSupportBuild && branch.IsBuffer)
        {
            if (branch.Heals.Contains(skill.Id)) return 4600 + highIdBonus;
            if (branch.SubBuffs.Contains(skill.Id)) return 4500 + highIdBonus;
            if (branch.Shields.Contains(skill.Id)) return 4400 + highIdBonus;
            if (branch.Revives.Contains(skill.Id)) return 4300 + highIdBonus;
        }
        // Non-buffer authoritative sub-buffs & party heals/shields (Nen Guard, Campfire, Divine Sanctuary)
        if (branch.SubBuffs.Contains(skill.Id))
        {
            return 4200 + highIdBonus;
        }
        if (branch.Heals.Contains(skill.Id) || branch.Shields.Contains(skill.Id))
        {
            return 3800 + highIdBonus;
        }
        if (IsLikelyCoreBuff(character.Job, skill, character.Growth, isSupportBuild))
        {
            return 4100 + skill.RequiredLevel + branchBonus + highIdBonus;
        }

        // Creator series activators (250..410): keep all learned series on the quickbar!
        if (character.Job == 10 && skill.RequiredLevel >= 15)
        {
            return 2500 + skill.RequiredLevel * 10 + highIdBonus;
        }

        // Penalize skills that require another skill active/stance (e.g. FlowMind derivatives) unless nothing better exists
        AiSkillMeta? meta = Cn115AiProfessionProfiles.GetSkillMeta(character.Job, skill.Id);
        int prereqPenalty = (meta != null && (meta.Flags & AiSkillFlags.RequiresPrereqSkill) != 0) ? -400 : 0;

        // Prefer highest-tier cube burst skills (Lv95 > Lv80 > Lv75 > Lv70 > Lv60 > Lv45 > Lv40 > Lv35...)
        int cmdBonus = skill.Command.Length > 0 ? 35 : 0;
        return 1000 + skill.RequiredLevel * 14 + branchBonus + cmdBonus + prereqPenalty + highIdBonus;
    }

    private static byte AllocateReserveCompact(HashSet<byte> used)
    {
        for (int slot = 14; slot < 198; slot++)
        {
            byte b = (byte)slot;
            if (!used.Contains(b))
            {
                return b;
            }
        }
        throw new InvalidDataException("Skill reserve slots (14..197) exhausted");
    }

    /// <summary>
    /// Projects a character's skill page into an AI-friendly N1382 skill list without mutating persistence:
    /// - For Dark Knight (Job 9), since N1382 has no Combos field, projects the strongest learned active skills
    ///   directly onto slots 0..11 so the AI unleashes real cube skills instead of clicking empty combo holders.
    /// - Applies safe BuffSwap effective level bonus (+0..+10, clamped to skill.Maximum) to the registered buff skill.
    /// - Keeps all emitted skill slots compact (&lt; 128) so gf115_elite_companion.dll never truncates them.
    /// </summary>
    public LearnedSkillRecord[] ProjectSkillsForAiSnapshot(
        CharacterRecord character,
        SkillPageRecord page,
        ushort buffSwapSkillId = 0,
        byte buffSwapBonusLevels = 0)
    {
        PvfSkillCatalog.Profession prof = catalog.For(character.Job);
        IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> byId = prof.ById;
        bool isSupportBuild = ResolveIsSupportBuild(character, page);

        LearnedSkillRecord[] source = page.Skills;
        if (character.Job == 9 && source.Any(s => byId.TryGetValue(s.Id, out var sk) && sk.ComboSet != null))
        {
            // Dark Knight snapshot projection: place Buff #262 + top 11 direct combat actives on slots 0..11,
            // real 1A on slot 12, real 2A on slot 13, and remaining skills compactly on 14..127.
            var dkLevels = source.ToDictionary(s => s.Id, s => s.Level);
            var projected = new List<LearnedSkillRecord>(source.Length);
            var used = new HashSet<byte>();
            var placed = new HashSet<ushort>();

            var actives = dkLevels
                .Where(kv => byId.TryGetValue(kv.Key, out var sk)
                    && !sk.Passive
                    && !sk.Expert
                    && sk.ComboSet == null
                    && Cn115AiProfessionProfiles.GetAwakeningUltimateTier(character.Job, character.Growth, sk) == 0
                    && !IsNonCombatUtilitySkill(character.Job, character.Growth, kv.Key, isSupportBuild))
                .OrderByDescending(kv => ScoreQuickbarSkill(byId[kv.Key], character, isSupportBuild))
                .ThenByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key)
                .ToList();

            byte q = 0;
            foreach (var kv in actives)
            {
                if (q >= 12) break;
                used.Add(q);
                placed.Add(kv.Key);
                projected.Add(new LearnedSkillRecord(q++, kv.Key, kv.Value));
            }
            foreach (var kv in dkLevels)
            {
                if (placed.Contains(kv.Key) || !byId.TryGetValue(kv.Key, out var sk)) continue;
                byte tier = Cn115AiProfessionProfiles.GetAwakeningUltimateTier(character.Job, character.Growth, sk);
                if (tier == 1 && !used.Contains(12))
                {
                    used.Add(12);
                    placed.Add(kv.Key);
                    projected.Add(new LearnedSkillRecord(12, kv.Key, kv.Value));
                }
                else if (tier == 2 && !used.Contains(13))
                {
                    used.Add(13);
                    placed.Add(kv.Key);
                    projected.Add(new LearnedSkillRecord(13, kv.Key, kv.Value));
                }
            }
            PlaceRemainingCompact(dkLevels, byId, placed, used, projected, character, isSupportBuild);
            source = projected.OrderBy(r => r.Slot).ToArray();
        }

        // Apply optional BuffSwap effective level boost (clamped strictly to skill.Maximum) & compact slots > 127.
        var usedCompact = new HashSet<byte>(source.Where(s => s.Slot < 128).Select(s => s.Slot));
        var result = new List<LearnedSkillRecord>(source.Length);
        foreach (LearnedSkillRecord row in source.OrderBy(s => s.Slot))
        {
            byte level = row.Level;
            if (buffSwapSkillId != 0 && buffSwapBonusLevels > 0 && row.Id == buffSwapSkillId && byId.TryGetValue(row.Id, out var sk))
            {
                int boosted = Math.Min(Math.Max(sk.Maximum, (int)level), level + buffSwapBonusLevels);
                level = (byte)Math.Clamp(boosted, level, byte.MaxValue);
            }
            byte slot = row.Slot;
            if (slot >= 128)
            {
                for (int cand = 14; cand < 128; cand++)
                {
                    if (usedCompact.Add((byte)cand))
                    {
                        slot = (byte)cand;
                        break;
                    }
                }
            }
            result.Add(new LearnedSkillRecord(slot, row.Id, level));
        }

        return result.OrderBy(r => r.Slot).Take(255).ToArray();
    }

    private void FillAutoCustomizations(
        CharacterRecord character,
        LearnedSkillRecord[] learned,
        IReadOnlyDictionary<ushort, PvfSkillCatalog.Skill> byId,
        bool isSupportBuild,
        byte[] enhancement,
        byte[] evolution)
    {
        int evoBudget = Math.Min(5, CustomizationBudget(character));
        var quickbarIds = learned.Where(s => s.Slot < 12).Select(s => s.Id).ToHashSet();
        var levelById = learned.ToDictionary(s => s.Id, s => s.Level);
        AiBranchProfile branch = Cn115AiProfessionProfiles.GetBranch(character.Job, character.Growth);

        // Allow passive VP skills too (fixes Creator's 12 passive VP damage skills + Fighter/Priest/Thief/MMage passive VPs!),
        // strictly prioritizing skills that are ACTUALLY on quickbar 0..11 (or passive/Creator VPs) and heavily invested.
        List<PvfSkillCatalog.Skill> customizable = learned
            .Where(s => byId.ContainsKey(s.Id))
            .Select(s => byId[s.Id])
            .Where(s => s.ComboSet == null && s.Variation != null)
            .OrderByDescending(s =>
            {
                bool onQuickbar = quickbarIds.Contains(s.Id);
                bool passiveVp = s.Passive;
                int slotBonus = onQuickbar ? 2000 : (passiveVp ? 1600 : 0);
                int bufferBonus = (isSupportBuild && branch.IsBuffer && (branch.Heals.Contains(s.Id) || branch.Shields.Contains(s.Id) || branch.SubBuffs.Contains(s.Id))) ? 500 : 0;
                int lvInvested = levelById.GetValueOrDefault(s.Id) * 20;
                return slotBonus + bufferBonus + lvInvested + s.RequiredLevel * 10;
            })
            .ThenByDescending(s => s.RequiredLevel)
            .ThenBy(s => s.Id)
            .ToList();

        // Enhancement: 3 slots x 7 bytes [u16 skillId, u32 intension(1|2), u8 0]
        // For Buffers prefer option 2 (often cooldown reduction) when available; for DPS prefer option 1 (attack power).
        int enhIdx = 0;
        foreach (PvfSkillCatalog.Skill sk in customizable)
        {
            if (enhIdx >= 3)
            {
                break;
            }
            if (sk.Variation is not { Intensions.Length: > 0 } variation)
            {
                continue;
            }
            uint choice = (isSupportBuild && branch.IsBuffer && variation.Intensions.Contains(2))
                ? 2u
                : (uint)variation.Intensions[0];
            if (choice is not (1 or 2))
            {
                continue;
            }
            int offset = enhIdx * 7;
            Array.Clear(enhancement, offset, 7);
            BinaryPrimitives.WriteUInt16LittleEndian(enhancement.AsSpan(offset, 2), sk.Id);
            BinaryPrimitives.WriteUInt32LittleEndian(enhancement.AsSpan(offset + 2, 4), choice);
            enhancement[offset + 6] = 0;
            enhIdx++;
        }

        // Evolution: up to evoBudget (max 5) slots x 8 bytes [u16 skillId, u32 option(1|2), u8 0, u8 0]
        int evoIdx = 0;
        foreach (PvfSkillCatalog.Skill sk in customizable)
        {
            if (evoIdx >= evoBudget)
            {
                break;
            }
            if (sk.Variation is not { Options.Length: > 0 } variation)
            {
                continue;
            }
            uint choice = (uint)variation.Options[0];
            if (choice is not (1 or 2))
            {
                continue;
            }
            int offset = evoIdx * 8;
            Array.Clear(evolution, offset, 8);
            BinaryPrimitives.WriteUInt16LittleEndian(evolution.AsSpan(offset, 2), sk.Id);
            BinaryPrimitives.WriteUInt32LittleEndian(evolution.AsSpan(offset + 2, 4), choice);
            evolution[offset + 6] = 0;
            evolution[offset + 7] = 0;
            evoIdx++;
        }
    }

    private static int CountActiveOptions(byte[] bytes, int width)
    {
        int count = 0;
        for (int i = 0; i + width <= bytes.Length; i += width)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i, 2));
            uint opt = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i + 2, 4));
            if (id != 0 && opt is 1 or 2)
            {
                count++;
            }
        }
        return count;
    }

    private static bool SkillPagesEqual(SkillPageRecord a, SkillPageRecord b)
    {
        if (a.Skills.Length != b.Skills.Length
            || a.Points != b.Points
            || !a.Enhancement.AsSpan().SequenceEqual(b.Enhancement)
            || !a.Evolution.AsSpan().SequenceEqual(b.Evolution))
        {
            return false;
        }
        for (int i = 0; i < a.Skills.Length; i++)
        {
            if (a.Skills[i] != b.Skills[i])
            {
                return false;
            }
        }
        int aCombos = a.Combos?.Count ?? 0;
        int bCombos = b.Combos?.Count ?? 0;
        if (aCombos != bCombos)
        {
            return false;
        }
        if (a.Combos != null && b.Combos != null)
        {
            foreach (var kv in a.Combos)
            {
                if (!b.Combos.TryGetValue(kv.Key, out ushort[]? other) || !kv.Value.AsSpan().SequenceEqual(other))
                {
                    return false;
                }
            }
        }
        return true;
    }
}
