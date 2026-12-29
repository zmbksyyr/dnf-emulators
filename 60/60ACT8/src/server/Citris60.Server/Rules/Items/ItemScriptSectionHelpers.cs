using System.Globalization;

namespace Citris60.Server;

/// <summary>
/// 物品与经济规则模块内部脚本段落解析与 INI 读取辅助工具。
/// 1:1 对应 quest_progress.h (ReadQuestFields/QuestInteger) 与 drop_rules.h (ReadDropSections/DropNumbers) 的解析语义。
/// </summary>
internal static class ItemScriptSectionHelpers
{
    public static uint ReadIniUInt(string section, string key, int defaultValue, string filePath)
        => IniFile.ReadUInt(filePath, section, key, defaultValue);

    public static Dictionary<string, List<List<string>>> ReadQuestFields(string source)
    {
        var fields = new Dictionary<string, List<List<string>>>(StringComparer.Ordinal);
        List<string>? values = null;
        foreach (string token in PvfScriptHelpers.ItemScriptTokens(source))
        {
            if (token.Length > 0 && token[0] == '[')
            {
                if (token.Length > 1 && token[1] == '/')
                {
                    values = null;
                }
                else
                {
                    if (!fields.TryGetValue(token, out var groups))
                    {
                        groups = [];
                        fields[token] = groups;
                    }
                    values = [];
                    groups.Add(values);
                }
            }
            else if (values is not null)
            {
                values.Add(token);
            }
        }
        return fields;
    }

    public static bool QuestInteger(string text, out int value)
    {
        value = 0;
        if (string.IsNullOrEmpty(text))
            return false;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ||
            !double.IsFinite(number) ||
            number < int.MinValue ||
            number > int.MaxValue)
        {
            return false;
        }
        value = (int)number;
        return true;
    }

    public static List<string> QuestValues(Dictionary<string, List<List<string>>> fields, string tag)
    {
        return fields.TryGetValue(tag, out var groups) && groups.Count == 1
            ? groups[0]
            : [];
    }

    public static bool QuestNumbers(Dictionary<string, List<List<string>>> fields, string tag, out List<int> result)
    {
        result = [];
        if (!fields.TryGetValue(tag, out var groups))
            return true;
        if (groups.Count != 1)
            return false;
        foreach (string token in groups[0])
        {
            if (!QuestInteger(token, out int number))
            {
                result.Clear();
                return false;
            }
            result.Add(number);
        }
        return true;
    }

    public static Dictionary<string, List<string>> ReadDropSections(string text)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string section = string.Empty;
        foreach (string token in PvfScriptHelpers.ItemScriptTokens(text))
        {
            if (section == "[independent drop]" && (token == "[list]" || token == "[/list]"))
            {
                if (!result.TryGetValue(section, out var indepList))
                {
                    indepList = [];
                    result[section] = indepList;
                }
                indepList.Add($"`{token}`");
                continue;
            }
            if (token.Length > 0 && token[0] == '[')
            {
                section = token.Length > 1 && token[1] != '/' ? token : string.Empty;
            }
            else if (section.Length > 0)
            {
                if (!result.TryGetValue(section, out var list))
                {
                    list = [];
                    result[section] = list;
                }
                list.Add(token);
            }
        }
        return result;
    }

    public static bool DropNumber(string token, out double value)
    {
        value = 0;
        return !string.IsNullOrEmpty(token) &&
               double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               double.IsFinite(value);
    }

    public static List<double> DropNumbers(Dictionary<string, List<string>> sections, string tag)
    {
        var result = new List<double>();
        if (!sections.TryGetValue(tag, out var tokens))
            return result;
        foreach (string token in tokens)
        {
            if (!DropNumber(token, out double value))
                return [];
            result.Add(value);
        }
        return result;
    }

    public static bool StrictInt64(string token, out long value)
    {
        value = 0;
        return !string.IsNullOrEmpty(token) &&
               long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    public static bool StrictUInt64(string token, out ulong value)
    {
        value = 0;
        if (string.IsNullOrEmpty(token) || token[0] == '-')
            return false;
        return ulong.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    public static bool StrictNonNegativeFloat(string token, out float value)
    {
        value = 0;
        return !string.IsNullOrEmpty(token) &&
               float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               float.IsFinite(value) &&
               value >= 0f;
    }

    public static bool AllZero(ReadOnlySpan<byte> tail)
    {
        for (int i = 0; i < tail.Length; i++)
        {
            if (tail[i] != 0)
                return false;
        }
        return true;
    }
}
