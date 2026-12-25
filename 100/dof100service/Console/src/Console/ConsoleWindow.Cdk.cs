using System.Text.Json;

namespace Dnf100;

internal sealed partial class ConsoleWindow
{
    sealed record CodeRow(string Code, uint ItemId, uint Count, string ItemName, string State, string? CharacterName, DateTimeOffset Created);
    CodeRow[] _codes = [];
    int _codeTop, _codeIndex = -1;
    bool _queryCodes;
    string _codeNote = "";
    bool CodeReady => _status.Ready && _status.GmUrl != null;
    void CdkPage()
    {
        PageFrame("CDK 兑换", "兑换 CDK", _status.Ready ? OpenCdk : null, Look.Main);
        float x = PageX + 30, y = CardY + 23;
        Label("一张码 · 一封奖励邮件", PageX + 174, 74, 460, 44, 15, Ink.Mute);
        Input("cdkItem", "物品 ID", x, y, 252, 48, hint: "输入物品编号");
        Input("cdkAmount", "数量", x + 266, y, 147, 48, initial: "1");
        Button("生成兑换码", x + 428, y, 137, 48, CodeReady && !_queryCodes ? CreateCode : null);
        Button("复制选中码", x + 579, y, 136, 48, CodeReady && _codeIndex >= 0 ? CopyCode : null);
        ButtonLeft("刷新", PageX + PageW - 30, y, 48, CodeReady && !_queryCodes ? RefreshCodes : null);
        string note = !CodeReady ? "请先启动本服，等待网页 GM 就绪。" : _queryCodes ? "正在加载兑换记录…" :
            _codeNote.Length > 0 ? _codeNote : "每码仅限一个角色使用。奖励通过游戏邮件发放，投递成功后全服播报。";
        Label(note, x, y + 56, PageW - 60, 32, 14, Ink.Mute);
        var rows = _codes.Select((c, i) => new[] { (i + 1).ToString(), c.Code, c.ItemName + " ×" + c.Count,
            c.State switch { "used" => "已发邮件", "pending" => "待投递", _ => "未兑换" },
            c.CharacterName ?? "—", c.Created.LocalDateTime.ToString("MM-dd HH:mm") }).ToList();
        Table(x, y + 95, [("序号", 10),("兑换码", 60),("奖励", 357),("状态", 656),("领取角色", 766),("创建时间", 944)],
            PageW - 60, rows, _codeIndex, _codeTop, top => { _codeTop = top; Rebuild(); }, i => { _codeIndex = i; Rebuild(); });
        if (rows.Count == 0 && CodeReady && !_queryCodes)
            Label("暂无兑换码", x, y + 198, PageW - 60, 50, 16, Ink.Mute, align: ContentAlignment.MiddleCenter);
    }

    /// <summary>下拉只列保存的密码确实能登录的账号，先填默认账号。</summary>
    async void OpenCdk()
    {
        (string Account, string Password)[] saved = [];
        if (!await Work(() => Task.Run(() => saved = [.. _core.Accounts.List().OrderByDescending(a => a.Account == S.DefaultAccount)
            .Select(a => (a.Account, Password: S.PasswordFor(a.Account)))
            .Where(a => a.Password.Length > 0 && _core.Accounts.Verify(a.Account, a.Password))]))) return;
        string first = S.DefaultAccount.Length > 0 ? S.DefaultAccount : saved.FirstOrDefault().Account ?? _account;
        ShowCdkDialog("127.0.0.1", Core.LoginPort, saved, first, (account, password) => { S.Remember(account, password); S.Save(); });
    }

    void CopyCode()
    {
        if ((uint)_codeIndex >= _codes.Length) return;
        try { Clipboard.SetText(_codes[_codeIndex].Code); _codeNote = "已复制选中的兑换码。"; Rebuild(); }
        catch (Exception e) { TellTrouble("复制失败", e); }
    }

    async void CreateCode()
    {
        if (_busy || _queryCodes) return;
        if (!uint.TryParse(Value("cdkItem").Trim(), out uint itemId) || itemId == 0 ||
            !uint.TryParse(Value("cdkAmount").Trim(), out uint count) || count == 0)
        { Tell("请检查奖励", "物品编号和数量都需要填写正整数。"); return; }
        if (await Work(async () =>
        {
            var reply = await GmAccess.Request(_core.P, await Task.Run(_core.Snap), "/api/cdk/create", new { itemId, count });
            if (!reply.TryGetProperty("code", out _)) throw new InvalidOperationException("没有收到兑换码，请刷新列表核对。");
        })) RefreshCodes("已生成新码，选中后点击「复制选中码」发给玩家。");
    }

    void RefreshCodes() => RefreshCodes("");
    async void RefreshCodes(string note)
    {
        if (_queryCodes) return;
        _codes = []; _codeIndex = -1; _codeTop = 0; _codeNote = note;
        if (!CodeReady) { Rebuild(); return; }
        _queryCodes = true; Rebuild();
        try
        {
            var reply = await GmAccess.Request(_core.P, await Task.Run(_core.Snap), "/api/cdk/list");
            _codes = reply.GetProperty("items").Deserialize<CodeRow[]>(JsonSerializerOptions.Web) ?? [];
            if (_codes.Length != 0) _codeIndex = 0;
        }
        catch (Exception ex) { _codeNote = ex.Message; }
        finally { _queryCodes = false; if (!IsDisposed) Rebuild(); }
    }
}
