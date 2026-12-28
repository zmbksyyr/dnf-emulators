using System.Text;

namespace Citris60.Server;

/// <summary>
/// 教学模块完成状态、职业转职起始等级与升级属性成长计算（对应 C++ data/character_progression.cpp 与模块成长部分）。
/// </summary>
public sealed partial class CharacterStore
{
    public bool CompleteTutorial(long characterId) =>
        CompleteModule(characterId, 31);

    public bool CompleteModule(long characterId, byte module)
    {
        lock (_mutex)
        {
            if (_db is null || characterId <= 0 || module >= 66)
                return false;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return false;

            return CompleteModuleLocked(characterId, module, out _) && tx.Commit();
        }
    }

    internal bool CompleteModuleLocked(long characterId, byte module, out bool inserted)
    {
        inserted = false;
        if (characterId <= 0 || module >= 66)
            return false;

        bool ok;
        using (var statement = Prepare("INSERT OR IGNORE INTO character_modules(character_id,module_id) VALUES(?1,?2);"))
        {
            ok = statement.IsValid;
            if (ok)
            {
                statement.BindInt64(1, characterId);
                statement.BindInt(2, module);
                ok = statement.StepDone();
                inserted = ok && Changes() == 1;
            }
        }

        if (ok && module == 31)
        {
            using (var markIntro = Prepare("INSERT OR IGNORE INTO character_modules(character_id,module_id) VALUES(?1,30);"))
            {
                ok = markIntro.IsValid;
                if (ok)
                {
                    markIntro.BindInt64(1, characterId);
                    ok = markIntro.StepDone();
                }
            }

            if (ok)
            {
                using var completed = Prepare(
                    "UPDATE characters SET tutorial_completed=1,updated_at=CURRENT_TIMESTAMP WHERE character_id=?1;");
                ok = completed.IsValid;
                if (ok)
                {
                    completed.BindInt64(1, characterId);
                    ok = completed.StepDone() && Changes() == 1;
                }
            }
        }

        return ok;
    }

    public List<byte> ListCompletedModules(long characterId)
    {
        var result = new List<byte>();
        lock (_mutex)
        {
            if (_db is null || characterId <= 0)
                return result;

            using var statement = Prepare(
                "SELECT module_id FROM character_modules WHERE character_id=?1 ORDER BY module_id;");
            if (!statement.IsValid)
                return result;

            statement.BindInt64(1, characterId);
            while (statement.StepRow())
            {
                result.Add(statement.ColByte(0));
            }
            return result;
        }
    }

    public bool SetCharacterGrowth(byte job, byte growType, IReadOnlyList<int> growth)
    {
        lock (_mutex)
        {
            if (growth is null || growth.Count != CharacterGrowthAndSkillRules.GrowthColumns.Length)
                return false;

            _growth[(ushort)((job << 8) | growType)] = [.. growth];
            return true;
        }
    }

    public bool SetCareerStartLevel(byte job, byte growType, byte level)
    {
        lock (_mutex)
        {
            if (job > 6 || growType == 0 || growType > 4 || level == 0)
                return false;

            ushort key = (ushort)((job << 8) | growType);
            if (_careerStartLevels.TryGetValue(key, out byte existing) && existing != level)
                return false;

            _careerStartLevels[key] = level;
            return true;
        }
    }

    internal bool CareerGrowthDeltaLocked(byte job, byte growType, int previousLevel, int level, List<int> delta)
    {
        if (delta is null)
            return false;

        if (!_growth.TryGetValue((ushort)(job << 8), out List<int>? baseGrowth) ||
            !_growth.TryGetValue((ushort)((job << 8) | growType), out List<int>? careerGrowth) ||
            previousLevel < 1 || level < 1)
        {
            return false;
        }

        int careerLevels = 0;
        if (growType != 0)
        {
            if (!_careerStartLevels.TryGetValue((ushort)((job << 8) | growType), out byte startLevel))
                return false;

            careerLevels = Math.Max(0, level - startLevel) - Math.Max(0, previousLevel - startLevel);
        }

        delta.Clear();
        int columnCount = CharacterGrowthAndSkillRules.GrowthColumns.Length;
        for (int i = 0; i < columnCount; i++)
        {
            long value = (long)baseGrowth[i] * (level - previousLevel - careerLevels) +
                         (long)careerGrowth[i] * careerLevels;
            if (value < int.MinValue || value > int.MaxValue)
                return false;
            delta.Add((int)value);
        }

        return true;
    }

    internal bool ApplyLevelGrowthLocked(long characterId, int previousLevel, int level, IReadOnlyList<int> growth)
    {
        string[] columns = CharacterGrowthAndSkillRules.GrowthColumns;
        if (growth is null || growth.Count != columns.Length)
            return false;

        var sql = new StringBuilder("UPDATE characters SET level=?2");
        var bounds = new StringBuilder();
        for (int i = 0; i < columns.Length; i++)
        {
            string column = columns[i];
            string valueExpr = $"{column}+?{i + 3}";
            bool wide = i is 0 or 1 or 10 or 18;
            bool speed = i is 13 or 14 or 15;
            string minBound = (wide || speed) ? "0" : "-32768";
            string maxBound = wide ? "4294967295" : speed ? "65535" : "32767";

            sql.Append(',').Append(column).Append('=').Append(valueExpr);
            bounds.Append(" AND typeof(").Append(column).Append(")='integer' AND (")
                  .Append(valueExpr).Append(") BETWEEN ").Append(minBound).Append(" AND ").Append(maxBound);
        }

        sql.Append(" WHERE character_id=?1").Append(bounds).Append(';');
        using var grow = Prepare(sql.ToString());
        if (!grow.IsValid)
            return false;

        grow.BindInt64(1, characterId);
        grow.BindInt(2, level);
        long levelDiff = (long)level - previousLevel;
        for (int i = 0; i < growth.Count; i++)
        {
            grow.BindInt64(i + 3, growth[i] * levelDiff);
        }

        return grow.StepDone() && Changes() == 1;
    }
}
