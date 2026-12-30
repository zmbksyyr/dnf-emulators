using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ServerS5A3;

namespace Dnf90.Launcher;

// One watcher per launch, after the signed game and its authenticated grant have
// been paired by LauncherEngine. This is independent of the assistant window.
internal static class TownBanner
{
    public static async Task WatchAsync(Process game, PlayerProfile profile, string ticket, CancellationToken stop)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            // Keep the read away from the assistant's first status call and the
            // server's 100 ms per-ticket rate limit. Never submit a game action.
            await Task.Delay(9500, stop).ConfigureAwait(false);
            if (!await AwaitTownAsync(game, profile, ticket, stop).ConfigureAwait(false)) return;
            var text = PlayerApi.OpenSourceNotice;
            while (!stop.IsCancellationRequested && !LauncherEngine.HasProcessExited(game))
            {
                int pid = game.Id;
                var hwnd = GameBannerSurface.ForegroundGame(pid);
                if (hwnd != 0)
                {
                    // WinEvent callbacks and child window messages stay on this
                    // thread. No WinForms desktop runtime or auxiliary DLL needed.
                    var painter = new Thread(() => GameBannerSurface.Show(hwnd, pid, text, stop))
                        { IsBackground = true, Name = "Mo90.TownBanner" };
                    painter.Start();
                    return;
                }
                await Task.Delay(180, stop).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or InvalidOperationException or
                 System.ComponentModel.Win32Exception or IOException or JsonException or HttpRequestException) { }
    }

    private static async Task<bool> AwaitTownAsync(Process game, PlayerProfile profile, string ticket, CancellationToken stop)
    {
        using var api = new PlayerApi(profile);
        api.Http.Timeout = TimeSpan.FromSeconds(5);
        api.Http.MaxResponseContentBufferSize = 32 * 1024;
        bool priorSelection = false;
        while (!stop.IsCancellationRequested && !LauncherEngine.HasProcessExited(game))
        {
            bool selected = false;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/assist");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ticket);
                request.Content = new StringContent("{\"action\":\"status\"}", Encoding.UTF8, "application/json");
                using var response = await api.Http.SendAsync(request, stop).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                    return false;
                if (response.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(stop).ConfigureAwait(false));
                    var data = doc.RootElement;
                    selected = data.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True &&
                        data.TryGetProperty("features", out var features) && features.ValueKind == JsonValueKind.Array;
                    if (selected && data.TryGetProperty("townReady", out var town))
                    {
                        if (town.ValueKind == JsonValueKind.True) return true;
                        priorSelection = false;
                    }
                    else
                    {
                        // Older v2 game servers only return status after selecting
                        // a character. Require two successive bound snapshots.
                        if (selected && priorSelection) return true;
                        priorSelection = selected;
                    }
                }
                else priorSelection = false;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
            {
                priorSelection = false;
            }
            await Task.Delay(selected ? 1400 : 3000, stop).ConfigureAwait(false);
        }
        return false;
    }
}
