using System.Text;

namespace Citris60.Server;

/// <summary>
/// s199：从 PVF 解析 stackable 道具的中文名，供活动 12「土罐改版」按名称关键词匹配道具、以及多抽奖励邮件文案使用。
/// 支持两种 [name] 写法：`字面名`（如 7138 → `土罐的袖珍罐 (鬼剑士武器)`）与本地化引用 &lt;表号::键&gt;
/// （如 7742 → &lt;13::name_7742&gt; → string.lst 表 13 = stackable/Stackable.chn.str，GBK）。按 PVF 实例缓存表。
/// </summary>
public static class ItemNameResolver
{
    private static readonly object s_lock = new();
    private static PvfReader? s_pvf;
    private static Dictionary<uint, string>? s_stringList;
    private static readonly Dictionary<string, Dictionary<string, string>> s_tables = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Encoding StrictGbk936;

    static ItemNameResolver()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        StrictGbk936 = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    /// <summary>
    /// s202：PVF 脚本里的中文字面名（如 7036 的 `[name] `压缩的胶囊``）是 GBK(CP936) 字节，
    /// 而 PvfReader.ReadText 固定按 CP949(韩语) 解码 —— GBK 字节按 CP949 解出来是韩文乱码（如「压缩的胶囊」→ 乱码），
    /// 于是 7036 这类「字面中文名」解析失败 → 关键词匹配不上 → 多抽 0 次、邮件标题也乱码。
    /// 这里改为读原始字节：先按 CP936(GBK) 严格解码（中文脚本），失败（未翻译的韩文脚本）再退回 ReadText(CP949)。
    /// </summary>
    private static string ReadScriptText(PvfReader pvf, string path)
    {
        byte[] raw = pvf.Read(path);
        if (raw.Length == 0) return string.Empty;
        try { return StrictGbk936.GetString(raw); } catch { }
        try { return pvf.ReadText(path); } catch { return string.Empty; }
    }

    /// <summary>解析 stackable 道具（relPath 为 stackable.lst 里的相对路径，如 ect/uplegacy_smw01.stk）的中文名；失败返回 fallback。</summary>
    public static string ResolveStackableName(PvfReader? pvf, string? relPath, string fallback)
    {
        if (pvf is null || string.IsNullOrEmpty(relPath)) return fallback;
        lock (s_lock)
        {
            try
            {
                string text = ReadScriptText(pvf, "stackable/" + relPath);
                string name = ResolveNameLocked(pvf, text);
                return name.Length > 0 ? name : fallback;
            }
            catch
            {
                return fallback;
            }
        }
    }

    private static string ResolveNameLocked(PvfReader pvf, string scriptText)
    {
        List<string> tokens = PvfScriptHelpers.ItemScriptTokens(scriptText);
        string token = string.Empty;
        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i] == "[name]")
            {
                token = tokens[i + 1];
                break;
            }
        }
        if (token.Length >= 2 && token[0] == '`' && token[^1] == '`')
            return token[1..^1].Trim();
        if (token.Length > 4 && token[0] == '<' && token[^1] == '>')
        {
            int sep = token.IndexOf("::", StringComparison.Ordinal);
            if (sep > 1 && uint.TryParse(token[1..sep], out uint tableId))
            {
                string key = token[(sep + 2)..^1];
                Dictionary<string, string> table = LoadTableLocked(pvf, tableId);
                if (table.TryGetValue(key, out string? value) && value.Length > 0)
                    return value;
            }
        }
        return string.Empty;
    }

    private static Dictionary<string, string> LoadTableLocked(PvfReader pvf, uint tableId)
    {
        if (!ReferenceEquals(s_pvf, pvf) || s_stringList is null)
        {
            s_pvf = pvf;
            s_tables.Clear();
            try { s_stringList = PvfScriptHelpers.ParseItemList(pvf.ReadText("string.lst")); }
            catch { s_stringList = []; }
        }
        if (s_stringList is null || !s_stringList.TryGetValue(tableId, out string? path) || string.IsNullOrEmpty(path))
            return [];
        if (s_tables.TryGetValue(path, out Dictionary<string, string>? cached))
            return cached;

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            byte[] raw = pvf.Read(path);
            if (raw.Length > 0)
            {
                string whole = Encoding.GetEncoding(936).GetString(raw);
                foreach (string line in whole.Split('\n'))
                {
                    string s = line.TrimEnd('\r', ' ', '\t');
                    int gt = s.IndexOf('>');
                    if (gt > 0)
                        map[s[..gt].Trim()] = s[(gt + 1)..].Trim();
                }
            }
        }
        catch
        {
            /* 读取失败按空表处理（回退 fallback） */
        }
        s_tables[path] = map;
        return map;
    }
}

/// <summary>s199：活动 12「土罐改版」多抽出来的额外奖励 —— 转入 GM 邮件发送的附件（道具或金币，二选一）。</summary>
public sealed class EventExtraRewardMail
{
    /// <summary>附件道具（MakeLotteryGrant 出来的 grant.Item，含随机 ItemAttr / QualitySeed 等）；金币奖励时为 null。</summary>
    public CharacterItem? Item { get; set; }

    /// <summary>金币奖励数额（pick.Item == 0 时的 Count）；道具奖励时为 0。</summary>
    public uint Gold { get; set; }
}