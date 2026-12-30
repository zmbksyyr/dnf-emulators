using System.Windows.Data;
using System.Net.Http.Json;
using System.Text;
namespace Arad;

internal static class Values
{
    public static string V(this J? j, string k, string fallback = "") => j?[k]?.ToString() ?? fallback;
    public static long N(this J? j, string k, long fallback = 0) => long.TryParse(j.V(k), out var n) ? n : fallback;
    public static bool Yes(this J? j, string k) => j?[k]?.GetValue<bool>() == true;
    public static J[] Rows(this J? j, string? k = null) => (k == null ? j : j?[k]) is JsonArray a ? a.OfType<J>().ToArray() : [];
    public static string Label(this J j, string k) => j.V(k) switch { "true" => "是", "false" => "否", var s => s };
}
public partial class Shell
{
    bool isGm;
    J caps = new JsonObject(), health = new JsonObject(), acct = new JsonObject(), character = new JsonObject(), prog = new JsonObject();
    long A => acct.N("accountId"); long C => character.N("characterId");
    string Ac => "accounts/" + A; string Ch => "characters/" + C;
    string Who => $"{acct.V("accountName")}  /  {character.V("name", "未选角色")}";
    readonly Dictionary<string, string> receipts = new();
    string section = "角色概览";
    StackPanel content = new();
    ScrollViewer reader = new();
    TextBlock pageTitle = T("", 24, "Ink", true), currentName = T("", 15, "Ink", true), currentSub = T("", 12, "Muted");
    readonly Dictionary<string, Button> menu = new();
    void ResetGm()
    {
        isGm = false;
        receipts.Clear();
        section = "角色概览";
        health = new JsonObject();
        acct = new JsonObject();
        character = new JsonObject();
        prog = new JsonObject();
        content.Children.Clear();
        menu.Clear();
        currentName.Text = "";
        currentSub.Text = "";
    }
    async Task<J> Api(string route, object? body = null, bool put = false, bool receipt = false)
    {
        if (!isGm || credentials == null)
            throw new InvalidOperationException("请先登录大厅。");
        if (!Uri.TryCreate(http.BaseAddress, route, out var uri) || !http.BaseAddress!.IsBaseOf(uri))
            throw new InvalidOperationException("无效的管理路径。");
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : put ? HttpMethod.Put : HttpMethod.Post, uri);
        string? signature = null;
        if (health.N("processId") > 0)
            request.Headers.Add("X-GM-Process-Id", health.V("processId"));
        if (body != null)
        {
#if UI_PREVIEW
            if(body!=null)throw new InvalidOperationException("Read-only test build");
#endif
            if (health.N("processId") == 0)
                throw new InvalidOperationException("请重新连接服务端。");
            var data = JsonSerializer.SerializeToNode(body)!.AsObject();
            if (receipt)
            {
                signature = route + ":" + data.ToJsonString();
                if (!receipts.TryGetValue(signature, out var id))
                    receipts[signature] = id = Guid.NewGuid().ToString();
                data["requestId"] = id;
            }
            request.Content = JsonContent.Create(data);
        }
        using var response = await http.SendAsync(request, lifetime.Token);
        var bytes = await response.Content.ReadAsByteArrayAsync(lifetime.Token);
        J? value = null;
        try
        {
            if (bytes.Length > 0)
                value = await Task.Run(() => J.Parse(bytes));
        }
        catch (JsonException) when (!response.IsSuccessStatusCode) { }
        if (!response.IsSuccessStatusCode)
        {
            var reason = value is JsonObject ? value.V("error", value.V("detail", value.V("title", value.V("message")))) : "";
            throw new InvalidOperationException($"请求未完成（{(int)response.StatusCode}）  {reason}");
        }
        if (signature != null)
            receipts.Remove(signature);
        return value ?? new JsonObject();
    }
    async Task Write(string description, string route, object data, bool put = false, bool receipt = false, bool refresh = true, bool global = false)
    {
        if (!isGm || credentials == null)
            throw new InvalidOperationException("请重新登录。");
        if (!global && (A < 1 || C < 1 || character.N("accountId") != A))
            throw new InvalidOperationException("请先选择角色。");
        if (!Confirm(global ? "确认更新本地服务" : "确认操作   ·   " + Who, description))
            return;
        var result = await Api(route, data, put, receipt);
        if (result is JsonObject && result["success"] != null && !result.Yes("success"))
            throw new InvalidOperationException(result.V("message", result.V("error", "服务未执行该操作。")));
        Dismiss();
        var note = result is JsonObject ? result.V("notice", result.V("message", result.V("status"))) : "";
        if (refresh)
        {
            try
            {
                await RefreshGm();
            }
            catch (Exception ex) { Status("操作已提交，回读失败。请勿重复提交，按 F5 重试读取。" + ex.Message, true); return; }
        }
        Status("操作完成    ·    " + (string.IsNullOrWhiteSpace(note) ? description : note));
    }
    Task Progress(string action, string label, object? args = null)
    {
        var data = JsonSerializer.SerializeToNode(args ?? new
        {
        })!.AsObject();
        data["accountId"] = A;
        data["revision"] = prog["revision"]?.DeepClone() ?? throw new InvalidOperationException("请先刷新角色。");
        bool acc = action is "progress" or "honor";
        if (acc)
            data["characterId"] = C;
        return Write(label, (acc ? Ac : Ch) + "/" + action, data, receipt: true);
    }
    static DataGrid Table(IEnumerable<J> rows, string spec, double height = 272, Func<J, string, string>? format = null)
    {
        var table = new DataGrid { Height = height, AutoGenerateColumns = false, SelectionMode = DataGridSelectionMode.Single, SelectionUnit = DataGridSelectionUnit.FullRow, CanUserReorderColumns = false, FontSize = 13, IsReadOnly = true };
        var fields = spec.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(':')).ToArray();
        for (int i = 0; i < fields.Length; i++)
        {
            var f = fields[i];
            var ix = i;
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(ToolTipProperty, new Binding($"Fields[{ix}]")));
            table.Columns.Add(new DataGridTextColumn { Header = f[1], Binding = new Binding($"Fields[{ix}]"), MinWidth = 56, Width = f.Length < 3 ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(double.Parse(f[2])), ElementStyle = style });
        }
        table.Tag = (Action<IEnumerable<J>>)(list => table.ItemsSource = list.Select(j => new Line(j, fields.Select(f => format?.Invoke(j, f[0]) ?? j.Label(f[0])).ToArray())).ToArray());
        Fill(table, rows);
        return table;
    }
    record Line(J Value, string[] Fields);
    static void Fill(DataGrid table, IEnumerable<J> rows) => ((Action<IEnumerable<J>>)table.Tag)(rows);
    static J Pick(DataGrid grid) => (grid.SelectedItem as Line)?.Value ?? throw new InvalidOperationException("请先选中一行。");
    static string Display(J? data, int indent = 0)
    {
        if (data == null)
            return "—";
        var prefix = new string(' ', indent * 2);
        if (data is JsonArray a)
            return string.Join("\n", a.Take(500).Select((v, i) => prefix + $"{i + 1}. " + Display(v, indent + 1))) + (a.Count > 500 ? "\n仅显示前 500 项。" : "");
        if (data is JsonObject obj)
            return string.Join("\n", obj.Select(kv => prefix + kv.Key + "  ·  " + (kv.Value is JsonObject or JsonArray ? "\n" : "") + Display(kv.Value, indent + 1)));
        return data.ToString();
    }
    void Detail(string title, J? data)
    {
        var view = Input(Display(data), double.NaN);
        view.Height = double.NaN;
        view.IsReadOnly = true;
        view.TextWrapping = TextWrapping.Wrap;
        view.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        view.MaxHeight = 440;
        Modal(title, view, 740);
    }
    readonly (string title, string icon, string group)[] pages = [("角色概览", "", "角色管理"), ("成长与属性", "", ""), ("背包与材料", "", ""), ("仓库管理", "", ""), ("任务管理", "", ""), ("邮件管理", "", ""), ("称号与成就", "", ""), ("物品发放", "", "道具与配置"), ("高级邮件", "", ""), ("装扮转换", "", ""), ("社交设置", "", ""), ("活动控制", "", "全局管理"), ("掉率与准入", "", ""), ("副本规则", "", ""), ("服务与测试", "", "")];
    async Task OpenGm()
    {
        Dismiss();
        Header(true);
        Stage.Children.Clear();
        menu.Clear();
        pageTitle = T("", 24, "Ink", true);
        currentName = T("", 15, "Ink", true);
        currentSub = T("", 12, "Muted");
        var list = Stack();
        foreach (var (name, icon, group) in pages)
        {
            if (group != "")
                list.Children.Add(Pad(T(group, 12, "Muted", true), 16, 12, 0, 7));
            var b = Go(Row(Icon(icon, 16, "Muted"), Pad(T(name), 13)), () => Page(name), "Quiet");
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Height = 36;
            menu[name] = b;
            list.Children.Add(Pad(b, 0, 0, 0, 1));
        }
        var side = new Border { Child = Scroll(Pad(list, 12, 0, 10, 16)), Background = B("Panel"), BorderThickness = new(0, 0, 1, 0), BorderBrush = B("Edge") };
        var switcher = Go("切换角色", Targets);
        var refresh = Go(Row(Icon("", 15, "Muted"), Pad(T("刷新"), 8)), RefreshGm, "Quiet");
        refresh.ToolTip = "刷新当前页面 (F5)";
        var who = Stack(currentName, currentSub);
        who.VerticalAlignment = VerticalAlignment.Center;
        who.MaxHeight = 54;
        var top = Split(pageTitle, Split(who, Row(switcher, Pad(refresh, 6)), 202, true), 435, true);
        content = new StackPanel { MaxWidth = 1480 };
        reader = Scroll(Pad(content, 26, 0, 24, 24));
        Stage.Children.Add(Split(side, Top(Pad(top, 28, 21, 24, 21), reader), 191));
        await RefreshGm();
    }
    async Task RefreshGm()
    {
        if (!isGm)
            return;
        try
        {
            await ReadContext();
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { content.Children.Clear(); Add(Card("无法刷新管理工作台", T(ex.Message, 14, "Gold"), Pad(Flow(Go("重新连接", RefreshGm), Btn("设置与服务", Settings)), 0, 15))); throw; }
    }
    async Task ReadContext()
    {
        Status("正在读取服务端数据…");
        content.Children.Clear();
        currentName.Text = "";
        currentSub.Text = "";
        health = new JsonObject();
        health = await Api("tool/health");
        caps = await Api("capabilities");
        var accounts = (await Api("accounts")).Rows();
        var next = accounts.FirstOrDefault(x => x.N("accountId") == A) ?? accounts.FirstOrDefault(x => string.Equals(x.V("accountName"), user, StringComparison.OrdinalIgnoreCase));
        acct = next ?? new JsonObject();
        var chars = A > 0 ? (await Api($"characters?accountId={A}")).Rows() : [];
        character = chars.FirstOrDefault(x => x.N("characterId") == C) ?? chars.FirstOrDefault() ?? new JsonObject();
        await Page(section);
    }
    async Task Targets()
    {
        var accounts = (await Api("accounts")).Rows();
        var search = Input(null, 256);
        var roles = Input(null, 256);
        var names = Combo(256);
        var people = Table([], "name:角色 accountName:账号 level:等级:65 job:职业:96 characterId:角色ID:87", 240, (j, k) => k == "job" ? Job(j) : j.V(k));
        J[] chars = [];
        var load = 0;
        void Filter()
        {
            var q = roles.Text.Trim();
            Fill(people, chars.Where(x => (x.V("name") + " " + x.V("characterId") + " " + x.V("accountName")).Contains(q, StringComparison.OrdinalIgnoreCase)));
        }
        async Task Query()
        {
            var gen = ++load;
            chars = [];
            Filter();
            if (names.SelectedItem == null)
                return;
            var a = Key(names) == "all" ? -1 : Pick(names).N("accountId");
            var data = await Api($"characters?accountId={a}");
            if (gen == load)
            {
                chars = data.Rows();
                Filter();
            }
        }
        void Accounts()
        {
            SetOptions(names, new[] { new Opt("all", "全部账号") }.Concat(accounts.Where(a => (a.V("accountName") + " " + a.V("accountId")).Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)).Select(a => new Opt(a.V("accountId"), a.V("accountName") + "  ·  #" + a.V("accountId"), a))), A.ToString());
        }
        Accounts();
        names.SelectionChanged += async (_, _) => { try { await Query(); } catch (Exception ex) { Status(ex.Message, true); } };
        search.TextChanged += (_, _) => Accounts();
        roles.TextChanged += (_, _) => Filter();
        async Task Select()
        {
            var c = Pick(people);
            var a = Key(names) == "all" ? accounts.First(x => x.N("accountId") == c.N("accountId")) : Pick(names);
            if (c.N("accountId") != a.N("accountId"))
                throw new InvalidOperationException("归属已变化，请刷新。");
            acct = a;
            character = c;
            Dismiss();
            await Page(section);
        }
        people.MouseDoubleClick += async (_, _) => await Run(Select);
        Modal("切换管理对象", Stack(Flow(Field("查找账号或 ID", search), Field("游戏账号", names)), Flow(Field("角色名或 ID", roles)), people, Pad(Go("使用选中的角色", Select, "Primary"), 0, 16)), 648);
        await Query();
    }
    string Job(J j) => caps.Rows("professions").FirstOrDefault(p => p.N("job") == j.N("job")).V("name", "职业 " + j.V("job"));
    void Add(params UIElement[] items)
    {
        foreach (var item in items)
            content.Children.Add(item);
    }
    async Task Page(string name)
    {
        try
        {
            await RenderPage(name);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { content.Children.Clear(); Add(Card("暂时无法显示" + name, T(ex.Message, 14, "Gold"), Pad(Go("重新读取", RefreshGm), 0, 16))); throw; }
    }
    async Task RenderPage(string name)
    {
        Dismiss();
        section = name;
        pageTitle.Text = name;
        currentName.Text = Who;
        currentSub.Text = C == 0 ? "请选择管理对象" : $"Lv. {character.V("level")}    ·    {Job(character)}    ·    #{C}";
        content.Children.Clear();
        reader.ScrollToTop();
        foreach (var (key, b) in menu)
        {
            bool active = key == name;
            b.Background = active ? B("Active") : Brushes.Transparent;
            foreach (var t in ((StackPanel)b.Content).Children.OfType<TextBlock>())
                t.Foreground = B(active ? "Gold" : "Muted");
        }
        Status("正在读取" + name + "…");
        if (C < 1 && Array.FindIndex(pages, p => p.title == name) < 11)
        {
            Add(Card("尚未选择角色", T("切换至已有角色，或先进入游戏新建角色。", 14, "Muted"), Pad(Go("切换角色", Targets), 0, 15)));
            Status("尚未选择角色");
            return;
        }
        if (name is "角色概览" or "成长与属性" or "任务管理" or "背包与材料" or "邮件管理")
            prog = await Api(Ch + "/progression?accountId=" + A);
        switch (name)
        {
            case "角色概览":
                Overview();
                break;
            case "成长与属性":
                Growth();
                break;
            case "背包与材料":
                await Inventory();
                break;
            case "仓库管理":
                await Storage();
                break;
            case "任务管理":
                await Quests();
                break;
            case "邮件管理":
                await Mail();
                break;
            case "称号与成就":
                await Collections();
                break;
            case "物品发放":
                await Items();
                break;
            case "高级邮件":
                await Advanced();
                break;
            case "装扮转换":
                await Avatar();
                break;
            case "社交设置":
                await Social();
                break;
            case "活动控制":
                await Activities();
                break;
            case "掉率与准入":
                await Drops();
                break;
            case "副本规则":
                await Rules();
                break;
            case "服务与测试":
                Tools();
                break;
        }
        Status("本地服务在线    /    GM 管理    /    " + name + "    ·    F5 刷新");
    }
}
