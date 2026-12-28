using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Citris60.Server;

/// <summary>
/// 地下城 PVF 地图、迷宫路由、房间实体、APC 随机预算、精英词缀与领主前哨悬赏加载器
/// （对应 C++ data/dungeon_data.cpp、data/dungeon_routes.cpp、data/map_entities.cpp、data/boss_hunt.cpp，并兼容转发 data/character_data.cpp）。
/// 完整保留 Citris 旧版 PVF 单字母迷宫格/门掩码与扩展双字母格式双兼容逻辑。
/// </summary>
public static class DungeonLoader
{
    private static readonly Regex CommentLinePattern = new(@"//[^\r\n]*", RegexOptions.CultureInvariant);
    private static readonly Regex StartMapSinglePattern = new(@"\[start map\]\s*([0-9]+)\s+([0-9]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex BossMapSinglePattern = new(@"\[boss map\]\s*([0-9]+)\s+([0-9]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex BossMapSectionPattern = new(@"\[boss map\]([\s\S]*?)\[/boss map\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex DungeonTagPattern = new(@"\[dungeon\]\s*([0-9]+)\s*\[/dungeon\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex MonsterHeaderPattern = new(@"(^|\n)[ \t\r]*\[monster\]", RegexOptions.CultureInvariant);
    private static readonly Regex MapChampionPattern = new(@"(^|\n)[ \t]*\[champion\][ \t\r\n]+([0-9]+)", RegexOptions.CultureInvariant);

    // ---------------- data/dungeon_data.cpp 基础工具与坐标格码解析 ----------------

    public static uint RoomKey(ushort dungeonId, byte x, byte y) =>
        ((uint)dungeonId << 16) | ((uint)x << 8) | y;

    public static void ParseDungeonIds(string text, List<ushort> ids)
    {
        if (string.IsNullOrEmpty(text) || ids is null)
            return;

        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var scanner = new ScriptStreamScanner(line);
            if (!scanner.ReadUInt32(out uint value) || value == 0 || value > ushort.MaxValue)
                continue;
            ids.Add((ushort)value);
        }
    }

    public static void ParseMonsterListIndex(string text, Dictionary<ushort, string> output)
    {
        if (output is null)
            return;

        foreach (var entry in PvfScriptHelpers.ParseItemList(text))
        {
            if (entry.Key is > 0 and <= ushort.MaxValue)
                output[(ushort)entry.Key] = entry.Value;
        }
    }

    public static bool ParseTutorialRewards(string text, List<TutorialRewardEntry> output)
    {
        if (output is null)
            return false;

        if (!QuestRules.QuestNumbers(QuestRules.ReadQuestFields(text), "[escalade tutorial reward]", out List<int> values) ||
            values.Count == 0 ||
            (values.Count % 3) != 0)
        {
            return false;
        }

        for (int i = 0; i < values.Count; i += 3)
        {
            if (values[i] < 0 || values[i + 1] < 0 || values[i + 2] < 0)
                return false;

            output.Add(new TutorialRewardEntry
            {
                TutorialIndex = (uint)values[i],
                ItemId = (uint)values[i + 1],
                Count = (uint)values[i + 2],
            });
        }

        return output.Count > 0;
    }

    public static bool ParseTutorialRewards(string text, out List<TutorialRewardEntry> output)
    {
        output = [];
        return ParseTutorialRewards(text, output);
    }

    public static string LowerPath(string value) => PvfScriptHelpers.LowerPath(value);

    public static bool FindListPath(string text, uint wantedId, out string path) =>
        PvfScriptHelpers.FindListPath(text, wantedId, out path);

    public static bool FindListId(string text, string wantedPath, out ushort id) =>
        PvfScriptHelpers.FindListId(text, wantedPath, out id);

    public static bool ParseStartMap(string text, out byte x, out byte y)
    {
        x = 0;
        y = 0;
        if (string.IsNullOrEmpty(text))
            return false;

        Match match = StartMapSinglePattern.Match(text);
        if (!match.Success ||
            !ulong.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong px) ||
            !ulong.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong py) ||
            px > byte.MaxValue ||
            py > byte.MaxValue)
        {
            return false;
        }

        x = (byte)px;
        y = (byte)py;
        return true;
    }

    public static bool ParseBossMap(string text, out byte x, out byte y)
    {
        x = 0;
        y = 0;
        if (string.IsNullOrEmpty(text))
            return false;

        Match match = BossMapSinglePattern.Match(text);
        if (!match.Success ||
            !ulong.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong px) ||
            !ulong.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong py) ||
            px > byte.MaxValue ||
            py > byte.MaxValue)
        {
            return false;
        }

        x = (byte)px;
        y = (byte)py;
        return true;
    }

    public static bool ChooseBossMap(string text, out byte x, out byte y)
    {
        x = 0;
        y = 0;
        if (string.IsNullOrEmpty(text))
            return false;

        Match section = BossMapSectionPattern.Match(text);
        if (!section.Success)
            return false;

        using var reader = new StringReader(section.Groups[1].Value);
        var candidates = new List<(byte X, byte Y)>();
        while (TryReadStreamInt32(reader, out int px) && TryReadStreamInt32(reader, out int py))
        {
            if (px < 0 || px > byte.MaxValue || py < 0 || py > byte.MaxValue)
                return false;
            candidates.Add(((byte)px, (byte)py));
        }

        if (candidates.Count == 0)
            return false;

        var selected = candidates[Random.Shared.Next(candidates.Count)];
        x = selected.X;
        y = selected.Y;
        return true;
    }

    public static bool MapBelongsToDungeon(string text, ushort dungeonId)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        Match match = DungeonTagPattern.Match(text);
        return match.Success &&
               ulong.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsed) &&
               parsed == dungeonId;
    }

    public static bool ParseMapMonsters(
        string text,
        int basisLevel,
        List<DungeonMonsterDefinition> monsters,
        string sectionName = "monster")
    {
        if (string.IsNullOrEmpty(text) || monsters is null || string.IsNullOrEmpty(sectionName))
            return false;

        string closing = $"[/{sectionName}]";
        Match section = Regex.Match(text, @"(^|\n)[ \t\r]*\[" + Regex.Escape(sectionName) + @"\]", RegexOptions.CultureInvariant);
        if (!section.Success)
            return false;

        int begin = section.Index + section.Length;
        int end = text.IndexOf(closing, begin, StringComparison.Ordinal);
        if (end < 0)
            return false;

        using var fields = new StringReader(text.Substring(begin, end - begin));
        while (true)
        {
            SkipStreamWhitespace(fields);
            if (fields.Peek() < 0)
                break;

            if (!TryReadStreamUInt32(fields, out uint templateId) ||
                !TryReadStreamInt32(fields, out int relativeLevel) ||
                !TryReadStreamInt32(fields, out int levelParameter) ||
                !TryReadStreamInt32(fields, out int x) ||
                !TryReadStreamInt32(fields, out int y) ||
                !TryReadStreamInt32(fields, out int z) ||
                !TryReadStreamUInt32(fields, out uint direction) ||
                !TryReadStreamUInt32(fields, out uint group))
            {
                return false;
            }

            if (templateId == 0 || templateId > ushort.MaxValue || direction > byte.MaxValue || group > byte.MaxValue)
                return false;

            var monster = new DungeonMonsterDefinition
            {
                TemplateId = (ushort)templateId,
                RelativeLevel = relativeLevel != 0,
                LevelParameter = levelParameter,
            };

            if (!MonsterLevelRules.ResolveMapMonsterLevel(basisLevel, monster.RelativeLevel, monster.LevelParameter, out ushort resolvedLevel))
            {
                DnfLog.Warn("server", $"PVF monster level invalid template={templateId} basis={basisLevel} relative={relativeLevel} parameter={levelParameter}");
                return false;
            }
            monster.Level = resolvedLevel;

            if (!TryReadStreamQuotedBacktick(fields, out string countMode) ||
                !TryReadStreamQuotedBacktick(fields, out string kind))
            {
                return false;
            }

            kind = LowerPath(kind);
            monster.IsBoss = kind == "[boss]";
            if (monster.IsBoss)
                monster.Kind = 3;
            else if (kind == "[super champion]")
                monster.Kind = 2;
            else if (kind == "[champion]")
                monster.Kind = 1;
            else if (kind != "[normal]")
                return false;

            if (monster.Kind is 1 or 2)
            {
                if (!ChampionFeatureRules.ReadChampionFeatures(fields, out List<uint> championFeatures))
                    return false;
                monster.ChampionFeatures = championFeatures;
            }

            if (countMode == "[fixed]")
                monster.CountMode = 0;
            else if (countMode == "[half]")
                monster.CountMode = 1;
            else if (countMode == "[ratio]")
                monster.CountMode = 2;
            else
                return false;

            monster.X = x;
            monster.Y = y;
            monster.Z = z;
            monster.RandomDropCount = (byte)direction;
            monster.SpecificDropCount = (byte)group;
            monsters.Add(monster);
        }

        return monsters.Count <= byte.MaxValue;
    }

    public static string CleanCodeText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var sb = new StringBuilder(text.Length);
        foreach (char raw in text)
        {
            if (raw is ' ' or '\t' or '\r' or '\n')
                continue;
            char c = raw is >= 'a' and <= 'z' ? (char)(raw - 'a' + 'A') : raw;
            sb.Append(c);
        }
        return sb.ToString();
    }

    public static bool ReadIntPair(string text, string name, out int first, out int second)
    {
        first = 0;
        second = 0;
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(name))
            return false;

        string pattern = $"[{name}]";
        int pos = text.IndexOf(pattern, StringComparison.Ordinal);
        if (pos < 0)
            return false;

        using var reader = new StringReader(text[(pos + pattern.Length)..]);
        return TryReadStreamInt32(reader, out first) && TryReadStreamInt32(reader, out second);
    }

    /// <summary>
    /// 解析地下城指定网格单元的门连通码（双兼容 Citris 旧版单字母格与扩展双字母重复格，统一归一化为双大写字母对）。
    /// </summary>
    public static bool ParseDungeonRoomCode(string dgnText, int x, int y, out string code)
    {
        code = string.Empty;
        if (!ReadIntPair(dgnText, "size", out int width, out int height) ||
            width <= 0 || height <= 0 || width > 256 || height > 256)
        {
            return false;
        }

        if (x < 0 || y < 0 || x >= width || y >= height)
            return false;

        int begin = dgnText.IndexOf("[greed]", StringComparison.Ordinal);
        if (begin < 0)
            return false;

        int open = dgnText.IndexOf('`', begin);
        int close = open < 0 ? -1 : dgnText.IndexOf('`', open + 1);
        if (open < 0 || close < 0)
            return false;

        string clean = CleanCodeText(dgnText.Substring(open + 1, close - open - 1));
        int cells = width * height;
        int stride = clean.Length == cells ? 1 : (clean.Length == cells * 2 ? 2 : 0);
        if (stride == 0)
            return false;

        for (int i = 0; i < clean.Length; i += stride)
        {
            char c = clean[i];
            if (c < 'A' || c > 'P' || (stride == 2 && c != clean[i + 1]))
                return false;
        }

        // Citris 每个格子使用单个门掩码字母；扩展格式重复该字母为双字符。统一返回标准双字符对（如 "AA"）。
        char cellChar = clean[(y * width + x) * stride];
        code = new string(cellChar, 2);
        return true;
    }

    private static bool MapSupportsEntrance(string mapText, string code, byte entrance)
    {
        if (string.IsNullOrEmpty(mapText))
            return false;

        int begin = mapText.IndexOf("[greed]", StringComparison.Ordinal);
        if (begin < 0)
            return false;

        int open = mapText.IndexOf('`', begin);
        int close = open < 0 ? -1 : mapText.IndexOf('`', open + 1);
        if (open < 0 || close < 0)
            return false;

        if (!string.IsNullOrEmpty(code) &&
            (code.Length != 2 || code[0] != code[1] || code[0] < 'A' || code[0] > 'P'))
        {
            return false;
        }

        var masks = new List<string>();
        var scanner = new ScriptStreamScanner(mapText.Substring(open + 1, close - open - 1));
        while (scanner.ReadToken(out string token))
            masks.Add(CleanCodeText(token));

        // 新手教学图将唯一的无门记录连写为一个无分隔符 token（如 2 字符或 4 字符）
        if (masks.Count == 1 && (masks[0].Length == 2 || masks[0].Length == 4))
        {
            string joined = masks[0];
            int half = joined.Length / 2;
            masks = [joined[..half], joined[half..]];
        }

        if (masks.Count == 0 || (masks.Count % 2) != 0)
            return false;

        int width = masks[0].Length;
        if (width != 1 && width != 2)
            return false;

        foreach (string mask in masks)
        {
            if (mask.Length != width ||
                mask[0] < 'A' ||
                mask[0] > 'P' ||
                (width == 2 && mask[0] != mask[1]))
            {
                return false;
            }
        }

        bool matches = false;
        for (int i = 0; i < masks.Count; i += 2)
        {
            if ((string.IsNullOrEmpty(code) || masks[i][0] == code[0]) &&
                (entrance == 0 || (((masks[i + 1][0] - 'A') & entrance) != 0)))
            {
                matches = true;
            }
        }
        return matches;
    }

    public static bool MapSupportsRoomCode(string mapText, string code) =>
        code is { Length: 2 } && MapSupportsEntrance(mapText, code, 0);

    public static bool ParseStartMapList(string text, List<(int X, int Y)> output)
    {
        if (string.IsNullOrEmpty(text) || output is null)
            return false;

        int begin = text.IndexOf("[start map]", StringComparison.Ordinal);
        if (begin < 0)
            return false;
        if (text.IndexOf("[/start map]", begin, StringComparison.Ordinal) < 0)
            return false;

        List<string> values = QuestRules.QuestValues(QuestRules.ReadQuestFields(text), "[start map]");
        if (values.Count == 0 || (values.Count % 2) != 0)
            return false;

        for (int i = 0; i < values.Count; i += 2)
        {
            if (!QuestRules.QuestInteger(values[i], out int x) || !QuestRules.QuestInteger(values[i + 1], out int y))
                return false;
            output.Add((x, y));
        }

        return output.Count > 0;
    }

    public static bool ParseStartMapList(string text, out List<(int X, int Y)> output)
    {
        output = [];
        return ParseStartMapList(text, output);
    }

    public static string MapTypeTag(string mapText)
    {
        if (string.IsNullOrEmpty(mapText))
            return string.Empty;

        int at = mapText.IndexOf("[type]", StringComparison.Ordinal);
        if (at < 0)
            return string.Empty;

        int begin = mapText.IndexOf('`', at);
        int end = begin < 0 ? -1 : mapText.IndexOf('`', begin + 1);
        if (begin < 0 || end < 0)
            return string.Empty;

        return LowerPath(mapText.Substring(begin + 1, end - begin - 1));
    }

    // ---------------- data/map_entities.cpp 地图怪物、APC 与精英词缀解析 ----------------

    private static int PromoteNormalMonsters(
        List<DungeonMonsterDefinition> monsters,
        int count,
        IReadOnlyDictionary<ushort, string>? monsterIndex = null)
    {
        // s306：客户端 monster.lst 里不存在的模板（如 grim_low 引用的 61403/56403 悬空 ID）不能晋升冠军，
        // 否则客户端在加载房间时闪退（普通怪能凑合渲染，kind=1 直接崩）。
        var candidates = new List<int>();
        for (int i = 0; i < monsters.Count; i++)
        {
            DungeonMonsterDefinition m = monsters[i];
            if (m.Kind == 0 &&
                !m.IsBoss &&
                !MonsterLevelRules.IsNamedMonster(m.TemplateId) &&
                m.SpecialObjectIndex < 0 &&
                m.Camp == 100 &&
                (monsterIndex is null || monsterIndex.ContainsKey(m.TemplateId)))
            {
                candidates.Add(i);
            }
        }

        for (int i = candidates.Count - 1; i > 0; i--)
        {
            int swapIdx = Random.Shared.Next(i + 1);
            (candidates[i], candidates[swapIdx]) = (candidates[swapIdx], candidates[i]);
        }

        int promoted = Math.Min(count, candidates.Count);
        for (int i = 0; i < promoted; i++)
            monsters[candidates[i]].Kind = 1;

        return promoted;
    }

    private static string WithoutComments(string text) =>
        string.IsNullOrEmpty(text) ? string.Empty : CommentLinePattern.Replace(text, string.Empty);

    private static bool ReadApcLevel(string text, out ushort level)
    {
        level = 0;
        int begin = text.IndexOf("[minimum info]", StringComparison.Ordinal);
        if (begin < 0)
            return false;

        using var fields = new StringReader(text[(begin + 14)..]);
        if (!TryReadStreamQuotedBacktick(fields, out _) ||
            !TryReadStreamInt32(fields, out _) ||
            !TryReadStreamInt32(fields, out _) ||
            !TryReadStreamInt32(fields, out _) ||
            !TryReadStreamInt32(fields, out _) ||
            !TryReadStreamInt32(fields, out int value) ||
            value < 1 ||
            value > byte.MaxValue)
        {
            return false;
        }

        level = (ushort)value;
        return true;
    }

    private static bool ApcLevel(PvfReader pvf, ushort id, out ushort level)
    {
        level = 0;
        return FindListPath(pvf.ReadText("aicharacter/aicharacter.lst"), id, out string path) &&
               ReadApcLevel(WithoutComments(pvf.ReadText("aicharacter/" + LowerPath(path))), out level);
    }

    private static bool AppendRandomApcs(PvfReader pvf, string text, List<DungeonMonsterDefinition> entities)
    {
        int begin = text.IndexOf("[apc random point]", StringComparison.Ordinal);
        if (begin < 0)
            return true;

        using var budgetReader = new StringReader(text[(begin + 18)..]);
        if (!TryReadStreamInt32(budgetReader, out int budget) || budget < 0)
            return false;
        if (budget == 0)
            return true;

        var paths = new Dictionary<ushort, string>();
        ParseMonsterListIndex(pvf.ReadText("aicharacter/aicharacter.lst"), paths);

        var pool = new SortedDictionary<int, List<DungeonMonsterDefinition>>();
        foreach (var entry in paths)
        {
            string script = WithoutComments(pvf.ReadText("aicharacter/" + LowerPath(entry.Value)));
            int pointTag = script.IndexOf("[appearance point]", StringComparison.Ordinal);
            if (pointTag < 0)
                continue;

            using var pointReader = new StringReader(script[(pointTag + 18)..]);
            if (!TryReadStreamInt32(pointReader, out int points) || points < 0)
                return false;
            if (points == 0 || points > budget)
                continue;

            if (!ReadApcLevel(script, out ushort apcLevel))
                return false;

            var apc = new DungeonMonsterDefinition
            {
                TemplateId = entry.Key,
                Level = apcLevel,
                Kind = 5,
                RelativeLevel = false,
                LevelParameter = apcLevel,
                RandomDropCount = 0,
                SpecificDropCount = 0,
            };

            if (!pool.TryGetValue(points, out List<DungeonMonsterDefinition>? bucket))
            {
                bucket = [];
                pool[points] = bucket;
            }
            bucket.Add(apc);
        }

        var used = new HashSet<ushort>();
        foreach (DungeonMonsterDefinition entity in entities)
        {
            if (entity.Kind >= 5)
            {
                if (entity.PlacementIndex >= 64)
                    return false;
                used.Add(entity.TemplateId);
            }
        }

        var poolEntries = pool.ToList();
        uint placement = 64;
        while (poolEntries.Count > 0 && poolEntries[0].Key <= budget)
        {
            var candidates = new List<DungeonMonsterDefinition>();
            var weights = new List<double>();
            var costs = new List<int>();
            double weightSum = 0.0;

            for (int g = 0; g < poolEntries.Count && poolEntries[g].Key <= budget; g++)
            {
                int groupPoints = poolEntries[g].Key;
                List<DungeonMonsterDefinition> groupList = poolEntries[g].Value;
                int lower = g == 0 ? 1 : groupPoints;
                int upper = g + 1 == poolEntries.Count ? budget : Math.Min(budget, poolEntries[g + 1].Key - 1);
                double weight = (double)(upper - lower + 1) / groupList.Count;

                foreach (DungeonMonsterDefinition apc in groupList)
                {
                    if (!used.Contains(apc.TemplateId))
                    {
                        candidates.Add(apc);
                        weights.Add(weight);
                        costs.Add(groupPoints);
                        weightSum += weight;
                    }
                }
            }

            if (candidates.Count == 0)
                break;
            if (entities.Count == byte.MaxValue)
                return false;

            double sample = Random.Shared.NextDouble() * weightSum;
            int selected = candidates.Count - 1;
            double cumulative = 0.0;
            for (int i = 0; i < weights.Count; i++)
            {
                cumulative += weights[i];
                if (sample < cumulative)
                {
                    selected = i;
                    break;
                }
            }

            DungeonMonsterDefinition chosen = candidates[selected].Clone();
            chosen.PlacementIndex = placement++;
            entities.Add(chosen);
            used.Add(chosen.TemplateId);
            budget -= costs[selected];
        }

        return true;
    }

    public static bool ParseConditionalMapMonsters(
        string source,
        int basisLevel,
        List<DungeonMonsterDefinition> monsters)
    {
        if (monsters is null)
            return false;

        string text = WithoutComments(source);
        int start = text.IndexOf("[monster condition]", StringComparison.Ordinal);
        monsters.Clear();
        if (start < 0)
            return true;

        if (!ParseMapMonsters(text, basisLevel, monsters, "monster condition"))
            return false;

        var ordinary = new List<DungeonMonsterDefinition>();
        int normal = text.IndexOf("[monster]", StringComparison.Ordinal);
        if (normal >= 0 && normal < start && !ParseMapMonsters(text, basisLevel, ordinary))
            return false;

        if (ordinary.Count + monsters.Count > byte.MaxValue)
            return false;

        for (int i = 0; i < monsters.Count; i++)
            monsters[i].PlacementIndex = (uint)(ordinary.Count + i);

        return true;
    }

    public static bool ParseMapEntities(
        PvfReader pvf,
        string source,
        int basisLevel,
        List<DungeonMonsterDefinition> entities)
    {
        if (pvf is null || entities is null)
            return false;

        string text = WithoutComments(source);
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var parsed = new List<DungeonMonsterDefinition>();
        if (MonsterHeaderPattern.IsMatch(text) || text.Contains("[/monster]", StringComparison.Ordinal))
        {
            if (!ParseMapMonsters(text, basisLevel, parsed))
                return false;

            int prefix = 0;
            int conditional = text.IndexOf("[monster condition]", StringComparison.Ordinal);
            int normalPos = text.IndexOf("[monster]", StringComparison.Ordinal);
            if (conditional >= 0 && normalPos >= 0 && conditional < normalPos)
            {
                var preceding = new List<DungeonMonsterDefinition>();
                if (!ParseConditionalMapMonsters(text, basisLevel, preceding))
                    return false;
                prefix = preceding.Count;
            }

            for (int i = 0; i < parsed.Count; i++)
                parsed[i].PlacementIndex = (uint)(prefix + i);

            int teamBegin = text.IndexOf("[monster team]", StringComparison.Ordinal);
            if (teamBegin >= 0)
            {
                int teamEnd = text.IndexOf("[/monster team]", teamBegin, StringComparison.Ordinal);
                if (teamEnd < 0)
                    return false;

                using var teams = new StringReader(text.Substring(teamBegin + 14, teamEnd - teamBegin - 14));
                foreach (DungeonMonsterDefinition monster in parsed)
                {
                    if (!TryReadStreamInt32(teams, out int camp) || camp < 0 || camp > ushort.MaxValue)
                        return false;
                    monster.Camp = (ushort)camp;
                }

                SkipStreamWhitespace(teams);
                if (teams.Peek() >= 0)
                    return false;
            }

            Match champion = MapChampionPattern.Match(text);
            if (champion.Success)
            {
                if (!uint.TryParse(champion.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint count) ||
                    count > byte.MaxValue)
                {
                    return false;
                }
                PromoteNormalMonsters(parsed, (int)count);
            }
        }

        int aiBegin = text.IndexOf("[ai character]", StringComparison.Ordinal);
        if (aiBegin >= 0)
        {
            int aiEnd = text.IndexOf("[/ai character]", aiBegin, StringComparison.Ordinal);
            if (aiEnd < 0)
                return false;

            using var fields = new StringReader(text.Substring(aiBegin + 14, aiEnd - aiBegin - 14));
            uint placement = 0;
            while (true)
            {
                SkipStreamWhitespace(fields);
                if (fields.Peek() < 0)
                    break;

                if (!TryReadStreamUInt32(fields, out uint id) ||
                    !TryReadStreamInt32(fields, out int x) ||
                    !TryReadStreamInt32(fields, out int y) ||
                    !TryReadStreamInt32(fields, out _) ||
                    !TryReadStreamQuotedBacktick(fields, out string camp) ||
                    !TryReadStreamQuotedBacktick(fields, out string kind) ||
                    id == 0 ||
                    id > ushort.MaxValue)
                {
                    return false;
                }

                var apc = new DungeonMonsterDefinition
                {
                    TemplateId = (ushort)id,
                    X = x,
                    Y = y,
                    PlacementIndex = placement++,
                    RelativeLevel = false,
                };

                if (!ApcLevel(pvf, apc.TemplateId, out ushort apcLevel))
                    return false;
                apc.Level = apcLevel;
                apc.LevelParameter = apcLevel;

                if (camp == "[character]")
                    apc.Camp = 0;
                else if (camp == "[monster]")
                    apc.Camp = 100;
                else if (camp == "[neutral]")
                    apc.Camp = 200;
                else
                    return false;

                if (kind == "[normal]")
                {
                    apc.Kind = 5;
                }
                else if (kind is "[champion]" or "[super champion]")
                {
                    apc.Kind = kind == "[champion]" ? (byte)6 : (byte)7;
                    if (!ChampionFeatureRules.ReadChampionFeatures(fields, out List<uint> features))
                        return false;
                    apc.ChampionFeatures = features;
                }
                else if (kind == "[boss]")
                {
                    apc.Kind = 8;
                    apc.IsBoss = true;
                }
                else
                {
                    return false;
                }

                if (!TryReadStreamInt32(fields, out int randomDrops) ||
                    !TryReadStreamInt32(fields, out int specificDrops) ||
                    randomDrops < 0 || randomDrops > 255 ||
                    specificDrops < 0 || specificDrops > 255)
                {
                    return false;
                }

                apc.RandomDropCount = (byte)randomDrops;
                apc.SpecificDropCount = (byte)specificDrops;
                parsed.Add(apc);
                if (parsed.Count > byte.MaxValue)
                    return false;
            }
        }

        if (MapTypeTag(text) == "[dummy]")
        {
            foreach (DungeonMonsterDefinition monster in parsed)
            {
                if (monster.Kind == 3)
                {
                    monster.Kind = 1;
                    monster.IsBoss = false;
                    monster.DummyBoss = true;
                }
            }
        }

        if (!AppendRandomApcs(pvf, text, parsed))
            return false;

        entities.Clear();
        entities.AddRange(parsed);
        return true;
    }

    public static bool ExpandMapMonsterCounts(List<DungeonMonsterDefinition> monsters, byte members)
    {
        if (monsters is null || members is < 1 or > 4)
            return false;

        var expanded = new List<DungeonMonsterDefinition>(monsters.Count);
        foreach (DungeonMonsterDefinition monster in monsters)
        {
            uint count = 1;
            if (monster.Kind < 5)
            {
                if (monster.CountMode == 1)
                    count = members <= 2 ? 1u : 2u;
                else if (monster.CountMode == 2)
                    count = members;
                else if (monster.CountMode != 0)
                    return false;
            }

            if (count > byte.MaxValue - expanded.Count)
                return false;

            for (uint i = 0; i < count; i++)
                expanded.Add(monster.Clone());
        }

        monsters.Clear();
        monsters.AddRange(expanded);
        return true;
    }

    public static bool ApplyDungeonChampions(
        PvfReader pvf,
        TutorialDungeonDefinition room,
        byte difficulty,
        IReadOnlyDictionary<ushort, string>? monsterIndex = null)
    {
        if (pvf is null || room is null || difficulty > 3)
            return false;

        if (!FindListPath(pvf.ReadText("dungeon/dungeon.lst"), room.DungeonId, out string path))
            return false;

        string text = WithoutComments(pvf.ReadText("dungeon/" + LowerPath(path)));
        var fields = QuestRules.ReadQuestFields(text);
        if (!QuestRules.QuestNumbers(fields, "[champion]", out List<int> counts))
            return false;
        if (counts.Count == 0)
            return true;
        if (counts.Count != 4 || counts.Any(static n => n < 0))
            return false;

        if (!ReadIntPair(text, "size", out int width, out int height) ||
            width < 1 || height < 1 || width > 256 || height > 256)
        {
            return false;
        }

        ReadOnlySpan<uint> scale = [100, 150, 250, 500];
        ulong weighted = (ulong)counts[difficulty] * scale[difficulty] / 100UL;
        ulong threshold = weighted * 100UL / ((ulong)width * (ulong)height);
        uint roll = DungeonRandom.NextUInt32Inclusive(Random.Shared, 0, 99);
        int promoted = roll < threshold ? PromoteNormalMonsters(room.Monsters, 1, monsterIndex) : 0;

        DnfLog.Info("server", $"Citris champion selection dungeon={room.DungeonId} map={room.MapId} difficulty={difficulty} configured={counts[difficulty]} threshold={threshold} roll={roll} promoted={promoted} indexed={(monsterIndex is null ? -1 : 1)}");
        return true;
    }

    // ---------------- data/boss_hunt.cpp 领主房前哨猎杀条件 ----------------

    public static bool BuildBossHuntPlan(
        PvfReader pvf,
        TutorialDungeonDefinition dungeon,
        List<BossHuntCondition> result)
    {
        if (pvf is null || dungeon is null || result is null)
            return false;

        result.Clear();
        if (!FindListPath(pvf.ReadText("dungeon/dungeon.lst"), dungeon.DungeonId, out string path))
            return false;

        string raw = pvf.ReadText("dungeon/" + LowerPath(path));
        string definition = WithoutComments(raw);
        string script = string.IsNullOrEmpty(dungeon.MazeScript) ? definition : WithoutComments(dungeon.MazeScript);

        int begin = definition.IndexOf("[boss room entrance condition]", StringComparison.Ordinal);
        if (begin < 0)
            return true;

        using var fields = new StringReader(definition[(begin + 30)..]);
        if (!TryReadStreamQuotedBacktick(fields, out string mode) ||
            !TryReadStreamUInt32(fields, out uint count) ||
            count > byte.MaxValue)
        {
            return false;
        }

        if (mode != "[hunt monster]")
        {
            DnfLog.Warn("server", $"Citris boss condition mode not handled dungeon={dungeon.DungeonId} mode={mode}");
            return false;
        }

        var plan = new List<BossHuntCondition>();
        var occurrences = new List<uint>();
        for (uint i = 0; i < count; i++)
        {
            if (!TryReadStreamUInt32(fields, out uint monster) ||
                !TryReadStreamUInt32(fields, out uint rooms) ||
                !TryReadStreamUInt32(fields, out uint kills) ||
                monster == 0 || monster > ushort.MaxValue ||
                rooms == 0 || rooms > byte.MaxValue ||
                kills == 0 || kills > ushort.MaxValue)
            {
                return false;
            }

            plan.Add(new BossHuntCondition
            {
                Monster = (ushort)monster,
                Required = kills,
            });
            occurrences.Add(rooms);
        }

        if (plan.Count == 0)
            return true;

        if (!ReadIntPair(script, "size", out int width, out int height) ||
            width < 1 || height < 1 || width > 256 || height > 256)
        {
            return false;
        }

        var paths = new Dictionary<ushort, string>();
        ParseMonsterListIndex(pvf.ReadText("map/map.lst"), paths);
        var maps = new List<(ushort Id, string Text, List<DungeonMonsterDefinition> Targets)>();
        foreach (var entry in paths)
        {
            string mapText = pvf.ReadText("map/" + LowerPath(entry.Value));
            if (!MapBelongsToDungeon(mapText, dungeon.DungeonId))
                continue;
            string type = MapTypeTag(mapText);
            if (!string.IsNullOrEmpty(type) && type != "[normal]")
                continue;

            var targets = new List<DungeonMonsterDefinition>();
            if (!ParseConditionalMapMonsters(mapText, dungeon.BasisLevel, targets))
                return false;
            maps.Add((entry.Key, mapText, targets));
        }

        var config = QuestRules.ReadQuestFields(script);
        bool hasSpecified = config.TryGetValue("[map specification]", out List<List<string>>? specifiedRows);
        var eligible = new List<(byte X, byte Y)>();

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if ((x == dungeon.StartX && y == dungeon.StartY) || (x == dungeon.BossX && y == dungeon.BossY))
                    continue;
                if (!ParseDungeonRoomCode(script, x, y, out string code) || code == "AA")
                    continue;

                var explicitIds = new List<ushort>();
                if (hasSpecified && specifiedRows is not null)
                {
                    foreach (List<string> row in specifiedRows)
                    {
                        if (row.Count < 2 ||
                            !QuestRules.QuestInteger(row[0], out int sx) ||
                            !QuestRules.QuestInteger(row[1], out int sy))
                        {
                            return false;
                        }
                        if (sx != x || sy != y)
                            continue;

                        explicitIds.Clear();
                        for (int i = 2; i < row.Count; i++)
                        {
                            if (!QuestRules.QuestInteger(row[i], out int id) || id <= 0 || id > ushort.MaxValue)
                                return false;
                            explicitIds.Add((ushort)id);
                        }
                    }
                }

                bool found = false;
                bool valid = true;
                int matched = 0;
                foreach (var map in maps)
                {
                    bool applicable = explicitIds.Count == 0
                        ? MapSupportsRoomCode(map.Text, code)
                        : explicitIds.Contains(map.Id);
                    if (!applicable)
                        continue;

                    found = true;
                    matched++;
                    if (map.Targets.Count == 0)
                    {
                        valid = false;
                        break;
                    }

                    foreach (BossHuntCondition rule in plan)
                    {
                        if (!map.Targets.Any(m => m.TemplateId == rule.Monster))
                            valid = false;
                    }
                    if (!valid)
                        break;
                }

                if (found && valid && (explicitIds.Count == 0 || matched == explicitIds.Count))
                    eligible.Add(((byte)x, (byte)y));
            }
        }

        if (eligible.Count == 0)
            return false;

        for (int i = 0; i < plan.Count; i++)
        {
            for (uint n = 0; n < occurrences[i]; n++)
            {
                var cell = eligible[Random.Shared.Next(eligible.Count)];
                plan[i].Rooms.Add(cell);
                DnfLog.Info("server", $"Citris boss entrance target dungeon={dungeon.DungeonId} monster={plan[i].Monster} room={cell.X},{cell.Y} required={plan[i].Required}");
            }
        }

        result.AddRange(plan);
        return true;
    }

    public static bool BuildBossHuntPlan(
        PvfReader pvf,
        TutorialDungeonDefinition dungeon,
        out List<BossHuntCondition> result)
    {
        result = [];
        return BuildBossHuntPlan(pvf, dungeon, result);
    }

    public static bool AppendBossHuntMonsters(
        PvfReader pvf,
        TutorialDungeonDefinition room,
        IReadOnlyList<BossHuntCondition> plan)
    {
        if (pvf is null || room is null || plan is null)
            return false;
        if (plan.Count == 0)
            return true;

        if (!FindListPath(pvf.ReadText("map/map.lst"), room.MapId, out string path))
            return false;

        var targets = new List<DungeonMonsterDefinition>();
        if (!ParseConditionalMapMonsters(pvf.ReadText("map/" + LowerPath(path)), room.BasisLevel, targets))
            return false;

        var monsters = new List<DungeonMonsterDefinition>(room.Monsters);
        foreach (BossHuntCondition rule in plan)
        {
            foreach (var cell in rule.Rooms)
            {
                if (cell.X != room.StartX || cell.Y != room.StartY)
                    continue;

                bool found = false;
                foreach (DungeonMonsterDefinition target in targets)
                {
                    if (target.TemplateId == rule.Monster)
                    {
                        if (monsters.Count == byte.MaxValue)
                            return false;
                        monsters.Add(target.Clone());
                        found = true;
                        DnfLog.Info("server", $"Citris boss entrance spawn dungeon={room.DungeonId} map={room.MapId} room={room.StartX},{room.StartY} monster={target.TemplateId} placement={target.PlacementIndex} kind={target.Kind}");
                    }
                }
                if (!found)
                    return false;
            }
        }

        room.Monsters = monsters;
        return true;
    }

    // ---------------- data/dungeon_data.cpp 地下城与房间加载 ----------------

    public static bool LoadSpecialRoom(
        PvfReader pvf,
        ushort dungeonId,
        ushort mapId,
        out TutorialDungeonDefinition result)
    {
        result = new TutorialDungeonDefinition();
        if (pvf is null)
            return false;

        if (!FindListPath(pvf.ReadText("dungeon/dungeon.lst"), dungeonId, out string dungeonPath) ||
            !FindListPath(pvf.ReadText("map/map.lst"), mapId, out string mapPath))
        {
            return false;
        }

        var room = new TutorialDungeonDefinition();
        if (!MonsterLevelRules.ParseDungeonBasisLevel(pvf.ReadText("dungeon/" + LowerPath(dungeonPath)), out int basis) ||
            !ParseMapEntities(pvf, pvf.ReadText("map/" + LowerPath(mapPath)), basis, room.Monsters))
        {
            return false;
        }

        room.Valid = true;
        room.DungeonId = dungeonId;
        room.MapId = mapId;
        room.BasisLevel = (byte)basis;
        room.ExperienceWeight = 0f;
        result = room;
        return true;
    }

    private static bool LoadSpecifiedRoom(
        PvfReader pvf,
        string script,
        int x,
        int y,
        bool boss,
        byte entrance,
        int basis,
        out ushort mapId,
        List<DungeonMonsterDefinition> monsters,
        out bool specified)
    {
        mapId = 0;
        specified = false;
        var fields = QuestRules.ReadQuestFields(script);
        if (!fields.TryGetValue(boss ? "[boss map specification]" : "[map specification]", out List<List<string>>? rows))
            return true;

        var candidates = new List<ushort>();
        foreach (List<string> row in rows)
        {
            if (row.Count < 2 ||
                !QuestRules.QuestInteger(row[0], out int cellX) ||
                !QuestRules.QuestInteger(row[1], out int cellY))
            {
                return false;
            }
            if (cellX != x || cellY != y)
                continue;

            candidates.Clear();
            for (int i = 2; i < row.Count; i++)
            {
                if (!QuestRules.QuestInteger(row[i], out int id) || id <= 0 || id > ushort.MaxValue)
                    return false;
                candidates.Add((ushort)id);
            }
        }

        if (candidates.Count == 0)
            return true;

        specified = true;
        if (entrance != 0)
        {
            string list = pvf.ReadText("map/map.lst");
            var eligible = new List<ushort>();
            foreach (ushort id in candidates)
            {
                if (!FindListPath(list, id, out string candidatePath))
                    return false;
                string text = pvf.ReadText("map/" + LowerPath(candidatePath));
                if (string.IsNullOrEmpty(text))
                    return false;
                if (MapSupportsEntrance(text, string.Empty, entrance))
                    eligible.Add(id);
            }

            candidates = eligible;
            if (candidates.Count == 0)
            {
                DnfLog.Err("server", $"Citris specified room has no entrance cell=({x},{y}) boss={(boss ? 1 : 0)} entrance={entrance}");
                return false;
            }
        }

        ushort selected = candidates[Random.Shared.Next(candidates.Count)];
        if (!FindListPath(pvf.ReadText("map/map.lst"), selected, out string path) ||
            !ParseMapEntities(pvf, pvf.ReadText("map/" + LowerPath(path)), basis, monsters))
        {
            DnfLog.Err("server", $"Citris specified room entity load failed cell=({x},{y}) map={selected} path={path}");
            return false;
        }

        mapId = selected;
        DnfLog.Info("server", $"Citris specified room cell=({x},{y}) boss={(boss ? 1 : 0)} map={selected} candidates={candidates.Count}");
        return true;
    }

    private static bool LoadMatchingRoom(
        PvfReader pvf,
        ushort dungeonId,
        string code,
        bool boss,
        byte entrance,
        int basis,
        out ushort mapId,
        List<DungeonMonsterDefinition> monsters,
        bool dummy = false,
        bool starting = false)
    {
        mapId = 0;
        var candidates = new List<(ushort Id, string Path)>();
        foreach (var entry in PvfScriptHelpers.ParseItemList(pvf.ReadText("map/map.lst")))
        {
            uint id = entry.Key;
            if (id == 0 || id > ushort.MaxValue)
                continue;

            string path = LowerPath(entry.Value);
            string text = pvf.ReadText("map/" + path);
            if (!MapBelongsToDungeon(text, dungeonId) || !MapSupportsEntrance(text, code, entrance))
                continue;

            if (starting)
            {
                if (!QuestRules.QuestNumbers(QuestRules.ReadQuestFields(text), "[dungeon start area]", out List<int> area) ||
                    area.Count != 4 ||
                    area[2] <= 0)
                {
                    continue;
                }
            }

            string type = MapTypeTag(text);
            if (dummy ? type != "[dummy]" : boss ? type != "[boss]" : (!string.IsNullOrEmpty(type) && type != "[normal]"))
                continue;

            candidates.Add(((ushort)id, path));
        }

        if (candidates.Count == 0)
        {
            DnfLog.Err("server", $"Citris room has no matching candidate dungeon={dungeonId} code={code} boss={(boss ? 1 : 0)} starting={(starting ? 1 : 0)}");
            return false;
        }

        var selected = candidates[Random.Shared.Next(candidates.Count)];
        if (!ParseMapEntities(pvf, pvf.ReadText("map/" + selected.Path), basis, monsters))
            return false;

        mapId = selected.Id;
        DnfLog.Info("server", $"Citris room candidate dungeon={dungeonId} code={code} boss={(boss ? 1 : 0)} map={mapId} count={candidates.Count} path={selected.Path}");
        return true;
    }

    public static bool LoadDungeon(
        PvfReader pvf,
        ushort dungeonId,
        out TutorialDungeonDefinition dungeon,
        string mazeScript = "")
    {
        dungeon = new TutorialDungeonDefinition();
        if (pvf is null)
            return false;

        string dungeonList = pvf.ReadText("dungeon/dungeon.lst");
        if (!FindListPath(dungeonList, dungeonId, out string dungeonPath))
            return false;

        string normalizedDungeonPath = LowerPath(dungeonPath);
        if (!normalizedDungeonPath.EndsWith(".dgn", StringComparison.Ordinal))
            return false;

        var loaded = new TutorialDungeonDefinition
        {
            DungeonId = dungeonId,
            MazeScript = mazeScript ?? string.Empty,
        };

        string dungeonText = string.IsNullOrEmpty(mazeScript)
            ? pvf.ReadText("dungeon/" + normalizedDungeonPath)
            : mazeScript;

        if (!MonsterLevelRules.ParseDungeonBasisLevel(dungeonText, out int basisLevel) ||
            !ExperienceAndFatigueRules.ParseDungeonExperienceWeight(dungeonText, out float expWeight))
        {
            DnfLog.Warn("server", $"PVF dungeon {dungeonId} missing/invalid basis level or experience weight");
            return false;
        }

        loaded.BasisLevel = (byte)basisLevel;
        loaded.ExperienceWeight = expWeight;

        var startRooms = new List<(int X, int Y)>();
        if (!ParseStartMapList(dungeonText, startRooms))
        {
            DnfLog.Err("server", $"Citris dungeon load failed dungeon={dungeonId} stage=start-map");
            return false;
        }

        var startRoom = startRooms[(int)((uint)Environment.TickCount % (uint)startRooms.Count)];
        loaded.StartX = (byte)startRoom.X;
        loaded.StartY = (byte)startRoom.Y;
        if (ParseBossMap(dungeonText, out byte bossX, out byte bossY))
        {
            loaded.BossX = bossX;
            loaded.BossY = bossY;
        }

        if (!LoadSpecifiedRoom(pvf, dungeonText, loaded.StartX, loaded.StartY, false, 0, basisLevel, out ushort specifiedMapId, loaded.Monsters, out bool specified))
        {
            DnfLog.Err("server", $"Citris dungeon load failed dungeon={dungeonId} stage=specified-room cell={loaded.StartX},{loaded.StartY}");
            return false;
        }
        if (specified)
        {
            loaded.MapId = specifiedMapId;
            loaded.Valid = true;
            dungeon = loaded;
            return true;
        }

        if (!ParseDungeonRoomCode(dungeonText, loaded.StartX, loaded.StartY, out string startCode))
        {
            DnfLog.Err("server", $"Citris dungeon load failed dungeon={dungeonId} stage=room-code cell={loaded.StartX},{loaded.StartY}");
            return false;
        }

        if (!LoadMatchingRoom(pvf, dungeonId, startCode, false, 0, basisLevel, out ushort matchedMapId, loaded.Monsters, dummy: false, starting: true))
        {
            DnfLog.Err("server", $"Citris dungeon load failed dungeon={dungeonId} stage=matching-room code={startCode}");
            return false;
        }

        loaded.MapId = matchedMapId;
        loaded.Valid = true;
        dungeon = loaded;
        return true;
    }

    public static bool LoadDungeonRoomAt(
        PvfReader pvf,
        ushort dungeonId,
        int x,
        int y,
        byte bossX,
        byte bossY,
        byte entrance,
        out ushort mapId,
        List<DungeonMonsterDefinition> monsters,
        bool dummy = false,
        string mazeScript = "")
    {
        mapId = 0;
        if (pvf is null || monsters is null)
            return false;

        string dungeonList = pvf.ReadText("dungeon/dungeon.lst");
        if (!FindListPath(dungeonList, dungeonId, out string dungeonPath))
            return false;

        string normalizedDungeonPath = LowerPath(dungeonPath);
        if (!normalizedDungeonPath.EndsWith(".dgn", StringComparison.Ordinal))
            return false;

        string dungeonText = string.IsNullOrEmpty(mazeScript)
            ? pvf.ReadText("dungeon/" + normalizedDungeonPath)
            : mazeScript;

        if (!MonsterLevelRules.ParseDungeonBasisLevel(dungeonText, out int basisLevel))
        {
            DnfLog.Warn("server", $"PVF dungeon {dungeonId} missing/invalid basis level");
            return false;
        }

        if (!ParseDungeonRoomCode(dungeonText, x, y, out string code))
            return false;

        if (dummy)
            return LoadMatchingRoom(pvf, dungeonId, code, false, entrance, basisLevel, out mapId, monsters, dummy: true);

        bool wantBoss = bossX == x && bossY == y;
        if (!LoadSpecifiedRoom(pvf, dungeonText, x, y, wantBoss, entrance, basisLevel, out mapId, monsters, out bool specified))
            return false;
        if (specified)
            return true;

        return LoadMatchingRoom(pvf, dungeonId, code, wantBoss, entrance, basisLevel, out mapId, monsters);
    }

    public static bool LoadDungeonRoomAt(
        PvfReader pvf,
        ushort dungeonId,
        int x,
        int y,
        byte bossX,
        byte bossY,
        byte entrance,
        out ushort mapId,
        out List<DungeonMonsterDefinition> monsters,
        bool dummy = false,
        string mazeScript = "")
    {
        monsters = [];
        return LoadDungeonRoomAt(pvf, dungeonId, x, y, bossX, bossY, entrance, out mapId, monsters, dummy, mazeScript);
    }

    public static bool LoadTutorialDungeon(PvfReader pvf, out TutorialDungeonDefinition dungeon)
    {
        dungeon = new TutorialDungeonDefinition();
        if (pvf is null)
            return false;

        string dungeonList = pvf.ReadText("dungeon/dungeon.lst");
        if (!FindListId(dungeonList, "Tutorial/Tutorial.dgn", out ushort dungeonId) ||
            !FindListPath(dungeonList, dungeonId, out string dungeonPath))
        {
            return false;
        }

        string normalizedDungeonPath = LowerPath(dungeonPath);
        int extension = normalizedDungeonPath.LastIndexOf(".dgn", StringComparison.Ordinal);
        if (extension < 0)
            return false;

        string mapPath = normalizedDungeonPath[..extension] + ".map";
        var loaded = new TutorialDungeonDefinition { DungeonId = dungeonId };
        string dungeonText = pvf.ReadText("dungeon/" + normalizedDungeonPath);

        if (!MonsterLevelRules.ParseDungeonBasisLevel(dungeonText, out int basisLevel) ||
            !ExperienceAndFatigueRules.ParseDungeonExperienceWeight(dungeonText, out float expWeight) ||
            !ParseStartMap(dungeonText, out byte startX, out byte startY) ||
            !FindListId(pvf.ReadText("map/map.lst"), mapPath, out ushort mapId) ||
            !ParseMapEntities(pvf, pvf.ReadText("map/" + mapPath), basisLevel, loaded.Monsters))
        {
            return false;
        }

        loaded.ExperienceWeight = expWeight;
        loaded.StartX = startX;
        loaded.StartY = startY;
        loaded.MapId = mapId;
        loaded.BasisLevel = (byte)basisLevel;
        loaded.Valid = true;
        dungeon = loaded;
        return true;
    }

    // ---------------- data/dungeon_routes.cpp 迷宫布局路由、任务房与假领主路线 ----------------

    private static bool ReadBossCells(
        IReadOnlyDictionary<string, List<List<string>>> fields,
        out List<(byte X, byte Y)> cells)
    {
        cells = [];
        if (!QuestRules.QuestNumbers(fields, "[boss map]", out List<int> coordinates) ||
            (coordinates.Count % 2) != 0)
        {
            return false;
        }

        var parsed = new List<(byte X, byte Y)>(coordinates.Count / 2);
        for (int i = 0; i < coordinates.Count; i += 2)
        {
            if (coordinates[i] < 0 || coordinates[i] > byte.MaxValue ||
                coordinates[i + 1] < 0 || coordinates[i + 1] > byte.MaxValue)
            {
                return false;
            }
            parsed.Add(((byte)coordinates[i], (byte)coordinates[i + 1]));
        }

        cells = parsed;
        return true;
    }

    public static bool SelectDungeonMaze(
        string source,
        byte difficulty,
        bool hell,
        IReadOnlyList<CharacterRecord> members,
        IReadOnlyCollection<ushort> completed,
        out string script,
        out byte index,
        bool randomHell = false,
        IReadOnlyDictionary<ushort, Dictionary<string, List<List<string>>>>? catalog = null)
    {
        script = string.Empty;
        index = 0;
        if (source is null || members is null || completed is null)
            return false;

        var boundaries = new List<int>();
        for (int pos = 0; pos < source.Length;)
        {
            if (pos + 1 < source.Length && source[pos] == '/' && source[pos + 1] == '/')
            {
                int end = source.IndexOf('\n', pos + 2);
                pos = end < 0 ? source.Length : end + 1;
            }
            else if (pos + 1 < source.Length && source[pos] == '/' && source[pos + 1] == '*')
            {
                int end = source.IndexOf("*/", pos + 2, StringComparison.Ordinal);
                if (end < 0)
                    return false;
                pos = end + 2;
            }
            else if (source[pos] == '`')
            {
                int end = source.IndexOf('`', pos + 1);
                if (end < 0)
                    return false;
                pos = end + 1;
            }
            else if (source[pos] == '[')
            {
                int end = source.IndexOf(']', pos + 1);
                if (end < 0)
                    return false;
                if (source.AsSpan(pos, end - pos + 1).SequenceEqual("[maze info]"))
                    boundaries.Add(pos);
                pos = end + 1;
            }
            else
            {
                pos++;
            }
        }

        if (boundaries.Count == 0)
        {
            script = source;
            return !string.IsNullOrEmpty(script);
        }

        string common = source[..boundaries[0]];
        var layouts = new List<string>(boundaries.Count);
        for (int i = 0; i < boundaries.Count; i++)
        {
            int end = i + 1 < boundaries.Count ? boundaries[i + 1] : source.Length;
            layouts.Add(source.Substring(boundaries[i], end - boundaries[i]));
        }

        if (layouts.Count > 256 || members.Count == 0)
            return false;

        static bool HasValidSealDoor(Dictionary<string, List<List<string>>> layoutFields) =>
            QuestRules.QuestNumbers(layoutFields, "[seal door map index]", out List<int> sealMap) &&
            sealMap.Count == 1 && sealMap[0] > 0 && sealMap[0] <= ushort.MaxValue &&
            QuestRules.QuestNumbers(layoutFields, "[seal door pos]", out List<int> sealPos) &&
            sealPos.Count == 2 &&
            sealPos[0] >= 0 && sealPos[0] <= byte.MaxValue &&
            sealPos[1] >= 0 && sealPos[1] <= byte.MaxValue;

        var active = new List<int>();
        var cleared = new List<int>();
        var normal = new List<int>();
        var allNormal = new List<int>();

        for (int i = 0; i < layouts.Count; i++)
        {
            var fields = QuestRules.ReadQuestFields(layouts[i]);
            if (!QuestRules.QuestNumbers(fields, "[quest connection]", out List<int> connection) ||
                !QuestRules.QuestNumbers(fields, "[party num check]", out List<int> party) ||
                !QuestRules.QuestNumbers(fields, "[escape hell]", out List<int> escape))
            {
                return false;
            }

            if ((party.Count > 0 && (party.Count != 2 || party[0] < 0 || party[1] < party[0])) ||
                (escape.Count > 0 && escape.Count != 1))
            {
                return false;
            }

            int type = connection.Count == 0 ? -1 : connection[0];
            if (type < -1 || type > 1 ||
                (connection.Count > 0 && connection.Count != (type == 0 ? 3 : 2)))
            {
                return false;
            }

            if (type == -1)
            {
                allNormal.Add(i);
                if (party.Count == 0 || (members.Count >= party[0] && members.Count <= party[1]))
                    normal.Add(i);
                continue;
            }

            if (connection[1] <= 0 || connection[1] > ushort.MaxValue ||
                (type == 0 && (connection[2] < -1 || connection[2] > 3)))
            {
                return false;
            }

            ushort quest = (ushort)connection[1];
            if (type == 1)
            {
                // [quest connection] 1 <questId> 表示完成前置主线后永久切换的正式常规图（如根特南门 Maze 2）。
                // 开启主动或随机深渊时不得回退到旧任务过渡图；仅校验当前迷宫自身具备合法封印门配置即可正常进入。
                if ((hell || randomHell) && !HasValidSealDoor(fields))
                    continue;

                if (completed.Contains(quest))
                    cleared.Add(i);
                continue;
            }

            if (hell || (randomHell && escape.Count > 0 && escape[0] != 0))
                continue;

            if (catalog is not null && catalog.TryGetValue(quest, out var definition))
            {
                if (!QuestRules.QuestNumbers(definition, "[cant giveup]", out List<int> solo))
                    return false;
                if (solo.Count == 1 && solo[0] == 1 && (members.Count > 1 || hell || randomHell))
                    continue;
            }

            if (difficulty >= connection[2])
            {
                bool doing = members.Any(member =>
                    member.Quests.Any(entry => entry.Id == quest && entry.Progress != 0));
                if (doing)
                    active.Add(i);
            }
        }

        List<int> eligible = active.Count > 0 ? active
            : cleared.Count > 0 ? cleared
            : normal.Count > 0 ? normal
            : allNormal;
        if (eligible.Count == 0)
            return false;

        int selected = eligible[Random.Shared.Next(eligible.Count)];
        script = common + layouts[selected];

        var selectedFields = QuestRules.ReadQuestFields(script);
        if (!selectedFields.ContainsKey("[hell dungeon]"))
        {
            if (!QuestRules.QuestNumbers(QuestRules.ReadQuestFields(source), "[hell dungeon]", out List<int> hellFlag) ||
                hellFlag.Count > 1)
            {
                return false;
            }
            if (hellFlag.Count > 0)
                script += $"\n[hell dungeon] {hellFlag[0]}\n";
        }

        index = (byte)selected;
        var chosenLayoutFields = QuestRules.ReadQuestFields(layouts[selected]);
        List<string> connTokens = QuestRules.QuestValues(chosenLayoutFields, "[quest connection]");
        string questLabel = connTokens.Count > 1 ? connTokens[1] : "none";
        DnfLog.Info("server", $"Citris maze selected index={index} layouts={layouts.Count} difficulty={difficulty} members={members.Count} quest={questLabel}");
        return true;
    }

    public static bool BuildQuestRoom(
        PvfReader pvf,
        TutorialDungeonDefinition dungeon,
        IReadOnlyDictionary<ushort, Dictionary<string, List<List<string>>>> catalog,
        IReadOnlyList<CharacterRecord> members,
        out QuestRoomOverride result)
    {
        result = default;
        if (pvf is null || dungeon is null || catalog is null || members is null)
            return false;

        foreach (CharacterRecord member in members)
        {
            foreach (CharacterQuest active in member.Quests)
            {
                if (active.Progress == 0)
                    continue;
                if (!catalog.TryGetValue(active.Id, out var questFields))
                    continue;

                if (!QuestRules.QuestNumbers(questFields, "[appear map]", out List<int> values))
                    return false;
                if (values.Count == 0 || (values.Count == 4 && values[0] == -1 && values[1] == -1 && values[2] == -1 && values[3] == -1))
                    continue;
                if (values.Count != 4)
                    return false;

                if (values[1] != -1)
                {
                    DnfLog.Warn("server", $"Citris unsupported quest appear-map rule quest={active.Id} dungeon={dungeon.DungeonId} rule={values[0]},{values[1]},{values[2]},{values[3]}; no Citris configuration evidence");
                    continue;
                }

                if (values[0] != dungeon.DungeonId)
                    continue;
                if (values[2] < 1 || values[2] > ushort.MaxValue || values[3] < 0 || values[3] > 100)
                    return false;
                if ((uint)values[3] < DungeonRandom.NextUInt32Inclusive(Random.Shared, 0, 99))
                    continue;

                if (!FindListPath(pvf.ReadText("dungeon/dungeon.lst"), dungeon.DungeonId, out string path))
                    return false;

                string dgnText = string.IsNullOrEmpty(dungeon.MazeScript)
                    ? pvf.ReadText("dungeon/" + LowerPath(path))
                    : dungeon.MazeScript;

                if (!ReadBossCells(QuestRules.ReadQuestFields(dgnText), out var candidates))
                    return false;

                int bossIdx = candidates.IndexOf((dungeon.BossX, dungeon.BossY));
                if (bossIdx < 0)
                    return false;

                if (candidates.Count < 2)
                {
                    DnfLog.Info("server", $"Citris quest room deferred dungeon={dungeon.DungeonId} quest={active.Id} map={values[2]}: selected maze has no alternate boss cell");
                    continue;
                }

                var cell = bossIdx + 1 < candidates.Count ? candidates[bossIdx + 1] : candidates[bossIdx - 1];
                if (!LoadSpecialRoom(pvf, dungeon.DungeonId, (ushort)values[2], out _))
                    return false;

                result = new QuestRoomOverride
                {
                    Map = (ushort)values[2],
                    Quest = active.Id,
                    X = cell.X,
                    Y = cell.Y,
                };
                DnfLog.Info("server", $"Citris quest room dungeon={dungeon.DungeonId} quest={result.Quest} map={result.Map} cell={result.X},{result.Y} owner={member.CharacterId}");
                return true;
            }
        }

        return true;
    }

    public static bool BuildDummyRoute(
        PvfReader pvf,
        TutorialDungeonDefinition dungeon,
        List<(byte X, byte Y)> route)
    {
        if (pvf is null || dungeon is null || route is null)
            return false;

        route.Clear();
        if (!FindListPath(pvf.ReadText("dungeon/dungeon.lst"), dungeon.DungeonId, out string path))
            return false;

        string dgnText = string.IsNullOrEmpty(dungeon.MazeScript)
            ? pvf.ReadText("dungeon/" + LowerPath(path))
            : dungeon.MazeScript;

        var fields = QuestRules.ReadQuestFields(dgnText);
        if (!QuestRules.QuestNumbers(fields, "[dummy appear count]", out List<int> counts))
            return false;
        if (counts.Count == 0 || (counts.Count == 1 && counts[0] == 0))
            return true;
        if (counts.Count != 1 || counts[0] < 0 || counts[0] > byte.MaxValue)
            return false;

        if (!ReadBossCells(fields, out var candidates))
            return false;
        if (candidates.Count <= 1)
            return true;

        var previous = (dungeon.BossX, dungeon.BossY);
        if (!candidates.Contains(previous))
            return false;

        var selected = new List<(byte X, byte Y)>(counts[0]);
        for (int i = 0; i < counts[0]; i++)
        {
            var next = new List<(byte X, byte Y)>();
            foreach (var cell in candidates)
            {
                if (cell != previous)
                    next.Add(cell);
            }
            if (next.Count == 0)
                return false;

            previous = next[Random.Shared.Next(next.Count)];
            selected.Add(previous);
        }

        route.AddRange(selected);
        return true;
    }

    public static bool BuildDummyRoute(
        PvfReader pvf,
        TutorialDungeonDefinition dungeon,
        out List<(byte X, byte Y)> route)
    {
        route = [];
        return BuildDummyRoute(pvf, dungeon, route);
    }

    // ---------------- data/character_data.cpp 兼容转发入口 ----------------

    public static int ReadPvfStat(string section, string name) =>
        CharacterGrowthAndSkillRules.ReadPvfStat(section, name);

    public static bool ParseInitialStats(string text, out CharacterStats stats) =>
        CharacterGrowthAndSkillRules.ParseInitialStats(text, out stats);

    public static int ParseSkillClass(string text) =>
        CharacterGrowthAndSkillRules.ParseSkillClass(text);

    public static bool IsActiveSkill(string text) =>
        CharacterGrowthAndSkillRules.IsActiveSkill(text);

    public static List<CharacterSkill> ParseInitialSkills(
        PvfReader pvf,
        string characterText,
        string skillListPath,
        bool panelOnly = false) =>
        CharacterGrowthAndSkillRules.ParseInitialSkills(pvf, characterText, skillListPath, panelOnly);

    public static List<CharacterSkill> ParseCareerSkills(
        PvfReader pvf,
        string characterText,
        string skillListPath,
        byte growType) =>
        CharacterGrowthAndSkillRules.ParseCareerSkills(pvf, characterText, skillListPath, growType);

    public static bool ParseAwakeningSkills(
        PvfReader pvf,
        string source,
        string skillListPath,
        byte growType,
        byte awakening,
        out List<CharacterSkill> skills) =>
        CharacterGrowthAndSkillRules.ParseAwakeningSkills(pvf, source, skillListPath, growType, awakening, out skills);

    // ---------------- 精确模拟 C++ std::istringstream 与 std::quoted(s, '`') 内部流工具 ----------------

    private static void SkipStreamWhitespace(TextReader reader)
    {
        while (true)
        {
            int peek = reader.Peek();
            if (peek < 0 || !char.IsWhiteSpace((char)peek))
                break;
            reader.Read();
        }
    }

    private static bool TryReadStreamInt32(TextReader reader, out int value)
    {
        value = 0;
        SkipStreamWhitespace(reader);
        var sb = new StringBuilder(16);
        int first = reader.Peek();
        if (first is '+' or '-')
            sb.Append((char)reader.Read());

        while (true)
        {
            int ch = reader.Peek();
            if (ch is < '0' or > '9')
                break;
            sb.Append((char)reader.Read());
        }

        return sb.Length > 0 &&
               int.TryParse(sb.ToString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryReadStreamUInt32(TextReader reader, out uint value)
    {
        value = 0;
        SkipStreamWhitespace(reader);
        var sb = new StringBuilder(16);
        if (reader.Peek() == '+')
            reader.Read();

        while (true)
        {
            int ch = reader.Peek();
            if (ch is < '0' or > '9')
                break;
            sb.Append((char)reader.Read());
        }

        return sb.Length > 0 &&
               uint.TryParse(sb.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryReadStreamQuotedBacktick(TextReader reader, out string value)
    {
        value = string.Empty;
        SkipStreamWhitespace(reader);
        int first = reader.Peek();
        if (first < 0)
            return false;

        if (first != '`')
        {
            var token = new StringBuilder();
            while (true)
            {
                int ch = reader.Peek();
                if (ch < 0 || char.IsWhiteSpace((char)ch))
                    break;
                token.Append((char)reader.Read());
            }
            value = token.ToString();
            return value.Length > 0;
        }

        reader.Read();
        var sb = new StringBuilder();
        while (true)
        {
            int ch = reader.Read();
            if (ch < 0)
                return false;
            if (ch == '\\')
            {
                int escaped = reader.Read();
                if (escaped < 0)
                    return false;
                sb.Append((char)escaped);
                continue;
            }
            if (ch == '`')
            {
                value = sb.ToString();
                return true;
            }
            sb.Append((char)ch);
        }
    }
}
