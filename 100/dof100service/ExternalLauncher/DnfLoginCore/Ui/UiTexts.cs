using System.Runtime.Serialization;

namespace DnfLogin;

/// <summary>七牛上 dnflogin/ui.json 的形状。字段都可省略：省略的沿用当前值。</summary>
[DataContract]
internal sealed class UiConfigDto
{
    [DataMember(Name = "brand")] public string? Brand { get; set; }
    [DataMember(Name = "gameName")] public string? GameName { get; set; }
    [DataMember(Name = "zoneName")] public string? ZoneName { get; set; }
    [DataMember(Name = "subtitle")] public string? Subtitle { get; set; }
    [DataMember(Name = "notices")] public string[]? Notices { get; set; }
}

/// <summary>
/// 登录器上可变的展示文字。默认值 = 内置值；可被本地配置 / 七牛远端配置 / 上次成功的缓存覆盖。
/// 远端配置只放展示文字，不放服务器地址或密码。
/// </summary>
internal sealed class UiTexts
{
    public string Brand { get; set; } = "DNF100";
    public string GameName { get; set; } = "地下城与勇士";
    public string ZoneName { get; set; } = "十年合区服";
    public string Subtitle { get; set; } = "十年合区服 · 100 级版本";
    public string[] Notices { get; set; } = DefaultNotices();

    public static string[] DefaultNotices() => new[]
    {
        "总群 527286112",
        "本服禁止挂和脚本，发现必封",
        "不管氪多少、玩了多久，这个服绝对不能开挂",
        "活动：请查看精彩内容",
        "时间：全天",
    };

    public UiTexts Clone() => new()
    {
        Brand = Brand, GameName = GameName, ZoneName = ZoneName, Subtitle = Subtitle,
        Notices = (string[])Notices.Clone(),
    };

    public UiConfigDto ToDto() => new()
    {
        Brand = Brand, GameName = GameName, ZoneName = ZoneName, Subtitle = Subtitle,
        Notices = (string[])Notices.Clone(),
    };

    public void Apply(UiConfigDto dto)
    {
        string v = Clean(dto.Brand, 24); if (v.Length > 0) Brand = v;
        v = Clean(dto.GameName, 24); if (v.Length > 0) GameName = v;
        v = Clean(dto.ZoneName, 24); if (v.Length > 0) ZoneName = v;
        v = Clean(dto.Subtitle, 64); if (v.Length > 0) Subtitle = v;
        var notices = dto.Notices;
        if (notices != null)
        {
            var list = new List<string>();
            foreach (var raw in notices)
            {
                var s = Clean(raw, 160);
                if (s.Length > 0) list.Add(s);
                if (list.Count >= 30) break;
            }
            if (list.Count > 0) Notices = list.ToArray();
        }
    }

    static string Clean(string? s, int max)
    {
        if (s == null || s.Trim().Length == 0) return "";
        var chars = new List<char>(s.Length);
        foreach (char c in s)
        {
            if (c == '\r' || c == '\n' || c == '\t') chars.Add(' ');
            else if (!char.IsControl(c)) chars.Add(c);
        }
        string t = new string(chars.ToArray()).Trim();
        if (t.Length > max) t = t.Substring(0, max).TrimEnd();
        return t;
    }
}
