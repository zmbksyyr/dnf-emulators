namespace Dnf115;

internal sealed partial class ConsoleWindow
{
    UpdateRelease? _available;
    readonly ConsoleUpdate? _feed = ConsoleUpdate.Open();
    string _updateNote = "更新控制台、登录器模板和整套服务端，保留存档与设置";
    bool _checking, _updatePrompted;

    float UpdateButton(float right, float y) => ButtonLeft(
        _checking ? "检查中…" : _available == null ? "检查更新" : "更新到 " + AppInfo.DisplayVersion(_available.Version), right, y, 44,
        _checking ? null : () => CheckUpdates(automatic: false), _available == null ? Look.Plain : Look.Main);

    // 启动最多询问一次，不打断开服或登录。手动更新时重新查清单，避免安装已撤下的版本。
    async void CheckUpdates(bool automatic)
    {
        if (_checking || _closing || IsDisposed || DialogOpen) return;
        if (automatic && (_updatePrompted || !S.CheckUpdatesOnStart)) return;
        if (_busy || _job != null)
        {
            if (!automatic) Tell("暂时无法更新", "控制台正在处理其他操作，请完成后再检查更新。");
            return;
        }
        bool accepted = false;
        _checking = true;
        _updateNote = "正在检查新版本…";
        Rebuild();
        try
        {
            var feed = _feed ?? throw new Trouble("无法检查更新", "此版本未配置更新源。");
            var release = await feed.CheckAsync(CancellationToken.None);
            if (IsDisposed || _closing) return;
            _available = feed.IsNew(release) ? release : null;
            _updateNote = _available == null ? $"当前已是最新版本 {AppInfo.DisplayVersion(ZipUpdate.CurrentText)}" :
                $"发现新版本 {AppInfo.DisplayVersion(release.Version)}，确认后下载并安装";
            if (DialogOpen || _job != null || _busy) return;
            if (_available == null)
            {
                if (!automatic) Tell("自动更新", _updateNote);
                return;
            }
            if (automatic && (!S.CheckUpdatesOnStart || _updatePrompted || _searching ||
                _status.ServerPid != null || _status.Starting || _status.Game || WindowState == FormWindowState.Minimized))
                return;
            EnsureStopped();
            _updatePrompted = true;
            if (!await Ask($"更新到 {AppInfo.DisplayVersion(release.Version)}？",
                $"当前版本 {AppInfo.DisplayVersion(ZipUpdate.CurrentText)}，下载约 {release.Size / 1048576.0:F1} MiB。\n" +
                "自动安装签名包中的程序文件，保留存档和设置。安装后自动重启控制台。\n" +
                "首次开服如需升级旧存档，会先自动备份。已发出的登录器不变。", "下载并更新")) return;
            accepted = true;
            EnsureStopped();
            await Install(feed, release);
        }
        catch (Exception e)
        {
            var failure = e as Trouble;
            _updateNote = e switch
            {
                Trouble t => t.Sub,
                System.Security.Cryptography.CryptographicException or InvalidDataException or System.Text.Json.JsonException
                    => "更新清单或程序包校验失败，已取消更新",
                _ => "更新失败，请检查网络、磁盘空间或稍后重试"
            };
            if (failure == null) _available = null;
            if (automatic && !accepted || IsDisposed || _closing || DialogOpen)
                _core.Emit("自动更新：" + _updateNote, LogKind.Muted);
            else Tell(failure?.Sub ?? "自动更新", failure?.Message ?? _updateNote);
        }
        finally
        {
            _checking = false;
            if (!IsDisposed && !_closing) Rebuild();
        }
    }

    void EnsureStopped()
    {
        using var server = _core.ServerProcess();
        if (server != null || _job != null)
            throw new Trouble("请先停止服务器", "更新不会强制停服。请先停止本目录的服务器，再点更新。");
        if (!string.Equals(AppInfo.ExecutablePath, Path.Combine(_core.P.Root, "DNF115控制台.exe"), StringComparison.OrdinalIgnoreCase))
            throw new Trouble("请使用原文件名", "请从成品目录运行 DNF115控制台.exe，再进行更新。");
    }

    async Task Install(ConsoleUpdate feed, UpdateRelease release)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        _busy = true;
        _escape = false;
        int percent = 0;
        ShowDialogBody(() =>
        {
            var at = DialogFrame(560, 238, "自动更新");
            Label(percent < 100 ? $"正在下载 {AppInfo.DisplayVersion(release.Version)}　{percent}%" : "正在校验更新包…", at.X, at.Y, 480, 28, 16);
            Actions(at.X + 488, at.Y + 44, ("取消", stop.Cancel));
        });
        var progress = new Progress<int>(n =>
        {
            if (!_busy || IsDisposed || _closing) return;
            percent = n;
            Rebuild();
        });
        try
        {
            await Task.Run(() => feed.InstallAsync(release, _core.P, EnsureStopped, progress, stop.Token));
            Program.RestartAfterUpdate = true;
            _closing = true;
            Close();
        }
        catch (OperationCanceledException)
        {
            throw new Trouble("更新未完成", "下载已取消或超时，原版本未更改。");
        }
        finally
        {
            _busy = false;
            _escape = true;
            if (!IsDisposed && !_closing) CloseDialog();
        }
    }
}
