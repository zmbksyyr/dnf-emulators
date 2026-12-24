using System.Diagnostics;

namespace DnfLogin;

/// <summary>
/// 發現新版時的更新窗。一般模式可按「立即更新」或「以后再说」；
/// 強制模式（1.6.0 起外網登錄器一律使用）沒有取消：視窗打開就自動下載、驗簽、替換並重啟，失敗自動重試。
/// </summary>
internal sealed class UpdateDialog : Form
{
    readonly UpdateInfo _info;
    readonly string[] _restartArgs;
    readonly bool _mandatory;
    readonly System.Windows.Forms.Timer _retryTimer = new() { Interval = 8000 };
    readonly Label _headline = new() { AutoSize = true, Font = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold) };
    readonly Label _sub = new() { AutoSize = true, ForeColor = Color.DimGray };
    readonly TextBox _notes = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle,
        BackColor = Color.FromArgb(246, 246, 248), Dock = DockStyle.Fill,
    };
    readonly ProgressBar _bar = new() { Dock = DockStyle.Top, Height = 16, Maximum = 1000 };
    readonly Label _progress = new() { AutoSize = true, ForeColor = Color.DimGray };
    readonly Label _error = new() { AutoSize = true, ForeColor = Color.IndianRed, Visible = false, MaximumSize = new Size(430, 0) };
    readonly Button _update = new() { Text = "立即更新", Width = 110, Height = 34 };
    readonly Button _later = new() { Text = "以后再说", Width = 100, Height = 34 };
    CancellationTokenSource? _cts;
    bool _applied;

    public UpdateDialog(UpdateInfo info, string[] restartArgs, bool mandatory = false)
    {
        _info = info;
        _restartArgs = restartArgs;
        _mandatory = mandatory;
        Text = "发现新版本";
        Font = new Font("Microsoft YaHei UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(480, 390);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AcceptButton = _update;
        CancelButton = mandatory ? null : _later;

        _headline.Text = mandatory ? "必须更新到新版本 v" + info.Version : "发现新版本 v" + info.Version;
        _sub.Text = $"当前版本 v{SelfUpdate.CurrentText}　·　文件大小 {FormatSize(info.Size)}"
                    + (mandatory ? "　·　强制更新" : "");
        _notes.Text = string.IsNullOrWhiteSpace(info.Notes) ? "（这个版本没有写更新说明）" : info.Notes.Trim();
        if (mandatory)
        {
            Text = "强制更新";
            ControlBox = false;
            _later.Visible = false;
            _update.Text = "正在更新…";
        }

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(18, 14, 18, 14),
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));                    // headline
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));                    // sub
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));                    // 更新说明 label
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));                // notes
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));                    // progress + error
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));                    // buttons
        root.Controls.Add(_headline, 0, 0);
        root.Controls.Add(_sub, 0, 1);
        root.Controls.Add(new Label { Text = "更新说明", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(0, 14, 0, 5) }, 0, 2);
        root.Controls.Add(_notes, 0, 3);
        var status = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
        status.Controls.Add(_bar);
        status.Controls.Add(_progress);
        status.Controls.Add(_error);
        _bar.Width = 430;
        root.Controls.Add(status, 0, 4);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Margin = new Padding(0, 16, 0, 0) };
        buttons.Controls.Add(_update);
        buttons.Controls.Add(_later);
        root.Controls.Add(buttons, 0, 5);
        Controls.Add(root);
        _bar.Visible = false;
        _progress.Visible = false;

        _update.Click += OnUpdateClick;
        _later.Click += OnLaterClick;
        _retryTimer.Tick += (_, _) => OnUpdateClick(this, EventArgs.Empty);
        if (mandatory) Shown += (_, _) => OnUpdateClick(this, EventArgs.Empty);
    }

    async void OnUpdateClick(object? sender, EventArgs e)
    {
        if (_cts != null) return;
        _retryTimer.Stop();
        if (Process.GetProcessesByName("DNF").Length > 0)
        {
            ShowError(_mandatory
                ? "已有 DNF.exe 在运行，请先退出游戏；退出后会自动重试更新。"
                : "已有 DNF.exe 在运行，请先退出游戏再更新。");
            if (_mandatory) _retryTimer.Start();
            return;
        }
        _update.Enabled = false;
        if (!_mandatory) _later.Text = "取消";
        _error.Visible = false;
        _bar.Visible = _progress.Visible = true;
        _bar.Value = 0;
        _progress.Text = "正在下载新版本…";
        var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            Action<long, long> report = (done, total) =>
            {
                if (IsDisposed || Disposing) return;
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (IsDisposed || Disposing) return;
                        _bar.Value = total > 0 ? (int)Math.Min(1000, done * 1000.0 / total) : 0;
                        _progress.Text = "正在下载新版本… " + FormatSize(done) + " / " + FormatSize(total);
                    }));
                }
                catch { }
            };
            await Task.Run(() => SelfUpdate.Apply(_info, _restartArgs, report, cts.Token));
            _cts = null;
            _applied = true;
            _progress.Text = "更新完成，正在启动新版本…";
            _retryTimer.Stop();
            DialogResult = DialogResult.OK;
        }
        catch (OperationCanceledException)
        {
            _cts = null;
            if (IsDisposed || Disposing) return;
            _bar.Visible = _progress.Visible = false;
            _update.Enabled = true;
            _later.Text = "以后再说";
            ShowError("已取消更新，当前版本继续可用。");
            if (_mandatory) _update.Text = "重试更新";
        }
        catch (Exception ex)
        {
            _cts = null;
            if (IsDisposed || Disposing) return;
            _bar.Visible = _progress.Visible = false;
            _update.Enabled = true;
            if (_mandatory)
            {
                _update.Text = "重试更新";
                ShowError("更新失败：" + ex.Message + "。正在自动重试，更新完成前不能进入游戏。");
                _retryTimer.Start();
            }
            else
            {
                _later.Text = "以后再说";
                ShowError("更新失败：" + ex.Message + "。当前版本可继续使用，下次启动会再检查。");
            }
        }
        finally
        {
            if (ReferenceEquals(_cts, cts)) _cts = null;
            cts.Dispose();
        }
    }

    void OnLaterClick(object? sender, EventArgs e)
    {
        if (_mandatory) return;
        if (_cts != null)
        {
            _cts.Cancel();
            return;
        }
        DialogResult = DialogResult.Cancel;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_mandatory && !_applied)
        {
            // 強制更新：Alt+F4 / 系統關閉一律忽略，不能繞過。
            e.Cancel = true;
            return;
        }
        if (_cts != null && !_applied)
        {
            // 下載中不直接關窗：先取消，等背景下載收尾刪掉 .new 再由使用者關。
            e.Cancel = true;
            _cts.Cancel();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _retryTimer.Stop();
            _retryTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    void ShowError(string text)
    {
        _error.Text = text;
        _error.Visible = true;
    }

    static string FormatSize(long bytes)
    {
        if (bytes >= 1024 * 1024) return (bytes / 1024.0 / 1024.0).ToString("0.0") + " MB";
        if (bytes >= 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
        return bytes + " B";
    }
}
