using System.Diagnostics;

namespace Dnf115;

internal sealed partial class ConsoleWindow
{
    void GmLink() => Link("GM 工具", InX + InW, CardY + 44, () => Go(Page.Gm), right: true, color: Ink.Gold);

    void GmPage()
    {
        string url = _status.GmUrl ?? "";
        bool ready = _status.Ready && _status.EnhancedGm && url.Length > 0;
        bool stopped = _status.ServerPid == null && !_status.Starting;
        string state = ready ? "可以使用" : stopped ? "服务器未启动" :
            _status.Starting ? "服务器正在启动" : _status.Ready ? "请检查本机 7002 端口" : "服务器未就绪";
        Card("网页 GM", state);
        Label("访问地址", InX, CardY + 146, 160, 24, 14, Ink.Mute);
        if (ready) Link("复制", InX + InW, CardY + 147, () =>
        {
            if (!CheckHost(true)) return;
            Copy(url); _note = "已复制地址"; Rebuild();
        }, right: true);
        Label(ready ? url : "启动服务器后显示", InX, CardY + 174, InW, 32, 16, bold: true);
        Rule(InX, CardY + 226, InW);
        Para(ready && _note.Length > 0 ? _note : "用游戏账号和密码登录，可以改等级、发装备、发邮件。修改角色前，请先让角色返回选角界面。", InX, CardY + 244, InW);
        Para("只能在这台电脑上打开，联机的玩家打不开。", InX, CardY + 330, InW);
        if (ready) CardMain("打开网页 GM", () => { if (CheckHost(true)) OpenBrowser(url); });
        else if (stopped) CardMain("启动服务器", _job != null ? null : () => StartSingleServer(Page.Gm));
        else CardMain("查看运行日志", LogDialog, Look.Plain);
    }

    void CdkPage()
    {
        PageFrame("CDK 兑换", null, null);
        ManagementRow(0, "玩家兑换", "验证游戏账号，选择本人角色，再输入兑换码。无需退出正在运行的游戏。", "兑换到角色", () =>
        {
            if (!CheckHost(false)) return;
            var account = _account.Length == 0 ? S.DefaultAccount : _account;
            CdkDialog.Redeem(this, new Uri(_status.GmUrl!).Host, Core.LoginPort, account, S.PasswordFor(account));
        });
        ManagementRow(1, "GM 批量生成", "选择金币或物品，每批最多 500 个。生成后请立即复制或下载，明码仅显示一次。",
            "打开生成页", () =>
            {
                if (!CheckHost(true)) return;
                OpenBrowser(new UriBuilder(_status.GmUrl!) { Port = 7002, Path = "/cdk.html" }.Uri.AbsoluteUri);
            }, enhanced: true);
        ManagementRow(2, "联机玩家", "用新版控制台重新制作登录器，玩家可直接在登录器上兑换，无需 GM 权限。",
            "返回 GM 工具", () => Go(Page.Gm), offline: true);
        ManagementFooter("每个兑换码只能使用一次。奖励发到所选角色的邮箱，请在 30 天内领取。");
    }

    void ManagementRow(int index, string title, string description, string action, Action click,
        bool offline = false, bool enhanced = false)
    {
        float x = PageX + 36, top = CardY + 26 + index * 134, width = PageW - 72;
        Label(title, x, top + 16, 700, 32, 21, bold: true);
        Label(description, x, top + 62, width - 205, 30, 15, Ink.Mute);
        bool available = offline || _status.Ready && _status.GmUrl != null && (!enhanced || _status.EnhancedGm);
        Button(action, x + width - 168, top + 30, 168, 50, available ? click : null, index == 0 ? Look.Main : Look.Plain);
        Rule(x, top + 119, width);
    }

    void ManagementFooter(string hint)
    {
        float x = PageX + 36, y = CardY + 456;
        string mode = _status.Running?.Mode switch
        {
            Mode.Single => "单机", Mode.Lan => "局域网", Mode.Public => "公网", _ => "本机服务"
        };
        string state = !_status.Ready ? "请先启动服务端" : _status.EnhancedGm ? mode + "运行中" :
            "增强 GM 暂不可用，请检查本机 7002 端口";
        Label(state, x, y, 730, 26, 16, _status.Ready && _status.EnhancedGm ? Ink.Green : Ink.Gold, true);
        Label(hint, x, y + 34, PageW - 268, 26, 14, Ink.Mute);
        if (_status.ServerPid == null)
            Button("启动单机服", PageX + PageW - 204, y + 3, 168, 48, _job != null ? null : () => StartSingleServer(_page), Look.Main);
        else Button("运行日志", PageX + PageW - 204, y + 3, 168, 48, LogDialog);
    }

    bool CheckHost(bool enhanced)
    {
        var now = _core.Snap();
        if (now.ServerPid == _status.ServerPid && now.GmUrl != null && now.GmUrl == _status.GmUrl &&
            (!enhanced || now.EnhancedGm)) return true;
        Tell("服务状态已变化", "请确认当前服务器已启动，稍后重新打开。");
        return false;
    }

    void OpenBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { Tell("未能打开浏览器", "请在本机浏览器访问 " + url); }
    }
}
