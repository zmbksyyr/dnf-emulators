#if UPDATE_BRIDGE
using System.Net.Http;
using System.Security.Cryptography;

namespace Dnf115;

// 由旧版确认第一次下载后启动。只接力升级，不加载旧服和游戏功能。
internal sealed class UpdateBridge : Form
{
    readonly AppPaths _paths;
    readonly Label _message = new() { AutoSize = false, Location = new(22, 18), Size = new(456, 52) };
    readonly ProgressBar _progress = new() { Location = new(22, 78), Size = new(456, 18) };
    readonly Button _action = new() { Location = new(376, 114), Size = new(102, 32) };
    CancellationTokenSource? _stop;

    public UpdateBridge(AppPaths paths)
    {
        _paths = paths;
        Text = "DNF115 更新 · 第 2 步，共 2 步";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new(500, 164);
        Controls.AddRange([_message, _progress, _action]);
        Shown += (_, _) => BeginUpdate();
        _action.Click += (_, _) => { if (_stop == null) BeginUpdate(); else _stop.Cancel(); };
        FormClosing += (_, e) =>
        {
            if (_stop == null) return;
            e.Cancel = true;
            _stop.Cancel();
        };
    }

    internal static async Task UpgradeAsync(AppPaths paths, string processPath, ConsoleUpdate feed,
        IProgress<int> progress, CancellationToken token)
    {
        void EnsureStopped()
        {
            paths.CheckUpdateLocation(processPath);
            using var server = new Core(paths, new Settings()).ServerProcess();
            if (server != null) throw new Trouble("请先停服", "请先停止本目录的服务器，再重试。");
        }
        EnsureStopped();
        // 在安装第二轮文件前拒绝异常或未来存档；实际备份和迁移由最终版负责。
        SelfRepairSave.NeedUpgrade(paths);
        token.ThrowIfCancellationRequested();
        if (ZipUpdate.Resume(paths)) return;
        var release = await feed.CheckAsync(token).ConfigureAwait(false);
        if (!feed.IsNew(release)) throw new Trouble("尚无新版", "完整更新包尚未就绪，请稍后重试。");
        await feed.InstallAsync(release, paths, EnsureStopped, progress, token).ConfigureAwait(false);
    }

    async void BeginUpdate()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        _stop = stop;
        _message.Text = "启动器已更新，正在检查服务端版本…\n完成后会自动打开新版控制台。";
        _progress.Value = 0;
        _action.Text = "取消";
        var progress = new Progress<int>(n =>
        {
            if (_stop != stop) return;
            _progress.Value = n;
            _message.Text = n < 100 ? $"正在下载服务端和配套程序　{n}%\n完成后会自动打开新版控制台。" :
                "正在校验并安装更新，请稍候…";
            if (n == 100) _action.Enabled = false;
        });
        try
        {
            var feed = ConsoleUpdate.Open() ?? throw new InvalidDataException();
            await Task.Run(() => UpgradeAsync(_paths, Environment.ProcessPath!, feed, progress, stop.Token));
            _stop = null;
            DialogResult = DialogResult.OK;
        }
        catch (Exception e)
        {
            _stop = null;
            _message.Text = e switch
            {
                Trouble t => t.Message,
                OperationCanceledException => "更新已取消或超时。可点「重试」或下次打开控制台继续。",
                HttpRequestException => "未能连接更新服务器。请检查网络后重试。",
                InvalidDataException d when d.Message.Contains("存档") => d.Message,
                CryptographicException or InvalidDataException or System.Text.Json.JsonException =>
                    "更新校验未通过。请稍后重试，不要手动混用不同版本的文件。",
                _ => "更新未完成。请先停服，检查磁盘空间和目录写入权限后重试。"
            };
            _action.Text = "重试";
            _action.Enabled = true;
        }
    }
}
#endif
