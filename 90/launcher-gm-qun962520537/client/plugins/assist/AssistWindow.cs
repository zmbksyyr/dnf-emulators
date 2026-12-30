using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ink90.Assist;

// The lifetime belongs to the game process, not to any one of its HWNDs.
internal sealed partial class AssistWindow : ApplicationContext
{
    private readonly AssistApi api;
    private readonly Process game;
    private readonly GamePanel panel;
    private readonly Action<byte> signal;
    private readonly CancellationTokenSource closing = new();
    private readonly System.Windows.Forms.Timer tick = new() { Interval = 80 };
    private readonly Shortcuts shortcuts = new();
    private readonly ItemConfirmation pending = new();
    private readonly HashSet<string> features = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool[]> filters = new()
    {
        ["pick"] = new bool[AssistPolicy.GradeNames.Length],
        ["sell"] = new bool[AssistPolicy.GradeNames.Length],
        ["disjoint"] = new bool[AssistPolicy.GradeNames.Length]
    };
    private string result = "正在读取可用功能…";
    private bool collapsed = true;
    private bool started, autoPick, busy, paused, expired, inTick, disposed;
    private int panelRevision;
    private int interval = 1, lastSeconds;
    private long nextPick, lastKey, lastPick = -800, nextStatus;
    private string? previewLabel;
    internal int ExitCode { get; private set; }

    internal AssistWindow(AssistApi api, Process game, Action<byte> signal)
    {
        this.api = api;
        this.game = game;
        this.signal = signal;
        panel = new GamePanel(OnHotkey);
        tick.Tick += (_, _) => TickSession();
        tick.Start();
    }

    private int[] Grades(string action) => filters[action].Select((on, i) => on ? i : -1).Where(i => i >= 0).ToArray();

    private bool Allowed(string action)
    {
        if (expired) return false;
        if (action == "pause") return true;
        if (paused) return false;
        if (action is "up" or "down" or "left" or "right") return features.Contains("tp");
        return features.Contains(action) && (!filters.TryGetValue(action, out var boxes) || boxes.Any(on => on));
    }
    private void ClearPreview()
    {
        pending.Clear();
        if (previewLabel != null) result = "预览已失效，请重新预览。";
        previewLabel = null;
    }
    private void UpdateControls()
    {
        if (previewLabel != null && !pending.Pending(previewLabel, Environment.TickCount64)) ClearPreview();
        if (!features.Contains("pick") || !filters["pick"].Any(on => on)) autoPick = false;
        panel.InvalidatePanel();
    }

    private void ToggleGrade(string action, int index)
    {
        if (busy || expired || !features.Contains(action)) return;
        filters[action][index] = !filters[action][index];
        ClearPreview();
        UpdateControls();
    }

    private void TogglePanel()
    {
        collapsed = !collapsed;
        panelRevision++;
        if (collapsed) ClearPreview();
        UpdateControls();
    }

    private void Detach()
    {
        shortcuts.Update(panel.Handle, false, Allowed);
        panel.Detach();
    }

    private void End(int code)
    {
        tick.Stop();
        ExitCode = code;
        ExitThread();
    }

    private void TickSession()
    {
        if (disposed || inTick) return;
        inTick = true;
        try
        {
            if (game.HasExited) { End(started ? 0 : 3); return; }
            nint parent = panel.FindOwner(game);
            if (parent == 0)
            {
                // Splash, minimization and a device reset can all leave no usable
                // game client area. Keep this session without any desktop UI.
                Detach();
                tick.Interval = 200;
                return;
            }
            tick.Interval = 80;
            if (!panel.AttachedTo(parent)) Detach();
            long now = Environment.TickCount64;
            if (previewLabel != null && (!pending.Pending(previewLabel, now) || pending.SecondsLeft(now) != lastSeconds))
            {
                lastSeconds = pending.SecondsLeft(now);
                UpdateControls();
            }
            if (!panel.Present(parent, game.Id, collapsed, DrawPanel))
            {
                Detach();
                if (!game.HasExited && panel.FindOwner(game) == parent) End(8);
                return;
            }
            if (!started)
            {
                started = true;
                signal(1); // report only after a visible, correctly parented frame
                _ = LoadFeatures();
            }
            if (!busy && !expired && !paused && nextStatus != 0 && now >= nextStatus)
            {
                nextStatus = 0;
                _ = LoadFeatures();
            }
            bool active = Shortcuts.GameInFront(game.Id);
            int previousConflicts = shortcuts.ConflictCount;
            shortcuts.Update(panel.Handle, active, Allowed);
            if (shortcuts.ConflictCount != previousConflicts) panel.InvalidatePanel();
            if (active && autoPick && Allowed("pick") && !busy && previewLabel == null && now >= nextPick)
                InvokeAction("pick", true);
        }
        catch (Exception e) when (e is ExternalException or InvalidOperationException or ArgumentException)
        {
            End(e is Win32Exception native && native.NativeErrorCode != 0 ? native.HResult : 8);
        }
        finally { inTick = false; }
    }

    private void CheckSession(AssistReply reply)
    {
        if (!reply.Expired) return;
        expired = true;
        features.Clear();
        autoPick = false;
        ClearPreview();
    }
    private async Task LoadFeatures()
    {
        if (busy || expired) return;
        busy = true;
        ClearPreview();
        UpdateControls();
        var reply = await api.SendAsync(AssistRequest.Status(), closing.Token);
        if (closing.IsCancellationRequested) return;
        busy = false;
        features.Clear();
        CheckSession(reply);
        // The game window can appear before the player selects a character.
        nextStatus = !expired && reply.Err is ("offline" or "busy" or "notready" or "not_ready") ? Environment.TickCount64 + 3000 : 0;
        if (reply.Succeeded && reply.Features != null) features.UnionWith(reply.Features.Intersect(AssistPolicy.Actions));
        result = nextStatus != 0 ? "正在等待选角，进入角色后自动连接。" : !reply.Succeeded ? reply.Message : features.Count == 0 ? "未收到角色功能列表，请刷新状态。" :
            "勾选要处理的品级。出售和分解须先预览，再于 8 秒内确认。";
        UpdateControls();
    }
    private async void InvokeAction(string action, bool automatic = false)
    {
        if (!Allowed(action)) return;
        if (action == "pause") { paused = !paused; ClearPreview(); UpdateControls(); return; }
        if (busy) return;
        if (action == "pick")
        {
            if (Environment.TickCount64 - lastPick < 800) return;
            lastPick = Environment.TickCount64;
        }
        // An explicit preview shortcut may open the panel. A late response
        // must never reopen it or arm a confirmation after it was closed.
        if (collapsed && action is ("sell" or "disjoint")) TogglePanel();
        int revision = panelRevision;
        busy = true;
        var request = action switch
        {
            "sss" => AssistRequest.Score(),
            "pick" => AssistRequest.Items(action, Grades(action)),
            "sell" or "disjoint" => pending.Next(action, Grades(action), Environment.TickCount64),
            _ => AssistRequest.Move(action)
        };
        ClearPreview();
        UpdateControls();
        var reply = await api.SendAsync(request, closing.Token);
        if (closing.IsCancellationRequested) return;
        bool stale = request.Phase == "commit" && reply.Err == "stale";
        if (stale && !paused && !collapsed && revision == panelRevision)
        {
            // Re-preview once after a changed bag. Never replay a commit.
            request = AssistRequest.Items(action, Grades(action));
            reply = await api.SendAsync(request, closing.Token);
            if (closing.IsCancellationRequested) return;
        }
        busy = false;
        CheckSession(reply);
        if (reply.Err == "disabled") features.Remove(action is "left" or "up" or "right" or "down" ? "tp" : action);
        if (action == "pick")
        {
            int delay = AssistPolicy.DelayAfterPick(reply, AssistPolicy.Intervals[interval]);
            if (delay < 0) autoPick = false;
            nextPick = Environment.TickCount64 + Math.Max(delay, 800);
        }
        if (request.Phase == "preview" && (collapsed || revision != panelRevision))
        {
            ClearPreview();
            result = "预览已取消，请重新预览。";
        }
        else if (!paused && pending.Save(request, reply, Environment.TickCount64))
        {
            previewLabel = action;
            string summary = action == "sell" ? $"出售 {reply.Count} 件，预计获得 {reply.Gold:N0} 金币" : $"分解 {reply.Count} 件";
            var grades = string.Join("、", Grades(action).Select(i => reply.ByRarity?.TryGetValue(i.ToString(), out int count) == true
                ? $"{AssistPolicy.GradeNames[i]}×{count}" : AssistPolicy.GradeNames[i]));
            result = (stale ? "背包已变化。" : "") + $"{summary}（{grades}）。请在 8 秒内再次确认。";
        }
        else if (!automatic || !reply.Succeeded || reply.Picked > 0) result = reply.Message;
        UpdateControls();
    }
    private void OnHotkey(int id)
    {
        if (disposed || !Shortcuts.GameInFront(game.Id) || shortcuts.Registered(id) is not { } action) return;
        long now = Environment.TickCount64;
        if (now - lastKey < 250) return;
        lastKey = now;
        InvokeAction(action);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            tick.Dispose();
            closing.Cancel();
            shortcuts.Update(panel.Handle, false, Allowed);
            panel.Dispose();
            closing.Dispose();
        }
        base.Dispose(disposing);
    }
}
