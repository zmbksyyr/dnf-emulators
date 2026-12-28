using System.Globalization;

namespace Citris60.Server;

/// <summary>
/// PVP 段位经验阈值与段位区间查询规则（对应 C++ pvp_progress.h PvpProgressRules）。
/// </summary>
public sealed class PvpProgressRules
{
    public List<uint> Thresholds { get; set; } = [0];

    public byte Grade(uint experience)
    {
        byte result = 0;
        for (int i = 1; i < Thresholds.Count; i++)
        {
            if (experience >= Thresholds[i])
                result = (byte)i;
            else
                break;
        }
        return result;
    }

    public uint Lower(byte grade)
        => grade < Thresholds.Count ? Thresholds[grade] : Thresholds[^1];

    public uint Upper(byte grade)
        => (int)grade + 1 < Thresholds.Count ? Thresholds[grade + 1] : Thresholds[^1];

    /// <summary>
    /// 从 PVF etc/pvp_ref.etc 解析 [pvp experience] 段位经验表（对应 pvp_progress.h ReadPvpProgress）。
    /// </summary>
    public static PvpProgressRules ReadPvpProgress(PvfReader pvf)
    {
        var result = new PvpProgressRules();
        if (pvf is null || !pvf.Ok)
            return result;

        List<double> rows = ReadPvpExperienceNumbers(pvf.ReadText("etc/pvp_ref.etc"));
        if ((rows.Count % 2) != 0)
            return result;

        for (int i = 0; i < rows.Count; i += 2)
        {
            if (rows[i] != result.Thresholds.Count ||
                rows[i] > 34 ||
                rows[i + 1] <= result.Thresholds[^1] ||
                rows[i + 1] > int.MaxValue ||
                Math.Floor(rows[i + 1]) != rows[i + 1])
            {
                return new PvpProgressRules();
            }

            result.Thresholds.Add((uint)rows[i + 1]);
        }

        return result;
    }

    private static List<double> ReadPvpExperienceNumbers(string text)
    {
        var sectionTokens = new List<string>();
        string section = string.Empty;

        foreach (string token in PvfScriptHelpers.ItemScriptTokens(text))
        {
            if (section == "[independent drop]" && token is "[list]" or "[/list]")
                continue;

            if (token.Length > 0 && token[0] == '[')
            {
                section = token.Length > 1 && token[1] != '/' ? token : string.Empty;
            }
            else if (section == "[pvp experience]")
            {
                sectionTokens.Add(token);
            }
        }

        var values = new List<double>(sectionTokens.Count);
        foreach (string token in sectionTokens)
        {
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double val) ||
                !double.IsFinite(val))
            {
                return [];
            }
            values.Add(val);
        }
        return values;
    }
}

/// <summary>
/// PVP 单场对局单名角色结算原子更新项（对应 C++ pvp_progress.h / data/pvp_store.cpp PvpSettlement）。
/// </summary>
public sealed class PvpSettlement
{
    public long AccountId { get; set; }
    public long CharacterId { get; set; }
    public uint ExpectedExperience { get; set; }
    public byte ExpectedGrade { get; set; }
    public byte Grade { get; set; }
    public int ExperienceDelta { get; set; }
    public uint VictoryPoints { get; set; }
    public byte Outcome { get; set; }
}

/// <summary>
/// PVP 进度读取与 GM 指令解析、房间一键清怪排序规则
/// （对应 C++ pvp_progress.h / gm_command.h / gm_room_targets.h）。
/// </summary>
public static class GmCommandRules
{
    /// <summary>
    /// 从 PVF 读取 PVP 段位进度规则（与 C++ ReadPvpProgress 顶层函数保持同名调用入口）。
    /// </summary>
    public static PvpProgressRules ReadPvpProgress(PvfReader pvf)
        => PvpProgressRules.ReadPvpProgress(pvf);

    /// <summary>
    /// 统一将 "//xxx"、"!gm xxx"、"/gm xxx" 归一化为 "/gm xxx" 形式（对应 gm_command.h NormalizeGmCommandText）。
    /// </summary>
    public static bool NormalizeGmCommandText(string raw, out string normalized)
    {
        normalized = string.Empty;
        if (raw is null)
            return false;

        if (raw is "/gm" or "!gm" or "//")
        {
            normalized = "/gm";
            return true;
        }

        if (raw.StartsWith("/gm ", StringComparison.Ordinal) ||
            raw.StartsWith("!gm ", StringComparison.Ordinal))
        {
            normalized = "/gm " + raw[4..];
            return true;
        }

        if (raw.StartsWith("//", StringComparison.Ordinal) && raw.Length > 2 && raw[2] != '/')
        {
            int pos = 2;
            while (pos < raw.Length && raw[pos] == ' ')
                pos++;
            normalized = pos < raw.Length ? ("/gm " + raw[pos..]) : "/gm";
            return true;
        }

        return false;
    }

    /// <summary>
    /// 解析 GM 点券发放指令 `/gm cera &lt;amount&gt;`（对应 gm_command.h ParseGmCera）。
    /// </summary>
    public static bool ParseGmCera(string text, out uint amount)
    {
        amount = 0;
        if (string.IsNullOrEmpty(text))
            return false;

        List<string> tokens = CharacterGrowthAndSkillRules.SplitAsciiWhitespace(text);
        if (tokens.Count != 3 ||
            (tokens[0] != "/gm" && tokens[0] != "!gm") ||
            tokens[1] != "cera")
        {
            return false;
        }

        uint value = 0;
        foreach (char ch in tokens[2])
        {
            if (ch is < '0' or > '9')
                return false;
            uint digit = (uint)(ch - '0');
            if (value > ((uint)int.MaxValue - digit) / 10u)
                return false;
            value = value * 10u + digit;
        }

        if (value == 0)
            return false;

        amount = value;
        return true;
    }

    /// <summary>
    /// 解析 GM 完成任务指令 `/gm quest &lt;id&gt; [choice]`（对应 gm_command.h ParseGmQuest）。
    /// </summary>
    public static bool ParseGmQuest(string text, out ushort id, out ushort choice)
    {
        id = 0;
        choice = 0;
        if (string.IsNullOrEmpty(text))
            return false;

        List<string> tokens = CharacterGrowthAndSkillRules.SplitAsciiWhitespace(text);
        if (tokens.Count is < 3 or > 4 ||
            (tokens[0] != "!gm" && tokens[0] != "/gm") ||
            (tokens[1] != "quest" && tokens[1] != "questclear"))
        {
            return false;
        }

        Span<ushort> values = stackalloc ushort[2];
        int valueCount = tokens.Count - 2;
        for (int i = 0; i < valueCount; i++)
        {
            string tok = tokens[i + 2];
            uint parsed = 0;
            foreach (char ch in tok)
            {
                if (ch is < '0' or > '9')
                    return false;
                uint digit = (uint)(ch - '0');
                if (parsed > (ushort.MaxValue - digit) / 10u)
                    return false;
                parsed = parsed * 10u + digit;
            }
            values[i] = (ushort)parsed;
        }

        if (values[0] == 0 || values[0] == ushort.MaxValue)
            return false;

        id = values[0];
        choice = valueCount == 2 ? values[1] : (ushort)0;
        return true;
    }

    /// <summary>
    /// 解析 GM 一键批量完成任务指令 `/gm questclear [all|main|sub|daily|repeat|achieve]`（无参数=全部）。
    /// 返回规范化的分类键：all / epic / common / daily / repeat / achieve。
    /// </summary>
    public static bool ParseGmQuestClear(string text, out string mode)
    {
        mode = string.Empty;
        if (string.IsNullOrEmpty(text))
            return false;

        List<string> tokens = CharacterGrowthAndSkillRules.SplitAsciiWhitespace(text);
        if (tokens.Count is < 2 or > 3 ||
            (tokens[0] != "!gm" && tokens[0] != "/gm") ||
            tokens[1] is not ("questclear" or "qclear" or "clearquest"))
        {
            return false;
        }

        if (tokens.Count == 2)
        {
            mode = "all";
            return true;
        }

        mode = tokens[2].ToLowerInvariant() switch
        {
            "all" => "all",
            "main" or "epic" => "epic",
            "sub" or "side" or "common" => "common",
            "daily" => "daily",
            "repeat" or "repeatable" => "repeat",
            "achieve" or "achievement" => "achieve",
#if !VANILLA
            "abyss" or "hell" => "abyss",
#endif
            _ => string.Empty,
        };
        return mode.Length != 0;
    }

    /// <summary>
    /// 解析 GM 会员/黑钻开通指令 `/gm premium &lt;blackdiamond|monarch|expert&gt; &lt;days&gt;`（基元输出重载）。
    /// </summary>
    public static bool ParseGmPremium(string text, out ushort kind, out uint seconds)
    {
        kind = 0;
        seconds = 0;
        if (string.IsNullOrEmpty(text))
            return false;

        List<string> tokens = CharacterGrowthAndSkillRules.SplitAsciiWhitespace(text);
        if (tokens.Count != 4 ||
            (tokens[0] != "!gm" && tokens[0] != "/gm") ||
            tokens[1] != "premium")
        {
            return false;
        }

        ushort type = tokens[2] switch
        {
            "blackdiamond" => 256,
            "monarch" => 22,
            "expert" => 27,
            _ => 0,
        };

        uint duration = 0;
        foreach (char digitChar in tokens[3])
        {
            if (digitChar is < '0' or > '9')
                return false;
            uint digit = (uint)(digitChar - '0');
            if (duration > (3650u - digit) / 10u)
                return false;
            duration = duration * 10u + digit;
        }

        if (type == 0 || duration == 0 || duration > 3650u)
            return false;

        kind = type;
        seconds = duration * 86400u;
        return true;
    }

    /// <summary>
    /// 解析 GM 会员/黑钻开通指令（PremiumPurchase 输出重载，对应 gm_command.h ParseGmPremium）。
    /// </summary>
    public static bool ParseGmPremium(string text, out PremiumPurchase premium)
    {
        premium = new PremiumPurchase();
        if (!ParseGmPremium(text, out ushort kind, out uint seconds))
            return false;

        premium = new PremiumPurchase
        {
            Kind = kind,
            Seconds = seconds,
        };
        return true;
    }

    /// <summary>
    /// 解析 GM 疲劳/体力恢复指令 `/gm fatigue [remaining]` 或 `/gm stamina`（对应单机/GM 疲劳与虚弱恢复）。
    /// </summary>
    public static bool ParseGmFatigue(string text, out int? remaining)
    {
        remaining = null;
        if (string.IsNullOrEmpty(text))
            return false;

        List<string> tokens = CharacterGrowthAndSkillRules.SplitAsciiWhitespace(text);
        if (tokens.Count is < 2 or > 3 ||
            (tokens[0] != "!gm" && tokens[0] != "/gm") ||
            (tokens[1] != "fatigue" && tokens[1] != "stamina"))
        {
            return false;
        }

        if (tokens.Count == 2)
            return true;

        if (!TryParseUInt(tokens[2], 65535u, out uint val))
            return false;
        remaining = (int)val;
        return true;
    }

    /// <summary>
    /// 解析 GM 城镇传送指令 `/gm move [area] &lt;town&gt; &lt;area&gt; [x y]`（对应 DNF.exe `//move area`；可选坐标用于自动化测试）。
    /// </summary>
    public static bool ParseGmMove(string text, out byte town, out byte area, out ushort x, out ushort y)
    {
        town = 0;
        area = 0;
        x = 300;
        y = 300;
        if (string.IsNullOrEmpty(text))
            return false;

        List<string> tokens = CharacterGrowthAndSkillRules.SplitAsciiWhitespace(text);
        if (tokens.Count < 4 || (tokens[0] != "!gm" && tokens[0] != "/gm") || tokens[1] != "move")
            return false;

        int argStart = tokens[2] == "area" ? 3 : 2;
        int tail = tokens.Count - argStart;
        if (tail != 2 && tail != 4)
            return false;

        if (!TryParseUInt(tokens[argStart], byte.MaxValue, out uint t) ||
            !TryParseUInt(tokens[argStart + 1], byte.MaxValue, out uint a))
        {
            return false;
        }

        if (tail == 4)
        {
            if (!TryParseUInt(tokens[argStart + 2], ushort.MaxValue, out uint px) ||
                !TryParseUInt(tokens[argStart + 3], ushort.MaxValue, out uint py))
            {
                return false;
            }
            x = (ushort)px;
            y = (ushort)py;
        }

        town = (byte)t;
        area = (byte)a;
        return true;
    }

    /// <summary>
    /// s301：GM 直达副本指令 `/gm dgn &lt;dungeonId&gt; [difficulty] [mode]`（同 `/gm dungeon`）。
    /// 不走客户端选图，直接按 SELECT_DUNGEON 流程进图；供 grim02-04（101-103）这类选图节点不可点的废案副本用。
    /// </summary>
    public static bool ParseGmDungeon(string text, out ushort dungeonId, out byte difficulty, out byte mode)
    {
        dungeonId = 0;
        difficulty = 0;
        mode = 0;
        if (string.IsNullOrEmpty(text))
            return false;

        List<string> tokens = CharacterGrowthAndSkillRules.SplitAsciiWhitespace(text);
        if (tokens.Count is < 3 or > 5 ||
            (tokens[0] != "!gm" && tokens[0] != "/gm") ||
            (tokens[1] != "dgn" && tokens[1] != "dungeon"))
        {
            return false;
        }

        if (!TryParseUInt(tokens[2], ushort.MaxValue, out uint id) || id == 0)
            return false;
        dungeonId = (ushort)id;

        if (tokens.Count >= 4)
        {
            if (!TryParseUInt(tokens[3], byte.MaxValue, out uint diff))
                return false;
            difficulty = (byte)diff;
        }

        if (tokens.Count >= 5)
        {
            if (!TryParseUInt(tokens[4], byte.MaxValue, out uint m))
                return false;
            mode = (byte)m;
        }

        return true;
    }

    private static bool TryParseUInt(string tok, uint max, out uint value)
    {
        value = 0;
        if (string.IsNullOrEmpty(tok))
            return false;
        foreach (char ch in tok)
        {
            if (ch is < '0' or > '9')
                return false;
            uint digit = (uint)(ch - '0');
            if (value > (max - digit) / 10u)
                return false;
            value = value * 10u + digit;
        }
        return true;
    }

    /// <summary>
    /// 解析聊天 GM 指令为 DEBUG_COMMAND 二进制负载（完整兼容简化语法与 DNF.exe 原生 // 命令，对应 gm_command.h ParseGmCommand）。
    /// </summary>
    public static bool ParseGmCommand(string text, out byte[] body)
    {
        body = [];
        if (string.IsNullOrEmpty(text))
            return false;

        List<string> tokens = CharacterGrowthAndSkillRules.SplitAsciiWhitespace(text);
        if (tokens.Count < 2)
            return false;

        string prefix = tokens[0];
        string command = tokens[1];
        if (prefix != "/gm" && prefix != "!gm")
            return false;

        var result = new ByteBuffer(16);

        // 1) DNF.exe 原生多词指令：//level up|down, //clear [all]|skill, //add skill|item|avatar,
        //    //upgrade success|fail|random, //creature exp|fill|evolution, //expert exp, //guild level up|down, //setgm add|remove
        if (command == "level" && tokens.Count == 3 && tokens[2] is "up" or "down")
        {
            result.U8(tokens[2] == "up" ? (byte)1 : (byte)2);
            body = result.Raw();
            return true;
        }
        if (command == "clear" && (tokens.Count == 2 || (tokens.Count == 3 && tokens[2] is "skill" or "[all]")))
        {
            result.U8(4);
            body = result.Raw();
            return true;
        }
        if (command == "add" && tokens.Count >= 3)
        {
            string sub = tokens[2];
            if (sub == "skill" && tokens.Count == 5 &&
                TryParseUInt(tokens[3], byte.MaxValue, out uint sid) &&
                TryParseUInt(tokens[4], byte.MaxValue, out uint slv))
            {
                result.U8(5);
                result.U8((byte)sid);
                result.U8((byte)slv);
                body = result.Raw();
                return true;
            }
            if (sub == "item" && tokens.Count is 4 or 5 &&
                TryParseUInt(tokens[3], uint.MaxValue, out uint itemId) && itemId > 2)
            {
                uint count = 1u;
                if (tokens.Count == 5 && (!TryParseUInt(tokens[4], int.MaxValue, out count) || count == 0))
                    return false;
                result.U8(6);
                result.U32(itemId);
                result.U32(count);
                body = result.Raw();
                return true;
            }
            if (sub == "avatar" && tokens.Count is >= 4 and <= 6 &&
                TryParseUInt(tokens[3], uint.MaxValue, out uint avatarId) && avatarId > 2)
            {
                uint option = 0;
                uint days = 0;
                if (tokens.Count >= 5 && !TryParseUInt(tokens[4], byte.MaxValue, out option))
                    return false;
                if (tokens.Count == 6 && !TryParseUInt(tokens[5], 254u, out days))
                    return false;
                result.U8(17);
                result.U32(avatarId);
                result.U8(days == 0 ? byte.MaxValue : (byte)days);
                result.U8((byte)option);
                body = result.Raw();
                return true;
            }
            return false;
        }
        if (command == "avatar" && tokens.Count is >= 3 and <= 5 &&
            TryParseUInt(tokens[2], uint.MaxValue, out uint avId) && avId > 2)
        {
            uint option = 0;
            uint days = 0;
            if (tokens.Count >= 4 && !TryParseUInt(tokens[3], byte.MaxValue, out option))
                return false;
            if (tokens.Count == 5 && !TryParseUInt(tokens[4], 254u, out days))
                return false;
            result.U8(17);
            result.U32(avId);
            result.U8(days == 0 ? byte.MaxValue : (byte)days);
            result.U8((byte)option);
            body = result.Raw();
            return true;
        }
        if (command == "upgrade" && tokens.Count == 3)
        {
            byte op = tokens[2] switch
            {
                "success" => 9,
                "fail" => 10,
                "random" => 11,
                _ => 0,
            };
            if (op == 0) return false;
            result.U8(op);
            body = result.Raw();
            return true;
        }
        if (command == "creature" && tokens.Count >= 3)
        {
            if (tokens[2] == "exp" && tokens.Count == 4 && TryParseUInt(tokens[3], int.MaxValue, out uint exp) && exp > 0)
            {
                result.U8(14);
                result.U32(exp);
                body = result.Raw();
                return true;
            }
            if (tokens[2] == "fill" && tokens.Count == 4 && TryParseUInt(tokens[3], 100u, out uint fill))
            {
                result.U8(15);
                result.U32(fill);
                body = result.Raw();
                return true;
            }
            if (tokens[2] is "evolution" or "evo" && tokens.Count == 3)
            {
                result.U8(16);
                body = result.Raw();
                return true;
            }
            return false;
        }
        if (command == "hell" && tokens.Count == 2)
        {
            result.U8(18);
            body = result.Raw();
            return true;
        }
        if (command == "setgm" && tokens.Count == 4 &&
            tokens[2] is "add" or "remove" &&
            TryParseUInt(tokens[3], int.MaxValue, out uint targetAcc) && targetAcc > 0)
        {
            result.U8(tokens[2] == "add" ? (byte)19 : (byte)20);
            result.U32(targetAcc);
            body = result.Raw();
            return true;
        }
        if (command == "luckpoint" && tokens.Count == 3 && TryParseUInt(tokens[2], 100u, out uint lp))
        {
            result.U8(24);
            result.U32(lp);
            body = result.Raw();
            return true;
        }
        if (command == "expert" && tokens.Count == 4 && tokens[2] == "exp" &&
            TryParseUInt(tokens[3], int.MaxValue, out uint exExp) && exExp > 0)
        {
            result.U8(27);
            result.U32(exExp);
            body = result.Raw();
            return true;
        }
        if (command == "guild" && tokens.Count == 4 && tokens[2] == "level" && tokens[3] is "up" or "down")
        {
            result.U8(tokens[3] == "up" ? (byte)29 : (byte)30);
            body = result.Raw();
            return true;
        }
        if (command == "pvprank" && tokens.Count == 3 && TryParseUInt(tokens[2], 34u, out uint rank))
        {
            result.U8(8);
            result.U8((byte)rank);
            body = result.Raw();
            return true;
        }
        if (command == "grow" && tokens.Count is 3 or 4)
        {
            string growTok = tokens[^1];
            if (!TryParseUInt(growTok, 4u, out uint growVal))
                return false;
            result.U8(3);
            result.U8(1);
            result.U8((byte)growVal);
            body = result.Raw();
            return true;
        }

        // 2) 原有简洁指令与别名
        int argCount = tokens.Count - 2;
        if (argCount > 2)
            return false;

        Span<uint> args = stackalloc uint[2];
        for (int i = 0; i < argCount; i++)
        {
            if (!TryParseUInt(tokens[i + 2], uint.MaxValue, out args[i]))
                return false;
        }

        if (command is "up" or "down" or "reset" && argCount == 0)
        {
            result.U8(command == "up" ? (byte)1 : command == "down" ? (byte)2 : (byte)4);
        }
        else if (command is "level" or "levelto" && argCount == 1 && args[0] > 0 && args[0] <= byte.MaxValue)
        {
            result.U8(7);
            result.U8((byte)args[0]);
        }
        else if (command == "job" && argCount == 1 && args[0] <= 4)
        {
            result.U8(3);
            result.U8(1);
            result.U8((byte)args[0]);
        }
        else if (command == "skill" && argCount == 2 && args[0] <= byte.MaxValue && args[1] <= byte.MaxValue)
        {
            result.U8(5);
            result.U8((byte)args[0]);
            result.U8((byte)args[1]);
        }
        else if (command == "career" && argCount == 2 && args[0] <= 4 && args[1] <= 2)
        {
            result.U8(8);
            result.U8((byte)args[0]);
            result.U8((byte)args[1]);
        }
        else if (command == "item" && (argCount == 1 || argCount == 2) && args[0] > 2)
        {
            uint count = argCount == 2 ? args[1] : 1u;
            if (count == 0 || count > int.MaxValue)
                return false;
            result.U8(6);
            result.U32(args[0]);
            result.U32(count);
        }
        else if (command is "gold" or "coin" or "pvp" && argCount == 1 && args[0] > 0 && args[0] <= int.MaxValue)
        {
            result.U8(6);
            result.U32(command == "gold" ? 0u : command == "coin" ? 1u : 2u);
            result.U32(args[0]);
        }
        else
        {
            return false;
        }

        body = result.Raw();
        return true;
    }

    /// <summary>
    /// 筛选当前房间可一键击杀的活动怪物，并保持原相对顺序将 Boss 排在最后击杀（对应 gm_room_targets.h GmRoomKillTargets）。
    /// </summary>
    public static List<ushort> GmRoomKillTargets(
        IReadOnlyList<ushort> room,
        IReadOnlyDictionary<ushort, ushort> templates,
        IReadOnlyDictionary<ushort, bool> conditional,
        IReadOnlyDictionary<ushort, bool> bosses)
    {
        if (room is null || templates is null)
            return [];

        var filtered = new List<ushort>(room.Count);
        foreach (ushort uid in room)
        {
            bool isPendingConditional = conditional is not null &&
                                        conditional.TryGetValue(uid, out bool pending) &&
                                        pending;
            if (templates.ContainsKey(uid) && !isPendingConditional)
                filtered.Add(uid);
        }

        if (bosses is null || bosses.Count == 0)
            return filtered;

        // Enumerable.OrderBy 为稳定排序（等同于 C++ std::stable_sort），确保小怪先于 Boss 结算死亡。
        return filtered.OrderBy(uid => bosses.ContainsKey(uid) ? 1 : 0).ToList();
    }
}
