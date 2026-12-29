using System.Windows.Data;
namespace Arad;

public partial class Shell
{
    readonly Dictionary<long, BitmapSource?> artCache = new();
    readonly SemaphoreSlim iconsGate = new(3);
    async Task<BitmapSource?> Art(long id)
    {
        if (!caps.Yes("icons") || id < 1)
            return null;
        if (artCache.TryGetValue(id, out var cached))
            return cached;
        await iconsGate.WaitAsync(lifetime.Token);
        try
        {
            if (artCache.TryGetValue(id, out cached))
                return cached;
            using var response = await http.GetAsync($"items/{id}/icon", lifetime.Token);
            var bytes = await response.Content.ReadAsByteArrayAsync(lifetime.Token);
            BitmapImage? icon = null;
            if (response.IsSuccessStatusCode && bytes.Length > 0)
            {
                using var stream = new MemoryStream(bytes);
                icon = new BitmapImage();
                icon.BeginInit();
                icon.CacheOption = BitmapCacheOption.OnLoad;
                icon.StreamSource = stream;
                icon.EndInit();
                icon.Freeze();
            }
            if (artCache.Count >= 360)
                artCache.Clear();
            return artCache[id] = icon;
        }
        finally { iconsGate.Release(); }
    }
    void Icons(DataGrid grid, string key)
    {
        if (!caps.Yes("icons"))
            return;
        var column = new DataGridTemplateColumn { Header = "", Width = 42, CellTemplate = (DataTemplate)FindResource("ItemIcon") };
        grid.Columns.Insert(0, column);
        grid.LoadingRow += async (_, e) => { if (e.Row.Item is not Line line) return; try { var id = line.Value.N(key); var icon = await Art(id); if (ReferenceEquals(e.Row.Item, line)) e.Row.Tag = icon; } catch (Exception) { if (ReferenceEquals(e.Row.Item, line)) e.Row.Tag = null; } };
        grid.UnloadingRow += (_, e) => e.Row.Tag = null;
    }
    async Task PreviewItem(long id)
    {
        var item = await Api($"items/{id}/preview");
        var img = new Image { Width = 44, Height = 44 };
        try
        {
            img.Source = await Art(id);
        }
        catch (IOException) { }
        var box = Stack(Row(img, Pad(Stack(T(item.V("name"), 18, "Gold", true), T($"#{id}   /   {Translate(item.V("type"))}   /   {item.V("rarityName")}    {item.V("level")}", 13, "Muted")), 14)));
        if (img.Source == null)
            img.Visibility = Visibility.Collapsed;
        if (item.V("jobs") != "")
            box.Children.Add(Pad(T(Translate(item.V("jobs")), 13, "Muted"), 0, 13));
        if (item.N("stackLimit") > 0)
            box.Children.Add(Pad(T("堆叠上限   " + item.V("stackLimit"), 13, "Muted"), 0, 11));
        foreach (var line in item.Rows("texts"))
            box.Children.Add(Pad(T(line.V("value").Replace(@"\n", "\n")), 0, 15));
        if (item.V("reject") != "")
            box.Children.Add(Pad(T(item.V("reject"), 14, "Danger"), 0, 17));
        Modal("物品预览", box, 620);
    }
    async Task Items()
    {
        var cat = await Api("items/categories");
        var q = Input(null, 221);
        var category = Combo(203);
        var grade = Combo(126);
        var profession = Combo(159);
        var min = Input(null, 74);
        var max = Input(null, 74);
        var set = Input(null, 95);
        var limit = Combo(96, "50|50 条", "100|100 条", "200|200 条");
        var summary = T("", 13, "Muted");
        SetOptions(category, new[] { new Opt("", "全部分类"), new Opt("equipment", "全部装备"), new Opt("stackable", "全部堆叠物品") }.Concat(cat.Rows("categories").Select(i => new Opt(i.V("kind") + "|" + i.V("type"), Translate(i.V("type")) + "   ·   " + i.V("count"), i))));
        SetOptions(grade, new[] { new Opt("", "全部品质") }.Concat(cat.Rows("rarities").Select(i => new Opt(i.V("value"), i.V("name")))));
        SetOptions(profession, new[] { new Opt("", "全部职业") }.Concat(cat.Rows("jobs").Select(i => new Opt(i.V("job"), Translate(i.V("job"))))));
        var grid = Table([], "name:物品名称 id:物品ID:117 type:类别:136 rarityName:品质:84 level:等级:69 reject:限制:135", 322, (j, k) => k == "type" ? Translate(j.V(k)) : j.V(k));
        Icons(grid, "id");
        long offset = 0, total = 0;
        string extra = "";
        long family = 0;
        Button previous = null!, next = null!;
        previous = Go("上一页", () => Load(Math.Max(0, offset - Num(limit))));
        next = Go("下一页", () => Load(offset + Num(limit)));
        async Task Load(long start = 0)
        {
            var n = Num(limit);
            var kind = Key(category).Split('|');
            var fields = new Dictionary<string, string> { { "q", q.Text.Trim() }, { "kind", kind[0] }, { "type", kind.ElementAtOrDefault(1) ?? "" }, { "rarity", Key(grade) }, { "job", Key(profession) }, { "minLevel", min.Text }, { "maxLevel", max.Text }, { "setIndex", set.Text } };
            var args = string.Join("&", fields.Where(k => !string.IsNullOrWhiteSpace(k.Value)).Select(k => k.Key + "=" + Uri.EscapeDataString(k.Value)));
            string path = extra switch
            {
                "set" => $"items/{family}/set?limit={n}&offset={start}",
                "containers" => $"items/{family}/containers",
                _ => $"items/browse?limit={n}&offset={start}&" + args
            };
            var result = await Api(path);
            var rows = result is JsonArray ? result.Rows() : result.Rows("rows");
            offset = start;
            total = result is JsonArray ? rows.Length : result.N("total");
            Fill(grid, rows);
            previous.IsEnabled = offset > 0;
            next.IsEnabled = offset + rows.Length < total && rows.Length > 0;
            summary.Text = (extra == "set" ? "同组装扮   /   " : extra == "containers" ? "收录礼包   /   " : "") + $"共 {total:N0} 项    ·    {(rows.Length == 0 ? 0 : offset + 1)} – {offset + rows.Length}";
        }
        async Task Search()
        {
            extra = "";
            await Load();
        }
        Button Preset(string label, string term) => Go(label, async () => { q.Text = term; min.Clear(); max.Clear(); set.Clear(); category.SelectedIndex = grade.SelectedIndex = profession.SelectedIndex = 0; await Search(); }, "Quiet");
        async Task Related(string action)
        {
            family = Pick(grid).N("id");
            extra = action;
            await Load();
        }
        q.KeyDown += async (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; await Run(Search); } };
        grid.MouseDoubleClick += async (_, _) => await Run(() => PreviewItem(Pick(grid).N("id")));
        Add(Card("检索物品", Flow(Field("名称或物品 ID", q), Field("物品分类", category), Field("品质", grade), Field("适用职业", profession)), Flow(Field("最低等级", min), Field("最高等级", max), Field("套装索引", set), Field("每页", limit), Go("搜索", Search, "Primary"), Go("重置", async () => { q.Clear(); min.Clear(); max.Clear(); set.Clear(); category.SelectedIndex = grade.SelectedIndex = profession.SelectedIndex = 0; await Search(); })), Flow(Preset("复活币礼盒", "490043325"), Preset("稀有克隆套装 · 含破浪者", "490042807"), Preset("增幅保护券", "490720336"), Preset("材料", "材料"))),
            Box(Stack(Flow(Go("邮件发放", () => Give(Pick(grid)), "Primary"), Go("预览", () => PreviewItem(Pick(grid).N("id"))), Go("同组装扮", () => Related("set")), Go("查看礼包", () => Package(Pick(grid))), Go("收录礼包", () => Related("containers"))), grid, Pad(Split(summary, Row(previous, Pad(next, 8)), 184, true), 0, 13))));
        await Search();
    }
    Task Deliver(string label, object items) => Write("通过邮件发放：" + label, "mail", new { accountId = A, characterId = C, items }, receipt: true, refresh: false);
    async Task Package(J item)
    {
        var groups = (await Api($"items/{item.N("id")}/package")).Rows();
        if (groups.Length == 0)
            throw new InvalidOperationException("没有可显示的礼包内容。");
        var list = Combo(405);
        SetOptions(list, groups.Select(g => new Opt(g.V("groupIndex"), $"{g.V("source")}  ·  组 {g.V("groupIndex")}   /   可发放 {g.V("deliverable")} 件", g)));
        var grid = Table([], "name:名称 item:物品ID:117 count:数量:62 reject:限制:176", 268);
        Icons(grid, "item");
        void ShowItems()
        {
            if (list.SelectedIndex >= 0)
                Fill(grid, Pick(list).Rows("members"));
        }
        list.SelectionChanged += (_, _) => ShowItems();
        ShowItems();
        Task Send()
        {
            var members = Pick(list).Rows("members").Where(m => string.IsNullOrEmpty(m.V("reject"))).Select(m => new { item = m.N("item"), count = m.N("count"), avatarOption = (int?)null, reinforce = 0, amplifyType = 0 }).ToArray();
            if (members.Length == 0)
                throw new InvalidOperationException("没有符合发放条件的物品。");
            return Deliver($"{item.V("name")} 第 {Key(list)} 组，共 {members.Length} 件可发物品。", members);
        }
        Modal("礼包内容", Stack(Flow(list, Go("整组发放", Send, "Primary")), grid), 730);
    }
    async Task Give(J item)
    {
        if (item.V("reject") != "")
            throw new InvalidOperationException(item.V("reject"));
        var id = item.N("id");
        bool equip = item.V("kind") == "equipment";
        var count = Input(1, 92);
        var reinforce = Input(0, 90);
        var forge = Input(0, 84);
        var avatar = Input(null, 126);
        var amplify = Combo(196);
        SetOptions(amplify, new[] { new Opt("0", "无（纯强化）") }.Concat(caps.Rows("amplificationOptions").Select(i => new Opt(i.V("option"), i.V("label", i.V("name"))))));
        forge.IsEnabled = equip && caps.Yes("forging") && item.V("type") == "[weapon]";
        amplify.IsEnabled = equip && caps.Yes("amplification") && item.N("rarity", 2) >= 2 && item.N("level", 999) >= caps.N("amplificationMinimumLevel");
        var box = Stack(T(item.V("name"), 19, "Gold", true), Pad(T($"#{id}   /   {Translate(item.V("type"))}     →     {Who}", 14, "Muted"), 0, 7, 0, 20), Flow(Field("数量", count)));
        var slots = new List<ComboBox>();
        if (equip)
        {
            box.Children.Add(Flow(Field("强化/增幅", reinforce), Field("增幅属性", amplify), Field("锻造", forge)));
            if (item.V("type").EndsWith(" avatar]"))
                box.Children.Add(Flow(Field("装扮属性（留空自动）", avatar)));
            var options = await Api($"items/{id}/custom-options");
            if (options.Yes("required"))
            {
                var all = options.Rows("slots");
                if (all.Length != 4)
                    throw new InvalidOperationException("词条目录不完整。");
                foreach (var slot in all)
                {
                    var q = Input(null, 118);
                    var pick = Combo(405);
                    slots.Add(pick);
                    void Choices()
                    {
                        SetOptions(pick, new[] { new Opt("", "请选择词条") }.Concat(slot.Rows().Where(v => (v.V("id") + v.V("label")).Contains(q.Text.Trim(), StringComparison.OrdinalIgnoreCase)).Select(v => new Opt(v.V("id"), v.V("id") + "  ·  " + v.V("label")))));
                    }
                    q.TextChanged += (_, _) => Choices();
                    Choices();
                    box.Children.Add(Flow(Field("检索词条 " + slots.Count, q), pick));
                }
            }
        }
        Task Send()
        {
            var ids = slots.Select(v => Num(v, 1, 65535)).ToArray();
            if (ids.Distinct().Count() != ids.Length)
                throw new InvalidOperationException("请选择四个不同的词条。");
            var row = new
            {
                item = id,
                count = Num(count, 1, 1000000),
                avatarOption = avatar.Text.Trim() == "" ? (long?)null : Num(avatar, 0, 255),
                reinforce = Num(reinforce, 0, 31),
                amplifyType = amplify.IsEnabled ? Num(amplify) : 0,
                forging = forge.IsEnabled ? Num(forge, 0, caps.N("forgingMaximum")) : 0,
                customOptionIds = ids.Length > 0 ? ids : null
            };
            return Deliver($"{item.V("name")} × {row.count}", new[] { row });
        }
        box.Children.Add(Pad(Go("确认发放至角色邮箱", Send, "Primary"), 0, 15));
        Modal("邮件发放", box, 654);
    }
}
