using System.Drawing;
using System.Drawing.Drawing2D;

namespace Ink90.Assist;

internal sealed partial class AssistWindow
{
    // The same six grades as the 90 panel. Selection changes the background
    // and border, leaving a light, outlined caption on every grade.
    private static readonly int[] GradeColors = [0xE6E6E6, 0x4A7FD4, 0x9A5FD0, 0xE06FC0, 0xE0B23A, 0xD64848];
    private const int Gold = 0xEED096, TextMain = 0xE2EAF6, Dim = 0xA0B0CA, Rule = 0x2A4468;
    private static Color Ink(int rgb, int alpha = 255) => Color.FromArgb(alpha, Color.FromArgb(rgb));

    private static void Caption(Graphics g, string text, Rectangle rect, Font font, int color,
                                bool left = false, bool wrap = false)
    {
        using var format = new StringFormat {
            Alignment = left ? StringAlignment.Near : StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = wrap ? 0 : StringFormatFlags.NoWrap,
            Trimming = StringTrimming.EllipsisCharacter
        };
        using var outline = new SolidBrush(Ink(0x04060A, 195));
        using var foreground = new SolidBrush(Ink(color));
        var offset = rect;
        offset.X--; g.DrawString(text, font, outline, offset, format);
        offset.X += 2; g.DrawString(text, font, outline, offset, format);
        offset.X--; offset.Y--; g.DrawString(text, font, outline, offset, format);
        offset.Y += 2; g.DrawString(text, font, outline, offset, format);
        g.DrawString(text, font, foreground, rect, format);
    }

    private void DrawBadge(Graphics g)
    {
        int side = GamePanel.BadgeSize.Width;
        var ring = new Rectangle(6, 6, side - 12, side - 12);
        bool hot = panel.RegisterButton(ring, TogglePanel, true);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        for (int i = 4; i > 0; --i)
        {
            using var glow = new Pen(Ink(0xDCB06C, hot ? 25 : 13), i * 2);
            g.DrawEllipse(glow, ring);
        }
        using var shape = new GraphicsPath();
        shape.AddEllipse(ring);
        using var fill = new PathGradientBrush(shape) {
            CenterPoint = new PointF(24, 21), CenterColor = Ink(hot ? 0x3A2C48 : 0x2C2138),
            SurroundColors = new[] { Ink(0x0B080F) }
        };
        g.FillPath(fill, shape);
        using var outer = new Pen(Ink(hot ? 0xEEC077 : 0xAA8044), 3);
        using var inner = new Pen(Ink(0xF4D89E, 205));
        g.DrawEllipse(outer, ring);
        g.DrawEllipse(inner, Rectangle.Inflate(ring, -4, -4));
        using var mark = new Font("Microsoft YaHei", 22, FontStyle.Bold, GraphicsUnit.Pixel);
        Caption(g, "墨", new(0, 0, side, side), mark, hot ? 0xFFEBBD : Gold);
    }

    private void DrawPanel(Graphics g)
    {
        if (collapsed) { DrawBadge(g); return; }
        int w = GamePanel.PanelSize.Width, h = GamePanel.PanelSize.Height;
        using var regular = new Font("Microsoft YaHei", 13, FontStyle.Regular, GraphicsUnit.Pixel);
        using var small = new Font("Microsoft YaHei", 12, FontStyle.Regular, GraphicsUnit.Pixel);
        using var bold = new Font("Microsoft YaHei", 14, FontStyle.Bold, GraphicsUnit.Pixel);
        using var title = new Font("Microsoft YaHei", 16, FontStyle.Bold, GraphicsUnit.Pixel);
        void Box(Rectangle box, int top, int bottom, int edge)
        {
            using var bg = new LinearGradientBrush(box, Ink(top), Ink(bottom), LinearGradientMode.Vertical);
            using var border = new Pen(Ink(edge));
            g.FillRectangle(bg, box);
            g.DrawRectangle(border, box.X, box.Y, box.Width - 1, box.Height - 1);
        }
        void Line(int left, int right, int y, int color = Rule)
        {
            using var pen = new Pen(Ink(color));
            g.DrawLine(pen, left, y, right, y);
        }
        void Pill(Rectangle r, string text, Action click, bool enabled, bool selected = false, bool confirm = false)
        {
            bool hot = panel.RegisterButton(r, enabled ? click : null, false);
            int top = !enabled ? 0x1A1E26 : hot ? 0x4E8AE2 : 0x2C5CB0;
            int bottom = !enabled ? 0x12151B : hot ? 0x2A5AA8 : 0x1B3A7A;
            int edge = selected || confirm ? 0xF2C675 : enabled ? 0x8FB4E8 : 0x3A3A44;
            using var shape = new GraphicsPath();
            shape.AddArc(r.Left, r.Top, 6, 6, 180, 90);
            shape.AddArc(r.Right - 7, r.Top, 6, 6, 270, 90);
            shape.AddArc(r.Right - 7, r.Bottom - 7, 6, 6, 0, 90);
            shape.AddArc(r.Left, r.Bottom - 7, 6, 6, 90, 90);
            shape.CloseFigure();
            using var bg = new LinearGradientBrush(r, Ink(top), Ink(bottom), LinearGradientMode.Vertical);
            using var border = new Pen(Ink(edge), selected || confirm ? 2 : 1);
            g.FillPath(bg, shape);
            g.DrawPath(border, shape);
            Caption(g, text, r, bold, !enabled ? 0x858C9B : confirm || selected ? 0xFFE7AD : 0xF0F6FF);
        }
        void Grade(Rectangle r, string name, int index, bool enabled)
        {
            bool on = filters[name][index];
            bool hot = panel.RegisterButton(r, enabled ? () => ToggleGrade(name, index) : null, false);
            var tint = Ink(GradeColors[index]);
            var bright = Color.FromArgb(Math.Min(255, tint.R + 45), Math.Min(255, tint.G + 45), Math.Min(255, tint.B + 45));
            using var bg = new SolidBrush(Color.FromArgb(on ? 150 : hot ? 85 : 40, tint));
            using var border = new Pen(on || hot ? bright : Color.FromArgb(110, tint), on ? 2 : 1);
            g.FillRectangle(bg, r);
            g.DrawRectangle(border, r.X, r.Y, r.Width - 1, r.Height - 1);
            Caption(g, AssistPolicy.GradeNames[index], r, regular, enabled || on ? 0xF8F7F4 : 0xA6ABB8);
        }

        // The title, viewport and footer use the 90 client's blue frame palette.
        Box(new(0, 0, w, h), 0x171423, 0x14121E, 0x3A5A8A);
        Box(new(1, 1, w - 2, h - 2), 0x171423, 0x14121E, 0x1E1B2B);
        Box(new(2, 2, w - 4, 30), 0x0B1B3A, 0x12305E, 0x0B1B3A);
        Line(3, w - 4, 32, 0x5B8FD6);
        Caption(g, "墨客内辅", new(0, 1, w, 31), title, Gold);
        string status = expired ? "会话结束，请重新登录" : paused ? "已暂停" : busy ? "等待回执…"
            : !started ? "连接中…" : nextStatus != 0 ? "等待选角" : features.Count == 0 ? "等待角色状态" : "角色已连接";
        Caption(g, status, new(13, 2, 165, 30), small, expired || paused ? 0xF6B062 : 0xBACEEA, left: true);
        var close = new Rectangle(w - 77, 3, 72, 27);
        bool overClose = panel.RegisterButton(close, TogglePanel, true);
        if (overClose) Box(close, 0x24477D, 0x173664, 0x6E9BE0);
        Caption(g, "收起", new(close.X + 3, close.Y, 39, close.Height), regular, overClose ? 0xFFF1CC : Gold);
        using (var cross = new Pen(Ink(overClose ? 0xFFF4DA : 0xD2BE96), 2))
        {
            g.DrawLine(cross, w - 29, 11, w - 19, 21);
            g.DrawLine(cross, w - 19, 11, w - 29, 21);
        }

        Box(new(11, 41, w - 22, 203), 0x10141F, 0x14121E, Rule);
        using var accent = new SolidBrush(Ink(0xE2BE6E));
        void RowLabel(int y, string name, string key)
        {
            g.FillRectangle(accent, 20, y + 9, 3, 10);
            Caption(g, name, new(26, y, 36, 28), bold, TextMain);
            Caption(g, key, new(60, y, 63, 28), small, 0xB0C4E4);
        }
        RowLabel(51, "顺图", "Alt +");
        int col = 0;
        foreach (var (action, text) in new[] { ("left", "←"), ("up", "↑"), ("down", "↓"), ("right", "→") })
        {
            Pill(new(125 + col * 69, 51, 65, 28), text, () => InvokeAction(action), !busy && Allowed(action));
            col++;
        }
        Pill(new(403, 51, 96, 28), "SSS  Alt+4", () => InvokeAction("sss"), !busy && Allowed("sss"));
        Line(20, 499, 87);
        int rowY = 96;
        long now = Environment.TickCount64;
        foreach (var (name, label, key) in new[] { ("pick", "拾取", "Alt + `"), ("sell", "出售", "Alt + S"), ("disjoint", "分解", "Alt + D") })
        {
            RowLabel(rowY, label, key);
            bool enabled = !busy && !expired && features.Contains(name);
            for (int i = 0; i < AssistPolicy.GradeNames.Length; i++)
                Grade(new(125 + 46 * i, rowY, 42, 28), name, i, enabled);
            bool confirm = pending.Pending(name, now);
            string caption = name == "pick" ? label : confirm ? $"确认{label} {pending.SecondsLeft(now)}秒" : "预览" + label;
            Pill(new(403, rowY, 96, 28), caption, () => InvokeAction(name), !busy && Allowed(name), confirm: confirm);
            rowY += 35;
        }
        Line(20, 499, 202);
        bool canPick = !busy && Allowed("pick");
        void TogglePickup()
        {
            if (busy || !Allowed("pick")) return;
            autoPick = !autoPick;
            nextPick = Environment.TickCount64 + 1000;
            UpdateControls();
        }
        bool pickHot = panel.RegisterButton(new(19, 208, 103, 29), canPick ? TogglePickup : null, false);
        Box(new(21, 216, 15, 15), autoPick ? 0x2C5CB0 : 0x0E1420, autoPick ? 0x1B3A7A : 0x0E1420,
            pickHot ? 0xEED096 : canPick ? 0x8FB4E8 : 0x565A66);
        if (autoPick)
        {
            using var check = new Pen(Ink(0xF4F8FF), 2);
            g.DrawLines(check, new[] { new Point(24, 223), new Point(27, 226), new Point(33, 219) });
        }
        Caption(g, "自动拾取", new(41, 209, 78, 28), bold, canPick ? TextMain : Dim, left: true);
        Caption(g, "间隔", new(119, 209, 39, 28), regular, Dim);
        for (int i = 0; i < AssistPolicy.Intervals.Length; i++)
        {
            int index = i;
            Pill(new(161 + i * 60, 210, 56, 26), AssistPolicy.Intervals[i].ToString(),
                 () => { interval = index; UpdateControls(); }, canPick, interval == i);
        }
        Caption(g, "毫秒 · 空房降频", new(403, 209, 96, 28), small, Dim);

        Box(new(11, 250, w - 22, 45), 0x0D1422, 0x0C101A, previewLabel == null ? Rule : 0xD2AB62);
        Caption(g, result, new(20, 251, w - 40, 43), regular, previewLabel == null ? TextMain : Gold, left: true, wrap: true);
        Line(8, w - 9, 302, 0x3A5A8A);
        string hint = shortcuts.ConflictCount > 0 ? "部分快捷键已被占用，请点击按钮。" : "亮框为已选品级，出售和分解需确认。";
        Caption(g, hint, new(13, 307, 268, 37), small, Dim, left: true);
        Pill(new(289, 312, 94, 28), "刷新状态", () => _ = LoadFeatures(), !busy && !expired);
        Pill(new(391, 312, 113, 28), paused ? "恢复  Alt+P" : "暂停  Alt+P", () => InvokeAction("pause"), !expired);
    }
}
