using System.Net.Http;
using System.Runtime.Serialization;

namespace Dnf115;

/// <summary>控制台和玩家登录器使用同一套兑换协议。只连接所选游戏服，不访问 GM。</summary>
internal static class CdkDialog
{
    [DataContract] internal sealed class Role
    {
        [DataMember(Name = "characterId")] public long Id { get; set; }
        [DataMember(Name = "name")] public string Name { get; set; } = "";
        [DataMember(Name = "level")] public int Level { get; set; }
        public override string ToString() => $"Lv.{Level}   {Name}";
    }

    [DataContract] internal sealed class Request
    {
        [DataMember(Name = "account")] public string Account { get; set; } = "";
        [DataMember(Name = "password")] public string Password { get; set; } = "";
        [DataMember(Name = "characterId")] public long CharacterId { get; set; }
        [DataMember(Name = "code")] public string Code { get; set; } = "";
    }

    [DataContract] internal sealed class Reply
    {
        [DataMember(Name = "ok")] public bool Ok { get; set; }
        [DataMember(Name = "message")] public string? Message { get; set; }
        [DataMember(Name = "characters")] public Role[]? Roles { get; set; }
    }

    static readonly HttpClient Client = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 128 * 1024 };

    internal static async Task<Reply> Send(string host, int port, Request data)
    {
        bool redeem = data.CharacterId > 0;
        try
        {
            using var content = new ByteArrayContent(Json.Write(data));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            var target = new UriBuilder("http", host, port, "/api/cdk/" + (redeem ? "redeem" : "characters")).Uri;
            using var res = await Client.PostAsync(target, content).ConfigureAwait(false);
            if ((int)res.StatusCode == 404) return new Reply { Message = "此服务器未提供 CDK 服务，请更新服务端。" };
            var reply = Json.Read<Reply>(await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
            if (reply != null)
            {
                reply.Ok &= res.IsSuccessStatusCode;
                return reply;
            }
        }
        catch (Exception e) when (e is UriFormatException or HttpRequestException or TaskCanceledException or IOException) { }
        return new Reply { Message = redeem ? "未收到确认，请先检查游戏邮箱，再尝试兑换。" : "无法连接游戏服，请检查网络和开服状态。" };
    }

    public static void Redeem(IWin32Window owner, string host, int port, string initialAccount, string savedPassword = "")
    {
        using var form = Create(host, port, initialAccount, savedPassword);
        form.ShowDialog(owner);
    }

    internal static Form Create(string host, int port, string initialAccount, string savedPassword)
    {
        var form = new Form
        {
            Text = "DOF 115 台改   ·   CDK 兑换", ClientSize = new Size(496, 452),
            Font = new Font("Microsoft YaHei UI", 10), StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            BackColor = Color.FromArgb(27, 32, 42), ForeColor = Ink.Text, ShowInTaskbar = false,
            AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi
        };
        Label Caption(string text, int x, int y, int width, int height = 26)
        {
            var label = new Label { Text = text, ForeColor = Ink.Mute, Bounds = new Rectangle(x, y, width, height) };
            form.Controls.Add(label);
            return label;
        }
        TextBox Field(int x, int y, int width, int limit) => new()
        {
            Bounds = new Rectangle(x, y, width, 30), BackColor = Ink.Field, ForeColor = Ink.Text,
            MaxLength = limit, BorderStyle = BorderStyle.FixedSingle
        };
        Button ActionButton(string text, int y) => new()
        {
            Text = text, Bounds = new Rectangle(28, y, 440, 42), FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            BackColor = Ink.Gold, ForeColor = Ink.OnGold
        };
        Caption("游戏账号", 28, 24, 210);
        var caption = Caption("密码", 258, 24, 210);
        var account = Field(28, 53, 210, 10);
        var password = Field(258, 53, 210, 64);
        account.Text = initialAccount;
        password.UseSystemPasswordChar = true;
        bool CanUseSaved() => savedPassword.Length > 0 && account.Text.Trim() == initialAccount;
        void UpdateCaption() => caption.Text = CanUseSaved() ? "密码（已记住，可留空）" : "密码";
        UpdateCaption();
        var load = ActionButton("读取我的角色", 99);
        Caption("收件角色", 28, 165, 440);
        var roles = new ComboBox { Bounds = new Rectangle(28, 193, 440, 32), DropDownStyle = ComboBoxStyle.DropDownList };
        Caption("兑换码", 28, 244, 440);
        var code = Field(28, 272, 440, 64);
        var status = Caption("每个码只能使用一次，奖励将发往所选角色的游戏邮箱。", 28, 317, 440, 52);
        var submit = ActionButton("兑换到所选角色", 382);
        form.Controls.AddRange(new Control[] { account, password, load, roles, code, submit });
        bool busy = false;
        void Refresh()
        {
            account.Enabled = password.Enabled = code.Enabled = load.Enabled = !busy;
            roles.Enabled = !busy && roles.Items.Count > 0;
            submit.Enabled = roles.Enabled && roles.SelectedItem is Role && code.Text.Trim().Length > 0;
            submit.BackColor = submit.Enabled ? Ink.Gold : Color.FromArgb(55, 62, 76);
            form.AcceptButton = roles.Items.Count == 0 ? load : submit;
        }
        void Reset()
        {
            roles.Items.Clear();
            status.ForeColor = Ink.Mute;
            status.Text = "请输入游戏账号和密码，读取可收件的角色。";
            Refresh();
        }
        account.TextChanged += (_, _) => { password.Clear(); UpdateCaption(); Reset(); };
        password.TextChanged += (_, _) => Reset();
        code.TextChanged += (_, _) => Refresh();
        roles.SelectedIndexChanged += (_, _) => Refresh();
        form.FormClosing += (_, e) => { if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
        async Task Run(bool redeem)
        {
            if (busy) return;
            var role = roles.SelectedItem as Role;
            if (redeem && (role == null || !submit.Enabled)) return;
            var request = new Request
            {
                Account = account.Text.Trim(),
                Password = password.Text.Length == 0 && CanUseSaved() ? savedPassword : password.Text
            };
            status.ForeColor = Ink.Red;
            if (LoginApi.Check(request.Account, request.Password) is { } problem) { status.Text = problem; return; }
            if (redeem)
            {
                request.CharacterId = role!.Id;
                request.Code = code.Text.Trim();
            }
            else roles.Items.Clear();
            busy = true;
            Refresh();
            status.ForeColor = Ink.Mute;
            status.Text = redeem ? "正在兑换…" : "正在读取角色…";
            var result = await Send(host, port, request);
            if (form.IsDisposed) return;
            busy = false;
            if (!result.Ok)
            {
                status.ForeColor = Ink.Red;
                status.Text = result.Message ?? "操作失败，请重试。";
            }
            else if (redeem)
            {
                status.ForeColor = Ink.Green;
                status.Text = result.Message ?? "兑换成功，请查看游戏邮箱。";
                code.Clear();
            }
            else
            {
                foreach (var r in result.Roles ?? Array.Empty<Role>())
                    if (r is { Id: > 0 }) roles.Items.Add(r);
                if (roles.Items.Count == 1) roles.SelectedIndex = 0;
                status.Text = roles.Items.Count > 0 ? "请核对收件角色，兑换后不可更换。" : "此账号暂无角色，请先在游戏内创建。";
            }
            Refresh();
        }
        load.Click += async (_, _) => await Run(false);
        submit.Click += async (_, _) => await Run(true);
        Refresh();
        return form;
    }
}
