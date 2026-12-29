namespace Citris60.Server;

/// <summary>
/// s318：/gm dgn 保护 —— 解析「副本 → 所属城镇入口 (town, area)」。
/// 依据官方数据链：town/town.lst → town/*.twn 的 [area] → `[dungeon gate]` 后的世界地图号（同 HellSelectionRules.SelectionWorldMap）
/// → worldmap/*.wdm 的 [dungeon] 列表（每项两列：副本 id + 附加值）。
/// 背景：站在赫顿玛尔(town2)用 /gm dgn 1 进洛兰，ACT8 客户端在进图完成后 ~1.5s 崩溃；先送回洛兰入口（town1 area2 = 艾尔文防线副本门）再进图则双端存活。
/// </summary>
public static class GmDungeonTownRules
{
    private static readonly object GateLock = new();
    private static PvfReader? _gatePvf;
    private static List<(ushort Dungeon, byte Town, byte Area)>? _gates;

    /// <summary>副本所属的城镇入口。找不到（如部分隐藏副本不在任何 [dungeon gate] 世界地图里）返回 false，不做保护。</summary>
    public static bool TryResolveEntry(PvfReader? pvf, ushort dungeonId, out byte town, out byte area)
    {
        town = 0;
        area = 0;
        if (pvf is null || dungeonId == 0) return false;
        EnsureGates(pvf);
        List<(ushort Dungeon, byte Town, byte Area)>? gates = _gates;
        if (gates is null) return false;
        foreach ((ushort Dungeon, byte Town, byte Area) g in gates)
        {
            if (g.Dungeon != dungeonId) continue;
            town = g.Town;
            area = g.Area;
            return true;
        }
        return false;
    }

    private static void EnsureGates(PvfReader pvf)
    {
        lock (GateLock)
        {
            if (ReferenceEquals(_gatePvf, pvf) && _gates is not null)
                return;
            var gates = new List<(ushort, byte, byte)>();
            try
            {
                string townList = pvf.ReadText("town/town.lst");
                string worldList = pvf.ReadText("worldmap/worldmap.lst");
                foreach (KeyValuePair<uint, string> town in PvfScriptHelpers.ParseItemList(townList))
                {
                    if (town.Key == 0 || town.Key > byte.MaxValue) continue;
                    string townScript = pvf.ReadText("town/" + PvfScriptHelpers.LowerPath(town.Value));
                    if (string.IsNullOrEmpty(townScript)) continue;
                    List<string> tokens = PvfScriptHelpers.ItemScriptTokens(townScript);
                    for (int i = 0; i + 1 < tokens.Count; i++)
                    {
                        if (tokens[i] != "[area]") continue;
                        if (!PvfScriptHelpers.CommerceNumber(tokens[++i], out uint areaIndex) || areaIndex > byte.MaxValue) continue;
                        for (i++; i < tokens.Count && tokens[i] != "[/area]"; i++)
                        {
                            if (tokens[i] != "`[dungeon gate]`" || i + 1 >= tokens.Count) continue;
                            if (!PvfScriptHelpers.CommerceNumber(tokens[i + 1], out uint world) || world == 0 || world > ushort.MaxValue) continue;
                            if (!PvfScriptHelpers.FindListPath(worldList, world, out string worldPath)) continue;
                            string wdm = pvf.ReadText("worldmap/" + PvfScriptHelpers.LowerPath(worldPath));
                            if (string.IsNullOrEmpty(wdm)) continue;
                            if (!QuestRules.QuestNumbers(QuestRules.ReadQuestFields(wdm), "[dungeon]", out List<int> dungeons)) continue;
                            for (int k = 0; k + 1 < dungeons.Count; k += 2)
                            {
                                int id = dungeons[k];
                                if (id <= 0 || id > ushort.MaxValue) continue;
                                gates.Add(((ushort)id, (byte)town.Key, (byte)areaIndex));
                            }
                        }
                    }
                }
            }
            catch
            {
                /* 解析失败：退化为不做保护 */
            }
            _gatePvf = pvf;
            _gates = gates;
        }
    }
}