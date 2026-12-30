using System.Runtime.InteropServices;

namespace Dnf90.Launcher;

// A layered WS_CHILD inside the DNF client area. It has no top-level owner,
// focus, input handler, or taskbar entry. All work stays in the launcher.
internal static class GameBannerSurface
{
    private const uint LocationChange = 0x800B, SkipOwnProcess = 2;
    private const uint Child = 0x40000000, NoActivate = 0x08000000, Transparent = 0x20,
        Layered = 0x80000, NoParentNotify = 4, ShowNoActivate = 0x50;
    private const uint Alpha = 2, Rgb = 0;
    private const int DurationMs = 5_000;
    private const int BackgroundAlpha = 128;

    private static bool GameArea(nint hwnd, int pid, out Rect area)
    {
        area = default;
        return hwnd != 0 && GetWindowThreadProcessId(hwnd, out uint actual) != 0 && actual == pid &&
            GetWindow(hwnd, 4 /* GW_OWNER */) == 0 && GetAncestor(hwnd, 2 /* GA_ROOT */) == hwnd &&
            IsWindowVisible(hwnd) && !IsIconic(hwnd) && GetClientRect(hwnd, out area) &&
            area.Right >= 480 && area.Bottom >= 320;
    }

    internal static nint ForegroundGame(int pid)
    {
        var hwnd = GetForegroundWindow();
        return GameArea(hwnd, pid, out _) ? hwnd : 0;
    }

    internal static void Show(nint game, int pid, string notice, CancellationToken stop)
    {
        nint layer = 0, hook = 0, dpi = 0;
        bool layout = true;
        WinEvent callback = (_, _, hwnd, obj, child, _, _) =>
        {
            if (hwnd == game && obj == 0 && child == 0) layout = true;
        };
        try
        {
            if (stop.IsCancellationRequested || !GameArea(game, pid, out _)) return;
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393))
                dpi = SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(game));
            // WINEVENT_OUTOFCONTEXT (0) dispatches to this thread's queue. The
            // hook covers window layout only and is restricted to the game's PID.
            hook = SetWinEventHook(LocationChange, LocationChange, 0, callback, (uint)pid, 0, SkipOwnProcess);
            long ends = 0;
            int width = 0, height = 0, previousX = -1, previousY = -1;
            while (!stop.IsCancellationRequested && (ends == 0 || Environment.TickCount64 < ends))
            {
                while (PeekMessageW(out var message, 0, 0, 0, 1))
                {
                    if (message.Id == 0x12) return; // WM_QUIT
                    DispatchMessageW(ref message);
                }
                if (GetWindowThreadProcessId(game, out var owner) == 0 || owner != pid) return;
                if (GameArea(game, pid, out var area) && (ends != 0 || GetForegroundWindow() == game))
                {
                    int w = Math.Clamp(Math.Min(area.Right * 3 / 4, area.Bottom * 23 / 20), 336, 1080) / 2;
                    int h = (w * 15 + 50) / 100;
                    int x = (area.Right - w) / 2, y = (area.Bottom - h) / 2;
                    if (layer == 0)
                    {
                        layer = CreateWindowExW(Layered | Transparent | NoActivate | NoParentNotify,
                            "STATIC", "", Child, x, y, w, h, game, 0, 0, 0);
                        if (layer == 0) return;
                    }
                    if (GetParent(layer) != game) return;
                    bool resized = width != w || height != h;
                    if (resized && !Paint(layer, w, h, notice)) return;
                    if (layout || resized || previousX != x || previousY != y)
                    {
                        if (!SetWindowPos(layer, 0, x, y, w, h, ShowNoActivate)) return;
                        width = w; height = h; previousX = x; previousY = y;
                        layout = false;
                        if (ends == 0) ends = Environment.TickCount64 + DurationMs;
                    }
                }
                MsgWaitForMultipleObjectsEx(0, 0, 80, 0x04FF /* QS_ALLINPUT */, 4 /* MWMO_INPUTAVAILABLE */);
            }
        }
        catch (Exception e) when (e is EntryPointNotFoundException or ExternalException or ArgumentException) { }
        finally
        {
            if (hook != 0) UnhookWinEvent(hook);
            if (layer != 0 && GetParent(layer) == game) DestroyWindow(layer);
            if (dpi != 0) SetThreadDpiAwarenessContext(dpi);
            GC.KeepAlive(callback);
        }
    }

    // Build one premultiplied BGRA bitmap per size. The game keeps its own
    // render loop and device. Transparent margins do not cover the game HUD.
    private static bool Paint(nint layer, int w, int h, string text)
    {
        var info = new BitmapHeader { Size = 40, Width = w, Height = -h, Planes = 1, Bits = 32 };
        var dc = CreateCompatibleDC(0);
        if (dc == 0) return false;
        nint bitmap = 0, previous = 0, font = 0, oldFont = 0;
        try
        {
            bitmap = CreateDIBSection(dc, ref info, Rgb, out var pixels, 0, 0);
            if (bitmap == 0 || pixels == 0) return false;
            previous = SelectObject(dc, bitmap);
            if (previous == 0) return false;
            int[] image = new int[w * h];
            int border = Math.Max(1, h / 54), inset = Math.Max(3, h / 14);
            int tip = h / 3, centre = h / 2;
            for (int y = 0; y < h; y++)
            {
                int edge = Math.Min(y, h - 1 - y);
                int cut = Math.Max(0, tip - edge);
                int shade = 11 + edge * 15 / centre;
                for (int x = cut; x < w - cut; x++)
                {
                    int side = Math.Min(x, w - 1 - x);
                    int depth = Math.Min(edge, side - cut);
                    int color = (shade << 16) | ((shade + 5) << 8) | (shade + 17);
                    if (depth < border) color = 0x281A13;
                    else if (depth < 2 * border) color = y < centre ? 0xF4D18B : 0xB77D38;
                    else if (depth >= inset && depth < inset + border) color = 0x74522F;
                    int diamond = Math.Abs(side - h * 2 / 5) + Math.Abs(y - centre);
                    if (diamond <= h / 10) color = diamond < h / 17 ? 0xFFE7A4 : 0xB87A30;
                    image[y * w + x] = color;
                }
            }
            // GDI writes color but does not preserve per-pixel alpha. Draw the
            // glyphs as a separate grayscale mask before combining the layers.
            int[] mask = new int[image.Length];
            Marshal.Copy(mask, 0, pixels, mask.Length);
            int size = h / 3;
            const uint flags = 0x01 | 0x04 | 0x20 | 0x800; // center, vcenter, single line, noprefix
            SetBkMode(dc, 1);
            while (size >= 6)
            {
                font = CreateFontW(-size, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 4, 0, "Microsoft YaHei UI");
                if (font == 0) return false;
                oldFont = SelectObject(dc, font);
                if (oldFont == 0) return false;
                Rect measure = default;
                if (DrawTextW(dc, text, text.Length, ref measure, flags | 0x400) == 0) return false;
                if (measure.Right <= w - h * 5 / 4 && measure.Bottom <= h * 3 / 4) break;
                SelectObject(dc, oldFont); DeleteObject(font); oldFont = font = 0;
                size--;
            }
            if (font == 0) return false;
            Rect box = new() { Right = w, Bottom = h };
            SetTextColor(dc, 0xFFFFFF);
            if (DrawTextW(dc, text, text.Length, ref box, flags) == 0) return false;
            GdiFlush();
            Marshal.Copy(pixels, mask, 0, mask.Length);
            for (int y = 0; y < h; y++)
            {
                int cut = Math.Max(0, tip - Math.Min(y, h - 1 - y));
                for (int x = cut; x < w - cut; x++)
                {
                    int i = y * w + x;
                    int shadow = y >= 2 * border ? mask[i - 2 * border * w] & 255 : 0;
                    image[i] = ComposePixel(image[i], mask[i] & 255, shadow);
                }
            }
            Marshal.Copy(image, 0, pixels, image.Length);
            Point origin = default, bounds = new() { X = w, Y = h };
            Blend blend = new() { Opacity = 255, Format = 1 };
            return UpdateLayeredWindow(layer, 0, 0, ref bounds, dc, ref origin, 0, ref blend, Alpha);
        }
        finally
        {
            if (oldFont != 0) SelectObject(dc, oldFont);
            if (font != 0) DeleteObject(font);
            if (previous != 0) SelectObject(dc, previous);
            if (bitmap != 0) DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }

    // Premultiplied BGRA. Only the plate is half transparent. The gold lettering
    // and its shadow retain independent antialiased coverage.
    internal static int ComposePixel(int plate, int ink, int shadow)
    {
        int unpainted = 255 - ink;
        int visiblePlate = (unpainted * (255 - shadow) + 127) / 255;
        int weight = (visiblePlate * BackgroundAlpha + 127) / 255;
        int alpha = 255 - visiblePlate + weight;
        int r = (((plate >> 16) & 255) * weight + 255 * ink + 127) / 255;
        int g = (((plate >> 8) & 255) * weight + 231 * ink + 127) / 255;
        int b = ((plate & 255) * weight + 172 * ink + 127) / 255;
        return (alpha << 24) | (r << 16) | (g << 8) | b;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Blend { public byte Op, Flags, Opacity, Format; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint Used, Important;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public Point Location;
        public uint Private;
    }
    private delegate void WinEvent(nint hook, uint code, nint hwnd, int obj, int child, uint thread, uint ms);
    private const string User = "user32.dll", Gdi = "gdi32.dll";
    [DllImport(User)] private static extern nint SetWinEventHook(uint first, uint last, nint module, WinEvent callback, uint pid, uint thread, uint flags);
    [DllImport(User)] private static extern bool UnhookWinEvent(nint hook);
    [DllImport(User)] private static extern bool PeekMessageW(out Message msg, nint hwnd, uint first, uint last, uint remove);
    [DllImport(User)] private static extern nint DispatchMessageW(ref Message msg);
    [DllImport(User)] private static extern uint MsgWaitForMultipleObjectsEx(uint count, nint handles, uint timeout, uint mask, uint flags);
    [DllImport(User)] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport(User)] private static extern nint GetWindowDpiAwarenessContext(nint hwnd);
    [DllImport(User)] private static extern nint GetForegroundWindow();
    [DllImport(User)] private static extern nint GetWindow(nint hwnd, uint cmd);
    [DllImport(User)] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport(User)] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint id);
    [DllImport(User)] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport(User)] private static extern bool IsIconic(nint hwnd);
    [DllImport(User)] private static extern nint GetParent(nint hwnd);
    [DllImport(User)] private static extern bool GetClientRect(nint hwnd, out Rect rect);
    [DllImport(User, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateWindowExW(uint extended, string type, string caption, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport(User)] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport(User)] private static extern bool DestroyWindow(nint hwnd);
    [DllImport(User)] private static extern bool UpdateLayeredWindow(nint hwnd, nint target, nint position, ref Point size, nint source, ref Point origin, uint key, ref Blend blend, uint flags);
    [DllImport(User, CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int DrawTextW(nint dc, string text, int count, ref Rect box, uint flags);
    [DllImport(Gdi)] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport(Gdi)] private static extern nint CreateDIBSection(nint dc, ref BitmapHeader info, uint usage, out nint bits, nint section, uint offset);
    [DllImport(Gdi)] private static extern nint SelectObject(nint dc, nint item);
    [DllImport(Gdi)] private static extern bool DeleteObject(nint item);
    [DllImport(Gdi)] private static extern bool DeleteDC(nint dc);
    [DllImport(Gdi)] private static extern bool GdiFlush();
    [DllImport(Gdi)] private static extern int SetBkMode(nint dc, int mode);
    [DllImport(Gdi)] private static extern uint SetTextColor(nint dc, uint color);
    [DllImport(Gdi, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateFontW(int height, int width, int angle, int orientation, int weight, uint italic, uint underline, uint strike, uint charset, uint output, uint clip, uint quality, uint family, string face);
}
