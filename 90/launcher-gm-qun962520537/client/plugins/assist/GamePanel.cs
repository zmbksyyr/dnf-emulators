using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Ink90.Assist;

// Only the helper owns this HWND. It is born as a child of the authenticated
// game's client area and is never shown as a top-level or desktop window.
internal sealed class GamePanel(Action<int> hotkey) : NativeWindow, IDisposable
{
    internal static readonly Size BadgeSize = new(58, 58);
    internal static readonly Size PanelSize = new(520, 350);
    private const int Child = 0x40000000, Layered = 0x80000, NoActivate = 0x08000000, NoParentNotify = 4;
    private const int ToolWindow = 0x80, ExStyleIndex = -20;
    private const uint ShowNoActivate = 0x50;
    private readonly List<(Rectangle Area, Action? Activate)> buttons = [];
    private nint owner;
    private Rectangle bounds;
    private Size design;
    private int hover = -1, pressed = -1;
    private bool tracking, dirty = true, toggleArmed;
    private int toggleIndex = -1;
    private long nextToggle;

    public void InvalidatePanel() => dirty = true;
    public bool RegisterButton(Rectangle area, Action? activate, bool toggle)
    {
        if (toggle) toggleIndex = buttons.Count;
        buttons.Add((area, activate));
        return activate != null && hover == buttons.Count - 1;
    }

    private static bool Usable(nint window, int pid) => window != 0 &&
        GetWindowThreadProcessId(window, out uint actual) != 0 && actual == pid &&
        GetWindow(window, 4 /* GW_OWNER */) == 0 && GetAncestor(window, 2 /* GA_ROOT */) == window &&
        (GetWindowLongW(window, ExStyleIndex) & ToolWindow) == 0 &&
        IsWindowVisible(window) && !IsIconic(window) && GetClientRect(window, out var area) &&
        area.Right >= 480 && area.Bottom >= 320;

    public nint FindOwner(Process game)
    {
        int pid = game.Id;
        var front = GetForegroundWindow();
        if (Usable(front, pid)) return front;
        if (Usable(owner, pid)) return owner;
        game.Refresh();
        var main = game.MainWindowHandle;
        return Usable(main, pid) ? main : 0;
    }

    public bool AttachedTo(nint game) => game != 0 && owner == game && Handle != 0 && GetParent(Handle) == game;

    public bool Present(nint game, int pid, bool collapsed, Action<Graphics> draw)
    {
        nint previous = 0;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393))
            previous = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(game));
        try
        {
            if (!Usable(game, pid) || !GetClientRect(game, out var area)) return false;
            var layout = collapsed ? BadgeSize : PanelSize;
            int margin = Math.Clamp(area.Right / 72, 8, 20);
            float scale = Math.Clamp(area.Bottom / 900f, 0.75f, 1.35f);
            scale = Math.Min(scale, Math.Min((area.Right - 2 * margin) / (float)layout.Width,
                                            (area.Bottom - 2 * margin) / (float)layout.Height));
            int w = (int)Math.Round(layout.Width * scale), h = (int)Math.Round(layout.Height * scale);
            var next = new Rectangle(area.Right - w - margin, margin, w, h);
            if (Handle == 0)
            {
                owner = game;
                CreateHandle(new CreateParams {
                    Caption = "墨客内辅", Parent = game, Style = Child,
                    ExStyle = Layered | NoActivate | NoParentNotify,
                    X = next.X, Y = next.Y, Width = w, Height = h
                });
            }
            if (!AttachedTo(game)) return false;
            bool reposition = bounds != next || design != layout;
            if (reposition) ResetPointer();
            if (dirty || reposition)
            {
                buttons.Clear();
                toggleIndex = -1;
                using var frame = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(frame))
                {
                    g.Clear(collapsed ? Color.Transparent : Color.FromArgb(6, 9, 16));
                    g.TextRenderingHint = TextRenderingHint.SingleBitPerPixelGridFit;
                    g.ScaleTransform(w / (float)layout.Width, h / (float)layout.Height);
                    draw(g);
                }
                if (!PaintFrame(frame)) return false;
                dirty = false;
            }
            if (reposition && !SetWindowPos(Handle, 0, next.X, next.Y, w, h, ShowNoActivate)) return false;
            design = layout;
            bounds = next;
            if (!AttachedTo(game) || !IsWindowVisible(Handle)) return false;
            FollowToggle();
            return true;
        }
        finally { if (previous != 0) SetThreadDpiAwarenessContext(previous); }
    }

    private bool PaintFrame(Bitmap frame)
    {
        nint dc = CreateCompatibleDC(0);
        if (dc == 0) throw new Win32Exception();
        nint bitmap = 0, old = 0;
        try
        {
            bitmap = frame.GetHbitmap(Color.FromArgb(0));
            old = SelectObject(dc, bitmap);
            if (old == 0 || old == -1) throw new Win32Exception();
            var origin = Point.Empty;
            var size = frame.Size;
            var blend = new Blend { Opacity = 255, Format = 1 };
            return UpdateLayeredWindow(Handle, 0, 0, ref size, dc, ref origin, 0, ref blend, 2);
        }
        finally
        {
            if (old != 0 && old != -1) SelectObject(dc, old);
            if (bitmap != 0) DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }

    private int Hit(nint coordinates)
    {
        if (bounds.IsEmpty) return -1;
        int x = (short)coordinates * design.Width / bounds.Width;
        int y = (short)(coordinates >> 16) * design.Height / bounds.Height;
        return buttons.FindIndex(button => button.Activate != null && button.Area.Contains(x, y));
    }

    // Only the title button uses press-to-toggle. A game can keep mouse
    // capture, so the release may be routed to the game instead of this HWND.
    private void ActivateToggle()
    {
        pressed = -1;
        toggleArmed = false;
        long now = Environment.TickCount64;
        if (toggleIndex < 0 || now < nextToggle || !AttachedTo(owner) || GetForegroundWindow() != owner) return;
        nextToggle = now + 250;
        buttons[toggleIndex].Activate?.Invoke();
    }

    // When the game owns mouse capture, only check the primary mouse button
    // over our own toggle. Never synthesize input or trigger an item action.
    private void FollowToggle()
    {
        if (toggleIndex < 0 || GetForegroundWindow() != owner || !GetCursorPos(out var pt) ||
            !ScreenToClient(Handle, ref pt) || pt.X < 0 || pt.Y < 0 ||
            pt.X >= bounds.Width || pt.Y >= bounds.Height ||
            !buttons[toggleIndex].Area.Contains(pt.X * design.Width / bounds.Width, pt.Y * design.Height / bounds.Height))
        {
            toggleArmed = false;
            return;
        }
        int primary = SystemInformation.MouseButtonsSwapped ? 2 : 1;
        if (GetAsyncKeyState(primary) >= 0) toggleArmed = true;
        else if (toggleArmed) ActivateToggle();
    }

    private void ResetPointer()
    {
        toggleArmed = false;
        hover = pressed = -1;
        tracking = false;
        dirty = true;
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case 0x0084: // WM_NCHITTEST: this child handles its own client area.
                m.Result = 1;
                return;
            case 0x0021: // WM_MOUSEACTIVATE: leave keyboard focus in the game.
                m.Result = 3;
                return;
            case 0x0200: // WM_MOUSEMOVE, delivered only inside this child.
                if (!tracking)
                {
                    var track = new MouseTrack { Size = (uint)Marshal.SizeOf<MouseTrack>(), Flags = 2, Window = Handle };
                    tracking = TrackMouseEvent(ref track);
                }
                int index = Hit(m.LParam);
                if (index != hover) { hover = index; dirty = true; }
                return;
            case 0x02A3: // WM_MOUSELEAVE
            case 0x001F: // WM_CANCELMODE
                ResetPointer();
                return;
            case 0x0201: // WM_LBUTTONDOWN
                pressed = Hit(m.LParam);
                if (pressed >= 0 && pressed == toggleIndex) ActivateToggle();
                return;
            case 0x0202: // WM_LBUTTONUP
                int down = pressed;
                pressed = -1;
                if (down >= 0 && down != toggleIndex && down == Hit(m.LParam) && GetForegroundWindow() == owner)
                    buttons[down].Activate?.Invoke();
                return;
            case Shortcuts.HotkeyMessage:
                hotkey((int)m.WParam);
                return;
        }
        base.WndProc(ref m);
    }

    public void Detach()
    {
        if (Handle != 0) DestroyHandle();
        owner = 0;
        bounds = Rectangle.Empty;
        toggleIndex = -1;
        buttons.Clear();
        ResetPointer();
    }

    public void Dispose() => Detach();

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Blend { public byte Op, Flags, Opacity, Format; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseTrack { public uint Size, Flags; public nint Window; public uint Time; }
    private const string User = "user32.dll", Gdi = "gdi32.dll";
    [DllImport(User)] private static extern bool GetCursorPos(out Point point);
    [DllImport(User)] private static extern bool ScreenToClient(nint hwnd, ref Point point);
    [DllImport(User)] private static extern short GetAsyncKeyState(int virtualKey);
    [DllImport(User)] private static extern nint GetForegroundWindow();
    [DllImport(User)] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport(User)] private static extern nint GetWindow(nint hwnd, uint cmd);
    [DllImport(User)] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport(User)] private static extern nint GetParent(nint hwnd);
    [DllImport(User, ExactSpelling = true)] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport(User)] private static extern bool GetClientRect(nint hwnd, out Rect area);
    [DllImport(User)] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport(User)] private static extern bool IsIconic(nint hwnd);
    [DllImport(User)] private static extern nint GetWindowDpiAwarenessContext(nint hwnd);
    [DllImport(User)] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport(User)] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport(User)] private static extern bool TrackMouseEvent(ref MouseTrack track);
    [DllImport(User)] private static extern bool UpdateLayeredWindow(nint hwnd, nint target, nint position, ref Size size, nint source, ref Point origin, uint key, ref Blend blend, uint flags);
    [DllImport(Gdi, SetLastError = true)] private static extern nint CreateCompatibleDC(nint source);
    [DllImport(Gdi, SetLastError = true)] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport(Gdi)] private static extern bool DeleteObject(nint obj);
    [DllImport(Gdi)] private static extern bool DeleteDC(nint dc);
}
