using System;
using System.Threading;
using System.Windows.Forms;

namespace MokeGM;

/// <summary>
/// 仅在同一个 Windows 登录会话中唤起开源版的现有窗口。
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\MokeGM.Open90.SingleInstance.v1";
    private const string ShowEventName = @"Local\MokeGM.Open90.ShowWindow.v1";

    private readonly Mutex _mutex;
    private EventWaitHandle? _showEvent;
    private volatile bool _closing;

    public bool IsFirstInstance { get; }

    public SingleInstance()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        IsFirstInstance = createdNew;
        if (!createdNew) return;
        try
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        }
        catch
        {
            _showEvent = null;
        }
    }

    /// <summary>通知已运行实例显示窗口。</summary>
    public void ActivateExistingInstance()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                using var ev = EventWaitHandle.OpenExisting(ShowEventName);
                ev.Set();
                return;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                // 首个实例可能刚启动还没建好事件，稍等重试。
                Thread.Sleep(150);
            }
            catch
            {
                return;
            }
        }
    }

    /// <summary>等待唤起信号并投递到 UI 线程。</summary>
    public void WatchForActivation(MainForm form)
    {
        if (!IsFirstInstance || _showEvent is null) return;
        var ev = _showEvent;
        var watcher = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    ev.WaitOne();
                }
                catch
                {
                    return;
                }

                if (_closing || form.IsDisposed) return;
                try
                {
                    if (form.IsHandleCreated)
                        form.BeginInvoke((Action)form.ActivateMainWindow);
                }
                catch
                {
                    return;
                }
            }
        })
        {
            IsBackground = true,
            Name = "MokeGM-single-instance-watch",
        };
        watcher.Start();
    }

    public void Dispose()
    {
        _closing = true;
        try
        {
            if (IsFirstInstance)
            {
                try { _showEvent?.Set(); } catch { } // 唤醒等待线程，避免退出时阻塞
                _showEvent?.Dispose();
                _showEvent = null;
                try { _mutex.ReleaseMutex(); } catch { }
            }
        }
        finally
        {
            _mutex.Dispose();
        }
    }
}
