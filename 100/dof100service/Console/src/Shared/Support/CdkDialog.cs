namespace Dnf100;

internal abstract partial class Stage
{
    /// <summary>玩家登录器和控制台均走普通玩家登录接口；角色只从该账号的返回列表中选择。</summary>
    protected void ShowCdkDialog(string host, int port, (string Account, string Password)[] saved, string account, Action<string, string> loggedInAs)
    {
        if (DialogOpen) return;
        const string user = "cdk.account", pass = "cdk.password", code = "cdk.code";
        string login = "", ticket = "", message = "";
        CdkRole[] roles = Array.Empty<CdkRole>();
        CdkRole? selected = null;
        bool closed = false, busy = false, success = false;
        ShowDialogBody(Body, () =>
        {
            closed = true; ticket = "";
            ForgetInput(user, pass, code);
        });
        FocusInput(account.Length == 0 ? user : pass);

        string PasswordOf(string name) => saved.FirstOrDefault(s => s.Account == name).Password ?? "";

        string RoleText(CdkRole role) => $"{role.Name}    Lv.{role.Level}    ID {(role.Cid > 0 ? role.Cid : role.Id)}";
        void Body()
        {
            var at = DialogFrame(560, 408, "兑换 CDK");
            bool loggedIn = ticket.Length != 0;
            float x = at.X, y = at.Y + 34;
            Label(loggedIn ? "当前账号：" + login : "先登录游戏账号，再选择领取奖励的角色。", x, at.Y - 4, 352, 24, 14, Ink.Mute);
            if (!loggedIn)
            {
                var box = Input(user, "账号", x, y, 488, initial: account, enabled: !busy, tail: saved.Length > 0 ? 40 : 0);
                if (saved.Length > 0 && !busy)
                    DropArrow(x, y, 488, () => DropDown(x, y + 60, 488, saved.Select(s => (s.Account, s.Account == Value(user), (Action)(() =>
                    {
                        message = ""; SetValue(user, s.Account); SetValue(pass, s.Password); Rebuild(); FocusInput(pass);
                    })))));
                Input(pass, "密码", x, y + 72, 488, initial: PasswordOf(account), password: true, enabled: !busy);
                if (box.Tag == null)
                {
                    box.Tag = this;
                    box.TextChanged += (_, _) => { if (ticket.Length == 0) SetValue(pass, PasswordOf(box.Text.Trim().ToLowerInvariant())); };
                }
            }
            else
            {
                if (!busy) Link("切换账号", x + 488, at.Y - 4, SwitchAccount, right: true);
                Button(selected == null ? "选择角色  ▾" : RoleText(selected) + "   ▾", x, y, 488, 58, busy ? null : () =>
                    DropDown(x, y + 58, 488, roles.Select(role => (RoleText(role), role == selected, (Action)(() =>
                    {
                        selected = role; message = ""; Rebuild(); FocusInput(code);
                    })))));
                Input(code, "兑换码", x, y + 72, 488, enabled: !busy, hint: "输入 24 位兑换码");
            }
            if (message.Length != 0) Para(message, x, y + 142, 488, 14, 23, success ? Ink.Green : Ink.Red);
            else if (loggedIn) Para("奖励会发到所选角色的游戏邮箱。", x, y + 142, 488);
            string caption = loggedIn ? busy ? "正在兑换" : "确认兑换" : busy ? "正在登录" : "登录";
            float left = ButtonLeft(caption, x + 488, at.Y + 240, 50, busy ? null : Submit, Look.Main, 17, 28);
            ButtonLeft("关闭", left - 12, at.Y + 240, 50, CloseDialog, size: 17, pad: 28);
        }

        void SwitchAccount()
        {
            ticket = message = ""; selected = null; roles = Array.Empty<CdkRole>();
            ForgetInput(code); Rebuild();
            SetValue(user, login); SetValue(pass, PasswordOf(login)); FocusInput(user);
        }

        async void Submit()
        {
            if (closed || busy) return;
            success = false; message = "";
            string focus = "";
            try
            {
                if (ticket.Length == 0)
                {
                    login = Value(user).Trim().ToLowerInvariant();
                    string secret = Value(pass);
                    if (LoginApi.Check(login, secret) is { } error)
                    { message = error; focus = login.Length == 0 ? user : pass; return; }
                    busy = true; Rebuild();
                    var auth = await LoginApi.Login(host, port, login, secret);
                    if (closed || IsDisposed) return;
                    if (!auth.Ok || string.IsNullOrEmpty(auth.Ticket)) { SetValue(pass, ""); message = auth.Message ?? "登录失败"; focus = pass; return; }
                    loggedInAs(login, secret);
                    var result = await LoginApi.CdkRoles(host, port, auth.Ticket!);
                    if (closed || IsDisposed) return;
                    if (!result.Ok) { message = result.Message ?? "无法获取角色列表"; return; }
                    roles = result.Roles.Where(r => r != null && r.Id > 0 && !string.IsNullOrEmpty(r.Name)).ToArray();
                    if (roles.Length == 0) { message = "该账号还没有角色，请进入游戏创建角色后再兑换。"; return; }
                    ticket = auth.Ticket!;
                    if (roles.Length == 1) { selected = roles[0]; focus = code; }
                }
                else
                {
                    if (selected == null) { message = "请选择领取奖励的角色"; return; }
                    string value = Value(code).Trim();
                    if (value.Length != 24 || !value.All(Uri.IsHexDigit)) { message = "请输入完整的 24 位兑换码"; focus = code; return; }
                    busy = true; Rebuild();
                    var result = await LoginApi.CdkRedeem(host, port, ticket, selected.Id, value);
                    if (closed || IsDisposed) return;
                    success = result.Ok;
                    message = result.Message ?? (success ? $"兑换成功，物品 {result.ItemId} × {result.Count}" : "兑换失败，请检查兑换码。");
                    if (success) SetValue(code, "");
                    focus = code;
                }
            }
            catch (Exception)
            {
                message = ticket.Length == 0 ? "连接失败，请检查服务器。" : "未收到兑换结果，请确认奖励是否已到账。";
            }
            finally
            {
                busy = false;
                if (!closed && !IsDisposed) { Rebuild(); if (focus.Length > 0) FocusInput(focus); }
            }
        }
    }
}
