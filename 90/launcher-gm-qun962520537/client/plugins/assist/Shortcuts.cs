using System.Runtime.InteropServices;

namespace Ink90.Assist;

// Register only visible, documented Alt shortcuts while the selected game
// owns the foreground window. No keyboard hooks or synthesized keystrokes.
internal sealed class Shortcuts
{
    public const int HotkeyMessage = 0x0312;
    private const uint AltNoRepeat = 0x4001;
    private static readonly (Keys Key, string Action)[] Bindings =
    [
        (Keys.Up, "up"), (Keys.Down, "down"), (Keys.Left, "left"), (Keys.Right, "right"),
        (Keys.D4, "sss"), (Keys.Oemtilde, "pick"), (Keys.S, "sell"), (Keys.D, "disjoint"), (Keys.P, "pause")
    ];
    private readonly HashSet<int> active = [];
    private readonly HashSet<int> unavailable = [];
    public int ConflictCount => unavailable.Count;
    public static bool GameInFront(int? pid)
    {
        if (pid == null) return false;
        var foreground = GetForegroundWindow();
        return foreground != IntPtr.Zero && GetWindowThreadProcessId(foreground, out uint id) != 0 && id == pid;
    }
    public static string? Local(Keys key)
    {
        if ((key & Keys.Modifiers) != Keys.Alt) return null;
        foreach (var binding in Bindings)
            if (binding.Key == (key & Keys.KeyCode)) return binding.Action;
        return null;
    }
    public string? Registered(int id) => active.Contains(id) ? Bindings[id - 1].Action : null;
    public void Update(IntPtr window, bool inFront, Func<string, bool> allowed)
    {
        for (int id = 1; id <= Bindings.Length; id++)
        {
            var binding = Bindings[id - 1];
            if (!inFront || !allowed(binding.Action))
            {
                if (active.Remove(id)) UnregisterHotKey(window, id);
                unavailable.Remove(id);
            }
            else if (!active.Contains(id) && !unavailable.Contains(id))
            {
                if (RegisterHotKey(window, id, AltNoRepeat, (uint)binding.Key)) active.Add(id);
                else unavailable.Add(id);
            }
        }
    }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint id);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
}
