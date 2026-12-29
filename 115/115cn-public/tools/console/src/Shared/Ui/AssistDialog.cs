using System.Diagnostics;

namespace Dnf115;

internal abstract partial class Stage
{
    // 对话框关闭后，即使后台文件校验较慢也不抢占用户后来打开的页面。
    protected async void ShowAssistDetails(string? client)
    {
        var info = new AssistFiles(client, false);
        bool checking = info.Found > 0, closed = false;
        string note = "";
        void Open()
        {
            var current = new AssistFiles(client, false);
            string? folder = info.Scripts == null ? current.Client : current.Scripts;
            try
            {
                if (folder == null) throw new DirectoryNotFoundException();
                Process.Start("explorer.exe", AppInfo.Arguments(folder));
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                note = "无法打开目录，请重新检查游戏位置。";
                Rebuild();
            }
        }
        void Body()
        {
            var at = DialogFrame(640, 448, "内辅助  ·  兼容性检查");
#if PLAYER_LAUNCHER
            const string missing = "未找到游戏，请将登录器和 DNF.exe 放在同一目录";
#else
            const string missing = "未找到游戏，请先选择包含 DNF.exe 的客户端目录";
#endif
            string status = info.Inaccessible ? "部分文件无法读取，请确认目录和权限" :
                info.Client == null ? missing :
                checking ? "正在校验旧版辅助文件…" :
                $"旧版 OfficialAssist：找到 {info.Found}/9 个文件，版本匹配 {info.Verified}/9";
            Label(status, at.X, at.Y, 568, 32, 16, Ink.Gold, true);
            Para("旧三合一只补文件。当前登录器不加载旧版辅助，文件齐全也不会开启连发或伤害统计。",
                at.X, at.Y + 40, 568, 15, 26, Ink.Text);
            Rule(at.X, at.Y + 110, 568);
            Label("官方脚本 MOD", at.X, at.Y + 124, 568, 28, 16, bold: true);
            string scripts = info.Scripts == null ? "未找到 Mods/Scripts" : "找到 Mods/Scripts";
            string registry = info.Catalog ? "找到注册清单" : "未找到注册清单";
            Label(info.Client == null ? "尚无可检查的客户端" : scripts + "  ·  " + registry, at.X, at.Y + 158, 568, 26, 15);
            Para("如有配套脚本，请在支持它的原版登录器中选择「辅助设置 → 脚本 MOD」注册。仅复制文件无法启用脚本。",
                at.X, at.Y + 190, 568, 15, 26);
            Label(note, at.X, at.Y + 250, 568, 24, 14, Ink.Red);
            float x = ButtonLeft("关闭", at.X + 568, at.Y + 282, 48, CloseDialog, Look.Main);
            if (info.Client != null)
                ButtonLeft(info.Scripts == null ? "打开游戏目录" : "打开脚本目录", x - 12, at.Y + 282, 48, Open);
        }
        ShowDialogBody(Body, () => closed = true);
        if (!checking) return;
        info = await Task.Run(() => new AssistFiles(client, true));
        checking = false;
        if (!closed && !IsDisposed) Rebuild();
    }
}
