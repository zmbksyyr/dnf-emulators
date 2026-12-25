using System.Diagnostics;

namespace Dnf100;

internal sealed partial class ConsoleWindow
{
    string _liveGm = "";
    void GmLink() => Link("网页 GM", InX + InW, CardY + 44, () => Go(Page.Gm), right: true, color: Ink.Gold);

    void GmPage()
    {
        string password = GmAccess.Password(_core.P);
        bool set = password.Length > 0;
        var live = _status.GmUrl ?? "";
        if (_liveGm != live)
        {
            if (Value("gmAddress") == _liveGm) SetValue("gmAddress", live);
            _liveGm = live;
        }
        Card("网页 GM", live.Length > 0 ? "服务运行中  ·  本机管理" : "服务器尚未就绪");
        Label("访问地址", InX, CardY + 133, InW, 28, 16, bold: true);
        Link("恢复地址", InX + InW, CardY + 134, () => SetValue("gmAddress", _liveGm), right: true);
        Input("gmAddress", "", InX, CardY + 171, InW, 50, initial: live, size: 15, hint: "服务器启动后显示地址");
        Link("复制地址", InX, CardY + 232, () =>
        {
            string address = Value("gmAddress").Trim();
            if (address.Length == 0) { Tell("没有地址", "请先开服或填写地址。"); return; }
            try { Clipboard.SetText(address); _note = "已复制地址"; Rebuild(); }
            catch (Exception ex) { Tell("复制失败", ex.Message); }
        }, color: Ink.Gold);
        if (_note.Length > 0) Label(_note, InX + 94, CardY + 231, 206, 26, 14, Ink.Mute, align: ContentAlignment.MiddleRight);
        Rule(InX, CardY + 274, InW);
        Label("密码和端口", InX, CardY + 292, 152, 28, 16, bold: true);
        Link(set ? "修改" : "设置", InX + InW, CardY + 293, GmSetup, right: true, color: Ink.Gold);
        Label("密码  " + (set ? password : "未设置（本机免密）"), InX, CardY + 329, InW, 24, 15);
        Label("端口  " + _core.S.GmPort, InX, CardY + 356, InW, 24, 15);
        CardMain("打开网页 GM", OpenGmAddress);
        if (File.Exists(_core.P.GmWorkspace)) CardSecond("存档副本", () => StartGmWorkspace("--open-workspace"));
        else Para("127.0.0.1 仅指本机。编辑地址不会更改服务器监听范围。", InX, CardY + 478, InW, line: 22);

    }

    // 网页里的「存档管理」由这个组件提供，随网页一起打开；已在运行时它自己退出。
    void StartGmWorkspace(string mode)
    {
        string exe = _core.P.GmWorkspace;
        try { using var p = Process.Start(new ProcessStartInfo(exe, mode) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)! }); }
        catch (Exception e) { TellTrouble("存档副本打开失败", e); }
    }

    void OpenGmAddress()
    {
        if (File.Exists(_core.P.GmWorkspace)) StartGmWorkspace("--workspace");
        try { Core.OpenGm(Value("gmAddress")); }
        catch (Exception ex) { Tell("无法打开网页 GM", ex is InvalidOperationException ? ex.Message : "请复制访问地址，用可用的浏览器打开。"); }
    }

    void GmSetup()
    {
        string error = "";
        void Clear() => ForgetInput("gmPassword", "gmPort");
        Clear();
        void Body()
        {
            var at = DialogFrame(560, 362, "网页 GM 设置");
            Label("密码留空即本机免密，保存后立即生效。端口重启服务器后生效。", at.X, at.Y - 4, 488, 24, 14, Ink.Mute);
            Input("gmPassword", "密码", at.X, at.Y + 32, 488, initial: GmAccess.Password(_core.P));
            Input("gmPort", "端口", at.X, at.Y + 104, 488, initial: _core.S.GmPort.ToString());
            Label(error, at.X, at.Y + 170, 488, 24, 14, Ink.Red);
            Actions(at.X + 488, at.Y + 204, ("保存", Submit), ("取消", CloseDialog));
        }
        void Submit()
        {
            try
            {
                int before = _core.S.GmPort;
                string password = Value("gmPassword");
                _core.SetGmPort(Value("gmPort"));
                GmAccess.Change(_core.P, password);
                _note = before != _core.S.GmPort && _status.ServerPid != null ? "已保存，重启服务器后换端口" : "已保存";
                CloseDialog();
            }
            catch (Exception e) { error = e.Message; Rebuild(); }
        }
        ShowDialogBody(Body, Clear); FocusInput("gmPassword");
    }
}
