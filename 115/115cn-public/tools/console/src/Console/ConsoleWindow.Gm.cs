using System.Diagnostics;

namespace Dnf115;

internal sealed partial class ConsoleWindow
{
    void GmLink() => Link("网页 GM", InX + InW, CardY + 44, () => Go(Page.Gm), right: true, color: Ink.Gold);

    void GmPage()
    {
        string url = _status.GmUrl ?? "";
        Card("网页 GM", url.Length > 0 ? "可以使用" : "服务器未启动");
        Label("访问地址", InX, CardY + 146, 160, 24, 14, Ink.Mute);
        if (url.Length > 0) Link("复制", InX + InW, CardY + 147, () => { Copy(url); _note = "已复制地址"; Rebuild(); }, right: true);
        Label(url.Length > 0 ? url : "启动服务器后显示", InX, CardY + 174, InW, 32, 16, bold: true);
        Rule(InX, CardY + 226, InW);
        Para(_note.Length > 0 ? _note : "用游戏账号和密码登录，可以改等级、发装备、发邮件。修改角色前，请先让角色返回选角界面。", InX, CardY + 244, InW);
        Para("只能在这台电脑上打开，联机的玩家打不开。", InX, CardY + 330, InW);
        if (url.Length > 0) CardMain("打开网页 GM", () => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }));
        else CardMain("启动服务器", _job != null ? null : OnlyServer);
    }
}
