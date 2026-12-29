namespace Dnf115;

internal sealed partial class ConsoleWindow
{
    int? _townDraft;

    void CheckTownCompanion() =>
        Tell("伙伴检测", "公开版不带伙伴模块。\n假人可以在城镇组队，但不会进副本。");

    void PluginsPage()
    {
        PageFrame("插件", null, null);
        const float x = PageX + 36, w = PageW - 72, right = x + w;
        float top = CardY + 30;
        int? saved = _core.ReadTownBots();
        int count = _townDraft ?? (saved is > 0 ? saved.Value : Core.RecommendedTownBots);
        Row("users", "假人陪玩", "等级和装备跟随所在区域的副本，115 级区域才是三觉毕业队友；约一成穿稀有时装。", "");
        Label(saved switch { null => "配置异常，请重新保存", 0 => "未开启", _ => $"已开启 · 每区 {saved} 人" },
            x + 166, top + 9, 300, 34, 15, saved == null ? Ink.Red : saved > 0 ? Ink.Green : Ink.Dim);
        Link("同账号编队", x + 60, top + 86, OpenBotPlugin);
        Link("伙伴检测", x + 162, top + 86, CheckTownCompanion);
        Label("公开版仅城镇组队，进副本需要另外的伙伴模块。", x + 249, top + 85, 320, 26, 14, Ink.Dim);

        const float left = right - 362;
        Label($"每区人数  ·  推荐 {Core.RecommendedTownBots} 人", left, top, 194, 24, 14, Ink.Mute, align: ContentAlignment.MiddleCenter);
        Button("−", left, top + 32, 48, 48, count > 1 ? () => SelectCount(count - 1) : null, size: 22);
        Label($"{count} 人", left + 48, top + 32, 98, 48, 17, bold: true, align: ContentAlignment.MiddleCenter);
        Button("+", right - 216, top + 32, 48, 48, count < Core.MaxTownBots ? () => SelectCount(count + 1) : null, size: 22);
        int[] presets = [6, Core.RecommendedTownBots, 50, Core.MaxTownBots];
        for (int i = 0; i < presets.Length; i++)
        {
            int preset = presets[i];
            var box = R(left + i * 50, top + 90, 44, 30);
            Add(box, (p, hover) =>
            {
                Color ink = count == preset ? Ink.Gold : hover ? Ink.Text : Ink.Mute;
                p.Stroke(box, count == preset || hover ? ink : Ink.Edge, 4);
                p.Text(preset.ToString(), box, 14, ink, true, ContentAlignment.MiddleCenter);
            }, () => SelectCount(preset));
        }
        Button(saved == count ? "已保存" : saved == 0 ? "开启假人" : "保存人数",
            right - 148, top + 32, 148, 48, saved == count ? null : () => SaveCount(count), Look.Main);
        if (saved > 0) Link("关闭假人", right - 104, top + 92, () => SaveCount(0), color: Ink.Mute);
        Rule(x, top + 140, w);
        top += 167;
        string? client = _core.ClientDir();
        var info = new AssistFiles(client, false);
        string status = info.Inaccessible ? "部分文件无法读取" : info.Client == null ? "请先选择游戏目录" :
            $"旧版文件 {info.Found}/9 · " + (info.Scripts == null ? "未找到脚本目录" : "已找到脚本目录");
        Row("plugin", "内辅助", "检查旧版组件与脚本 MOD 目录。本版不自动加载旧版内辅助。", status);
        Button("检查兼容性", right - 148, top + 32, 148, 48, () => ShowAssistDetails(client));
        Rule(x, top + 140, w);
        top += 167;
        Row("user", "双开", "使用不同账号进入游戏。关闭后不影响已经打开的窗口。", $"当前运行 {_status.GameCount} 个游戏窗口");
        Check("允许双开", right - 310, top + 43, S.MultiOpen, () =>
        {
            S.MultiOpen = !S.MultiOpen;
            S.Save();
            Rebuild();
        });
        Button("登录其他账号", right - 148, top + 32, 148, 48, !S.MultiOpen || _job != null ? null : () =>
        {
            Go(Page.Single);
            UseAccount("");
            FocusInput("account");
        });

        void SelectCount(int value)
        {
            _townDraft = value;
            Rebuild();
        }

        void SaveCount(int value)
        {
            try { _core.SaveTownBots(value); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Tell("人数未保存", "请检查 Server/config 目录是否可写，稍后重试。");
                return;
            }
            _townDraft = null;
            Rebuild();
        }

        void Row(string icon, string title, string detail, string state)
        {
            float y = top;
            Add(R(x, y + 12, 48, 48), (p, _) => p.Icon(icon, x + 4, y + 16, 30, Ink.Gold));
            Label(title, x + 60, y + 8, 400, 34, 21, bold: true);
            Label(detail, x + 60, y + 52, 670, 26, 15, Ink.Mute);
            if (state.Length != 0) Label(state, x + 60, y + 86, 670, 26, 14, Ink.Dim);
        }
    }
}
