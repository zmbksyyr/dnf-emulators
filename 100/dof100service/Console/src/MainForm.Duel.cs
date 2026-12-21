using Serve100.Game;

namespace DnfConsole;

internal sealed partial class MainForm
{
    Control BuildTools()
    {
        string path = LocalDuelRoster.PathIn(_core.P.ServerRoot);
        var page = new Clear { AutoScroll = true };
        var panel = new Card { Dock = DockStyle.Top, Height = 360 };
        var layout = Flow(FlowDirection.TopDown);
        layout.Controls.Add(Theme.Label("决斗场陪练", 12, bold: true));
        layout.Controls.Add(Theme.Label("每档选三位大厅角色。保存后重新进入决斗场生效。", 9.5f, Theme.Sub));
        var fields = new ComboBox[3, 3];
        for (int tier = 0; tier < 3; tier++)
        {
            var row = Flow();
            row.Margin = new Padding(0, 5, 0, 5);
            var title = Theme.Label(LocalDuelRoster.Tier(tier), bold: true);
            title.Margin = new Padding(0, 6, 12, 0);
            row.Controls.Add(title);
            for (int seat = 0; seat < 3; seat++)
            {
                var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 132, MaxDropDownItems = 12 };
                box.Items.AddRange(LocalDuelRoster.Fighters.Where(f => f.Template(tier) != 0).ToArray());
                fields[tier, seat] = box;
                row.Controls.Add(box);
            }
            layout.Controls.Add(row);
        }
        var visible = new CheckBox { Text = "大厅显示陪练", AutoSize = true, ForeColor = Theme.Text };
        var walk = new CheckBox { Text = "分时短距离走动", AutoSize = true, ForeColor = Theme.Text };
        var choices = Flow();
        choices.Controls.AddRange([visible, walk]);
        layout.Controls.Add(choices);
        var actions = Flow();
        actions.Margin = new Padding(0, 12, 0, 8);
        var save = Theme.Button("保存阵容", accent: true);
        var reset = Theme.Button("恢复推荐");
        actions.Controls.AddRange([save, reset]);
        layout.Controls.Add(actions);
        var status = Theme.Label("", 9.5f, Theme.Sub);
        layout.Controls.Add(status);
        void Fill(LocalDuelRoster roster)
        {
            for (int tier = 0; tier < 3; tier++)
                for (int seat = 0; seat < 3; seat++)
                    fields[tier, seat].SelectedItem = LocalDuelRoster.Fighters.Single(f => f.Template(tier) == roster.Teams[tier][seat]);
            visible.Checked = roster.Visible;
            walk.Checked = roster.Walk;
        }
        try { Fill(LocalDuelRoster.Load(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Fill(LocalDuelRoster.Recommended());
            status.Text = "读取失败，已显示推荐阵容。保存会覆盖原配置。";
        }
        reset.Click += (_, _) => { Fill(LocalDuelRoster.Recommended()); status.Text = "已恢复推荐阵容，保存后生效。"; };
        save.Click += (_, _) =>
        {
            var teams = Enumerable.Range(0, 3).Select(t => Enumerable.Range(0, 3)
                .Select(s => ((LocalDuelFighter)fields[t, s].SelectedItem!).Template(t)).ToArray()).ToArray();
            try
            {
                new LocalDuelRoster(teams, visible.Checked, walk.Checked).Save(path);
                status.Text = "已保存。重新进入决斗场即可查看。";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Info(ex.Message); }
        };
        panel.Controls.Add(layout);
        page.Controls.Add(panel);
        return page;
    }
}
