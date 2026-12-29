using System.Text;

namespace Citris60.Server;

/// <summary>
/// 常驻开放日程覆盖配置解析与 PVF chn_schedule.etc 交叉核验规则（对应 C++ data/schedule_data.cpp，供 GameServices.OpenSchedules 调用）。
/// </summary>
public static class ScheduleDataRules
{
    public static List<(uint Type, uint Id)> LoadOpenSchedules(PvfReader? pvf, ServerConfig? config) =>
        LoadOpenSchedules(pvf, config?.ScheduleOverridesPath);

    public static List<(uint Type, uint Id)> LoadOpenSchedules(PvfReader? pvf, string? scheduleOverridesPath)
    {
        if (pvf is null || !pvf.Ok || string.IsNullOrEmpty(scheduleOverridesPath) || !File.Exists(scheduleOverridesPath))
            return [];

        byte[] rawBytes;
        try
        {
            rawBytes = File.ReadAllBytes(scheduleOverridesPath);
        }
        catch
        {
            return [];
        }

        ReadOnlySpan<byte> body = rawBytes;
        if (body.Length >= 3 && body[0] == 0xEF && body[1] == 0xBB && body[2] == 0xBF)
            body = body[3..];

        string overridesText = Encoding.Latin1.GetString(body);
        return ParseOpenSchedules(pvf.ReadText("etc/chn_schedule.etc"), overridesText);
    }

    public static List<(uint Type, uint Id)> ParseOpenSchedules(string pvfScheduleScript, string overridesText)
    {
        if (!QuestRules.QuestNumbers(QuestRules.ReadQuestFields(overridesText ?? string.Empty), "[always open]", out List<int> rows) ||
            (rows.Count % 2) != 0)
        {
            return [];
        }

        var pvfFields = QuestRules.ReadQuestFields(pvfScheduleScript ?? string.Empty);
        var parsed = new List<(uint Type, uint Id)>(rows.Count / 2);

        for (int i = 0; i < rows.Count; i += 2)
        {
            int scheduleType = rows[i];
            int scheduleId = rows[i + 1];
            if (scheduleType < 0 || scheduleType > 1 || scheduleId <= 0)
                return [];

            string sectionTag = scheduleType == 0 ? "[dungeon]" : "[quest]";
            if (!QuestRules.QuestNumbers(pvfFields, sectionTag, out List<int> known) || (known.Count % 12) != 0)
                return [];

            bool present = false;
            for (int j = 0; j < known.Count; j += 12)
            {
                if (known[j] == scheduleId)
                {
                    present = true;
                    break;
                }
            }

            if (!present)
            {
                DnfLog.Warn("server", $"Schedule override missing from Citris PVF type={scheduleType} id={scheduleId}");
                return [];
            }

            var entry = ((uint)scheduleType, (uint)scheduleId);
            if (!parsed.Contains(entry))
                parsed.Add(entry);
        }

        return parsed;
    }
}
