namespace Citris60.Server;

/// <summary>
/// 会话层公会技能被动经验加成计算（对应 C++ session/guild_skill_effects.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal bool guildSkillExperience(uint baseExp, out uint bonus)
    {
        bonus = 0;
        if (!services.Characters.ReadGuild(character.selectedCharacter.CharacterId, out GuildState guild))
            return false;

        // A66 CUser::gainGuildSkillExp 将见习成员（grade 0）排除在公会经验技能加成之外。
        // 直接读取当前数据库归属状态，不依赖可能滞后的会话缓存。
        if (guild.Id == 0 || guild.MemberGrade == 0)
            return true;

        int learnedIndex = -1;
        for (int i = 0; i < guild.Skills.Count; i++)
        {
            if (guild.Skills[i].Id == 201)
            {
                learnedIndex = i;
                break;
            }
        }
        if (learnedIndex < 0)
            return true;

        GuildSkillLevel learned = guild.Skills[learnedIndex];
        if (services.Pvf is null || character.selectedCharacter.Job >= CharacterGrowthAndSkillRules.SkillListPaths.Length)
        {
            DnfLog.Warn("guild", $"skill experience skipped due to invalid job={character.selectedCharacter.Job} or missing PVF");
            return true;
        }

        string skillListText = services.Pvf.ReadText("skill/" + CharacterGrowthAndSkillRules.SkillListPaths[character.selectedCharacter.Job]);
        if (!PvfScriptHelpers.FindListPath(skillListText, 201, out string path))
        {
            DnfLog.Warn("guild", $"guild skill 201 missing in skill list job={character.selectedCharacter.Job}; skipping bonus");
            return true;
        }

        string skillText = CharacterGrowthAndSkillRules.LearningText(services.Pvf.ReadText("skill/" + PvfScriptHelpers.LowerPath(path)));
        List<int> values = CharacterGrowthAndSkillRules.LearningNumbers(skillText, "level info");
        if (values.Count <= 1 || values[0] != 1 || learned.Level == 0)
        {
            DnfLog.Warn("guild", $"guild skill 201 [level info] invalid or level=0 path={path}; skipping bonus");
            return true;
        }

        int skillIndex = Math.Min((int)learned.Level, values.Count - 1);
        if (values[skillIndex] < 0)
        {
            DnfLog.Warn("guild", $"guild skill 201 negative bonus at level={learned.Level}; skipping bonus");
            return true;
        }

        ulong value = (ulong)baseExp * (uint)values[skillIndex] / 100UL;
        if (value > uint.MaxValue)
        {
            DnfLog.Warn("guild", $"guild skill bonus overflow base={baseExp} rate={values[skillIndex]}; skipping bonus");
            return true;
        }

        bonus = (uint)value;
        return true;
    }
}
